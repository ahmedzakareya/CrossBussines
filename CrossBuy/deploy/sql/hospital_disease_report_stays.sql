-- ==========================================================================================
-- Hospital SQL-153 - a notifiable disease first diagnosed at discharge (Primary 2026-12-25, after SQL-152): the
-- Ministry's sweep read only the clinics' signed visits, so a stay whose signed discharge summary carries a notifiable
-- code (SQL-152) opened no case. A case now comes from exactly one source:
--
--   HospitalDiseaseReports.EncounterId  now NULL: the visit the case was found on (as before)
--   HospitalDiseaseReports.AdmissionId  int NULL, FK HospitalAdmissions: the stay whose signed summary it was found on
--   CK_HospitalDiseaseReports_Source    exactly one of the two is set
--   one case per visit and disease, one per stay and disease: two filtered unique indexes
--
-- The old unique index (CompanyId, EncounterId, DiseaseId) is rebuilt filtered under the same name. Every existing
-- row is a visit's case, so it keeps EncounterId and has no AdmissionId; the guards below refuse LOUDLY (THROW, with
-- the count) a row without a visit or a duplicate case, and the CHECK and the FKs are added WITH CHECK, so a row that
-- does not fit stops the slice rather than slipping through. No data written, no backfill (a stay signed inside the
-- sweep window is found by the next sweep). No trigger, so no HasTrigger. The filtered indexes make every write to
-- the table need QUOTED_IDENTIFIER ON (EF sets it; no raw writer exists). HARD: EF maps AdmissionId, so the register
-- and the case paper fail without it. Needs hospital_h209_notifiable_diseases.sql and SQL-152 first. Idempotent.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalDiseaseReports','U') IS NULL OR OBJECT_ID('dbo.HospitalAdmissions','U') IS NULL
   OR OBJECT_ID('dbo.HospitalDischargeDiagnoses','U') IS NULL
    THROW 53530, 'Run hospital_h209_notifiable_diseases.sql and hospital_discharge_codes.sql (SQL-152) first.', 1;

DECLARE @rows int = (SELECT COUNT(*) FROM dbo.HospitalDiseaseReports);
DECLARE @msg nvarchar(400), @n int;

IF COL_LENGTH('dbo.HospitalDiseaseReports','AdmissionId') IS NULL
BEGIN
    -- every case so far is a visit's: refuse loudly what does not fit, before anything changes
    SELECT @n = COUNT(*) FROM dbo.HospitalDiseaseReports WHERE EncounterId IS NULL;
    IF @n > 0
    BEGIN
        SET @msg = CONCAT('HospitalDiseaseReports: ', @n, ' row(s) without a visit. Nothing changed.');
        THROW 53531, @msg, 1;
    END;
    SELECT @n = COUNT(*) FROM (SELECT CompanyId FROM dbo.HospitalDiseaseReports GROUP BY CompanyId, EncounterId, DiseaseId HAVING COUNT(*) > 1) d;
    IF @n > 0
    BEGIN
        SET @msg = CONCAT('HospitalDiseaseReports: ', @n, ' visit/disease pair(s) with more than one case. Nothing changed.');
        THROW 53532, @msg, 1;
    END;

    IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalDiseaseReports') AND name = 'IX_HospitalDiseaseReports_CompanyId_EncounterId_DiseaseId')
        DROP INDEX IX_HospitalDiseaseReports_CompanyId_EncounterId_DiseaseId ON dbo.HospitalDiseaseReports;
    IF OBJECT_ID('dbo.FK_HospitalDiseaseReports_Encounter','F') IS NOT NULL
        ALTER TABLE dbo.HospitalDiseaseReports DROP CONSTRAINT FK_HospitalDiseaseReports_Encounter;
    ALTER TABLE dbo.HospitalDiseaseReports ALTER COLUMN EncounterId int NULL;
    ALTER TABLE dbo.HospitalDiseaseReports WITH CHECK ADD CONSTRAINT FK_HospitalDiseaseReports_Encounter FOREIGN KEY (EncounterId) REFERENCES dbo.HospitalEncounters (ID);
    ALTER TABLE dbo.HospitalDiseaseReports ADD AdmissionId int NULL;
END;

-- the new column is referenced only from here on (a separate compile, so a first run binds it)
IF OBJECT_ID('dbo.FK_HospitalDiseaseReports_Admission','F') IS NULL
    EXEC(N'ALTER TABLE dbo.HospitalDiseaseReports WITH CHECK ADD CONSTRAINT FK_HospitalDiseaseReports_Admission FOREIGN KEY (AdmissionId) REFERENCES dbo.HospitalAdmissions (ID);');
IF OBJECT_ID('dbo.CK_HospitalDiseaseReports_Source','C') IS NULL
    EXEC(N'ALTER TABLE dbo.HospitalDiseaseReports WITH CHECK ADD CONSTRAINT CK_HospitalDiseaseReports_Source CHECK ((EncounterId IS NOT NULL AND AdmissionId IS NULL) OR (EncounterId IS NULL AND AdmissionId IS NOT NULL));');
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalDiseaseReports') AND name = 'IX_HospitalDiseaseReports_CompanyId_EncounterId_DiseaseId')
    EXEC(N'CREATE UNIQUE INDEX IX_HospitalDiseaseReports_CompanyId_EncounterId_DiseaseId ON dbo.HospitalDiseaseReports (CompanyId, EncounterId, DiseaseId) WHERE EncounterId IS NOT NULL;');
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalDiseaseReports') AND name = 'IX_HospitalDiseaseReports_CompanyId_AdmissionId_DiseaseId')
    EXEC(N'CREATE UNIQUE INDEX IX_HospitalDiseaseReports_CompanyId_AdmissionId_DiseaseId ON dbo.HospitalDiseaseReports (CompanyId, AdmissionId, DiseaseId) WHERE AdmissionId IS NOT NULL;');

-- read back: what the code relies on is there, trusted and unique, and no row was lost
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalDiseaseReports') AND name = 'EncounterId' AND is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalDiseaseReports') AND name = 'AdmissionId' AND is_nullable = 1 AND system_type_id = 56)
   OR (SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID('dbo.HospitalDiseaseReports')
         AND name IN ('FK_HospitalDiseaseReports_Encounter','FK_HospitalDiseaseReports_Admission') AND is_disabled = 0 AND is_not_trusted = 0) <> 2
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalDiseaseReports')
         AND name = 'CK_HospitalDiseaseReports_Source' AND is_disabled = 0 AND is_not_trusted = 0)
   OR (SELECT COUNT(*) FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalDiseaseReports') AND is_unique = 1 AND has_filter = 1
         AND name IN ('IX_HospitalDiseaseReports_CompanyId_EncounterId_DiseaseId','IX_HospitalDiseaseReports_CompanyId_AdmissionId_DiseaseId')) <> 2
   OR (SELECT COUNT(*) FROM dbo.HospitalDiseaseReports) <> @rows
    THROW 53533, 'HospitalDiseaseReports: the visit/stay source columns, keys, check or unique indexes are not as SQL-153 makes them.', 1;

COMMIT TRANSACTION;
