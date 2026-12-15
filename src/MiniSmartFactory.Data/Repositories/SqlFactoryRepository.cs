using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using MiniSmartFactory.Contracts.Erp;
using MiniSmartFactory.Contracts.Models;
using MiniSmartFactory.Contracts.Notifications;
using MiniSmartFactory.Data.Interfaces;

namespace MiniSmartFactory.Data.Repositories;

/// <summary>
/// Implementazione SQL Server del repository MES/HMI.
/// Usa Dapper per letture/operazioni concise e ADO.NET tipizzato per la Stored Procedure con parametro OUTPUT.
/// </summary>
public sealed class SqlFactoryRepository : IFactoryRepository
{
    private readonly SqlConnectionFactory _connectionFactory;

    public SqlFactoryRepository(SqlConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
    }

    public async Task<string> TestConnectionAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _connectionFactory.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var command = new CommandDefinition(
            commandText: "SELECT DB_NAME();",
            cancellationToken: cancellationToken);

        var databaseName = await connection.ExecuteScalarAsync<string>(command);
        return databaseName ?? string.Empty;
    }

    public async Task<IReadOnlyList<MachineRecord>> GetMachinesAsync(CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT Id, Codice, Nome, Tipo, SetpointDefault, TempoCicloIdealeSec, Attiva, CreataIl
            FROM dbo.Macchine
            WHERE Attiva = 1
            ORDER BY Id;
            """;

        await using var connection = _connectionFactory.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var command = new CommandDefinition(sql, cancellationToken: cancellationToken);
        var rows = await connection.QueryAsync<MachineRecord>(command);
        return rows.AsList();
    }

    public async Task<IReadOnlyList<OrderSummaryRecord>> GetOrderSummariesAsync(CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT
                IdOrdine, CodiceOrdine, CodiceArticolo, IdMacchina, CodiceMacchina, NomeMacchina,
                QuantitaTarget, PezziBuoniTotali, PezziScartiTotali, StatoOrdine,
                PercentualeCompletamento, ConsuntivoErpInviato, CreatoIl, IniziatoIl, CompletatoIl
            FROM dbo.vw_RiepilogoOrdini
            ORDER BY IdOrdine;
            """;

        await using var connection = _connectionFactory.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var command = new CommandDefinition(sql, cancellationToken: cancellationToken);
        var rows = await connection.QueryAsync<OrderSummaryRecord>(command);
        return rows.AsList();
    }

    public async Task<OrderSummaryRecord?> GetActiveOrderForMachineAsync(
        int machineId,
        CancellationToken cancellationToken = default)
    {
        // Dà priorità a un ordine già IN_PROGRESS; se non c'è, prende il primo PENDING in coda.
        const string sql = """
            SELECT TOP (1)
                IdOrdine, CodiceOrdine, CodiceArticolo, IdMacchina, CodiceMacchina, NomeMacchina,
                QuantitaTarget, PezziBuoniTotali, PezziScartiTotali, StatoOrdine,
                PercentualeCompletamento, ConsuntivoErpInviato, CreatoIl, IniziatoIl, CompletatoIl
            FROM dbo.vw_RiepilogoOrdini
            WHERE IdMacchina = @IdMacchina
              AND StatoOrdine IN (N'IN_PROGRESS', N'PENDING')
            ORDER BY
                CASE WHEN StatoOrdine = N'IN_PROGRESS' THEN 0 ELSE 1 END,
                IdOrdine ASC;
            """;

        await using var connection = _connectionFactory.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var command = new CommandDefinition(
            commandText: sql,
            parameters: new { IdMacchina = machineId },
            cancellationToken: cancellationToken);

        return await connection.QuerySingleOrDefaultAsync<OrderSummaryRecord>(command);
    }

    public async Task<bool> UpsertPendingOrderFromErpAsync(
        ErpPendingOrderDto order,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(order);

        // Inserisce l'ordine proveniente dall'ERP solo se CodiceOrdine non è già presente e la macchina esiste.
        const string sql = """
            SET XACT_ABORT ON;
            BEGIN TRANSACTION;

            DECLARE @Inserted BIT = 0;
            DECLARE @IdMacchina INT = (SELECT Id FROM dbo.Macchine WHERE Codice = @CodiceMacchina AND Attiva = 1);

            IF @IdMacchina IS NOT NULL
               AND NOT EXISTS (
                   SELECT 1
                   FROM dbo.OrdiniProduzione WITH (UPDLOCK, HOLDLOCK)
                   WHERE CodiceOrdine = @CodiceOrdine
               )
            BEGIN
                INSERT INTO dbo.OrdiniProduzione (CodiceOrdine, CodiceArticolo, IdMacchina, QuantitaTarget, Stato)
                VALUES (@CodiceOrdine, @CodiceArticolo, @IdMacchina, @QuantitaTarget, N'PENDING');

                SET @Inserted = 1;
            END

            COMMIT TRANSACTION;
            SELECT @Inserted;
            """;

        await using var connection = _connectionFactory.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var command = new CommandDefinition(
            commandText: sql,
            parameters: new
            {
                CodiceOrdine = order.OrderCode,
                CodiceArticolo = order.ItemCode,
                CodiceMacchina = order.MachineCode,
                QuantitaTarget = order.TargetQuantity
            },
            cancellationToken: cancellationToken);

        return await connection.ExecuteScalarAsync<bool>(command);
    }

    public async Task<IReadOnlyList<OrderSummaryRecord>> GetCompletedOrdersPendingErpSyncAsync(
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT
                IdOrdine, CodiceOrdine, CodiceArticolo, IdMacchina, CodiceMacchina, NomeMacchina,
                QuantitaTarget, PezziBuoniTotali, PezziScartiTotali, StatoOrdine,
                PercentualeCompletamento, ConsuntivoErpInviato, CreatoIl, IniziatoIl, CompletatoIl
            FROM dbo.vw_RiepilogoOrdini
            WHERE StatoOrdine = N'COMPLETED'
              AND ConsuntivoErpInviato = 0
            ORDER BY CompletatoIl ASC, IdOrdine ASC;
            """;

        await using var connection = _connectionFactory.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var command = new CommandDefinition(sql, cancellationToken: cancellationToken);
        var rows = await connection.QueryAsync<OrderSummaryRecord>(command);
        return rows.AsList();
    }

    public async Task MarkOrderErpSyncedAsync(int orderId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE dbo.OrdiniProduzione
            SET
                ConsuntivoErpInviato = 1,
                ConsuntivoErpInviatoIl = SYSUTCDATETIME()
            WHERE Id = @IdOrdine;
            """;

        await using var connection = _connectionFactory.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var command = new CommandDefinition(
            commandText: sql,
            parameters: new { IdOrdine = orderId },
            cancellationToken: cancellationToken);

        await connection.ExecuteAsync(command);
    }

    public async Task<IReadOnlyList<AlarmRecord>> GetAlarmHistoryAsync(
        int maxRows = 50,
        CancellationToken cancellationToken = default)
    {
        if (maxRows <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxRows), "maxRows deve essere maggiore di zero.");
        }

        const string sql = """
            SELECT TOP (@MaxRows)
                Id, IdMacchina, CodiceMacchina, NomeMacchina, CodiceAllarme,
                Descrizione, Gravita, Stato, DataInizio, DataFine
            FROM dbo.vw_StoricoAllarmi
            ORDER BY DataInizio DESC, Id DESC;
            """;

        await using var connection = _connectionFactory.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var command = new CommandDefinition(
            commandText: sql,
            parameters: new { MaxRows = maxRows },
            cancellationToken: cancellationToken);

        var rows = await connection.QueryAsync<AlarmRecord>(command);
        return rows.AsList();
    }

    public async Task<AlarmRecord?> GetActiveAlarmAsync(
        int machineId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT TOP (1)
                Id, IdMacchina, CodiceMacchina, NomeMacchina, CodiceAllarme,
                Descrizione, Gravita, Stato, DataInizio, DataFine
            FROM dbo.vw_StoricoAllarmi
            WHERE IdMacchina = @IdMacchina
              AND Stato = N'ATTIVO'
            ORDER BY DataInizio DESC, Id DESC;
            """;

        await using var connection = _connectionFactory.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var command = new CommandDefinition(
            commandText: sql,
            parameters: new { IdMacchina = machineId },
            cancellationToken: cancellationToken);

        return await connection.QuerySingleOrDefaultAsync<AlarmRecord>(command);
    }

    public async Task<long> OpenAlarmAsync(
        int machineId,
        string alarmCode,
        string description,
        string severity,
        CancellationToken cancellationToken = default)
    {
        // Inserimento protetto da transazione e controllo di esistenza (coerente con UX_Allarmi_AttivoUnico).
        const string sql = """
            SET XACT_ABORT ON;
            BEGIN TRANSACTION;

            DECLARE @ExistingId BIGINT;
            SELECT @ExistingId = Id
            FROM dbo.Allarmi WITH (UPDLOCK, HOLDLOCK)
            WHERE IdMacchina = @IdMacchina
              AND CodiceAllarme = @CodiceAllarme
              AND Stato = N'ATTIVO';

            IF @ExistingId IS NULL
            BEGIN
                INSERT INTO dbo.Allarmi (IdMacchina, CodiceAllarme, Descrizione, Gravita, Stato)
                VALUES (@IdMacchina, @CodiceAllarme, @Descrizione, @Gravita, N'ATTIVO');

                SET @ExistingId = CAST(SCOPE_IDENTITY() AS BIGINT);
            END

            COMMIT TRANSACTION;
            SELECT @ExistingId;
            """;

        await using var connection = _connectionFactory.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var command = new CommandDefinition(
            commandText: sql,
            parameters: new
            {
                IdMacchina = machineId,
                CodiceAllarme = alarmCode,
                Descrizione = description,
                Gravita = severity
            },
            cancellationToken: cancellationToken);

        return await connection.ExecuteScalarAsync<long>(command);
    }

    public async Task<int> CloseActiveAlarmsAsync(
        int machineId,
        string? alarmCode = null,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE dbo.Allarmi
            SET
                Stato = N'RIENTRATO',
                DataFine = SYSUTCDATETIME()
            WHERE IdMacchina = @IdMacchina
              AND Stato = N'ATTIVO'
              AND (@CodiceAllarme IS NULL OR CodiceAllarme = @CodiceAllarme);
            """;

        await using var connection = _connectionFactory.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var command = new CommandDefinition(
            commandText: sql,
            parameters: new
            {
                IdMacchina = machineId,
                CodiceAllarme = alarmCode
            },
            cancellationToken: cancellationToken);

        return await connection.ExecuteAsync(command);
    }

    public async Task<ProductionRegistrationResult> RegisterProductionAsync(
        ProductionRegistrationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        await using var connection = _connectionFactory.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        await using var command = new SqlCommand("dbo.sp_RegistraProduzione", connection)
        {
            CommandType = CommandType.StoredProcedure
        };

        // Parametri tipizzati espliciti: proteggono da SQL injection e rispettano i tipi della Stored Procedure.
        command.Parameters.Add("@IdMacchina", SqlDbType.Int).Value = request.IdMacchina;
        command.Parameters.Add("@IdOrdine", SqlDbType.Int).Value = (object?)request.IdOrdine ?? DBNull.Value;
        command.Parameters.Add("@DeltaPezziBuoni", SqlDbType.Int).Value = request.DeltaPezziBuoni;
        command.Parameters.Add("@DeltaPezziScarti", SqlDbType.Int).Value = request.DeltaPezziScarti;

        var tempParam = command.Parameters.Add("@Temperatura", SqlDbType.Decimal);
        tempParam.Precision = 6;
        tempParam.Scale = 2;
        tempParam.Value = request.Temperatura;

        command.Parameters.Add("@StatoMacchina", SqlDbType.TinyInt).Value = (byte)request.StatoMacchina;

        var outputCompleted = new SqlParameter("@OrdineCompletato", SqlDbType.Bit)
        {
            Direction = ParameterDirection.Output
        };
        command.Parameters.Add(outputCompleted);

        await command.ExecuteNonQueryAsync(cancellationToken);

        bool ordineCompletato = outputCompleted.Value is bool value && value;
        return new ProductionRegistrationResult(ordineCompletato);
    }

    public async Task<OeeMetrics> GetMachineOeeMetricsAsync(
        int machineId,
        int windowMinutes,
        int pollingIntervalSeconds,
        CancellationToken cancellationToken = default)
    {
        if (windowMinutes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(windowMinutes));
        }

        if (pollingIntervalSeconds <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(pollingIntervalSeconds));
        }

        const string sql = """
            SELECT
                m.Codice AS MachineCode,
                m.TempoCicloIdealeSec,
                COUNT(l.Id) AS TotalSamples,
                COALESCE(SUM(CASE WHEN l.StatoMacchina = 1 THEN 1 ELSE 0 END), 0) AS RunSamples,
                COALESCE(SUM(l.DeltaPezziBuoni), 0) AS GoodParts,
                COALESCE(SUM(l.DeltaPezziScarti), 0) AS ScrapParts
            FROM dbo.Macchine AS m
            LEFT JOIN dbo.LogProduzione AS l
                ON l.IdMacchina = m.Id
               AND l.RilevatoIl >= DATEADD(MINUTE, -@WindowMinutes, SYSUTCDATETIME())
            WHERE m.Id = @IdMacchina
            GROUP BY m.Codice, m.TempoCicloIdealeSec;
            """;

        await using var connection = _connectionFactory.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var command = new CommandDefinition(
            commandText: sql,
            parameters: new { IdMacchina = machineId, WindowMinutes = windowMinutes },
            cancellationToken: cancellationToken);

        var row = await connection.QuerySingleOrDefaultAsync<OeeAggregateRow>(command)
            ?? throw new InvalidOperationException($"Macchina con Id={machineId} non trovata.");

        int totalParts = row.GoodParts + row.ScrapParts;

        // Assunzione didattica esplicita: ogni campione di polling rappresenta un intervallo pianificato uguale.
        decimal? availability = row.TotalSamples > 0
            ? (decimal)row.RunSamples / row.TotalSamples
            : null;

        decimal operatingSeconds = row.RunSamples * pollingIntervalSeconds;
        decimal? performance = (operatingSeconds > 0 && totalParts > 0)
            ? Math.Min(1.0m, (totalParts * row.TempoCicloIdealeSec) / operatingSeconds)
            : null;

        decimal? quality = totalParts > 0
            ? (decimal)row.GoodParts / totalParts
            : null;

        decimal? oee = (availability.HasValue && performance.HasValue && quality.HasValue)
            ? availability.Value * performance.Value * quality.Value
            : null;

        string note = $"Stima su finestra {windowMinutes} min (passo polling {pollingIntervalSeconds}s, ciclo ideale {row.TempoCicloIdealeSec:F1}s, senza calendario fermi programmati).";

        return new OeeMetrics(
            MachineCode: row.MachineCode,
            WindowMinutes: windowMinutes,
            TotalSamples: row.TotalSamples,
            RunSamples: row.RunSamples,
            GoodParts: row.GoodParts,
            ScrapParts: row.ScrapParts,
            Availability: availability,
            Performance: performance,
            Quality: quality,
            Oee: oee,
            AssumptionsNote: note);
    }

    public async Task<bool> EnqueueOutboxNotificationAsync(
        string eventType,
        string idempotencyKey,
        string payloadJson,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SET XACT_ABORT ON;
            BEGIN TRANSACTION;

            DECLARE @Inserted BIT = 0;

            IF NOT EXISTS (
                SELECT 1
                FROM dbo.NotificheOutbox WITH (UPDLOCK, HOLDLOCK)
                WHERE ChiaveIdempotenza = @ChiaveIdempotenza
            )
            BEGIN
                INSERT INTO dbo.NotificheOutbox (TipoEvento, ChiaveIdempotenza, PayloadJson, Stato)
                VALUES (@TipoEvento, @ChiaveIdempotenza, @PayloadJson, N'PENDING');

                SET @Inserted = 1;
            END

            COMMIT TRANSACTION;
            SELECT @Inserted;
            """;

        await using var connection = _connectionFactory.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var command = new CommandDefinition(
            commandText: sql,
            parameters: new
            {
                TipoEvento = eventType,
                ChiaveIdempotenza = idempotencyKey,
                PayloadJson = payloadJson
            },
            cancellationToken: cancellationToken);

        return await connection.ExecuteScalarAsync<bool>(command);
    }

    public async Task<IReadOnlyList<OutboxNotificationRecord>> GetPendingOutboxNotificationsAsync(
        int maxBatchSize = 10,
        int maxAttempts = 5,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT TOP (@MaxBatchSize)
                Id, TipoEvento, ChiaveIdempotenza, PayloadJson, Stato, Tentativi, UltimoErrore, CreatoIl, InviatoIl
            FROM dbo.NotificheOutbox
            WHERE Stato = N'PENDING'
              AND TipoEvento LIKE N'N8N_%'
              AND Tentativi < @MaxAttempts
            ORDER BY CreatoIl ASC, Id ASC;
            """;

        await using var connection = _connectionFactory.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var command = new CommandDefinition(
            commandText: sql,
            parameters: new { MaxBatchSize = maxBatchSize, MaxAttempts = maxAttempts },
            cancellationToken: cancellationToken);

        var rows = await connection.QueryAsync<OutboxNotificationRecord>(command);
        return rows.AsList();
    }

    public async Task MarkOutboxNotificationSentAsync(long notificationId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE dbo.NotificheOutbox
            SET
                Stato = N'SENT',
                InviatoIl = SYSUTCDATETIME(),
                UltimoErrore = NULL
            WHERE Id = @Id;
            """;

        await using var connection = _connectionFactory.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var command = new CommandDefinition(
            commandText: sql,
            parameters: new { Id = notificationId },
            cancellationToken: cancellationToken);

        await connection.ExecuteAsync(command);
    }

    public async Task MarkOutboxNotificationFailedAttemptAsync(
        long notificationId,
        string errorMessage,
        int maxAttempts = 5,
        CancellationToken cancellationToken = default)
    {
        string truncatedError = errorMessage.Length > 490 ? errorMessage[..490] : errorMessage;

        const string sql = """
            UPDATE dbo.NotificheOutbox
            SET
                Tentativi = Tentativi + 1,
                UltimoErrore = @Errore,
                Stato = CASE WHEN (Tentativi + 1) >= @MaxAttempts THEN N'FAILED' ELSE N'PENDING' END
            WHERE Id = @Id;
            """;

        await using var connection = _connectionFactory.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var command = new CommandDefinition(
            commandText: sql,
            parameters: new
            {
                Id = notificationId,
                Errore = truncatedError,
                MaxAttempts = maxAttempts
            },
            cancellationToken: cancellationToken);

        await connection.ExecuteAsync(command);
    }

    public async Task<IReadOnlyList<OutboxNotificationRecord>> GetRecentOutboxNotificationsAsync(
        int maxRows = 30,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT TOP (@MaxRows)
                Id, TipoEvento, ChiaveIdempotenza, PayloadJson, Stato, Tentativi, UltimoErrore, CreatoIl, InviatoIl
            FROM dbo.NotificheOutbox
            ORDER BY Id DESC;
            """;

        await using var connection = _connectionFactory.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var command = new CommandDefinition(
            commandText: sql,
            parameters: new { MaxRows = Math.Max(1, maxRows) },
            cancellationToken: cancellationToken);

        var rows = await connection.QueryAsync<OutboxNotificationRecord>(command);
        return rows.AsList();
    }

    public async Task<string> CreateDemoOrderAsync(
        string machineCode,
        int targetQuantity = 10,
        CancellationToken cancellationToken = default)
    {
        string orderCode = $"ORD-HMI-{DateTime.UtcNow:HHmmss}";
        string itemCode = machineCode == "PRESSA_01" ? "ART-PIASTRA-TEST" : "ART-ALBERO-TEST";

        const string sql = """
            DECLARE @IdMacchina INT = (SELECT Id FROM dbo.Macchine WHERE Codice = @CodiceMacchina AND Attiva = 1);
            IF @IdMacchina IS NULL
            BEGIN
                THROW 50010, 'Macchina non trovata in dbo.Macchine.', 1;
            END

            INSERT INTO dbo.OrdiniProduzione (CodiceOrdine, CodiceArticolo, IdMacchina, QuantitaTarget, Stato)
            VALUES (@CodiceOrdine, @CodiceArticolo, @IdMacchina, @QuantitaTarget, N'PENDING');
            """;

        await using var connection = _connectionFactory.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var command = new CommandDefinition(
            commandText: sql,
            parameters: new
            {
                CodiceMacchina = machineCode,
                CodiceOrdine = orderCode,
                CodiceArticolo = itemCode,
                QuantitaTarget = Math.Clamp(targetQuantity, 1, 500)
            },
            cancellationToken: cancellationToken);

        await connection.ExecuteAsync(command);
        return orderCode;
    }

    public async Task ResetDemoDatabaseAsync(CancellationToken cancellationToken = default)
    {
        // Ripristina i dati transazionali allo stato pulito di demo (mantiene intatta l'anagrafica dbo.Macchine).
        const string sql = """
            SET XACT_ABORT ON;
            BEGIN TRANSACTION;

            DELETE FROM dbo.LogProduzione;
            DELETE FROM dbo.Allarmi;
            DELETE FROM dbo.NotificheOutbox;
            DELETE FROM dbo.OrdiniProduzione;

            DECLARE @IdPressa INT = (SELECT Id FROM dbo.Macchine WHERE Codice = N'PRESSA_01');
            DECLARE @IdForno  INT = (SELECT Id FROM dbo.Macchine WHERE Codice = N'FORNO_01');

            IF @IdPressa IS NOT NULL
            BEGIN
                INSERT INTO dbo.OrdiniProduzione (CodiceOrdine, CodiceArticolo, IdMacchina, QuantitaTarget, Stato, IniziatoIl)
                VALUES (N'ORD-2026-001', N'ART-PIASTRA-A1', @IdPressa, 100, N'IN_PROGRESS', SYSUTCDATETIME());
            END

            IF @IdForno IS NOT NULL
            BEGIN
                INSERT INTO dbo.OrdiniProduzione (CodiceOrdine, CodiceArticolo, IdMacchina, QuantitaTarget, Stato, IniziatoIl)
                VALUES (N'ORD-2026-002', N'ART-ALBERO-B2', @IdForno, 80, N'IN_PROGRESS', SYSUTCDATETIME());

                INSERT INTO dbo.Allarmi (IdMacchina, CodiceAllarme, Descrizione, Gravita, Stato, DataInizio, DataFine)
                VALUES
                (
                    @IdForno,
                    N'ALM_DEMO_01',
                    N'Test iniziale sensore temperatura forno (evento dimostrativo)',
                    N'MEDIA',
                    N'RIENTRATO',
                    DATEADD(MINUTE, -30, SYSUTCDATETIME()),
                    DATEADD(MINUTE, -25, SYSUTCDATETIME())
                );
            END

            COMMIT TRANSACTION;
            """;

        await using var connection = _connectionFactory.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var command = new CommandDefinition(sql, cancellationToken: cancellationToken);
        await connection.ExecuteAsync(command);
    }

    private sealed class OeeAggregateRow
    {
        public string MachineCode { get; set; } = string.Empty;
        public decimal TempoCicloIdealeSec { get; set; }
        public int TotalSamples { get; set; }
        public int RunSamples { get; set; }
        public int GoodParts { get; set; }
        public int ScrapParts { get; set; }
    }
}
