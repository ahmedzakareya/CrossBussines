-- ==========================================================================================
-- Hospital SQL-152 - coded discharge diagnoses (Primary 2026-12-25, the hospital review's coding gap): a stay's final
-- diagnosis was free text only, so an inpatient claim went out with {"text": ...} and no ICD code, the DRG coder typed
-- the principal code by hand, and the clinical registers counted only the clinics' coded visits. The discharge summary
-- now carries its diagnoses coded from the hospital's own catalogue (HospitalDiagnosisCodes, the list the visit uses):
--
--   HospitalDischargeDiagnoses  one row per code on a summary: the principal first (at most one, a filtered unique
--                               index), then the secondary codes in order; the code's names as they were when chosen
--   HospitalBillingSettings.DischargeNeedsCode  bit NOT NULL, default 0: a summary is signed only with a principal
--                               code (off: signing needs the written final diagnosis, as before)
--
-- A signed summary's codes are final: the service refuses any change once the summary is signed, as it does for the
-- summary itself (no trigger, so no HasTrigger). No data written: summaries signed before keep their text and have no
-- codes. HARD: EF maps the table and the setting, so the discharge screen, the billing settings and every claim read
-- fail without them. The filtered index makes every write to the table need QUOTED_IDENTIFIER ON (EF sets it; no raw
-- writer exists). Needs hospital_h55_discharge_summary.sql and the billing settings (SQL-143) first. Idempotent.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalDischargeSummaries','U') IS NULL OR OBJECT_ID('dbo.HospitalAdmissions','U') IS NULL
   OR COL_LENGTH('dbo.HospitalBillingSettings','NoCashAboveLimit') IS NULL
    THROW 53480, 'Run hospital_h55_discharge_summary.sql and hospital_cash_ban_and_interaction_approval.sql (SQL-143) first.', 1;

IF OBJECT_ID('dbo.HospitalDischargeDiagnoses','U') IS NULL
BEGIN
    CREATE TABLE dbo.HospitalDischargeDiagnoses (
        [ID]          int IDENTITY(1,1) NOT NULL,
        [CompanyId]   int            NOT NULL,
        [SummaryId]   int            NOT NULL,
        [AdmissionId] int            NOT NULL,
        [Code]        nvarchar(20)   NOT NULL,
        [Name]        nvarchar(300)  NOT NULL,
        [NameEn]      nvarchar(300)  NOT NULL,
        [IsPrincipal] bit            NOT NULL,
        [SortOrder]   int            NOT NULL,
        CONSTRAINT PK_HospitalDischargeDiagnoses PRIMARY KEY (ID),
        CONSTRAINT FK_HospitalDischargeDiagnoses_Summary FOREIGN KEY (SummaryId) REFERENCES dbo.HospitalDischargeSummaries (ID),
        CONSTRAINT FK_HospitalDischargeDiagnoses_Admission FOREIGN KEY (AdmissionId) REFERENCES dbo.HospitalAdmissions (ID),
        CONSTRAINT CK_HospitalDischargeDiagnoses_Code CHECK (LEN(Code) > 0 AND SortOrder >= 0)
    );
    CREATE UNIQUE INDEX UX_HospitalDischargeDiagnoses_Summary_Code ON dbo.HospitalDischargeDiagnoses (SummaryId, Code);
    CREATE UNIQUE INDEX UX_HospitalDischargeDiagnoses_Summary_Principal ON dbo.HospitalDischargeDiagnoses (SummaryId) WHERE IsPrincipal = 1;
    CREATE INDEX IX_HospitalDischargeDiagnoses_Company_Admission ON dbo.HospitalDischargeDiagnoses (CompanyId, AdmissionId);
END

IF COL_LENGTH('dbo.HospitalBillingSettings','DischargeNeedsCode') IS NULL
    ALTER TABLE dbo.HospitalBillingSettings ADD DischargeNeedsCode bit NOT NULL
        CONSTRAINT DF_HospitalBillingSettings_DischargeNeedsCode DEFAULT (0);

-- read back: the nine columns, both keys trusted, the check trusted, the two unique indexes, the setting and its default
IF (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalDischargeDiagnoses')) <> 9
   OR NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalDischargeDiagnoses') AND name = 'Code' AND max_length = 40 AND is_nullable = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalDischargeDiagnoses') AND name = 'IsPrincipal' AND TYPE_NAME(user_type_id) = 'bit' AND is_nullable = 0)
   OR (SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID('dbo.HospitalDischargeDiagnoses') AND is_not_trusted = 0 AND is_disabled = 0
       AND name IN ('FK_HospitalDischargeDiagnoses_Summary','FK_HospitalDischargeDiagnoses_Admission')) <> 2
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalDischargeDiagnoses_Code' AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalDischargeDiagnoses') AND name = 'UX_HospitalDischargeDiagnoses_Summary_Code' AND is_unique = 1 AND has_filter = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalDischargeDiagnoses') AND name = 'UX_HospitalDischargeDiagnoses_Summary_Principal' AND is_unique = 1 AND has_filter = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalBillingSettings') AND name = 'DischargeNeedsCode' AND TYPE_NAME(user_type_id) = 'bit' AND is_nullable = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.default_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalBillingSettings') AND name = 'DF_HospitalBillingSettings_DischargeNeedsCode' AND definition = '((0))')
    THROW 53481, 'hospital_discharge_codes.sql did not read back as written.', 1;

COMMIT TRANSACTION;
