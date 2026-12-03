import { Component, computed, effect, inject, signal } from '@angular/core';
import { NgxEchartsDirective } from 'ngx-echarts';
import type { EChartsCoreOption } from 'echarts/core';
import { Api, MonthTotals, errorMessage } from '../api';
import { fmtEur, fmtKwh, shortMonth, todayIt, token } from '../format';
import { SeriesSpec, axisTooltip, bar, categoryAxis, grid, legend, line, valueAxis } from '../charts';

const eurAxis = new Intl.NumberFormat('it-IT', { style: 'currency', currency: 'EUR', maximumFractionDigits: 0 });
const kwhAxis = new Intl.NumberFormat('it-IT', { maximumFractionDigits: 0 });
const monthName = (month: string) =>
  new Intl.DateTimeFormat('it-IT', { month: 'long', year: 'numeric', timeZone: 'UTC' }).format(new Date(`${month}-15T12:00:00Z`));

const SAVINGS: SeriesSpec = { name: 'Risparmio', color: '--self', fmt: fmtEur };
const EXPORT_VALUE: SeriesSpec = { name: 'Valore immesso', color: '--export', fmt: fmtEur };
const GSE: SeriesSpec = { name: 'Pagato GSE', color: '--price', fmt: fmtEur };
const CUMULATIVE: SeriesSpec = { name: 'Beneficio cumulato', color: '--self', fmt: fmtEur };
const SELF: SeriesSpec = { name: 'Autoconsumo', color: '--self', fmt: fmtKwh };
const EXPORT: SeriesSpec = { name: 'Immessa', color: '--export', fmt: fmtKwh };
const HOUSE: SeriesSpec = { name: 'Consumo casa', color: '--consumption', fmt: fmtKwh };
const IMPORT: SeriesSpec = { name: 'Prelievo', color: '--import', fmt: fmtKwh };

/** «Andamento»: beneficio mensile dell'anno, cumulato e confronto con i pagamenti GSE. */
@Component({
  selector: 'app-trend',
  imports: [NgxEchartsDirective],
  styles: `.partial { text-decoration: underline dotted; }`,
  template: `
    <div class="page">
      <div class="toolbar">
        <h1>Andamento {{ year() }}</h1>
        <button (click)="year.set(year() - 1)" aria-label="Anno prima">‹</button>
        <button (click)="year.set(year() + 1)" [disabled]="year() >= thisYear" aria-label="Anno dopo">›</button>
      </div>
      @if (error()) { <div class="notice error">{{ error() }}</div> }
      <section class="card chart-card">
        <h2>Beneficio per mese</h2>
        <p class="muted">Valore dell'energia immessa più risparmio dell'autoconsumo, mese per mese. «Pagato GSE» è l'importo
          inserito a mano: la distanza dal valore immesso misura lo scarto fra il meter e le misure del distributore.</p>
        <div echarts class="chart" [options]="benefitChart()"></div>
      </section>
      <section class="card chart-card">
        <h2>Beneficio cumulato dell'anno</h2>
        <p class="muted">Quanto ha reso l'impianto da gennaio, sommando i mesi. I costi fissi annui non sono sottratti qui:
          li trovi in «Oggi», nel riquadro «Da inizio anno».</p>
        <div echarts class="chart short" [options]="cumulativeChart()"></div>
      </section>
      <section class="card chart-card">
        <h2>Energia per mese</h2>
        <p class="muted">Produzione divisa fra autoconsumo e immissione, consumo della casa e prelievo dalla rete. Prelievo e
          consumo ci sono solo dai mesi in cui è stato letto il meter.</p>
        <div echarts class="chart" [options]="energyChart()"></div>
      </section>
      <div class="card table-wrap">
        <table>
          <thead><tr><th>Mese</th><th class="num">Immessa</th><th class="num">Valore immesso</th><th class="num">Pagato GSE</th>
            <th class="num">Autoconsumo</th><th class="num">Risparmio</th><th class="num">Prelievo</th><th class="num">Consumo</th>
            <th class="num">Totale</th></tr></thead>
          <tbody>
            @for (m of months(); track m.month) {
              <tr>
                <td>{{ label(m.month) }}</td>
                <td class="num">{{ kwh(m.totals.exportKwh) }}</td>
                <td class="num">{{ eur(m.totals.exportValueEur) }}</td>
                <td class="num">{{ eur(m.gsePaymentEur) }}</td>
                <td class="num">{{ kwh(m.totals.selfConsumptionKwh) }}</td>
                <td class="num">{{ eur(m.totals.savingsEur) }}</td>
                <td class="num" [class.partial]="m.totals.gridIncomplete">{{ kwh(m.totals.importKwh) }}</td>
                <td class="num" [class.partial]="m.totals.gridIncomplete">{{ kwh(m.totals.consumptionKwh) }}</td>
                <td class="num"><strong>{{ eur(m.totals.benefitEur) }}</strong></td>
              </tr>
            }
          </tbody>
        </table>
      </div>
      <p class="muted">«Pagato GSE» è l'importo inserito a mano in «Bollette»: confrontato con il valore stimato misura lo scarto fra meter e distributore.
        Prelievo e consumo della casa vengono dal meter; sottolineati a puntini se mancano in una parte del mese, «—» se mancano del tutto.</p>
    </div>
  `,
})
export class TrendPage {
  private readonly api = inject(Api);
  protected readonly thisYear = +todayIt().slice(0, 4);
  protected readonly year = signal(this.thisYear);
  protected readonly months = signal<MonthTotals[]>([]);
  protected readonly error = signal<string | null>(null);
  protected readonly eur = fmtEur;
  protected readonly kwh = fmtKwh;
  protected readonly label = shortMonth;

