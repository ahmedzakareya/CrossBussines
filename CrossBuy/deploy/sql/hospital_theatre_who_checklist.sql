-- ==========================================================================================
-- Hospital SQL-128 - the WHO Surgical Safety Checklist in full (assessment report, Phase B). Where the company turns
-- it on, the theatre checklist has the WHO's three steps - sign in before induction, time out before the skin
-- incision, sign out before the patient leaves the theatre - instead of the short list of six.
--
--   HospitalSurgeryChecks     the allowed items widened from 6 to the WHO list (20 rows: consent ticked on its own)
--   HospitalTheatreSettings   + FullWhoChecklist (off by default: every company keeps the short list)
--   HospitalSurgeries         + IncisionAt, IncisionByEmployeeId (the skin incision, recorded after the time out)
--
-- One check constraint widened (every existing value stays allowed) and three columns. No data written. Idempotent.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalSurgeries','U') IS NULL OR OBJECT_ID('dbo.HospitalSurgeryChecks','U') IS NULL OR OBJECT_ID('dbo.HospitalTheatreSettings','U') IS NULL
    THROW 52730, 'Run the theatre slices first (hospital_h29_theatre.sql, hospital_h37_theatre_kits.sql).', 1;

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalSurgeryChecks')
                  AND name = 'CK_HospitalSurgeryChecks_Item' AND definition LIKE '%RecoveryReview%')
BEGIN
    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalSurgeryChecks') AND name = 'CK_HospitalSurgeryChecks_Item')
        ALTER TABLE dbo.HospitalSurgeryChecks DROP CONSTRAINT CK_HospitalSurgeryChecks_Item;
    ALTER TABLE dbo.HospitalSurgeryChecks WITH CHECK ADD CONSTRAINT CK_HospitalSurgeryChecks_Item CHECK (Item IN (
        N'Identity', N'Consent', N'Anaesthesia', N'Allergies', N'Count', N'Specimens',
        N'SiteMarked', N'Oximeter', N'Airway', N'BloodLoss',
        N'TeamIntroduced', N'TeamConfirms', N'SurgeonReview', N'AnaesReview', N'NursingReview', N'Antibiotic', N'Imaging',
        N'ProcedureNamed', N'EquipmentIssues', N'RecoveryReview'));
END

IF COL_LENGTH('dbo.HospitalTheatreSettings', 'FullWhoChecklist') IS NULL
    ALTER TABLE dbo.HospitalTheatreSettings ADD FullWhoChecklist bit NOT NULL CONSTRAINT DF_HospitalTheatreSettings_FullWhoChecklist DEFAULT 0;
IF COL_LENGTH('dbo.HospitalSurgeries', 'IncisionAt') IS NULL
    ALTER TABLE dbo.HospitalSurgeries ADD IncisionAt datetime2 NULL;
IF COL_LENGTH('dbo.HospitalSurgeries', 'IncisionByEmployeeId') IS NULL
    ALTER TABLE dbo.HospitalSurgeries ADD IncisionByEmployeeId int NULL;

-- read back: the widened check (trusted) and the three columns as written
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalSurgeryChecks') AND name = 'CK_HospitalSurgeryChecks_Item'
                  AND is_not_trusted = 0 AND definition LIKE '%RecoveryReview%' AND definition LIKE '%Specimens%')
   OR NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalTheatreSettings') AND name = 'FullWhoChecklist' AND is_nullable = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalSurgeries') AND name = 'IncisionAt' AND is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalSurgeries') AND name = 'IncisionByEmployeeId' AND is_nullable = 1)
    THROW 52731, 'hospital_theatre_who_checklist.sql did not read back as written.', 1;

COMMIT TRANSACTION;
