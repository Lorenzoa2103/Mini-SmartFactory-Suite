using Microsoft.Extensions.Configuration;
using MiniSmartFactory.Contracts;
using MiniSmartFactory.Contracts.Models;
using MiniSmartFactory.Data;
using MiniSmartFactory.Data.Interfaces;
using MiniSmartFactory.Data.Repositories;

// ============================================================================
// Verifica Sottofase 1.2: caricamento sicuro della connection string e test DAL
// (Nella Fase 3 questo file diventerà il Generic Host del Worker Service MES)
// ============================================================================

var configuration = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false)
    // User Secrets: file locale gestito da Visual Studio fuori dalla cartella Git
    .AddUserSecrets<Program>(optional: true)
    // Variabili d'ambiente: hanno precedenza massima (es. ConnectionStrings__MiniSmartFactoryDb)
    .AddEnvironmentVariables()
    .Build();

string? connectionString = configuration.GetConnectionString(DatabaseDefaults.ConnectionStringName);

Console.WriteLine($"=== {SuiteDefaults.SuiteName} — Verifica Data Access Layer (Fase 1.2) ===");
Console.WriteLine();

if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.ForegroundColor = ConsoleColor.Yellow;
    Console.WriteLine($"[ATTENZIONE] Connection string '{DatabaseDefaults.ConnectionStringName}' non trovata.");
    Console.ResetColor();
    Console.WriteLine("Configurala in Visual Studio senza salvarla in Git:");
    Console.WriteLine("  1. In Esplora soluzioni fai tasto destro su MiniSmartFactory.MesWorker");
    Console.WriteLine("  2. Clicca 'Gestisci segreti utente' (Manage User Secrets)");
    Console.WriteLine("  3. Incolla:");
    Console.WriteLine("     {");
    Console.WriteLine("       \"ConnectionStrings\": {");
    Console.WriteLine("         \"MiniSmartFactoryDb\": \"Server=localhost;Database=MiniSmartFactoryDB;Trusted_Connection=True;TrustServerCertificate=True;\"");
    Console.WriteLine("       }");
    Console.WriteLine("     }");
    return;
}

try
{
    var connectionFactory = new SqlConnectionFactory(connectionString);
    IFactoryRepository repository = new SqlFactoryRepository(connectionFactory);

    // 1. Test connessione
    string dbName = await repository.TestConnectionAsync();
    Console.WriteLine($"[OK] Connesso con successo al database SQL Server: {dbName}");

    // 2. Lettura macchine (Dapper)
    var machines = await repository.GetMachinesAsync();
    Console.WriteLine($"\n--- Macchine ({machines.Count}) ---");
    foreach (var machine in machines)
    {
        Console.WriteLine($"  #{machine.Id} | {machine.Codice,-10} | {machine.Nome,-22} | Setpoint: {machine.SetpointDefault:F1} °C | Ciclo ideale: {machine.TempoCicloIdealeSec:F1} s");
    }

    // 3. Lettura ordini (Dapper su vista vw_RiepilogoOrdini)
    var orders = await repository.GetOrderSummariesAsync();
    Console.WriteLine($"\n--- Riepilogo Ordini ({orders.Count}) ---");
    foreach (var order in orders)
    {
        Console.WriteLine($"  {order.CodiceOrdine} | {order.CodiceMacchina,-10} | {order.StatoOrdine,-11} | Buoni: {order.PezziBuoniTotali}/{order.QuantitaTarget} ({order.PercentualeCompletamento:F1}%) | Scarti: {order.PezziScartiTotali}");
    }

    // 4. Lettura storico allarmi (Dapper su vista vw_StoricoAllarmi)
    var alarms = await repository.GetAlarmHistoryAsync(maxRows: 10);
    Console.WriteLine($"\n--- Storico Allarmi ({alarms.Count}) ---");
    foreach (var alarm in alarms)
    {
        Console.WriteLine($"  #{alarm.Id} | {alarm.CodiceMacchina,-10} | {alarm.CodiceAllarme,-12} | {alarm.Gravita,-8} | {alarm.Stato,-10} | {alarm.Descrizione}");
    }

    // 5. Test opzionale scrittura Stored Procedure solo se passato l'argomento --test-write
    if (args.Contains("--test-write", StringComparer.OrdinalIgnoreCase))
    {
        var pressa = machines.FirstOrDefault(m => m.Codice == SuiteDefaults.PressMachineCode);
        var ordinePressa = orders.FirstOrDefault(o => o.CodiceMacchina == SuiteDefaults.PressMachineCode && o.StatoOrdine != "COMPLETED");

        if (pressa is not null)
        {
            Console.WriteLine("\n--- Test scrittura Stored Procedure sp_RegistraProduzione (--test-write) ---");
            var request = new ProductionRegistrationRequest(
                IdMacchina: pressa.Id,
                IdOrdine: ordinePressa?.IdOrdine,
                DeltaPezziBuoni: 2,
                DeltaPezziScarti: 0,
                Temperatura: 65.20m,
                StatoMacchina: MachineState.Run);

            var result = await repository.RegisterProductionAsync(request);
            Console.WriteLine($"[OK] Registrati +2 pezzi buoni su {pressa.Codice}. Ordine completato? {(result.OrdineCompletato ? "SI" : "NO")}");
        }
    }
    else
    {
        Console.WriteLine("\nSuggerimento: esegui con --test-write per provare anche la scrittura via sp_RegistraProduzione.");
    }
}
catch (Exception ex)
{
    Console.ForegroundColor = ConsoleColor.Red;
    Console.WriteLine($"[ERRORE SQL] {ex.Message}");
    Console.ResetColor();
}
