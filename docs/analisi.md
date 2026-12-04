# Analisi app guadagni fotovoltaico

Oct 28, 2026 · @Riccardo Beninatto

> **Revisione 2026-10-28.** Rispetto alla prima stesura: database **SQLite** al posto di
> PostgreSQL; lettura dell'energia pensata per **più fornitori** (FusionSolar è il primo, non
> l'unico); il **risparmio da autoconsumo** entra nel perimetro della prima versione; il calcolo
> vive **solo nel calcolatore di dominio**, non anche in view SQL (vedi «Modello dati»).

## Nome dell'app

Nome scelto: **SunCash**. Dice subito cosa mostra l'app, cioè i soldi che porta l'impianto. Repo GitHub `SunCash`, namespace `SunCash.*`.

Scartati: Quartino, SunSpot, SunCashback (troppo lungo, richiama i programmi di rimborso), SolarCash (una sillaba in più, suona da azienda del settore).

## Obiettivo e perimetro

SunCash mostra quanto rende l'impianto, giorno per giorno e ora per ora, sommando due voci:

- **valore dell'energia immessa**: kWh immessi per il prezzo zonale MGP pubblicato dal GME nello stesso intervallo;
- **risparmio da autoconsumo**: kWh prodotti e consumati in casa per il prezzo che la propria offerta luce avrebbe fatto pagare per prelevarli dalla rete.

L'utente è uno solo: il proprietario dell'impianto. L'app gira in casa o su un piccolo hosting e non è multi-tenant.

Cosa fa nella prima versione:

- importa ogni ora energia immessa, prelevata, prodotta e consumata dal fornitore di dati dell'impianto (oggi Huawei FusionSolar);
- importa ogni giorno i prezzi MGP zonali e il PUN Index GME a 15 minuti;
- calcola il valore dell'energia immessa e il risparmio da autoconsumo per quarto d'ora, ora, giorno e mese;
- mostra una dashboard con grafici giornalieri e mensili e il cumulato da inizio anno;
- ricalcola lo storico quando cambia la regola di valorizzazione o la tariffa inserita.

Cosa resta fuori:

- lo scambio sul posto, che segue un'altra logica (contributo in conto scambio);
- la riconciliazione automatica con i pagamenti GSE, che restano un dato inserito a mano;
- più impianti e più utenti.

I numeri sono una stima. Il GSE liquida sulle misure del distributore, non su quelle del meter dell'impianto, quindi va previsto uno scarto, da misurare confrontando i primi mesi con gli estratti GSE. Anche il risparmio è una stima: dipende da quanto fedelmente la tariffa inserita riproduce la bolletta.

## Repository pubblico

Il codice sta in un repository GitHub pubblico, quindi nel repo non finiscono credenziali, dati dell'impianto né dati del GME.

- **Segreti**: solo `dotnet user-secrets` e variabili d'ambiente. Il `.gitignore` esclude `.env`, `appsettings.*.local.json`, i file di database (`*.db`, `*.db-wal`, `*.db-shm`) e i file di backup. Su GitHub vanno attivati secret scanning e push protection.
- **Dati dell'impianto**: niente `stationCode`, nomi impianto, indirizzi, coordinate, numeri di serie o potenza installata in codice, test, issue e screenshot. Le configurazioni di esempio usano solo segnaposto.
- **Dati della bolletta**: offerta e bollette reali si inseriscono dall'app e vivono nel database; nel repo solo valori di esempio. La parte regolata (ARERA) invece è pubblica e sta nel repo.
- **Fixture dei fornitori di energia**: anonimizzate, con codici sostituiti e valori alterati, ma struttura identica alla risposta reale.
- **Fixture GME**: sintetiche, nello stesso formato dei file reali, perché i dati del GME non si possono ridistribuire.
- **File reali**: solo in `tests/fixtures.local/`, ignorata da git. I test che li usano sono marcati e girano solo in locale.
- **Database e backup**: mai nel repo.

La zona di mercato è un parametro (`Valuation:Zone`): il codice non presuppone una zona specifica.

## Fonti dati

