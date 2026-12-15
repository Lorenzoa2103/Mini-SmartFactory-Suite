namespace MiniSmartFactory.Contracts;

/// <summary>
/// Costanti condivise tra tutti i componenti della suite Mini-SmartFactory.
/// Qui vivranno anche modelli dati, enum, mappa registri Modbus e DTO ERP.
/// </summary>
public static class SuiteDefaults
{
    public const string SuiteName = "Mini-SmartFactory Suite";
    public const string DefaultPlcHost = "127.0.0.1";
    public const int DefaultPlcPort = 5020;
    public const string PressMachineCode = "PRESSA_01";
    public const string OvenMachineCode = "FORNO_01";
}

