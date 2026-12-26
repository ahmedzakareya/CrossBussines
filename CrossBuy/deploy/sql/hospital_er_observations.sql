-- ==========================================================================================
-- Hospital SQL-174 - sg91: observation sets for an emergency visit (case seven, step e).
--
-- An emergency visit kept ONE set of vital signs, on the visit row; a re-triage overwrote it, and the early-warning
-- scores (NEWS2, PEWS, MEOWS) were kept for admissions only. A set now belongs to an admission OR to an emergency visit:
--
--   HospitalObservations   AdmissionId  int NOT NULL -> int NULL   (a ward set keeps its admission, as today)
--                          + ErVisitId  int NULL                   (an emergency visit's set; FK to HospitalErVisits)
--                          CK_HospitalObservations_Owner: exactly one of AdmissionId and ErVisitId
--                          IX (CompanyId, ErVisitId, TakenAt)
--
-- Changing AdmissionId's nullability needs its foreign key and its index dropped and created again, unchanged
-- (FK_HospitalObservations_Admission -> HospitalAdmissions(ID), IX_..._CompanyId_AdmissionId_TakenAt). Every existing
-- row has an AdmissionId, so the check holds on them (WITH CHECK, a trusted constraint).
--
-- Blast radius: one existing table: one column made nullable, one nullable column added, one key, one check, one index.
-- No data written. Idempotent. Needs H71 (hospital_h71_observations.sql) and the emergency department
-- (HospitalErVisits) first. No trigger on the table. Guard error 53691; read-back error 53692.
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

IF OBJECT_ID('dbo.HospitalObservations','U') IS NULL OR OBJECT_ID('dbo.HospitalErVisits','U') IS NULL OR OBJECT_ID('dbo.HospitalAdmissions','U') IS NULL
    THROW 53691, 'Run hospital_h71_observations.sql and the emergency department slice first.', 1;

-- 1. AdmissionId may be null (an emergency set has no admission): its key and index step aside and come back unchanged
IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalObservations') AND name = 'AdmissionId' AND is_nullable = 0)
BEGIN
    IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalObservations_Admission')
        ALTER TABLE dbo.HospitalObservations DROP CONSTRAINT FK_HospitalObservations_Admission;
    IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalObservations') AND name = 'IX_HospitalObservations_CompanyId_AdmissionId_TakenAt')
        DROP INDEX IX_HospitalObservations_CompanyId_AdmissionId_TakenAt ON dbo.HospitalObservations;
    ALTER TABLE dbo.HospitalObservations ALTER COLUMN AdmissionId int NULL;
END
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalObservations_Admission')
    ALTER TABLE dbo.HospitalObservations WITH CHECK ADD CONSTRAINT FK_HospitalObservations_Admission FOREIGN KEY (AdmissionId) REFERENCES dbo.HospitalAdmissions(ID);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalObservations') AND name = 'IX_HospitalObservations_CompanyId_AdmissionId_TakenAt')
    CREATE INDEX IX_HospitalObservations_CompanyId_AdmissionId_TakenAt ON dbo.HospitalObservations (CompanyId, AdmissionId, TakenAt);

-- 2. the emergency visit a set belongs to
IF COL_LENGTH('dbo.HospitalObservations','ErVisitId') IS NULL ALTER TABLE dbo.HospitalObservations ADD ErVisitId int NULL;

-- the statements below name the column added above, so they are compiled after it
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalObservations_ErVisit')
    EXEC sp_executesql N'ALTER TABLE dbo.HospitalObservations WITH CHECK ADD CONSTRAINT FK_HospitalObservations_ErVisit FOREIGN KEY (ErVisitId) REFERENCES dbo.HospitalErVisits(ID)';
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalObservations_Owner')
    EXEC sp_executesql N'ALTER TABLE dbo.HospitalObservations WITH CHECK ADD CONSTRAINT CK_HospitalObservations_Owner CHECK ((AdmissionId IS NULL AND ErVisitId IS NOT NULL) OR (AdmissionId IS NOT NULL AND ErVisitId IS NULL))';
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalObservations') AND name = 'IX_HospitalObservations_CompanyId_ErVisitId_TakenAt')
    EXEC sp_executesql N'CREATE INDEX IX_HospitalObservations_CompanyId_ErVisitId_TakenAt ON dbo.HospitalObservations (CompanyId, ErVisitId, TakenAt)';

-- read back: what was written is what is there
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalObservations') AND name = 'AdmissionId' AND is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalObservations') AND c.name = 'ErVisitId' AND t.name = 'int' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalObservations_Admission' AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalObservations_ErVisit' AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalObservations_Owner' AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalObservations') AND name = 'IX_HospitalObservations_CompanyId_AdmissionId_TakenAt')
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalObservations') AND name = 'IX_HospitalObservations_CompanyId_ErVisitId_TakenAt')
   OR EXISTS (SELECT 1 FROM sys.triggers WHERE parent_id = OBJECT_ID('dbo.HospitalObservations'))
    THROW 53692, 'hospital_er_observations.sql did not read back as written.', 1;

COMMIT TRANSACTION;
