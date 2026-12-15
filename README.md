# Mini-SmartFactory Suite

Simulazione locale end-to-end di una linea di fabbrica digitale costruita con **.NET 10 / C#**, **SQL Server**, **Modbus TCP (FluentModbus)**, **ASP.NET Core Minimal API**, **WPF (MVVM)** e **n8n su Docker Compose**.

> **Nota didattica e di sicurezza:** questo progetto è pensato per esecuzione **esclusivamente locale** (`localhost` / `127.0.0.1`). Non collegare il simulatore a PLC o impianti reali e non esporre database, Modbus TCP o webhook locali su Internet.

---

## Architettura del sistema

```mermaid
flowchart LR
    PLC["PlcSimulator (.exe)<br/>Modbus TCP 127.0.0.1:5020<br/>Unit 1: PRESSA_01 | Unit 2: FORNO_01"]
    MES["MesWorker (.exe / Windows Service)<br/>Polling, Delta, Allarmi, OEE, Serilog"]
    DB[("SQL Server<br/>MiniSmartFactoryDB")]
    ERP["ErpApi (.exe)<br/>ASP.NET Core Minimal API<br/>http://localhost:5055"]
    HMI["HmiWpf (.exe)<br/>Dashboard SCADA WPF MVVM"]
    N8N["n8n (Docker)<br/>Webhook http://localhost:5678"]

    PLC <-->|Modbus TCP| MES
    MES -->|Transazioni / SP / Outbox| DB
    MES <-->|REST JSON + Retry| ERP
    MES -->|Webhook HTTP POST| N8N
    HMI -->|Comandi & Letture Live| PLC
    HMI -->|Storico / Ordini / OEE| DB
```

### Principi architetturali chiave
- **Separazione dei processi:** il **MES Worker** continua a raccogliere dati dal PLC e a scrivere su SQL Server anche se la finestra **HMI WPF** viene chiusa.
- **Comando ≠ Stato:** la HMI invia comandi nel `CommandRegister` del PLC (`START`, `STOP`, `RESET_ALARM`, `TRIGGER_TEST_ALARM`); il PLC applica le regole di sicurezza (es. rifiuta `START` se in `ALARM`) e il LED sulla HMI cambia solo alla conferma letta dal PLC.
- **Resilienza e idempotenza:**
  - PLC offline → backoff progressivo (`2s → 4s → 8s → 15s`) e riconnessione automatica;
  - Contatori PLC 16-bit → gestione esplicita di baseline iniziale, incremento, reset (mai delta negativi) e rollover `65535 → 0`;
  - Allarmi → transizioni `ATTIVO → RIENTRATO` protette da indice filtrato unico `UX_Allarmi_AttivoUnico` (zero duplicati, recupero dopo riavvio);
  - ERP e n8n → se offline, il polling MES non si blocca mai; i consuntivi restano pendenti in SQL (`ConsuntivoErpInviato = 0`) e gli eventi webhook nella tabella `dbo.NotificheOutbox`.

---

## Struttura della Soluzione Visual Studio

Apri [Mini-SmartFactory Suite.slnx](Mini-SmartFactory%20Suite.slnx) in **Visual Studio Community 2026**:

| Cartella | Progetto / File | Tipo | Ruolo |
| :--- | :--- | :---: | :--- |
| `00 - Database (SQL)` | `database/01..04_*.sql` | T-SQL | Creazione `MiniSmartFactoryDB`, viste, Stored Procedure `sp_RegistraProduzione`, seed e test con `ROLLBACK` |
| `01 - Librerie (DLL)` | `src/MiniSmartFactory.Contracts` | `.dll` | Modelli condivisi, `ModbusMap`, DTO ERP, `OeeMetrics`, payload webhook |
| `01 - Librerie (DLL)` | `src/MiniSmartFactory.Data` | `.dll` | `IFactoryRepository`, `SqlFactoryRepository` (Dapper + ADO.NET tipizzato), `SqlConnectionFactory` |
| `02 - Applicazioni (EXE)` | `src/MiniSmartFactory.PlcSimulator` | `.exe` | Server Modbus TCP (`127.0.0.1:5020`) per `PRESSA_01` e `FORNO_01` |
| `02 - Applicazioni (EXE)` | `src/MiniSmartFactory.MesWorker` | `.exe` | Worker Service MES (`BackgroundService`, Serilog, Windows Service ready) |
| `02 - Applicazioni (EXE)` | `src/MiniSmartFactory.ErpApi` | `.exe` | Mock ERP REST (`GET /api/erp/orders/pending`, `POST /api/erp/orders/{orderCode}/complete`) |
| `02 - Applicazioni (EXE)` | `src/MiniSmartFactory.HmiWpf` | `.exe` | Interfaccia operatore desktop WPF in MVVM |
| `03 - Automazione (n8n)` | `n8n/docker-compose.yml` + workflow JSON | Docker/JSON | Stack locale n8n (`127.0.0.1:5678`) e workflow importabile |
| `04 - Script e Collaudo` | `scripts/verify-suite.ps1` | PowerShell | Collaudo automatico end-to-end (build Release + test Modbus/Delta/Webhook/ERP/Docker) |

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
| `4` | Holding Register | `ushort` | R | Codice allarme: `0 = None`, `101 = OverTemperature`, `102 = ManualTestAlarm` |
| `5` | Holding Register | `short` (×10) | R/W | Setpoint temperatura (`20.0..350.0 °C`) |
| `6` | Holding Register | `ushort` | R/W | Comando momentaneo: `1=START`, `2=STOP`, `3=RESET_ALARM`, `4=RESET_COUNTERS`, `5=TRIGGER_TEST_ALARM` |
| `0` | Coil | `bool` | R | `IsRunningCoil` (`State == RUN`) |
| `1` | Coil | `bool` | R | `HasAlarmCoil` (`State == ALARM`) |
| `2` | Coil | `bool` | R | `OverTemperatureCoil` (`Temp > Setpoint + 15 °C`) |

