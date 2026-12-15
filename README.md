# Mini-SmartFactory Suite

Simulazione locale end-to-end di una linea di fabbrica digitale costruita con **.NET 10 / C#**, **SQL Server**, **Modbus TCP (FluentModbus)**, **ASP.NET Core Minimal API**, **WPF (MVVM)** e **n8n su Docker Compose**.

![Dashboard HMI SCADA Mini-SmartFactory Suite](docs/hmi-preview.jpg)

> **Documentazione tecnica interattiva:** apri [DocumentazioneTecnica.html](DocumentazioneTecnica.html) nel browser per consultare la documentazione completa con file tree interattivo, diagrammi vettoriali, mappa Modbus, schema SQL, snippet di codice e guide operative.

---

## Architettura del sistema

```mermaid
flowchart LR
    PLC["PlcSimulator (.exe)<br/>Modbus TCP 127.0.0.1:5020<br/>Unit 1: PRESSA_01 | Unit 2: FORNO_01"]
    MES["MesWorker (.exe / Windows Service)<br/>Polling, Delta, Allarmi, OEE, Serilog"]
    DB[("SQL Server<br/>MiniSmartFactoryDB")]
    ERP["ErpApi (.exe)<br/>ASP.NET Core Minimal API<br/>http://localhost:5055"]
    HMI["HmiWpf (.exe)<br/>Dashboard SCADA WPF MVVM<br/>+ Orchestratore &amp; Pannello Testing"]
    N8N["n8n (Docker)<br/>Webhook http://localhost:5678"]

    PLC <-->|Modbus TCP| MES
    MES -->|Transazioni / SP / Outbox| DB
    MES <-->|REST JSON + Retry| ERP
    MES -->|Webhook HTTP POST| N8N
    HMI -->|Comandi &amp; Letture Live| PLC
    HMI -->|Storico / Ordini / Outbox / OEE| DB
    HMI -.->|Health / Ordini Demo| ERP
    HMI -.->|Healthz| N8N
```

### Principi architetturali chiave
- **Separazione dei processi (con launcher opzionale All-in-One):** `PlcSimulator`, `ErpApi`, `MesWorker` e `HmiWpf` sono 4 processi reali e indipendenti. Aprendo `MiniSmartFactory.HmiWpf.exe`, l'orchestratore integrato avvia in background (senza finestre console) i 3 servizi backend; la checkbox **"Mantieni servizi attivi alla chiusura"** permette comunque di chiudere la HMI lasciando attivo il MES Worker.
- **Comando ≠ Stato:** la HMI invia comandi nel `CommandRegister` del PLC (`START`, `STOP`, `RESET_ALARM`, `RESET_COUNTERS`, `TRIGGER_LOW_ALARM`, `TRIGGER_TEST_ALARM`); il PLC applica le regole di sicurezza (es. rifiuta `START` se in `ALARM`) e il LED sulla HMI cambia solo alla conferma letta dal PLC.
- **Resilienza e idempotenza:**
  - **PLC offline** → backoff progressivo (`2s → 4s → 8s → 15s`) e riconnessione automatica;
  - **Contatori PLC 16-bit** → gestione esplicita di baseline iniziale, incremento, reset (mai delta negativi) e rollover `65535 → 0`;
  - **Allarmi** → transizioni `ATTIVO → RIENTRATO` protette da indice filtrato unico `UX_Allarmi_AttivoUnico` (zero duplicati, recupero dopo riavvio), con filtro gravità per n8n (`BASSA` solo SQL, `ALTA`/`CRITICA` → Outbox + n8n);
  - **ERP e n8n** → se offline, il polling MES non si blocca mai; i consuntivi restano pendenti in SQL (`ConsuntivoErpInviato = 0`) e gli eventi webhook nella tabella `dbo.NotificheOutbox`.

---

## Struttura completa del repository

Apri [Mini-SmartFactory Suite.slnx](Mini-SmartFactory%20Suite.slnx) in **Visual Studio Community 2026**:

