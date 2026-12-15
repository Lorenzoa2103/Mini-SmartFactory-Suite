using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using MiniSmartFactory.Contracts;
using MiniSmartFactory.Contracts.Modbus;
using MiniSmartFactory.Contracts.Models;
using MiniSmartFactory.Contracts.Notifications;
using MiniSmartFactory.Data.Interfaces;
using MiniSmartFactory.HmiWpf.Commands;
using MiniSmartFactory.HmiWpf.Services;

namespace MiniSmartFactory.HmiWpf.ViewModels;

/// <summary>
/// ViewModel principale della HMI WPF: coordina polling PLC Modbus, letture SQL (storico allarmi,
/// ordini, OEE, outbox n8n), health check ERP/n8n, orchestratore servizi background e pannello Testing.
/// </summary>
public sealed class MainViewModel : INotifyPropertyChanged, IDisposable
{
    private const int MaxServiceLogLines = 250;

    private readonly HmiModbusService _modbusService;
    private readonly IFactoryRepository? _repository;
    private readonly BackgroundServicesOrchestrator _orchestrator;
    private readonly ExternalHealthService _healthService;
    private readonly Func<bool> _confirmDatabaseReset;
    private readonly int _plcPollingMs;
    private readonly int _sqlRefreshSeconds;
    private readonly int _oeeWindowMinutes;
    private readonly int _mesPollingIntervalSeconds;
    private readonly bool _autoStartBackendServices;
    private readonly CancellationTokenSource _cts = new();

    private bool _isPlcOnline;
    private bool _isSqlOnline;
    private bool _isErpOnline;
    private bool _isN8nOnline;
    private bool _keepServicesRunningOnClose;
    private string _statusMessage = "Avvio HMI in corso...";
    private DateTime? _lastUpdateLocal;
    private int _sqlDemoOrderToggle;

    public ObservableCollection<MachineCardViewModel> Machines { get; }
    public ObservableCollection<AlarmRecord> AlarmHistory { get; } = [];
    public ObservableCollection<OrderSummaryRecord> Orders { get; } = [];
    public ObservableCollection<OutboxNotificationRecord> OutboxNotifications { get; } = [];
    public ObservableCollection<string> ServiceLogs { get; } = [];

    // Comandi per singola macchina
    public ICommand StartMachineCommand { get; }
    public ICommand StopMachineCommand { get; }
    public ICommand ResetAlarmCommand { get; }
    public ICommand TriggerLowAlarmCommand { get; }
    public ICommand TriggerHighAlarmCommand { get; }
    public ICommand ResetCountersCommand { get; }
    public ICommand ApplySetpointCommand { get; }

    // Comandi barra Testing & Diagnostica globale
    public ICommand RefreshDatabaseCommand { get; }
    public ICommand AddDemoErpOrderCommand { get; }
    public ICommand AddDemoSqlOrderCommand { get; }
    public ICommand ResetDemoDatabaseCommand { get; }
    public ICommand TogglePlcServiceCommand { get; }
    public ICommand ToggleErpServiceCommand { get; }
    public ICommand ToggleWorkerServiceCommand { get; }
    public ICommand ClearServiceLogsCommand { get; }

