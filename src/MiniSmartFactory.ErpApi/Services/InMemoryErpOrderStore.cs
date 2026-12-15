using MiniSmartFactory.Contracts;
using MiniSmartFactory.Contracts.Erp;

namespace MiniSmartFactory.ErpApi.Services;

/// <summary>
/// Archivio IN MEMORIA (temporaneo e didattico) per gli ordini ERP.
/// Al riavvio di MiniSmartFactory.ErpApi gli ordini demo ripartono dallo stato iniziale.
/// </summary>
public sealed class InMemoryErpOrderStore
{
    private readonly object _sync = new();
    private readonly Dictionary<string, ErpOrderState> _orders = new(StringComparer.OrdinalIgnoreCase);
    private int _demoSequence = 200;

    public InMemoryErpOrderStore()
    {
        var now = DateTime.UtcNow;

        // Ordini demo con target contenuti così si possono osservare scarico e consuntivo completo in ~1 minuto
        SeedOrder(new ErpOrderState
        {
            OrderCode = "ORD-ERP-101",
            ItemCode = "ART-PIASTRA-ERP1",
            MachineCode = SuiteDefaults.PressMachineCode,
            TargetQuantity = 12,
            Status = "PENDING",
            CreatedAtUtc = now.AddMinutes(-10)
        });

        SeedOrder(new ErpOrderState
        {
            OrderCode = "ORD-ERP-102",
            ItemCode = "ART-ALBERO-ERP2",
            MachineCode = SuiteDefaults.OvenMachineCode,
            TargetQuantity = 10,
            Status = "PENDING",
            CreatedAtUtc = now.AddMinutes(-8)
        });

        SeedOrder(new ErpOrderState
        {
            OrderCode = "ORD-ERP-103",
            ItemCode = "ART-FLANGIA-ERP3",
            MachineCode = SuiteDefaults.PressMachineCode,
            TargetQuantity = 15,
            Status = "PENDING",
            CreatedAtUtc = now.AddMinutes(-5)
        });
    }

    public IReadOnlyList<ErpPendingOrderDto> GetPendingOrders()
    {
        lock (_sync)
        {
            return _orders.Values
                .Where(o => string.Equals(o.Status, "PENDING", StringComparison.OrdinalIgnoreCase))
                .OrderBy(o => o.CreatedAtUtc)
                .Select(o => new ErpPendingOrderDto(
                    o.OrderCode,
                    o.ItemCode,
                    o.MachineCode,
                    o.TargetQuantity,
                    o.CreatedAtUtc))
                .ToList();
        }
    }

    public IReadOnlyList<ErpOrderState> GetAllOrders()
    {
        lock (_sync)
        {
            return _orders.Values
                .OrderBy(o => o.CreatedAtUtc)
                .Select(o => o.Clone())
                .ToList();
        }
    }

    /// <summary>
    /// Registra il consuntivo di un ordine in modo idempotente:
    /// se il consuntivo per lo stesso orderCode arriva due volte, non duplica i dati e risponde AlreadyCompleted = true.
    /// </summary>
    public ErpOrderCompletionResponse CompleteOrder(string orderCode, ErpOrderCompletionRequest request)
    {
        var now = DateTime.UtcNow;

        lock (_sync)
        {
            if (_orders.TryGetValue(orderCode, out var existing))
            {
                if (string.Equals(existing.Status, "COMPLETED", StringComparison.OrdinalIgnoreCase))
                {
                    return new ErpOrderCompletionResponse(
                        OrderCode: existing.OrderCode,
                        Status: existing.Status,
                        AlreadyCompleted: true,
                        Message: "Consuntivo già registrato in precedenza (richiesta idempotente ignorata senza duplicazioni).",
                        ReceivedAtUtc: existing.CompletedAtUtc ?? now);
                }

                existing.Status = "COMPLETED";
                existing.GoodParts = request.GoodParts;
                existing.ScrapParts = request.ScrapParts;
                existing.CompletedAtUtc = request.CompletedAtUtc == default ? now : request.CompletedAtUtc;

                return new ErpOrderCompletionResponse(
                    OrderCode: existing.OrderCode,
                    Status: existing.Status,
                    AlreadyCompleted: false,
                    Message: "Consuntivo ordine registrato correttamente nell'ERP.",
                    ReceivedAtUtc: now);
            }

            // Consente anche la consuntivazione di ordini creati localmente nel DB MES (es. ORD-2026-001)
            var externalOrder = new ErpOrderState
            {
                OrderCode = orderCode,
                ItemCode = "LOCAL-MES-ORDER",
                MachineCode = request.MachineCode,
                TargetQuantity = Math.Max(1, request.GoodParts),
                GoodParts = request.GoodParts,
                ScrapParts = request.ScrapParts,
                Status = "COMPLETED",
                CreatedAtUtc = now,
                CompletedAtUtc = request.CompletedAtUtc == default ? now : request.CompletedAtUtc
            };
            _orders[orderCode] = externalOrder;

            return new ErpOrderCompletionResponse(
                OrderCode: orderCode,
                Status: "COMPLETED",
                AlreadyCompleted: false,
                Message: "Consuntivo registrato nell'ERP (ordine originato localmente nel MES).",
                ReceivedAtUtc: now);
        }
    }

    private void SeedOrder(ErpOrderState order)
    {
        _orders[order.OrderCode] = order;
    }

    /// <summary>
    /// Crea al volo un nuovo ordine pendente demo (usato dal pannello Testing della HMI).
    /// </summary>
    public ErpPendingOrderDto CreateDemoOrder(string? machineCode = null, int targetQuantity = 10)
    {
        int clampedTarget = Math.Clamp(targetQuantity, 1, 500);
        var now = DateTime.UtcNow;

        lock (_sync)
        {
            _demoSequence++;
            string resolvedMachine = string.IsNullOrWhiteSpace(machineCode)
                ? (_demoSequence % 2 == 1 ? SuiteDefaults.PressMachineCode : SuiteDefaults.OvenMachineCode)
                : machineCode.Trim().ToUpperInvariant();

            string orderCode = $"ORD-ERP-{_demoSequence}";
            string itemCode = resolvedMachine == SuiteDefaults.PressMachineCode
                ? $"ART-PIASTRA-{_demoSequence}"
                : $"ART-ALBERO-{_demoSequence}";

            var created = new ErpOrderState
            {
                OrderCode = orderCode,
                ItemCode = itemCode,
                MachineCode = resolvedMachine,
                TargetQuantity = clampedTarget,
                Status = "PENDING",
                CreatedAtUtc = now
            };

            _orders[orderCode] = created;

            return new ErpPendingOrderDto(
                created.OrderCode,
                created.ItemCode,
                created.MachineCode,
                created.TargetQuantity,
                created.CreatedAtUtc);
        }
    }
}

public sealed class ErpOrderState
{
    public string OrderCode { get; set; } = string.Empty;
    public string ItemCode { get; set; } = string.Empty;
    public string MachineCode { get; set; } = string.Empty;
    public int TargetQuantity { get; set; }
    public int GoodParts { get; set; }
    public int ScrapParts { get; set; }
    public string Status { get; set; } = "PENDING";
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }

    public ErpOrderState Clone() => (ErpOrderState)MemberwiseClone();
}

