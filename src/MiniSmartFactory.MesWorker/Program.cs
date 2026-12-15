using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MiniSmartFactory.Contracts;
using MiniSmartFactory.Data;
using MiniSmartFactory.Data.Interfaces;
using MiniSmartFactory.Data.Repositories;
using MiniSmartFactory.MesWorker;
using MiniSmartFactory.MesWorker.Options;
using MiniSmartFactory.MesWorker.Services;
using Serilog;

// ============================================================================
// MiniSmartFactory.MesWorker — Worker Service MES (Fasi 3 e 4)
// Usa --test-delta per eseguire il test unitario integrato su CounterDeltaCalculator.
// ============================================================================

if (args.Contains("--test-delta", StringComparer.OrdinalIgnoreCase))
{
    Environment.ExitCode = RunCounterDeltaSelfTest();
    return;
}

// 1. Crea il Generic Host (.NET) e carica configurazioni in ordine di priorità crescente:
//    appsettings.json -> appsettings.Local.json (ignorato da Git) -> User Secrets -> Variabili d'ambiente
var builder = Host.CreateApplicationBuilder(args);

builder.Configuration
    .AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false)
    .AddUserSecrets<Program>(optional: true)
    .AddEnvironmentVariables();

// 2. Configura Serilog (console + file rotante giornaliero nella cartella relativa all'eseguibile)
var workerOptions = builder.Configuration
    .GetSection(MesWorkerOptions.SectionName)
    .Get<MesWorkerOptions>() ?? new MesWorkerOptions();

string logPath = Path.IsPathRooted(workerOptions.LogFilePath)
    ? workerOptions.LogFilePath
    : Path.Combine(AppContext.BaseDirectory, workerOptions.LogFilePath);

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}")
    .WriteTo.File(logPath, rollingInterval: RollingInterval.Day)
    .CreateLogger();

try
{
    Log.Information("Avvio {SuiteName} — MES Worker (log su file: {LogPath})", SuiteDefaults.SuiteName, logPath);

    // 3. Supporto Windows Service (trasparente quando eseguito in console, attivo quando registrato in Windows)
    builder.Services.AddWindowsService(options =>
    {
        options.ServiceName = "MiniSmartFactory.MesWorker";
    });

    // 4. Collega Serilog al sistema di logging del Generic Host
    builder.Services.AddSerilog(Log.Logger, dispose: true);

    // 5. Registra opzioni e servizi nel contenitore Dependency Injection
    builder.Services.Configure<MesWorkerOptions>(builder.Configuration.GetSection(MesWorkerOptions.SectionName));

    string? connectionString = builder.Configuration.GetConnectionString(DatabaseDefaults.ConnectionStringName);
    if (string.IsNullOrWhiteSpace(connectionString))
    {
        Log.Fatal(
            "Connection string '{Name}' mancante! Configurala in appsettings.Local.json (ignorato da Git), User Secrets o variabile d'ambiente ConnectionStrings__{Name}.",
            DatabaseDefaults.ConnectionStringName,
            DatabaseDefaults.ConnectionStringName);
        Environment.ExitCode = 1;
        return;
    }

    builder.Services.AddSingleton(new SqlConnectionFactory(connectionString));
    builder.Services.AddSingleton<IFactoryRepository, SqlFactoryRepository>();
    builder.Services.AddSingleton<ModbusPlcClient>();
    builder.Services.AddSingleton<ErpApiClient>();
    builder.Services.AddHostedService<MesPollingWorker>();

    using IHost host = builder.Build();
    await host.RunAsync();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Il MES Worker è terminato in modo imprevisto.");
    Environment.ExitCode = 1;
}
finally
{
    await Log.CloseAndFlushAsync();
}

static int RunCounterDeltaSelfTest()
{
    Console.WriteLine("=== Self-Test CounterDeltaCalculator (Fase 3.1) ===");

    // 1. Prima lettura: baseline, delta = 0
    var r1 = CounterDeltaCalculator.Calculate(null, 42);
    Assert(r1 is { Delta: 0, IsBaselineInitialization: true, WasReset: false, WasRollover: false }, "Prima lettura non corretta");

    // 2. Incremento normale: 42 -> 47 => +5
    var r2 = CounterDeltaCalculator.Calculate(42, 47);
    Assert(r2 is { Delta: 5, IsBaselineInitialization: false, WasReset: false, WasRollover: false }, "Incremento normale non corretto");

    // 3. Nessun cambiamento: 47 -> 47 => 0
    var r3 = CounterDeltaCalculator.Calculate(47, 47);
    Assert(r3 is { Delta: 0, WasReset: false, WasRollover: false }, "Stabilità contatore non corretta");

    // 4. Reset manuale: 47 -> 0 => delta = 0, WasReset = true (mai negativo!)
    var r4 = CounterDeltaCalculator.Calculate(47, 0);
    Assert(r4 is { Delta: 0, WasReset: true, WasRollover: false }, "Reset contatore non gestito correttamente");

    // 5. Rollover 16-bit: 65534 -> 3 => (65535 - 65534) + 1 + 3 = 5
    var r5 = CounterDeltaCalculator.Calculate(65534, 3);
    Assert(r5 is { Delta: 5, WasReset: false, WasRollover: true }, $"Rollover 16-bit atteso 5, ottenuto {r5.Delta}");

    Console.ForegroundColor = ConsoleColor.Green;
    Console.WriteLine("[OK] Tutti i 5 casi di CounterDeltaCalculator (baseline, incremento, stabile, reset, rollover 16-bit) SUPERATI!");
    Console.ResetColor();
    return 0;

    static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
