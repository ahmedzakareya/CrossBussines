-- ==========================================================================================
-- Hospital SQL-171 - the worklist tells the imaging machine the patient's safety facts (p121).
-- The owner's second review: device linking.
--
-- A machine pulling its worklist (DICOM C-FIND, H228) may be told what the file records about the patient's safety:
-- her contrast allergies (0010,2110), other severe allergies as Medical Alerts (0010,2000), and the weight (0010,1030)
-- and height (0010,1020) of her latest vitals within a window, so a CT injector or a dose calculation at the console
-- starts from our record instead of a person typing it. Telling it is the company's choice, on the archive settings:
--
--   HospitalPacsSettings   + WorklistSendsSafety (NULL or 0 = none of the four tags is sent, as today; 1 = sent)
--                          + WorklistVitalsDays  (NULL = 30; else 1-365 days: older weights and heights are not sent)
--
-- Blast radius: two nullable columns on an existing table and one trusted check. No data written.
-- Idempotent. Needs H199 (hospital_h199_pacs.sql) first.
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

IF OBJECT_ID('dbo.HospitalPacsSettings','U') IS NULL
    THROW 53609, 'Run hospital_h199_pacs.sql first.', 1;

IF COL_LENGTH('dbo.HospitalPacsSettings','WorklistSendsSafety') IS NULL ALTER TABLE dbo.HospitalPacsSettings ADD WorklistSendsSafety bit NULL;
IF COL_LENGTH('dbo.HospitalPacsSettings','WorklistVitalsDays') IS NULL ALTER TABLE dbo.HospitalPacsSettings ADD WorklistVitalsDays int NULL;

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalPacsSettings_WorklistVitalsDays')
    EXEC(N'ALTER TABLE dbo.HospitalPacsSettings WITH CHECK ADD CONSTRAINT CK_HospitalPacsSettings_WorklistVitalsDays CHECK (WorklistVitalsDays IS NULL OR WorklistVitalsDays BETWEEN 1 AND 365)');

-- read back: both columns with their types and nullability, and the check trusted
IF NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalPacsSettings') AND c.name = 'WorklistSendsSafety' AND t.name = 'bit' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalPacsSettings') AND c.name = 'WorklistVitalsDays' AND t.name = 'int' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalPacsSettings_WorklistVitalsDays' AND is_not_trusted = 0
               AND parent_object_id = OBJECT_ID('dbo.HospitalPacsSettings'))
    THROW 53610, 'hospital_rad_worklist_safety.sql did not read back as written.', 1;

COMMIT TRANSACTION;
