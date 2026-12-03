import { Component, computed, effect, inject, input, signal } from '@angular/core';
import { Router } from '@angular/router';
import { NgxEchartsDirective } from 'ngx-echarts';
import { connect, type ECharts, type EChartsCoreOption } from 'echarts/core';
import { Api, DayValuation, Summary, ValuationRow, errorMessage } from '../api';
import { addDays, fmtEur, fmtEurKwh, fmtEurMwh, fmtKwh, longDate, todayIt } from '../format';
import { SeriesSpec, axisTooltip, bar, categoryAxis, grid, legend, line, valueAxis } from '../charts';

const kwhAxis = new Intl.NumberFormat('it-IT', { maximumFractionDigits: 2 });
const eurAxis = new Intl.NumberFormat('it-IT', { style: 'currency', currency: 'EUR', maximumFractionDigits: 2 });
const priceAxis = new Intl.NumberFormat('it-IT', { minimumFractionDigits: 2, maximumFractionDigits: 2 });

// Serie: stessi nomi e colori in tutti i grafici del giorno, nell'ordine validato in styles.css.
const SELF: SeriesSpec = { name: 'Autoconsumo', color: '--self', fmt: fmtKwh };
const EXPORT: SeriesSpec = { name: 'Immessa', color: '--export', fmt: fmtKwh };
const HOUSE: SeriesSpec = { name: 'Consumo casa', color: '--consumption', fmt: fmtKwh };
const IMPORT: SeriesSpec = { name: 'Prelievo', color: '--import', fmt: fmtKwh };
const SAVINGS: SeriesSpec = { name: 'Risparmio', color: '--self', fmt: fmtEur };
const EXPORT_VALUE: SeriesSpec = { name: 'Valore immesso', color: '--export', fmt: fmtEur };
const IMPORT_COST: SeriesSpec = { name: 'Costo prelievo', color: '--import', fmt: fmtEur };
const ZONAL: SeriesSpec = { name: 'Prezzo zonale', color: '--price', fmt: fmtEurKwh };
const BILL: SeriesSpec = { name: 'Prezzo bolletta', color: '--self', fmt: fmtEurKwh };

/** Gruppo ECharts: i tre grafici del giorno mostrano lo stesso intervallo al passaggio del mouse. */
const GROUP = 'giorno';

