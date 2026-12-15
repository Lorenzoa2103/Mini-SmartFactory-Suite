# Mini-SmartFactory Suite

### Guida teorica e mappa dei concetti

> **Scopo** — Introdurre i concetti necessari per progettare e comprendere una piccola architettura industriale con C#, .NET, SQL Server, Modbus TCP, WPF, API REST e un servizio in background.
>
> Questa è una guida didattica: descrive i principi e le decisioni da verificare nel codice, non afferma che tutte le integrazioni siano già implementate.

---

## Concetti preliminari: Visual Studio e .NET

Prima di intervenire sul codice, è utile distinguere questi elementi dell'ambiente:

| Concetto | Che cos'è | Dove lo incontri |
|---|---|---|
| **Progetto (`.csproj`)** | Definisce un'applicazione o una libreria, il framework di destinazione e i pacchetti usati. | Un progetto PLC, Worker o WPF in Esplora soluzioni. |
| **Soluzione (`.sln` / `.slnx`)** | Raccoglie uno o più progetti e ne coordina apertura e compilazione. | Il file che apri in Visual Studio per vedere insieme i componenti. |
| **Target framework** | Specifica le API e la piattaforma per cui il progetto viene compilato. | `net10.0` è multipiattaforma; `net10.0-windows` consente API Windows come WPF. |
| **NuGet** | Gestore di pacchetti .NET, paragonabile a `pip` in Python. | Riferimenti a librerie come FluentModbus o Microsoft.Data.SqlClient. |

Il file `.csproj` è un documento XML che dichiara impostazioni e dipendenze. Visual Studio mostra i pacchetti nella sezione **Dipendenze** del progetto. Il formato `.slnx` è una variante XML moderna del formato `.sln`; per un progetto esistente si mantiene il formato già adottato, senza convertirlo per sola estetica.

> **Compilare non è eseguire:** il build verifica che il codice e i riferimenti siano compatibili. L'esecuzione e i test verificano invece il comportamento. Un build riuscito da solo non dimostra che la comunicazione con PLC o database funzioni.

---

## Indice

