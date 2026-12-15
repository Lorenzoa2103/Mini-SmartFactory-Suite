/* ============================================================================
   Mini-SmartFactory Suite — Script 04: Collaudo Stored Procedure + ROLLBACK
   Scopo: verificare che sp_RegistraProduzione scriva correttamente e che il
          ROLLBACK riporti il database allo stato pulito di partenza.
   ============================================================================ */

USE MiniSmartFactoryDB;
GO

DECLARE @IdPressa INT = (SELECT Id FROM dbo.Macchine WHERE Codice = N'PRESSA_01');
DECLARE @IdOrdine INT = (SELECT Id FROM dbo.OrdiniProduzione WHERE CodiceOrdine = N'ORD-2026-001');
DECLARE @Completato BIT;

PRINT '--- 1. STATO PRIMA DEL TEST ---';
SELECT CodiceOrdine, PezziBuoniTotali, PezziScartiTotali, StatoOrdine, PercentualeCompletamento
FROM dbo.vw_RiepilogoOrdini
WHERE IdOrdine = @IdOrdine;

BEGIN TRANSACTION;

    -- Simuliamo una registrazione di 10 pezzi buoni e 1 scarto
    EXEC dbo.sp_RegistraProduzione
        @IdMacchina       = @IdPressa,
        @IdOrdine         = @IdOrdine,
        @DeltaPezziBuoni  = 10,
        @DeltaPezziScarti = 1,
        @Temperatura      = 64.50,
        @StatoMacchina    = 1, -- RUN
        @OrdineCompletato = @Completato OUTPUT;

    PRINT '--- 2. STATO DURANTE LA TRANSAZIONE (prima del ROLLBACK) ---';
    SELECT @Completato AS OrdineCompletatoOutput;

    SELECT CodiceOrdine, PezziBuoniTotali, PezziScartiTotali, StatoOrdine, PercentualeCompletamento
    FROM dbo.vw_RiepilogoOrdini
    WHERE IdOrdine = @IdOrdine;

    SELECT TOP (5) Id, IdMacchina, IdOrdine, DeltaPezziBuoni, DeltaPezziScarti, Temperatura, StatoMacchina, RilevatoIl
    FROM dbo.LogProduzione
    ORDER BY Id DESC;

ROLLBACK TRANSACTION;

PRINT '--- 3. STATO DOPO IL ROLLBACK (deve tornare a 0 pezzi!) ---';
SELECT CodiceOrdine, PezziBuoniTotali, PezziScartiTotali, StatoOrdine, PercentualeCompletamento
FROM dbo.vw_RiepilogoOrdini
WHERE IdOrdine = @IdOrdine;
GO

