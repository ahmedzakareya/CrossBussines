-- ==========================================================================================
-- Hospital SQL-139 - the Holter recording (the device-linking study: ECG, Holter, Sudoscan). A cardiac study may be a
-- Holter (an ambulatory ECG of 24 hours or more). The Holter analysis station sends its summary on the ECG interface
-- (HL7 v2 ORU^R01), kept as the DEVICE reading until the cardiologist reads and signs the study; its report (PDF) is
-- kept on the patient's record (a document, no table here).
--
--   HospitalCardioStudies   Kind may be 'Holter' (the column widened from nvarchar(5) to nvarchar(10))
--                           + HolterHours, BeatsTotal, HrMin, HrMax, VeBeats, SveBeats, LongestPauseMs, AfBurdenPct
--                           + CK_HospitalCardioStudies_Holter (the summary's ranges)
--
-- Idempotent. No data written.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalCardioStudies','U') IS NULL OR COL_LENGTH('dbo.HospitalCardioStudies', 'DeviceReadAt') IS NULL
    THROW 53390, 'Run the cardiology slices first (hospital_h218_cardiology.sql, hospital_h221_ecg_device.sql).', 1;

IF COL_LENGTH('dbo.HospitalCardioStudies', 'HolterHours') IS NULL
    ALTER TABLE dbo.HospitalCardioStudies ADD HolterHours int NULL;
IF COL_LENGTH('dbo.HospitalCardioStudies', 'BeatsTotal') IS NULL
    ALTER TABLE dbo.HospitalCardioStudies ADD BeatsTotal int NULL;
IF COL_LENGTH('dbo.HospitalCardioStudies', 'HrMin') IS NULL
    ALTER TABLE dbo.HospitalCardioStudies ADD HrMin int NULL;
IF COL_LENGTH('dbo.HospitalCardioStudies', 'HrMax') IS NULL
    ALTER TABLE dbo.HospitalCardioStudies ADD HrMax int NULL;
IF COL_LENGTH('dbo.HospitalCardioStudies', 'VeBeats') IS NULL
    ALTER TABLE dbo.HospitalCardioStudies ADD VeBeats int NULL;
IF COL_LENGTH('dbo.HospitalCardioStudies', 'SveBeats') IS NULL
    ALTER TABLE dbo.HospitalCardioStudies ADD SveBeats int NULL;
IF COL_LENGTH('dbo.HospitalCardioStudies', 'LongestPauseMs') IS NULL
    ALTER TABLE dbo.HospitalCardioStudies ADD LongestPauseMs int NULL;
IF COL_LENGTH('dbo.HospitalCardioStudies', 'AfBurdenPct') IS NULL
    ALTER TABLE dbo.HospitalCardioStudies ADD AfBurdenPct int NULL;

IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalCardioStudies_Kind' AND definition NOT LIKE '%Holter%')
    ALTER TABLE dbo.HospitalCardioStudies DROP CONSTRAINT CK_HospitalCardioStudies_Kind;
-- 'Holter' is six letters: the kind column (nvarchar(5) since h218) is widened while its check is off
IF (SELECT max_length FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalCardioStudies') AND name = 'Kind') < 20
    ALTER TABLE dbo.HospitalCardioStudies ALTER COLUMN Kind nvarchar(10) NOT NULL;
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalCardioStudies_Kind')
    ALTER TABLE dbo.HospitalCardioStudies WITH CHECK ADD CONSTRAINT CK_HospitalCardioStudies_Kind CHECK (Kind IN ('ECG', 'Echo', 'Holter'));

-- the range check names the new columns, so it is compiled in a batch of its own, after they exist
COMMIT TRANSACTION;
GO
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalCardioStudies_Holter')
    ALTER TABLE dbo.HospitalCardioStudies WITH CHECK ADD CONSTRAINT CK_HospitalCardioStudies_Holter CHECK (
        (HolterHours IS NULL OR HolterHours BETWEEN 1 AND 336)
        AND (BeatsTotal IS NULL OR BeatsTotal BETWEEN 1000 AND 5000000)
        AND (HrMin IS NULL OR HrMin BETWEEN 15 AND 250)
        AND (HrMax IS NULL OR HrMax BETWEEN 30 AND 300)
        AND (VeBeats IS NULL OR VeBeats BETWEEN 0 AND 1000000)
        AND (SveBeats IS NULL OR SveBeats BETWEEN 0 AND 1000000)
        AND (LongestPauseMs IS NULL OR LongestPauseMs BETWEEN 0 AND 60000)
        AND (AfBurdenPct IS NULL OR AfBurdenPct BETWEEN 0 AND 100));

-- read back: the kind column nvarchar(10) and its check of three kinds, the eight columns, five checks on the table
IF (SELECT max_length FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalCardioStudies') AND name = 'Kind') <> 20
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalCardioStudies_Kind' AND is_not_trusted = 0
               AND definition LIKE '%ECG%' AND definition LIKE '%Echo%' AND definition LIKE '%Holter%')
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalCardioStudies_Holter' AND is_not_trusted = 0)
   OR (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalCardioStudies')
       AND name IN ('HolterHours', 'BeatsTotal', 'HrMin', 'HrMax', 'VeBeats', 'SveBeats', 'LongestPauseMs', 'AfBurdenPct') AND system_type_id = 56 AND is_nullable = 1) <> 8
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalCardioStudies')) <> 5
    THROW 53391, 'hospital_holter.sql did not read back as written.', 1;

COMMIT TRANSACTION;
