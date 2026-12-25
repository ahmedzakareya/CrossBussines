-- ==========================================================================================
-- Hospital SQL-170 - the worklist tells the imaging machine the patient's pregnancy (p120).
-- The owner's second review: device linking.
--
-- A machine pulling its worklist (DICOM C-FIND, H228) may be told an explicitly female patient's Pregnancy Status
-- (0010,21C0) and her Last Menstrual Date (0010,21D0): an ultrasound then works the gestational age out from our record
-- instead of a person typing the date, and a CT or X-ray console shows "pregnant" at the machine. Telling it is the
-- company's choice, on the imaging archive settings:
--
--   HospitalPacsSettings   + WorklistSendsPregnancy (NULL or 0 = neither tag is sent, as today; 1 = sent)
--
-- Blast radius: one nullable column on an existing table. No data written; no check (a bit has no wrong value).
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
    THROW 53607, 'Run hospital_h199_pacs.sql first.', 1;

IF COL_LENGTH('dbo.HospitalPacsSettings','WorklistSendsPregnancy') IS NULL ALTER TABLE dbo.HospitalPacsSettings ADD WorklistSendsPregnancy bit NULL;

-- read back: the column with its type and nullability
IF NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalPacsSettings') AND c.name = 'WorklistSendsPregnancy' AND t.name = 'bit' AND c.is_nullable = 1)
    THROW 53608, 'hospital_rad_worklist_pregnancy.sql did not read back as written.', 1;

COMMIT TRANSACTION;
