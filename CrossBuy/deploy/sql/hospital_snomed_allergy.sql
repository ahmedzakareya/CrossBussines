-- ==========================================================================================
-- Hospital SQL-159 - SNOMED CT for allergies, structure only (sg44, Primary 2026-12-25): a recorded allergy and a drug
-- record may each carry a SNOMED CT code, and a hospital keeps two lists of its own, filled under ITS OWN SNOMED licence.
-- This slice ships no SNOMED term, code or map: every row is entered by the hospital (rows marked IsTest are test rows).
--
--   HospitalPatientAllergies.SnomedCode    varchar(18) NULL, CK_HospitalPatientAllergies_Snomed
--   HospitalDrugs.SnomedSubstance          varchar(18) NULL, CK_HospitalDrugs_SnomedSubstance
--   HospitalSnomedAllergenCodes            the hospital's allergen list item (AllergenCode, e.g. DRUG-PEN) -> its SNOMED code,
--                                          one per company and item (UX_HospitalSnomedAllergenCodes_Item)
--   HospitalSnomedAllergenMembers          "this substance falls under that allergen" (penicillin -> amoxicillin), one row per
--                                          company and pair (UX_HospitalSnomedAllergenMembers_Pair); a code never falls under itself
--
-- A code is digits only, 6 to 18 of them, never starting with 0 (the CHECKs); its Verhoeff check digit is checked by the
-- application, which refuses a bad one under its field. Per company, like HospitalConcepts: each hospital's licence and edition
-- differ. Neither new table carries PatientId; SnomedCode sits on HospitalPatientAllergies, which a patient merge already moves.
-- A coded match only ADDS an allergy warning to the words match, never removes one.
--
-- Idempotent: each column, table, check and index is added only when missing. No data written. The new columns are NULL on
-- every existing row, so the checks pass them (proven: the checks are added with their column, trusted); the read-back THROWs
-- if any column, table, check or unique index is missing or a check is untrusted.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalPatientAllergies','U') IS NULL OR OBJECT_ID('dbo.HospitalDrugs','U') IS NULL
    THROW 53586, 'Run hospital_h270_patient_allergies.sql and hospital_h133_drug_master.sql first.', 1;

IF COL_LENGTH('dbo.HospitalPatientAllergies', 'SnomedCode') IS NULL
    ALTER TABLE dbo.HospitalPatientAllergies ADD SnomedCode varchar(18) NULL
        CONSTRAINT CK_HospitalPatientAllergies_Snomed CHECK (SnomedCode IS NULL OR (LEN(SnomedCode) BETWEEN 6 AND 18 AND SnomedCode NOT LIKE '%[^0-9]%' AND SnomedCode NOT LIKE '0%'));

IF COL_LENGTH('dbo.HospitalDrugs', 'SnomedSubstance') IS NULL
    ALTER TABLE dbo.HospitalDrugs ADD SnomedSubstance varchar(18) NULL
        CONSTRAINT CK_HospitalDrugs_SnomedSubstance CHECK (SnomedSubstance IS NULL OR (LEN(SnomedSubstance) BETWEEN 6 AND 18 AND SnomedSubstance NOT LIKE '%[^0-9]%' AND SnomedSubstance NOT LIKE '0%'));

IF OBJECT_ID('dbo.HospitalSnomedAllergenCodes','U') IS NULL
BEGIN
    CREATE TABLE dbo.HospitalSnomedAllergenCodes (
        ID int IDENTITY(1,1) NOT NULL,
        CompanyId int NOT NULL,
        AllergenCode nvarchar(20) NOT NULL,
        SnomedCode varchar(18) NOT NULL,
        IsTest bit NOT NULL CONSTRAINT DF_HospitalSnomedAllergenCodes_IsTest DEFAULT (0),
        UpdatedAt datetime2 NOT NULL,
        UpdatedByEmployeeId int NULL,
        CONSTRAINT PK_HospitalSnomedAllergenCodes PRIMARY KEY (ID),
        CONSTRAINT CK_HospitalSnomedAllergenCodes_Snomed CHECK (LEN(SnomedCode) BETWEEN 6 AND 18 AND SnomedCode NOT LIKE '%[^0-9]%' AND SnomedCode NOT LIKE '0%')
    );
    CREATE UNIQUE INDEX UX_HospitalSnomedAllergenCodes_Item ON dbo.HospitalSnomedAllergenCodes (CompanyId, AllergenCode);
END;

IF OBJECT_ID('dbo.HospitalSnomedAllergenMembers','U') IS NULL
BEGIN
    CREATE TABLE dbo.HospitalSnomedAllergenMembers (
        ID int IDENTITY(1,1) NOT NULL,
        CompanyId int NOT NULL,
        AllergenCode varchar(18) NOT NULL,
        MemberCode varchar(18) NOT NULL,
        Term nvarchar(200) NULL,
        IsTest bit NOT NULL CONSTRAINT DF_HospitalSnomedAllergenMembers_IsTest DEFAULT (0),
        UpdatedAt datetime2 NOT NULL,
        UpdatedByEmployeeId int NULL,
        CONSTRAINT PK_HospitalSnomedAllergenMembers PRIMARY KEY (ID),
        CONSTRAINT CK_HospitalSnomedAllergenMembers_Codes CHECK (LEN(AllergenCode) BETWEEN 6 AND 18 AND AllergenCode NOT LIKE '%[^0-9]%' AND AllergenCode NOT LIKE '0%'
            AND LEN(MemberCode) BETWEEN 6 AND 18 AND MemberCode NOT LIKE '%[^0-9]%' AND MemberCode NOT LIKE '0%' AND AllergenCode <> MemberCode)
    );
    CREATE UNIQUE INDEX UX_HospitalSnomedAllergenMembers_Pair ON dbo.HospitalSnomedAllergenMembers (CompanyId, AllergenCode, MemberCode);
    CREATE INDEX IX_HospitalSnomedAllergenMembers_Member ON dbo.HospitalSnomedAllergenMembers (CompanyId, MemberCode);
END;

-- read back: both columns, both tables with their column counts, all four checks trusted and enabled, both unique indexes
IF COL_LENGTH('dbo.HospitalPatientAllergies', 'SnomedCode') <> 18 OR COL_LENGTH('dbo.HospitalDrugs', 'SnomedSubstance') <> 18
   OR (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalSnomedAllergenCodes')) <> 7
   OR (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalSnomedAllergenMembers')) <> 8
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE is_not_trusted = 0 AND is_disabled = 0 AND name IN
        ('CK_HospitalPatientAllergies_Snomed','CK_HospitalDrugs_SnomedSubstance','CK_HospitalSnomedAllergenCodes_Snomed','CK_HospitalSnomedAllergenMembers_Codes')) <> 4
   OR (SELECT COUNT(*) FROM sys.indexes WHERE is_unique = 1 AND name IN ('UX_HospitalSnomedAllergenCodes_Item','UX_HospitalSnomedAllergenMembers_Pair')) <> 2
    THROW 53587, 'hospital_snomed_allergy.sql did not read back as written.', 1;

COMMIT TRANSACTION;
