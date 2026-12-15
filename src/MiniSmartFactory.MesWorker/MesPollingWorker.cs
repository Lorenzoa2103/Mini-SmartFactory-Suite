using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MiniSmartFactory.Contracts.Erp;
using MiniSmartFactory.Contracts.Modbus;
using MiniSmartFactory.Contracts.Models;
using MiniSmartFactory.Contracts.Notifications;
using MiniSmartFactory.Data.Interfaces;
using MiniSmartFactory.MesWorker.Options;
using MiniSmartFactory.MesWorker.Services;

namespace MiniSmartFactory.MesWorker;

/// <summary>
/// Servizio in background MES: interroga periodicamente il PLC via Modbus TCP, calcola i delta produzione,
/// gestisce le transizioni di allarme in SQL Server, sincronizza ordini/consuntivi ERP,
/// pubblica KPI OEE e invia notifiche webhook n8n tramite coda Outbox senza mai bloccare la linea.
/// </summary>
public sealed class MesPollingWorker : BackgroundService
{
    private static readonly JsonSerializerOptions WebhookJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly ILogger<MesPollingWorker> _logger;
    private readonly IFactoryRepository _repository;
    private readonly ModbusPlcClient _plcClient;
    private readonly ErpApiClient _erpClient;
    private readonly N8nWebhookClient _webhookClient;
    private readonly MesWorkerOptions _options;

    private readonly Dictionary<int, MachineRuntimeState> _runtimeStates = new();
    private IReadOnlyList<MachineRecord> _machines = [];

    public MesPollingWorker(
        ILogger<MesPollingWorker> logger,
        IFactoryRepository repository,
        ModbusPlcClient plcClient,
        ErpApiClient erpClient,
        N8nWebhookClient webhookClient,
        IOptions<MesWorkerOptions> options)
    {
        _logger = logger;
        _repository = repository;
        _plcClient = plcClient;
        _erpClient = erpClient;
        _webhookClient = webhookClient;
        _options = options.Value;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "Avvio MES Polling Worker. PLC={PlcHost}:{PlcPort}, ERP={ErpBaseUrl}, n8n={N8nConfigured}, Polling={Interval}s, FinestraOEE={OeeWindow}m",
            _options.PlcHost,
            _options.PlcPort,
            _options.ErpBaseUrl,
            _webhookClient.IsConfigured ? "CONFIGURATO" : "DISATTIVATO (N8nWebhookUrl vuoto)",
            _options.PollingIntervalSeconds,
            _options.OeeWindowMinutes);

        int reconnectDelaySeconds = _options.InitialReconnectDelaySeconds;
        int cycleCounter = 0;

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                // 1. Assicura che anagrafica macchine e stato allarmi iniziali siano caricati da SQL Server
                if (_machines.Count == 0)
                {
                    bool initialized = await TryInitializeFromDatabaseAsync(stoppingToken);
                    if (!initialized)
                    {
                        await WaitWithBackoffAsync("SQL Server non pronto", reconnectDelaySeconds, stoppingToken);
                        reconnectDelaySeconds = NextBackoff(reconnectDelaySeconds);
                        continue;
                    }

                    reconnectDelaySeconds = _options.InitialReconnectDelaySeconds;

                    // Prima sincronizzazione ERP all'avvio (se l'ERP è offline, non blocca il Worker)
                    await SynchronizeWithErpAsync(stoppingToken);
                }

                // 2. Assicura la connessione TCP verso il simulatore PLC Modbus
                if (!_plcClient.IsConnected)
                {
                    try
                    {
                        await _plcClient.ConnectAsync(stoppingToken);
                        _logger.LogInformation(
                            "Connessione Modbus TCP stabilita con {PlcHost}:{PlcPort}.",
                            _options.PlcHost,
                            _options.PlcPort);
                        reconnectDelaySeconds = _options.InitialReconnectDelaySeconds;
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(
                            "PLC Modbus {PlcHost}:{PlcPort} non raggiungibile ({Error}). Nuovo tentativo tra {Delay}s.",
                            _options.PlcHost,
                            _options.PlcPort,
                            ex.Message,
                            reconnectDelaySeconds);

                        await Task.Delay(TimeSpan.FromSeconds(reconnectDelaySeconds), stoppingToken);
                        reconnectDelaySeconds = NextBackoff(reconnectDelaySeconds);
                        continue;
                    }
                }

