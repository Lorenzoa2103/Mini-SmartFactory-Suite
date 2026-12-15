using MiniSmartFactory.Contracts.Modbus;
using MiniSmartFactory.Contracts.Models;

namespace MiniSmartFactory.PlcSimulator;

/// <summary>
/// Simula il comportamento fisico e di stato di una singola macchina PLC (PRESSA_01 o FORNO_01).
/// </summary>
public sealed class SimulatedMachine
{
    private const decimal AmbientTemperature = 22.0m;
    private const decimal OverTempMargin = 15.0m;
    private const decimal MinValidSetpoint = 20.0m;
    private const decimal MaxValidSetpoint = 350.0m;

    private readonly Random _random = new();
    private readonly double _cycleTimeSeconds;
    private double _cycleAccumulatorSeconds;

    public string MachineCode { get; }
    public byte UnitId { get; }
    public MachineState State { get; private set; }
    public ushort GoodPartsCounter { get; private set; }
    public ushort ScrapPartsCounter { get; private set; }
    public decimal TemperatureCelsius { get; private set; }
    public decimal SetpointCelsius { get; private set; }
    public PlcAlarmCode AlarmCode { get; private set; }

    public bool IsOverTemperature => TemperatureCelsius > SetpointCelsius + OverTempMargin;

    public SimulatedMachine(
        string machineCode,
        byte unitId,
        decimal initialSetpoint,
        double cycleTimeSeconds,
        MachineState initialState = MachineState.Run)
    {
        MachineCode = machineCode;
        UnitId = unitId;
        SetpointCelsius = initialSetpoint;
        TemperatureCelsius = initialState == MachineState.Run ? initialSetpoint - 2.0m : AmbientTemperature;
        _cycleTimeSeconds = cycleTimeSeconds;
        State = initialState;
        AlarmCode = PlcAlarmCode.None;
    }

    /// <summary>
    /// Applica un eventuale nuovo setpoint scritto dal client Modbus (se rientra nei limiti sicuri).
    /// </summary>
    public void ApplySetpointFromRegister(short rawSetpointX10)
    {
        decimal candidate = ModbusMap.FromRawTemperatureX10(rawSetpointX10);
        if (candidate >= MinValidSetpoint && candidate <= MaxValidSetpoint)
        {
            SetpointCelsius = Math.Round(candidate, 1);
        }
    }

    /// <summary>
    /// Esegue un comando ricevuto via Modbus o da tastiera locale.
    /// Restituisce un messaggio sintetico se il comando ha prodotto un cambio rilevante.
    /// </summary>
    public string? ApplyCommand(PlcCommand command)
    {
        switch (command)
        {
            case PlcCommand.Start:
                if (State == MachineState.Alarm)
                {
                    return $"[{MachineCode}] Comando START rifiutato: macchina in ALLARME ({AlarmCode}). Eseguire prima RESET_ALARM.";
                }

                State = MachineState.Run;
                return $"[{MachineCode}] Comando START accettato -> Stato: RUN.";

            case PlcCommand.Stop:
                if (State != MachineState.Alarm)
                {
                    State = MachineState.Stop;
                    return $"[{MachineCode}] Comando STOP accettato -> Stato: STOP.";
                }

                return $"[{MachineCode}] Comando STOP ignorato: macchina già ferma in ALLARME.";

            case PlcCommand.ResetAlarm:
                if (State == MachineState.Alarm)
                {
                    AlarmCode = PlcAlarmCode.None;
                    // Riporta la temperatura entro un livello sicuro prima di sbloccare in STOP
                    if (IsOverTemperature)
                    {
                        TemperatureCelsius = SetpointCelsius;
                    }

                    State = MachineState.Stop;
                    return $"[{MachineCode}] Allarme resettato -> Stato: STOP (pronta per START).";
                }

                return $"[{MachineCode}] Comando RESET_ALARM ricevuto ma nessun allarme attivo.";

            case PlcCommand.ResetCounters:
                GoodPartsCounter = 0;
                ScrapPartsCounter = 0;
                _cycleAccumulatorSeconds = 0;
                return $"[{MachineCode}] Contatori azzerati (Buoni=0, Scarti=0).";

            case PlcCommand.TriggerTestAlarm:
                State = MachineState.Alarm;
                AlarmCode = PlcAlarmCode.ManualTestAlarm;
                return $"[{MachineCode}] Allarme ALTA gravità attivato ({AlarmCode}) -> Stato: ALARM.";

            case PlcCommand.TriggerLowAlarm:
                State = MachineState.Alarm;
                AlarmCode = PlcAlarmCode.LowMaintenanceWarning;
                return $"[{MachineCode}] Allarme BASSA gravità attivato ({AlarmCode}) -> Stato: ALARM.";

            default:
                return null;
        }
    }

    /// <summary>
    /// Avanza la simulazione fisica di un passo temporale (deltaSeconds).
    /// </summary>
    public void Step(double deltaSeconds)
    {
        if (State == MachineState.Run)
        {
            // Avvicina gradualmente la temperatura al setpoint con una piccola oscillazione realistica
            decimal diff = SetpointCelsius - TemperatureCelsius;
            decimal noise = (decimal)((_random.NextDouble() - 0.48) * 1.2);
            TemperatureCelsius = Math.Round(TemperatureCelsius + (diff * 0.20m) + noise, 1);

            // Se la temperatura supera il margine di sicurezza, la macchina entra in ALLARME
            if (IsOverTemperature)
            {
                State = MachineState.Alarm;
                AlarmCode = PlcAlarmCode.OverTemperature;
                return;
            }

            // Avanzamento produzione in base al tempo ciclo configurato
            _cycleAccumulatorSeconds += deltaSeconds;
            while (_cycleAccumulatorSeconds >= _cycleTimeSeconds)
            {
                _cycleAccumulatorSeconds -= _cycleTimeSeconds;

                // ~8% di probabilità di scarto didattico per esercitare KPI/Qualità e soglia n8n
                if (_random.NextDouble() < 0.08)
                {
                    ScrapPartsCounter = unchecked((ushort)(ScrapPartsCounter + 1));
                }
                else
                {
                    GoodPartsCounter = unchecked((ushort)(GoodPartsCounter + 1));
                }
            }
        }
        else
        {
            // In STOP o ALARM non si producono pezzi e la macchina si raffredda verso temperatura ambiente
            decimal coolingStep = (TemperatureCelsius - AmbientTemperature) * 0.08m;
            TemperatureCelsius = Math.Round(Math.Max(AmbientTemperature, TemperatureCelsius - coolingStep), 1);
            _cycleAccumulatorSeconds = 0;
        }
    }

    public PlcMachineSnapshot CreateSnapshot() => new(
        MachineCode: MachineCode,
        UnitId: UnitId,
        State: State,
        GoodPartsCounter: GoodPartsCounter,
        ScrapPartsCounter: ScrapPartsCounter,
        TemperatureCelsius: TemperatureCelsius,
        SetpointCelsius: SetpointCelsius,
        AlarmCode: AlarmCode,
        IsRunningCoil: State == MachineState.Run,
        HasAlarmCoil: State == MachineState.Alarm,
        OverTemperatureCoil: IsOverTemperature,
        TimestampUtc: DateTime.UtcNow);
}

