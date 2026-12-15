using MiniSmartFactory.Contracts.Models;

namespace MiniSmartFactory.Contracts.Modbus;

/// <summary>
/// Fotografia istantanea dei dati letti da una macchina PLC via Modbus TCP.
/// </summary>
public sealed record PlcMachineSnapshot(
    string MachineCode,
    byte UnitId,
    MachineState State,
    ushort GoodPartsCounter,
    ushort ScrapPartsCounter,
    decimal TemperatureCelsius,
    decimal SetpointCelsius,
    PlcAlarmCode AlarmCode,
    bool IsRunningCoil,
    bool HasAlarmCoil,
    bool OverTemperatureCoil,
    DateTime TimestampUtc);

