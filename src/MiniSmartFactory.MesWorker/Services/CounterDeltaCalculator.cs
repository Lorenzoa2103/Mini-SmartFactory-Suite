namespace MiniSmartFactory.MesWorker.Services;

/// <summary>
/// Esito del calcolo delta tra due letture successive di un contatore PLC a 16 bit (ushort: 0..65535).
/// </summary>
public sealed record CounterDeltaResult(
    int Delta,
    bool IsBaselineInitialization,
    bool WasReset,
    bool WasRollover);

/// <summary>
/// Calcola in modo deterministico e verificabile la variazione di un contatore cumulativo PLC a 16 bit.
/// Gestisce prima lettura, incremento normale, rollover 65535 -> 0 e azzeramento manuale/riavvio PLC.
/// </summary>
public static class CounterDeltaCalculator
{
    // Soglie esplicite per distinguere un rollover 16-bit autentico da un reset del contatore.
    private const ushort RolloverHighThreshold = 65000;
    private const ushort RolloverLowThreshold = 500;

    public static CounterDeltaResult Calculate(ushort? previousValue, ushort currentValue)
    {
        // Alla prima lettura non inventiamo pezzi pregressi: fissiamo solo il punto di partenza.
        if (!previousValue.HasValue)
        {
            return new CounterDeltaResult(
                Delta: 0,
                IsBaselineInitialization: true,
                WasReset: false,
                WasRollover: false);
        }

        ushort prev = previousValue.Value;

        if (currentValue >= prev)
        {
            return new CounterDeltaResult(
                Delta: currentValue - prev,
                IsBaselineInitialization: false,
                WasReset: false,
                WasRollover: false);
        }

        // Il contatore è diminuito: controlliamo se è un rollover 16-bit (es. 65534 -> 2 => delta = 4).
        if (prev >= RolloverHighThreshold && currentValue <= RolloverLowThreshold)
        {
            int rolloverDelta = (ushort.MaxValue - prev) + 1 + currentValue;
            return new CounterDeltaResult(
                Delta: rolloverDelta,
                IsBaselineInitialization: false,
                WasReset: false,
                WasRollover: true);
        }

        // Altrimenti è un reset (es. tasto C sul simulatore o riavvio PLC): nessun delta negativo né inventato.
        return new CounterDeltaResult(
            Delta: 0,
            IsBaselineInitialization: false,
            WasReset: true,
            WasRollover: false);
    }
}