---

## Prerequisiti e Setup iniziale

- Windows 10/11
- **.NET SDK 10+** (verificato con `.NET SDK 11.0.100` / runtime `10.0.15`)
- **Visual Studio Community 2026** (con workload *.NET Desktop* e *ASP.NET*)
- **SQL Server** locale (es. `localhost`) + **SSMS**
- **Docker Desktop** (per n8n locale)

### 1. Creazione del database SQL Server (`MiniSmartFactoryDB`)
Apri **SSMS**, connettiti a `localhost` (Autenticazione di Windows) ed esegui gli script in ordine rigoroso (`F5`):
1. `database/01_CreateDatabaseAndSchema.sql`
2. `database/02_CreateViewsAndStoredProcedures.sql`
3. `database/03_SeedData.sql`
4. `database/04_TestVerification.sql` *(testa `sp_RegistraProduzione` e verifica il `ROLLBACK` pulito)*

### 2. Configurazione locale sicura (nessun segreto in Git)
I file `appsettings.Local.json` sono ignorati da `.gitignore` e sovrascrivono `appsettings.json`.

Crea **`src/MiniSmartFactory.MesWorker/appsettings.Local.json`**:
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

Crea **`src/MiniSmartFactory.HmiWpf/appsettings.Local.json`**:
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
1. Apri `http://localhost:5678` e crea l'account locale.
2. Importa `n8n/smartfactory-webhook-workflow.json` (**Create Workflow → `...` → Import from File...**).
3. Salva e **attiva** il workflow (stato **Active / Publish**).

---

## Avvio della Suite

### Opzione A — Da Visual Studio Community 2026 (consigliata in sviluppo)
1. Apri `Mini-SmartFactory Suite.slnx`.
2. Fai tasto destro sulla **Soluzione** → **Configura progetti di avvio...** → **Più progetti di avvio**.
3. Imposta **Avvia** su tutti e 4 gli eseguibili:
   - `MiniSmartFactory.PlcSimulator`
   - `MiniSmartFactory.ErpApi`
   - `MiniSmartFactory.MesWorker`
   - `MiniSmartFactory.HmiWpf`
4. Premi **`Ctrl + F5`** (Avvia senza debug).

### Opzione B — Da PowerShell (4 terminali separati nella root del repo)
```powershell
dotnet run --project src\MiniSmartFactory.PlcSimulator
dotnet run --project src\MiniSmartFactory.ErpApi
dotnet run --project src\MiniSmartFactory.MesWorker
dotnet run --project src\MiniSmartFactory.HmiWpf
```

---

## Collaudo automatico (`scripts/verify-suite.ps1`)

Dalla root del repository esegui:
```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\verify-suite.ps1
```
Lo script verifica automaticamente:
1. Build `Release` dell'intera soluzione (`0 errori`);
2. `PlcSimulator --self-test` (5 test Modbus TCP: letture, comandi, sicurezza allarme, setpoint);
3. `MesWorker --test-delta` (5 test contatori: baseline, incremento, stabile, reset, rollover 16-bit);
4. `MesWorker --test-webhook` (invio JSON + header token `200 OK` + gestione endpoint offline);
5. Endpoint REST live di `ErpApi` (`/health`, `/pending`, `/complete` idempotente, `400` su input invalido);
6. Validazione sintattica di `n8n/docker-compose.yml`.

---

## Pubblicazione `.exe` e registrazione come Servizio Windows

