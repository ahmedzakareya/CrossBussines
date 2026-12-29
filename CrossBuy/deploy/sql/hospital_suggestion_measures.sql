-- ==========================================================================================
-- Hospital SQL-203 - suggestions in the visit, phase 3 of the local-AI plan: measuring them. What was offered is kept
-- (so what the doctors leave without a decision is counted, not only what they decide), the approved clinical rules
-- become a source, and a manager sets the most a visit shows and the clinics that show none.
--
--   HospitalSuggestionSettings.RulesOn          the approved clinical rules as a source, on or off (off).
--   HospitalSuggestionSettings.MaxOpen          the most suggestions a visit shows at once, 1 to 20 (5).
--   HospitalSuggestionSettings.ReviewRejectPct  a rule rejected in this share of its decisions or more is marked for
--                                               review on the measuring screen, 1 to 100 (50).
--   HospitalSuggestionClinicsOff                one row per clinic whose visits show no suggestions.
--   HospitalSuggestionShown                     one row per suggestion offered in a visit, at its first showing. It is
--                                               for measuring only and is never part of the patient's file.
--   HospitalSuggestionDecisions.RuleCode, RuleVersion   the clinical rule behind a decision and its approved version.
--   CK_HospitalSuggestionDecisions_Source       widened to 'Rule'.
--
-- Idempotent. No data written.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF COL_LENGTH('dbo.HospitalSuggestionSettings','ModelOn') IS NULL OR OBJECT_ID('dbo.HospitalDepartments','U') IS NULL
    THROW 53984, 'Run SQL-202 (hospital_visit_suggestions_model.sql) first.', 1;

IF COL_LENGTH('dbo.HospitalSuggestionSettings','RulesOn') IS NULL
    ALTER TABLE dbo.HospitalSuggestionSettings ADD RulesOn bit NOT NULL CONSTRAINT DF_HospitalSuggestionSettings_RulesOn DEFAULT (0);
IF COL_LENGTH('dbo.HospitalSuggestionSettings','MaxOpen') IS NULL
    ALTER TABLE dbo.HospitalSuggestionSettings ADD MaxOpen int NOT NULL CONSTRAINT DF_HospitalSuggestionSettings_MaxOpen DEFAULT (5);
IF COL_LENGTH('dbo.HospitalSuggestionSettings','ReviewRejectPct') IS NULL
    ALTER TABLE dbo.HospitalSuggestionSettings ADD ReviewRejectPct int NOT NULL CONSTRAINT DF_HospitalSuggestionSettings_ReviewRejectPct DEFAULT (50);
IF COL_LENGTH('dbo.HospitalSuggestionDecisions','RuleCode') IS NULL
    ALTER TABLE dbo.HospitalSuggestionDecisions ADD RuleCode nvarchar(40) NULL;
IF COL_LENGTH('dbo.HospitalSuggestionDecisions','RuleVersion') IS NULL
    ALTER TABLE dbo.HospitalSuggestionDecisions ADD RuleVersion nvarchar(20) NULL;

IF OBJECT_ID('dbo.HospitalSuggestionClinicsOff','U') IS NULL
    CREATE TABLE dbo.HospitalSuggestionClinicsOff (
        CompanyId        int NOT NULL,
        DepartmentId     int NOT NULL,
        OffAt            datetime2 NOT NULL,
        OffByEmployeeId  int NULL,
        CONSTRAINT PK_HospitalSuggestionClinicsOff PRIMARY KEY (CompanyId, DepartmentId)
    );
IF OBJECT_ID('dbo.FK_HospitalSuggestionClinicsOff_Department','F') IS NULL
    ALTER TABLE dbo.HospitalSuggestionClinicsOff WITH CHECK ADD CONSTRAINT FK_HospitalSuggestionClinicsOff_Department
        FOREIGN KEY (DepartmentId) REFERENCES dbo.HospitalDepartments (ID);
IF OBJECT_ID('dbo.FK_HospitalSuggestionClinicsOff_By','F') IS NULL
    ALTER TABLE dbo.HospitalSuggestionClinicsOff WITH CHECK ADD CONSTRAINT FK_HospitalSuggestionClinicsOff_By
        FOREIGN KEY (OffByEmployeeId) REFERENCES dbo.Employee (ID);

