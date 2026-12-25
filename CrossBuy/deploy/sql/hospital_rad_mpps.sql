-- ==========================================================================================
-- Hospital SQL-165 - an imaging machine reports when an exam starts and ends (DICOM MPPS, p114). The owner's second
-- review: device linking.
--
-- The worklist tells a CT or an X-ray room what to do (H228) and the store port receives its pictures (SQL-146). The
-- machine also reports the exam itself as a Modality Performed Procedure Step: N-CREATE "IN PROGRESS" when the
-- radiographer starts, N-SET "COMPLETED" with the series and pictures it made, or "DISCONTINUED" with a reason. Each
-- step is kept here, on its imaging order, and shown on the order. A step the order may not take (a started exam on an
-- order already being reported or signed) is refused, kept with its reason, and shown too.
--
--   HospitalRadPerformedSteps   one row per step (its SOP Instance UID is unique in the company); the order it is on,
--                               the machine (calling AE) that reported it, its state, start and end, the counts, the
--                               reason it was stopped, the last refusal, and whether it moved the order
--   HospitalPacsSettings        + MppsStartsScan bit NULL: a machine's start moves the order to Scanning (so the worklist
--                               no longer offers it to another room) and its end to Reporting. NULL/0: the order is not
--                               moved, the step is only shown (today's behaviour)
--                               + MppsDiscontinuedReturns bit NULL: a step stopped by the machine returns the order it
--                               moved to waiting (Arrived). NULL/0: the order stays where it is
--
-- Blast radius: one new table (no rows); two nullable columns on a table of one row per company. No data written.
-- Idempotent. Needs hospital_h199_pacs.sql and the radiology tables first.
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

IF OBJECT_ID('dbo.HospitalRadOrders','U') IS NULL OR OBJECT_ID('dbo.HospitalPacsSettings','U') IS NULL
    THROW 53599, 'Run the radiology slices and hospital_h199_pacs.sql first.', 1;

IF OBJECT_ID('dbo.HospitalRadPerformedSteps','U') IS NULL
BEGIN
    CREATE TABLE dbo.HospitalRadPerformedSteps (
        ID              int IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalRadPerformedSteps PRIMARY KEY,
        CompanyId       int            NOT NULL,
        RadOrderId      int            NOT NULL,
        SopInstanceUid  nvarchar(64)   NOT NULL,
        CallingAe       nvarchar(16)   NOT NULL,
        State           nvarchar(16)   NOT NULL,
        StartedAt       datetime2      NULL,
        EndedAt         datetime2      NULL,
        SeriesCount     int            NULL,
        ImageCount      int            NULL,
        ReasonCode      nvarchar(16)   NULL,
        ReasonText      nvarchar(64)   NULL,
        Refusal         nvarchar(200)  NULL,
        RefusedAt       datetime2      NULL,
        MovedOrder      bit            NOT NULL CONSTRAINT DF_HospitalRadPerformedSteps_MovedOrder DEFAULT (0),
        CreatedAt       datetime2      NOT NULL,
        UpdatedAt       datetime2      NOT NULL,
        CONSTRAINT CK_HospitalRadPerformedSteps_State CHECK (State IN (N'InProgress', N'Completed', N'Discontinued', N'Refused')),
        CONSTRAINT CK_HospitalRadPerformedSteps_Counts CHECK ((SeriesCount IS NULL OR SeriesCount >= 0) AND (ImageCount IS NULL OR ImageCount >= 0)),
        CONSTRAINT FK_HospitalRadPerformedSteps_Order FOREIGN KEY (RadOrderId) REFERENCES dbo.HospitalRadOrders(ID)
    );
    CREATE UNIQUE INDEX UX_HospitalRadPerformedSteps_Company_Sop ON dbo.HospitalRadPerformedSteps (CompanyId, SopInstanceUid);
    CREATE INDEX IX_HospitalRadPerformedSteps_CompanyId_RadOrderId ON dbo.HospitalRadPerformedSteps (CompanyId, RadOrderId);
END

IF COL_LENGTH('dbo.HospitalPacsSettings','MppsStartsScan') IS NULL
    ALTER TABLE dbo.HospitalPacsSettings ADD MppsStartsScan bit NULL;
IF COL_LENGTH('dbo.HospitalPacsSettings','MppsDiscontinuedReturns') IS NULL
    ALTER TABLE dbo.HospitalPacsSettings ADD MppsDiscontinuedReturns bit NULL;

-- read back: the table, its unique step, its trusted checks and key; the two settings
IF OBJECT_ID('dbo.HospitalRadPerformedSteps','U') IS NULL
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalRadPerformedSteps') AND name = 'UX_HospitalRadPerformedSteps_Company_Sop' AND is_unique = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalRadPerformedSteps_State' AND is_not_trusted = 0 AND is_disabled = 0
                  AND definition LIKE '%''InProgress''%' AND definition LIKE '%''Completed''%' AND definition LIKE '%''Discontinued''%' AND definition LIKE '%''Refused''%')
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalRadPerformedSteps_Counts' AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalRadPerformedSteps_Order' AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
                  WHERE c.object_id = OBJECT_ID('dbo.HospitalPacsSettings') AND c.name = 'MppsStartsScan' AND t.name = 'bit' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
                  WHERE c.object_id = OBJECT_ID('dbo.HospitalPacsSettings') AND c.name = 'MppsDiscontinuedReturns' AND t.name = 'bit' AND c.is_nullable = 1)
    THROW 53600, 'hospital_rad_mpps.sql did not read back as written.', 1;

COMMIT TRANSACTION;
