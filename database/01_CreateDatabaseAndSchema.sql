/* ============================================================================
   Mini-SmartFactory Suite — Script 01: Creazione Database e Schema Tabelle
   Target: SQL Server (istanza locale localhost)
   Nota: Lo script è idempotente (può essere rieseguito senza errori).
   ============================================================================ */

USE master;
GO

IF DB_ID(N'MiniSmartFactoryDB') IS NULL
BEGIN
    CREATE DATABASE MiniSmartFactoryDB;
    PRINT 'Database MiniSmartFactoryDB creato con successo.';
END
ELSE
BEGIN
    PRINT 'Database MiniSmartFactoryDB gia'' esistente: salto la creazione.';
END
GO

USE MiniSmartFactoryDB;
GO

/* ----------------------------------------------------------------------------
   1. Tabella dbo.Macchine
   Anagrafica delle macchine monitorate in linea (es. PRESSA_01, FORNO_01).
   ---------------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.Macchine', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Macchine
    (
        Id                  INT IDENTITY(1,1) NOT NULL,
        Codice              NVARCHAR(32)      NOT NULL,
        Nome                NVARCHAR(100)     NOT NULL,
        Tipo                NVARCHAR(50)      NOT NULL,
        SetpointDefault     DECIMAL(6,2)      NOT NULL,
        TempoCicloIdealeSec DECIMAL(6,2)      NOT NULL, -- Usato in Fase 3 per la Performance OEE
        Attiva              BIT               NOT NULL CONSTRAINT DF_Macchine_Attiva DEFAULT (1),
        CreataIl            DATETIME2(0)      NOT NULL CONSTRAINT DF_Macchine_CreataIl DEFAULT (SYSUTCDATETIME()),

        CONSTRAINT PK_Macchine PRIMARY KEY CLUSTERED (Id),
        CONSTRAINT UQ_Macchine_Codice UNIQUE (Codice),
        CONSTRAINT CK_Macchine_TempoCicloIdeale CHECK (TempoCicloIdealeSec > 0)
    );
END
GO

/* ----------------------------------------------------------------------------
   2. Tabella dbo.OrdiniProduzione
   Ordini pianificati (locali o scaricati dal mock ERP) assegnati a una macchina.
   ---------------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.OrdiniProduzione', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.OrdiniProduzione
    (
        Id                     INT IDENTITY(1,1) NOT NULL,
        CodiceOrdine           NVARCHAR(40)      NOT NULL,
        CodiceArticolo         NVARCHAR(50)      NOT NULL,
        IdMacchina             INT               NOT NULL,
        QuantitaTarget         INT               NOT NULL,
        PezziBuoniTotali       INT               NOT NULL CONSTRAINT DF_Ordini_PezziBuoni DEFAULT (0),
        PezziScartiTotali      INT               NOT NULL CONSTRAINT DF_Ordini_PezziScarti DEFAULT (0),
        Stato                  NVARCHAR(20)      NOT NULL CONSTRAINT DF_Ordini_Stato DEFAULT (N'PENDING'),
        CreatoIl               DATETIME2(0)      NOT NULL CONSTRAINT DF_Ordini_CreatoIl DEFAULT (SYSUTCDATETIME()),
        IniziatoIl             DATETIME2(0)      NULL,
        CompletatoIl           DATETIME2(0)      NULL,
        ConsuntivoErpInviato   BIT               NOT NULL CONSTRAINT DF_Ordini_ErpInviato DEFAULT (0),
        ConsuntivoErpInviatoIl DATETIME2(0)      NULL,

        CONSTRAINT PK_OrdiniProduzione PRIMARY KEY CLUSTERED (Id),
        CONSTRAINT UQ_OrdiniProduzione_Codice UNIQUE (CodiceOrdine),
        CONSTRAINT FK_OrdiniProduzione_Macchine FOREIGN KEY (IdMacchina) REFERENCES dbo.Macchine(Id),
        CONSTRAINT CK_Ordini_QuantitaTarget CHECK (QuantitaTarget > 0),
        CONSTRAINT CK_Ordini_PezziBuoni CHECK (PezziBuoniTotali >= 0),
        CONSTRAINT CK_Ordini_PezziScarti CHECK (PezziScartiTotali >= 0),
        CONSTRAINT CK_Ordini_Stato CHECK (Stato IN (N'PENDING', N'IN_PROGRESS', N'COMPLETED', N'CANCELLED'))
    );
END
GO

/* ----------------------------------------------------------------------------
   3. Tabella dbo.LogProduzione
   Storico delle rilevazioni/variazioni (delta) di produzione raccolte dal MES.
   ---------------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.LogProduzione', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.LogProduzione
    (
        Id               BIGINT IDENTITY(1,1) NOT NULL,
        IdMacchina       INT                  NOT NULL,
        IdOrdine         INT                  NULL,
        DeltaPezziBuoni  INT                  NOT NULL CONSTRAINT DF_LogProd_Buoni DEFAULT (0),
        DeltaPezziScarti INT                  NOT NULL CONSTRAINT DF_LogProd_Scarti DEFAULT (0),
        Temperatura      DECIMAL(6,2)         NOT NULL,
        StatoMacchina    TINYINT              NOT NULL, -- 0 = STOP, 1 = RUN, 2 = ALARM
        RilevatoIl       DATETIME2(0)         NOT NULL CONSTRAINT DF_LogProd_RilevatoIl DEFAULT (SYSUTCDATETIME()),

        CONSTRAINT PK_LogProduzione PRIMARY KEY CLUSTERED (Id),
        CONSTRAINT FK_LogProduzione_Macchine FOREIGN KEY (IdMacchina) REFERENCES dbo.Macchine(Id),
        CONSTRAINT FK_LogProduzione_Ordini FOREIGN KEY (IdOrdine) REFERENCES dbo.OrdiniProduzione(Id),
        CONSTRAINT CK_LogProd_DeltaBuoni CHECK (DeltaPezziBuoni >= 0),
        CONSTRAINT CK_LogProd_DeltaScarti CHECK (DeltaPezziScarti >= 0),
        CONSTRAINT CK_LogProd_StatoMacchina CHECK (StatoMacchina IN (0, 1, 2))
    );
END
GO

/* ----------------------------------------------------------------------------
   4. Tabella dbo.Allarmi
   Ciclo di vita degli allarmi: apertura (ATTIVO) -> rientro (RIENTRATO).
   ---------------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.Allarmi', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Allarmi
    (
        Id            BIGINT IDENTITY(1,1) NOT NULL,
        IdMacchina    INT                  NOT NULL,
        CodiceAllarme NVARCHAR(30)         NOT NULL,
        Descrizione   NVARCHAR(200)        NOT NULL,
        Gravita       NVARCHAR(20)         NOT NULL,
        Stato         NVARCHAR(20)         NOT NULL CONSTRAINT DF_Allarmi_Stato DEFAULT (N'ATTIVO'),
        DataInizio    DATETIME2(0)         NOT NULL CONSTRAINT DF_Allarmi_DataInizio DEFAULT (SYSUTCDATETIME()),
        DataFine      DATETIME2(0)         NULL,

        CONSTRAINT PK_Allarmi PRIMARY KEY CLUSTERED (Id),
        CONSTRAINT FK_Allarmi_Macchine FOREIGN KEY (IdMacchina) REFERENCES dbo.Macchine(Id),
        CONSTRAINT CK_Allarmi_Gravita CHECK (Gravita IN (N'BASSA', N'MEDIA', N'ALTA', N'CRITICA')),
        CONSTRAINT CK_Allarmi_Stato CHECK (Stato IN (N'ATTIVO', N'RIENTRATO')),
        CONSTRAINT CK_Allarmi_DateCoerenti CHECK (DataFine IS NULL OR DataFine >= DataInizio)
    );
END
GO

/* ----------------------------------------------------------------------------
   5. Tabella dbo.NotificheOutbox
   Coda locale per invii affidabili e idempotenti verso ERP e webhook n8n.
   ---------------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.NotificheOutbox', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.NotificheOutbox
    (
        Id                BIGINT IDENTITY(1,1) NOT NULL,
        TipoEvento        NVARCHAR(40)         NOT NULL,
        ChiaveIdempotenza NVARCHAR(120)        NOT NULL,
        PayloadJson       NVARCHAR(MAX)        NOT NULL,
        Stato             NVARCHAR(20)         NOT NULL CONSTRAINT DF_Outbox_Stato DEFAULT (N'PENDING'),
        Tentativi         INT                  NOT NULL CONSTRAINT DF_Outbox_Tentativi DEFAULT (0),
        UltimoErrore      NVARCHAR(500)        NULL,
        CreatoIl          DATETIME2(0)         NOT NULL CONSTRAINT DF_Outbox_CreatoIl DEFAULT (SYSUTCDATETIME()),
        InviatoIl         DATETIME2(0)         NULL,

        CONSTRAINT PK_NotificheOutbox PRIMARY KEY CLUSTERED (Id),
        CONSTRAINT UQ_NotificheOutbox_Chiave UNIQUE (ChiaveIdempotenza),
        CONSTRAINT CK_Outbox_TipoEvento CHECK (TipoEvento IN (N'ERP_COMPLETE', N'N8N_ALARM', N'N8N_SCRAP_ALERT')),
        CONSTRAINT CK_Outbox_Stato CHECK (Stato IN (N'PENDING', N'SENT', N'FAILED')),
        CONSTRAINT CK_Outbox_Tentativi CHECK (Tentativi >= 0)
    );
END
GO

/* ----------------------------------------------------------------------------
   6. Indici motivati dalle query operative (MES Worker e HMI)
   ---------------------------------------------------------------------------- */

