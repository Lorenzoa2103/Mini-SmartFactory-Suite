namespace MiniSmartFactory.Contracts.Modbus;

/// <summary>
/// Comandi momentanei inviabili da HMI o client di test tramite il registro CommandRegister (indirizzo 6).
/// Il PLC esegue il comando e riporta automaticamente il registro a 0 (None).
/// </summary>
public enum PlcCommand : ushort
{
    None = 0,
    Start = 1,
    Stop = 2,
    ResetAlarm = 3,
    ResetCounters = 4,
    TriggerTestAlarm = 5,
    TriggerLowAlarm = 6
}

/// <summary>
/// Codici allarme numerici esposti dal PLC sul registro AlarmCodeRegister (indirizzo 4).
/// </summary>
public enum PlcAlarmCode : ushort
{
    None = 0,
    OverTemperature = 101,
    ManualTestAlarm = 102,
    LowMaintenanceWarning = 103
}

/// <summary>
/// Contratto condiviso della mappa registri e coil Modbus TCP (offset 0-based).
/// Condiviso da PlcSimulator (server), MesWorker (client polling) e HmiWpf (client comandi).
/// </summary>
public static class ModbusMap
{
    // Identificatori unità Modbus (Unit ID) sulla porta locale 5020
    public const byte PressUnitId = 1; // PRESSA_01
    public const byte OvenUnitId = 2;  // FORNO_01

    // Holding Registers (16-bit, indirizzi 0-based)
    public const int StateRegister = 0;           // 0=STOP, 1=RUN, 2=ALARM
    public const int GoodPartsRegister = 1;       // Contatore cumulativo pezzi buoni (ushort)
    public const int ScrapPartsRegister = 2;      // Contatore cumulativo pezzi scarti (ushort)
    public const int TemperatureX10Register = 3;  // Temperatura reale * 10 (es. 1854 = 185.4 °C)
    public const int AlarmCodeRegister = 4;       // Codice PlcAlarmCode (0 = nessun allarme)
    public const int SetpointX10Register = 5;     // Setpoint temperatura * 10 (R/W)
    public const int CommandRegister = 6;         // Comando momentaneo PlcCommand (R/W, azzerato dal PLC)
    public const int HoldingRegisterCount = 7;

    // Coils (1-bit, indirizzi 0-based, sola lettura logica verso il client)
    public const int IsRunningCoil = 0;           // true se State == RUN
    public const int HasAlarmCoil = 1;            // true se State == ALARM
    public const int OverTemperatureCoil = 2;     // true se Temperatura > Setpoint + margine allarme
    public const int CoilCount = 3;

    // Scala temperatura condivisa (decimi di grado °C)
    public const decimal TemperatureScale = 10m;

    public static decimal FromRawTemperatureX10(short rawValue) => rawValue / TemperatureScale;

    public static short ToRawTemperatureX10(decimal temperatureCelsius) =>
        (short)Math.Clamp(Math.Round(temperatureCelsius * TemperatureScale, MidpointRounding.AwayFromZero), -32768m, 32767m);

    public static byte GetUnitIdForMachine(string machineCode) => machineCode switch
    {
        SuiteDefaults.PressMachineCode => PressUnitId,
        SuiteDefaults.OvenMachineCode => OvenUnitId,
        _ => throw new ArgumentOutOfRangeException(nameof(machineCode), $"Macchina non mappata in ModbusMap: {machineCode}")
    };

    public static (string Code, string Description, string Severity) DescribeAlarm(PlcAlarmCode alarmCode) => alarmCode switch
    {
        PlcAlarmCode.OverTemperature => ("ALM_101", "Sovratemperatura oltre soglia di sicurezza", "CRITICA"),
        PlcAlarmCode.ManualTestAlarm => ("ALM_102", "Allarme grave di collaudo attivato da operatore", "ALTA"),
        PlcAlarmCode.LowMaintenanceWarning => ("ALM_103", "Avviso manutenzione filtro/lubrificazione (gravità bassa)", "BASSA"),
        _ => ("NONE", "Nessun allarme attivo", "BASSA")
    };
}
