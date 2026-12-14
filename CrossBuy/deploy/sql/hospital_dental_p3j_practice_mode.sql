-- ==========================================================================================
-- Dental phase 3j - the standalone dental clinic: the facility says what it is.
--
--   HospitalBillingSettings.PracticeMode  varchar(20) NULL   NULL = a hospital (as today); 'DentalClinic' = a dental
--                                                            clinic, shown a dental clinic's menu over the same tables
--   CK_HospitalBillingSettings_PracticeMode  NULL, 'Hospital' or 'DentalClinic'
--
-- Additive, NULLable, no backfill: every facility stays a hospital until a manager says otherwise. The CHECK is
-- counted against the existing rows first (a row with another value THROWs 51852 naming it). Everything is read back
-- at the end: THROW 51853 rolls the whole change back. A missing table THROWs 51851 before anything.
-- LOCK_TIMEOUT: a schema lock not granted within 60 s raises 1222 and XACT_ABORT rolls everything back, rather
-- than queueing behind a busy table (and making every reader of it queue behind this script).
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 60000;

IF OBJECT_ID(N'dbo.HospitalBillingSettings', N'U') IS NULL
    THROW 51851, 'HospitalBillingSettings is missing: apply the hospital billing slices first, then run this again.', 1;

BEGIN TRANSACTION;

IF COL_LENGTH('dbo.HospitalBillingSettings', 'PracticeMode') IS NULL
    ALTER TABLE dbo.HospitalBillingSettings ADD PracticeMode varchar(20) NULL;

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_HospitalBillingSettings_PracticeMode' AND parent_object_id = OBJECT_ID(N'dbo.HospitalBillingSettings'))
BEGIN
    DECLARE @bad int, @first int;
    EXEC sp_executesql N'SELECT @n = COUNT(*), @f = MIN(ID) FROM dbo.HospitalBillingSettings WHERE PracticeMode IS NOT NULL AND PracticeMode NOT IN (''Hospital'', ''DentalClinic'')',
        N'@n int OUTPUT, @f int OUTPUT', @n = @bad OUTPUT, @f = @first OUTPUT;
    IF @bad > 0
    BEGIN
        DECLARE @msg nvarchar(400) = CONCAT(N'', @bad, N' billing settings row(s) carry an unknown PracticeMode (first ID ', @first,
            N'). Set it to NULL, Hospital or DentalClinic, then run this again. Nothing was changed.');
        THROW 51852, @msg, 1;
    END;
    EXEC(N'ALTER TABLE dbo.HospitalBillingSettings WITH CHECK ADD CONSTRAINT CK_HospitalBillingSettings_PracticeMode CHECK (PracticeMode IS NULL OR PracticeMode IN (''Hospital'', ''DentalClinic''))');
END;

IF COL_LENGTH('dbo.HospitalBillingSettings', 'PracticeMode') IS NULL
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_HospitalBillingSettings_PracticeMode' AND parent_object_id = OBJECT_ID(N'dbo.HospitalBillingSettings')
                  AND is_not_trusted = 0 AND is_disabled = 0)
    THROW 51853, 'Dental phase 3j did not land whole (the column or the CHECK is missing, untrusted or disabled); everything was rolled back.', 1;

COMMIT TRANSACTION;
