import { Component, computed, effect, inject, signal } from '@angular/core';
import { NgxEchartsDirective } from 'ngx-echarts';
import type { EChartsCoreOption } from 'echarts/core';
import { Api, MonthTotals, errorMessage } from '../api';
import { fmtEurMwh, shortMonth, todayIt } from '../format';
import { SeriesSpec, axisTooltip, categoryAxis, grid, legend, line, valueAxis } from '../charts';

const priceAxis = new Intl.NumberFormat('it-IT', { maximumFractionDigits: 0 });
const monthName = (month: string) =>
  new Intl.DateTimeFormat('it-IT', { month: 'long', year: 'numeric', timeZone: 'UTC' }).format(new Date(`${month}-15T12:00:00Z`));
const CAPTURED: SeriesSpec = { name: 'Prezzo catturato', color: '--export', fmt: fmtEurMwh };
const ZONAL: SeriesSpec = { name: 'Media zonale', color: '--price', fmt: fmtEurMwh };

/**
 * «Prezzo catturato»: il prezzo medio che l'impianto ha ottenuto (valore / energia immessa) contro la
 * media del prezzo zonale. Se il primo è più basso, l'impianto produce nelle ore in cui il prezzo cala.
 */
@Component({
  selector: 'app-captured-price',
  imports: [NgxEchartsDirective],
  template: `
    <div class="page">
      <div class="toolbar">
        <h1>Prezzo catturato {{ year() }}</h1>
        <button (click)="year.set(year() - 1)" aria-label="Anno prima">‹</button>
        <button (click)="year.set(year() + 1)" [disabled]="year() >= thisYear" aria-label="Anno dopo">›</button>
      </div>
      @if (error()) { <div class="notice error">{{ error() }}</div> }
      <section class="card chart-card">
        <h2>Prezzo ottenuto contro prezzo medio</h2>
        <p class="muted">Il prezzo catturato è il valore dell'immesso diviso per l'energia immessa: quanto ha reso in media ogni
          MWh. La media zonale è il prezzo medio del mese, pesato sulla durata degli intervalli. Se la linea arancio sta sotto
          la blu, l'impianto immette soprattutto nelle ore centrali, quando il prezzo scende.</p>
        <div echarts class="chart" [options]="chart()"></div>
      </section>
      <div class="card table-wrap">
        <table>
          <thead><tr><th>Mese</th><th class="num">Catturato</th><th class="num">Media zonale</th><th class="num">Rapporto</th></tr></thead>
          <tbody>
            @for (m of months(); track m.month) {
              <tr>
                <td>{{ label(m.month) }}</td>
                <td class="num">{{ mwh(m.totals.capturedPriceEurMwh) }}</td>
                <td class="num">{{ mwh(m.totals.averageZonalEurMwh) }}</td>
                <td class="num">{{ ratio(m) }}</td>
              </tr>
            }
          </tbody>
        </table>
      </div>
      <p class="muted">Un rapporto sotto il 100% dice quanto pesa produrre nelle ore centrali, quando il prezzo zonale scende.</p>
    </div>
  `,
})
export class CapturedPricePage {
  private readonly api = inject(Api);
  protected readonly thisYear = +todayIt().slice(0, 4);
  protected readonly year = signal(this.thisYear);
  protected readonly months = signal<MonthTotals[]>([]);
  protected readonly error = signal<string | null>(null);
  protected readonly mwh = fmtEurMwh;
  protected readonly label = shortMonth;

  protected readonly chart = computed<EChartsCoreOption>(() => {
    const months = this.months();
    return {
      tooltip: axisTooltip([CAPTURED, ZONAL], i => monthName(months[i]?.month ?? ''),
        i => (months[i] ? `Rapporto: ${this.ratio(months[i])}` : '')),
      legend: legend(),
      grid: grid(),
      xAxis: categoryAxis(months.map(m => shortMonth(m.month))),
      // Le due linee si confrontano fra loro: l'asse parte dal loro intervallo, non da zero.
      yAxis: { ...valueAxis('€/MWh', v => priceAxis.format(v)), scale: true },
      series: [
        line(CAPTURED, months.map(m => m.totals.capturedPriceEurMwh), { symbols: true }),
        line(ZONAL, months.map(m => m.totals.averageZonalEurMwh), { symbols: true }),
      ],
    };
  });

  constructor() {
    effect(() => void this.load(this.year()));
  }

  protected ratio(m: MonthTotals): string {
    const { capturedPriceEurMwh: c, averageZonalEurMwh: a } = m.totals;
    return c == null || a == null || a === 0 ? '—' : `${Math.round((c / a) * 100)}%`;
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
