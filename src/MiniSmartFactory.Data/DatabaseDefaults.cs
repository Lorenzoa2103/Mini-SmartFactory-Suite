namespace MiniSmartFactory.Data;

/// <summary>
/// Convenzioni di configurazione per l'accesso al database SQL Server.
/// La connection string reale non va mai scritta nel codice: verrà letta da configurazione locale (Fase 1).
/// </summary>
public static class DatabaseDefaults
{
    public const string DefaultDatabaseName = "MiniSmartFactoryDB";
    public const string ConnectionStringName = "MiniSmartFactoryDb";
}

