-- ==========================================================================================
-- Hospital SQL-149 - the nurse records a continuous infusion's ACTUAL end (Primary 2026-12-24): the bag finished or the
-- line was removed, when, and the volume infused if it was measured. One MAR entry with the status 'Ended'.
--
--   HospitalMarEntries.Status     += 'Ended'   (CK_HospitalMarEntries_Status re-created by name, WITH CHECK)
--   HospitalMarEntries.EndAt      datetime2     NULL  (when the infusion ended, UTC)
--   HospitalMarEntries.VolumeMl   decimal(10,2) NULL  (the volume infused, if measured)
--   CK_HospitalMarEntries_End     an 'Ended' entry has no due time, has its end and its reason; EndAt and VolumeMl
--                                 only on an 'Ended' entry; the volume above 0 and at most 5000 mL
--
-- Two nullable columns, one widened check and one new check. No data written: every existing entry keeps its status
-- and NULLs, so both checks hold over the existing rows (WITH CHECK, read back trusted). The witness and reason checks
-- are unchanged: a witness only on 'Given', a reason on every other status. No trigger on the table (none in any slice),
-- so no HasTrigger. HARD: EF maps the columns. Idempotent.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalMarEntries','U') IS NULL
    THROW 53450, 'Run the hospital nursing slice (hospital_h14_nursing.sql) first.', 1;

IF COL_LENGTH('dbo.HospitalMarEntries','EndAt') IS NULL
    ALTER TABLE dbo.HospitalMarEntries ADD EndAt datetime2 NULL;
IF COL_LENGTH('dbo.HospitalMarEntries','VolumeMl') IS NULL
    ALTER TABLE dbo.HospitalMarEntries ADD VolumeMl decimal(10,2) NULL;

-- the status check, by name: dropped and re-created with 'Ended' unless it already allows it
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalMarEntries_Status'
               AND parent_object_id = OBJECT_ID('dbo.HospitalMarEntries') AND definition LIKE '%''Ended''%')
BEGIN
    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalMarEntries_Status' AND parent_object_id = OBJECT_ID('dbo.HospitalMarEntries'))
        ALTER TABLE dbo.HospitalMarEntries DROP CONSTRAINT CK_HospitalMarEntries_Status;
    EXEC(N'ALTER TABLE dbo.HospitalMarEntries WITH CHECK ADD CONSTRAINT CK_HospitalMarEntries_Status CHECK ([Status] IN (''Given'',''Held'',''Missed'',''Ended''))');
END

-- the end's own check (a new name: created once, over the existing rows)
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalMarEntries_End' AND parent_object_id = OBJECT_ID('dbo.HospitalMarEntries'))
    EXEC(N'ALTER TABLE dbo.HospitalMarEntries WITH CHECK ADD CONSTRAINT CK_HospitalMarEntries_End CHECK (
        ([Status] = ''Ended'' AND [DueAt] IS NULL AND [EndAt] IS NOT NULL AND [Reason] IS NOT NULL)
        OR ([Status] <> ''Ended'' AND [EndAt] IS NULL AND [VolumeMl] IS NULL))');
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalMarEntries_EndVolume' AND parent_object_id = OBJECT_ID('dbo.HospitalMarEntries'))
    EXEC(N'ALTER TABLE dbo.HospitalMarEntries WITH CHECK ADD CONSTRAINT CK_HospitalMarEntries_EndVolume CHECK ([VolumeMl] IS NULL OR ([VolumeMl] > 0 AND [VolumeMl] <= 5000))');

-- read back: the two columns as written, nullable; the three checks trusted
IF NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalMarEntries') AND c.name = 'EndAt' AND t.name = 'datetime2' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalMarEntries') AND c.name = 'VolumeMl' AND t.name = 'decimal' AND c.precision = 10 AND c.scale = 2 AND c.is_nullable = 1)
    THROW 53451, 'hospital_infusion_end.sql: the columns did not read back as written.', 1;

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalMarEntries_Status' AND is_not_trusted = 0 AND is_disabled = 0
               AND parent_object_id = OBJECT_ID('dbo.HospitalMarEntries')
               AND definition LIKE '%''Given''%' AND definition LIKE '%''Held''%' AND definition LIKE '%''Missed''%' AND definition LIKE '%''Ended''%')
    THROW 53452, 'hospital_infusion_end.sql: the status check did not read back trusted with the four statuses.', 1;

IF (SELECT COUNT(*) FROM sys.check_constraints WHERE name IN ('CK_HospitalMarEntries_End','CK_HospitalMarEntries_EndVolume')
               AND is_not_trusted = 0 AND is_disabled = 0 AND parent_object_id = OBJECT_ID('dbo.HospitalMarEntries')) <> 2
    THROW 53453, 'hospital_infusion_end.sql: the end checks did not read back trusted.', 1;

COMMIT TRANSACTION;
