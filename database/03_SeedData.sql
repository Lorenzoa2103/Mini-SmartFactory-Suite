/* ============================================================================
   Mini-SmartFactory Suite — Script 03: Dati Iniziali Demo (Seed Idempotente)
   Prerequisito: aver eseguito gli script 01 e 02.
   ============================================================================ */

USE MiniSmartFactoryDB;
GO

-- 1. Inserimento delle 2 macchine della linea (se non già presenti)
IF NOT EXISTS (SELECT 1 FROM dbo.Macchine WHERE Codice = N'PRESSA_01')
BEGIN
    INSERT INTO dbo.Macchine (Codice, Nome, Tipo, SetpointDefault, TempoCicloIdealeSec)
    VALUES (N'PRESSA_01', N'Pressa Idraulica 01', N'PRESSA', 65.00, 2.00);
END

IF NOT EXISTS (SELECT 1 FROM dbo.Macchine WHERE Codice = N'FORNO_01')
BEGIN
    INSERT INTO dbo.Macchine (Codice, Nome, Tipo, SetpointDefault, TempoCicloIdealeSec)
    VALUES (N'FORNO_01', N'Forno di Tempra 01', N'FORNO', 185.00, 3.00);
END
GO

-- 2. Inserimento di 2 ordini di produzione demo (uno per macchina)
DECLARE @IdPressa INT = (SELECT Id FROM dbo.Macchine WHERE Codice = N'PRESSA_01');
DECLARE @IdForno  INT = (SELECT Id FROM dbo.Macchine WHERE Codice = N'FORNO_01');

IF NOT EXISTS (SELECT 1 FROM dbo.OrdiniProduzione WHERE CodiceOrdine = N'ORD-2026-001')
BEGIN
    INSERT INTO dbo.OrdiniProduzione (CodiceOrdine, CodiceArticolo, IdMacchina, QuantitaTarget, Stato, IniziatoIl)
    VALUES (N'ORD-2026-001', N'ART-PIASTRA-A1', @IdPressa, 100, N'IN_PROGRESS', SYSUTCDATETIME());
END

IF NOT EXISTS (SELECT 1 FROM dbo.OrdiniProduzione WHERE CodiceOrdine = N'ORD-2026-002')
BEGIN
    INSERT INTO dbo.OrdiniProduzione (CodiceOrdine, CodiceArticolo, IdMacchina, QuantitaTarget, Stato, IniziatoIl)
    VALUES (N'ORD-2026-002', N'ART-ALBERO-B2', @IdForno, 80, N'IN_PROGRESS', SYSUTCDATETIME());
END

-- 3. Un allarme storico già rientrato per popolare la vista storico in fase di test
IF NOT EXISTS (SELECT 1 FROM dbo.Allarmi WHERE CodiceAllarme = N'ALM_DEMO_01')
BEGIN
    INSERT INTO dbo.Allarmi (IdMacchina, CodiceAllarme, Descrizione, Gravita, Stato, DataInizio, DataFine)
    VALUES
    (
        @IdForno,
        N'ALM_DEMO_01',
        N'Test iniziale sensore temperatura forno (evento dimostrativo)',
        N'MEDIA',
        N'RIENTRATO',
        DATEADD(MINUTE, -30, SYSUTCDATETIME()),
        DATEADD(MINUTE, -25, SYSUTCDATETIME())
    );
END
GO

-- Verifica immediata dei dati inseriti
SELECT * FROM dbo.Macchine;
SELECT * FROM dbo.vw_RiepilogoOrdini;
SELECT * FROM dbo.vw_StoricoAllarmi;
GO

