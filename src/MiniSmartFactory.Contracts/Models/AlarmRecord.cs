namespace MiniSmartFactory.Contracts.Models;

/// <summary>
/// Record storico o attivo di un allarme letto dalla vista dbo.vw_StoricoAllarmi.
/// </summary>
public sealed class AlarmRecord
{
    public long Id { get; set; }
    public int IdMacchina { get; set; }
    public string CodiceMacchina { get; set; } = string.Empty;
    public string NomeMacchina { get; set; } = string.Empty;
    public string CodiceAllarme { get; set; } = string.Empty;
    public string Descrizione { get; set; } = string.Empty;
    public string Gravita { get; set; } = string.Empty;
    public string Stato { get; set; } = string.Empty;
    public DateTime DataInizio { get; set; }
    public DateTime? DataFine { get; set; }
}

