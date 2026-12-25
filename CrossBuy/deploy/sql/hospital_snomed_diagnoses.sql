-- ==========================================================================================
-- Hospital SQL-163 - SNOMED CT next to ICD-10 for diagnoses and problems, structure only (sg51a, Primary 2026-12-25, item 3).
-- The hospital's ICD-10 catalogue gains a SNOMED CT concept id per code: that column is the hospital's own ICD-10 -> SNOMED CT
-- map, filled under ITS OWN SNOMED licence (this slice ships no SNOMED code). The three places a diagnosis is copied into keep
-- the concept as it was when chosen, as they keep the code's names (a later catalogue change never rewrites a record):
--
--   HospitalDiagnosisCodes.SnomedCode      varchar(18) NULL, CK_HospitalDiagnosisCodes_Snomed
--   HospitalEncounterDiagnoses.SnomedCode  varchar(18) NULL, CK_HospitalEncounterDiagnoses_Snomed
--   HospitalDischargeDiagnoses.SnomedCode  varchar(18) NULL, CK_HospitalDischargeDiagnoses_Snomed
--   HospitalProblems.SnomedCode            varchar(18) NULL, CK_HospitalProblems_Snomed (a free-text problem may carry its own)
--
-- The CHECK is SQL-159's rule exactly (digits only, 6 to 18, never starting with 0), so every SNOMED CT column of the hospital
-- holds the same shape; the Verhoeff check digit and the partition are checked by the application, under the field.
--
-- Idempotent: each column is added only when missing, with its check. No data written. The new columns are NULL on every
-- existing row, so the checks pass them (added with their column: trusted); the read-back THROWs if any column is missing,
-- of another length, or a check is missing, untrusted or disabled.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalDiagnosisCodes','U') IS NULL OR OBJECT_ID('dbo.HospitalEncounterDiagnoses','U') IS NULL
   OR OBJECT_ID('dbo.HospitalDischargeDiagnoses','U') IS NULL OR OBJECT_ID('dbo.HospitalProblems','U') IS NULL
    THROW 53595, 'Run hospital_h5_consultation.sql, hospital_discharge_codes.sql and hospital_h79_care_plans.sql first.', 1;

IF COL_LENGTH('dbo.HospitalDiagnosisCodes', 'SnomedCode') IS NULL
    ALTER TABLE dbo.HospitalDiagnosisCodes ADD SnomedCode varchar(18) NULL
        CONSTRAINT CK_HospitalDiagnosisCodes_Snomed CHECK (SnomedCode IS NULL OR (LEN(SnomedCode) BETWEEN 6 AND 18 AND SnomedCode NOT LIKE '%[^0-9]%' AND SnomedCode NOT LIKE '0%'));

IF COL_LENGTH('dbo.HospitalEncounterDiagnoses', 'SnomedCode') IS NULL
    ALTER TABLE dbo.HospitalEncounterDiagnoses ADD SnomedCode varchar(18) NULL
        CONSTRAINT CK_HospitalEncounterDiagnoses_Snomed CHECK (SnomedCode IS NULL OR (LEN(SnomedCode) BETWEEN 6 AND 18 AND SnomedCode NOT LIKE '%[^0-9]%' AND SnomedCode NOT LIKE '0%'));

IF COL_LENGTH('dbo.HospitalDischargeDiagnoses', 'SnomedCode') IS NULL
    ALTER TABLE dbo.HospitalDischargeDiagnoses ADD SnomedCode varchar(18) NULL
        CONSTRAINT CK_HospitalDischargeDiagnoses_Snomed CHECK (SnomedCode IS NULL OR (LEN(SnomedCode) BETWEEN 6 AND 18 AND SnomedCode NOT LIKE '%[^0-9]%' AND SnomedCode NOT LIKE '0%'));

IF COL_LENGTH('dbo.HospitalProblems', 'SnomedCode') IS NULL
    ALTER TABLE dbo.HospitalProblems ADD SnomedCode varchar(18) NULL
        CONSTRAINT CK_HospitalProblems_Snomed CHECK (SnomedCode IS NULL OR (LEN(SnomedCode) BETWEEN 6 AND 18 AND SnomedCode NOT LIKE '%[^0-9]%' AND SnomedCode NOT LIKE '0%'));

-- read back: the four columns at 18 bytes, the four checks trusted and enabled
IF COL_LENGTH('dbo.HospitalDiagnosisCodes', 'SnomedCode') <> 18 OR COL_LENGTH('dbo.HospitalEncounterDiagnoses', 'SnomedCode') <> 18
   OR COL_LENGTH('dbo.HospitalDischargeDiagnoses', 'SnomedCode') <> 18 OR COL_LENGTH('dbo.HospitalProblems', 'SnomedCode') <> 18
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE is_not_trusted = 0 AND is_disabled = 0 AND name IN
        ('CK_HospitalDiagnosisCodes_Snomed','CK_HospitalEncounterDiagnoses_Snomed','CK_HospitalDischargeDiagnoses_Snomed','CK_HospitalProblems_Snomed')) <> 4
    THROW 53596, 'hospital_snomed_diagnoses.sql did not read back as written.', 1;

COMMIT TRANSACTION;
