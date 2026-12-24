-- ==========================================================================================
-- Hospital SQL-147 - a REFUSED look at a restricted file leaves a line (the restricted-file guard on every hospital
-- screen, Primary 2026-12-24). Who was refused, on what record, from which screen, and when - in the same access log
-- the file's openings already write to.
--
--   HospitalPatientAccessLogs.Action      += 'refused'   (CK_HospitalPatientAccessLogs_Action re-created by name)
--   HospitalPatientAccessLogs.RecordKind  varchar(24)  NULL  (the kind of record the screen was asked for)
--   HospitalPatientAccessLogs.RecordId    bigint       NULL  (its id)
--   HospitalPatientAccessLogs.Screen      nvarchar(200) NULL (the path asked for, without the query)
--
-- Three nullable columns and one widened check. No data written: every existing line keeps its action and NULLs.
-- No trigger exists on the table (checked: local DB2 and every slice), so none is kept. HARD: EF maps the columns.
-- Idempotent.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalPatientAccessLogs','U') IS NULL
    THROW 53430, 'Run the hospital patient access log slice first.', 1;

IF COL_LENGTH('dbo.HospitalPatientAccessLogs','RecordKind') IS NULL
    ALTER TABLE dbo.HospitalPatientAccessLogs ADD RecordKind varchar(24) NULL;
IF COL_LENGTH('dbo.HospitalPatientAccessLogs','RecordId') IS NULL
    ALTER TABLE dbo.HospitalPatientAccessLogs ADD RecordId bigint NULL;
IF COL_LENGTH('dbo.HospitalPatientAccessLogs','Screen') IS NULL
    ALTER TABLE dbo.HospitalPatientAccessLogs ADD Screen nvarchar(200) NULL;

-- the action check, by name: dropped and re-created with 'refused' unless it already allows it
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalPatientAccessLogs_Action'
               AND parent_object_id = OBJECT_ID('dbo.HospitalPatientAccessLogs') AND definition LIKE '%''refused''%')
BEGIN
    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalPatientAccessLogs_Action' AND parent_object_id = OBJECT_ID('dbo.HospitalPatientAccessLogs'))
        ALTER TABLE dbo.HospitalPatientAccessLogs DROP CONSTRAINT CK_HospitalPatientAccessLogs_Action;
    EXEC(N'ALTER TABLE dbo.HospitalPatientAccessLogs WITH CHECK ADD CONSTRAINT CK_HospitalPatientAccessLogs_Action CHECK ([Action] IN (''open'',''create'',''update'',''refused''))');
END

-- read back: the three columns as written, nullable; the check trusted and holding exactly the four actions
IF NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalPatientAccessLogs') AND c.name = 'RecordKind' AND t.name = 'varchar' AND c.max_length = 24 AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalPatientAccessLogs') AND c.name = 'RecordId' AND t.name = 'bigint' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalPatientAccessLogs') AND c.name = 'Screen' AND t.name = 'nvarchar' AND c.max_length = 400 AND c.is_nullable = 1)
    THROW 53431, 'hospital_access_refusals.sql: the columns did not read back as written.', 1;

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalPatientAccessLogs_Action' AND is_not_trusted = 0
               AND parent_object_id = OBJECT_ID('dbo.HospitalPatientAccessLogs')
               AND definition LIKE '%''open''%' AND definition LIKE '%''create''%' AND definition LIKE '%''update''%' AND definition LIKE '%''refused''%')
    THROW 53432, 'hospital_access_refusals.sql: the action check did not read back with the four actions.', 1;

COMMIT TRANSACTION;
