namespace MiniSmartFactory.Contracts.Models;

/// <summary>
/// Riepilogo di un ordine di produzione letto dalla vista dbo.vw_RiepilogoOrdini.
/// I nomi delle proprietà coincidono con le colonne SQL per la mappatura automatica di Dapper.
/// </summary>
public sealed class OrderSummaryRecord
{
    public int IdOrdine { get; set; }
    public string CodiceOrdine { get; set; } = string.Empty;
    public string CodiceArticolo { get; set; } = string.Empty;
    public int IdMacchina { get; set; }
    public string CodiceMacchina { get; set; } = string.Empty;
    public string NomeMacchina { get; set; } = string.Empty;
    public int QuantitaTarget { get; set; }
    public int PezziBuoniTotali { get; set; }
    public int PezziScartiTotali { get; set; }
    public string StatoOrdine { get; set; } = string.Empty;
    public decimal PercentualeCompletamento { get; set; }
    public bool ConsuntivoErpInviato { get; set; }
    public DateTime CreatoIl { get; set; }
    public DateTime? IniziatoIl { get; set; }
    public DateTime? CompletatoIl { get; set; }
}

