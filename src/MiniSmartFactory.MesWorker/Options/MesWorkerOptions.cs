using MiniSmartFactory.Contracts;

namespace MiniSmartFactory.MesWorker.Options;

/// <summary>
/// Opzioni di configurazione del Worker MES mappate dalla sezione "MesWorker" di appsettings.json.
/// URL e token privati di n8n vanno configurati solo in appsettings.Local.json o variabili d'ambiente.
/// </summary>
public sealed class MesWorkerOptions
{
    public const string SectionName = "MesWorker";

    public string PlcHost { get; set; } = SuiteDefaults.DefaultPlcHost;
    public int PlcPort { get; set; } = SuiteDefaults.DefaultPlcPort;
    public int PollingIntervalSeconds { get; set; } = 2;
    public int InitialReconnectDelaySeconds { get; set; } = 2;
    public int MaxReconnectDelaySeconds { get; set; } = 15;
    public int OeeWindowMinutes { get; set; } = 10;
    public int OeeLogEveryCycles { get; set; } = 5;
    public string LogFilePath { get; set; } = "logs/mes_worker_.log";

    // Impostazioni integrazione HTTP verso MiniSmartFactory.ErpApi (Fase 4)
    public string ErpBaseUrl { get; set; } = "http://localhost:5055";
    public int ErpTimeoutSeconds { get; set; } = 5;
    public int ErpMaxRetries { get; set; } = 3;
    public int ErpSyncEveryCycles { get; set; } = 5;

    // Impostazioni notifiche Webhook n8n (Fase 6)
    public string N8nWebhookUrl { get; set; } = string.Empty;
    public string N8nWebhookToken { get; set; } = string.Empty;
    public int N8nTimeoutSeconds { get; set; } = 5;
    public int N8nMaxAttempts { get; set; } = 5;
    public decimal ScrapAlertThreshold { get; set; } = 0.15m; // 15%
    public int ScrapAlertMinParts { get; set; } = 10;
    public int ScrapAlertCooldownMinutes { get; set; } = 5;
}
