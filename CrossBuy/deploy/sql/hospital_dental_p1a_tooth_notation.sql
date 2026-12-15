-- ==========================================================================================
-- Dental phase 1a - the facility says how it writes teeth.
--
--   HospitalBillingSettings.ToothNotation  varchar(10) NULL   NULL = FDI (as today); 'Universal' or 'Palmer'
--   CK_HospitalBillingSettings_ToothNotation  NULL, 'FDI', 'Universal' or 'Palmer'
--
-- Display and typing only: every tooth stays stored as its FDI number and goes to payers as FDI, so no tooth column
-- changes. Additive, NULLable, no backfill. The CHECK is counted against the existing rows first (a row with another
-- value THROWs 51872 naming it). Everything is read back at the end, the CHECK on the ToothNotation column itself:
-- THROW 51873 rolls the whole change back. A missing table THROWs 51871 before anything.
-- LOCK_TIMEOUT: a schema lock not granted within 60 s raises 1222 and XACT_ABORT rolls everything back, rather
-- than queueing behind a busy table (and making every reader of it queue behind this script).
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 60000;

IF OBJECT_ID(N'dbo.HospitalBillingSettings', N'U') IS NULL
    THROW 51871, 'HospitalBillingSettings is missing: apply the hospital billing slices first, then run this again.', 1;

BEGIN TRANSACTION;

IF COL_LENGTH('dbo.HospitalBillingSettings', 'ToothNotation') IS NULL
    ALTER TABLE dbo.HospitalBillingSettings ADD ToothNotation varchar(10) NULL;

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_HospitalBillingSettings_ToothNotation' AND parent_object_id = OBJECT_ID(N'dbo.HospitalBillingSettings'))
BEGIN
    DECLARE @bad int, @first int;
    EXEC sp_executesql N'SELECT @n = COUNT(*), @f = MIN(ID) FROM dbo.HospitalBillingSettings WHERE ToothNotation IS NOT NULL AND ToothNotation NOT IN (''FDI'', ''Universal'', ''Palmer'')',
        N'@n int OUTPUT, @f int OUTPUT', @n = @bad OUTPUT, @f = @first OUTPUT;
    IF @bad > 0
    BEGIN
        DECLARE @msg nvarchar(400) = CONCAT(N'', @bad, N' billing settings row(s) carry an unknown ToothNotation (first ID ', @first,
            N'). Set it to NULL, FDI, Universal or Palmer, then run this again. Nothing was changed.');
        THROW 51872, @msg, 1;
    END;
    EXEC(N'ALTER TABLE dbo.HospitalBillingSettings WITH CHECK ADD CONSTRAINT CK_HospitalBillingSettings_ToothNotation CHECK (ToothNotation IS NULL OR ToothNotation IN (''FDI'', ''Universal'', ''Palmer''))');
END;

-- read-back: the column, and its CHECK sitting on that column, trusted and enabled
IF NOT EXISTS (SELECT 1
                 FROM sys.check_constraints k
                 JOIN sys.columns c ON c.object_id = k.parent_object_id AND c.column_id = k.parent_column_id
                WHERE k.name = N'CK_HospitalBillingSettings_ToothNotation' AND k.parent_object_id = OBJECT_ID(N'dbo.HospitalBillingSettings')
                  AND c.name = N'ToothNotation' AND k.is_not_trusted = 0 AND k.is_disabled = 0)
    THROW 51873, 'Dental phase 1a did not land whole (the column or its CHECK is missing, untrusted or disabled); everything was rolled back.', 1;

COMMIT TRANSACTION;
