namespace MiniSmartFactory.Contracts.Notifications;

/// <summary>
/// Payload JSON essenziale inviato dal MES Worker al webhook n8n per allarmi gravi o soglie scarto.
/// Non include mai credenziali, connection string o dati non necessari.
/// </summary>
public sealed record WebhookEventPayload(
    string EventId,
    string EventType,
    string MachineCode,
    string? OrderCode,
    string EventCode,
    string Severity,
    string Message,
    DateTime TimestampUtc);

/// <summary>
/// Record della tabella dbo.NotificheOutbox per invii affidabili e idempotenti.
/// </summary>
public sealed class OutboxNotificationRecord
{
    public long Id { get; set; }
    public string TipoEvento { get; set; } = string.Empty;
    public string ChiaveIdempotenza { get; set; } = string.Empty;
    public string PayloadJson { get; set; } = string.Empty;
    public string Stato { get; set; } = string.Empty;
    public int Tentativi { get; set; }
    public string? UltimoErrore { get; set; }
    public DateTime CreatoIl { get; set; }
    public DateTime? InviatoIl { get; set; }
}