Servono due tipi di fonte: un **fornitore di energia** (i dati dell'impianto) e il **GME** per i prezzi. Entrambe richiedono credenziali da chiedere prima di iniziare lo sviluppo.

### Energia: fornitori intercambiabili

La lettura dell'energia passa da un'interfaccia `IEnergySource`. Ogni fornitore (FusionSolar oggi; domani SolarEdge, Fronius, SMA, Modbus locale…) è un'implementazione a sé, in una propria cartella di `SunCash.Infrastructure`, con le proprie opzioni di configurazione. Il resto dell'app — job, database, calcolo, API — non sa quale fornitore è attivo.

Il contratto, in sostanza:

- **identità**: un id stabile (`fusionsolar-cloud`, `modbus`, …) che finisce nella colonna `source` delle misure;
- **capacità dichiarate**: granularità disponibili (5, 15, 60 minuti), profondità dello storico recuperabile, grandezze fornite (immessa, prelevata, prodotta, consumata, batteria);
- **lettura**: dato un giorno in ora italiana, restituisce le misure di quel giorno nel formato comune (`EnergyReading`), con l'energia in Wh;
- **limiti propri**: sessione, rate limit e codici d'errore sono affare dell'implementazione; verso il job il fornitore espone solo tre esiti — *fatto*, *riprova al prossimo ciclo*, *errore*.

Un impianto ha **un fornitore attivo alla volta** (`Energy:Provider`). Il cambio di fornitore è un evento raro: il nuovo riparte da dove si è fermato il vecchio, e le misure di entrambi restano distinte per `source`.

Aggiungere un fornitore vuol dire: una nuova implementazione di `IEnergySource`, la sua sezione di configurazione, le sue fixture anonimizzate, la registrazione nel contenitore. Nessuna modifica a job, schema o calcolo.

#### Primo fornitore: Huawei FusionSolar

La prima versione usa l'API cloud Northbound; Modbus TCP resta un fornitore successivo.

|  | Northbound API (cloud) | Modbus TCP (locale) |
| --- | --- | --- |
| Accesso | Account Northbound creato dall'installatore o dall'admin cliente in **System > Company Management** | Porta Modbus abilitata su SDongle o inverter, rete di casa |
| Granularità | Oraria (`getKpiStationHour`); 5 minuti dallo storico dispositivo (`getDevHistoryKpi`) | Lettura istantanea, campionabile a piacere |
| Limiti | Rate limit stretti per endpoint, una sola sessione attiva | Nessuno, ma una sola connessione Modbus alla volta sul dongle |
| Storico | Recuperabile a ritroso | Solo da quando l'app è in funzione |
| Dipende da | Cloud Huawei | App sempre accesa in rete locale |

Flusso Northbound:

1. `POST /thirdData/login` con `userName` e `systemCode`; il token torna nell'header `xsrf-token` e va rimandato come `XSRF-TOKEN`.
2. Elenco impianti per ricavare lo `stationCode`. `getStationList` è deprecato: si usa `stations` (`pageNo`) e, se l'account non è abilitato, `getStationList`. Se `Energy:FusionSolar:StationCode` è vuoto, l'app usa l'unico impianto dell'account e scrive il codice nel log; con più impianti chiede di configurarlo (deciso il 2026-10-28: nella UI SmartPVMS il codice `NE=…` non è facile da trovare). Nomi dei campi della risposta (`plantCode` o `stationCode`): `<DA VERIFICARE: risposta reale>`.
3. `POST /thirdData/getKpiStationHour` con `stationCodes` e `collectTime` (epoch in millisecondi del giorno): restituisce le righe orarie del giorno.
4. **Prelievo dalla rete dal meter** (deciso il 2026-12-01): i KPI orari non lo danno, quindi dopo `getKpiStationHour` il fornitore legge il meter sul punto di scambio.
   - Id del meter: `Energy:FusionSolar:Meter:DevId`, oppure, se è vuoto, l'unico dispositivo con `devTypeId` 47 («power sensor») che `POST /thirdData/getDevList` (`stationCodes`) restituisce per l'impianto, chiesto una volta per processo e scritto nel log. Con più meter chiede di configurarlo; senza meter il prelievo resta vuoto fino al riavvio.
   - `POST /thirdData/getDevHistoryKpi` con `devIds`, `devTypeId` 47, `startTime` e `endTime` in millisecondi: il giorno italiano più `Meter:ClosingMargin` (10 minuti), per avere la lettura che chiude l'ultima ora. Risposta attesa: `data[]` con `devId`, `collectTime` e `dataItemMap` a 5 minuti, con i contatori cumulativi in kWh.
   - Prelievo di un'ora = somma delle differenze fra letture consecutive del contatore, assegnate all'ora della lettura iniziale; un'ora senza letture resta senza prelievo; le differenze negative (contatore azzerato o sostituito) si scartano; Wh = kWh × 1000 arrotondato. Il prelievo va sulle righe orarie già lette, che restano a risoluzione oraria: il dettaglio a 15 minuti dal meter è un'estensione successiva.
   - Una sola chiamata a `getDevHistoryKpi` per esecuzione, con lo stesso `EndpointThrottle`. Su «frequenza eccessiva» (`407`) il fornitore risponde *riprova al prossimo ciclo* come per i KPI orari; ogni altro errore del meter (interfaccia non autorizzata, nessun meter, HTTP 404) lascia le righe senza prelievo con un avviso nel log, così la valorizzazione continua. `Energy:FusionSolar:Meter:Enabled = false` spegne la lettura.
   - Il fornitore registra nel log le chiavi di `dataItemMap` del meter una volta per processo e, ogni giorno, prelievo e immissione del meter accanto all'immessa dei KPI orari (`ongrid_power`).
   - Il consumo della casa Huawei non lo misura (nessun contatore sui carichi): lo ricava il dominio dal bilancio (vedi «Energia autoconsumata»).
   - I giorni già importati prima del meter restano senza prelievo: il job non rilegge i giorni completi.

Dominio base: il cluster della pagina FusionSolar web dell'utente, ad esempio `https://<cluster>.fusionsolar.huawei.com/thirdData/` (`uni002eu5…` → `eu5`). Verificato il 2026-10-28: con il cluster dell'indirizzo web il login Northbound riesce.

Campi KPI orari di `getKpiStationHour` (in kWh), verificati il 2026-10-28 sulla prima risposta reale: `PVYield`, `inverter_power`, `inverterYield`, `ongrid_power`, `chargeCap`, `dischargeCap`, `selfProvide`, `power_profit`, `theory_power`, `radiation_intensity`. **Prelievo e consumo della casa non ci sono.** SunCash legge:

| Grandezza | Campo | Note |
| --- | --- | --- |
| Immessa | `ongrid_power` | |
| Prodotta | `PVYield` | Energia dei pannelli. Non `inverter_power`: è l'uscita dell'inverter, che con una batteria ibrida può comprendere la scarica e nel bilancio la conterebbe due volte |
| Carica / scarica batteria | `chargeCap` / `dischargeCap` | |
| Autoconsumo dichiarato | `selfProvide` | Base `Reported`, vedi «Energia autoconsumata». **Comprende la scarica della batteria** (verificato il 2026-11-08 sul log di 17 giorni, dall'11 al 26 ottobre e il 6 novembre): `selfProvide` sta sempre molto sopra prodotta − immessa − carica, e circa 1,7-2,1 kWh al giorno sotto il bilancio prodotta − immessa − carica + scarica. La differenza fissa sono con ogni probabilità le perdite di conversione di inverter e batteria, che il bilancio conta come autoconsumo e FusionSolar no. Il fornitore continua a scrivere nel log i due totali per ogni giorno |
| Prelievo | meter, `reverse_active_cap` (`getDevHistoryKpi`) | Non nei KPI orari dell'impianto: viene dal contatore cumulativo del meter (punto 4 del flusso). Convenzione Huawei: potenza attiva positiva = immissione, quindi `active_cap` (energia attiva positiva) = immessa e `reverse_active_cap` (negativa) = prelevata. `<DA VERIFICARE: orientamento dei due contatori sulla prima risposta reale>`: il fornitore scrive ogni giorno nel log il delta del contatore «immissione» (`MeterExport`, `active_cap`) accanto alla somma di `ongrid_power`; se coincide invece il contatore «prelievo», i nomi sono invertiti e si scambiano in `Fields:MeterImport` / `Fields:MeterExport`. Nomi delle chiavi del meter: `<DA VERIFICARE: risposta reale>` |
| Consumo della casa | — | Non misurato da Huawei: lo ricava il dominio dal bilancio con il prelievo del meter |

I nomi restano configurabili (`Energy:FusionSolar:Fields`). Senza smart meter sul punto di scambio l'energia immessa non è disponibile e l'app non ha senso.

### Prezzi: API del GME

Dal 15 ottobre 2025 il GME espone i dati di mercato con un'API ufficiale; l'FTPS resta solo per un periodo transitorio.

1. Registrazione al form `https://api.mercatoelettrico.org/users/RegistrationForm/RegistrationRequest`: si firmano le condizioni generali e si mandano via PEC (o email con copia del documento). La password temporanea va cambiata su `https://api.mercatoelettrico.org/users/` prima di usarla, e scade ogni **6 mesi**.
2. `POST https://api.mercatoelettrico.org/request/api/v1/Auth` con `{"Login": "…", "Password": "…"}`; la risposta ha `Success`, `token` (JWT) e, se fallisce, `Reason`.
3. `POST …/api/v1/RequestData` con header `Authorization: Bearer <token>` e corpo:

   ```json
   {"Platform": "PublicMarketResults", "Segment": "MGP", "DataName": "ME_ZonalPrices",
    "IntervalStart": 20261028, "IntervalEnd": 20261028, "Attributes": {"GranularityType": "PT15"}}
   ```

   La risposta ha `RequestId`, `FormatType` (`.json.zip`), `ResultRequest` (il motivo, se fallisce) e `ContentResponse`: uno zip in Base64 con dentro un file `.json`.
4. Ogni elemento del JSON ha `FlowDate` (yyyyMMdd), `Hour` (1-25), `Period` (1-100, il quarto d'ora del giorno), `Market`, `Zone`, `Price` (€/MWh) e `Notes` (ad esempio «Auction cancelled»). Il **PUN Index GME** arriva nella stessa risposta, con `Zone = "PUN"`.
5. `GranularityType` vale `PT15`, `PT30` o `PT60`, solo per MGP e solo dal 1° ottobre 2025; prima di quella data esiste solo `PT60`. Senza l'attributo il GME restituisce la granularità minima.
6. Il servizio ha quote per minuto e per ora (connessioni e dati scaricati, dove un «dato» è un oggetto per un campo), consultabili con `GET …/api/v1/GetMyQuotas`. Valori per l'account, letti il 2026-11-06 (il job riscrive la risposta nel log a ogni esecuzione):

   | Quota | Valore |
   |---|---|
   | connessioni contemporanee | 5 |
   | connessioni al minuto | 10 |
   | connessioni all'ora | **100** |
   | dati al minuto | 2 250 000 |
   | dati all'ora | 350 000 000 |

   Una richiesta `ME_ZonalPrices` di 7 giorni vale circa 60 000 dati: la quota stretta sono le **connessioni all'ora**, non i dati. Per questo:
   - si chiede un mese per richiesta (`Gme:MaxDaysPerRequest` = 31);
   - fra due richieste, login compreso, il client aspetta `Gme:MinIntervalBetweenRequests` = 40 secondi, cioè al massimo 90 connessioni all'ora;
   - un **429** non si riprova nella stessa esecuzione: il job salva ciò che è arrivato, chiude con «riprova più tardi» e riprende da lì al tentativo successivo (art. 6 bis delle condizioni: rispetto delle quote). Il primo avvio reale (2026-11-06), senza pausa, ha preso il 429 dopo una ventina di richieste in mezzo minuto.
7. Il **token JWT dura 5 minuti** (verificato il 2026-11-06: 401 esattamente 5 minuti dopo il login). Il client lo tiene per l'esecuzione e, su 401, rifà il login una volta e ripete la richiesta.

L'ora locale si ricava da `Period` (o da `Hour` con `PT60`) contando i quarti d'ora del giorno italiano: così il giorno da 92 e quello da 100 quarti d'ora tornano da soli, senza interpretare orari.

Verificato il 2026-10-28 sul [manuale tecnico delle API](https://www.mercatoelettrico.org/Portals/0/Documents/it-IT/20251015Manuale_tecnico_API.pdf) del 15 ottobre 2025 (§ 2, 3, 4 e 5.52).

I dati restano del GME e non si possono usare a scopo di lucro. Per un uso personale va bene; se SunCash diventasse un prodotto, servirebbe un'altra fonte o un accordo.

Le condizioni generali d'uso dell'API (lette il 2026-10-28) chiedono anche:

- **citare la fonte** dove si usano i dati (art. 5): l'app mostra in fondo a ogni pagina «Fonte: Gestore dei Mercati Energetici S.p.A.»;
- niente uso commerciale, credenziali personali e non cedibili, rispetto delle quote, nessuno scraping o *text and data mining* fuori dall'API (art. 6 e 6 bis);
- nuove versioni delle condizioni vanno riaccettate entro 15 giorni, altrimenti la licenza decade (art. 13);
- le condizioni firmate a mano valgono solo con la copia di un documento d'identità; firmate digitalmente, senza (art. 2).

Fonti: [Huawei, openAPI account](https://docs.rs/crate/huawei_client/latest/source/docs/Communicate%20with%20FusionSolar%20through%20an%20openAPI%20account.pdf) · [HomeAssistant-FusionSolar](https://github.com/tijsverkoyen/homeassistant-fusionsolar) · [meteocontrol, setup Northbound](https://zammad.meteocontrol.de/help/en-us/6-datalogger-import-configuration/179-vcom-import-huawei-fusionsolar-api) · [GME, servizio API](https://gme.mercatoelettrico.org/en-US/Home/APIService) · [GME, manuale utente API](https://gme.mercatoelettrico.org/Portals/0/Documents/it-IT/20251015Manuale_Utente_API.pdf)

## Regole di calcolo

Il beneficio di ogni quarto d'ora è la somma di due voci; ore, giorni e mesi sono somme di quarti d'ora.

```latex
B_q = V_q + S_q
```

### Valore dell'energia immessa

```latex
V_q = \frac{E_q}{10^6} \cdot P_{z,q}
```

`E_q` è l'energia immessa nel quarto d'ora in Wh, `P_{z,q}` il prezzo zonale MGP in €/MWh, `V_q` il valore in euro.

#### Quale prezzo

Con il Ritiro Dedicato il GSE paga il prezzo zonale orario della zona in cui si trova l'impianto; nella configurazione di esempio è la zona Nord. Il PUN Index GME si importa comunque: nei grafici è il riferimento del prezzo lato acquisto, e serve al calcolo del risparmio quando l'offerta luce è indicizzata al PUN. Non entra mai nel valore dell'immesso.

#### Regime di valorizzazione

Il regime è un parametro di configurazione (`Valuation:Regime`), così lo storico si ricalcola se cambia.

| Regime | Regola | Note |
| --- | --- | --- |
| `RidZonale` | `V_q` come sopra | Caso base |
| `RidPmg` | Si calcolano sia la serie a prezzo zonale sia quella a prezzo minimo garantito; il GSE riconosce la più favorevole con il conguaglio annuale | PMG 2026: 47,5 €/MWh. `<DA VERIFICARE: meccanismo esatto di confronto nella convenzione GSE>` |

Il PMG va in una tabella `price_floors(year, eur_mwh)`, perché ARERA lo aggiorna ogni anno.

### Risparmio da autoconsumo

Il risparmio è l'energia prodotta e consumata in casa, valorizzata al prezzo che la bolletta avrebbe applicato prelevandola dalla rete **in quel quarto d'ora**.

```latex
S_q = \frac{A_q}{1000} \cdot T_q
```

`A_q` è l'energia autoconsumata in Wh, `T_q` il prezzo variabile della bolletta in €/kWh, `S_q` il risparmio in euro.

#### Energia autoconsumata

```latex
A_q = C_q - I_q
```

`C_q` è il consumo della casa, `I_q` l'energia prelevata dalla rete. Così il risparmio si conta nel momento in cui l'energia si consuma, e il conto resta giusto anche con una batteria: l'energia accumulata a mezzogiorno e consumata la sera vale al prezzo della sera.

L'impianto **ha una batteria** (deciso il 2026-10-28), quindi la scorciatoia `A_q = Pr_q - E_q` (prodotta meno immessa) **non va usata**: sposterebbe il risparmio nell'ora di carica, a un prezzo diverso, e ci metterebbe dentro le perdite della batteria. Se il fornitore non dà il consumo, lo si ricava dal bilancio dell'energia:

```latex
C_q = Pr_q + I_q - E_q - Ch_q + Dis_q
```

`Ch_q` e `Dis_q` sono l'energia caricata e scaricata dalla batteria. Sottraendo il prelievo, `I_q` si elide: l'autoconsumo dal bilancio è `A_q = Pr_q - E_q - Ch_q + Dis_q` e **non serve conoscere il prelievo** (FusionSolar orario non lo dà).

**Consumo della casa mostrato** (deciso il 2026-12-01): ogni riga porta anche il consumo della casa, calcolato solo dal dominio (`SelfConsumption.HouseConsumptionWh`): quello misurato se il fornitore lo dà, altrimenti il bilancio `C_q` qui sopra con il prelievo misurato; vuoto se manca un termine. Serve a mostrare consumo e prelievo e **non cambia la base dell'autoconsumo**: un consumo ricavato dal bilancio non è `Measured` (che vuole consumo e prelievo misurati entrambi), quindi con FusionSolar la base resta `Reported` (`selfProvide`) e il risparmio non cambia. Per questo consumo − prelievo non coincide con l'autoconsumo mostrato: la differenza sono le perdite di inverter e batteria (circa 1,7-2,1 kWh al giorno, vedi «Primo fornitore»). Nei totali, prelievo e consumo sono vuoti (non zero) se nessuna riga del periodo li ha, e marcati come parziali se mancano in una parte.

L'ordine delle fonti, deciso il 2026-10-28:

1. `Measured`: consumo e prelievo misurati, `A_q = C_q - I_q`;
2. `Reported`: l'autoconsumo calcolato e dichiarato dal fornitore (FusionSolar `selfProvide`), da verificare contro il bilancio (vedi «Primo fornitore»);
3. `Balance`: il bilancio dei flussi qui sopra.

La riga dichiara la base usata (`SelfConsumptionBasis = Measured | Reported | Balance`) e la dashboard la può segnalare. Se il fornitore non dà nulla di tutto questo, il risparmio non si calcola e la dashboard lo dice, invece di mostrare un numero sbagliato.

#### Prezzo della bolletta

Conta solo la parte di bolletta che **scala con i kWh prelevati**: le quote fisse e la quota potenza si pagano comunque e l'autoconsumo non le riduce.

```latex
T_q = \left( p^{en}_q \cdot (1 + \lambda) + p^{rete} + p^{acc} \right) \cdot (1 + iva)
```

| Termine | Cosa è | Da dove |
| --- | --- | --- |
| `p^{en}_q` | Prezzo dell'energia dell'offerta nel quarto d'ora | Dipende dal tipo di offerta, sotto |
| `λ` | Perdite di rete applicate all'energia | Offerta; spesso 10,2% sulle offerte indicizzate, già incluse in quelle a prezzo fisso |
| `p^{rete}` | Trasporto e oneri di sistema, quota variabile in €/kWh | Parte regolata ARERA, tabella `regulated_charges` |
| `p^{acc}` | Accise in €/kWh | Parte regolata, tabella `regulated_charges` |
| `iva` | Aliquota IVA | Parte regolata, tabella `regulated_charges` (10% per uso domestico) |

Tipo di offerta (`kind`):

| Tipo | `p^{en}_q` |
| --- | --- |
| `Monoraria` | Un prezzo fisso in €/kWh |
| `Fasce` | Prezzo F1, F2 o F3 secondo la fascia ARERA del quarto d'ora (festivi compresi). Il 4 ottobre è festa nazionale dal 2026, ma se ARERA lo conti come festivo nelle fasce è `<DA VERIFICARE>`: finché non è verificato resta un giorno normale |
| `IndicizzataPun` | PUN Index GME / 1000 + spread in €/kWh; il PUN è orario o media mensile secondo il contratto |

Il prezzo della bolletta ha due parti, che vivono in due tabelle diverse perché hanno origini diverse (decisione del 2026-10-28):

- **parte regolata** (`regulated_charges`): trasporto e oneri variabili, accise, IVA. Le fissa ARERA, sono uguali per tutti i clienti domestici residenti e cambiano a trimestre. Sono dati pubblici: stanno **nel repo**, come dati iniziali del database, e si aggiornano con un commit. L'utente non inserisce nulla. Valori 2026, verificati il 2026-11-06 sulle tabelle ARERA (centesimi di euro/kWh, domestici residenti, quota energia):

  | Dal | TD σ3 | UC3 | UC6 | ASOS | ARIM | Totale rete e oneri |
  |---|---|---|---|---|---|---|
  | 1° gennaio 2026 | 1,190 | 0,276 | 0,007 | 2,8657 | 0,1638 | **4,5025** |
  | 1° luglio 2026 | 1,190 | 0,276 | 0,007 | 3,1515 | 0,1638 | **4,7883** |

  Fonti: TD 2026 dalla delibera 575/2025/R/eel; UC3 e UC6 dalla tabella 7 della delibera 588/2025/R/com, confermati per tutto il 2026; ASOS e ARIM dalle delibere 588/2025/R/com (gennaio, confermati ad aprile dalla 98/2026/R/com) e 227/2026/R/com (luglio, confermati a ottobre dalla 343/2026/R/com). Ai domestici residenti gli oneri si applicano solo sui kWh: niente quota fissa né quota potenza.
  Accise 0,0227 €/kWh, IVA 10%. Per la prima casa i primi 150 kWh del mese sono esenti, ma l'autoconsumo evita i kWh **in cima** al consumo del mese, che in una casa con fotovoltaico e batteria supera quasi sempre quella soglia: per questo si usa l'aliquota piena. `<DA VERIFICARE: aliquota delle accise sull'ultima bolletta, dopo la riforma del d.lgs. 43/2025>`;
- **offerta** (`tariffs`): il prezzo dell'energia e le perdite. È l'unico dato dell'utente e cambia solo con il contratto. Sta nel database, mai nel repo.

Entrambe hanno una data di inizio validità: quando qualcosa cambia si aggiunge una riga e lo storico continua a usare i valori del suo periodo.

#### Come si inserisce l'offerta

Tre vie che scrivono tutte nella stessa tabella `tariffs`; la colonna `origin` dice da quale è arrivata la riga e la schermata la fa sempre rivedere prima di salvare.

| Via | `origin` | Quando |
| --- | --- | --- |
| Modulo manuale: 1-3 numeri a ogni cambio di contratto | `Manual` | **Prima versione**, e fallback permanente delle altre due |
| Codice offerta: l'app scarica i prezzi dagli open data del Portale Offerte ARERA | `OfferCode` | Dopo la prima versione. `<DA VERIFICARE: se il portale conserva le offerte non più in vendita>` |
| PDF della bolletta letto da un modello AI, con conferma dell'utente | `BillPdf` | Dopo la prima versione. Manda la bolletta a un servizio esterno e costa qualche centesimo a bolletta |

Le vie 2 e 3 sono estensioni: non cambiano tabella né calcolo, e quando falliscono resta il modulo. Tipo di offerta in essere: `<DA VERIFICARE: ultima bolletta>`. Indicizzazione al PUN orario o mensile, se l'offerta è indicizzata: `<DA VERIFICARE: condizioni economiche del contratto>`.

### Granularità

I prezzi MGP sono a 15 minuti dal 1° ottobre 2025 e il GME li pubblica anche aggregati all'ora. Il calcolo segue questa regola:

- se ci sono i dati a 5 minuti del meter, si aggregano a 15 minuti e si usa il prezzo a 15 minuti;
- se c'è solo il dato orario, si usa il prezzo orario aggregato e ogni ora vale come un blocco unico.

Se in un'ora i dati fini coprono solo alcuni quarti d'ora, l'ora intera usa il dato orario: mescolare le due vie dentro la stessa ora conterebbe l'energia due volte. Se non c'è nessun dato, l'ora resta senza energia, così il buco si vede: come riga oraria se il giorno ha solo dati orari (così l'asse del grafico non mescola ore e quarti d'ora), altrimenti come quattro righe a 15 minuti (deciso il 2026-10-28).

Ogni riga di valore registra quale delle due vie ha usato (`Resolution = Quarter | Hour`), così la dashboard lo può segnalare. La stessa regola vale per il risparmio: con il solo dato orario, il prezzo della bolletta è quello dell'ora. Con quale granularità il GSE valorizzi oggi l'energia ritirata: `<DA VERIFICARE: convenzione GSE e delibere ARERA dopo il passaggio ai 15 minuti>`.

### Tempo e cambio d'ora

Tutti i timestamp si salvano in UTC. Il GME ragiona in ora italiana: il giorno del passaggio all'ora legale ha 23 ore (92 quarti d'ora), quello del ritorno all'ora solare 25 (100 quarti d'ora). La conversione usa `TimeZoneInfo` con l'id `Europe/Rome`, mai offset fissi. Servono test dedicati sulle due date di fine marzo e fine ottobre.

La conversione la fa **un solo punto**, `ItalianTime` nel dominio: data italiana, etichetta locale e fascia ARERA di ogni quarto d'ora si calcolano al volo, mai nel database (SQLite non conosce i fusi orari). Le ore non hanno bisogno di conversioni: l'Italia è sempre a un numero intero di ore da UTC, quindi l'ora UTC e l'ora italiana coincidono come intervallo.

### Costi

Il corrispettivo di gestione GSE e gli eventuali costi fissi si inseriscono come voci annue in configurazione e si mostrano solo nel cumulato, non nel valore orario.

Fonti: [GME, report MGP settimana 40/2025](<https://gme.mercatoelettrico.org/Portals/0/Documents/en-US/\\20251006MGPreportsettimanale40En.pdf>) · [GME, 15 minuti su MGP](<https://mercatoelettrico.org/Portals/0/Documenti/Presentazioni/216\\20250326_intro15mMGP.pdf>) · [Solare Industriale, Ritiro Dedicato](https://www.solareindustriale.it/incentivi/ritiro-dedicato) · [Enpal, Ritiro Dedicato 2026](https://www.enpal.com/it/fotovoltaico/ritiro-dedicato)

## Architettura

Un solo backend .NET ospita sia l'API sia i due job di import; il calcolo vive in una libreria di dominio senza dipendenze, testabile da sola.

```text
 Fornitore energia ──► job energy-import ──┐
 (FusionSolar, …)                          ├──► SQLite ──► calcolatore di dominio ──► API ──► Web (Angular)
 GME (API MGP/PUN) ──► job gme-prices ─────┘   (dati grezzi,  (euro calcolati,
                                                tariffe)        mai salvati)
```

I job scrivono solo dati grezzi con upsert; l'API non scrive misure né prezzi, legge i dati grezzi, li passa al calcolatore e scrive solo i dati inseriti a mano (offerte, bollette, pagamenti GSE).

Struttura della solution (.NET 10, LTS):

```text
SunCash/
├── src/
│   ├── SunCash.Domain/          # tipi, calcolatore, fusi orari, fasce ARERA; nessuna dipendenza
│   ├── SunCash.Infrastructure/  # EF Core (SQLite), client GME, parser
│   │   └── Energy/
│   │       └── FusionSolar/     # un fornitore = una cartella che implementa IEnergySource
│   ├── SunCash.Api/             # host ASP.NET Core: endpoint + BackgroundService dei job
│   └── SunCash.Web/             # Angular
├── tests/
│   ├── SunCash.Domain.Tests/
│   ├── SunCash.Infrastructure.Tests/   # fixture anonimizzate e sintetiche, WireMock.Net, SQLite su file temporaneo
│   ├── SunCash.Api.Tests/
│   └── fixtures.local/                 # ignorata da git: file reali, solo in locale
├── docs/analisi.md
├── docker-compose.yml
├── .gitignore
├── LICENSE
└── README.md
```

I job stanno nello stesso host dell'API per semplicità di deploy, e con SQLite è anche la scelta giusta: un solo processo che scrive sul file. Se un giorno serve separarli, `SunCash.Infrastructure` è già condiviso, ma andrebbe rivista la scelta del database.

## Modello dati

Il database è **SQLite** con EF Core (`Microsoft.EntityFrameworkCore.Sqlite`): un file solo, niente server, backup con una copia. Energia, prezzi e tariffe si salvano grezzi; il valore in euro è sempre calcolato al momento della lettura dal calcolatore di dominio, mai salvato, così un cambio di regola non richiede migrazioni di dati.

**Niente view di valorizzazione** (decisione del 2026-10-28, durante la milestone 5). La prima stesura prevedeva view SQL che ripetevano il calcolo, con un test che ne confrontava i totali con il calcolatore: due copie della stessa regola (fasce, batteria, ricaduta oraria, tariffe valide in una data) che prima o poi divergono. Il calcolatore lavora su un anno intero, 35 mila quarti d'ora, in pochi millisecondi, quindi resta l'unico posto del calcolo. Le view **non vanno implementate**; anche il calendario `time_slots` previsto per loro non serve più.

Tre scelte discendono da SQLite:

- **tempo come intero**: `ts_utc` è l'epoch UTC in secondi. Si confronta, si ordina e si unisce senza ambiguità, mentre EF Core su SQLite non traduce bene i confronti fra `DateTimeOffset`;
- **energia come intero in Wh**: somme esatte, nessun decimale da arrotondare. Prezzi e tariffe sono `REAL`: SQLite non ha un tipo decimale e il valore è comunque una stima. Si arrotonda al centesimo solo in presentazione;
- **WAL attivo** (`PRAGMA journal_mode=WAL`), così l'API legge mentre un job scrive.

```sql
-- Prezzi di mercato, una riga per intervallo
CREATE TABLE market_prices (
    ts_utc      INTEGER NOT NULL,      -- inizio intervallo
    resolution  INTEGER NOT NULL,      -- minuti: 15 o 60
    market      TEXT    NOT NULL,      -- 'MGP'
    zone        TEXT    NOT NULL,      -- 'NORD', 'PUN'
    eur_mwh     REAL    NOT NULL,
    imported_at INTEGER NOT NULL,
    PRIMARY KEY (ts_utc, resolution, market, zone)
);

-- Misure di energia, una riga per intervallo e fornitore
CREATE TABLE energy_readings (
    ts_utc          INTEGER NOT NULL,
    resolution      INTEGER NOT NULL,  -- 5, 15 o 60
    source          TEXT    NOT NULL,  -- id del fornitore: 'fusionsolar-cloud' | 'modbus' | …
    export_wh       INTEGER,           -- immessa in rete
    import_wh       INTEGER,           -- prelevata dalla rete
    production_wh   INTEGER,
    consumption_wh  INTEGER,           -- consumo della casa, se il fornitore lo dà
    battery_charge_wh    INTEGER,      -- energia caricata nella batteria
    battery_discharge_wh INTEGER,      -- energia scaricata dalla batteria
    self_consumption_wh INTEGER,       -- autoconsumo dichiarato dal fornitore, se lo dà
    imported_at     INTEGER NOT NULL,
    PRIMARY KEY (ts_utc, resolution, source)
);

-- Offerta luce, una riga per periodo di validità
CREATE TABLE tariffs (
    valid_from          TEXT PRIMARY KEY,  -- 'yyyy-MM-dd' ora italiana; vale fino alla riga successiva
    kind                TEXT NOT NULL,     -- 'Monoraria' | 'Fasce' | 'IndicizzataPun'
    energy_f1_eur_kwh   REAL,              -- Monoraria: unico prezzo; Fasce: F1
    energy_f2_eur_kwh   REAL,              -- Fasce
    energy_f3_eur_kwh   REAL,              -- Fasce
    pun_spread_eur_kwh  REAL,              -- IndicizzataPun
    pun_basis           TEXT,              -- IndicizzataPun: 'Orario' | 'Mensile'
    losses_factor       REAL NOT NULL DEFAULT 0,   -- λ, es. 0.102
    origin              TEXT NOT NULL,     -- 'Manual' | 'OfferCode' | 'BillPdf'
    offer_code          TEXT,              -- codice offerta, se noto
    notes               TEXT
);

-- Parte regolata della bolletta: dati pubblici ARERA, caricati dal repo
CREATE TABLE regulated_charges (
    valid_from       TEXT PRIMARY KEY,  -- 'yyyy-MM-dd'; di solito inizio trimestre
    network_eur_kwh  REAL NOT NULL,     -- trasporto e oneri di sistema, quota variabile
    excise_eur_kwh   REAL NOT NULL,
    vat_rate         REAL NOT NULL      -- es. 0.10
);

-- Bollette reali inserite a mano, per verificare il modello della tariffa
CREATE TABLE bills (
    period_from  TEXT NOT NULL,         -- 'yyyy-MM-dd' ora italiana
    period_to    TEXT NOT NULL,         -- incluso
    import_kwh   REAL,                  -- prelievi fatturati
    amount_eur   REAL NOT NULL,         -- totale bolletta
    origin       TEXT NOT NULL,         -- 'Manual' | 'BillPdf'
    notes        TEXT,
    PRIMARY KEY (period_from, period_to)
);

-- Prezzo minimo garantito per anno
CREATE TABLE price_floors (
    year     INTEGER PRIMARY KEY,
    eur_mwh  REAL    NOT NULL
);

-- Stato dei job di sincronizzazione
CREATE TABLE sync_state (
    job               TEXT PRIMARY KEY,  -- 'gme-prices' | 'energy-import'
    source            TEXT,              -- per energy-import: id del fornitore attivo
    last_success_utc  INTEGER,
    cursor_utc        INTEGER,           -- fin dove è completo lo storico
    last_error        TEXT,
    updated_at        INTEGER NOT NULL
);

-- Pagamenti GSE inseriti a mano, per il confronto stima/reale
CREATE TABLE gse_payments (
    month       TEXT PRIMARY KEY,  -- 'yyyy-MM', mese di competenza
    amount_eur  REAL NOT NULL,
    notes       TEXT
);
```

Per valorizzare un periodo, l'API legge misure, prezzi, offerte e parte regolata del periodo e li passa a `ValuationCalculator` giorno per giorno; ore, giorni e mesi sono somme delle sue righe, fatte anch'esse nel dominio.

Gli import sono idempotenti: ogni scrittura è un upsert sulla chiave primaria (`INSERT … ON CONFLICT DO UPDATE`), quindi rilanciare un job su un intervallo già importato non crea duplicati.

## Job di sincronizzazione

Due job in un unico processo, ognuno un `BackgroundService` con `PeriodicTimer` e orari espressi come cron (libreria Cronos), valutati in ora italiana.

| Job | Quando | Cosa importa | Finestra |
| --- | --- | --- | --- |
| `gme-prices` | Ogni giorno nel primo pomeriggio, con retry ogni 30 minuti fino a successo | Esiti MGP della zona configurata e PUN Index GME, a 15 e 60 minuti | Il giorno successivo, più gli ultimi 7 giorni per eventuali rettifiche |
| `energy-import` | Ogni ora al minuto 10 | Le misure del fornitore attivo, alla granularità più fine che dichiara | Al massimo i giorni che il fornitore concede per esecuzione (FusionSolar: uno), scelti per priorità: ieri, oggi, storico |

`energy-import` non conosce il fornitore: chiede a `IEnergySource` un giorno alla volta e salva subito quello che riceve. A ogni esecuzione chiede al massimo `Capabilities.MaxDaysPerRun` giorni (per FusionSolar `Energy:FusionSolar:MaxDaysPerRun`, uno; per un fornitore senza limite proprio due più `Energy:MaxBackfillDaysPerRun`), scelti in quest'ordine (deciso il 2026-11-06):

1. **ieri**, finché non c'è una lettura fatta almeno un'ora dopo la sua fine, perché i cloud consolidano in ritardo;
2. **oggi**, se l'ultima lettura ha più di tre ore;
3. **lo storico**, dal giorno mancante più recente indietro fino a `Sync:StartDate`;
4. **oggi**, con quello che avanza.

Quali giorni mancano lo dicono le misure salvate (`imported_at`), non un contatore: un buco lasciato da un fermo dell'app si richiude da solo. Un giorno senza misure non risulta mai letto, quindi `Sync:StartDate` non va messo prima dell'installazione. Il cursore in `sync_state` è il giorno da cui lo storico è completo fino a ieri, e «Stato» lo mostra come «dal …»; per `gme-prices` resta «fino al …». Con una chiamata all'ora FusionSolar recupera circa venti giorni di storico al giorno.

`gme-prices` gira alle 13:30 italiane e riprova ogni 30 minuti finché escono i prezzi a 15 minuti di domani. Chiede al GME al massimo `Gme:MaxDaysPerRequest` giorni (31) per richiesta e fra due richieste aspetta `Gme:MinIntervalBetweenRequests` (40 secondi), per stare sotto le 100 connessioni all'ora. Se le quote finiscono (429) chiude con «riprova più tardi» senza perdere i giorni già importati.

Entrambi partono anche all'avvio dell'app (così il backfill comincia subito) e a mano da `POST /api/sync/{job}/run`. Un solo punto li esegue, `SyncJobRunner`: un'esecuzione alla volta per job, esito sempre scritto in `sync_state`.

Orario di pubblicazione degli esiti MGP del giorno dopo: `<DA VERIFICARE: DTF GME sulle tempistiche dei mercati>`.

### Backfill

Al primo avvio ogni job riparte da `Sync:StartDate` e avanza un giorno alla volta, aggiornando `sync_state.cursor_utc`. Il backfill del fornitore di energia sta dentro lo stesso limite di chiamate del job ordinario. Per FusionSolar ogni giorno di storico costa una chiamata e se ne fa una all'ora: deciso il 2026-11-06, lo storico va fino al **1° maggio 2026** (`Sync:StartDate`) e si recupera dal giorno più recente indietro, così ottobre e novembre arrivano per primi.

**Rilettura dei giorni già importati** (deciso il 2026-12-01): quando un fornitore impara a dare una grandezza nuova (il prelievo dal meter FusionSolar), i giorni già letti restano senza, perché il job li considera completi da `imported_at`. `POST /api/sync/energy-import/reimport?from=yyyy-MM-dd[&to=yyyy-MM-dd]` (`to` predefinito: oggi) li rimette in coda: porta `imported_at` delle misure del fornitore attivo nel periodo al 1970, senza toccare l'energia. Il job li rilegge poi con le sue regole di sempre (ieri, oggi, storico dal più recente indietro, una chiamata per esecuzione, stop su «frequenza eccessiva»); finché un giorno non è riletto la valorizzazione usa i dati vecchi. È idempotente: ripeterla rimette in coda gli stessi giorni. Non si è scelto di considerare incompleto un giorno senza prelievo: con un meter non autorizzato il job rileggerebbe all'infinito gli stessi giorni invece di avanzare. Il primo uso: dal 2026-10-27, per riempire il prelievo.

### FusionSolar: sessione e rate limit

- Il client tiene un solo token in memoria e rifà il login solo quando la risposta indica sessione scaduta.
- Ogni endpoint ha un proprio limitatore (`System.Threading.RateLimiting`) configurabile da `Energy:FusionSolar:MinIntervalPerEndpoint`.
- Le risposte hanno `success` e `failCode`: il client li controlla sempre, anche con HTTP 200. `305` = sessione scaduta (rifare il login), `407` = frequenza eccessiva, `401` = interfaccia non autorizzata per l'account. Fonte: l'integrazione open source [HomeAssistant-FusionSolar](https://github.com/tijsverkoyen/homeassistant-fusionsolar), non la documentazione Huawei: `<DA VERIFICARE: tabella failCode della Northbound Interface Reference>`.
- L'elenco impianti: `getStationList` è deprecato; l'integrazione citata usa `/thirdData/stations` con `pageNo`. I nomi dei campi KPI sono configurabili (`Energy:FusionSolar:Fields`) e il client registra nel log le chiavi che riceve, così si verificano sulla prima risposta reale.
- Su frequenza eccessiva il fornitore risponde *riprova al prossimo ciclo* e il job si ferma, invece di riprovare subito, perché i retry ravvicinati allungano il blocco. Vale anche per `getDevList` e `getDevHistoryKpi` del meter: un'esecuzione fa al massimo una chiamata a `getKpiStationHour` e una a `getDevHistoryKpi` (più `getDevList` la prima volta). `<DA VERIFICARE: se il limite di frequenza di getDevHistoryKpi regge una chiamata all'ora>`.
- I corpi JSON si mandano serializzati, con `Content-Length` (`StringContent`), non «chunked» come fa `JsonContent`: in un'altra app un server simile li ha letti vuoti.

### GME

- Il JWT si rinnova al login di ogni esecuzione: il job gira poche volte al giorno, non serve una cache.
- Lo zip in Base64 si decomprime in memoria e si interpreta con un parser dedicato e testato su una fixture sintetica nello stesso formato dei file reali.

### Errori

Ogni esecuzione scrive in `sync_state` esito ed eventuale errore. La dashboard mostra un avviso quando un job non ha successo da più di 24 ore o quando mancano intervalli nello storico.

## API REST e frontend Angular

L'API ASP.NET Core espone letture calcolate dal calcolatore di dominio, più le poche scritture manuali. Il frontend Angular la consuma e non contiene logica di calcolo.

| Endpoint | Restituisce |
| --- | --- |
| `GET /api/valuation/day/{date}` | 96 righe a 15 minuti (92 o 100 nei giorni del cambio d'ora): kWh immessi, prezzo zonale, PUN, euro dell'immesso, kWh autoconsumati, prezzo bolletta, euro risparmiati, kWh prelevati e loro costo variabile, consumo della casa, risoluzione e base dell'autoconsumo usate |
| `GET /api/valuation/hours?from&to` | Righe orarie aggregate |
| `GET /api/valuation/days?from&to` | Totali giornalieri: kWh immessi e autoconsumati, euro dell'immesso, euro risparmiati, prezzo medio ponderato |
| `GET /api/valuation/months?year` | Totali mensili con confronto `gse_payments` |
| `GET /api/summary` | Oggi, ieri, mese corrente, anno corrente, miglior giorno, con le due voci e il totale |
| `GET /api/sync/status` | Stato dei job da `sync_state`, fornitore attivo e intervalli mancanti |
| `POST /api/sync/{job}/run` | Avvio manuale di un job, utile durante il backfill |
| `POST /api/sync/energy-import/reimport?from&to` | Rimette in coda per la rilettura le misure del fornitore attivo nel periodo (vedi «Backfill»); restituisce quante misure |
| `GET /api/tariffs` · `PUT` / `DELETE /api/tariffs/{validFrom}` | Elenco, inserimento o correzione, cancellazione di un'offerta |
| `GET /api/regulated-charges` | Parte regolata ARERA caricata dal repo (sola lettura) |
| `GET /api/bills` · `PUT` / `DELETE /api/bills/{periodFrom}/{periodTo}` | Bollette reali con accanto, per lo stesso periodo, i prelievi misurati e il loro costo variabile stimato (prelievi × prezzo della bolletta, senza quote fisse) |
| `GET /api/gse-payments` | Pagamenti GSE inseriti |
| `PUT /api/gse-payments/{month}` | Inserimento o correzione di un pagamento GSE |
| `GET /openapi/v1.json` | Descrizione OpenAPI di tutti gli endpoint |

Le date nei parametri sono in ora italiana (`yyyy-MM-dd`); l'API le converte in intervalli UTC. Le risposte riportano il timestamp in UTC e l'etichetta locale già calcolata, così il frontend non fa conversioni.

### Schermate

1. **Oggi**: tre grafici allineati sullo stesso asse delle ore (il passaggio del mouse evidenzia lo stesso intervallo in tutti), ognuno con una riga di spiegazione: energia (autoconsumo e immessa impilati, prelievo, linea del consumo della casa), euro (risparmio e valore immesso impilati, costo del prelievo), prezzi in €/kWh (zonale contro bolletta, per vedere quando conviene consumare invece di immettere). Tabella dei dati del giorno a richiesta; riquadri con il totale diviso fra immesso e risparmio e con consumo, prelievo e suo costo variabile.
2. **Calendario**: mese a griglia con il beneficio di ogni giorno; un clic apre il dettaglio del giorno.
3. **Andamento**: beneficio mensile con le due voci impilate e i pagamenti GSE affiancati, beneficio cumulato dell'anno, energia mensile (autoconsumo, immessa, prelievo, consumo); nella tabella anche prelievo e consumo della casa del mese.
4. **Prezzo catturato**: prezzo medio ponderato ottenuto dall'impianto contro media del prezzo zonale, per capire quanto pesa produrre nelle ore centrali. Si calcola solo sull'energia che ha un prezzo: senza prezzi è sconosciuto, non zero.
5. **Bollette**: offerte luce inserite con i periodi di validità e modulo per aggiungerne una; bollette reali affiancate a quelle stimate, per vedere se il modello della tariffa regge.
6. **Stato**: esito dei job, fornitore attivo, intervalli mancanti, pulsante di sincronizzazione manuale e «Rileggi dal giorno…», che chiama la rilettura dei giorni già importati (vedi «Backfill») dopo una conferma con il numero di giorni e di ore.

Grafici con una libreria già nota nello stack Angular (ad esempio ECharts tramite `ngx-echarts`). Il layout deve funzionare anche da telefono. Regole dei grafici (2026-12-03): **un solo asse y per grafico** (misure diverse in grafici diversi, mai due scale sullo stesso grafico), legenda sempre presente, tooltip con unità e numeri in italiano, colori solo dai token di `styles.css` validati per il daltonismo in chiaro e in scuro, una riga che spiega cosa si guarda.

## Configurazione, segreti, deploy

La configurazione usa le opzioni tipizzate di .NET (`IOptions<T>` con validazione all'avvio). Nessuna credenziale va nel repository: in sviluppo stanno in `dotnet user-secrets`, in esecuzione nelle variabili d'ambiente del container. Offerte e bollette non sono configurazione: cambiano nel tempo e si inseriscono dall'app.

```json
{
  "Sync": { "StartDate": "2026-05-01" },
  "Valuation": { "Regime": "RidZonale", "Zone": "NORD", "AnnualFixedCostsEur": 0 },
  "Energy": {
    "Provider": "FusionSolar",
    "FusionSolar": {
      "BaseUrl": "https://<prefisso>.fusionsolar.huawei.com/thirdData/",
      "UserName": "<segreto>",
      "SystemCode": "<segreto>",
      "StationCode": "<da ricavare al primo login>",
      "MinIntervalPerEndpoint": "00:05:00",
      "MaxDaysPerRun": 1,
      "Meter": { "Enabled": true, "DevId": "<facoltativo: id del meter>", "ClosingMargin": "00:10:00" }
    }
  },
  "Gme": {
    "BaseUrl": "https://api.mercatoelettrico.org/",
    "UserName": "<segreto>",
    "Password": "<segreto>"
  },
  "ConnectionStrings": { "SunCash": "Data Source=/data/suncash.db" }
}
```

Ogni fornitore ha la sua sezione sotto `Energy`, validata solo se è quello attivo. Il valore di `MinIntervalPerEndpoint` è prudente e va tarato sui limiti reali dell'account. Il limite che conta davvero è `MaxDaysPerRun` (uno): misurato il 2026-11-06, la seconda chiamata a `getKpiStationHour` cinque minuti dopo la prima prende sempre «frequenza eccessiva» (`407`), mentre una all'ora passa (alle 18:10 e alle 19:15 italiane, dopo il deploy della correzione). Quel giorno il job girava due volte all'ora per un difetto dello scheduler (il timer che si sveglia un attimo prima dell'ora faceva ricalcolare la stessa ora), corretto con `SyncScheduler.NextOccurrence`. L'unico riferimento trovato, una copia non ufficiale della Northbound Interface Reference di SmartPVMS, dà circa 24 + 10 chiamate al giorno per utente e un login ogni due minuti; `<DA VERIFICARE: limite esatto per getKpiStationHour>`.

### Deploy

Un `docker-compose.yml` con due servizi: `suncash-api` (che ospita anche i job e monta un volume `/data` con il file SQLite e la cartella `./backups`) e `suncash-web` (Angular servito da nginx sulla porta 8080, che inoltra `/api` all'API). I segreti stanno in un file `.env` accanto al compose, copiato da `.env.example` e ignorato da git. Va bene su un mini PC o un NAS di casa. Per vederla da fuori casa basta una VPN come Tailscale, senza esporre porte.

```bash
cp .env.example .env   # e riempire i valori
docker compose up -d --build
```

Il backup è il terzo job dell'app, `db-backup`, **ogni ora** al minuto 17 (fino al 2026-11-08 era una volta a notte, alle 03:17: vedi sotto perché non bastava): una copia coerente fatta da SQLite stesso con `VACUUM INTO`, mai una copia del file a database aperto. Le copie vanno in `Backup:Directory` (nel compose `./backups`) e si tengono per `Backup:KeepDays` giorni (predefinito 14). Stare nel processo dell'app tiene un solo scrittore sul file e mette l'esito del backup nella pagina «Stato» come gli altri job. Le copie in `./backups` vanno poi portate fuori dalla macchina (disco esterno, cloud) con lo strumento che si preferisce: un backup sullo stesso disco non protegge da un guasto del disco.

In alternativa, **Azure App Service** (deciso il 2026-10-28; guida in [`docs/deploy-azure.md`](deploy-azure.md), workflow `Deploy` a ogni push su `main` con il publish profile, come il progetto idrosistemi). Una sola app: l'API serve anche il frontend da `wwwroot`. `index.html` si serve con `Cache-Control: no-cache` e i file con l'impronta nel nome (`main-AB12CD34.js`) con cache di un anno: dopo un deploy il browser vede subito la versione nuova (il 2026-12-03 mostrava ancora quella del giorno prima). Sta nel piano App Service già pagato (`asp-bb-project`, Linux B1), app `suncash-bennaloz`. Serve Always On (i job devono girare) e una sola istanza (SQLite vuole un solo scrittore). SQLite non va messo su un file system di rete (il `%HOME%` di App Service, Azure Files, SMB, NFS): il locking non è affidabile e il database si corrompe. Quindi il database sta sul disco locale dell'istanza (`/tmp` su Linux, `%TEMP%` su Windows), che non sopravvive a un riavvio, e il backup va in `/home` (`%HOME%`) ogni ora e a ogni spegnimento; all'avvio, se il database manca, l'app riparte dall'ultima copia (`DatabaseRestore`). Il backup allo spegnimento non è garantito: il 2026-11-07 e il 2026-11-08 la piattaforma ha riavviato l'app di notte senza farlo girare, e il ripristino dalla copia delle 03:17 del giorno prima ha buttato quasi un giorno di storico FusionSolar, da rileggere con una chiamata all'ora. Per questo il backup è orario: al massimo si perde un'ora. La copia è una per giorno (`suncash-yyyyMMdd.db`), riscritta a ogni backup. Il backup scrive la copia in locale e poi la sposta, così SQLite non apre mai un file sul disco di rete. I percorsi in configurazione accettano variabili d'ambiente (`%HOME%`, `%TEMP%`).

> **Superato** (2026-10-28): poco prima era stata preparata la strada **Azure Container Apps** (Bicep, identità federata, due registrazioni app). È stata tolta dal repo perché chiedeva molta più configurazione dello schema App Service già in uso per idrosistemi. **Non va ripresa**: due modi di fare il deploy sono due configurazioni che divergono.

L'app non ha login proprio: in casa la protezione è la rete. Su internet serve un'autenticazione davanti: su Azure è l'autenticazione integrata di App Service con account Microsoft, fuori casa una VPN o un reverse proxy con autenticazione.

## Decisioni aperte e prerequisiti

I prerequisiti si chiedono subito, perché le credenziali GME e Northbound richiedono giorni. Lo sviluppo può partire in parallelo con dati di esempio.

Prerequisiti:

- [ ] Chiedere all'installatore l'account Northbound FusionSolar, con i permessi di lettura su impianto e dispositivi
- [ ] Registrarsi al servizio API del GME e ricevere le credenziali
- [ ] Verificare che ci sia lo smart meter sul punto di scambio e che FusionSolar mostri l'energia immessa, il consumo della casa e i flussi della batteria
- [ ] Recuperare dalla convenzione GSE il regime (prezzo zonale o PMG) e la granularità di valorizzazione
- [ ] Recuperare dall'ultima bolletta tipo di offerta, prezzi dell'energia, perdite, quota variabile di trasporto e oneri, accise e IVA
- [ ] Sul primo dato reale del meter (log del 1° giorno con il meter): verificare le chiavi di `getDevHistoryKpi` e l'orientamento dei contatori (`reverse_active_cap` = prelievo?) confrontando il delta del contatore «immissione» con `ongrid_power`
- [ ] Salvare una risposta reale di `getKpiStationHour` e uno zip reale del GME nella cartella locale tests/fixtures.local/, da cui ricavare le fixture anonimizzate e sintetiche

Decisioni prese:

- [x] Database: SQLite (2026-10-28)
- [x] Energia letta da fornitori intercambiabili dietro `IEnergySource`; FusionSolar è il primo (2026-10-28)
- [x] Valore dell'autoconsumo incluso nella prima versione (2026-10-28)
- [x] Credenziali GME facoltative all'avvio: arrivano giorni dopo la registrazione, e l'app deve partire con i soli dati dell'impianto; la pagina Stato segnala che mancano (2026-10-28)
- [x] Licenza AGPL-3.0: chi offre SunCash come servizio online deve pubblicarne il codice (2026-10-28)
- [x] Offerta luce inserita con il modulo manuale; codice offerta ARERA e PDF della bolletta come estensioni successive, con il modulo come fallback (2026-10-28)
- [x] Parte regolata della bolletta nel repo, aggiornata a trimestre (2026-10-28)
- [x] Bollette reali inserite a mano e confrontate con la bolletta stimata (2026-10-28)
- [x] L'impianto ha una batteria: consumo misurato o da bilancio, mai prodotta meno immessa (2026-10-28)

Decisioni aperte:

- [ ] Modbus locale come secondo fornitore nella prima versione o rinviato
- [ ] Hosting definitivo: mini PC/NAS di casa o Azure App Service (per provarla si usa App Service)

## Piano di sviluppo per Claude Code

Il lavoro si divide in nove milestone, ognuna chiusa da un criterio verificabile. Questo documento è `docs/analisi.md`; il `CLAUDE.md` alla radice lo riassume e lo cita.

Stato al 2026-10-28 (PR bennaloz/SunCash#1):

| Milestone | Codice | Criterio |
| --- | --- | --- |
| 1. Scheletro | ✅ | ✅ CI verde. Secret scanning e push protection: da attivare nelle impostazioni del repo |
| 2. Dominio e calcolo | ✅ | ✅ test su 92/96/100 quarti, ricaduta oraria, fasce e festivi, tre offerte, batteria |
| 3. Client GME | ✅ | ✅ su fixture sintetica e database di test; ⏳ file reale in locale, dopo le credenziali |
| 4. Fornitori e FusionSolar | ✅ | ✅ fornitore finto, server finto per sessione scaduta e frequenza eccessiva |
| 5. Persistenza e valorizzazione | ✅ | ✅ totali dal database = calcolatore in memoria, tre offerte |
| 6. API | ✅ | ✅ giorno normale, giorni del cambio d'ora, cambio di offerta a metà mese |
| 7. Frontend | ✅ | ⏳ provato con dati sintetici; con dati reali dopo le credenziali |
| 8. Deploy | ✅ | ⏳ immagini costruite in CI; la settimana sul server di casa resta da fare |
| 9. Confronto con la realtà | — | ⏳ servono mesi di dati reali |

1. **Scheletro.** Solution .NET con i progetti descritti in Architettura, `docker-compose.yml` con il volume per SQLite, build e test in CI (GitHub Actions). Fatto quando `dotnet test` passa in CI su una solution vuota e il repo ha .gitignore, LICENSE, secret scanning e push protection. Il progetto Angular `SunCash.Web` nasce con la milestone 7, per non scaffoldarlo mesi prima di usarlo.
2. **Dominio e calcolo.** Tipi `Interval`, `EnergyReading`, `MarketPrice`, `Tariff`, il calcolatore di valore e risparmio (con il bilancio della batteria), la conversione ora italiana/UTC, il calendario con le fasce ARERA e i festivi. Nessuna dipendenza esterna. Fatto quando passano i test sui giorni da 92, 96 e 100 quarti d'ora, sul ricadere al prezzo orario, sulle fasce nei festivi e sui tre tipi di offerta.
3. **Client GME.** Login, `RequestData`, decompressione dello zip, parser, job `gme-prices` con upsert. Fatto quando il parser passa sulla fixture sintetica (e, in locale, su un file reale) e il job importa un giorno su un database SQLite di test.
4. **Fornitori di energia e FusionSolar.** Contratto `IEnergySource`, job `energy-import` indipendente dal fornitore, backfill; poi l'implementazione FusionSolar con login e token in memoria, limitatore per endpoint e gestione di `failCode`. Fatto quando il job passa con un fornitore finto in memoria e i test FusionSolar con un server finto (WireMock.Net) coprono sessione scaduta e frequenza eccessiva.
5. **Persistenza e valorizzazione.** Migrazioni EF Core, upsert dei dati grezzi, servizio che legge un periodo e lo passa al calcolatore, aggregazioni per ora, giorno e mese. Fatto quando, su un database SQLite di prova, i totali del servizio coincidono con quelli del calcolatore applicato agli stessi dati in memoria, per i tre tipi di offerta.
6. **API.** Endpoint della sezione API REST, con OpenAPI. Fatto quando i test di integrazione coprono un giorno normale, uno del cambio d'ora e un cambio di tariffa a metà mese.
7. **Frontend.** Le sei schermate in Angular (in `src/SunCash.Web`, Angular 21 con Node 24). Fatto quando la dashboard mostra dati reali importati da entrambe le fonti e una tariffa reale.
8. **Deploy.** Immagini Docker, compose di produzione, backup giornaliero del file SQLite (job `db-backup`). Fatto quando l'app gira sul server di casa e i job girano da soli per una settimana senza errori.
9. **Confronto con la realtà.** Primo confronto fra stima e pagamenti GSE, e fra bolletta stimata e bollette reali. Fatto quando lo scarto misurato è scritto in questo documento.

Modbus locale come secondo fornitore e l'inserimento dell'offerta da codice offerta o da PDF si pianificano dopo la prima settimana di dati reali.
