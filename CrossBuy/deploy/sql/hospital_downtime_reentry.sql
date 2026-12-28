-- ==========================================================================================
-- Hospital SQL-200 - the downtime re-entry (D2 of the downtime pack): when the system is down the wards give the doses
-- from the paper copy; when it is back, each dose is entered with the time it was really given, and a checklist shows
-- every scheduled dose of the outage that is still not entered.
--
--   HospitalDowntimeEpisodes     one row per outage: when it started and ended, who recorded each, and a note. At most
--                                one outage is open (not ended) per company.
--   HospitalMarEntries.GivenAt   the time a dose was really given, when it is entered later (during or after an
--                                outage); null = given when it was recorded. Never after the moment it was recorded.
--
-- Idempotent. No data written. One column added to an earlier table (nullable, no default).
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalMarEntries','U') IS NULL OR OBJECT_ID('dbo.Employee','U') IS NULL
    THROW 53970, 'Run the hospital slices first: HospitalMarEntries or Employee is missing.', 1;

IF OBJECT_ID('dbo.HospitalDowntimeEpisodes','U') IS NULL
    CREATE TABLE dbo.HospitalDowntimeEpisodes (
        ID                   int IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalDowntimeEpisodes PRIMARY KEY,
        CompanyId            int NOT NULL,
        StartedAt            datetime2 NOT NULL,
        EndedAt              datetime2 NULL,
        Note                 nvarchar(300) NULL,
        StartedByEmployeeId  int NOT NULL,
        EndedByEmployeeId    int NULL
    );

IF OBJECT_ID('dbo.FK_HospitalDowntimeEpisodes_StartedBy','F') IS NULL
    ALTER TABLE dbo.HospitalDowntimeEpisodes WITH CHECK ADD CONSTRAINT FK_HospitalDowntimeEpisodes_StartedBy
        FOREIGN KEY (StartedByEmployeeId) REFERENCES dbo.Employee (ID);
IF OBJECT_ID('dbo.FK_HospitalDowntimeEpisodes_EndedBy','F') IS NULL
    ALTER TABLE dbo.HospitalDowntimeEpisodes WITH CHECK ADD CONSTRAINT FK_HospitalDowntimeEpisodes_EndedBy
        FOREIGN KEY (EndedByEmployeeId) REFERENCES dbo.Employee (ID);
-- an outage ends after it starts, and an ended outage names who ended it
IF OBJECT_ID('dbo.CK_HospitalDowntimeEpisodes_Ends','C') IS NULL
    ALTER TABLE dbo.HospitalDowntimeEpisodes WITH CHECK ADD CONSTRAINT CK_HospitalDowntimeEpisodes_Ends
        CHECK ((EndedAt IS NULL AND EndedByEmployeeId IS NULL) OR (EndedAt > StartedAt AND EndedByEmployeeId IS NOT NULL));

-- one open outage per company: two managers starting one at once cannot both land
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalDowntimeEpisodes') AND name = 'UX_HospitalDowntimeEpisodes_Open')
    CREATE UNIQUE INDEX UX_HospitalDowntimeEpisodes_Open ON dbo.HospitalDowntimeEpisodes (CompanyId) WHERE EndedAt IS NULL;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalDowntimeEpisodes') AND name = 'IX_HospitalDowntimeEpisodes_CompanyId_StartedAt')
    CREATE INDEX IX_HospitalDowntimeEpisodes_CompanyId_StartedAt ON dbo.HospitalDowntimeEpisodes (CompanyId, StartedAt);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalDowntimeEpisodes') AND name = 'IX_HospitalDowntimeEpisodes_StartedByEmployeeId')
    CREATE INDEX IX_HospitalDowntimeEpisodes_StartedByEmployeeId ON dbo.HospitalDowntimeEpisodes (StartedByEmployeeId);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalDowntimeEpisodes') AND name = 'IX_HospitalDowntimeEpisodes_EndedByEmployeeId')
    CREATE INDEX IX_HospitalDowntimeEpisodes_EndedByEmployeeId ON dbo.HospitalDowntimeEpisodes (EndedByEmployeeId);

IF COL_LENGTH('dbo.HospitalMarEntries','GivenAt') IS NULL
    ALTER TABLE dbo.HospitalMarEntries ADD GivenAt datetime2 NULL;
COMMIT TRANSACTION;
GO
-- the check names the new column, so it is added in its own batch, after the column exists
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
IF OBJECT_ID('dbo.CK_HospitalMarEntries_GivenAt','C') IS NULL
    ALTER TABLE dbo.HospitalMarEntries WITH CHECK ADD CONSTRAINT CK_HospitalMarEntries_GivenAt
        CHECK (GivenAt IS NULL OR GivenAt <= RecordedAt);
GO
-- read-back: both pieces are there and the checks are trusted
IF OBJECT_ID('dbo.HospitalDowntimeEpisodes','U') IS NULL OR COL_LENGTH('dbo.HospitalMarEntries','GivenAt') IS NULL
   OR EXISTS (SELECT 1 FROM sys.check_constraints WHERE name IN ('CK_HospitalDowntimeEpisodes_Ends', 'CK_HospitalMarEntries_GivenAt') AND is_not_trusted = 1)
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE name IN ('CK_HospitalDowntimeEpisodes_Ends', 'CK_HospitalMarEntries_GivenAt')) <> 2
    THROW 53971, 'SQL-200 did not land: HospitalDowntimeEpisodes, HospitalMarEntries.GivenAt or their checks are missing or not trusted.', 1;
