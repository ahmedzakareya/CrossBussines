-- ==========================================================================================
-- Hospital SQL-160 - an earlier study is brought from the hospital's image archive (p103, step B of p102; the owner's
-- second review: device linking). The imaging order already lists what the archive holds for the patient (p102, C-FIND
-- by record number). Now one of those studies can be asked for: a hosted worker sends the archive a DICOM C-MOVE, the
-- archive sends the pictures to the hospital's DICOM store port (SQL-146), and each picture whose study is being
-- brought, and whose patient is that study's patient, is filed as an EARLIER study. A study belongs to the patient, once
-- (a picture's SOP Instance UID is unique in the company), and shows on every imaging order of that patient. Earlier
-- pictures never reach the patient portal, the dental chart or a remote consultation: every reader takes only the
-- order's own pictures (PriorStudyId IS NULL).
--
--   HospitalRadPriorStudies  NEW: one row per study asked for - the patient, the order it was asked from, what the
--                            archive said of it, and how the bringing went (Requested, Retrieving, Done, Failed; the
--                            count expected, received and failed; the reason)
--                            UX (CompanyId, StudyUid): a study UID is the study's, whoever's file it ends in (a patient
--                            merge moves PatientId without a clash); UQ (CompanyId, ID) for the pictures' key
--   HospitalRadImages        + PriorStudyId int NULL, FK (CompanyId, PriorStudyId) -> HospitalRadPriorStudies (CompanyId, ID)
--   HospitalPacsSettings     + PriorRepeatDays int NULL (1-365; NULL = 30): the repeat window of p102, now the
--                            hospital's own setting instead of a configuration key
--
-- Blast radius: the retrieve worker reads this table once a cycle (every 10 s) for every company (IX (CompanyId,
-- Status)); it writes only rows of this table. No existing row is changed: every picture keeps PriorStudyId NULL and
-- every hospital keeps the 30-day window. EF reads all three columns sets: HARD - the code needs this slice first.
--
-- NOTE: HospitalRadImages has a filtered index (SQL-146): writes need SET QUOTED_IDENTIFIER ON (EF sets it; sqlcmd -I).
-- Idempotent. Needs hospital_h199_pacs.sql (H199) and hospital_dicom_store.sql (SQL-146) first.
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

IF OBJECT_ID('dbo.HospitalPatients','U') IS NULL OR OBJECT_ID('dbo.HospitalRadOrders','U') IS NULL
   OR OBJECT_ID('dbo.HospitalRadImages','U') IS NULL OR COL_LENGTH('dbo.HospitalRadImages','DicomSopInstanceUid') IS NULL
   OR OBJECT_ID('dbo.HospitalPacsSettings','U') IS NULL
    THROW 53590, 'Run hospital_h199_pacs.sql and hospital_dicom_store.sql (SQL-146) first.', 1;

IF OBJECT_ID('dbo.HospitalRadPriorStudies','U') IS NULL
BEGIN
    CREATE TABLE dbo.HospitalRadPriorStudies (
        ID                     int IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalRadPriorStudies PRIMARY KEY,
        CompanyId              int            NOT NULL,
        PatientId              int            NOT NULL,
        RadOrderId             int            NOT NULL,
        StudyUid               nvarchar(64)   NOT NULL,
        Accession              nvarchar(64)   NULL,
        StudyDate              date           NULL,
        Modalities             nvarchar(64)   NULL,
        Description            nvarchar(200)  NULL,
        Expected               int            NULL,
        Received               int            NOT NULL CONSTRAINT DF_HospitalRadPriorStudies_Received DEFAULT (0),
        FailedCount            int            NOT NULL CONSTRAINT DF_HospitalRadPriorStudies_FailedCount DEFAULT (0),
        Status                 nvarchar(16)   NOT NULL,
        Error                  nvarchar(200)  NULL,
        RequestedAt            datetime2      NOT NULL,
        RequestedByEmployeeId  int            NULL,
        StartedAt              datetime2      NULL,
        FinishedAt             datetime2      NULL,
        CONSTRAINT UQ_HospitalRadPriorStudies_Company_ID UNIQUE (CompanyId, ID),
        CONSTRAINT CK_HospitalRadPriorStudies_Status CHECK (Status IN (N'Requested', N'Retrieving', N'Done', N'Failed')),
        CONSTRAINT CK_HospitalRadPriorStudies_Counts CHECK (Received >= 0 AND FailedCount >= 0 AND (Expected IS NULL OR Expected >= 0)),
        CONSTRAINT FK_HospitalRadPriorStudies_Patient FOREIGN KEY (PatientId) REFERENCES dbo.HospitalPatients(ID),
        CONSTRAINT FK_HospitalRadPriorStudies_Order FOREIGN KEY (RadOrderId) REFERENCES dbo.HospitalRadOrders(ID)
    );
    CREATE UNIQUE INDEX UX_HospitalRadPriorStudies_Company_Study ON dbo.HospitalRadPriorStudies (CompanyId, StudyUid);
    CREATE INDEX IX_HospitalRadPriorStudies_CompanyId_Status ON dbo.HospitalRadPriorStudies (CompanyId, Status);
    CREATE INDEX IX_HospitalRadPriorStudies_CompanyId_PatientId ON dbo.HospitalRadPriorStudies (CompanyId, PatientId);
END

IF COL_LENGTH('dbo.HospitalRadImages','PriorStudyId') IS NULL
    ALTER TABLE dbo.HospitalRadImages ADD PriorStudyId int NULL;

-- the key and the index name the column added above, so they are compiled after it
IF OBJECT_ID('dbo.FK_HospitalRadImages_PriorStudy','F') IS NULL
    EXEC(N'ALTER TABLE dbo.HospitalRadImages WITH CHECK ADD CONSTRAINT FK_HospitalRadImages_PriorStudy FOREIGN KEY (CompanyId, PriorStudyId) REFERENCES dbo.HospitalRadPriorStudies (CompanyId, ID)');
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalRadImages') AND name = 'IX_HospitalRadImages_CompanyId_PriorStudyId')
    EXEC(N'CREATE INDEX IX_HospitalRadImages_CompanyId_PriorStudyId ON dbo.HospitalRadImages (CompanyId, PriorStudyId) WHERE PriorStudyId IS NOT NULL');

IF COL_LENGTH('dbo.HospitalPacsSettings','PriorRepeatDays') IS NULL
    ALTER TABLE dbo.HospitalPacsSettings ADD PriorRepeatDays int NULL;
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalPacsSettings_PriorRepeatDays')
    EXEC(N'ALTER TABLE dbo.HospitalPacsSettings WITH CHECK ADD CONSTRAINT CK_HospitalPacsSettings_PriorRepeatDays CHECK (PriorRepeatDays IS NULL OR PriorRepeatDays BETWEEN 1 AND 365)');

-- read back: the table and its keys, the trusted key from the pictures, the setting and its trusted check
IF OBJECT_ID('dbo.HospitalRadPriorStudies','U') IS NULL
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalRadPriorStudies') AND name = 'UX_HospitalRadPriorStudies_Company_Study' AND is_unique = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = 'UQ_HospitalRadPriorStudies_Company_ID' AND type = 'UQ')
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalRadPriorStudies_Status' AND is_not_trusted = 0
                  AND definition LIKE '%''Requested''%' AND definition LIKE '%''Retrieving''%' AND definition LIKE '%''Done''%' AND definition LIKE '%''Failed''%')
   OR NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalRadImages') AND name = 'PriorStudyId' AND is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalRadImages_PriorStudy' AND is_not_trusted = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalPacsSettings') AND name = 'PriorRepeatDays' AND is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalPacsSettings_PriorRepeatDays' AND is_not_trusted = 0)
    THROW 53591, 'hospital_rad_prior_retrieve.sql did not read back as written.', 1;

COMMIT TRANSACTION;