| Cartella / File | Tipo | Contenuto e ruolo |
| :--- | :---: | :--- |
| `README.md` | Docs | Panoramica rapida, setup e comandi |
| `DocumentazioneTecnica.html` | Docs HTML | Documentazione tecnica dettagliata offline/interattiva (file tree, diagrammi SVG, snippet, guide) |
| `ConcettiTeorici.md` | Docs | Guida teorica di riferimento su Modbus, SQL, MVVM, Worker, OEE e affidabilità |
| `docs/hmi-preview.jpg` | Media | Screenshot reale della HMI/SCADA con tutti i servizi online |
| `database/01..04_*.sql` | T-SQL | Schema `MiniSmartFactoryDB`, viste, Stored Procedure `sp_RegistraProduzione`, seed e collaudo con `ROLLBACK` |
| `src/MiniSmartFactory.Contracts` | `.dll` | Modelli condivisi (`MachineState`, `MachineRecord`, `OrderSummaryRecord`, `AlarmRecord`, `OeeMetrics`), `ModbusMap`, `ErpDtos`, `WebhookEventPayload` |
| `src/MiniSmartFactory.Data` | `.dll` | `IFactoryRepository`, `SqlFactoryRepository` (Dapper + ADO.NET tipizzato), `SqlConnectionFactory`, `DatabaseDefaults` |
| `src/MiniSmartFactory.PlcSimulator` | `.exe` | Server Modbus TCP (`127.0.0.1:5020`) per `PRESSA_01` e `FORNO_01` (`SimulatedMachine`, `PlcModbusServer`, `--self-test`) |
| `src/MiniSmartFactory.MesWorker` | `.exe` | Worker Service MES (`MesPollingWorker`, `ModbusPlcClient`, `CounterDeltaCalculator`, `ErpApiClient`, `N8nWebhookClient`, Serilog, Windows Service, `--test-delta`, `--test-webhook`) |
| `src/MiniSmartFactory.ErpApi` | `.exe` | Mock ERP REST (`GET /health`, `GET /api/erp/orders/pending`, `POST /api/erp/orders/{orderCode}/complete`, `GET /api/erp/orders`, `POST /api/erp/orders/demo`) |
| `src/MiniSmartFactory.HmiWpf` | `.exe` | Dashboard SCADA WPF MVVM (`MainViewModel`, `MachineCardViewModel`, `AsyncRelayCommand`, `HmiModbusService`, `BackgroundServicesOrchestrator`, `ExternalHealthService`) + pannello Testing live |
| `n8n/docker-compose.yml` + `smartfactory-webhook-workflow.json` | Docker / JSON | Stack locale n8n (`docker.n8n.io/n8nio/n8n:latest`, `127.0.0.1:5678`) e workflow webhook pronto all'import |
| `scripts/verify-suite.ps1` | PowerShell | Collaudo automatico end-to-end (Build Release + test Modbus, Delta, Webhook, ERP API, Docker Compose) |
| `scripts/publish-suite.ps1` | PowerShell | Pubblicazione All-in-One self-contained in `C:\Deploy\MiniSmartFactory\Suite\` |
| `dist/` | Binari `.exe` | Build pronta al doppio clic (`MiniSmartFactory.HmiWpf.exe` + `services\`) in formato **framework-dependent single-file** (~16 MB totali, compatibile col limite 100 MB di GitHub, senza segreti locali) |

---

## Mappa Modbus TCP condivisa (`127.0.0.1:5020`)

- **Unit ID `1`** = `PRESSA_01` (setpoint iniziale `65.0 °C`, ciclo ideale `2.0 s`)
- **Unit ID `2`** = `FORNO_01` (setpoint iniziale `185.0 °C`, ciclo ideale `3.0 s`)

| Offset (0-based) | Area | Tipo / Scala | R/W | Descrizione |
| :---: | :--- | :--- | :---: | :--- |
| `0` | Holding Register | `ushort` | R | Stato: `0 = STOP`, `1 = RUN`, `2 = ALARM` |
| `1` | Holding Register | `ushort` | R | Contatore cumulativo pezzi buoni (`0..65535`) |
| `2` | Holding Register | `ushort` | R | Contatore cumulativo pezzi scarti (`0..65535`) |
| `3` | Holding Register | `short` (×10) | R | Temperatura reale (`1854` = `185.4 °C`) |
| `4` | Holding Register | `ushort` | R | Codice allarme: `0 = None`, `101 = OverTemperature (CRITICA)`, `102 = ManualTestAlarm (ALTA)`, `103 = LowMaintenanceWarning (BASSA)` |
| `5` | Holding Register | `short` (×10) | R/W | Setpoint temperatura (`20.0..350.0 °C`) |
| `6` | Holding Register | `ushort` | R/W | Comando momentaneo: `1=START`, `2=STOP`, `3=RESET_ALARM`, `4=RESET_COUNTERS`, `5=TRIGGER_TEST_ALARM`, `6=TRIGGER_LOW_ALARM` |
| `0` | Coil | `bool` | R | `IsRunningCoil` (`State == RUN`) |
| `1` | Coil | `bool` | R | `HasAlarmCoil` (`State == ALARM`) |
| `2` | Coil | `bool` | R | `OverTemperatureCoil` (`Temp > Setpoint + 15 °C`) |

---

## Prerequisiti e Setup iniziale

- Windows 10/11 (x64)
- **.NET 10 Runtime / SDK** (sviluppato e verificato con `.NET SDK 11.0.100` / runtime `10.0.15`)
- **Visual Studio Community 2026** (workload *.NET Desktop* e *ASP.NET*, solo per sviluppo)
- **SQL Server** locale (es. `localhost`) + **SSMS**
- **Docker Desktop** (per n8n locale)

### 1. Creazione del database SQL Server (`MiniSmartFactoryDB`)
Apri **SSMS**, connettiti a `localhost` (Autenticazione di Windows) ed esegui gli script in ordine (`F5`):
1. `database/01_CreateDatabaseAndSchema.sql`
2. `database/02_CreateViewsAndStoredProcedures.sql`
3. `database/03_SeedData.sql`
4. `database/04_TestVerification.sql` *(testa `sp_RegistraProduzione` e verifica il `ROLLBACK` pulito)*

### 2. Configurazione locale sicura (nessun segreto in Git)
I file `appsettings.Local.json` sono ignorati da `.gitignore` e sovrascrivono `appsettings.json`.

Crea **`src/MiniSmartFactory.MesWorker/appsettings.Local.json`** (oppure accanto al `.exe` in `dist/services/MesWorker/`):
```json
{
  "ConnectionStrings": {
    "MiniSmartFactoryDb": "Server=localhost;Database=MiniSmartFactoryDB;Trusted_Connection=True;TrustServerCertificate=True;"
  },
  "MesWorker": {
    "N8nWebhookUrl": "http://localhost:5678/webhook/smartfactory-events"
  }
}
```

Crea **`src/MiniSmartFactory.HmiWpf/appsettings.Local.json`** (oppure accanto al `.exe` in `dist/`):
```json
{
  "ConnectionStrings": {
    "MiniSmartFactoryDb": "Server=localhost;Database=MiniSmartFactoryDB;Trusted_Connection=True;TrustServerCertificate=True;"
  }
}
```
*(In alternativa puoi usare Visual Studio **User Secrets** oppure le variabili d'ambiente `ConnectionStrings__MiniSmartFactoryDb` e `MesWorker__N8nWebhookUrl`.)*

### 3. Avvio di n8n con Docker Desktop
Avvia **Docker Desktop**, poi da PowerShell nella root del repository:
```powershell
docker compose -f n8n\docker-compose.yml up -d
docker ps
```
1. Apri `http://localhost:5678` e crea il tuo account locale.
2. Importa `n8n/smartfactory-webhook-workflow.json` (**Create Workflow → `...` → Import from File...**).
3. Salva e **attiva** il workflow (**Active / Publish**).