IF OBJECT_ID('dbo.HospitalSuggestionShown','U') IS NULL
    CREATE TABLE dbo.HospitalSuggestionShown (
        ID                 int IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalSuggestionShown PRIMARY KEY,
        CompanyId          int NOT NULL,
        EncounterId        int NOT NULL,
        Source             nvarchar(20) NOT NULL,
        RefId              int NOT NULL,
        RuleCode           nvarchar(40) NULL,
        RuleVersion        nvarchar(20) NULL,
        ModelVersion       nvarchar(100) NULL,
        ShownAt            datetime2 NOT NULL,
        ShownToEmployeeId  int NOT NULL
    );
IF OBJECT_ID('dbo.FK_HospitalSuggestionShown_Encounter','F') IS NULL
    ALTER TABLE dbo.HospitalSuggestionShown WITH CHECK ADD CONSTRAINT FK_HospitalSuggestionShown_Encounter
        FOREIGN KEY (EncounterId) REFERENCES dbo.HospitalEncounters (ID);
IF OBJECT_ID('dbo.FK_HospitalSuggestionShown_To','F') IS NULL
    ALTER TABLE dbo.HospitalSuggestionShown WITH CHECK ADD CONSTRAINT FK_HospitalSuggestionShown_To
        FOREIGN KEY (ShownToEmployeeId) REFERENCES dbo.Employee (ID);
-- a suggestion is counted once in a visit, however often the page is opened
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalSuggestionShown') AND name = 'UX_HospitalSuggestionShown_Once')
    CREATE UNIQUE INDEX UX_HospitalSuggestionShown_Once ON dbo.HospitalSuggestionShown (EncounterId, Source, RefId);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalSuggestionShown') AND name = 'IX_HospitalSuggestionShown_CompanyId_ShownAt')
    CREATE INDEX IX_HospitalSuggestionShown_CompanyId_ShownAt ON dbo.HospitalSuggestionShown (CompanyId, ShownAt);

-- the source check is widened only while it does not name the rules yet
IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalSuggestionDecisions_Source' AND definition NOT LIKE '%''Rule''%')
    ALTER TABLE dbo.HospitalSuggestionDecisions DROP CONSTRAINT CK_HospitalSuggestionDecisions_Source;
COMMIT TRANSACTION;
GO
-- the checks name the new columns, so they are added in their own batch, after the columns exist
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
IF OBJECT_ID('dbo.CK_HospitalSuggestionDecisions_Source','C') IS NULL
    ALTER TABLE dbo.HospitalSuggestionDecisions WITH CHECK ADD CONSTRAINT CK_HospitalSuggestionDecisions_Source
        CHECK (Source IN (N'OrderSet', N'CareGap', N'Model', N'Rule'));
IF OBJECT_ID('dbo.CK_HospitalSuggestionDecisions_Rule','C') IS NULL
    ALTER TABLE dbo.HospitalSuggestionDecisions WITH CHECK ADD CONSTRAINT CK_HospitalSuggestionDecisions_Rule
        CHECK (Source <> N'Rule' OR (RuleCode IS NOT NULL AND RuleVersion IS NOT NULL));
IF OBJECT_ID('dbo.CK_HospitalSuggestionSettings_Limits','C') IS NULL
    ALTER TABLE dbo.HospitalSuggestionSettings WITH CHECK ADD CONSTRAINT CK_HospitalSuggestionSettings_Limits
        CHECK (MaxOpen BETWEEN 1 AND 20 AND ReviewRejectPct BETWEEN 1 AND 100);
GO
-- read-back: the columns, the tables and the checks are there and trusted
IF COL_LENGTH('dbo.HospitalSuggestionSettings','RulesOn') IS NULL OR COL_LENGTH('dbo.HospitalSuggestionSettings','MaxOpen') IS NULL
   OR COL_LENGTH('dbo.HospitalSuggestionSettings','ReviewRejectPct') IS NULL OR COL_LENGTH('dbo.HospitalSuggestionDecisions','RuleCode') IS NULL
   OR COL_LENGTH('dbo.HospitalSuggestionDecisions','RuleVersion') IS NULL OR OBJECT_ID('dbo.HospitalSuggestionClinicsOff','U') IS NULL OR OBJECT_ID('dbo.HospitalSuggestionShown','U') IS NULL
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE is_not_trusted = 0 AND name IN ('CK_HospitalSuggestionDecisions_Source', 'CK_HospitalSuggestionDecisions_Rule', 'CK_HospitalSuggestionSettings_Limits')) <> 3
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalSuggestionDecisions_Source' AND definition LIKE '%''Rule''%')
    THROW 53985, 'SQL-203 did not land: a column, a table or a check is missing or not trusted.', 1;
