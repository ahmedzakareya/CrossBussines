-- ==========================================================================================
-- Hospital SQL-207 - two outside lists the hospital reads beside its own (owner 2026-12-30).
--   HospitalIcd10References       the full ICD-10-CM list (US, public domain), the same for every company. A code a doctor
--                                 picks from it joins HospitalDiagnosisCodes; the hospital's own codes do not change.
--   HospitalDrugPairReferences    drug pairs of DDInter, per company. Its licence (CC BY-NC-SA 4.0) forbids commercial use, so
--                                 the rows name their source and are removed together from the drug safety screen, or by
--                                 DELETE dbo.HospitalDrugPairReferences WHERE Source = N'DDInter (CC BY-NC-SA 4.0)'
--
-- Idempotent. No data written: the application loads each list on the word of whoever manages the hospital's setup.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalDiagnosisCodes','U') IS NULL OR OBJECT_ID('dbo.HospitalDrugInteractions','U') IS NULL
    THROW 53992, 'Run the hospital diagnosis codes and drug safety slices first.', 1;

IF OBJECT_ID('dbo.HospitalIcd10References','U') IS NULL
    CREATE TABLE dbo.HospitalIcd10References (
        Code                nvarchar(20)   NOT NULL CONSTRAINT PK_HospitalIcd10References PRIMARY KEY,
        NameEn              nvarchar(300)  NOT NULL
    );

IF OBJECT_ID('dbo.HospitalDrugPairReferences','U') IS NULL
    CREATE TABLE dbo.HospitalDrugPairReferences (
        CompanyId           int            NOT NULL,
        DrugA               nvarchar(100)  NOT NULL,
        DrugB               nvarchar(100)  NOT NULL,
        Severity            nvarchar(10)   NOT NULL,
        Source              nvarchar(60)   NOT NULL,
        LoadedAt            datetime2      NOT NULL,
        CONSTRAINT PK_HospitalDrugPairReferences PRIMARY KEY (CompanyId, DrugA, DrugB),
        CONSTRAINT CK_HospitalDrugPairReferences_Severity CHECK (Severity IN ('Major','Moderate')),
        CONSTRAINT CK_HospitalDrugPairReferences_Source CHECK (LEN(Source) > 0)
    );
COMMIT TRANSACTION;
GO
-- read-back
IF OBJECT_ID('dbo.HospitalIcd10References','U') IS NULL OR OBJECT_ID('dbo.HospitalDrugPairReferences','U') IS NULL
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE is_not_trusted = 0 AND parent_object_id = OBJECT_ID('dbo.HospitalDrugPairReferences')) <> 2
    THROW 53993, 'SQL-207 did not land: a table or a check is missing.', 1;