  private readonly labels = computed(() => this.months().map(m => shortMonth(m.month)));

  protected readonly benefitChart = computed<EChartsCoreOption>(() => {
    const months = this.months();
    return {
      tooltip: axisTooltip([SAVINGS, EXPORT_VALUE, GSE], i => monthName(months[i]?.month ?? ''), i => this.partial(months[i])),
      legend: legend(),
      grid: grid(),
      xAxis: categoryAxis(this.labels()),
      yAxis: valueAxis('€', v => eurAxis.format(v)),
      series: [
        bar(SAVINGS, months.map(m => m.totals.savingsEur), 'beneficio', months.map(m => !m.totals.exportValueEur)),
        bar(EXPORT_VALUE, months.map(m => m.totals.exportValueEur), 'beneficio'),
        line(GSE, months.map(m => m.gsePaymentEur), { symbols: true }),
      ],
    };
  });

  protected readonly cumulativeChart = computed<EChartsCoreOption>(() => {
    const months = this.months();
    let running = 0;
    const cumulative = months.map(m => (running += m.totals.benefitEur));
    const series = line(CUMULATIVE, cumulative, { symbols: true });
    return {
      tooltip: axisTooltip([CUMULATIVE], i => monthName(months[i]?.month ?? '')),
      grid: { ...grid(), top: 32, right: 72 },
      xAxis: categoryAxis(this.labels()),
      yAxis: valueAxis('€', v => eurAxis.format(v)),
      series: [{
        ...series,
        areaStyle: { color: series.lineStyle.color, opacity: 0.1 },
        endLabel: { show: true, formatter: (p: { value: number }) => fmtEur(p.value), color: token('--text') },
      }],
    };
  });

  protected readonly energyChart = computed<EChartsCoreOption>(() => {
    const months = this.months();
    return {
      tooltip: axisTooltip([SELF, EXPORT, HOUSE, IMPORT], i => monthName(months[i]?.month ?? ''), i => this.partial(months[i])),
      legend: legend(),
      grid: grid(),
      xAxis: categoryAxis(this.labels()),
      yAxis: valueAxis('kWh', v => kwhAxis.format(v)),
      series: [
        bar(SELF, months.map(m => m.totals.selfConsumptionKwh), 'sole', months.map(m => !m.totals.exportKwh)),
        bar(EXPORT, months.map(m => m.totals.exportKwh), 'sole'),
        line(HOUSE, months.map(m => m.totals.consumptionKwh), { symbols: true }),
        bar(IMPORT, months.map(m => m.totals.importKwh), 'rete'),
      ],
    };
  });

  /** Nota del tooltip sui mesi con dati mancanti. */
  private partial(m: MonthTotals | undefined): string {
    if (!m) return '';
    const notes = [
      m.totals.incomplete ? 'mancano dati in alcuni intervalli' : '',
      m.totals.gridIncomplete ? 'prelievo e consumo parziali' : '',
    ].filter(Boolean);
    return notes.length ? `Attenzione: ${notes.join(', ')}` : '';
  }

  constructor() {
    effect(() => void this.load(this.year()));
  }

  private async load(year: number) {
    this.error.set(null);
    try {
      this.months.set(await this.api.months(year));
    } catch (e) {
      this.error.set(errorMessage(e));
    }
  }
}
