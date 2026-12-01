using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SunCash.Domain.Energy;
using SunCash.Domain.Time;
using SunCash.Domain.Valuation;

namespace SunCash.Infrastructure.Energy.FusionSolar;

/// <summary>
/// Fornitore FusionSolar (cloud Northbound): righe orarie di <c>getKpiStationHour</c>, con il prelievo
/// dalla rete ricavato dai contatori del meter (<c>getDevHistoryKpi</c>), che i KPI orari non danno.
/// Il consumo della casa Huawei non lo misura: lo ricava il dominio dal bilancio.
/// </summary>
public sealed class FusionSolarEnergySource(
    FusionSolarClient client,
    FusionSolarStationLocator station,
    FusionSolarMeter meter,
    IOptions<FusionSolarOptions> options,
    ILogger<FusionSolarEnergySource> logger) : IEnergySource
{
    /// <summary>Id salvato in <c>energy_readings.source</c>.</summary>
    public const string SourceId = "fusionsolar-cloud";

    /// <summary>Nome con cui si sceglie in <c>Energy:Provider</c>.</summary>
    public const string ProviderName = "FusionSolar";

    private static int _keysLogged;

    /// <inheritdoc />
    public string Id => SourceId;

    /// <inheritdoc />
    public EnergySourceCapabilities Capabilities => new([60], CanReadHistory: true, options.Value.MaxDaysPerRun);

    /// <inheritdoc />
    public async Task<EnergyFetchResult> FetchDayAsync(DateOnly localDate, CancellationToken ct)
    {
        var o = options.Value;
        var (dayStart, dayEnd) = ItalianTime.DayBoundsUtc(localDate);
        try
        {
            var stationCode = await station.ResolveAsync(ct);
            var json = await client.PostAsync("getKpiStationHour",
                new { stationCodes = stationCode, collectTime = dayStart.ToUnixTimeMilliseconds() }, ct);

            var readings = new List<EnergyReading>();
            if (json.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in data.EnumerateArray())
                {
                    var start = DateTimeOffset.FromUnixTimeMilliseconds(item.GetProperty("collectTime").GetInt64());
                    if (start < dayStart || start >= dayEnd || !item.TryGetProperty("dataItemMap", out var map))
                        continue;

                    LogKeysOnce(map);
                    var f = o.Fields;
                    readings.Add(new EnergyReading(new Interval(start, 60), SourceId,
                        Wh(map, f.Export), Wh(map, f.Import), Wh(map, f.Production),
                        Wh(map, f.Consumption), Wh(map, f.BatteryCharge), Wh(map, f.BatteryDischarge),
                        Wh(map, f.SelfConsumption)));
                }
            }

            if (readings.Count > 0 && o.Meter.Enabled && await ReadMeterAsync(stationCode, localDate, ct) is { } m)
            {
                readings = readings.Select(r => m.ImportByHour.TryGetValue(r.Interval.StartUtc, out var wh)
                    ? r with { ImportWh = wh } : r).ToList();
                LogMeterCheck(localDate, readings, m);
            }

            LogSelfConsumptionCheck(localDate, readings);
            return EnergyFetchResult.Done(readings);
        }
        catch (FusionSolarTooFrequentException ex)
        {
            return EnergyFetchResult.RetryNextCycle($"FusionSolar: frequenza eccessiva ({ex.Message}).");
        }
        catch (Exception ex) when (ex is FusionSolarException or HttpRequestException or JsonException or KeyNotFoundException)
        {
            return EnergyFetchResult.Error($"FusionSolar: {ex.Message}");
        }
    }

    /// <summary>
    /// Il meter, una chiamata per esecuzione. «Frequenza eccessiva» ferma il job come per i KPI orari; ogni
    /// altro errore (interfaccia non autorizzata, meter assente, 404) lascia il prelievo vuoto con un avviso
    /// nel log, così le righe orarie si salvano e la valorizzazione continua.
    /// </summary>
    private async Task<MeterDay?> ReadMeterAsync(string stationCode, DateOnly localDate, CancellationToken ct)
    {
        try
        {
            return await meter.ReadDayAsync(stationCode, localDate, ct);
        }
        catch (Exception ex) when (ex is not FusionSolarTooFrequentException &&
                                   ex is FusionSolarException or HttpRequestException or JsonException)
        {
            logger.LogWarning("FusionSolar {Date}: meter non letto, prelievo vuoto ({Message}). Si può disattivare con Energy:FusionSolar:Meter:Enabled=false.",
                localDate, ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Ogni giorno nel log: prelievo del meter, e immissione del meter contro quella dei KPI orari.
    /// Se il contatore «prelievo» coincide con l'immessa, i due contatori sono invertiti (DA VERIFICARE,
    /// docs/analisi.md: nomi in <c>Energy:FusionSolar:Fields:MeterImport</c> e <c>MeterExport</c>).
    /// </summary>
    private void LogMeterCheck(DateOnly localDate, IReadOnlyCollection<EnergyReading> readings, MeterDay m)
    {
        var hours = readings.Select(r => r.Interval.StartUtc).ToHashSet();
        long? kpiExport = readings.All(r => r.ExportWh is not null) ? readings.Sum(r => r.ExportWh!.Value) : null;
        var meterImport = m.ImportByHour.Where(p => hours.Contains(p.Key)).Sum(p => p.Value);
        var meterExport = m.ExportByHour.Where(p => hours.Contains(p.Key)).Sum(p => p.Value);
        logger.LogInformation(
            "FusionSolar {Date}: meter prelievo {Import} Wh, meter immissione {MeterExport} Wh, immessa dai KPI orari {Export} Wh ({Hours} ore su {Rows} con prelievo)",
            localDate, meterImport, meterExport, kpiExport, readings.Count(r => r.ImportWh is not null), readings.Count);
        if (kpiExport is > 0 && Math.Abs(meterImport - kpiExport.Value) < Math.Abs(meterExport - kpiExport.Value))
            logger.LogWarning(
                "FusionSolar {Date}: il contatore «prelievo» ({Field}) somiglia all'immessa più di quello «immissione»: i nomi in Energy:FusionSolar:Fields:MeterImport/MeterExport sono probabilmente invertiti.",
                localDate, options.Value.Fields.MeterImport);
    }

    /// <summary>kWh del campo convertiti in Wh; <c>null</c> se il campo non c'è o è vuoto.</summary>
    private static long? Wh(JsonElement map, string field)
    {
        if (string.IsNullOrEmpty(field) || !map.TryGetProperty(field, out var v))
            return null;
        decimal? kwh = v.ValueKind switch
        {
            JsonValueKind.Number => v.GetDecimal(),
            JsonValueKind.String when decimal.TryParse(v.GetString(), System.Globalization.CultureInfo.InvariantCulture, out var d) => d,
            _ => null,
        };
        return kwh is { } k ? (long)Math.Round(k * 1000m, MidpointRounding.AwayFromZero) : null;
    }

    /// <summary>
    /// Per ogni giorno si scrivono nel log l'autoconsumo dichiarato (<c>selfProvide</c>) e quello del
    /// bilancio (prodotta − immessa − carica + scarica). Così si è verificato, il 2026-11-08, che
    /// <c>selfProvide</c> comprende la scarica della batteria e sta 1,7-2,1 kWh al giorno sotto il
    /// bilancio (docs/analisi.md); il confronto resta nel log per accorgersi se cambia.
    /// </summary>
    private void LogSelfConsumptionCheck(DateOnly localDate, IReadOnlyCollection<EnergyReading> readings)
    {
        if (readings.Count == 0)
            return;
        var t = EnergyTotals.Sum(readings);
        long? balance = t is { ProductionWh: { } p, ExportWh: { } e, BatteryChargeWh: { } c, BatteryDischargeWh: { } d }
            ? p - e - c + d : null;
        logger.LogInformation(
            "FusionSolar {Date}: autoconsumo dichiarato {Reported} Wh, dal bilancio {Balance} Wh (prodotta {Production}, immessa {Export}, carica {Charge}, scarica {Discharge})",
            localDate, t.SelfConsumptionWh, balance, t.ProductionWh, t.ExportWh, t.BatteryChargeWh, t.BatteryDischargeWh);
    }

    /// <summary>Le chiavi di <c>dataItemMap</c> si scrivono nel log una volta per processo, per
    /// verificare i nomi dei campi sulla risposta reale.</summary>
    private void LogKeysOnce(JsonElement map)
    {
        if (Interlocked.Exchange(ref _keysLogged, 1) == 0)
            logger.LogInformation("FusionSolar getKpiStationHour, chiavi di dataItemMap: {Keys}",
                string.Join(", ", map.EnumerateObject().Select(p => p.Name)));
    }
}
