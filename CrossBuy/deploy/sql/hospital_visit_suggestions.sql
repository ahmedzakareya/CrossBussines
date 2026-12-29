-- ==========================================================================================
-- Hospital SQL-201 - suggestions in the visit, phase 1 of the local-AI plan (docs/hospital/plan-local-ai-suggestions-2026-12-29.md).
-- The visit screen suggests what the hospital's own rules propose (order sets matched by the visit's diagnoses, and the
-- tests a patient's care plan says are overdue); the doctor accepts or rejects each one, and every decision is recorded.
--
--   HospitalSuggestionSettings   one row per company: suggestions on or off (off until a manager turns them on), and
--                                each source on or off.
--   HospitalSuggestionDecisions  one row per suggestion decided in a visit: what it was, its source and reason, accepted
--                                or rejected, why rejected, who and when. A suggestion is decided once per visit.
--
-- Idempotent. No data written: no settings row means suggestions are off.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalEncounters','U') IS NULL OR OBJECT_ID('dbo.Employee','U') IS NULL
    THROW 53980, 'Run the hospital slices first: HospitalEncounters or Employee is missing.', 1;

IF OBJECT_ID('dbo.HospitalSuggestionSettings','U') IS NULL
    CREATE TABLE dbo.HospitalSuggestionSettings (
        CompanyId            int NOT NULL CONSTRAINT PK_HospitalSuggestionSettings PRIMARY KEY,
        IsOn                 bit NOT NULL CONSTRAINT DF_HospitalSuggestionSettings_IsOn DEFAULT (0),
        OrderSetsOn          bit NOT NULL CONSTRAINT DF_HospitalSuggestionSettings_OrderSetsOn DEFAULT (1),
        CareGapsOn           bit NOT NULL CONSTRAINT DF_HospitalSuggestionSettings_CareGapsOn DEFAULT (1),
        UpdatedAt            datetime2 NULL,
        UpdatedByEmployeeId  int NULL
    );
IF OBJECT_ID('dbo.FK_HospitalSuggestionSettings_UpdatedBy','F') IS NULL
    ALTER TABLE dbo.HospitalSuggestionSettings WITH CHECK ADD CONSTRAINT FK_HospitalSuggestionSettings_UpdatedBy
        FOREIGN KEY (UpdatedByEmployeeId) REFERENCES dbo.Employee (ID);

IF OBJECT_ID('dbo.HospitalSuggestionDecisions','U') IS NULL
    CREATE TABLE dbo.HospitalSuggestionDecisions (
        ID                   int IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalSuggestionDecisions PRIMARY KEY,
        CompanyId            int NOT NULL,
        EncounterId          int NOT NULL,
        Source               nvarchar(20) NOT NULL,
        RefId                int NOT NULL,
        Label                nvarchar(200) NOT NULL,
        Reason               nvarchar(300) NOT NULL,
        Decision             nvarchar(10) NOT NULL,
        RejectReason         nvarchar(20) NULL,
        RejectNote           nvarchar(200) NULL,
        DecidedAt            datetime2 NOT NULL,
        DecidedByEmployeeId  int NOT NULL
    );
IF OBJECT_ID('dbo.FK_HospitalSuggestionDecisions_Encounter','F') IS NULL
    ALTER TABLE dbo.HospitalSuggestionDecisions WITH CHECK ADD CONSTRAINT FK_HospitalSuggestionDecisions_Encounter
        FOREIGN KEY (EncounterId) REFERENCES dbo.HospitalEncounters (ID);
IF OBJECT_ID('dbo.FK_HospitalSuggestionDecisions_DecidedBy','F') IS NULL
    ALTER TABLE dbo.HospitalSuggestionDecisions WITH CHECK ADD CONSTRAINT FK_HospitalSuggestionDecisions_DecidedBy
        FOREIGN KEY (DecidedByEmployeeId) REFERENCES dbo.Employee (ID);
-- phase 1 has two sources; a later phase widens this check when it adds one
IF OBJECT_ID('dbo.CK_HospitalSuggestionDecisions_Source','C') IS NULL
    ALTER TABLE dbo.HospitalSuggestionDecisions WITH CHECK ADD CONSTRAINT CK_HospitalSuggestionDecisions_Source
        CHECK (Source IN (N'OrderSet', N'CareGap'));
-- accepted carries no rejection; rejected names why, and "Other" says it in words
IF OBJECT_ID('dbo.CK_HospitalSuggestionDecisions_Decision','C') IS NULL
    ALTER TABLE dbo.HospitalSuggestionDecisions WITH CHECK ADD CONSTRAINT CK_HospitalSuggestionDecisions_Decision
        CHECK ((Decision = N'Accepted' AND RejectReason IS NULL AND RejectNote IS NULL)
            OR (Decision = N'Rejected' AND RejectReason IN (N'NotSuitable', N'AlreadyDone', N'BetterChoice', N'Other')
                AND (RejectReason <> N'Other' OR (RejectNote IS NOT NULL AND LEN(LTRIM(RTRIM(RejectNote))) > 0))));

-- a suggestion is decided once in a visit: a second click, or two tabs, cannot record it twice
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalSuggestionDecisions') AND name = 'UX_HospitalSuggestionDecisions_Once')
    CREATE UNIQUE INDEX UX_HospitalSuggestionDecisions_Once ON dbo.HospitalSuggestionDecisions (EncounterId, Source, RefId);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalSuggestionDecisions') AND name = 'IX_HospitalSuggestionDecisions_CompanyId_DecidedAt')
    CREATE INDEX IX_HospitalSuggestionDecisions_CompanyId_DecidedAt ON dbo.HospitalSuggestionDecisions (CompanyId, DecidedAt);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalSuggestionDecisions') AND name = 'IX_HospitalSuggestionDecisions_DecidedByEmployeeId')
    CREATE INDEX IX_HospitalSuggestionDecisions_DecidedByEmployeeId ON dbo.HospitalSuggestionDecisions (DecidedByEmployeeId);
COMMIT TRANSACTION;
GO
-- read-back: both tables and the checks are there and trusted
IF OBJECT_ID('dbo.HospitalSuggestionSettings','U') IS NULL OR OBJECT_ID('dbo.HospitalSuggestionDecisions','U') IS NULL
   OR EXISTS (SELECT 1 FROM sys.check_constraints WHERE name IN ('CK_HospitalSuggestionDecisions_Source', 'CK_HospitalSuggestionDecisions_Decision') AND is_not_trusted = 1)
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE name IN ('CK_HospitalSuggestionDecisions_Source', 'CK_HospitalSuggestionDecisions_Decision')) <> 2
    THROW 53981, 'SQL-201 did not land: HospitalSuggestionSettings, HospitalSuggestionDecisions or their checks are missing or not trusted.', 1;
