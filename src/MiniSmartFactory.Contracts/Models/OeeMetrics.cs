namespace MiniSmartFactory.Contracts.Models;

/// <summary>
/// Metriche KPI / OEE calcolate su una finestra temporale recente a partire da dbo.LogProduzione.
/// I valori sono frazioni tra 0 e 1 (null se il denominatore è zero o i campioni mancano).
/// </summary>
public sealed record OeeMetrics(
    string MachineCode,
    int WindowMinutes,
    int TotalSamples,
    int RunSamples,
    int GoodParts,
    int ScrapParts,
    decimal? Availability,
    decimal? Performance,
    decimal? Quality,
    decimal? Oee,
    string AssumptionsNote)
{
    public int TotalParts => GoodParts + ScrapParts;

    public static string FormatPercent(decimal? fraction) =>
        fraction.HasValue ? $"{fraction.Value * 100m:F1}%" : "N/D";
}

