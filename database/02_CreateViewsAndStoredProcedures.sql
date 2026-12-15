/* ============================================================================
   Mini-SmartFactory Suite — Script 02: Viste e Stored Procedure
   Prerequisito: aver eseguito 01_CreateDatabaseAndSchema.sql
   ============================================================================ */

USE MiniSmartFactoryDB;
GO

/* ----------------------------------------------------------------------------
   1. Vista dbo.vw_RiepilogoOrdini
   Fornisce una vista pronta per HMI/MES con percentuale completamento sicura.
   ---------------------------------------------------------------------------- */
CREATE OR ALTER VIEW dbo.vw_RiepilogoOrdini
AS
SELECT
    o.Id                    AS IdOrdine,
    o.CodiceOrdine,
    o.CodiceArticolo,
    m.Id                    AS IdMacchina,
    m.Codice                AS CodiceMacchina,
    m.Nome                  AS NomeMacchina,
    o.QuantitaTarget,
    o.PezziBuoniTotali,
    o.PezziScartiTotali,
    o.Stato                 AS StatoOrdine,
    CAST(
        CASE
            WHEN o.QuantitaTarget = 0 THEN 0
            WHEN o.PezziBuoniTotali >= o.QuantitaTarget THEN 100.00
            ELSE (CAST(o.PezziBuoniTotali AS DECIMAL(10,2)) * 100.0) / o.QuantitaTarget
        END
    AS DECIMAL(5,2))        AS PercentualeCompletamento,
    o.ConsuntivoErpInviato,
    o.CreatoIl,
    o.IniziatoIl,
    o.CompletatoIl
FROM dbo.OrdiniProduzione AS o
INNER JOIN dbo.Macchine AS m
    ON m.Id = o.IdMacchina;
GO

/* ----------------------------------------------------------------------------
   2. Vista dbo.vw_StoricoAllarmi
   Pronta per popolare la tabella storico allarmi nella HMI WPF (Fase 5).
   ---------------------------------------------------------------------------- */
CREATE OR ALTER VIEW dbo.vw_StoricoAllarmi
AS
SELECT
    a.Id,
    a.IdMacchina,
    m.Codice       AS CodiceMacchina,
    m.Nome         AS NomeMacchina,
    a.CodiceAllarme,
    a.Descrizione,
    a.Gravita,
    a.Stato,
    a.DataInizio,
    a.DataFine
FROM dbo.Allarmi AS a
INNER JOIN dbo.Macchine AS m
    ON m.Id = a.IdMacchina;
GO

/* ----------------------------------------------------------------------------
   3. Stored Procedure dbo.sp_RegistraProduzione
   Registra un evento di produzione e aggiorna l'ordine in modo ATOMICO.
   ---------------------------------------------------------------------------- */
CREATE OR ALTER PROCEDURE dbo.sp_RegistraProduzione
    @IdMacchina        INT,
    @IdOrdine          INT           = NULL,
    @DeltaPezziBuoni   INT,
    @DeltaPezziScarti  INT           = 0,
    @Temperatura       DECIMAL(6,2),
    @StatoMacchina     TINYINT,
    @OrdineCompletato  BIT           OUTPUT
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON; -- Se avviene un errore grave, forza il rollback automatico della transazione

    SET @OrdineCompletato = 0;

    -- Validazioni esplicite dei parametri in ingresso
    IF @DeltaPezziBuoni < 0 OR @DeltaPezziScarti < 0
    BEGIN
        THROW 50001, 'I delta pezzi buoni e scarti non possono essere negativi.', 1;
    END

    IF @StatoMacchina NOT IN (0, 1, 2)
    BEGIN
        THROW 50002, 'StatoMacchina non valido. Valori ammessi: 0 (STOP), 1 (RUN), 2 (ALARM).', 1;
    END

    IF NOT EXISTS (SELECT 1 FROM dbo.Macchine WHERE Id = @IdMacchina)
    BEGIN
        THROW 50003, 'La macchina specificata non esiste in dbo.Macchine.', 1;
    END

    -- Gestione transazione nidificata-safe (funziona sia da sola sia dentro un test con BEGIN TRAN / ROLLBACK)
    DECLARE @TranIniziataQui BIT = 0;

    BEGIN TRY
        IF @@TRANCOUNT = 0
        BEGIN
            BEGIN TRANSACTION;
            SET @TranIniziataQui = 1;
        END

        -- Se è associato un ordine, verifichiamo coerenza e blocchiamo la riga fino al COMMIT
        IF @IdOrdine IS NOT NULL
        BEGIN
            DECLARE @IdMacchinaOrdine INT;
            DECLARE @StatoOrdine NVARCHAR(20);

            SELECT
                @IdMacchinaOrdine = IdMacchina,
                @StatoOrdine      = Stato
            FROM dbo.OrdiniProduzione WITH (UPDLOCK, ROWLOCK)
            WHERE Id = @IdOrdine;

            IF @IdMacchinaOrdine IS NULL
            BEGIN
                THROW 50004, 'Ordine di produzione non trovato.', 1;
            END

            IF @IdMacchinaOrdine <> @IdMacchina
            BEGIN
                THROW 50005, 'L''ordine specificato non appartiene alla macchina indicata.', 1;
            END

            IF @StatoOrdine = N'CANCELLED'
            BEGIN
                THROW 50006, 'Impossibile registrare produzione su un ordine annullato (CANCELLED).', 1;
            END
        END

        -- 1. Inserimento del record di log produzione
        INSERT INTO dbo.LogProduzione
        (
            IdMacchina,
            IdOrdine,
            DeltaPezziBuoni,
            DeltaPezziScarti,
            Temperatura,
            StatoMacchina
        )
        VALUES
        (
            @IdMacchina,
            @IdOrdine,
            @DeltaPezziBuoni,
            @DeltaPezziScarti,
            @Temperatura,
            @StatoMacchina
        );

        -- 2. Aggiornamento dei contatori dell'ordine (se presente)
        IF @IdOrdine IS NOT NULL
        BEGIN
            UPDATE dbo.OrdiniProduzione
            SET
                PezziBuoniTotali  = PezziBuoniTotali + @DeltaPezziBuoni,
                PezziScartiTotali = PezziScartiTotali + @DeltaPezziScarti,
                IniziatoIl        = COALESCE(IniziatoIl, SYSUTCDATETIME()),
                Stato             = CASE
                                        WHEN (PezziBuoniTotali + @DeltaPezziBuoni) >= QuantitaTarget THEN N'COMPLETED'
                                        ELSE N'IN_PROGRESS'
                                    END,
                CompletatoIl      = CASE
                                        WHEN (PezziBuoniTotali + @DeltaPezziBuoni) >= QuantitaTarget
                                            THEN COALESCE(CompletatoIl, SYSUTCDATETIME())
                                        ELSE CompletatoIl
                                    END
            WHERE Id = @IdOrdine;

            SELECT @OrdineCompletato = CASE WHEN Stato = N'COMPLETED' THEN 1 ELSE 0 END
            FROM dbo.OrdiniProduzione
            WHERE Id = @IdOrdine;
        END

        IF @TranIniziataQui = 1
        BEGIN
            COMMIT TRANSACTION;
        END
    END TRY
    BEGIN CATCH
        IF @TranIniziataQui = 1 AND @@TRANCOUNT > 0
        BEGIN
            ROLLBACK TRANSACTION;
        END;
        THROW;
    END CATCH
END
GO

PRINT 'Viste e Stored Procedure create/aggiornate correttamente.';
GO

