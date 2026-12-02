using Microsoft.Extensions.Logging.Abstractions;
using SunCash.Domain.Energy;
using SunCash.Domain.Time;
using SunCash.Infrastructure.Energy.FusionSolar;
using SunCash.Infrastructure.Http;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace SunCash.Infrastructure.Tests;

public sealed class FusionSolarTests : IDisposable
{
    private static readonly DateOnly Day = new(2026, 6, 17);
    private readonly WireMockServer _cloud = WireMockServer.Start();
    private readonly FusionSolarSession _session = new();

    [Fact]
    public async Task Converte_le_righe_orarie_in_misure_in_Wh()
    {
        GivenLogin("token-1");
        GivenHourly(Response.Create().WithBodyAsJson(HourlyBody()));

        var result = await Source().FetchDayAsync(Day, CancellationToken.None);

        Assert.Equal(EnergyFetchStatus.Done, result.Status);
        var r = result.Readings.Single();
        Assert.Equal(new DateTimeOffset(2026, 6, 17, 10, 0, 0, TimeSpan.Zero), r.Interval.StartUtc);
        Assert.Equal(60, r.Interval.Minutes);
        Assert.Equal("fusionsolar-cloud", r.Source);
        Assert.Equal(1234, r.ExportWh);
        Assert.Equal(500, r.ProductionWh); // PVYield, non l'uscita dell'inverter
        Assert.Equal(100, r.BatteryChargeWh);
        Assert.Equal(700, r.BatteryDischargeWh);
        Assert.Equal(450, r.SelfConsumptionWh);
        Assert.Null(r.ImportWh); // nei KPI orari dell'impianto non c'è
        Assert.Null(r.ConsumptionWh);
    }

    [Fact]
    public async Task Manda_il_token_e_il_giorno_italiano_in_millisecondi()
    {
        GivenLogin("token-1");
        GivenHourly(Response.Create().WithBodyAsJson(HourlyBody()));

        await Source().FetchDayAsync(Day, CancellationToken.None);

        var request = _cloud.LogEntries.Single(e => (e.RequestMessage?.Path ?? "").EndsWith("getKpiStationHour")).RequestMessage!;
        Assert.Equal("token-1", request.Headers!["XSRF-TOKEN"].Single());
        var (dayStart, _) = ItalianTime.DayBoundsUtc(Day);
        Assert.Contains($"\"collectTime\":{dayStart.ToUnixTimeMilliseconds()}", request.Body);
    }

    [Fact]
    public async Task Sessione_scaduta_rifa_il_login_una_volta_e_riprova()
    {
        GivenLogin("token-nuovo");
        _session.Token = "token-vecchio";
        _cloud.Given(Request.Create().WithPath("/thirdData/getKpiStationHour").WithHeader("XSRF-TOKEN", "token-vecchio"))
            .RespondWith(Response.Create().WithBodyAsJson(new { success = false, failCode = 305, data = (object?)null }));
        _cloud.Given(Request.Create().WithPath("/thirdData/getKpiStationHour").WithHeader("XSRF-TOKEN", "token-nuovo"))
            .RespondWith(Response.Create().WithBodyAsJson(HourlyBody()));

        var result = await Source().FetchDayAsync(Day, CancellationToken.None);

        Assert.Equal(EnergyFetchStatus.Done, result.Status);
        Assert.Single(_cloud.LogEntries, e => (e.RequestMessage?.Path ?? "").EndsWith("login"));
        Assert.Equal("token-nuovo", _session.Token);
    }

    [Fact]
    public async Task Frequenza_eccessiva_ferma_fino_al_prossimo_ciclo_senza_riprovare()
    {
        GivenLogin("token-1");
        GivenHourly(Response.Create().WithBodyAsJson(new { success = false, failCode = 407, data = "ACCESS_FREQUENCY_IS_TOO_HIGH" }));

        var result = await Source().FetchDayAsync(Day, CancellationToken.None);

        Assert.Equal(EnergyFetchStatus.RetryNextCycle, result.Status);
        Assert.Single(_cloud.LogEntries, e => (e.RequestMessage?.Path ?? "").EndsWith("getKpiStationHour"));
    }