-- Ricerca rapida dell'ordine attivo per macchina (usata dal MES a ogni ciclo)
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_OrdiniProduzione_Macchina_Stato' AND object_id = OBJECT_ID(N'dbo.OrdiniProduzione'))
BEGIN
    CREATE NONCLUSTERED INDEX IX_OrdiniProduzione_Macchina_Stato
        ON dbo.OrdiniProduzione (IdMacchina, Stato)
        INCLUDE (CodiceOrdine, QuantitaTarget, PezziBuoniTotali, PezziScartiTotali);
END
GO

-- Lettura dello storico produzione per macchina in ordine cronologico (KPI / OEE)
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_LogProduzione_Macchina_RilevatoIl' AND object_id = OBJECT_ID(N'dbo.LogProduzione'))
BEGIN
    CREATE NONCLUSTERED INDEX IX_LogProduzione_Macchina_RilevatoIl
        ON dbo.LogProduzione (IdMacchina, RilevatoIl DESC)
        INCLUDE (DeltaPezziBuoni, DeltaPezziScarti, Temperatura, StatoMacchina);
END
GO

-- Indice filtrato UNICO: impedisce di aprire due volte lo stesso allarme ancora ATTIVO sulla stessa macchina
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_Allarmi_AttivoUnico' AND object_id = OBJECT_ID(N'dbo.Allarmi'))
BEGIN
    CREATE UNIQUE NONCLUSTERED INDEX UX_Allarmi_AttivoUnico
        ON dbo.Allarmi (IdMacchina, CodiceAllarme)
        WHERE Stato = N'ATTIVO';
END
GO

-- Lettura ultimi allarmi per la DataGrid della HMI
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Allarmi_DataInizioDesc' AND object_id = OBJECT_ID(N'dbo.Allarmi'))
BEGIN
    CREATE NONCLUSTERED INDEX IX_Allarmi_DataInizioDesc
        ON dbo.Allarmi (DataInizio DESC)
        INCLUDE (IdMacchina, CodiceAllarme, Descrizione, Gravita, Stato, DataFine);
END
GO

-- Estrazione notifiche pendenti da inviare verso ERP o n8n
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_NotificheOutbox_Pending' AND object_id = OBJECT_ID(N'dbo.NotificheOutbox'))
BEGIN
    CREATE NONCLUSTERED INDEX IX_NotificheOutbox_Pending
        ON dbo.NotificheOutbox (Stato, CreatoIl)
        WHERE Stato = N'PENDING';
END
GO

PRINT 'Schema MiniSmartFactoryDB creato/verificato correttamente.';
GO