1. [Concetti preliminari: Visual Studio e .NET](#concetti-preliminari-visual-studio-e-net)
2. [La fabbrica digitale](#1-la-fabbrica-digitale)
3. [Architettura e responsabilità](#2-architettura-e-responsabilità)
4. [Reti TCP/IP e Modbus TCP](#3-reti-tcpip-e-modbus-tcp)
5. [C# e .NET](#4-c-e-net)
6. [Polling, asincronia e affidabilità](#5-polling-asincronia-e-affidabilità)
7. [SQL Server e integrità dei dati](#6-sql-server-e-integrità-dei-dati)
8. [Worker MES, allarmi e OEE](#7-worker-mes-allarmi-e-oee)
9. [API REST e integrazione ERP](#8-api-rest-e-integrazione-erp)
10. [HMI WPF e MVVM](#9-hmi-wpf-e-mvvm)
11. [Sicurezza e logging](#10-sicurezza-e-logging)
12. [Test e collaudo](#11-test-e-collaudo)
13. [Glossario](#12-glossario)

---

## 1. La fabbrica digitale

Una linea produttiva comprende sistemi con responsabilità e tempi diversi:

| Livello | Componente | Responsabilità |
|---|---|---|
| Macchina | PLC | Leggere ingressi, controllare uscite e mantenere lo stato macchina. |
| Supervisione | HMI / SCADA | Mostrare dati e consentire comandi operatore autorizzati. |
| Produzione | MES | Raccogliere eventi, associare ordini, registrare produzione e calcolare KPI. |
| Azienda | ERP | Pianificare ordini e ricevere consuntivi. |
| Integrazione | Webhook / n8n | Reagire a eventi e attivare notifiche o automazioni. |

Nel laboratorio il PLC è simulato da un programma C#. La simulazione permette di esercitarsi su protocolli, errori e flussi dati senza collegarsi a macchine reali.

### Vista d'insieme

```mermaid
flowchart LR
    PLC[PLC simulato] <-->|Modbus TCP| MES[MES Worker Service]
    MES -->|dati di produzione| DB[(SQL Server)]
    ERP[ERP mock] <-->|API REST| MES
    MES -->|webhook eventi| N8N[n8n]
    HMI[HMI WPF] -->|comandi| PLC
    HMI -->|stato e storico| DB
```

Le frecce descrivono flussi previsti, non garantiscono che le integrazioni siano già presenti. Prima di collegare due componenti bisogna definire protocollo, formato dei dati, errori attesi e responsabilità.

### Perché separare i componenti?

- Se la finestra HMI viene chiusa, la raccolta MES dovrebbe continuare.
- Se l'ERP è offline, il PLC e la registrazione locale non dovrebbero bloccarsi.
- SQL Server conserva lo storico dopo il riavvio del processo.
- Ogni componente può essere verificato separatamente.
- Le responsabilità sono più chiare: la HMI presenta, il MES coordina, il PLC controlla la macchina.

Separare non significa creare progetti inutili: è utile quando i componenti hanno responsabilità o cicli di vita differenti.

---

## 2. Architettura e responsabilità

```text
PLC simulator  -> genera stati e accetta comandi
MES Worker     -> acquisisce, interpreta e persiste eventi
SQL Server     -> mantiene dati e storico
ERP mock       -> scambia ordini e consuntivi
HMI WPF        -> visualizza dati e invia comandi
n8n            -> riceve eventi selezionati e attiva automazioni
```

Un **contratto** stabilisce come due componenti si capiscono. Può definire indirizzi e tipi Modbus, campi JSON, schema SQL, codici di stato, unità di misura e comportamento in caso di errore.

Per esempio, non basta scrivere `Temperatura = 1854`: occorre sapere che il valore è un intero con scala ×10 e corrisponde quindi a `185,4 °C`.

Un dato attraversa più passaggi: il simulatore aggiorna un registro, il Worker lo legge e valida, il repository lo salva e la HMI lo visualizza. Ogni confine può fallire: bisogna decidere dove loggare l'errore e chi deve tentare il recupero.

---

## 3. Reti TCP/IP e Modbus TCP

### TCP in breve

TCP fornisce un flusso di byte affidabile tra endpoint identificati da indirizzo IP e porta. **TCP non conserva i confini dei messaggi**: una scrittura può essere letta in più parti e più scritture possono arrivare insieme. Un protocollo applicativo deve quindi definire come riconoscere una richiesta completa.

| Termine | Significato pratico |
|---|---|
| IP | Indirizzo dell'host nella rete. |
| Porta | Punto d'accesso associato a un processo o servizio. |
| Socket | Endpoint di comunicazione usato dall'applicazione. |
| Timeout | Limite di attesa oltre il quale un'operazione fallisce. |
| Loopback | Indirizzo locale `127.0.0.1`, utile per prove sullo stesso PC. |

### Le aree dati Modbus

| Area | Elemento | Dimensione logica | Uso tipico |
|---|---|---:|---|
| Coils | Bit | 1 bit | Flag leggibili e scrivibili. |
| Discrete Inputs | Bit | 1 bit | Ingressi normalmente in sola lettura. |
| Holding Registers | Registro | 16 bit | Valori leggibili/scrivibili, setpoint o comandi. |
| Input Registers | Registro | 16 bit | Valori di processo normalmente in sola lettura. |

Un registro è largo 16 bit. Un valore a 32 bit occupa più registri e richiede un accordo esplicito sull'ordine dei byte e delle parole.

> **Attenzione agli indirizzi:** documentazione e librerie possono usare notazioni diverse, come indirizzi umani `40001` o offset a partire da zero. Verifica gli indirizzi effettivi della libreria e del dispositivo; non correggerli a tentativi.

### Esempio di mappa concettuale

Questa tabella è un esempio, non una mappa definitiva. Una mappa reale va condivisa tra simulatore, Worker e HMI.

| Dato | Area proposta | Rappresentazione d'esempio |
|---|---|---|
| Stato macchina | Holding Register | `0 = STOP`, `1 = RUN`, `2 = ALARM` |
| Pezzi prodotti | Holding Register | Contatore intero non negativo |
| Temperatura | Input/Holding Register | Intero con scala ×10 |
| Codice allarme | Holding Register | `0 = nessun allarme`, altri codici documentati |
| Setpoint | Holding Register | Temperatura con scala concordata |
| Reset allarme | Coil o Holding Register | Comando momentaneo con regola definita |

Un comando non è necessariamente uno stato. `RESET` è una richiesta di azione, mentre `ALARM` è lo stato risultante: il PLC decide se il reset è accettabile e comunica il nuovo stato.

### Polling e frequenza

Il polling è una lettura ripetuta a intervalli regolari. Un intervallo corto migliora la reattività ma aumenta il carico su PLC, rete e database. La frequenza va scelta in base al dato. Non è sempre necessario inserire una riga SQL a ogni lettura se il valore non è cambiato.

---

## 4. C# e .NET

### Linguaggio e piattaforma

C# è il linguaggio; .NET è la piattaforma di esecuzione e il relativo ecosistema di librerie e strumenti. Il codice C# viene compilato e poi eseguito dal runtime .NET, che offre gestione della memoria, librerie standard, eccezioni e supporto all'asincronia.

### Value type e reference type

- Un **value type**, come `int` o una `struct`, rappresenta direttamente il proprio valore; copiarlo normalmente produce una copia indipendente.
- Un **reference type**, come una `class`, è usato tramite un riferimento; copiare il riferimento non duplica automaticamente l'oggetto.
- `ref` permette al metodo di operare sulla variabile del chiamante; `out` richiede al metodo di assegnare un valore prima di terminare.

La distinzione non si riduce a “stack contro heap”: posizione e durata dipendono dal contesto. Sono più importanti proprietà, riferimenti, mutabilità e durata delle risorse.

### Garbage Collector e risorse esterne

Il Garbage Collector libera memoria gestita quando gli oggetti non sono più raggiungibili. Non sostituisce la chiusura deterministica di una connessione SQL, uno stream o un socket. Per risorse `IDisposable` si usa normalmente `using`:

```csharp
// Dispose viene chiamato anche se il blocco termina con un'eccezione.
using var connection = new SqlConnection(connectionString);
await connection.OpenAsync(cancellationToken);
```

### Interfacce e dependency injection

Un'interfaccia descrive ciò che un componente sa fare senza legare il chiamante a una particolare implementazione. Un servizio può dipendere da `IProductionRepository`, mentre un'implementazione concreta usa SQL Server; durante un test si può sostituire con un fake.

La **dependency injection (DI)** fornisce le dipendenze agli oggetti dall'esterno. In .NET i servizi si registrano nel contenitore DI e vengono ricevuti, per esempio, nel costruttore del Worker.

### Eccezioni

Un `catch` dovrebbe gestire un caso che si sa come trattare. Evita blocchi `catch` vuoti: nascondono informazioni utili. Distingui errori temporanei recuperabili, dati non validi ed errori di configurazione o programmazione.

---

## 5. Polling, asincronia e affidabilità

### `async` e `await`

Le operazioni di rete e database attendono risorse esterne. `async`/`await` consente di sospendere l'operazione senza bloccare inutilmente il thread; non rende automaticamente il codice più veloce né parallelo.

```csharp
// Attesa cancellabile senza bloccare il thread con Thread.Sleep.
await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
```

`Task.WhenAll` attende più operazioni concorrenti, ma non rende sicura una collezione condivisa. Se più task aggiornano lo stesso stato serve una strategia di sincronizzazione.

### Cancellazione cooperativa

`CancellationToken` comunica la richiesta di fermarsi. Il codice deve propagare il token alle operazioni supportate e uscire dal ciclo ordinatamente, chiudendo connessioni e risorse.

### Retry, backoff e idempotenza

Un **retry** ripete un'operazione fallita. Una lettura è solitamente sicura da ripetere; una scrittura che crea un record può duplicarlo. Un **backoff** aumenta progressivamente l'attesa tra tentativi e deve avere limiti, log e condizioni di arresto.

Un'operazione è **idempotente** se ripeterla produce lo stesso effetto che eseguirla una sola volta. Per le integrazioni distribuite può essere utile assegnare un identificatore evento o una chiave univoca, così il destinatario riconosce le richieste già elaborate.

La rete può cadere dopo che il destinatario ha elaborato una richiesta ma prima che il mittente abbia ricevuto risposta. Per questo retry e deduplicazione vanno progettati insieme.

### Delta dei contatori

Se il PLC espone un totale cumulativo:

```text
delta = valore_corrente - valore_precedente
```

Se il contatore diminuisce, non assumere che esista una produzione negativa: potrebbe essere stato azzerato o riavviato, oppure aver raggiunto il limite del tipo. La strategia deve essere esplicita e verificata. In caso di reset è spesso corretto riallineare il valore precedente senza inventare pezzi prodotti.

---

## 6. SQL Server e integrità dei dati

### Modello relazionale

Una chiave primaria identifica una riga; una chiave esterna collega righe correlate e impedisce, per esempio, di registrare produzione per una macchina inesistente. `CHECK`, `NOT NULL` e `DEFAULT` proteggono la qualità del dato anche quando un altro client scrive nel database.

### Transazioni e ACID

| Proprietà | Significato |
|---|---|
| Atomicità | Tutte le modifiche riescono oppure vengono annullate. |
| Consistenza | I vincoli del database restano rispettati. |
| Isolamento | Le operazioni concorrenti non osservano stati parziali in modo scorretto. |
| Durabilità | Una modifica confermata resta persistente secondo le garanzie del database. |

Le transazioni dovrebbero essere brevi. Non mantenere lock mentre si effettuano chiamate HTTP o si attende il PLC.

### Parametri e SQL injection

Non concatenare input dell'utente dentro una query. Usa parametri tipizzati:

```csharp
command.CommandText = "SELECT Id, Codice FROM Macchine WHERE Codice = @codice";
command.Parameters.Add("@codice", SqlDbType.NVarChar, 50).Value = codice;
```

I parametri separano il valore dalla struttura della query e riducono il rischio di SQL injection. Per nomi di tabella/colonna, non parametrizzabili come valori ordinari, usa una lista consentita.

### Indici e performance

Un indice può ridurre le righe lette, ma occupa spazio e rende più costose le scritture. Va scelto in base a filtri, ordinamenti e query reali; piano di esecuzione e letture logiche aiutano a misurarne l'utilità.

### Connection string

La stringa di connessione è configurazione, non logica di business. In sviluppo locale si possono usare User Secrets o variabili d'ambiente; per altri ambienti si usano i sistemi di gestione dei segreti previsti.

> Non committare password, token o connection string con credenziali reali. `TrustServerCertificate=True` può essere utile in un ambiente locale di prova, ma non è una raccomandazione generale per la produzione.

---

## 7. Worker MES, allarmi e OEE

### Worker Service

Un Worker Service esegue attività in background senza finestra. `BackgroundService` fornisce un punto di ingresso per il lavoro asincrono; il Generic Host gestisce configurazione, dependency injection, logging e ciclo di vita.

In sviluppo si avvia prima come processo console: è più semplice osservare log ed errori. Solo dopo aver verificato arresto e configurazione si prova l'hosting come Windows Service.

### Ciclo di acquisizione

```text
avvio
  -> connetti al PLC
  -> leggi e valida i dati
  -> rileva cambiamenti rispetto all'ultima lettura
  -> salva produzione e transizioni di allarme
  -> registra log e metriche
  -> attendi l'intervallo configurato
  -> ripeti fino alla cancellazione
```

Un problema PLC non dovrebbe trasformare ogni ciclo in un'eccezione non gestita: il Worker può segnalare l'offline, attendere e riprovare secondo una politica definita.

### Ciclo di vita di un allarme

```text
nessun allarme -> allarme attivo -> allarme rientrato
```

Alla prima osservazione si apre un record con macchina, codice e timestamp. Se l'allarme persiste, non si crea un record a ogni polling. Al rientro si completa il record impostando la data di fine. Va considerato anche il riavvio del Worker mentre un allarme è ancora attivo.

### OEE: significato e limiti

```text
OEE = Disponibilità × Performance × Qualità

Disponibilità = Tempo operativo / Tempo di produzione pianificato
Performance   = Produzione effettiva / Produzione teorica nel tempo operativo
Qualità       = Pezzi buoni / Pezzi totali
```

Il risultato è una frazione: per mostrarlo in percentuale si moltiplica per 100. Se mancano tempi pianificati, tempi di fermo o ciclo ideale, alcuni fattori non si possono calcolare fedelmente. È meglio presentare un indicatore semplificato dichiarandone formula e limiti che chiamarlo OEE completo.

Gestire anche il caso con denominatore zero: nessuna produzione non deve produrre una divisione per zero o un valore apparentemente valido ma inventato.

---

## 8. API REST e integrazione ERP

Un'API REST espone risorse tramite URL e metodi HTTP. Nel mock ERP:

| Endpoint | Scopo |
|---|---|
| `GET /api/erp/orders/pending` | Recuperare ordini in attesa. |
| `POST /api/erp/orders/{orderCode}/complete` | Inviare il consuntivo di un ordine concluso. |

Richieste e risposte usano un formato concordato, di solito JSON. Validare input: un ordine senza codice o con quantità negativa non deve essere accettato come valido.

Il chiamante deve distinguere risposte positive da errori, timeout e input non valido. Un timeout non prova che il server non abbia elaborato la richiesta: potrebbe aver completato il lavoro ma la risposta potrebbe essersi persa.

Usare `HttpClient` secondo le pratiche .NET, preferibilmente tramite `IHttpClientFactory` quando il progetto usa dependency injection. Definire timeout e retry senza bloccare il ciclo principale del Worker.

Per non perdere consuntivi quando l'ERP è offline, una soluzione più robusta registra prima l'evento localmente e lo invia in seguito finché non viene confermato: questo schema è chiamato **outbox**. Si può iniziare con un flusso didattico più semplice, documentandone i limiti.

---

## 9. HMI WPF e MVVM

MVVM separa:

- **View:** finestra XAML e controlli visuali;
- **ViewModel:** proprietà e comandi presentati alla View;
- **Model/servizi:** dati e logica di dominio o accesso a PLC, API e database.

Il **data binding** collega una proprietà del ViewModel a un controllo. `INotifyPropertyChanged` avvisa WPF che una proprietà è cambiata; `ObservableCollection<T>` notifica aggiunte e rimozioni.

WPF usa un thread dedicato per disegnare e gestire input. Una chiamata di rete bloccante su quel thread rende la finestra non responsiva. Le operazioni I/O devono essere asincrone e gli aggiornamenti della UI devono rispettare il dispatcher e le regole del binding.

Un pulsante dovrebbe invocare un comando del ViewModel, non contenere logica di rete nel codice XAML. Inoltre, “comando di avvio inviato” e “macchina in RUN” sono fatti distinti: lo stato va confermato da una lettura o risposta prevista dal protocollo.

---

## 10. Sicurezza e logging

Anche un progetto locale deve seguire buone abitudini:

- limitare simulatori e servizi alla rete locale durante lo sviluppo;
- non esporre PLC simulati o database direttamente a Internet;
- non inserire credenziali in codice, log, screenshot o repository;
- validare registri, input API e comandi;
- usare permessi minimi necessari;
- distinguere configurazione locale, sviluppo e produzione;
- registrare informazioni utili senza salvare segreti o dati non necessari.

### Log strutturati

Un log strutturato conserva proprietà separate dal testo, rendendo più semplice filtrare per macchina, stato o timestamp.

| Livello | Uso |
|---|---|
| `Debug` | Dettagli tecnici utili nello sviluppo. |
| `Information` | Avvii, arresti e operazioni normali importanti. |
| `Warning` | Condizioni anomale recuperabili, come una riconnessione. |
| `Error` | Un'operazione è fallita e richiede attenzione. |
| `Critical` | Il processo o una funzione essenziale non può continuare. |

I log diagnostici non sostituiscono il database: i primi aiutano a capire il comportamento del software, il secondo conserva dati applicativi interrogabili e vincolati.

---

## 11. Test e collaudo

Procedere dal componente piccolo al flusso completo:

1. **Test unitari:** verificano funzioni isolate, come conversione della temperatura o calcolo del delta.
2. **Test di integrazione:** verificano un confine reale, per esempio un repository con SQL Server di test.
3. **Test del protocollo:** controllano lettura e scrittura dei registri con il PLC simulato.
4. **Test end-to-end:** percorrono un caso completo dall'ordine al consuntivo.
5. **Test di resilienza:** interrompono PLC, database o ERP e verificano recupero, log e assenza di duplicati.

Una prova significativa verifica il risultato atteso, non solo che il programma non sia terminato con un'eccezione. Dopo `STOP`, per esempio, si verifica lo stato letto dal PLC, non soltanto che il metodo del client sia stato chiamato.

### Casi limite da provare

- PLC non avviato all'avvio del Worker;
- connessione persa durante una lettura;
- contatore azzerato o riavviato;
- valore Modbus non valido o fuori scala;
- database non disponibile e successivo ripristino;
- evento ricevuto o inviato più di una volta;
- arresto del servizio durante un'attesa;
- ERP o webhook non raggiungibili;
- allarme ancora attivo dopo il riavvio del Worker.

---

## 12. Glossario

| Termine | Definizione |
|---|---|
| ADO.NET | API .NET per accedere a database relazionali. |
| API | Interfaccia che consente a componenti software di comunicare. |
| Coil | Bit Modbus normalmente leggibile e scrivibile. |
| Dependency injection | Fornitura di dipendenze a un oggetto dall'esterno. |
| DTO | Oggetto semplice usato per trasferire dati tra componenti. |
| ERP | Sistema aziendale che gestisce, fra le altre cose, ordini e pianificazione. |
| HMI | Interfaccia uomo-macchina usata dall'operatore. |
| Idempotenza | Proprietà per cui ripetere un'operazione non ne moltiplica l'effetto. |
| MES | Sistema che coordina e traccia l'esecuzione della produzione. |
| Modbus TCP | Protocollo Modbus trasportato su TCP/IP. |
| OEE | Indicatore composto di disponibilità, performance e qualità. |
| PLC | Controllore logico programmabile che controlla una macchina o un processo. |
| Polling | Lettura ripetuta a intervalli regolari. |
| Repository | Componente che incapsula l'accesso a una fonte dati. |
| Retry | Nuovo tentativo dopo un errore, secondo regole definite. |
| SCADA | Sistema di supervisione, acquisizione dati e controllo di processi. |
| Stored Procedure | Procedura SQL salvata ed eseguita nel database. |
| Webhook | Chiamata HTTP inviata in risposta a un evento. |
| Worker Service | Applicazione .NET pensata per attività in background. |