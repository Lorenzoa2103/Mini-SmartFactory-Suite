namespace MiniSmartFactory.Contracts.Models;

/// <summary>
/// Dati in ingresso per chiamare la Stored Procedure dbo.sp_RegistraProduzione.
/// </summary>
public sealed record ProductionRegistrationRequest(
    int IdMacchina,
    int? IdOrdine,
    int DeltaPezziBuoni,
    int DeltaPezziScarti,
    decimal Temperatura,
    MachineState StatoMacchina);

/// <summary>
/// Esito restituito dopo l'esecuzione di dbo.sp_RegistraProduzione.
/// </summary>
public sealed record ProductionRegistrationResult(bool OrdineCompletato);

