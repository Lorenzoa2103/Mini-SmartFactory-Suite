using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using MiniSmartFactory.Contracts.Models;
using MiniSmartFactory.Data.Interfaces;

namespace MiniSmartFactory.Data.Repositories;

/// <summary>
/// Implementazione SQL Server del repository MES/HMI.
/// Usa Dapper per letture concise e ADO.NET tipizzato per la Stored Procedure con parametro OUTPUT.
/// </summary>
public sealed class SqlFactoryRepository : IFactoryRepository
{
    private readonly SqlConnectionFactory _connectionFactory;

    public SqlFactoryRepository(SqlConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
    }

    public async Task<string> TestConnectionAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _connectionFactory.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var command = new CommandDefinition(
            commandText: "SELECT DB_NAME();",
            cancellationToken: cancellationToken);

        var databaseName = await connection.ExecuteScalarAsync<string>(command);
        return databaseName ?? string.Empty;
    }

    public async Task<IReadOnlyList<MachineRecord>> GetMachinesAsync(CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT Id, Codice, Nome, Tipo, SetpointDefault, TempoCicloIdealeSec, Attiva, CreataIl
            FROM dbo.Macchine
            ORDER BY Id;
            """;

        await using var connection = _connectionFactory.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var command = new CommandDefinition(sql, cancellationToken: cancellationToken);
        var rows = await connection.QueryAsync<MachineRecord>(command);
        return rows.AsList();
    }

    public async Task<IReadOnlyList<OrderSummaryRecord>> GetOrderSummariesAsync(CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT
                IdOrdine, CodiceOrdine, CodiceArticolo, IdMacchina, CodiceMacchina, NomeMacchina,
                QuantitaTarget, PezziBuoniTotali, PezziScartiTotali, StatoOrdine,
                PercentualeCompletamento, ConsuntivoErpInviato, CreatoIl, IniziatoIl, CompletatoIl
            FROM dbo.vw_RiepilogoOrdini
            ORDER BY IdOrdine;
            """;

        await using var connection = _connectionFactory.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var command = new CommandDefinition(sql, cancellationToken: cancellationToken);
        var rows = await connection.QueryAsync<OrderSummaryRecord>(command);
        return rows.AsList();
    }

    public async Task<IReadOnlyList<AlarmRecord>> GetAlarmHistoryAsync(
        int maxRows = 50,
        CancellationToken cancellationToken = default)
    {
        if (maxRows <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxRows), "maxRows deve essere maggiore di zero.");
        }

        const string sql = """
            SELECT TOP (@MaxRows)
                Id, IdMacchina, CodiceMacchina, NomeMacchina, CodiceAllarme,
                Descrizione, Gravita, Stato, DataInizio, DataFine
            FROM dbo.vw_StoricoAllarmi
            ORDER BY DataInizio DESC, Id DESC;
            """;

        await using var connection = _connectionFactory.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var command = new CommandDefinition(
            commandText: sql,
            parameters: new { MaxRows = maxRows },
            cancellationToken: cancellationToken);

        var rows = await connection.QueryAsync<AlarmRecord>(command);
        return rows.AsList();
    }

    public async Task<ProductionRegistrationResult> RegisterProductionAsync(
        ProductionRegistrationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        await using var connection = _connectionFactory.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        await using var command = new SqlCommand("dbo.sp_RegistraProduzione", connection)
        {
            CommandType = CommandType.StoredProcedure
        };

        // Parametri tipizzati espliciti: proteggono da SQL injection e rispettano i tipi della Stored Procedure.
        command.Parameters.Add("@IdMacchina", SqlDbType.Int).Value = request.IdMacchina;
        command.Parameters.Add("@IdOrdine", SqlDbType.Int).Value = (object?)request.IdOrdine ?? DBNull.Value;
        command.Parameters.Add("@DeltaPezziBuoni", SqlDbType.Int).Value = request.DeltaPezziBuoni;
        command.Parameters.Add("@DeltaPezziScarti", SqlDbType.Int).Value = request.DeltaPezziScarti;

        var tempParam = command.Parameters.Add("@Temperatura", SqlDbType.Decimal);
        tempParam.Precision = 6;
        tempParam.Scale = 2;
        tempParam.Value = request.Temperatura;

        command.Parameters.Add("@StatoMacchina", SqlDbType.TinyInt).Value = (byte)request.StatoMacchina;

        var outputCompleted = new SqlParameter("@OrdineCompletato", SqlDbType.Bit)
        {
            Direction = ParameterDirection.Output
        };
        command.Parameters.Add(outputCompleted);

        await command.ExecuteNonQueryAsync(cancellationToken);

        bool ordineCompletato = outputCompleted.Value is bool value && value;
        return new ProductionRegistrationResult(ordineCompletato);
    }
}

