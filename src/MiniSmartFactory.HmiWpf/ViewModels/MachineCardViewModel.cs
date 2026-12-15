using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using MiniSmartFactory.Contracts.Modbus;
using MiniSmartFactory.Contracts.Models;

namespace MiniSmartFactory.HmiWpf.ViewModels;

/// <summary>
/// ViewModel di una singola scheda macchina (PRESSA_01 o FORNO_01) con notifiche WPF live.
/// </summary>
public sealed class MachineCardViewModel : INotifyPropertyChanged
{
    private string _stateLabel = "OFFLINE";
    private bool _isOnline;
    private ushort _goodParts;
    private ushort _scrapParts;
    private decimal _temperatureCelsius;
    private decimal _setpointCelsius;
    private string _setpointInputText = string.Empty;
    private bool _setpointInputInitialized;
    private string _activeAlarmText = "Nessun allarme";
    private string _oeeSummaryText = "OEE: N/D (in attesa di SQL)";

    public MachineCardViewModel(string machineCode, string displayName, byte unitId)
    {
        MachineCode = machineCode;
        DisplayName = displayName;
        UnitId = unitId;
    }

    public string MachineCode { get; }
    public string DisplayName { get; }
    public byte UnitId { get; }

    public bool IsOnline
    {
        get => _isOnline;
        private set
        {
            if (_isOnline != value)
            {
                _isOnline = value;
                OnPropertyChanged();
            }
        }
    }

    public string StateLabel
    {
        get => _stateLabel;
        private set
        {
            if (_stateLabel != value)
            {
                _stateLabel = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(StateBrush));
                OnPropertyChanged(nameof(StateDisplayText));
            }
        }
    }

    public string StateDisplayText => $"Stato: {StateLabel}";

    public Brush StateBrush => StateLabel switch
    {
        "RUN" => Brushes.LimeGreen,
        "STOP" => Brushes.Gold,
        "ALARM" => Brushes.OrangeRed,
        _ => Brushes.Gray
    };

    public ushort GoodParts
    {
        get => _goodParts;
        private set
        {
            if (_goodParts != value)
            {
                _goodParts = value;
                OnPropertyChanged();
            }
        }
    }

    public ushort ScrapParts
    {
        get => _scrapParts;
        private set
        {
            if (_scrapParts != value)
            {
                _scrapParts = value;
                OnPropertyChanged();
            }
        }
    }

    public decimal TemperatureCelsius
    {
        get => _temperatureCelsius;
        private set
        {
            if (_temperatureCelsius != value)
            {
                _temperatureCelsius = value;
                OnPropertyChanged();
            }
        }
    }

    public decimal SetpointCelsius
    {
        get => _setpointCelsius;
        private set
        {
            if (_setpointCelsius != value)
            {
                _setpointCelsius = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>
    /// Casella di testo modificabile dall'operatore per scrivere un nuovo Setpoint (°C).
    /// Non viene sovrascritta dal polling dopo l'inizializzazione iniziale per non disturbare la digitazione.
    /// </summary>
    public string SetpointInputText
    {
        get => _setpointInputText;
        set
        {
            if (_setpointInputText != value)
            {
                _setpointInputText = value;
                OnPropertyChanged();
            }
        }
    }

    public string ActiveAlarmText
    {
        get => _activeAlarmText;
        private set
        {
            if (_activeAlarmText != value)
            {
                _activeAlarmText = value;
                OnPropertyChanged();
            }
        }
    }

    public string OeeSummaryText
    {
        get => _oeeSummaryText;
        private set
        {
            if (_oeeSummaryText != value)
            {
                _oeeSummaryText = value;
                OnPropertyChanged();
            }
        }
    }

    public void UpdateFromPlcSnapshot(PlcMachineSnapshot snapshot)
    {
        IsOnline = true;
        StateLabel = snapshot.State switch
        {
            MachineState.Run => "RUN",
            MachineState.Stop => "STOP",
            MachineState.Alarm => "ALARM",
            _ => "OFFLINE"
        };

        GoodParts = snapshot.GoodPartsCounter;
        ScrapParts = snapshot.ScrapPartsCounter;
        TemperatureCelsius = snapshot.TemperatureCelsius;
        SetpointCelsius = snapshot.SetpointCelsius;

        if (!_setpointInputInitialized)
        {
            SetpointInputText = snapshot.SetpointCelsius.ToString("F1", CultureInfo.InvariantCulture);
            _setpointInputInitialized = true;
        }

        if (snapshot.AlarmCode == PlcAlarmCode.None)
        {
            ActiveAlarmText = "Nessun allarme";
        }
        else
        {
            var (code, description, severity) = ModbusMap.DescribeAlarm(snapshot.AlarmCode);
            ActiveAlarmText = $"[{code} - {severity}] {description}";
        }
    }

    public void MarkOffline()
    {
        IsOnline = false;
        StateLabel = "OFFLINE";
        ActiveAlarmText = "PLC non raggiungibile";
    }

    public void UpdateOee(OeeMetrics metrics)
    {
        OeeSummaryText =
            $"OEE ({metrics.WindowMinutes}m): {OeeMetrics.FormatPercent(metrics.Oee)}  |  " +
            $"Disp: {OeeMetrics.FormatPercent(metrics.Availability)}  " +
            $"Perf: {OeeMetrics.FormatPercent(metrics.Performance)}  " +
            $"Qual: {OeeMetrics.FormatPercent(metrics.Quality)}";
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

