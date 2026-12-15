using Microsoft.Data.SqlClient;

namespace MiniSmartFactory.Data;

/// <summary>
/// Factory centrale per creare connessioni SQL Server a partire dalla connection string configurata esternamente.
/// </summary>
public sealed class SqlConnectionFactory
{
    private readonly string _connectionString;

    public SqlConnectionFactory(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"Connection string '{DatabaseDefaults.ConnectionStringName}' non configurata. " +
                "Impostala tramite User Secrets in Visual Studio (tasto destro sul progetto -> Gestisci segreti utente) " +
                "oppure tramite la variabile d'ambiente ConnectionStrings__MiniSmartFactoryDb.");
        }

        _connectionString = connectionString;
    }

    public SqlConnection CreateConnection() => new(_connectionString);
}

