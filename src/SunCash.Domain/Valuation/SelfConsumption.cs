using SunCash.Domain.Energy;

namespace SunCash.Domain.Valuation;

/// <summary>
/// Energia autoconsumata = consumo − prelievo. L'impianto ha una batteria, quindi la scorciatoia
/// «prodotta − immessa» non si usa mai: sposterebbe il risparmio nell'ora di carica.
/// In ordine: consumo misurato, autoconsumo dichiarato dal fornitore, bilancio dei flussi.
/// </summary>
public static class SelfConsumption
{
    /// <summary>Autoconsumo in Wh e la base usata per calcolarlo.</summary>
    public static (long? Wh, SelfConsumptionBasis Basis) Compute(EnergyTotals e)
    {
        if (e.ConsumptionWh is { } consumption && e.ImportWh is { } import)
            return (Math.Max(0, consumption - import), SelfConsumptionBasis.Measured);

        if (e.SelfConsumptionWh is { } reported)
            return (Math.Max(0, reported), SelfConsumptionBasis.Reported);

        // Consumo dal bilancio (prodotta + prelevata − immessa − carica + scarica) meno il prelievo:
        // il prelievo si elide, quindi non serve conoscerlo.
        if (e is { ProductionWh: { } production, ExportWh: { } export,
                   BatteryChargeWh: { } charge, BatteryDischargeWh: { } discharge })
            return (Math.Max(0, production - export - charge + discharge), SelfConsumptionBasis.Balance);

        return (null, SelfConsumptionBasis.Unavailable);
    }

    /// <summary>
    /// Consumo della casa in Wh: quello misurato se il fornitore lo dà, altrimenti il bilancio
    /// prodotta + prelevata − immessa − carica + scarica; <c>null</c> se manca un termine. Serve a mostrare
    /// il consumo, <b>non</b> cambia la base dell'autoconsumo: un consumo ricavato dal bilancio non è
    /// <see cref="SelfConsumptionBasis.Measured"/>, che vuole consumo e prelievo misurati entrambi.
    /// </summary>
    public static long? HouseConsumptionWh(EnergyTotals e)
    {
        if (e.ConsumptionWh is { } measured)
            return measured;
        if (e is { ProductionWh: { } production, ImportWh: { } import, ExportWh: { } export,
                   BatteryChargeWh: { } charge, BatteryDischargeWh: { } discharge })
            return Math.Max(0, production + import - export - charge + discharge);
        return null;
    }
}

/// <summary>
/// Somme di energia su un intervallo di valorizzazione. Un campo è <c>null</c> se manca in almeno
/// una delle misure sommate: una somma parziale sarebbe un numero sbagliato, non un numero piccolo.
/// </summary>
public sealed record EnergyTotals(
    long? ExportWh,
    long? ImportWh,
    long? ProductionWh,
    long? ConsumptionWh,
    long? BatteryChargeWh,
    long? BatteryDischargeWh,
    long? SelfConsumptionWh = null)
{
    /// <summary>Somma le misure, campo per campo.</summary>
    public static EnergyTotals Sum(IReadOnlyCollection<EnergyReading> readings) => new(
        SumOrNull(readings, r => r.ExportWh),
        SumOrNull(readings, r => r.ImportWh),
        SumOrNull(readings, r => r.ProductionWh),
        SumOrNull(readings, r => r.ConsumptionWh),
        SumOrNull(readings, r => r.BatteryChargeWh),
        SumOrNull(readings, r => r.BatteryDischargeWh),
        SumOrNull(readings, r => r.SelfConsumptionWh));

    private static long? SumOrNull(IReadOnlyCollection<EnergyReading> readings, Func<EnergyReading, long?> field) =>
        readings.Count == 0 || readings.Any(r => field(r) is null) ? null : readings.Sum(r => field(r)!.Value);
}