    public MainViewModel(
        HmiModbusService modbusService,
        IFactoryRepository? repository,
        BackgroundServicesOrchestrator orchestrator,
        ExternalHealthService healthService,
        Func<bool> confirmDatabaseReset,
        int plcPollingMs,
        int sqlRefreshSeconds,
        int oeeWindowMinutes,
        int mesPollingIntervalSeconds,
        bool autoStartBackendServices)
    {
        _modbusService = modbusService;
        _repository = repository;
        _orchestrator = orchestrator;
        _healthService = healthService;
        _confirmDatabaseReset = confirmDatabaseReset;
        _plcPollingMs = Math.Max(250, plcPollingMs);
        _sqlRefreshSeconds = Math.Max(2, sqlRefreshSeconds);
        _oeeWindowMinutes = Math.Max(1, oeeWindowMinutes);
        _mesPollingIntervalSeconds = Math.Max(1, mesPollingIntervalSeconds);
        _autoStartBackendServices = autoStartBackendServices;

        Machines =
        [
            new MachineCardViewModel(SuiteDefaults.PressMachineCode, "Pressa Idraulica 01", ModbusMap.PressUnitId),
            new MachineCardViewModel(SuiteDefaults.OvenMachineCode, "Forno di Tempra 01", ModbusMap.OvenUnitId)
        ];

        // Comandi macchina
        StartMachineCommand = new AsyncRelayCommand(
            param => SendMachineCommandAsync(param as MachineCardViewModel, PlcCommand.Start, "START"),
            onError: HandleCommandError);

        StopMachineCommand = new AsyncRelayCommand(
            param => SendMachineCommandAsync(param as MachineCardViewModel, PlcCommand.Stop, "STOP"),
            onError: HandleCommandError);

        ResetAlarmCommand = new AsyncRelayCommand(
            param => SendMachineCommandAsync(param as MachineCardViewModel, PlcCommand.ResetAlarm, "RESET ALLARME"),
            onError: HandleCommandError);

        TriggerLowAlarmCommand = new AsyncRelayCommand(
            param => SendMachineCommandAsync(param as MachineCardViewModel, PlcCommand.TriggerLowAlarm, "ALLARME BASSO (no n8n)"),
            onError: HandleCommandError);

        TriggerHighAlarmCommand = new AsyncRelayCommand(
            param => SendMachineCommandAsync(param as MachineCardViewModel, PlcCommand.TriggerTestAlarm, "ALLARME ALTO (n8n)"),
            onError: HandleCommandError);

        ResetCountersCommand = new AsyncRelayCommand(
            param => SendMachineCommandAsync(param as MachineCardViewModel, PlcCommand.ResetCounters, "RESET CONTATORI"),
            onError: HandleCommandError);

        ApplySetpointCommand = new AsyncRelayCommand(
            param => ApplySetpointAsync(param as MachineCardViewModel),
            onError: HandleCommandError);

        // Comandi Testing & Orchestrazione
        RefreshDatabaseCommand = new AsyncRelayCommand(
            _ => RefreshDatabaseAndHealthAsync(_cts.Token),
            onError: HandleCommandError);

        AddDemoErpOrderCommand = new AsyncRelayCommand(
            _ => AddDemoErpOrderAsync(),
            onError: HandleCommandError);

        AddDemoSqlOrderCommand = new AsyncRelayCommand(
            _ => AddDemoSqlOrderAsync(),
            onError: HandleCommandError);

        ResetDemoDatabaseCommand = new AsyncRelayCommand(
            _ => ResetDemoDatabaseAsync(),
            onError: HandleCommandError);

        TogglePlcServiceCommand = new AsyncRelayCommand(
            _ => ToggleServiceAsync(ManagedServiceKind.Plc, "PLC"),
            onError: HandleCommandError);

        ToggleErpServiceCommand = new AsyncRelayCommand(
            _ => ToggleServiceAsync(ManagedServiceKind.Erp, "ERP"),
            onError: HandleCommandError);

        ToggleWorkerServiceCommand = new AsyncRelayCommand(
            _ => ToggleServiceAsync(ManagedServiceKind.Worker, "MES Worker"),
            onError: HandleCommandError);

        ClearServiceLogsCommand = new AsyncRelayCommand(
            _ =>
            {
                ServiceLogs.Clear();
                return Task.CompletedTask;
            });
    }

