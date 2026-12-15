namespace MiniSmartFactory.Contracts.Erp;

/// <summary>
/// Ordine di produzione in attesa esposto da GET /api/erp/orders/pending.
/// </summary>
public sealed record ErpPendingOrderDto(
    string OrderCode,
    string ItemCode,
    string MachineCode,
    int TargetQuantity,
    DateTime CreatedAtUtc);

/// <summary>
/// Payload di consuntivo inviato dal MES Worker a POST /api/erp/orders/{orderCode}/complete.
/// </summary>
public sealed record ErpOrderCompletionRequest(
    string OrderCode,
    string MachineCode,
    int GoodParts,
    int ScrapParts,
    DateTime CompletedAtUtc);

/// <summary>
/// Risposta restituita dal mock ERP al completamento di un ordine (supporta idempotenza).
/// </summary>
public sealed record ErpOrderCompletionResponse(
    string OrderCode,
    string Status,
    bool AlreadyCompleted,
    string Message,
    DateTime ReceivedAtUtc);

