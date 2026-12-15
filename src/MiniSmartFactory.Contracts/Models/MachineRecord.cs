namespace MiniSmartFactory.Contracts.Models;

/// <summary>
/// Rappresenta una macchina censita nella tabella dbo.Macchine.
/// </summary>
public sealed class MachineRecord
{
    public int Id { get; set; }
    public string Codice { get; set; } = string.Empty;
    public string Nome { get; set; } = string.Empty;
    public string Tipo { get; set; } = string.Empty;
    public decimal SetpointDefault { get; set; }
    public decimal TempoCicloIdealeSec { get; set; }
    public bool Attiva { get; set; }
    public DateTime CreataIl { get; set; }
}

