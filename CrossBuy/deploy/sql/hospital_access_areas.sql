-- ==========================================================================================
-- Hospital SQL-123 - who READ a patient's results (assessment report, Phase A: the access log covered the patient
-- file only). A laboratory order, a radiology order, a prescription at the pharmacy and every FHIR read by another
-- system now leave a line in the same access log, naming the area it was read in.
--
--   HospitalPatientAccessLogs.Area  varchar(12) NULL  (NULL: the patient file, as before;
--                                                      otherwise lab / radiology / pharmacy / fhir)
--
-- One nullable column and its check. No data written: every existing line is a file opening and stays NULL.
-- Idempotent.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalPatientAccessLogs','U') IS NULL
    THROW 52690, 'Run the hospital patient access log slice first.', 1;

IF COL_LENGTH('dbo.HospitalPatientAccessLogs','Area') IS NULL
    ALTER TABLE dbo.HospitalPatientAccessLogs ADD Area varchar(12) NULL;

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalPatientAccessLogs_Area')
    EXEC(N'ALTER TABLE dbo.HospitalPatientAccessLogs WITH CHECK ADD CONSTRAINT CK_HospitalPatientAccessLogs_Area CHECK (Area IS NULL OR Area IN (''lab'',''radiology'',''pharmacy'',''fhir''))');

-- read back: the column as written, nullable, and its trusted check
IF NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalPatientAccessLogs') AND c.name = 'Area'
                 AND t.name = 'varchar' AND c.max_length = 12 AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalPatientAccessLogs_Area' AND is_not_trusted = 0)
    THROW 52691, 'hospital_access_areas.sql did not read back as written.', 1;

COMMIT TRANSACTION;