/** «Oggi»: il giorno quarto d'ora per quarto d'ora, più il riepilogo di mese e anno. */
@Component({
  selector: 'app-today',
  imports: [NgxEchartsDirective],
  styles: `.data-table table td:first-child { white-space: nowrap; }`,
  template: `
    <div class="page">
      <div class="toolbar">
        <h1>{{ title() }}</h1>
        <button (click)="go(-1)" aria-label="Giorno prima">‹</button>
        <input type="date" class="day-picker" [value]="day()" (change)="goTo($any($event.target).value)" aria-label="Scegli il giorno" />
        <button (click)="go(1)" [disabled]="day() >= today" aria-label="Giorno dopo">›</button>
      </div>

      @if (error()) { <div class="notice error">{{ error() }}</div> }

      @if (data(); as d) {
        <div class="tiles">
          <div class="card tile"><h2>Beneficio del giorno</h2><div class="figure">{{ eur(d.totals.benefitEur) }}</div>
            <div class="sub">immesso + risparmio</div></div>
          <div class="card tile export"><h2>Energia immessa</h2><div class="figure">{{ eur(d.totals.exportValueEur) }}</div>
            <div class="sub">{{ kwh(d.totals.exportKwh) }} · {{ mwh(d.totals.capturedPriceEurMwh) }}</div></div>
          <div class="card tile self"><h2>Risparmio da autoconsumo</h2><div class="figure">{{ eur(d.totals.savingsEur) }}</div>
            <div class="sub">{{ kwh(d.totals.selfConsumptionKwh) }} autoconsumati</div></div>
          @if (d.totals.consumptionKwh != null || d.totals.importKwh != null) {
            <div class="card tile house"><h2>Consumo della casa</h2><div class="figure">{{ kwh(d.totals.consumptionKwh) }}</div>
              <div class="sub">{{ kwh(d.totals.importKwh) }} prelevati · {{ eur(d.totals.importCostEur) }} costo variabile</div></div>
          }
        </div>
        @if (missingPrices()) {
          <div class="notice warn">Mancano i prezzi GME in alcuni intervalli: lì l'energia immessa non ha un valore. Vedi «Stato».</div>
        }
        @if (d.totals.incomplete) { <div class="notice warn">Mancano dati in alcuni intervalli del giorno: il totale è parziale.</div> }
        @if (d.totals.savingsUnavailable) {
          <div class="notice warn">Il risparmio non è calcolato in alcuni intervalli: manca l'offerta luce, la parte regolata o il consumo della casa. Vedi «Bollette» e «Stato».</div>
        }
        @if (d.totals.gridIncomplete) {
          <div class="notice warn">Il prelievo dalla rete manca in alcune ore (meter non letto): consumo e prelievo del giorno sono parziali.</div>
        }
        @if (mixedResolution()) { <div class="notice warn">Alcune ore hanno solo il dato orario: valgono come blocco unico al prezzo dell'ora.</div> }
        <section class="card chart-card">
          <h2>Energia {{ unit() }}</h2>
          <p class="muted">Dove va l'energia dei pannelli — consumata in casa (autoconsumo) o immessa in rete — e quanto la
            casa prende dalla rete. Con la batteria l'autoconsumo continua anche di sera.</p>
          <div echarts class="chart" [options]="energyChart()" (chartInit)="link($event)"></div>
        </section>
        <section class="card chart-card">
          <h2>Euro {{ unit() }}</h2>
          <p class="muted">Il beneficio: valore dell'immesso (al prezzo zonale) più risparmio dell'autoconsumo (al prezzo della
            bolletta). Il costo del prelievo è quanto si paga per l'energia presa dalla rete, senza le quote fisse.</p>
          <div echarts class="chart short" [options]="euroChart()" (chartInit)="link($event)"></div>
        </section>
        <section class="card chart-card">
          <h2>Prezzi {{ unit() }} (€/kWh)</h2>
          <p class="muted">Un kWh immesso vale il prezzo zonale, un kWh autoconsumato vale il prezzo della bolletta (parte
            variabile): quando la linea verde sta sopra la blu, conviene consumare l'energia prodotta invece di immetterla.</p>
          <div echarts class="chart short" [options]="priceChart()" (chartInit)="link($event)"></div>
        </section>
        <details class="card data-table">
          <summary>Tabella dei dati del giorno</summary>
          <div class="table-wrap">
            <table>
              <thead><tr><th>Ora</th><th>Fascia</th><th class="num">Immessa</th><th class="num">Autoconsumo</th>
                <th class="num">Prelievo</th><th class="num">Consumo</th><th class="num">Prezzo zonale</th>
                <th class="num">Prezzo bolletta</th><th class="num">Valore immesso</th><th class="num">Risparmio</th></tr></thead>
              <tbody>
                @for (r of d.rows; track r.startUtc) {
                  <tr>
                    <td>{{ r.localLabel }}@if (r.resolution === 'Hour') { <span class="muted"> (ora)</span> }</td>
                    <td>{{ r.band }}</td>
                    <td class="num">{{ kwh(r.exportKwh) }}</td>
                    <td class="num">{{ kwh(r.selfConsumptionKwh) }}</td>
                    <td class="num">{{ kwh(r.importKwh) }}</td>
                    <td class="num">{{ kwh(r.consumptionKwh) }}</td>
                    <td class="num">{{ mwh(r.zonalEurMwh) }}</td>
                    <td class="num">{{ eurKwh(r.billPriceEurKwh) }}</td>
                    <td class="num">{{ eur(r.exportValueEur) }}</td>
                    <td class="num">{{ eur(r.savingsEur) }}</td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
        </details>
      }

      @if (summary(); as s) {
        <div class="tiles">
          <div class="card tile"><h2>Questo mese</h2><div class="figure">{{ eur(s.month.benefitEur) }}</div>
            <div class="sub">{{ eur(s.month.exportValueEur) }} immesso · {{ eur(s.month.savingsEur) }} risparmio</div></div>
          <div class="card tile"><h2>Da inizio anno</h2><div class="figure">{{ eur(s.year.benefitEur - s.annualFixedCostsEur) }}</div>
            <div class="sub">{{ eur(s.year.exportValueEur) }} immesso · {{ eur(s.year.savingsEur) }} risparmio
              @if (s.annualFixedCostsEur > 0) { · − {{ eur(s.annualFixedCostsEur) }} costi fissi }</div></div>
          @if (s.bestDay; as b) {
            <div class="card tile"><h2>Giorno migliore</h2><div class="figure">{{ eur(b.totals.benefitEur) }}</div>
              <div class="sub">{{ long(b.period) }}</div></div>
          }
        </div>
      }
      <p class="muted">Stime: il GSE liquida sulle misure del distributore, non su quelle dell'impianto.</p>
    </div>
  `,
})
export class TodayPage {
  private readonly api = inject(Api);
  private readonly router = inject(Router);

  /** Dalla rotta <code>giorno/:date</code>; vuoto = oggi. */
  readonly date = input<string>();

  protected readonly today = todayIt();
  protected readonly day = computed(() => this.date() ?? this.today);
  protected readonly data = signal<DayValuation | null>(null);
  protected readonly summary = signal<Summary | null>(null);
  protected readonly error = signal<string | null>(null);
  protected readonly title = computed(() => (this.day() === this.today ? 'Oggi' : longDate(this.day())));
  protected readonly missingPrices = computed(() => this.data()?.rows.some(r => r.exportKwh != null && r.zonalEurMwh == null) ?? false);
  // Se tutto il giorno è orario lo dice già il titolo dei grafici («per ora»): l'avviso serve solo quando si mescolano.
  protected readonly mixedResolution = computed(() => {
    const rows = this.data()?.rows ?? [];
    return rows.some(r => r.resolution === 'Hour') && rows.some(r => r.resolution === 'Quarter');
  });

