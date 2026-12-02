using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SunCash.Domain.Time;

namespace SunCash.Infrastructure.Energy.FusionSolar;

/// <summary>
/// Il meter sul punto di scambio (<c>devTypeId</c> 47, «power sensor»): l'id si cerca con <c>getDevList</c>
/// se non è configurato, le letture a 5 minuti dei contatori cumulativi vengono da <c>getDevHistoryKpi</c>.
/// L'energia di un'ora è la somma delle differenze fra letture consecutive che partono in quell'ora
/// (docs/analisi.md, «Primo fornitore: Huawei FusionSolar»).
/// </summary>
public sealed class FusionSolarMeter(
    FusionSolarClient client, FusionSolarSession session, IOptions<FusionSolarOptions> options, ILogger<FusionSolarMeter> logger)
{
    /// <summary><c>devTypeId</c> del meter («power sensor») nella Northbound.</summary>
    public const int PowerSensorType = 47;

    private static int _keysLogged;

    /// <summary>
    /// Prelievo e immissione del meter per ora (chiave: inizio dell'ora in UTC), in Wh, oppure <c>null</c>
    /// se l'impianto non ha un meter. Le eccezioni di <see cref="FusionSolarClient"/> passano al chiamante.
    /// </summary>
    public async Task<MeterDay?> ReadDayAsync(string stationCode, DateOnly localDate, CancellationToken ct)
    {
        if (await ResolveAsync(stationCode, ct) is not { } devId)
            return null;

        var (dayStart, dayEnd) = ItalianTime.DayBoundsUtc(localDate);
        var json = await client.PostAsync("getDevHistoryKpi", new
        {
            devIds = devId,
            devTypeId = PowerSensorType,
            startTime = dayStart.ToUnixTimeMilliseconds(),
            endTime = (dayEnd + options.Value.Meter.ClosingMargin).ToUnixTimeMilliseconds(),
        }, ct);

        var fields = options.Value.Fields;
        var import = new List<(DateTimeOffset, decimal)>();
        var export = new List<(DateTimeOffset, decimal)>();
        if (json.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in data.EnumerateArray())
            {
                if (!item.TryGetProperty("collectTime", out var t) || t.ValueKind != JsonValueKind.Number ||
                    !item.TryGetProperty("dataItemMap", out var map) || map.ValueKind != JsonValueKind.Object)
                    continue;
                if (item.TryGetProperty("devId", out var id) && id.ToString() != devId)
                    continue;

                LogKeysOnce(map);
                var at = DateTimeOffset.FromUnixTimeMilliseconds(t.GetInt64());
                if (Kwh(map, fields.MeterImport) is { } i)
                    import.Add((at, i));
                if (Kwh(map, fields.MeterExport) is { } e)
                    export.Add((at, e));
            }
        }

        return new MeterDay(HourlyDeltas(import, dayStart, dayEnd), HourlyDeltas(export, dayStart, dayEnd));
    }

    /// <summary>
    /// Energia per ora da un contatore cumulativo: ogni differenza fra due letture consecutive va all'ora
    /// della lettura iniziale (solo letture iniziali nel giorno). Un'ora senza letture non c'è; le
    /// differenze negative (contatore azzerato o sostituito) si scartano. Wh = kWh × 1000 arrotondato.
    /// </summary>
    public static IReadOnlyDictionary<DateTimeOffset, long> HourlyDeltas(
        IEnumerable<(DateTimeOffset At, decimal Kwh)> readings, DateTimeOffset dayStart, DateTimeOffset dayEnd)
    {
        var sorted = readings.GroupBy(r => r.At).Select(g => g.First()).OrderBy(r => r.At).ToList();
        var byHour = new Dictionary<DateTimeOffset, decimal>();
        for (var k = 0; k + 1 < sorted.Count; k++)
        {
            var (from, to) = (sorted[k], sorted[k + 1]);
            if (from.At < dayStart || from.At >= dayEnd)
                continue;
            var delta = to.Kwh - from.Kwh;
            if (delta < 0)
                continue;
            var hour = ItalianTime.HourStartUtc(from.At);
            byHour[hour] = byHour.GetValueOrDefault(hour) + delta;
        }

        return byHour.ToDictionary(p => p.Key, p => (long)Math.Round(p.Value * 1000m, MidpointRounding.AwayFromZero));
    }

    /// <summary>L'id configurato, quello già trovato, o l'unico meter dell'impianto; <c>null</c> se non ce n'è.</summary>
    private async Task<string?> ResolveAsync(string stationCode, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(options.Value.Meter.DevId))
            return options.Value.Meter.DevId;
        if (session.MeterDevId is { } known)
            return known;
        if (session.MeterMissing)
            return null;

        var json = await client.PostAsync("getDevList", new { stationCodes = stationCode }, ct);
        var meters = new List<string>();
        if (json.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            foreach (var item in data.EnumerateArray())
                if (item.TryGetProperty("devTypeId", out var type) && type.ValueKind == JsonValueKind.Number &&
                    type.GetInt32() == PowerSensorType && item.TryGetProperty("id", out var id) &&
                    id.ValueKind is JsonValueKind.Number or JsonValueKind.String)
                    meters.Add(id.ToString());

        switch (meters.Count)
        {
            case 0:
                logger.LogWarning("FusionSolar: getDevList non elenca nessun meter (devTypeId {Type}): il prelievo resta vuoto fino al riavvio.", PowerSensorType);
                session.MeterMissing = true;
                return null;
            case 1:
                logger.LogInformation("FusionSolar: meter trovato, id {DevId}. Si può fissare in Energy:FusionSolar:Meter:DevId.", meters[0]);
                return session.MeterDevId = meters[0];
            default:
                throw new FusionSolarException(
                    $"l'impianto ha {meters.Count} meter ({string.Join(", ", meters)}): imposta Energy:FusionSolar:Meter:DevId con quello sul punto di scambio.");
        }
    }

    private static decimal? Kwh(JsonElement map, string field)
    {
        if (string.IsNullOrEmpty(field) || !map.TryGetProperty(field, out var v))
            return null;
        return v.ValueKind switch
        {
            JsonValueKind.Number => v.GetDecimal(),
            JsonValueKind.String when decimal.TryParse(v.GetString(), CultureInfo.InvariantCulture, out var d) => d,
            _ => null,
        };
    }

    /// <summary>Le chiavi di <c>dataItemMap</c> del meter, una volta per processo, per verificare i nomi.</summary>
    private void LogKeysOnce(JsonElement map)
    {
        if (Interlocked.Exchange(ref _keysLogged, 1) == 0)
            logger.LogInformation("FusionSolar getDevHistoryKpi (meter), chiavi di dataItemMap: {Keys}",
                string.Join(", ", map.EnumerateObject().Select(p => p.Name)));
    }
}

/// <summary>Energia del meter per ora (chiave: inizio dell'ora in UTC), in Wh.</summary>
public sealed record MeterDay(IReadOnlyDictionary<DateTimeOffset, long> ImportByHour, IReadOnlyDictionary<DateTimeOffset, long> ExportByHour);
