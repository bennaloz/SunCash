using SunCash.Domain.Calendar;
using SunCash.Domain.Time;

namespace SunCash.Domain.Valuation;

/// <summary>
/// Una riga di valorizzazione: un quarto d'ora, o un'ora intera se c'è solo il dato orario.
/// Gli euro non si arrotondano qui: si arrotonda solo in presentazione. <see cref="ImportCostEur"/> è
/// il costo variabile dei prelievi, per confrontare la bolletta stimata con quella reale.
/// <see cref="ConsumptionWh"/> è il consumo della casa, misurato o dal bilancio
/// (<see cref="SelfConsumption.HouseConsumptionWh"/>).
/// </summary>
public sealed record ValuationRow(
    Interval Interval,
    Resolution Resolution,
    DateOnly LocalDate,
    string LocalLabel,
    TariffBand Band,
    long? ExportWh,
    decimal? ZonalEurMwh,
    decimal? PunEurMwh,
    decimal? ExportValueEur,
    decimal? FloorValueEur,
    long? SelfConsumptionWh,
    SelfConsumptionBasis SelfConsumptionBasis,
    decimal? BillPriceEurKwh,
    decimal? SavingsEur,
    long? ImportWh,
    decimal? ImportCostEur,
    long? ConsumptionWh);
