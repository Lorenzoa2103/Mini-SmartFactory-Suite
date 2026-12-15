using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Media;
using MiniSmartFactory.Contracts;
using MiniSmartFactory.Contracts.Modbus;
using MiniSmartFactory.Contracts.Models;
using MiniSmartFactory.Data.Interfaces;
using MiniSmartFactory.HmiWpf.Commands;
using MiniSmartFactory.HmiWpf.Services;

namespace MiniSmartFactory.HmiWpf.ViewModels;

/// <summary>
/// ViewModel principale della HMI WPF: coordina polling PLC Modbus, letture SQL in sola lettura
/// (storico allarmi, ordini e OEE) e comandi operatore asincroni senza mai bloccare il UI Thread.
/// </summary>
public sealed class MainViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly HmiModbusService _modbusService;
    private readonly IFactoryRepository? _repository;
    private readonly int _plcPollingMs;
    private readonly int _sqlRefreshSeconds;
    private readonly int _oeeWindowMinutes;
    private readonly int _mesPollingIntervalSeconds;
    private readonly CancellationTokenSource _cts = new();

    private bool _isPlcOnline;
    private bool _isSqlOnline;
    private string _statusMessage = "Avvio HMI in corso...";
    private DateTime? _lastUpdateLocal;

    public ObservableCollection<MachineCardViewModel> Machines { get; }
    public ObservableCollection<AlarmRecord> AlarmHistory { get; } = [];
    public ObservableCollection<OrderSummaryRecord> Orders { get; } = [];

    public ICommand StartMachineCommand { get; }
    public ICommand StopMachineCommand { get; }
    public ICommand ResetAlarmCommand { get; }
    public ICommand TriggerTestAlarmCommand { get; }
    public ICommand ApplySetpointCommand { get; }
    public ICommand RefreshDatabaseCommand { get; }

    public MainViewModel(
        HmiModbusService modbusService,
        IFactoryRepository? repository,
        int plcPollingMs,
        int sqlRefreshSeconds,
        int oeeWindowMinutes,
        int mesPollingIntervalSeconds)
    {
        _modbusService = modbusService;
        _repository = repository;
        _plcPollingMs = Math.Max(250, plcPollingMs);
        _sqlRefreshSeconds = Math.Max(2, sqlRefreshSeconds);
        _oeeWindowMinutes = Math.Max(1, oeeWindowMinutes);
        _mesPollingIntervalSeconds = Math.Max(1, mesPollingIntervalSeconds);

        Machines =
        [
            new MachineCardViewModel(SuiteDefaults.PressMachineCode, "Pressa Idraulica 01", ModbusMap.PressUnitId),
            new MachineCardViewModel(SuiteDefaults.OvenMachineCode, "Forno di Tempra 01", ModbusMap.OvenUnitId)
        ];

        StartMachineCommand = new AsyncRelayCommand(
            param => SendMachineCommandAsync(param as MachineCardViewModel, PlcCommand.Start, "START"),
            onError: HandleCommandError);

        StopMachineCommand = new AsyncRelayCommand(
            param => SendMachineCommandAsync(param as MachineCardViewModel, PlcCommand.Stop, "STOP"),
            onError: HandleCommandError);

        ResetAlarmCommand = new AsyncRelayCommand(
            param => SendMachineCommandAsync(param as MachineCardViewModel, PlcCommand.ResetAlarm, "RESET ALLARME"),
            onError: HandleCommandError);

        TriggerTestAlarmCommand = new AsyncRelayCommand(
            param => SendMachineCommandAsync(param as MachineCardViewModel, PlcCommand.TriggerTestAlarm, "TEST ALLARME"),
            onError: HandleCommandError);

        ApplySetpointCommand = new AsyncRelayCommand(
            param => ApplySetpointAsync(param as MachineCardViewModel),
            onError: HandleCommandError);

        RefreshDatabaseCommand = new AsyncRelayCommand(
            _ => RefreshDatabaseDataAsync(_cts.Token),
            onError: HandleCommandError);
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

    public void StartLoops()
    {
        _ = RunPlcPollingLoopAsync(_cts.Token);
        _ = RunSqlRefreshLoopAsync(_cts.Token);
    }

    private async Task RunPlcPollingLoopAsync(CancellationToken cancellationToken)
    {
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

    private async Task RunSqlRefreshLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await RefreshDatabaseDataAsync(cancellationToken);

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

    private async Task RefreshDatabaseDataAsync(CancellationToken cancellationToken)
    {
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
            var machinesTask = _repository.GetMachinesAsync(cancellationToken);

            await Task.WhenAll(alarmsTask, ordersTask, machinesTask);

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

            // Aggiorna KPI OEE su ogni scheda macchina a partire dai dati reali di dbo.LogProduzione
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

        // Invia il comando al PLC via Modbus: lo stato/LED cambierà solo alla conferma reale dal PLC!
        await _modbusService.SendCommandAsync(machine.UnitId, command, _cts.Token);
        StatusMessage = $"[{DateTime.Now:HH:mm:ss}] Comando {commandLabel} inviato a {machine.MachineCode} (in attesa di conferma PLC).";

        // Attende un tick del PLC (250 ms) e rilegge subito lo stato reale per un feedback rapido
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

    private void HandleCommandError(Exception ex)
    {
        StatusMessage = $"[{DateTime.Now:HH:mm:ss}] Operazione non riuscita: {ex.Message}";
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
        _modbusService.Dispose();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

