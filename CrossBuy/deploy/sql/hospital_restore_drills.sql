-- ==========================================================================================
-- Hospital SQL-190 - the restore-drill log (sg108, Primary 2026-12-27, the second review's downtime row): a downtime
-- plan is proven only when a backup has actually been restored. HIMSS EMRAM stage 6 asks for the downtime summary
-- (H224, already built) AND a record that restores are tested.
--
--   HospitalRestoreDrills          one row per drill: when, the backup's own time, minutes to restore, minutes of work
--                                  a real failure would have lost, the outcome (a code), a note, and DocumentId: the
--                                  evidence on the File Manager (FK PlatformDocuments; NULL only between the row's save
--                                  and its upload). Written once.
--   HospitalRestoreDrillSettings   one row per company: the days allowed between drills. No row = the default (90).
--
-- The evidence is a File Manager document on the drill (entity HospitalRestoreDrill); the file itself never sits here.
-- Idempotent. No data written. No earlier table changes.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalWards','U') IS NULL OR OBJECT_ID('dbo.PlatformDocuments','U') IS NULL
    THROW 53880, 'Run the hospital and document platform slices first: HospitalWards or PlatformDocuments is missing.', 1;

IF OBJECT_ID('dbo.HospitalRestoreDrills','U') IS NULL
    CREATE TABLE dbo.HospitalRestoreDrills (
        ID                   int IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalRestoreDrills PRIMARY KEY,
        CompanyId            int NOT NULL,
        DrilledAt            datetime2 NOT NULL,
        BackupTakenAt        datetime2 NOT NULL,
        RestoreMinutes       int NOT NULL,
        DataLossMinutes      int NOT NULL,
        Outcome              nvarchar(10) NOT NULL,
        Note                 nvarchar(1000) NULL,
        DocumentId           bigint NULL,
        CreatedAt            datetime2 NOT NULL,
        CreatedByEmployeeId  int NULL
    );

IF OBJECT_ID('dbo.FK_HospitalRestoreDrills_Document','F') IS NULL
    ALTER TABLE dbo.HospitalRestoreDrills WITH CHECK ADD CONSTRAINT FK_HospitalRestoreDrills_Document
        FOREIGN KEY (DocumentId) REFERENCES dbo.PlatformDocuments (Id);

IF OBJECT_ID('dbo.CK_HospitalRestoreDrills_Outcome','C') IS NULL
    ALTER TABLE dbo.HospitalRestoreDrills WITH CHECK ADD CONSTRAINT CK_HospitalRestoreDrills_Outcome
        CHECK (Outcome IN (N'Passed', N'Partial', N'Failed'));
IF OBJECT_ID('dbo.CK_HospitalRestoreDrills_Minutes','C') IS NULL
    ALTER TABLE dbo.HospitalRestoreDrills WITH CHECK ADD CONSTRAINT CK_HospitalRestoreDrills_Minutes
        CHECK (RestoreMinutes BETWEEN 0 AND 10080 AND DataLossMinutes BETWEEN 0 AND 525600);
IF OBJECT_ID('dbo.CK_HospitalRestoreDrills_BackupFirst','C') IS NULL
    ALTER TABLE dbo.HospitalRestoreDrills WITH CHECK ADD CONSTRAINT CK_HospitalRestoreDrills_BackupFirst
        CHECK (BackupTakenAt <= DrilledAt);
IF OBJECT_ID('dbo.CK_HospitalRestoreDrills_NoteUnlessPassed','C') IS NULL
    ALTER TABLE dbo.HospitalRestoreDrills WITH CHECK ADD CONSTRAINT CK_HospitalRestoreDrills_NoteUnlessPassed
        CHECK (Outcome = N'Passed' OR LEN(LTRIM(RTRIM(ISNULL(Note, N'')))) > 0);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalRestoreDrills') AND name = 'IX_HospitalRestoreDrills_CompanyId_DrilledAt')
    CREATE INDEX IX_HospitalRestoreDrills_CompanyId_DrilledAt ON dbo.HospitalRestoreDrills (CompanyId, DrilledAt);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalRestoreDrills') AND name = 'IX_HospitalRestoreDrills_DocumentId')
    CREATE INDEX IX_HospitalRestoreDrills_DocumentId ON dbo.HospitalRestoreDrills (DocumentId);

IF OBJECT_ID('dbo.HospitalRestoreDrillSettings','U') IS NULL
    CREATE TABLE dbo.HospitalRestoreDrillSettings (
        CompanyId            int NOT NULL CONSTRAINT PK_HospitalRestoreDrillSettings PRIMARY KEY,
        IntervalDays         int NOT NULL,
        UpdatedAt            datetime2 NOT NULL,
        UpdatedByEmployeeId  int NULL
    );

IF OBJECT_ID('dbo.CK_HospitalRestoreDrillSettings_Interval','C') IS NULL
    ALTER TABLE dbo.HospitalRestoreDrillSettings WITH CHECK ADD CONSTRAINT CK_HospitalRestoreDrillSettings_Interval
        CHECK (IntervalDays BETWEEN 7 AND 366);

-- read back: both tables with their columns, and every check trusted on its own table
IF (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalRestoreDrills')) <> 11
   OR (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalRestoreDrillSettings')) <> 4
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalRestoreDrills')
        AND name IN ('CK_HospitalRestoreDrills_Outcome', 'CK_HospitalRestoreDrills_Minutes', 'CK_HospitalRestoreDrills_BackupFirst',
                     'CK_HospitalRestoreDrills_NoteUnlessPassed') AND is_not_trusted = 0 AND is_disabled = 0) <> 4
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID('dbo.HospitalRestoreDrills')
        AND name = 'FK_HospitalRestoreDrills_Document' AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalRestoreDrillSettings')
        AND name = 'CK_HospitalRestoreDrillSettings_Interval' AND is_not_trusted = 0 AND is_disabled = 0)
    THROW 53881, 'hospital_restore_drills.sql did not read back as written.', 1;

COMMIT TRANSACTION;