                // 3. Esegue un ciclo completo di polling per tutte le macchine censite
                cycleCounter++;
                bool plcErrorOccurred = false;
                bool anyOrderCompletedThisCycle = false;

                foreach (var machine in _machines)
                {
                    try
                    {
                        byte unitId = ModbusMap.GetUnitIdForMachine(machine.Codice);
                        PlcMachineSnapshot snapshot = await _plcClient.ReadMachineSnapshotAsync(
                            machine.Codice,
                            unitId,
                            stoppingToken);

                        bool orderCompleted = await ProcessMachineSnapshotAsync(machine, snapshot, stoppingToken);
                        if (orderCompleted)
                        {
                            anyOrderCompletedThisCycle = true;
                        }
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex) when (IsLikelyPlcCommunicationError(ex))
                    {
                        _logger.LogWarning(
                            "Connessione PLC persa durante la lettura di {MachineCode}: {Error}. Riconnessione tra {Delay}s.",
                            machine.Codice,
                            ex.Message,
                            reconnectDelaySeconds);

                        _plcClient.Disconnect();
                        plcErrorOccurred = true;
                        break;
                    }
                    catch (Exception ex)
                    {
                        // Errore SQL o applicativo: logga e continua al ciclo successivo senza terminare il Worker.
                        _logger.LogError(
                            ex,
                            "Errore durante l'elaborazione/salvataggio dei dati per {MachineCode}.",
                            machine.Codice);
                    }
                }

                if (plcErrorOccurred)
                {
                    await Task.Delay(TimeSpan.FromSeconds(reconnectDelaySeconds), stoppingToken);
                    reconnectDelaySeconds = NextBackoff(reconnectDelaySeconds);
                    continue;
                }

                // 4. Sincronizzazione ERP: subito se un ordine è appena finito, oppure ogni ErpSyncEveryCycles
                bool periodicErpSync = _options.ErpSyncEveryCycles > 0 && cycleCounter % _options.ErpSyncEveryCycles == 0;
                if (anyOrderCompletedThisCycle || periodicErpSync)
                {
                    await SynchronizeWithErpAsync(stoppingToken);
                }

                // 5. Stampa periodica KPI / OEE + verifica soglia scarto per webhook n8n
                if (_options.OeeLogEveryCycles > 0 && cycleCounter % _options.OeeLogEveryCycles == 0)
                {
                    await LogOeeSummaryAndCheckScrapThresholdAsync(stoppingToken);
                }

                // 6. Invio non bloccante delle notifiche pendenti in dbo.NotificheOutbox verso n8n
                await DispatchPendingWebhooksAsync(stoppingToken);

