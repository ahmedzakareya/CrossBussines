-- Hospital SQL-135 - a late dose is given with its reason, when the hospital asks for one.
-- WHY: the MAR refused a scheduled dose more than an hour EARLY, but took one thirteen hours LATE with no word
-- (the walk-through's ceftriaxone, MR-000010). Whether a late dose needs a reason is the hospital's policy, so it is a
-- setting: empty by default, which keeps today's behaviour for every company.
--   dbo.HospitalPharmacySettings  + LateReasonMinutes int NULL (NULL = no reason asked; else 15 to 1440 minutes past
--                                   the dose's time, after which a dose given needs its reason)
--                                 + CK_HospitalPharmacySettings_LateReasonMinutes (NULL or BETWEEN 15 AND 1440)
-- No row is written or changed; no table, index or trigger is created or dropped.
-- Idempotent: the column and the check are added only while missing.
-- RUN with sqlcmd -I -b on ONE connection. Read-back THROW 52801 if the column is not a nullable int or the check is
-- missing, disabled or untrusted.
-- DEPLOY ORDER: this slice BEFORE the code that reads the setting (that code reads the setting as off without the
-- column, so either order is safe; the setting cannot be saved until the slice is in).
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 60000;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
SET NOCOUNT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalPharmacySettings','U') IS NULL
 THROW 52800,'dbo.HospitalPharmacySettings is missing. Run the hospital pharmacy slices first; stop and look.',1;

IF COL_LENGTH('dbo.HospitalPharmacySettings', 'LateReasonMinutes') IS NULL
    ALTER TABLE dbo.HospitalPharmacySettings ADD LateReasonMinutes int NULL;

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalPharmacySettings') AND name = 'CK_HospitalPharmacySettings_LateReasonMinutes')
    EXEC(N'ALTER TABLE dbo.HospitalPharmacySettings WITH CHECK ADD CONSTRAINT CK_HospitalPharmacySettings_LateReasonMinutes CHECK (LateReasonMinutes IS NULL OR LateReasonMinutes BETWEEN 15 AND 1440);');

-- read-back: a nullable int, and its check enabled and trusted
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalPharmacySettings') AND name = 'LateReasonMinutes'
               AND is_nullable = 1 AND system_type_id = TYPE_ID('int'))
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalPharmacySettings')
               AND name = 'CK_HospitalPharmacySettings_LateReasonMinutes' AND is_disabled = 0 AND is_not_trusted = 0)
 THROW 52801,'HospitalPharmacySettings.LateReasonMinutes does not read back as a nullable int with its check enabled and trusted. Rolled back; stop and look.',1;

COMMIT TRANSACTION;
PRINT N'hospital_late_dose_reason: HospitalPharmacySettings.LateReasonMinutes in place (NULL = off; 15 to 1440 minutes), read-back 2/2.';
