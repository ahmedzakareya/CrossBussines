-- ==========================================================================================
-- Dental phase 1b - CDT codes (the ADA's Code on Dental Procedures) beside the hospital's own service code.
--
--   HospitalDentalProcedures.CdtCode  varchar(5) NULL   the procedure's CDT code, e.g. D2391
--   HospitalClaimLines.CdtCode        varchar(5) NULL   frozen from the procedure when a dental claim line is built
--   CK_HospitalDentalProcedures_CdtCode / CK_HospitalClaimLines_CdtCode
--       NULL, or a capital D and four digits. The comparison is made under a BINARY collation, so a lower-case 'd2391'
--       (which the database's case-insensitive collation would let through) is refused as well; the code writes 'D'.
--
-- Additive, NULLable, no backfill: a procedure has no CDT code until a manager gives it one. Each CHECK is counted
-- against the existing rows first (a row with another value THROWs 51882 naming the table, the count and the first ID).
-- Everything is read back at the end, each CHECK on its own CdtCode column: THROW 51883 rolls the whole change back.
-- A missing table THROWs 51881 before anything.
-- LOCK_TIMEOUT: a schema lock not granted within 60 s raises 1222 and XACT_ABORT rolls everything back, rather than
-- queueing behind a busy table (and making every reader of it queue behind this script).
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 60000;

IF OBJECT_ID(N'dbo.HospitalDentalProcedures', N'U') IS NULL OR OBJECT_ID(N'dbo.HospitalClaimLines', N'U') IS NULL
    THROW 51881, 'HospitalDentalProcedures or HospitalClaimLines is missing: apply the hospital dental and insurance slices first, then run this again.', 1;

BEGIN TRANSACTION;

IF COL_LENGTH('dbo.HospitalDentalProcedures', 'CdtCode') IS NULL
    ALTER TABLE dbo.HospitalDentalProcedures ADD CdtCode varchar(5) NULL;
IF COL_LENGTH('dbo.HospitalClaimLines', 'CdtCode') IS NULL
    ALTER TABLE dbo.HospitalClaimLines ADD CdtCode varchar(5) NULL;

DECLARE @bad int, @first int, @msg nvarchar(400);

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_HospitalDentalProcedures_CdtCode' AND parent_object_id = OBJECT_ID(N'dbo.HospitalDentalProcedures'))
BEGIN
    EXEC sp_executesql N'SELECT @n = COUNT(*), @f = MIN(ID) FROM dbo.HospitalDentalProcedures WHERE CdtCode IS NOT NULL AND NOT (CdtCode COLLATE Latin1_General_BIN LIKE ''D[0-9][0-9][0-9][0-9]'')',
        N'@n int OUTPUT, @f int OUTPUT', @n = @bad OUTPUT, @f = @first OUTPUT;
    IF @bad > 0
    BEGIN
        SET @msg = CONCAT(N'', @bad, N' HospitalDentalProcedures row(s) carry a CdtCode that is not D and four digits (first ID ', @first,
            N'). Correct it on the procedure, then run this again. Nothing was changed.');
        THROW 51882, @msg, 1;
    END;
    EXEC(N'ALTER TABLE dbo.HospitalDentalProcedures WITH CHECK ADD CONSTRAINT CK_HospitalDentalProcedures_CdtCode CHECK (CdtCode IS NULL OR CdtCode COLLATE Latin1_General_BIN LIKE ''D[0-9][0-9][0-9][0-9]'')');
END;

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_HospitalClaimLines_CdtCode' AND parent_object_id = OBJECT_ID(N'dbo.HospitalClaimLines'))
BEGIN
    EXEC sp_executesql N'SELECT @n = COUNT(*), @f = MIN(ID) FROM dbo.HospitalClaimLines WHERE CdtCode IS NOT NULL AND NOT (CdtCode COLLATE Latin1_General_BIN LIKE ''D[0-9][0-9][0-9][0-9]'')',
        N'@n int OUTPUT, @f int OUTPUT', @n = @bad OUTPUT, @f = @first OUTPUT;
    IF @bad > 0
    BEGIN
        SET @msg = CONCAT(N'', @bad, N' HospitalClaimLines row(s) carry a CdtCode that is not D and four digits (first ID ', @first,
            N'). Nothing was changed.');
        THROW 51882, @msg, 1;
    END;
    EXEC(N'ALTER TABLE dbo.HospitalClaimLines WITH CHECK ADD CONSTRAINT CK_HospitalClaimLines_CdtCode CHECK (CdtCode IS NULL OR CdtCode COLLATE Latin1_General_BIN LIKE ''D[0-9][0-9][0-9][0-9]'')');
END;

-- read-back: both columns, and each CHECK sitting on its own CdtCode column, trusted and enabled
IF (SELECT COUNT(*)
      FROM sys.check_constraints k
      JOIN sys.columns c ON c.object_id = k.parent_object_id AND c.column_id = k.parent_column_id
     WHERE ((k.name = N'CK_HospitalDentalProcedures_CdtCode' AND k.parent_object_id = OBJECT_ID(N'dbo.HospitalDentalProcedures'))
         OR (k.name = N'CK_HospitalClaimLines_CdtCode' AND k.parent_object_id = OBJECT_ID(N'dbo.HospitalClaimLines')))
       AND c.name = N'CdtCode' AND c.max_length = 5 AND c.is_nullable = 1 AND k.is_not_trusted = 0 AND k.is_disabled = 0) <> 2
    THROW 51883, 'Dental phase 1b did not land whole (a CdtCode column or its CHECK is missing, mis-sized, untrusted or disabled); everything was rolled back.', 1;

COMMIT TRANSACTION;
