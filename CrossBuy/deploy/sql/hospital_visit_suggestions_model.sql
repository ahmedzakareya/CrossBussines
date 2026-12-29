-- ==========================================================================================
-- Hospital SQL-202 - suggestions in the visit, phase 2 of the local-AI plan: the model on this machine reads the
-- doctor's note and picks up to three diagnosis codes from a short list of the hospital's own catalogue, each with the
-- words of the note it rests on. A pick whose words are not in the note, or whose code is not on the list, is dropped.
-- The source stays off until it has been measured on signed visits and a manager turns it on.
--
--   HospitalSuggestionSettings.ModelOn       the model's source on or off (off).
--   HospitalSuggestionDecisions.Evidence     the note's words a model suggestion rests on; ModelVersion, the weights.
--   CK_HospitalSuggestionDecisions_Source    widened to 'Model'; a model decision names its evidence and its model.
--   HospitalSuggestionEvaluations            one row per signed visit in a measuring run: how many codes the model
--                                            picked, whether one is the doctor's code or in its category, and how many
--                                            are outside every category the doctor chose. The doctor's codes are hidden
--                                            from the model while it reads.
--
-- Idempotent. No data written.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalSuggestionDecisions','U') IS NULL OR OBJECT_ID('dbo.HospitalSuggestionSettings','U') IS NULL
    THROW 53982, 'Run SQL-201 (hospital_visit_suggestions.sql) first.', 1;

IF COL_LENGTH('dbo.HospitalSuggestionSettings','ModelOn') IS NULL
    ALTER TABLE dbo.HospitalSuggestionSettings ADD ModelOn bit NOT NULL CONSTRAINT DF_HospitalSuggestionSettings_ModelOn DEFAULT (0);
IF COL_LENGTH('dbo.HospitalSuggestionDecisions','Evidence') IS NULL
    ALTER TABLE dbo.HospitalSuggestionDecisions ADD Evidence nvarchar(300) NULL;
IF COL_LENGTH('dbo.HospitalSuggestionDecisions','ModelVersion') IS NULL
    ALTER TABLE dbo.HospitalSuggestionDecisions ADD ModelVersion nvarchar(100) NULL;

IF OBJECT_ID('dbo.HospitalSuggestionEvaluations','U') IS NULL
    CREATE TABLE dbo.HospitalSuggestionEvaluations (
        ID                     int IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalSuggestionEvaluations PRIMARY KEY,
        CompanyId              int NOT NULL,
        RunNo                  int NOT NULL,
        EncounterId            int NOT NULL,
        ModelVersion           nvarchar(100) NOT NULL,
        Picks                  int NOT NULL,
        ExactHit               bit NOT NULL,
        CategoryHit            bit NOT NULL,
        OffPicks               int NOT NULL,
        EvaluatedAt            datetime2 NOT NULL,
        EvaluatedByEmployeeId  int NOT NULL
    );
IF OBJECT_ID('dbo.FK_HospitalSuggestionEvaluations_Encounter','F') IS NULL
    ALTER TABLE dbo.HospitalSuggestionEvaluations WITH CHECK ADD CONSTRAINT FK_HospitalSuggestionEvaluations_Encounter
        FOREIGN KEY (EncounterId) REFERENCES dbo.HospitalEncounters (ID);
IF OBJECT_ID('dbo.FK_HospitalSuggestionEvaluations_By','F') IS NULL
    ALTER TABLE dbo.HospitalSuggestionEvaluations WITH CHECK ADD CONSTRAINT FK_HospitalSuggestionEvaluations_By
        FOREIGN KEY (EvaluatedByEmployeeId) REFERENCES dbo.Employee (ID);
-- at most three picks; a hit needs a pick; an exact hit is also a category hit; off picks are some of the picks
IF OBJECT_ID('dbo.CK_HospitalSuggestionEvaluations_Counts','C') IS NULL
    ALTER TABLE dbo.HospitalSuggestionEvaluations WITH CHECK ADD CONSTRAINT CK_HospitalSuggestionEvaluations_Counts
        CHECK (Picks BETWEEN 0 AND 3 AND OffPicks BETWEEN 0 AND Picks AND (CategoryHit = 0 OR Picks > 0) AND (ExactHit = 0 OR CategoryHit = 1));
-- a visit is measured once in a run
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalSuggestionEvaluations') AND name = 'UX_HospitalSuggestionEvaluations_Once')
    CREATE UNIQUE INDEX UX_HospitalSuggestionEvaluations_Once ON dbo.HospitalSuggestionEvaluations (CompanyId, RunNo, EncounterId);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalSuggestionEvaluations') AND name = 'IX_HospitalSuggestionEvaluations_EncounterId')
    CREATE INDEX IX_HospitalSuggestionEvaluations_EncounterId ON dbo.HospitalSuggestionEvaluations (EncounterId);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalSuggestionEvaluations') AND name = 'IX_HospitalSuggestionEvaluations_EvaluatedByEmployeeId')
    CREATE INDEX IX_HospitalSuggestionEvaluations_EvaluatedByEmployeeId ON dbo.HospitalSuggestionEvaluations (EvaluatedByEmployeeId);

-- the source check is widened only while it does not name the model yet
IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalSuggestionDecisions_Source' AND definition NOT LIKE '%Model%')
    ALTER TABLE dbo.HospitalSuggestionDecisions DROP CONSTRAINT CK_HospitalSuggestionDecisions_Source;
COMMIT TRANSACTION;
GO
-- the checks name the new columns, so they are added in their own batch, after the columns exist
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
IF OBJECT_ID('dbo.CK_HospitalSuggestionDecisions_Source','C') IS NULL
    ALTER TABLE dbo.HospitalSuggestionDecisions WITH CHECK ADD CONSTRAINT CK_HospitalSuggestionDecisions_Source
        CHECK (Source IN (N'OrderSet', N'CareGap', N'Model'));
IF OBJECT_ID('dbo.CK_HospitalSuggestionDecisions_Model','C') IS NULL
    ALTER TABLE dbo.HospitalSuggestionDecisions WITH CHECK ADD CONSTRAINT CK_HospitalSuggestionDecisions_Model
        CHECK (Source <> N'Model' OR (Evidence IS NOT NULL AND ModelVersion IS NOT NULL AND LEN(LTRIM(RTRIM(Evidence))) > 0));
GO
-- read-back: the columns, the table and the three checks are there and trusted
IF COL_LENGTH('dbo.HospitalSuggestionSettings','ModelOn') IS NULL OR COL_LENGTH('dbo.HospitalSuggestionDecisions','Evidence') IS NULL
   OR COL_LENGTH('dbo.HospitalSuggestionDecisions','ModelVersion') IS NULL OR OBJECT_ID('dbo.HospitalSuggestionEvaluations','U') IS NULL
   OR EXISTS (SELECT 1 FROM sys.check_constraints WHERE name IN ('CK_HospitalSuggestionDecisions_Source', 'CK_HospitalSuggestionDecisions_Model', 'CK_HospitalSuggestionEvaluations_Counts') AND is_not_trusted = 1)
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE name IN ('CK_HospitalSuggestionDecisions_Source', 'CK_HospitalSuggestionDecisions_Model', 'CK_HospitalSuggestionEvaluations_Counts')) <> 3
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalSuggestionDecisions_Source' AND definition LIKE '%Model%')
    THROW 53983, 'SQL-202 did not land: a column, HospitalSuggestionEvaluations or a check is missing or not trusted.', 1;
