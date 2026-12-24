-- ==========================================================================================
-- Hospital SQL-150 - the nurse PAUSES a continuous infusion and RESUMES the same bag (Primary 2026-12-24), and the
-- hours a bag may hang before the nursing station warns that it is to be changed (infection control).
--
--   HospitalMarEntries.Status            += 'Paused', 'Resumed'  (CK_HospitalMarEntries_Status re-created by name, WITH CHECK)
--   HospitalPharmacySettings.BagHangHours int NULL  (NULL = 24; else 12 to 168), CK_HospitalPharmacySettings_BagHangHours
--
-- A pause carries its reason (the existing Reason check: every status but 'Given' has one); a resume carries
-- 'Resumed'. Neither is a start: no delivery, no charge. CK_HospitalMarEntries_End (SQL-149) already keeps EndAt and
-- VolumeMl NULL on them. No data written: every entry keeps its status, every settings row NULL, so both checks hold
-- over the existing rows (WITH CHECK, read back trusted). No trigger on either table, so no HasTrigger. HARD: EF maps
-- BagHangHours, and a pause needs its status in the check. Idempotent.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalMarEntries','U') IS NULL OR COL_LENGTH('dbo.HospitalMarEntries','EndAt') IS NULL
    THROW 53460, 'Run the hospital nursing slice and hospital_infusion_end.sql (SQL-149) first.', 1;
IF OBJECT_ID('dbo.HospitalPharmacySettings','U') IS NULL
    THROW 53461, 'Run the hospital pharmacy slice first.', 1;

-- the status check, by name: dropped and re-created with the two statuses unless it already allows them
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalMarEntries_Status'
               AND parent_object_id = OBJECT_ID('dbo.HospitalMarEntries') AND definition LIKE '%''Paused''%' AND definition LIKE '%''Resumed''%')
BEGIN
    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalMarEntries_Status' AND parent_object_id = OBJECT_ID('dbo.HospitalMarEntries'))
        ALTER TABLE dbo.HospitalMarEntries DROP CONSTRAINT CK_HospitalMarEntries_Status;
    EXEC(N'ALTER TABLE dbo.HospitalMarEntries WITH CHECK ADD CONSTRAINT CK_HospitalMarEntries_Status CHECK ([Status] IN (''Given'',''Held'',''Missed'',''Ended'',''Paused'',''Resumed''))');
END

IF COL_LENGTH('dbo.HospitalPharmacySettings','BagHangHours') IS NULL
    ALTER TABLE dbo.HospitalPharmacySettings ADD BagHangHours int NULL;
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalPharmacySettings_BagHangHours' AND parent_object_id = OBJECT_ID('dbo.HospitalPharmacySettings'))
    EXEC(N'ALTER TABLE dbo.HospitalPharmacySettings WITH CHECK ADD CONSTRAINT CK_HospitalPharmacySettings_BagHangHours CHECK ([BagHangHours] IS NULL OR [BagHangHours] BETWEEN 12 AND 168)');

-- read back: the status check trusted with all six; the column a nullable int; its check trusted
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalMarEntries_Status' AND is_not_trusted = 0 AND is_disabled = 0
               AND parent_object_id = OBJECT_ID('dbo.HospitalMarEntries')
               AND definition LIKE '%''Given''%' AND definition LIKE '%''Held''%' AND definition LIKE '%''Missed''%' AND definition LIKE '%''Ended''%'
               AND definition LIKE '%''Paused''%' AND definition LIKE '%''Resumed''%')
    THROW 53462, 'hospital_infusion_pause.sql: the status check did not read back trusted with the six statuses.', 1;

IF NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalPharmacySettings') AND c.name = 'BagHangHours' AND t.name = 'int' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalPharmacySettings_BagHangHours' AND is_not_trusted = 0 AND is_disabled = 0
               AND parent_object_id = OBJECT_ID('dbo.HospitalPharmacySettings'))
    THROW 53463, 'hospital_infusion_pause.sql: BagHangHours did not read back as a nullable int with its check trusted.', 1;

COMMIT TRANSACTION;