    [Fact]
    public async Task Success_falso_con_HTTP_200_e_un_errore()
    {
        GivenLogin("token-1");
        GivenHourly(Response.Create().WithBodyAsJson(new { success = false, failCode = 20001, message = "stationCode non valido" }));

        var result = await Source().FetchDayAsync(Day, CancellationToken.None);

        Assert.Equal(EnergyFetchStatus.Error, result.Status);
        Assert.Contains("20001", result.Message);
    }

    // Il meter è spento di default qui: i test dei KPI orari non devono dipendere da getDevList.
    private FusionSolarEnergySource Source(string stationCode = "NE=00000000", bool meter = false, string meterDevId = "") // segnaposto, non un impianto reale
    {
        var options = MsOptions.Create(new FusionSolarOptions
        {
            BaseUrl = new Uri(_cloud.Url + "/thirdData/"),
            UserName = "utente",
            SystemCode = "segreto",
            StationCode = stationCode,
            MinIntervalPerEndpoint = TimeSpan.Zero,
            Meter = new FusionSolarMeterOptions { Enabled = meter, DevId = meterDevId },
        });
        var client = new FusionSolarClient(new HttpClient(), _session, new EndpointThrottle(TimeProvider.System), options);
        var locator = new FusionSolarStationLocator(client, _session, options, NullLogger<FusionSolarStationLocator>.Instance);
        var meterReader = new FusionSolarMeter(client, _session, options, NullLogger<FusionSolarMeter>.Instance);
        return new FusionSolarEnergySource(client, locator, meterReader, options, NullLogger<FusionSolarEnergySource>.Instance);
    }

    // ---- Meter: prelievo dalla rete (getDevList + getDevHistoryKpi) ----

