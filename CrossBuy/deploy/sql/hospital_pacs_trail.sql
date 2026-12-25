-- ==========================================================================================
-- Hospital SQL-161 - the image archive in the patient's access trail (p108), and the retry of a study the archive
-- could not be reached for (p109). The owner's second review: device linking.
--
-- p108. "Ask the archive" on an imaging order sends the patient's record number out of the system to the hospital's
-- image archive (DICOM C-FIND), and "Bring the study" sends it again before the archive is told to send the pictures
-- (C-MOVE). Neither left a line anywhere. Both now leave one in the patient's access log, with their own area:
--   pacs        the archive was asked which studies it holds for the patient
--   pacs-bring  a study was asked for from the archive (a different act: its own line even within the quiet time of an ask)
-- The access log keeps its rule: the same person, the same patient, the same area within 10 minutes is one line.
--
--   HospitalPatientAccessLogs   CK_HospitalPatientAccessLogs_Area re-added WITH CHECK over every existing row, with
--                               the two new areas (SQL-123 had lab, radiology, pharmacy, fhir)
--   HospitalRadPriorStudies     + Attempts tinyint NOT NULL DEFAULT 0 (0-50): the tries made while the archive could
--                               not be reached; + NextTryAt datetime2 NULL: when the worker tries again (p109)
--
-- Blast radius: one check swapped on the access log (a scan of its Area column, inside the transaction); two columns on
-- a table of a few rows. No data written: every existing study gets Attempts 0 and no NextTryAt.
-- The two columns are SOFT at p108 (no code reads them yet) and HARD from p109, which maps them.
-- Idempotent. Needs hospital_access_areas.sql (SQL-123) and hospital_rad_prior_retrieve.sql (SQL-160) first.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF COL_LENGTH('dbo.HospitalPatientAccessLogs','Area') IS NULL OR OBJECT_ID('dbo.HospitalRadPriorStudies','U') IS NULL
    THROW 53592, 'Run hospital_access_areas.sql (SQL-123) and hospital_rad_prior_retrieve.sql (SQL-160) first.', 1;

-- an existing line in an area the check does not know refuses the whole slice, by name, before anything changes
DECLARE @bad int = (SELECT COUNT(*) FROM dbo.HospitalPatientAccessLogs
                    WHERE Area IS NOT NULL AND Area NOT IN ('lab','radiology','pharmacy','fhir','pacs','pacs-bring'));
IF @bad > 0
BEGIN
    DECLARE @msg nvarchar(200) = CONCAT(N'HospitalPatientAccessLogs has ', @bad, N' line(s) in an area the check does not allow: nothing changed.');
    THROW 53593, @msg, 1;
END

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalPatientAccessLogs_Area'
               AND parent_object_id = OBJECT_ID('dbo.HospitalPatientAccessLogs') AND definition LIKE '%''pacs-bring''%')
BEGIN
    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalPatientAccessLogs_Area')
        ALTER TABLE dbo.HospitalPatientAccessLogs DROP CONSTRAINT CK_HospitalPatientAccessLogs_Area;
    EXEC(N'ALTER TABLE dbo.HospitalPatientAccessLogs WITH CHECK ADD CONSTRAINT CK_HospitalPatientAccessLogs_Area CHECK (Area IS NULL OR Area IN (''lab'',''radiology'',''pharmacy'',''fhir'',''pacs'',''pacs-bring''))');
END

IF COL_LENGTH('dbo.HospitalRadPriorStudies','Attempts') IS NULL
    ALTER TABLE dbo.HospitalRadPriorStudies ADD Attempts tinyint NOT NULL CONSTRAINT DF_HospitalRadPriorStudies_Attempts DEFAULT (0);
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalRadPriorStudies_Attempts')
    EXEC(N'ALTER TABLE dbo.HospitalRadPriorStudies WITH CHECK ADD CONSTRAINT CK_HospitalRadPriorStudies_Attempts CHECK (Attempts <= 50)');
IF COL_LENGTH('dbo.HospitalRadPriorStudies','NextTryAt') IS NULL
    ALTER TABLE dbo.HospitalRadPriorStudies ADD NextTryAt datetime2 NULL;

-- read back: the area check trusted and naming both new areas; the two columns as written; their check trusted
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalPatientAccessLogs_Area' AND is_not_trusted = 0 AND is_disabled = 0
               AND definition LIKE '%''pacs''%' AND definition LIKE '%''pacs-bring''%' AND definition LIKE '%''fhir''%')
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
                  WHERE c.object_id = OBJECT_ID('dbo.HospitalRadPriorStudies') AND c.name = 'Attempts' AND t.name = 'tinyint' AND c.is_nullable = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
                  WHERE c.object_id = OBJECT_ID('dbo.HospitalRadPriorStudies') AND c.name = 'NextTryAt' AND t.name = 'datetime2' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalRadPriorStudies_Attempts' AND is_not_trusted = 0 AND is_disabled = 0)
    THROW 53594, 'hospital_pacs_trail.sql did not read back as written.', 1;

COMMIT TRANSACTION;