    public bool IsPlcOnline
    {
        get => _isPlcOnline;
        private set
        {
            if (_isPlcOnline != value)
            {
                _isPlcOnline = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PlcStatusText));
                OnPropertyChanged(nameof(PlcStatusBrush));
            }
        }
    }

    public string PlcStatusText => IsPlcOnline ? "PLC: ONLINE" : "PLC: OFFLINE";
    public Brush PlcStatusBrush => IsPlcOnline ? Brushes.LimeGreen : Brushes.OrangeRed;

    public bool IsSqlOnline
    {
        get => _isSqlOnline;
        private set
        {
            if (_isSqlOnline != value)
            {
                _isSqlOnline = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SqlStatusText));
                OnPropertyChanged(nameof(SqlStatusBrush));
            }
        }
    }

    public string SqlStatusText => IsSqlOnline ? "SQL: ONLINE" : "SQL: OFFLINE";
    public Brush SqlStatusBrush => IsSqlOnline ? Brushes.LimeGreen : Brushes.OrangeRed;

    public bool IsErpOnline
    {
        get => _isErpOnline;
        private set
        {
            if (_isErpOnline != value)
            {
                _isErpOnline = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ErpStatusText));
                OnPropertyChanged(nameof(ErpStatusBrush));
            }
        }
    }

    public string ErpStatusText => IsErpOnline ? "ERP: ONLINE" : "ERP: OFFLINE";
    public Brush ErpStatusBrush => IsErpOnline ? Brushes.LimeGreen : Brushes.OrangeRed;

    public bool IsN8nOnline
    {
        get => _isN8nOnline;
        private set
        {
            if (_isN8nOnline != value)
            {
                _isN8nOnline = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(N8nStatusText));
                OnPropertyChanged(nameof(N8nStatusBrush));
            }
        }
    }

    public string N8nStatusText => !_healthService.IsN8nConfigured
        ? "n8n: NON CONF."
        : (IsN8nOnline ? "n8n: ONLINE" : "n8n: OFFLINE");

    public Brush N8nStatusBrush => !_healthService.IsN8nConfigured
        ? Brushes.Gray
        : (IsN8nOnline ? Brushes.LimeGreen : Brushes.Gold);

    public bool KeepServicesRunningOnClose
    {
        get => _keepServicesRunningOnClose;
        set
        {
            if (_keepServicesRunningOnClose != value)
            {
                _keepServicesRunningOnClose = value;
                OnPropertyChanged();
            }
        }
    }

    public string PlcToggleButtonText => _orchestrator.IsRunning(ManagedServiceKind.Plc) ? "Stop PLC" : "Start PLC";
    public string ErpToggleButtonText => _orchestrator.IsRunning(ManagedServiceKind.Erp) ? "Stop ERP" : "Start ERP";
    public string WorkerToggleButtonText => _orchestrator.IsRunning(ManagedServiceKind.Worker) ? "Stop MES" : "Start MES";

    public string StatusMessage
    {
        get => _statusMessage;
        private set
        {
            if (_statusMessage != value)
            {
                _statusMessage = value;
                OnPropertyChanged();
            }
        }
    }

    public string LastUpdateText => _lastUpdateLocal.HasValue
        ? $"Ultimo agg.: {_lastUpdateLocal.Value:HH:mm:ss}"
        : "In attesa di dati...";

    public void AppendServiceLog(string line)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted)
        {
            return;
        }

        dispatcher.BeginInvoke(() =>
        {
            ServiceLogs.Add($"[{DateTime.Now:HH:mm:ss}] {line}");
            while (ServiceLogs.Count > MaxServiceLogLines)
            {
                ServiceLogs.RemoveAt(0);
            }
        });
    }

    public void StartAll()
    {
        if (_autoStartBackendServices)
        {
            StatusMessage = "Avvio servizi in background (PLC, ERP, MES Worker)...";
            _orchestrator.StartAllIfNeeded();
            RefreshServiceToggleLabels();
        }

        _ = RunPlcPollingLoopAsync(_cts.Token);
        _ = RunSqlAndHealthLoopAsync(_cts.Token);
    }

    private async Task RunPlcPollingLoopAsync(CancellationToken cancellationToken)
    {
        // Breve attesa iniziale per dare modo al simulatore PLC di aprire la porta 5020
        await Task.Delay(400, cancellationToken).ConfigureAwait(true);

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                foreach (var machine in Machines)
                {
                    var snapshot = await _modbusService.ReadMachineAsync(
                        machine.MachineCode,
                        machine.UnitId,
                        cancellationToken);

                    machine.UpdateFromPlcSnapshot(snapshot);
                }

                IsPlcOnline = true;
                _lastUpdateLocal = DateTime.Now;
                OnPropertyChanged(nameof(LastUpdateText));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                IsPlcOnline = false;
                foreach (var machine in Machines)
                {
                    machine.MarkOffline();
                }

                StatusMessage = $"PLC offline o non raggiungibile: {ex.Message}";
            }

            RefreshServiceToggleLabels();

            try
            {
                await Task.Delay(_plcPollingMs, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task RunSqlAndHealthLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await RefreshDatabaseAndHealthAsync(cancellationToken);

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(_sqlRefreshSeconds), cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task RefreshDatabaseAndHealthAsync(CancellationToken cancellationToken)
    {
        // 1. Health check asincrono di ERP e n8n (mai bloccante)
        var erpHealthTask = _healthService.CheckErpHealthAsync(cancellationToken);
        var n8nHealthTask = _healthService.CheckN8nHealthAsync(cancellationToken);

        IsErpOnline = await erpHealthTask;
        IsN8nOnline = await n8nHealthTask;
        RefreshServiceToggleLabels();

        // 2. Aggiornamento viste SQL Server (sola lettura)
        if (_repository is null)
        {
            IsSqlOnline = false;
            StatusMessage = "SQL non configurato (imposta ConnectionStrings:MiniSmartFactoryDb in appsettings.Local.json).";
            return;
        }

        try
        {
            var alarmsTask = _repository.GetAlarmHistoryAsync(maxRows: 50, cancellationToken);
            var ordersTask = _repository.GetOrderSummariesAsync(cancellationToken);
            var outboxTask = _repository.GetRecentOutboxNotificationsAsync(maxRows: 30, cancellationToken);
            var machinesTask = _repository.GetMachinesAsync(cancellationToken);

            await Task.WhenAll(alarmsTask, ordersTask, outboxTask, machinesTask);

            AlarmHistory.Clear();
            foreach (var alarm in alarmsTask.Result)
            {
                AlarmHistory.Add(alarm);
            }

            Orders.Clear();
            foreach (var order in ordersTask.Result)
            {
                Orders.Add(order);
            }

            OutboxNotifications.Clear();
            foreach (var item in outboxTask.Result)
            {
                OutboxNotifications.Add(item);
            }

            foreach (var dbMachine in machinesTask.Result)
            {
                var card = Machines.FirstOrDefault(m => m.MachineCode == dbMachine.Codice);
                if (card is null)
                {
                    continue;
                }

                var oee = await _repository.GetMachineOeeMetricsAsync(
                    dbMachine.Id,
                    _oeeWindowMinutes,
                    _mesPollingIntervalSeconds,
                    cancellationToken);

                card.UpdateOee(oee);
            }

            IsSqlOnline = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Chiusura finestra in corso
        }
        catch (Exception ex)
        {
            IsSqlOnline = false;
            StatusMessage = $"Errore lettura SQL Server: {ex.Message}";
        }
    }

    private async Task SendMachineCommandAsync(
        MachineCardViewModel? machine,
        PlcCommand command,
        string commandLabel)
    {
        if (machine is null)
        {
            return;
        }

        await _modbusService.SendCommandAsync(machine.UnitId, command, _cts.Token);
        StatusMessage = $"[{DateTime.Now:HH:mm:ss}] Comando {commandLabel} inviato a {machine.MachineCode}.";

        await Task.Delay(300, _cts.Token);
        var updated = await _modbusService.ReadMachineAsync(machine.MachineCode, machine.UnitId, _cts.Token);
        machine.UpdateFromPlcSnapshot(updated);
        IsPlcOnline = true;
    }

    private async Task ApplySetpointAsync(MachineCardViewModel? machine)
    {
        if (machine is null)
        {
            return;
        }

        string normalized = machine.SetpointInputText.Trim().Replace(',', '.');
        if (!decimal.TryParse(normalized, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal newSetpoint) ||
            newSetpoint < 20.0m ||
            newSetpoint > 350.0m)
        {
            StatusMessage = $"Setpoint non valido per {machine.MachineCode}: inserisci un valore tra 20,0 e 350,0 °C.";
            return;
        }

        await _modbusService.WriteSetpointAsync(machine.UnitId, newSetpoint, _cts.Token);
        StatusMessage = $"[{DateTime.Now:HH:mm:ss}] Setpoint {newSetpoint:F1} °C inviato a {machine.MachineCode}.";

        await Task.Delay(300, _cts.Token);
        var updated = await _modbusService.ReadMachineAsync(machine.MachineCode, machine.UnitId, _cts.Token);
        machine.UpdateFromPlcSnapshot(updated);
    }

    private async Task AddDemoErpOrderAsync()
    {
        var created = await _healthService.CreateDemoErpOrderAsync(machineCode: null, targetQuantity: 10, _cts.Token);
        StatusMessage = $"[{DateTime.Now:HH:mm:ss}] Creato ordine su ERP Mock: {created.OrderCode} ({created.MachineCode}, target {created.TargetQuantity}). Il Worker lo importerà a breve!";
    }

    private async Task AddDemoSqlOrderAsync()
    {
        if (_repository is null)
        {
            StatusMessage = "SQL non configurato.";
            return;
        }

        _sqlDemoOrderToggle++;
        string machineCode = _sqlDemoOrderToggle % 2 == 1
            ? SuiteDefaults.PressMachineCode
            : SuiteDefaults.OvenMachineCode;

        string orderCode = await _repository.CreateDemoOrderAsync(machineCode, targetQuantity: 10, _cts.Token);
        StatusMessage = $"[{DateTime.Now:HH:mm:ss}] Ordine demo inserito in SQL: {orderCode} ({machineCode}, target 10).";
        await RefreshDatabaseAndHealthAsync(_cts.Token);
    }

    private async Task ResetDemoDatabaseAsync()
    {
        if (_repository is null)
        {
            StatusMessage = "SQL non configurato.";
            return;
        }

        if (!_confirmDatabaseReset())
        {
            StatusMessage = "Reset database annullato dall'operatore.";
            return;
        }

        await _repository.ResetDemoDatabaseAsync(_cts.Token);
        StatusMessage = $"[{DateTime.Now:HH:mm:ss}] Database MiniSmartFactoryDB ripulito e ripristinato ai 2 ordini seed iniziali.";
        await RefreshDatabaseAndHealthAsync(_cts.Token);
    }

    private async Task ToggleServiceAsync(ManagedServiceKind kind, string label)
    {
        await Task.Run(() =>
        {
            if (_orchestrator.IsRunning(kind))
            {
                _orchestrator.StopService(kind);
            }
            else
            {
                _orchestrator.StartService(kind);
            }
        });

        RefreshServiceToggleLabels();
        StatusMessage = $"[{DateTime.Now:HH:mm:ss}] Stato servizio {label} aggiornato ({(_orchestrator.IsRunning(kind) ? "AVVIATO" : "FERMATO")}).";
    }

    private void RefreshServiceToggleLabels()
    {
        OnPropertyChanged(nameof(PlcToggleButtonText));
        OnPropertyChanged(nameof(ErpToggleButtonText));
        OnPropertyChanged(nameof(WorkerToggleButtonText));
    }

    private void HandleCommandError(Exception ex)
    {
        StatusMessage = $"[{DateTime.Now:HH:mm:ss}] Operazione non riuscita: {ex.Message}";
    }

    public void ShutdownOnWindowClosed()
    {
        if (!KeepServicesRunningOnClose)
        {
            _orchestrator.StopManagedServicesOnly();
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
        _modbusService.Dispose();
        _healthService.Dispose();
        _orchestrator.Dispose();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