---

## Avvio della Suite

### Opzione A — Eseguibile All-in-One (`dist/` o deploy locale)
1. Configura i due `appsettings.Local.json` in `dist\` e `dist\services\MesWorker\` (oppure genera un pacchetto self-contained completo in `C:\Deploy\MiniSmartFactory\Suite\` con `powershell -ExecutionPolicy Bypass -File .\scripts\publish-suite.ps1`).
2. Fai **doppio clic su `MiniSmartFactory.HmiWpf.exe`**: si apre solo la finestra HMI/SCADA mentre `PlcSimulator`, `ErpApi` e `MesWorker` girano in background (con log visibili nella tab **Log Servizi (Live)**).

### Opzione B — Da Visual Studio Community 2026
1. Apri `Mini-SmartFactory Suite.slnx`.
2. Imposta **`MiniSmartFactory.HmiWpf`** come progetto di avvio (avvierà automaticamente in background anche PLC, ERP e Worker), oppure usa **Più progetti di avvio** se preferisci vedere le console separate.
3. Premi **`Ctrl + F5`**.

---

## Collaudo automatico (`scripts/verify-suite.ps1`)

Dalla root del repository:
```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\verify-suite.ps1
```
Verifica automaticamente in sequenza:
1. Build `Release` dell'intera soluzione (`0 errori`);
2. `PlcSimulator --self-test` (5 test Modbus TCP);
3. `MesWorker --test-delta` (5 test contatori/reset/rollover 16-bit);
4. `MesWorker --test-webhook` (invio JSON + token `200 OK` + gestione endpoint offline);
5. Endpoint REST live di `ErpApi` (`/health`, `/pending`, `/complete` idempotente, `400` su input invalido);
6. Validazione `n8n/docker-compose.yml`.

---

## Pubblicazione `.exe` e Servizio Windows (`sc.exe`)

- **Pacchetto All-in-One self-contained** (include il runtime .NET 10, consigliato per distribuzione locale o **GitHub Releases** — i singoli `.exe` self-contained superano 70–139 MB e quindi non vanno nel branch Git standard ma negli asset di Release):
  ```powershell
  powershell -ExecutionPolicy Bypass -File .\scripts\publish-suite.ps1
  ```
- **Servizio Windows per il solo `MesWorker`:**
  1. Abilita in SSMS `NT AUTHORITY\SYSTEM` su `MiniSmartFactoryDB` (se usi `Trusted_Connection=True`).
  2. Da **PowerShell come Amministratore**:
     ```powershell
     sc.exe create MiniSmartFactory.MesWorker binPath= "C:\Deploy\MiniSmartFactory\Suite\services\MesWorker\MiniSmartFactory.MesWorker.exe" start= demand DisplayName= "Mini-SmartFactory MES Worker"
     sc.exe start MiniSmartFactory.MesWorker
     sc.exe query MiniSmartFactory.MesWorker
     # Per fermare e rimuovere:
     sc.exe stop MiniSmartFactory.MesWorker
     sc.exe delete MiniSmartFactory.MesWorker
     ```

---

## Scaletta Demo (5 minuti)

1. **Avvio con un clic:** avvia n8n (`docker compose -f n8n\docker-compose.yml up -d`) e fai doppio clic su `MiniSmartFactory.HmiWpf.exe` → verifica i **4 badge verdi** (`PLC`, `SQL`, `ERP`, `n8n`).
2. **Produzione live & Setpoint:** osserva `PRESSA_01` e `FORNO_01` aggiornare pezzi, temperatura e OEE; modifica un **Setpoint** e clicca **Applica**.
3. **Filtro Allarmi (`All. Basso` vs `All. Alto`):** clicca **All. Basso** (`ALM_103`, solo SQL, nessun webhook n8n), poi **Reset All.** → **All. Alto** (`ALM_102`, entra in SQL, compare in **Outbox n8n** come `SENT` e genera un'esecuzione in n8n).
4. **Ciclo Ordini ERP ↔ MES ↔ SQL:** clicca **+ Ordine ERP**, osserva l'importazione in **Ordini di Produzione**, il completamento automatico e la spunta **ERP Inviato**.
5. **Resilienza live:** usa **Stop PLC** / **Stop ERP** / **Azzera Contatori** osservando la tab **Log Servizi (Live)**, poi riavvia i servizi e chiudi la demo con **Pulisci DB (Reset Demo)**!