### 1. Pubblicazione in `Release`
Esegui dalla root del repository (esempio in cartella locale `C:\Deploy\MiniSmartFactory\MesWorker`):
```powershell
dotnet publish src\MiniSmartFactory.MesWorker\MiniSmartFactory.MesWorker.csproj -c Release -o C:\Deploy\MiniSmartFactory\MesWorker
```
*(Per un singolo `.exe` autonomo senza dipendere dal runtime .NET sul PC di destinazione:*
`dotnet publish src\MiniSmartFactory.MesWorker\MiniSmartFactory.MesWorker.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o C:\Deploy\MiniSmartFactory\MesWorkerSingleFile` *)*

### 2. Configurazione per Servizio Windows
Copia il tuo `appsettings.Local.json` nella cartella pubblicata (oppure imposta le variabili d'ambiente di sistema `ConnectionStrings__MiniSmartFactoryDb` e `MesWorker__N8nWebhookUrl`).

### 3. Registrazione e gestione del servizio (`PowerShell come Amministratore`)
```powershell
# Creazione del servizio Windows (nota lo spazio obbligatorio dopo binPath= e start=)
sc.exe create MiniSmartFactory.MesWorker binPath= "C:\Deploy\MiniSmartFactory\MesWorker\MiniSmartFactory.MesWorker.exe" start= demand DisplayName= "Mini-SmartFactory MES Worker"

# Avvio e controllo stato
sc.exe start MiniSmartFactory.MesWorker
sc.exe query MiniSmartFactory.MesWorker

# Arresto e rimozione pulita
sc.exe stop MiniSmartFactory.MesWorker
sc.exe delete MiniSmartFactory.MesWorker
```
I log strutturati Serilog vengono salvati nei file rotanti giornalieri dentro `C:\Deploy\MiniSmartFactory\MesWorker\logs\`.

---

## Matrice di collaudo manuale (Resilienza)

| Scenario | Azione di test | Comportamento atteso |
| :--- | :--- | :--- |
| **PLC offline / reconnect** | Premi `Q` nel PLC lasciando acceso il Worker | Worker logga `WRN` con backoff (`2s→4s→8s→15s`); HMI mostra `PLC: OFFLINE` senza bloccarsi; al riavvio del PLC entrambi ripartono |
| **SQL Server non disponibile** | Ferma servizio SQL Server temporaneamente | Worker logga `WRN/ERR` senza crashare; HMI mostra `SQL: OFFLINE` continuando a leggere il PLC |
| **ERP irraggiungibile** | Chiudi solo `ErpApi` | Worker continua polling PLC + salvataggio SQL; i consuntivi restano `ConsuntivoErpInviato = 0` e vengono inviati appena `ErpApi` riparte |
| **n8n spento** | `docker compose -f n8n\docker-compose.yml stop` + `Test Allarme` | Worker accoda in `dbo.NotificheOutbox`, logga `WRN` e continua il polling; appena n8n riparte la notifica passa a `SENT` |
| **Chiusura HMI** | Chiudi la finestra WPF con `X` | Nessun processo residuo bloccato; il Worker continua a registrare produzione in SQL |
| **Reset contatori PLC** | Premi `C` nella console del PLC | Worker logga `WRN Rilevato RESET contatori`, riallinea la baseline e non salva mai delta negativi |

---

## Scaletta Demo (5 minuti)

1. **Setup acceso:** mostra SQL Server (`MiniSmartFactoryDB`), container Docker `minismartfactory-n8n` attivo su `http://localhost:5678`, e avvia i 4 progetti insieme da Visual Studio (`Ctrl + F5`).
2. **Importazione ordini ERP:** mostra nei log del Worker gli ordini scaricati da `http://localhost:5055/api/erp/orders/pending` e visibili nella scheda **Ordini di Produzione** della HMI.
3. **Produzione live & KPI OEE:** osserva pezzi buoni/scarti, temperatura e OEE aggiornarsi live sulle schede `PRESSA_01` e `FORNO_01`; modifica il **Setpoint** dalla HMI e mostra la temperatura che si adegua sul PLC.
4. **Allarme + Sicurezza PLC + Webhook n8n:** clicca **Test Allarme** su `PRESSA_01` → LED rosso, `Avvia` rifiutato per sicurezza, record `ATTIVO` in SQL Server e notifica arrivata in **n8n → Executions**; poi clicca **Reset Allarme** → record chiuso (`RIENTRATO` con `DataFine`) e riavvio in `RUN`.
5. **Chiusura HMI e Consuntivo ERP:** chiudi la HMI mostrando che il Worker continua a completare l'ordine e invia il consuntivo idempotente a `http://localhost:5055/api/erp/orders` (`ConsuntivoErpInviato = 1` in SQL).

---

## Approfondimento teorico
Per le note concettuali di riferimento su Modbus TCP, transazioni SQL, Worker Service, OEE, MVVM e affidabilità, consulta [ConcettiTeorici.md](ConcettiTeorici.md).