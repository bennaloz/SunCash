using System.ComponentModel.DataAnnotations;

namespace SunCash.Infrastructure.Energy.FusionSolar;

/// <summary>Sezione <c>Energy:FusionSolar</c>: account Northbound (credenziali solo da segreti o variabili d'ambiente).</summary>
public sealed class FusionSolarOptions
{
    /// <summary>Nome della sezione di configurazione.</summary>
    public const string Section = "Energy:FusionSolar";

    /// <summary>Es. <c>https://&lt;prefisso&gt;.fusionsolar.huawei.com/thirdData/</c>, con la barra finale.</summary>
    [Required]
    public Uri? BaseUrl { get; set; }

    /// <summary>Utente Northbound.</summary>
    [Required(AllowEmptyStrings = false)]
    public string UserName { get; set; } = "";

    /// <summary>Password Northbound («systemCode»).</summary>
    [Required(AllowEmptyStrings = false)]
    public string SystemCode { get; set; } = "";

    /// <summary>
    /// Codice dell'impianto («NE=…»). Facoltativo: se manca, l'app usa l'unico impianto dell'account
    /// (<see cref="FusionSolarStationLocator"/>). Mai nel repo.
    /// </summary>
    public string StationCode { get; set; } = "";

    /// <summary>Intervallo minimo fra due chiamate allo stesso endpoint. Prudente: va tarato sull'account.</summary>
    public TimeSpan MinIntervalPerEndpoint { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Giorni chiesti a <c>getKpiStationHour</c> in un'esecuzione del job (una all'ora): uno, cioè una
    /// chiamata all'ora. Misurato il 2026-11-06: la seconda chiamata a cinque minuti dalla prima prende
    /// sempre «frequenza eccessiva». DA VERIFICARE (docs/analisi.md, «Primo fornitore: Huawei
    /// FusionSolar»): il limite esatto dell'account, che Huawei non documenta in modo univoco.
    /// </summary>
    [Range(1, 24)]
    public int MaxDaysPerRun { get; set; } = 1;

    /// <summary>Nomi dei campi KPI orari in <c>dataItemMap</c>.</summary>
    public FusionSolarFields Fields { get; set; } = new();

    /// <summary>Lettura del meter sul punto di scambio, per il prelievo dalla rete.</summary>
    public FusionSolarMeterOptions Meter { get; set; } = new();
}

/// <summary>
/// Sezione <c>Energy:FusionSolar:Meter</c>: il prelievo dalla rete non c'è nei KPI orari dell'impianto e
/// si ricava dai contatori del meter (<c>getDevHistoryKpi</c>, letture a 5 minuti). Docs/analisi.md,
/// «Primo fornitore: Huawei FusionSolar».
/// </summary>
public sealed class FusionSolarMeterOptions
{
    /// <summary>Falso = non si chiama il meter e il prelievo resta vuoto (costo dei prelievi e confronto
    /// con le bollette non si calcolano).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Id del dispositivo meter (<c>devId</c>). Facoltativo: se manca, l'app usa l'unico meter
    /// (<c>devTypeId</c> 47) dell'impianto, chiesto a <c>getDevList</c> una volta per processo e scritto nel
    /// log. Mai nel repo.
    /// </summary>
    public string DevId { get; set; } = "";

    /// <summary>
    /// Quanto chiedere oltre la fine del giorno, per avere la lettura di chiusura dell'ultima ora (le
    /// letture sono a 5 minuti, la prima del giorno dopo chiude il giorno).
    /// </summary>
    public TimeSpan ClosingMargin { get; set; } = TimeSpan.FromMinutes(10);
}

/// <summary>
/// Nomi dei campi di <c>getKpiStationHour</c>, in kWh. Un campo vuoto = grandezza non letta.
/// Verificato il 2026-10-28 sulla prima risposta reale (docs/analisi.md, «Primo fornitore: Huawei
/// FusionSolar»): le chiavi orarie sono <c>PVYield</c>, <c>inverter_power</c>, <c>ongrid_power</c>,
/// <c>chargeCap</c>, <c>dischargeCap</c>, <c>selfProvide</c> e altre; prelievo e consumo della casa
/// non ci sono. Il client registra comunque nel log le chiavi che riceve.
/// </summary>
public sealed class FusionSolarFields
{
    /// <summary>Energia immessa in rete.</summary>
    public string Export { get; set; } = "ongrid_power";
    /// <summary>Energia prelevata dalla rete: non c'è nei KPI orari dell'impianto, la dà il meter
    /// (<see cref="MeterImport"/>).</summary>
    public string Import { get; set; } = "";
    /// <summary>Energia prodotta dai pannelli. <c>inverter_power</c> è l'uscita dell'inverter, che con una
    /// batteria ibrida può comprendere anche la scarica: nel bilancio la conterebbe due volte.</summary>
    public string Production { get; set; } = "PVYield";
    /// <summary>Consumo della casa: non c'è nei KPI orari dell'impianto.</summary>
    public string Consumption { get; set; } = "";
    /// <summary>Energia caricata in batteria.</summary>
    public string BatteryCharge { get; set; } = "chargeCap";
    /// <summary>Energia scaricata dalla batteria.</summary>
    public string BatteryDischarge { get; set; } = "dischargeCap";
    /// <summary>Autoconsumo calcolato da FusionSolar: comprende la scarica della batteria (verificato il
    /// 2026-11-08, docs/analisi.md); il fornitore scrive nel log il confronto giornaliero con il bilancio.</summary>
    public string SelfConsumption { get; set; } = "selfProvide";

    /// <summary>
    /// Contatore cumulativo del meter (kWh, <c>getDevHistoryKpi</c>) dell'energia <b>prelevata</b> dalla rete.
    /// DA VERIFICARE (docs/analisi.md, «Primo fornitore: Huawei FusionSolar»): quale dei due contatori è il
    /// prelievo. Convenzione Huawei: potenza attiva positiva = immissione, quindi <c>active_cap</c> (positiva)
    /// = immessa e <c>reverse_active_cap</c> (negativa) = prelevata. Il fornitore scrive ogni giorno nel log
    /// il confronto fra il contatore «immissione» e <see cref="Export"/>: se coincide l'altro, sono invertiti.
    /// </summary>
    public string MeterImport { get; set; } = "reverse_active_cap";

    /// <summary>Contatore cumulativo del meter dell'energia <b>immessa</b>: serve solo al controllo
    /// dell'orientamento, l'immessa resta quella dei KPI orari. DA VERIFICARE come <see cref="MeterImport"/>.</summary>
    public string MeterExport { get; set; } = "active_cap";
}
