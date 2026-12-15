using MiniSmartFactory.Contracts;
using MiniSmartFactory.Contracts.Erp;
using MiniSmartFactory.ErpApi.Services;

// ============================================================================
// MiniSmartFactory.ErpApi — Mock ERP ASP.NET Core Minimal API (Fase 4)
// Espone in locale (http://localhost:5055):
//   GET  /health
//   GET  /api/erp/orders/pending
//   POST /api/erp/orders/{orderCode}/complete
//   GET  /api/erp/orders   (diagnostica completa in memoria)
// ============================================================================

var builder = WebApplication.CreateBuilder(args);

// Archivio in memoria condiviso da tutte le richieste HTTP
builder.Services.AddSingleton<InMemoryErpOrderStore>();

var app = builder.Build();

// Diagnostica base
app.MapGet("/health", () => Results.Ok(new
{
    suite = SuiteDefaults.SuiteName,
    service = "MiniSmartFactory.ErpApi",
    storage = "InMemory (temporaneo a scopo didattico)",
    status = "ok"
}));

// 1. Endpoint richiesto: ordini in attesa di lavorazione
app.MapGet("/api/erp/orders/pending", (InMemoryErpOrderStore store, ILogger<Program> logger) =>
{
    var pending = store.GetPendingOrders();
    logger.LogInformation("[ERP] Richiesta GET /api/erp/orders/pending -> restituiti {Count} ordini pendenti.", pending.Count);
    return Results.Ok(pending);
});

// 2. Endpoint richiesto: consuntivazione idempotente di un ordine completato
app.MapPost("/api/erp/orders/{orderCode}/complete", (
    string orderCode,
    ErpOrderCompletionRequest? request,
    InMemoryErpOrderStore store,
    ILogger<Program> logger) =>
{
    if (string.IsNullOrWhiteSpace(orderCode))
    {
        return Results.BadRequest(new { error = "Il parametro di percorso 'orderCode' è obbligatorio." });
    }

    if (request is null)
    {
        return Results.BadRequest(new { error = "Il corpo JSON della richiesta è obbligatorio." });
    }

    if (!string.IsNullOrWhiteSpace(request.OrderCode) &&
        !string.Equals(orderCode, request.OrderCode, StringComparison.OrdinalIgnoreCase))
    {
        return Results.BadRequest(new { error = "OrderCode nel JSON non coincide con il parametro nell'URL." });
    }

    if (string.IsNullOrWhiteSpace(request.MachineCode))
    {
        return Results.BadRequest(new { error = "MachineCode è obbligatorio." });
    }

    if (request.GoodParts < 0 || request.ScrapParts < 0)
    {
        return Results.BadRequest(new { error = "GoodParts e ScrapParts non possono essere negativi." });
    }

    var response = store.CompleteOrder(orderCode.Trim(), request);

    if (response.AlreadyCompleted)
    {
        logger.LogWarning("[ERP] Consuntivo duplicato gestito in modo idempotente per ordine {OrderCode}.", response.OrderCode);
    }
    else
    {
        logger.LogInformation(
            "[ERP] Consuntivo registrato per ordine {OrderCode} ({MachineCode}): Buoni={Good}, Scarti={Scrap}.",
            response.OrderCode,
            request.MachineCode,
            request.GoodParts,
            request.ScrapParts);
    }

    return Results.Ok(response);
});

// Endpoint di supporto per ispezionare da browser tutti gli ordini (PENDING + COMPLETED)
app.MapGet("/api/erp/orders", (InMemoryErpOrderStore store) => Results.Ok(store.GetAllOrders()));

// Endpoint di supporto per creare al volo un nuovo ordine demo pendente dal pannello Testing della HMI
app.MapPost("/api/erp/orders/demo", (
    string? machineCode,
    int? targetQuantity,
    InMemoryErpOrderStore store,
    ILogger<Program> logger) =>
{
    var created = store.CreateDemoOrder(machineCode, targetQuantity ?? 10);
    logger.LogInformation(
        "[ERP] Creato nuovo ordine demo pendente: {OrderCode} ({ItemCode}) -> {MachineCode}, target={Target}.",
        created.OrderCode,
        created.ItemCode,
        created.MachineCode,
        created.TargetQuantity);

    return Results.Ok(created);
});

app.Run();
