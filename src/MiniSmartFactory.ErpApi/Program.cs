using MiniSmartFactory.Contracts;

// Scheletro di baseline (Fase 0) - Nella Fase 4 aggiungeremo gli endpoint REST ERP (/api/erp/orders/...).
var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

// Endpoint minimo di diagnostica per verificare che il server HTTP risponda.
app.MapGet("/health", () => Results.Ok(new
{
    suite = SuiteDefaults.SuiteName,
    service = "MiniSmartFactory.ErpApi",
    status = "ok"
}));

app.Run();

