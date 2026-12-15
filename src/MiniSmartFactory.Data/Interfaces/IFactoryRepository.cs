using MiniSmartFactory.Contracts.Models;

namespace MiniSmartFactory.Data.Interfaces;

/// <summary>
/// Contratto per accedere ai dati di produzione, macchine e allarmi.
/// L'uso di un'interfaccia disaccoppia Worker e HMI dall'implementazione SQL concreta.
/// </summary>
public interface IFactoryRepository
{
    Task<string> TestConnectionAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<MachineRecord>> GetMachinesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<OrderSummaryRecord>> GetOrderSummariesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AlarmRecord>> GetAlarmHistoryAsync(int maxRows = 50, CancellationToken cancellationToken = default);
    Task<ProductionRegistrationResult> RegisterProductionAsync(
        ProductionRegistrationRequest request,
        CancellationToken cancellationToken = default);
}

