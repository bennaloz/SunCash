import { Component, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, SyncStatus, errorMessage } from '../api';
import { longDate, todayIt } from '../format';

/** «Stato»: esito dei job, intervalli mancanti, avvio manuale. */
@Component({
  selector: 'app-status',
  imports: [RouterLink],
  template: `
    <div class="page">
      <h1>Stato</h1>
      @if (error()) { <div class="notice error">{{ error() }}</div> }
      @if (status(); as s) {
        @if (s.regulatedChargesMissing) {
          <div class="notice warn">Manca la parte regolata ARERA: il risparmio da autoconsumo non si calcola.</div>
        }
        <section class="card table-wrap">
          <h2>Sincronizzazione · fornitore di energia: {{ s.activeSource }}</h2>
          <table>
            <thead><tr><th>Job</th><th>Ultimo successo</th><th>Storico completo</th><th>Ultimo messaggio</th><th></th></tr></thead>
            <tbody>
              @for (j of s.jobs; track j.job) {
                <tr>
                  <td>
                    <div class="job">{{ jobLabel[j.job] ?? j.job }}</div>
                    @if (j.stale && j.lastSuccessUtc) { <span class="badge warn">fermo da più di 24 ore</span> }
                  </td>
                  <td class="when" data-label="Ultimo successo">{{ j.lastSuccessUtc ? when(j.lastSuccessUtc) : 'mai' }}</td>
                  <td class="when" data-label="Storico completo">{{ j.cursor ? (j.cursorKind === 'CompleteFrom' ? 'dal ' : 'fino al ') + long(j.cursor) : '—' }}</td>
                  <td data-label="Ultimo messaggio">{{ j.lastError ?? '—' }}</td>
                  <td class="action"><button (click)="run(j.job)" [disabled]="running() === j.job">{{ running() === j.job ? 'In corso…' : 'Avvia ora' }}</button></td>
                </tr>
              }
            </tbody>
          </table>
          @if (lastRun()) { <p class="muted">{{ lastRun() }}</p> }
        </section>
        <section class="card reimport">
          <h2>Rileggi l'energia dal fornitore</h2>
          <p class="muted">Rimette in coda i giorni già importati, da una data fino a oggi: il job li rilegge con i dati che il
            fornitore dà adesso (ad esempio il prelievo dal meter, che prima non si leggeva). Va piano, un giorno all'ora,
            dal più recente indietro; intanto i giorni non ancora riletti restano come sono. L'energia salvata non si cancella.</p>
          <div class="row">
            <label>Dal giorno <input #from type="date" [max]="today" (input)="reimportFrom.set(from.value)" /></label>
            <button class="primary" (click)="reimport()" [disabled]="!reimportFrom() || reimportFrom() > today || reimporting()">
              {{ reimporting() ? 'In corso…' : 'Rileggi' }}</button>
          </div>
          @if (reimportResult()) { <p class="notice ok">{{ reimportResult() }}</p> }
        </section>
        <section class="card">
          <h2>Giorni con dati mancanti (ultimi 30)</h2>
          @for (d of s.daysWithGaps; track d) {
            <a class="button gap" [routerLink]="['/giorno', d]">{{ long(d) }}</a>
          } @empty { <p class="muted">Nessun buco negli ultimi 30 giorni.</p> }
        </section>
      }
    </div>
  `,
  styles: `
    .gap { display: inline-block; margin: 0 6px 6px 0; text-decoration: none; }
    td { vertical-align: middle; }
    .job { font-weight: 600; }
    .job + .badge { margin-top: 4px; }
    td.when { white-space: nowrap; }
    .reimport .row { display: flex; flex-wrap: wrap; align-items: end; gap: 12px; margin-top: 8px; }
    .reimport label { flex: 0 1 220px; }
    .reimport .notice { margin: 12px 0 0; background: var(--surface-2); color: var(--text); }
    /* Sul telefono la tabella diventa una scheda per job: niente scorrimento laterale. */
    @media (max-width: 860px) {
      table, tbody, tr, td { display: block; width: auto; }
      thead { display: none; }
      tr { padding: 8px 0; border-bottom: 1px solid var(--border); }
      td { border: none; padding: 2px 0; white-space: normal; }
      td[data-label]::before { content: attr(data-label) ': '; color: var(--text-muted); }
      td.action { padding-top: 6px; }
    }
  `,
})
export class StatusPage {
  private readonly api = inject(Api);
  protected readonly status = signal<SyncStatus | null>(null);
  protected readonly error = signal<string | null>(null);
  protected readonly running = signal<string | null>(null);
  protected readonly lastRun = signal<string | null>(null);
  protected readonly long = longDate;
  protected readonly today = todayIt();
  protected readonly reimportFrom = signal('');
  protected readonly reimporting = signal(false);
  protected readonly reimportResult = signal<string | null>(null);
  protected readonly jobLabel: Record<string, string | undefined> = { 'gme-prices': 'Prezzi GME', 'energy-import': 'Energia dell’impianto', 'db-backup': 'Backup del database' };

  constructor() {
    void this.load();
  }

  protected when(utc: string): string {
    return new Intl.DateTimeFormat('it-IT', { dateStyle: 'medium', timeStyle: 'short', timeZone: 'Europe/Rome' }).format(new Date(utc));
  }

  protected async run(job: string) {
    this.running.set(job);
    this.lastRun.set(null);
    try {
      const outcome = await this.api.runJob(job);
      this.lastRun.set(outcome.status === 'Done' ? 'Completato.' : outcome.message ?? outcome.status);
      await this.load();
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.running.set(null);
    }
  }

  protected async reimport() {
    const from = this.reimportFrom();
    const days = Math.round((Date.parse(this.today) - Date.parse(from)) / 86_400_000) + 1;
    if (!confirm(`Rileggere ${days} giorni, dal ${longDate(from)} a oggi? Ci vorranno circa ${days} ore.`)) return;
    this.reimporting.set(true);
    this.reimportResult.set(null);
    this.error.set(null);
    try {
      const r = await this.api.reimportEnergy(from);
      this.reimportResult.set(r.markedReadings === 0
        ? `Nessuna misura dal ${longDate(r.from)}: non c'è niente da rileggere, i giorni mancanti il job li legge già da solo.`
        : `Rimesse in coda ${r.markedReadings} misure dal ${longDate(r.from)} al ${longDate(r.to)}. Il job le rilegge un giorno all'ora: «Storico completo» qui sopra si accorcia e poi torna indietro man mano.`);
      await this.load();
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.reimporting.set(false);
    }
  }

  private async load() {
    try {
      this.status.set(await this.api.syncStatus());
    } catch (e) {
      this.error.set(errorMessage(e));
    }
  }
}