  protected readonly eur = fmtEur;
  protected readonly kwh = fmtKwh;
  protected readonly mwh = fmtEurMwh;
  protected readonly eurKwh = fmtEurKwh;
  protected readonly long = longDate;

  /** «per ora» o «per quarto d'ora», secondo le righe del giorno. */
  protected readonly unit = computed(() => {
    const rows = this.data()?.rows ?? [];
    return rows.length > 0 && rows.every(r => r.resolution === 'Hour') ? 'per ora' : "per quarto d'ora";
  });

  protected readonly energyChart = computed<EChartsCoreOption>(() => {
    const rows = this.data()?.rows ?? [];
    return {
      tooltip: axisTooltip([SELF, EXPORT, HOUSE, IMPORT], i => this.slotTitle(rows[i]), i => this.slotNote(rows[i])),
      legend: legend(),
      grid: grid(),
      xAxis: categoryAxis(rows.map(r => r.localLabel)),
      yAxis: valueAxis('kWh', v => kwhAxis.format(v)),
      series: [
        bar(SELF, rows.map(r => r.selfConsumptionKwh), 'sole', rows.map(r => !r.exportKwh)),
        bar(EXPORT, rows.map(r => r.exportKwh), 'sole'),
        line(HOUSE, rows.map(r => r.consumptionKwh), { step: true }),
        bar(IMPORT, rows.map(r => r.importKwh), 'rete'),
      ],
    };
  });

  protected readonly euroChart = computed<EChartsCoreOption>(() => {
    const rows = this.data()?.rows ?? [];
    return {
      tooltip: axisTooltip([SAVINGS, EXPORT_VALUE, IMPORT_COST], i => this.slotTitle(rows[i])),
      legend: legend(),
      grid: grid(),
      xAxis: categoryAxis(rows.map(r => r.localLabel)),
      yAxis: valueAxis('€', v => eurAxis.format(v)),
      series: [
        bar(SAVINGS, rows.map(r => r.savingsEur), 'beneficio', rows.map(r => !r.exportValueEur)),
        bar(EXPORT_VALUE, rows.map(r => r.exportValueEur), 'beneficio'),
        bar(IMPORT_COST, rows.map(r => r.importCostEur), 'costo'),
      ],
    };
  });

  // Il prezzo zonale arriva in €/MWh: qui si cambia solo l'unità (÷ 1000) per confrontarlo con la bolletta.
  protected readonly priceChart = computed<EChartsCoreOption>(() => {
    const rows = this.data()?.rows ?? [];
    return {
      tooltip: axisTooltip([ZONAL, BILL], i => this.slotTitle(rows[i])),
      legend: legend(),
      grid: grid(),
      xAxis: categoryAxis(rows.map(r => r.localLabel)),
      yAxis: valueAxis('€/kWh', v => priceAxis.format(v)),
      series: [
        line(ZONAL, rows.map(r => (r.zonalEurMwh == null ? null : r.zonalEurMwh / 1000)), { step: true }),
        line(BILL, rows.map(r => r.billPriceEurKwh), { step: true }),
      ],
    };
  });

  /** I grafici del giorno si muovono insieme: stesso intervallo evidenziato in tutti. */
  protected link(chart: ECharts) {
    chart.group = GROUP;
    connect(GROUP);
  }

  private slotTitle(r: ValuationRow | undefined): string {
    if (!r) return '';
    return `${r.localLabel}${r.resolution === 'Hour' ? ' (ora intera)' : ''} · fascia ${r.band}`;
  }

  private slotNote(r: ValuationRow | undefined): string {
    switch (r?.selfConsumptionBasis) {
      case 'Reported': return 'Autoconsumo dichiarato dal fornitore';
      case 'Balance': return 'Autoconsumo dal bilancio dei flussi';
      case 'Measured': return 'Autoconsumo da consumo e prelievo misurati';
      default: return 'Autoconsumo non disponibile';
    }
  }

  constructor() {
    effect(() => void this.load(this.day()));
    this.api.summary().then(s => this.summary.set(s), () => undefined);
  }

  protected go(days: number) { this.goTo(addDays(this.day(), days)); }

  protected goTo(date: string) {
    if (date) void this.router.navigate(date === this.today ? ['/'] : ['/giorno', date]);
  }

  private async load(date: string) {
    this.error.set(null);
    try {
      this.data.set(await this.api.day(date));
    } catch (e) {
      this.data.set(null);
      this.error.set(errorMessage(e));
    }
  }
}
