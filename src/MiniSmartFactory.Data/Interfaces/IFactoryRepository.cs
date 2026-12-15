using MiniSmartFactory.Contracts.Erp;
using MiniSmartFactory.Contracts.Models;

namespace MiniSmartFactory.Data.Interfaces;

/// <summary>
/// Contratto per accedere ai dati di produzione, macchine, ordini, allarmi, ERP sync e KPI OEE.
/// L'uso di un'interfaccia disaccoppia Worker e HMI dall'implementazione SQL concreta.
/// </summary>
public interface IFactoryRepository
{
    Task<string> TestConnectionAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<MachineRecord>> GetMachinesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<OrderSummaryRecord>> GetOrderSummariesAsync(CancellationToken cancellationToken = default);
    Task<OrderSummaryRecord?> GetActiveOrderForMachineAsync(int machineId, CancellationToken cancellationToken = default);
    Task<bool> UpsertPendingOrderFromErpAsync(ErpPendingOrderDto order, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<OrderSummaryRecord>> GetCompletedOrdersPendingErpSyncAsync(CancellationToken cancellationToken = default);
    Task MarkOrderErpSyncedAsync(int orderId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AlarmRecord>> GetAlarmHistoryAsync(int maxRows = 50, CancellationToken cancellationToken = default);
    Task<AlarmRecord?> GetActiveAlarmAsync(int machineId, CancellationToken cancellationToken = default);
    Task<long> OpenAlarmAsync(
        int machineId,
        string alarmCode,
        string description,
        string severity,
        CancellationToken cancellationToken = default);
    Task<int> CloseActiveAlarmsAsync(
        int machineId,
        string? alarmCode = null,
        CancellationToken cancellationToken = default);
    Task<ProductionRegistrationResult> RegisterProductionAsync(
        ProductionRegistrationRequest request,
        CancellationToken cancellationToken = default);
    Task<OeeMetrics> GetMachineOeeMetricsAsync(
        int machineId,
        int windowMinutes,
        int pollingIntervalSeconds,
        CancellationToken cancellationToken = default);
}