                await Task.Delay(TimeSpan.FromSeconds(_options.PollingIntervalSeconds), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            _logger.LogInformation("Segnale di arresto ricevuto: chiusura ordinata del MES Worker.");
        }
        finally
        {
            _plcClient.Disconnect();
            _logger.LogInformation("MES Polling Worker arrestato.");
        }
    }

    private async Task<bool> TryInitializeFromDatabaseAsync(CancellationToken cancellationToken)
    {
        try
        {
            string dbName = await _repository.TestConnectionAsync(cancellationToken);
            var machines = await _repository.GetMachinesAsync(cancellationToken);

            _runtimeStates.Clear();
            foreach (var machine in machines)
            {
                var activeAlarm = await _repository.GetActiveAlarmAsync(machine.Id, cancellationToken);
                _runtimeStates[machine.Id] = new MachineRuntimeState
                {
                    ActiveAlarmCode = activeAlarm?.CodiceAllarme
                };

                if (activeAlarm is not null)
                {
                    _logger.LogWarning(
                        "Allarme preesistente ancora ATTIVO recuperato da SQL per {MachineCode}: {AlarmCode} (dal {StartUtc:O}).",
                        machine.Codice,
                        activeAlarm.CodiceAllarme,
                        activeAlarm.DataInizio);
                }
            }

            _machines = machines;
            _logger.LogInformation(
                "Connesso a SQL Server ({DatabaseName}). Caricate {Count} macchine attive.",
                dbName,
                _machines.Count);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Impossibile inizializzare il Worker da SQL Server: {Error}", ex.Message);
            return false;
        }
    }

    private async Task<bool> ProcessMachineSnapshotAsync(
        MachineRecord machine,
        PlcMachineSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        var state = _runtimeStates[machine.Id];

        // 1. Calcolo delta pezzi buoni e scarti gestendo baseline iniziale, reset e rollover 16-bit
        var goodResult = CounterDeltaCalculator.Calculate(state.LastGoodCounter, snapshot.GoodPartsCounter);
        var scrapResult = CounterDeltaCalculator.Calculate(state.LastScrapCounter, snapshot.ScrapPartsCounter);

        if (goodResult.IsBaselineInitialization)
        {
            _logger.LogInformation(
                "Baseline contatori inizializzata per {MachineCode}: Buoni={Good}, Scarti={Scrap}.",
                machine.Codice,
                snapshot.GoodPartsCounter,
                snapshot.ScrapPartsCounter);
        }

        if (goodResult.WasReset || scrapResult.WasReset)
        {
            _logger.LogWarning(
                "Rilevato RESET contatori su {MachineCode} (Buoni: {PrevGood}->{CurrGood}, Scarti: {PrevScrap}->{CurrScrap}). Baseline riallineata senza delta spurio.",
                machine.Codice,
                state.LastGoodCounter,
                snapshot.GoodPartsCounter,
                state.LastScrapCounter,
                snapshot.ScrapPartsCounter);
        }

        if (goodResult.WasRollover || scrapResult.WasRollover)
        {
            _logger.LogInformation(
                "Rilevato ROLLOVER 16-bit contatori su {MachineCode}: DeltaBuoni={GoodDelta}, DeltaScarti={ScrapDelta}.",
                machine.Codice,
                goodResult.Delta,
                scrapResult.Delta);
        }

        // 2. Recupera l'eventuale ordine attivo e persiste produzione + telemetria in transazione (Stored Procedure)
        var activeOrder = await _repository.GetActiveOrderForMachineAsync(machine.Id, cancellationToken);

        var registration = new ProductionRegistrationRequest(
            IdMacchina: machine.Id,
            IdOrdine: activeOrder?.IdOrdine,
            DeltaPezziBuoni: goodResult.Delta,
            DeltaPezziScarti: scrapResult.Delta,
            Temperatura: snapshot.TemperatureCelsius,
            StatoMacchina: snapshot.State);

        var regResult = await _repository.RegisterProductionAsync(registration, cancellationToken);

        // Aggiorna la baseline in memoria SOLO dopo che il salvataggio SQL è andato a buon fine!
        state.LastGoodCounter = snapshot.GoodPartsCounter;
        state.LastScrapCounter = snapshot.ScrapPartsCounter;

        if (goodResult.Delta > 0 || scrapResult.Delta > 0)
        {
            _logger.LogInformation(
                "[{MachineCode}] Produzione registrata: +{GoodDelta} buoni, +{ScrapDelta} scarti | Temp={Temp:F1}°C | Stato={State} | Ordine={OrderCode}",
                machine.Codice,
                goodResult.Delta,
                scrapResult.Delta,
                snapshot.TemperatureCelsius,
                snapshot.State,
                activeOrder?.CodiceOrdine ?? "NESSUNO");
        }
        else
        {
            _logger.LogDebug(
                "[{MachineCode}] Telemetria: Stato={State}, Temp={Temp:F1}°C (SP={Setpoint:F1}°C), BuoniTot={Good}, ScartiTot={Scrap}",
                machine.Codice,
                snapshot.State,
                snapshot.TemperatureCelsius,
                snapshot.SetpointCelsius,
                snapshot.GoodPartsCounter,
                snapshot.ScrapPartsCounter);
        }

        if (regResult.OrdineCompletato && activeOrder is not null)
        {
            _logger.LogInformation(
                "ORDINE COMPLETATO su {MachineCode}: {OrderCode} ha raggiunto il target di {Target} pezzi buoni!",
                machine.Codice,
                activeOrder.CodiceOrdine,
                activeOrder.QuantitaTarget);
        }

        // 3. Gestione transizioni del ciclo di vita allarmi (ATTIVO <-> RIENTRATO) + outbox n8n per allarmi gravi
        await ProcessAlarmTransitionAsync(machine, snapshot, activeOrder?.CodiceOrdine, state, cancellationToken);

        return regResult.OrdineCompletato;
    }

    private async Task SynchronizeWithErpAsync(CancellationToken cancellationToken)
    {
        // A) Scarica eventuali ordini pendenti dall'ERP (inserimento idempotente in SQL)
        try
        {
            var pendingOrders = await _erpClient.GetPendingOrdersAsync(cancellationToken);
            int importedCount = 0;

            foreach (var order in pendingOrders)
            {
                bool inserted = await _repository.UpsertPendingOrderFromErpAsync(order, cancellationToken);
                if (inserted)
                {
                    importedCount++;
                    _logger.LogInformation(
                        "[ERP -> MES] Nuovo ordine importato in SQL: {OrderCode} ({ItemCode}) -> {MachineCode}, target={Target}.",
                        order.OrderCode,
                        order.ItemCode,
                        order.MachineCode,
                        order.TargetQuantity);
                }
            }

            if (importedCount == 0 && pendingOrders.Count > 0)
            {
                _logger.LogDebug("[ERP -> MES] Controllati {Count} ordini ERP pendenti (già presenti in SQL).", pendingOrders.Count);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Se l'ERP è offline il MES non si blocca: logga Warning e prosegue con la linea.
            _logger.LogWarning("[ERP] Impossibile scaricare ordini pendenti ({Url}): {Error}", _options.ErpBaseUrl, ex.Message);
            return;
        }

        // B) Invia all'ERP i consuntivi degli ordini COMPLETED non ancora sincronizzati (ConsuntivoErpInviato = 0)
        try
        {
            var completedOrders = await _repository.GetCompletedOrdersPendingErpSyncAsync(cancellationToken);

            foreach (var order in completedOrders)
            {
                var payload = new ErpOrderCompletionRequest(
                    OrderCode: order.CodiceOrdine,
                    MachineCode: order.CodiceMacchina,
                    GoodParts: order.PezziBuoniTotali,
                    ScrapParts: order.PezziScartiTotali,
                    CompletedAtUtc: order.CompletatoIl ?? DateTime.UtcNow);

                var response = await _erpClient.CompleteOrderAsync(payload, cancellationToken);
                await _repository.MarkOrderErpSyncedAsync(order.IdOrdine, cancellationToken);

                _logger.LogInformation(
                    "[MES -> ERP] Consuntivo confermato per {OrderCode} ({MachineCode}): Buoni={Good}, Scarti={Scrap}, AlreadyCompleted={AlreadyCompleted}.",
                    order.CodiceOrdine,
                    order.CodiceMacchina,
                    order.PezziBuoniTotali,
                    order.PezziScartiTotali,
                    response.AlreadyCompleted);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Consuntivo resta con ConsuntivoErpInviato = 0 in SQL e verrà ritentato al prossimo ciclo ERP.
            _logger.LogWarning("[ERP] Invio consuntivi rimandato (ERP non disponibile o errore): {Error}", ex.Message);
        }
    }

    private async Task ProcessAlarmTransitionAsync(
        MachineRecord machine,
        PlcMachineSnapshot snapshot,
        string? activeOrderCode,
        MachineRuntimeState state,
        CancellationToken cancellationToken)
    {
        if (snapshot.AlarmCode != PlcAlarmCode.None)
        {
            var (code, description, severity) = ModbusMap.DescribeAlarm(snapshot.AlarmCode);

            if (!string.Equals(state.ActiveAlarmCode, code, StringComparison.Ordinal))
            {
                if (!string.IsNullOrEmpty(state.ActiveAlarmCode))
                {
                    await _repository.CloseActiveAlarmsAsync(machine.Id, state.ActiveAlarmCode, cancellationToken);
                }

                long alarmId = await _repository.OpenAlarmAsync(
                    machine.Id,
                    code,
                    description,
                    severity,
                    cancellationToken);

                state.ActiveAlarmCode = code;

                _logger.LogWarning(
                    "ALLARME APERTO #{AlarmId} su {MachineCode}: [{AlarmCode}] ({Severity}) {Description}",
                    alarmId,
                    machine.Codice,
                    code,
                    severity,
                    description);

                // Regola n8n 1: accoda notifica webhook per allarmi di gravità ALTA o CRITICA
                if (severity is "ALTA" or "CRITICA")
                {
                    var webhookPayload = new WebhookEventPayload(
                        EventId: $"ALARM:{alarmId}",
                        EventType: "N8N_ALARM",
                        MachineCode: machine.Codice,
                        OrderCode: activeOrderCode,
                        EventCode: code,
                        Severity: severity,
                        Message: description,
                        TimestampUtc: DateTime.UtcNow);

                    string json = JsonSerializer.Serialize(webhookPayload, WebhookJsonOptions);
                    bool enqueued = await _repository.EnqueueOutboxNotificationAsync(
                        "N8N_ALARM",
                        webhookPayload.EventId,
                        json,
                        cancellationToken);

                    if (enqueued)
                    {
                        _logger.LogInformation(
                            "[n8n Outbox] Evento {EventId} accodato per allarme {Severity} su {MachineCode}.",
                            webhookPayload.EventId,
                            severity,
                            machine.Codice);
                    }
                }
            }
        }
        else if (!string.IsNullOrEmpty(state.ActiveAlarmCode))
        {
            int closed = await _repository.CloseActiveAlarmsAsync(machine.Id, state.ActiveAlarmCode, cancellationToken);
            _logger.LogInformation(
                "ALLARME RIENTRATO su {MachineCode}: [{AlarmCode}] chiuso ({ClosedCount} record aggiornati).",
                machine.Codice,
                state.ActiveAlarmCode,
                closed);
            state.ActiveAlarmCode = null;
        }
    }

    private async Task LogOeeSummaryAndCheckScrapThresholdAsync(CancellationToken cancellationToken)
    {
        foreach (var machine in _machines)
        {
            try
            {
                var oee = await _repository.GetMachineOeeMetricsAsync(
                    machine.Id,
                    _options.OeeWindowMinutes,
                    _options.PollingIntervalSeconds,
                    cancellationToken);

                _logger.LogInformation(
                    "KPI OEE [{MachineCode}] (ultimi {Window}m): OEE={Oee} | Disp={Avail} | Perf={Perf} | Qual={Qual} | Pezzi={Good}B/{Scrap}S ({Run}/{Total} campioni)",
                    oee.MachineCode,
                    oee.WindowMinutes,
                    OeeMetrics.FormatPercent(oee.Oee),
                    OeeMetrics.FormatPercent(oee.Availability),
                    OeeMetrics.FormatPercent(oee.Performance),
                    OeeMetrics.FormatPercent(oee.Quality),
                    oee.GoodParts,
                    oee.ScrapParts,
                    oee.RunSamples,
                    oee.TotalSamples);

                // Regola n8n 2: tasso di scarto sopra soglia su finestra OEE con minimo pezzi e cooldown
                if (oee.TotalParts >= _options.ScrapAlertMinParts && _options.ScrapAlertThreshold > 0m)
                {
                    decimal scrapRate = (decimal)oee.ScrapParts / oee.TotalParts;
                    if (scrapRate >= _options.ScrapAlertThreshold)
                    {
                        long cooldownSeconds = Math.Max(60, _options.ScrapAlertCooldownMinutes * 60L);
                        long bucket = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / cooldownSeconds;
                        string eventId = $"SCRAP:{oee.MachineCode}:{bucket}";

                        var activeOrder = await _repository.GetActiveOrderForMachineAsync(machine.Id, cancellationToken);

                        var payload = new WebhookEventPayload(
                            EventId: eventId,
                            EventType: "N8N_SCRAP_ALERT",
                            MachineCode: oee.MachineCode,
                            OrderCode: activeOrder?.CodiceOrdine,
                            EventCode: "SCRAP_HIGH",
                            Severity: "ALTA",
                            Message: $"Tasso scarto {scrapRate * 100m:F1}% >= soglia {_options.ScrapAlertThreshold * 100m:F1}% ({oee.ScrapParts}/{oee.TotalParts} pezzi negli ultimi {oee.WindowMinutes} min).",
                            TimestampUtc: DateTime.UtcNow);

                        string json = JsonSerializer.Serialize(payload, WebhookJsonOptions);
                        bool enqueued = await _repository.EnqueueOutboxNotificationAsync(
                            "N8N_SCRAP_ALERT",
                            eventId,
                            json,
                            cancellationToken);

                        if (enqueued)
                        {
                            _logger.LogWarning(
                                "[n8n Outbox] Evento {EventId} accodato: {Message}",
                                eventId,
                                payload.Message);
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Impossibile calcolare OEE per {MachineCode}: {Error}", machine.Codice, ex.Message);
            }
        }
    }

    private async Task DispatchPendingWebhooksAsync(CancellationToken cancellationToken)
    {
        if (!_webhookClient.IsConfigured)
        {
            return;
        }

        try
        {
            var pending = await _repository.GetPendingOutboxNotificationsAsync(
                maxBatchSize: 10,
                maxAttempts: _options.N8nMaxAttempts,
                cancellationToken: cancellationToken);

            foreach (var item in pending)
            {
                try
                {
                    await _webhookClient.SendRawJsonAsync(item.PayloadJson, cancellationToken);
                    await _repository.MarkOutboxNotificationSentAsync(item.Id, cancellationToken);

                    _logger.LogInformation(
                        "[MES -> n8n] Webhook inviato con successo: #{Id} [{TipoEvento}] ({Chiave}).",
                        item.Id,
                        item.TipoEvento,
                        item.ChiaveIdempotenza);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // Se n8n non risponde, registriamo il tentativo fallito ma il MES continua il proprio lavoro.
                    await _repository.MarkOutboxNotificationFailedAttemptAsync(
                        item.Id,
                        ex.Message,
                        _options.N8nMaxAttempts,
                        cancellationToken);

                    _logger.LogWarning(
                        "[MES -> n8n] Invio webhook #{Id} ({Chiave}) fallito (tentativo {Attempt}/{Max}): {Error}",
                        item.Id,
                        item.ChiaveIdempotenza,
                        item.Tentativi + 1,
                        _options.N8nMaxAttempts,
                        ex.Message);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("[n8n Outbox] Errore durante la lettura della coda notifiche: {Error}", ex.Message);
        }
    }

    private int NextBackoff(int currentSeconds) =>
        Math.Min(_options.MaxReconnectDelaySeconds, Math.Max(_options.InitialReconnectDelaySeconds, currentSeconds * 2));

    private async Task WaitWithBackoffAsync(string reason, int delaySeconds, CancellationToken cancellationToken)
    {
        _logger.LogWarning("{Reason}. Nuovo tentativo tra {Delay}s...", reason, delaySeconds);
        await Task.Delay(TimeSpan.FromSeconds(delaySeconds), cancellationToken);
    }

    private static bool IsLikelyPlcCommunicationError(Exception ex) =>
        ex is System.Net.Sockets.SocketException
            or IOException
            or InvalidOperationException
            or InvalidDataException
            or FluentModbus.ModbusException;

    private sealed class MachineRuntimeState
    {
        public ushort? LastGoodCounter { get; set; }
        public ushort? LastScrapCounter { get; set; }
        public string? ActiveAlarmCode { get; set; }
    }
}
