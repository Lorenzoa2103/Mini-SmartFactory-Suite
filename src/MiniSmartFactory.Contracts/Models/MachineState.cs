namespace MiniSmartFactory.Contracts.Models;

/// <summary>
/// Stato operativo standard di una macchina di linea.
/// I valori numerici (0, 1, 2) sono condivisi tra SQL Server, Modbus TCP, MES e HMI.
/// </summary>
public enum MachineState : byte
{
    Stop = 0,
    Run = 1,
    Alarm = 2
}

