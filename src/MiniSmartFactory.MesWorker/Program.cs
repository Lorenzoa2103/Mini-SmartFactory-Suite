using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MiniSmartFactory.Contracts;
using MiniSmartFactory.Contracts.Notifications;
using MiniSmartFactory.Data;
using MiniSmartFactory.Data.Interfaces;
using MiniSmartFactory.Data.Repositories;
using MiniSmartFactory.MesWorker;
using MiniSmartFactory.MesWorker.Options;
using MiniSmartFactory.MesWorker.Services;
using Serilog;

// ============================================================================
// MiniSmartFactory.MesWorker — Worker Service MES (Fasi 3, 4 e 6)
// Flag diagnostici integrati:
//   --test-delta   : testa CounterDeltaCalculator (baseline, incremento, reset, rollover 16-bit)
//   --test-webhook : testa N8nWebhookClient contro un ricevitore HTTP locale temporaneo
// ============================================================================

if (args.Contains("--test-delta", StringComparer.OrdinalIgnoreCase))
{
    Environment.ExitCode = RunCounterDeltaSelfTest();
    return;
}

if (args.Contains("--test-webhook", StringComparer.OrdinalIgnoreCase))
{
    Environment.ExitCode = await RunWebhookSelfTestAsync();
    return;
}

// 1. Crea il Generic Host (.NET) con ContentRootPath = cartella dell'eseguibile (funziona da qualsiasi directory e come Windows Service)
//    e carica configurazioni in ordine di priorità crescente:
//    appsettings.json -> appsettings.Local.json (ignorato da Git) -> User Secrets -> Variabili d'ambiente
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});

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
    builder.Services.AddSingleton<N8nWebhookClient>();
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

    var r1 = CounterDeltaCalculator.Calculate(null, 42);
    Assert(r1 is { Delta: 0, IsBaselineInitialization: true, WasReset: false, WasRollover: false }, "Prima lettura non corretta");

    var r2 = CounterDeltaCalculator.Calculate(42, 47);
    Assert(r2 is { Delta: 5, IsBaselineInitialization: false, WasReset: false, WasRollover: false }, "Incremento normale non corretto");

    var r3 = CounterDeltaCalculator.Calculate(47, 47);
    Assert(r3 is { Delta: 0, WasReset: false, WasRollover: false }, "Stabilità contatore non corretta");

    var r4 = CounterDeltaCalculator.Calculate(47, 0);
    Assert(r4 is { Delta: 0, WasReset: true, WasRollover: false }, "Reset contatore non gestito correttamente");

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

static async Task<int> RunWebhookSelfTestAsync()
{
    Console.WriteLine("=== Self-Test N8nWebhookClient (Fase 6) ===");

    const string testPrefix = "http://127.0.0.1:5099/webhook/smartfactory-events/";
    const string testToken = "demo-local-token";

    using var listener = new HttpListener();
    listener.Prefixes.Add(testPrefix);
    listener.Start();

    string? receivedBody = null;
    string? receivedToken = null;

    var serverTask = Task.Run(async () =>
    {
        var context = await listener.GetContextAsync();
        receivedToken = context.Request.Headers["X-Webhook-Token"];
        using (var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8))
        {
            receivedBody = await reader.ReadToEndAsync();
        }

        byte[] reply = Encoding.UTF8.GetBytes("{\"received\":true}");
        context.Response.StatusCode = 200;
        context.Response.ContentType = "application/json";
        await context.Response.OutputStream.WriteAsync(reply);
        context.Response.Close();
    });

    try
    {
        var opts = Microsoft.Extensions.Options.Options.Create(new MesWorkerOptions
        {
            N8nWebhookUrl = testPrefix,
            N8nWebhookToken = testToken,
            N8nTimeoutSeconds = 3
        });

        using var client = new N8nWebhookClient(opts);
        var payload = new WebhookEventPayload(
            EventId: "ALARM:999",
            EventType: "N8N_ALARM",
            MachineCode: SuiteDefaults.PressMachineCode,
            OrderCode: "ORD-ERP-101",
            EventCode: "ALM_102",
            Severity: "ALTA",
            Message: "Test ricezione webhook locale",
            TimestampUtc: DateTime.UtcNow);

        string json = JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });

        await client.SendRawJsonAsync(json, CancellationToken.None);
        await serverTask;

        if (receivedToken != testToken)
        {
            throw new InvalidOperationException("Header X-Webhook-Token non ricevuto correttamente.");
        }

        if (string.IsNullOrWhiteSpace(receivedBody) || !receivedBody.Contains("\"eventId\":\"ALARM:999\"", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Payload JSON inatteso: {receivedBody}");
        }

        Console.WriteLine($"  [TEST 1] Webhook ricevuto con 200 OK e token valido -> {receivedBody}");

        // Verifica anche il caso n8n offline: deve lanciare HttpRequestException gestibile senza crashare
        listener.Stop();
        bool caughtOffline = false;
        try
        {
            await client.SendRawJsonAsync(json, CancellationToken.None);
        }
        catch (HttpRequestException)
        {
            caughtOffline = true;
        }

        if (!caughtOffline)
        {
            throw new InvalidOperationException("Con endpoint chiuso doveva generare HttpRequestException.");
        }

        Console.WriteLine("  [TEST 2] Endpoint chiuso gestito pulitamente con HttpRequestException (nessun blocco del Worker).");
        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine("[OK] Self-test webhook n8n SUPERATO!");
        Console.ResetColor();
        return 0;
    }
    catch (Exception ex)
    {
        Console.ForegroundColor = ConsoleColor.Red;
        Console.WriteLine($"[FAIL] Self-test webhook fallito: {ex.Message}");
        Console.ResetColor();
        return 1;
    }
    finally
    {
        if (listener.IsListening)
        {
            listener.Stop();
        }
    }
}