    private static readonly DateTimeOffset Ten = new(2026, 6, 17, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Il_prelievo_orario_viene_dalle_differenze_del_contatore_del_meter()
    {
        GivenLogin("token-1");
        GivenHourly(Response.Create().WithBodyAsJson(HourlyBody(Ten, Ten.AddHours(1), Ten.AddHours(2))));
        GivenDevList();
        GivenMeterHistory(Response.Create().WithBodyAsJson(MeterBody(
            (Ten, 100.000m), (Ten.AddMinutes(5), 100.200m), (Ten.AddMinutes(55), 100.500m),
            (Ten.AddHours(1), 100.600m), (Ten.AddHours(1).AddMinutes(30), 100.650m),
            (Ten.AddHours(2), 100.700m)))); // ultima lettura: chiude l'ora 11, l'ora 12 non ha differenze

        var result = await Source(meter: true).FetchDayAsync(Day, CancellationToken.None);

        Assert.Equal(EnergyFetchStatus.Done, result.Status);
        var byHour = result.Readings.ToDictionary(r => r.Interval.StartUtc, r => r.ImportWh);
        Assert.Equal(600, byHour[Ten]);            // 100,000 → 100,600
        Assert.Equal(100, byHour[Ten.AddHours(1)]); // 100,600 → 100,700
        Assert.Null(byHour[Ten.AddHours(2)]);       // nessuna lettura che parte in quell'ora
        Assert.All(result.Readings, r => Assert.Equal(1234, r.ExportWh)); // l'immessa resta quella dei KPI orari
    }

    [Fact]
    public async Task Chiede_al_meter_il_giorno_italiano_con_la_lettura_di_chiusura()
    {
        GivenLogin("token-1");
        GivenHourly(Response.Create().WithBodyAsJson(HourlyBody()));
        GivenDevList();
        GivenMeterHistory(Response.Create().WithBodyAsJson(MeterBody()));

        await Source(meter: true).FetchDayAsync(Day, CancellationToken.None);

        var devList = _cloud.LogEntries.Single(e => (e.RequestMessage?.Path ?? "").EndsWith("getDevList")).RequestMessage!;
        Assert.Contains("\"stationCodes\":\"NE=00000000\"", devList.Body);
        var history = _cloud.LogEntries.Single(e => (e.RequestMessage?.Path ?? "").EndsWith("getDevHistoryKpi")).RequestMessage!;
        var (dayStart, dayEnd) = ItalianTime.DayBoundsUtc(Day);
        Assert.Contains("\"devIds\":\"1000000000000047\"", history.Body);
        Assert.Contains("\"devTypeId\":47", history.Body);
        Assert.Contains($"\"startTime\":{dayStart.ToUnixTimeMilliseconds()}", history.Body);
        Assert.Contains($"\"endTime\":{(dayEnd + TimeSpan.FromMinutes(10)).ToUnixTimeMilliseconds()}", history.Body);
        // Corpo con la sua lunghezza, non «chunked».
        Assert.True(history.Headers!.ContainsKey("Content-Length"));
    }

    [Fact]
    public async Task L_id_del_meter_si_cerca_una_volta_sola()
    {
        GivenLogin("token-1");
        GivenHourly(Response.Create().WithBodyAsJson(HourlyBody()));
        GivenDevList();
        GivenMeterHistory(Response.Create().WithBodyAsJson(MeterBody()));

        var source = Source(meter: true);
        await source.FetchDayAsync(Day, CancellationToken.None);
        await source.FetchDayAsync(Day, CancellationToken.None);

        Assert.Single(_cloud.LogEntries, e => (e.RequestMessage?.Path ?? "").EndsWith("getDevList"));
        Assert.Equal(2, _cloud.LogEntries.Count(e => (e.RequestMessage?.Path ?? "").EndsWith("getDevHistoryKpi")));
    }

    [Fact]
    public async Task Con_l_id_del_meter_configurato_non_chiama_getDevList()
    {
        GivenLogin("token-1");
        GivenHourly(Response.Create().WithBodyAsJson(HourlyBody()));
        GivenMeterHistory(Response.Create().WithBodyAsJson(MeterBody()));

        await Source(meter: true, meterDevId: "1000000000000099").FetchDayAsync(Day, CancellationToken.None);

        Assert.DoesNotContain(_cloud.LogEntries, e => (e.RequestMessage?.Path ?? "").EndsWith("getDevList"));
        Assert.Contains("1000000000000099", _cloud.LogEntries.Single(e => (e.RequestMessage?.Path ?? "").EndsWith("getDevHistoryKpi")).RequestMessage!.Body);
    }

    [Fact]
    public async Task Frequenza_eccessiva_sul_meter_ferma_fino_al_prossimo_ciclo()
    {
        GivenLogin("token-1");
        GivenHourly(Response.Create().WithBodyAsJson(HourlyBody()));
        GivenDevList();
        GivenMeterHistory(Response.Create().WithBodyAsJson(new { success = false, failCode = 407, data = "ACCESS_FREQUENCY_IS_TOO_HIGH" }));

        var result = await Source(meter: true).FetchDayAsync(Day, CancellationToken.None);

        Assert.Equal(EnergyFetchStatus.RetryNextCycle, result.Status);
        Assert.Single(_cloud.LogEntries, e => (e.RequestMessage?.Path ?? "").EndsWith("getDevHistoryKpi"));
    }

    [Theory]
    [InlineData(401, 200)] // interfaccia non autorizzata per l'account
    [InlineData(0, 404)]
    public async Task Se_il_meter_non_risponde_salva_le_righe_senza_prelievo(int failCode, int httpStatus)
    {
        GivenLogin("token-1");
        GivenHourly(Response.Create().WithBodyAsJson(HourlyBody()));
        GivenDevList();
        GivenMeterHistory(Response.Create().WithStatusCode(httpStatus)
            .WithBodyAsJson(new { success = false, failCode, message = "no access" }));

        var result = await Source(meter: true).FetchDayAsync(Day, CancellationToken.None);

        Assert.Equal(EnergyFetchStatus.Done, result.Status);
        var r = Assert.Single(result.Readings);
        Assert.Null(r.ImportWh);
        Assert.Equal(1234, r.ExportWh);
    }

    [Fact]
    public async Task Senza_meter_nell_impianto_salva_le_righe_senza_prelievo_e_non_lo_richiede()
    {
        GivenLogin("token-1");
        GivenHourly(Response.Create().WithBodyAsJson(HourlyBody()));
        GivenDevList(withMeter: false);

        var source = Source(meter: true);
        var result = await source.FetchDayAsync(Day, CancellationToken.None);
        await source.FetchDayAsync(Day, CancellationToken.None);

        Assert.Equal(EnergyFetchStatus.Done, result.Status);
        Assert.Null(Assert.Single(result.Readings).ImportWh);
        Assert.Single(_cloud.LogEntries, e => (e.RequestMessage?.Path ?? "").EndsWith("getDevList"));
        Assert.DoesNotContain(_cloud.LogEntries, e => (e.RequestMessage?.Path ?? "").EndsWith("getDevHistoryKpi"));
    }

    [Fact]
    public async Task Con_il_meter_disattivato_non_lo_chiama()
    {
        GivenLogin("token-1");
        GivenHourly(Response.Create().WithBodyAsJson(HourlyBody()));
        GivenDevList();
        GivenMeterHistory(Response.Create().WithBodyAsJson(MeterBody()));

        var result = await Source(meter: false).FetchDayAsync(Day, CancellationToken.None);

        Assert.Equal(EnergyFetchStatus.Done, result.Status);
        Assert.DoesNotContain(_cloud.LogEntries, e => (e.RequestMessage?.Path ?? "").Contains("getDev"));
    }

    [Fact]
    public void Le_differenze_negative_del_contatore_si_scartano()
    {
        var (dayStart, dayEnd) = ItalianTime.DayBoundsUtc(Day);
        var deltas = FusionSolarMeter.HourlyDeltas(
            [(Ten, 50m), (Ten.AddMinutes(5), 50.1m), (Ten.AddMinutes(10), 0.2m), (Ten.AddMinutes(15), 0.3m),
             (dayEnd, 0.4m), (dayEnd.AddMinutes(5), 0.5m)],
            dayStart, dayEnd);

        // 0,1 + (azzeramento scartato) + 0,1 + 0,1 (fino alla lettura di chiusura, all'ora della lettura iniziale)
        Assert.Equal(300, deltas[Ten]);
        Assert.Single(deltas); // dopo la fine del giorno la lettura chiude e basta
    }

    private void GivenDevList(bool withMeter = true) =>
        _cloud.Given(Request.Create().WithPath("/thirdData/getDevList").UsingPost())
            .RespondWith(Response.Create().WithBodyAsJson(new
            {
                success = true, failCode = 0,
                data = withMeter
                    ? new object[] { new { id = 1000000000000001L, devTypeId = 1 }, new { id = 1000000000000047L, devTypeId = 47 } }
                    : [new { id = 1000000000000001L, devTypeId = 1 }],
            }));

    private void GivenMeterHistory(IResponseBuilder response) =>
        _cloud.Given(Request.Create().WithPath("/thirdData/getDevHistoryKpi").UsingPost()).RespondWith(response);

    /// <summary>Letture del meter: struttura della Northbound, id e valori inventati.</summary>
    private static object MeterBody(params (DateTimeOffset At, decimal ImportKwh)[] readings) => new
    {
        success = true,
        failCode = 0,
        data = readings.Select(r => new
        {
            devId = 1000000000000047L,
            collectTime = r.At.ToUnixTimeMilliseconds(),
            dataItemMap = new Dictionary<string, object?>
            {
                ["reverse_active_cap"] = r.ImportKwh, ["active_cap"] = 500m, ["active_power"] = -0.3m,
            },
        }).ToArray(),
    };

    [Fact]
    public async Task Senza_codice_configurato_usa_l_unico_impianto_dell_account_e_lo_ricorda()
    {
        GivenLogin("token-1");
        _cloud.Given(Request.Create().WithPath("/thirdData/stations").UsingPost())
            .RespondWith(Response.Create().WithBodyAsJson(new
            {
                success = true, failCode = 0,
                data = new { list = new[] { new { plantCode = "NE=11111111", plantName = "Impianto di prova" } } },
            }));
        GivenHourly(Response.Create().WithBodyAsJson(HourlyBody()));

        var source = Source(stationCode: "");
        await source.FetchDayAsync(Day, CancellationToken.None);
        var result = await source.FetchDayAsync(Day, CancellationToken.None);

        Assert.Equal(EnergyFetchStatus.Done, result.Status);
        Assert.Single(_cloud.LogEntries, e => (e.RequestMessage?.Path ?? "").EndsWith("stations"));
        Assert.All(_cloud.LogEntries.Where(e => (e.RequestMessage?.Path ?? "").EndsWith("getKpiStationHour")),
            e => Assert.Contains("NE=11111111", e.RequestMessage!.Body));
    }

    [Fact]
    public async Task Con_piu_impianti_non_sceglie_e_chiede_di_configurarlo()
    {
        GivenLogin("token-1");
        _cloud.Given(Request.Create().WithPath("/thirdData/stations").UsingPost())
            .RespondWith(Response.Create().WithBodyAsJson(new
            {
                success = true, failCode = 0,
                data = new { list = new[] { new { plantCode = "NE=1" }, new { plantCode = "NE=2" } } },
            }));

        var result = await Source(stationCode: "").FetchDayAsync(Day, CancellationToken.None);

        Assert.Equal(EnergyFetchStatus.Error, result.Status);
        Assert.Contains("2 impianti", result.Message);
        Assert.DoesNotContain(_cloud.LogEntries, e => (e.RequestMessage?.Path ?? "").EndsWith("getKpiStationHour"));
    }

    [Fact]
    public async Task Se_stations_non_e_abilitata_prova_getStationList()
    {
        GivenLogin("token-1");
        _cloud.Given(Request.Create().WithPath("/thirdData/stations").UsingPost())
            .RespondWith(Response.Create().WithBodyAsJson(new { success = false, failCode = 401, message = "no access" }));
        _cloud.Given(Request.Create().WithPath("/thirdData/getStationList").UsingPost())
            .RespondWith(Response.Create().WithBodyAsJson(new
            {
                success = true, failCode = 0, data = new[] { new { stationCode = "NE=22222222" } },
            }));
        GivenHourly(Response.Create().WithBodyAsJson(HourlyBody()));

        var result = await Source(stationCode: "").FetchDayAsync(Day, CancellationToken.None);

        Assert.Equal(EnergyFetchStatus.Done, result.Status);
        Assert.Contains("NE=22222222", _cloud.LogEntries.Single(e => (e.RequestMessage?.Path ?? "").EndsWith("getKpiStationHour")).RequestMessage!.Body);
    }

    [Fact]
    public async Task Con_il_codice_configurato_non_cerca_l_impianto()
    {
        GivenLogin("token-1");
        GivenHourly(Response.Create().WithBodyAsJson(HourlyBody()));

        await Source().FetchDayAsync(Day, CancellationToken.None);

        Assert.DoesNotContain(_cloud.LogEntries, e => (e.RequestMessage?.Path ?? "").EndsWith("stations"));
    }

    private static object HourlyBody(params DateTimeOffset[] hours) => new
    {
        success = true,
        failCode = 0,
        data = (hours.Length == 0 ? [new DateTimeOffset(2026, 6, 17, 10, 0, 0, TimeSpan.Zero)] : hours).Select(h =>
            new
            {
                collectTime = h.ToUnixTimeMilliseconds(),
                stationCode = "NE=00000000",
                dataItemMap = new Dictionary<string, object?>
                {
                    // Chiavi reali di getKpiStationHour, valori inventati.
                    ["PVYield"] = "0.5", ["inverter_power"] = 0.9, ["ongrid_power"] = 1.234,
                    ["chargeCap"] = 0.1, ["dischargeCap"] = 0.7, ["selfProvide"] = 0.45, ["power_profit"] = null,
                },
            }).ToArray(),
    };

    private void GivenLogin(string token) =>
        _cloud.Given(Request.Create().WithPath("/thirdData/login").UsingPost())
            .RespondWith(Response.Create().WithHeader("xsrf-token", token).WithBodyAsJson(new { success = true, failCode = 0 }));

    private void GivenHourly(IResponseBuilder response) =>
        _cloud.Given(Request.Create().WithPath("/thirdData/getKpiStationHour").UsingPost()).RespondWith(response);

    public void Dispose() => _cloud.Stop();
}

public class EndpointThrottleTests
{
    [Fact]
    public async Task La_seconda_chiamata_aspetta_l_intervallo_minimo()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var throttle = new EndpointThrottle(clock);

        await throttle.WaitTurnAsync("getKpiStationHour", TimeSpan.FromMinutes(5), CancellationToken.None);
        var second = throttle.WaitTurnAsync("getKpiStationHour", TimeSpan.FromMinutes(5), CancellationToken.None);
        var otherEndpoint = throttle.WaitTurnAsync("login", TimeSpan.FromMinutes(5), CancellationToken.None);

        Assert.True(otherEndpoint.IsCompleted);
        clock.Advance(TimeSpan.FromMinutes(4));
        Assert.False(second.IsCompleted);
        clock.Advance(TimeSpan.FromMinutes(1));
        await second;
    }
}
