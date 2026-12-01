# Istruzioni di progetto — SunCash

SunCash mostra quanto rende l'impianto fotovoltaico, per quarto d'ora, ora, giorno e mese,
sommando due voci: il **valore dell'energia immessa** (kWh immessi × prezzo zonale MGP del GME)
e il **risparmio da autoconsumo** (kWh autoconsumati × prezzo variabile della bolletta). I dati
dell'impianto arrivano da un fornitore intercambiabile (oggi Huawei FusionSolar). Un solo utente
(il proprietario dell'impianto), un solo impianto, niente multi-tenant.

**Source of truth: [`docs/analisi.md`](docs/analisi.md).** Questo file ne riassume le regole che
valgono a ogni modifica e non le ripete per esteso: per formule, schema, endpoint e flussi delle
API esterne si legge l'analisi. Se una decisione cambia, si aggiorna **prima** l'analisi e poi,
se serve, questo riassunto — mai il contrario, così i due testi non si contraddicono.

## ⛔ Repository pubblico: cosa non entra mai

- **Segreti**: solo `dotnet user-secrets` (sviluppo) e variabili d'ambiente (container). Mai in
  `appsettings*.json`, test, issue, commit.
- **Dati dell'impianto**: niente `stationCode`, nome impianto, indirizzo, coordinate, numeri di
  serie, potenza installata — né in codice, né in test, né in screenshot. Gli esempi usano
  segnaposto (`<segreto>`, `<prefisso>`).
- **Offerta luce e bollette reali**: vivono nel database, inserite dall'app; nel repo solo esempi.
  La parte regolata ARERA (`regulated_charges`) invece è pubblica e sta nel repo.
- **Fixture dei fornitori di energia**: anonimizzate (codici sostituiti, valori alterati, struttura identica).
- **Fixture GME**: sintetiche, nel formato reale. I dati GME non si ridistribuiscono.
- **File reali**: solo in `tests/fixtures.local/` (ignorata da git); i test che li usano sono
  marcati e girano solo in locale.
- **Database e backup** (`*.db`, `*.db-wal`, `*.db-shm`): mai nel repo.

Prima di ogni commit: `git diff --cached` e controllare che non ci sia nulla di quanto sopra.

## Regole di dominio che non si negoziano

- **Il valore in euro non si salva mai**: si salvano energia, prezzi e tariffe grezzi, valore e
  risparmio li calcola **solo** `ValuationCalculator` nel dominio, al momento della lettura. Un
  cambio di regola non richiede migrazioni di dati. ⛔ Niente view SQL che ripetono il calcolo:
  sarebbero una seconda copia della regola (deciso il 2026-10-28, vedi analisi «Modello dati»).
- **Prezzo del calcolo = prezzo zonale MGP** della zona configurata (`Valuation:Zone`, nessuna
  zona cablata nel codice). Il **PUN** si importa solo come riferimento nei grafici, non entra
  nel valore dell'immesso; serve al risparmio solo se l'offerta luce è indicizzata al PUN.
- **Regime** (`RidZonale` | `RidPmg`) da configurazione; il PMG sta nella tabella
  `price_floors(year, eur_mwh)`, non in costanti.
- **Autoconsumo** = consumo − prelievo. C'è una **batteria**: se il fornitore non dà il consumo
  si usa l'autoconsumo che dichiara lui (`Reported`) e, se manca anche quello, il bilancio
  (prodotta − immessa − carica + scarica: il prelievo si elide), **mai** prodotta − immessa; la riga dichiara la base usata. Il prezzo è solo la parte **variabile** della bolletta
  (energia, perdite, trasporto e oneri variabili, accise, IVA): le quote fisse non si evitano.
  Due tabelle con data di validità, mai in configurazione: `tariffs` (offerta dell'utente; oggi
  modulo manuale, domani codice offerta ARERA o PDF — tutte le vie scrivono lì, colonna `origin`)
  e `regulated_charges` (trasporto, oneri, accise, IVA: dati ARERA nel repo).
- **Granularità**: dati a 5 minuti del meter → aggregati a 15 minuti con prezzo a 15 minuti;
  solo dato orario → prezzo orario, ora come blocco unico. Ogni riga dichiara la sua
  `Resolution` (`Quarter` | `Hour`).
- **Tempo**: tutto in UTC nel database (epoch in secondi, `INTEGER`); conversioni con
  `TimeZoneInfo` `Europe/Rome`, **mai offset fissi**. Data italiana, etichetta locale e fascia ARERA
  le calcola **solo** `ItalianTime`/`TimeSlotCalendar`, mai il database (SQLite non conosce i fusi). I giorni del cambio d'ora hanno 92 e 100 quarti d'ora e vanno testati.
- **Costi fissi e corrispettivo GSE**: solo nel cumulato, mai nel valore orario.
- **Import idempotenti**: ogni scrittura è un upsert sulla chiave primaria.
- **I numeri sono una stima**: il GSE liquida sulle misure del distributore, non del meter.

## Architettura in breve

```text
src/SunCash.Domain/          tipi, calcolatore, fusi orari, fasce ARERA — NESSUNA dipendenza esterna
src/SunCash.Infrastructure/  EF Core (SQLite), client GME, parser
  Energy/<Fornitore>/        un fornitore di energia = una cartella che implementa IEnergySource
src/SunCash.Api/             ASP.NET Core: endpoint + BackgroundService dei due job
src/SunCash.Web/             Angular 21, Node 24 — nessuna logica di calcolo, nessuna conversione di fuso;
                             colori e misure solo dai token di src/styles.css (chiaro e scuro, mobile ≤860px)
tests/…                      Domain / Infrastructure (WireMock.Net, SQLite su file) / Api
```

- .NET 10, SQLite (un file, WAL attivo, energia in Wh `INTEGER`, prezzi `REAL`, arrotondamento
  al centesimo solo in presentazione), configurazione con `IOptions<T>` validate all'avvio.
- I job scrivono solo dati grezzi; l'API li legge, li passa al calcolatore e scrive solo i dati manuali
  (`tariffs`, `bills`, `gse_payments`).
- SQLite vuole **un solo processo che scrive** e **mai un file system di rete**: i job (anche il
  backup `db-backup`, con `VACUUM INTO`) restano nell'host dell'API, il volume è su disco locale.
- Ogni job passa da `SyncJobRunner`: un'esecuzione alla volta, esito sempre in `sync_state`. Un job
  nuovo implementa `ISyncJob` e aggiunge la sua riga in `ServiceCollectionExtensions.Schedules`.
- ⚠️ Il `.gitignore` standard di .NET ignora le cartelle `Backup*/`: per questo il backup sta in
  `DbBackup/`. Dopo aver creato una cartella, controllare con `git status` che sia davvero tracciata.
- Su Azure App Service (`docs/deploy-azure.md`, workflow `Deploy` con publish profile come
  idrosistemi; app `suncash-bennaloz` nel piano Linux `asp-bb-project`) l'API serve anche il
  frontend da `wwwroot`. Il disco locale (`/tmp`) non sopravvive a un riavvio: il database riparte
  dall'ultimo backup in `/home` (`DatabaseRestore`): il backup gira **ogni ora**, perché quello allo
  spegnimento non è garantito (riavvii notturni senza backup, 2026-11-07 e 08).
  ⛔ Mai puntare la connessione SQLite su `/home` (è storage di rete). Una sola istanza, Always On, login Microsoft attivo. La strada Container Apps
  è stata tolta il 2026-10-28 e non va ripresa.
- Le credenziali GME sono facoltative all'avvio (il job lo segnala in «Stato»); quelle del
  fornitore di energia no.
- Le date in ingresso all'API sono in ora italiana (`yyyy-MM-dd`); le risposte portano il
  timestamp UTC **e** l'etichetta locale già calcolata.
- **Fornitori di energia intercambiabili**: tutto ciò che è specifico di un fornitore (login,
  rate limit, codici d'errore, nomi dei campi) sta nella sua implementazione di `IEnergySource`.
  Job `energy-import`, schema, calcolo e API **non nominano mai un fornitore**: se serve farlo, il
  contratto è sbagliato. Un fornitore attivo alla volta (`Energy:Provider`), opzioni sotto
  `Energy:<Fornitore>`, misure distinte per `source`.

### Client esterni — vincoli che costano se ignorati

- **FusionSolar**: una sola sessione attiva, token in memoria, re-login solo a sessione scaduta.
  Controllare sempre `success`/`failCode` anche con HTTP 200. **Una chiamata a `getKpiStationHour`
  per esecuzione** (`FusionSolar:MaxDaysPerRun`): la seconda a pochi minuti prende «frequenza
  eccessiva». Il job sceglie il giorno per priorità (ieri, oggi, storico dal più recente indietro)
  e su «frequenza eccessiva» **si ferma fino al ciclo successivo**: i retry ravvicinati allungano il blocco.
  Il prelievo viene dal meter (`getDevList` → `devTypeId` 47, poi **una** `getDevHistoryKpi` per
  esecuzione, contatori cumulativi a 5 minuti); quale contatore è il prelievo è `<DA VERIFICARE>`
  (`Fields:MeterImport`/`MeterExport`). Errori del meter diversi da 407 → righe salvate senza prelievo.
  Il consumo della casa lo ricava solo il dominio dal bilancio e non cambia la base dell'autoconsumo.
- **GME**: login `/Auth` (JWT) a ogni esecuzione, `RequestData`, `contentResponse` = zip in
  Base64 decompresso in memoria. Il JWT **dura 5 minuti**: su 401 il client rifà il login una volta.
  Quota stretta: **100 connessioni all'ora**, quindi un mese per richiesta e 40 secondi fra due
  richieste (stesso `EndpointThrottle` di FusionSolar, in `Http/`); su **429** il job si ferma con
  «riprova più tardi», mai un nuovo tentativo nella stessa esecuzione.

## `<DA VERIFICARE>`: non inventare

L'analisi marca come `<DA VERIFICARE>` ciò che non è ancora noto (conferma dei codici `failCode`, orario di pubblicazione MGP, 4 ottobre nelle fasce,
meccanismo PMG, granularità GSE). **Non si riempiono a intuito**: si lasciano configurabili o
come costanti nominate con un commento `// DA VERIFICARE: …` che rimanda all'analisi, e quando
il valore è verificato si aggiorna l'analisi.

## Piano di lavoro

Nove milestone, ognuna con il suo criterio di «fatto» in
[`docs/analisi.md` § Piano di sviluppo](docs/analisi.md#piano-di-sviluppo-per-claude-code):

1. Scheletro · 2. Dominio e calcolo · 3. Client GME · 4. Fornitori di energia e FusionSolar ·
5. Persistenza e valorizzazione · 6. API · 7. Frontend · 8. Deploy · 9. Confronto con la realtà

Una milestone si chiude solo quando il suo criterio è verificato, non quando compila. Modbus come
secondo fornitore è fuori dalle milestone.

## Test

- Dominio testato senza I/O: cambio d'ora (92/96/100 quarti), ricaduta al prezzo orario,
  regimi di valorizzazione, fasce ARERA nei festivi, i tre tipi di offerta luce.
- Client esterni contro server finti (WireMock.Net), mai contro i servizi reali in CI.
- Persistenza su SQLite vero (file temporaneo), mai sul provider InMemory di EF Core.
- Il job `energy-import` si testa con un fornitore finto: prova che il contratto basta.
- I totali letti dal database devono coincidere con il calcolatore applicato agli stessi dati in memoria.

## Git

- Rami di lavoro dedicati, mai commit diretti sul ramo principale.
- Messaggi in stile Conventional Commits (`feat:`, `fix:`, `docs:`, `chore:`, …).
- La CI (GitHub Actions) esegue build e `dotnet test`; si guarda che sia verde prima di
  mergiare.
