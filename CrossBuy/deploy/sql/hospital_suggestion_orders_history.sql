-- ==========================================================================================
-- Hospital SQL-204 - suggestions in the visit, phases 4 and 5 of the local-AI plan.
--   Phase 4: the model on this machine reads the note and suggests laboratory tests and imaging from the hospital's
--            catalogue - never a medicine. Measured on signed visits (the doctor's orders hidden) before it is turned on.
--   Phase 5: what the hospital's doctors order for a diagnosis. Silent until enough signed visits carry the diagnosis.
--
--   HospitalSuggestionSettings.ModelOrdersOn    the model's tests as a source (off).
--   HospitalSuggestionSettings.HistoryOn        the hospital's own history as a source (off).
--   HospitalSuggestionSettings.HistoryMinVisits the fewest signed visits with the diagnosis it speaks from, 5 to 1000 (30).
--   HospitalSuggestionSettings.HistorySharePct  the share of those visits that ordered the test, 1 to 100 (50).
--   HospitalSuggestionEvaluations.Kind          what a measuring run measured: 'Diagnosis' or 'Order'.
--   CK_HospitalSuggestionDecisions_Source       widened to 'ModelOrder' and 'History'; the model's evidence check covers both
--                                               of its sources.
--
-- Idempotent. No data written: the runs kept before are of diagnoses, the column's default.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF COL_LENGTH('dbo.HospitalSuggestionSettings','MaxOpen') IS NULL OR OBJECT_ID('dbo.HospitalSuggestionShown','U') IS NULL
    THROW 53986, 'Run SQL-203 (hospital_suggestion_measures.sql) first.', 1;

IF COL_LENGTH('dbo.HospitalSuggestionSettings','ModelOrdersOn') IS NULL
    ALTER TABLE dbo.HospitalSuggestionSettings ADD ModelOrdersOn bit NOT NULL CONSTRAINT DF_HospitalSuggestionSettings_ModelOrdersOn DEFAULT (0);
IF COL_LENGTH('dbo.HospitalSuggestionSettings','HistoryOn') IS NULL
    ALTER TABLE dbo.HospitalSuggestionSettings ADD HistoryOn bit NOT NULL CONSTRAINT DF_HospitalSuggestionSettings_HistoryOn DEFAULT (0);
IF COL_LENGTH('dbo.HospitalSuggestionSettings','HistoryMinVisits') IS NULL
    ALTER TABLE dbo.HospitalSuggestionSettings ADD HistoryMinVisits int NOT NULL CONSTRAINT DF_HospitalSuggestionSettings_HistoryMinVisits DEFAULT (30);
IF COL_LENGTH('dbo.HospitalSuggestionSettings','HistorySharePct') IS NULL
    ALTER TABLE dbo.HospitalSuggestionSettings ADD HistorySharePct int NOT NULL CONSTRAINT DF_HospitalSuggestionSettings_HistorySharePct DEFAULT (50);
IF COL_LENGTH('dbo.HospitalSuggestionEvaluations','Kind') IS NULL
    ALTER TABLE dbo.HospitalSuggestionEvaluations ADD Kind nvarchar(10) NOT NULL CONSTRAINT DF_HospitalSuggestionEvaluations_Kind DEFAULT (N'Diagnosis');

-- the checks are widened only while they do not name the new sources yet
IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalSuggestionDecisions_Source' AND definition NOT LIKE '%''ModelOrder''%')
    ALTER TABLE dbo.HospitalSuggestionDecisions DROP CONSTRAINT CK_HospitalSuggestionDecisions_Source;
IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalSuggestionDecisions_Model' AND definition NOT LIKE '%''ModelOrder''%')
    ALTER TABLE dbo.HospitalSuggestionDecisions DROP CONSTRAINT CK_HospitalSuggestionDecisions_Model;
COMMIT TRANSACTION;
GO
-- the checks name the new columns, so they are added in their own batch, after the columns exist
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
IF OBJECT_ID('dbo.CK_HospitalSuggestionDecisions_Source','C') IS NULL
    ALTER TABLE dbo.HospitalSuggestionDecisions WITH CHECK ADD CONSTRAINT CK_HospitalSuggestionDecisions_Source
        CHECK (Source IN (N'OrderSet', N'CareGap', N'Model', N'Rule', N'ModelOrder', N'History'));
IF OBJECT_ID('dbo.CK_HospitalSuggestionDecisions_Model','C') IS NULL
    ALTER TABLE dbo.HospitalSuggestionDecisions WITH CHECK ADD CONSTRAINT CK_HospitalSuggestionDecisions_Model
        CHECK (Source NOT IN (N'Model', N'ModelOrder') OR (Evidence IS NOT NULL AND ModelVersion IS NOT NULL AND LEN(LTRIM(RTRIM(Evidence))) > 0));
IF OBJECT_ID('dbo.CK_HospitalSuggestionSettings_History','C') IS NULL
    ALTER TABLE dbo.HospitalSuggestionSettings WITH CHECK ADD CONSTRAINT CK_HospitalSuggestionSettings_History
        CHECK (HistoryMinVisits BETWEEN 5 AND 1000 AND HistorySharePct BETWEEN 1 AND 100);
IF OBJECT_ID('dbo.CK_HospitalSuggestionEvaluations_Kind','C') IS NULL
    ALTER TABLE dbo.HospitalSuggestionEvaluations WITH CHECK ADD CONSTRAINT CK_HospitalSuggestionEvaluations_Kind
        CHECK (Kind IN (N'Diagnosis', N'Order'));
GO
-- read-back: the columns and the checks are there and trusted
IF COL_LENGTH('dbo.HospitalSuggestionSettings','ModelOrdersOn') IS NULL OR COL_LENGTH('dbo.HospitalSuggestionSettings','HistoryOn') IS NULL
   OR COL_LENGTH('dbo.HospitalSuggestionSettings','HistoryMinVisits') IS NULL OR COL_LENGTH('dbo.HospitalSuggestionSettings','HistorySharePct') IS NULL
   OR COL_LENGTH('dbo.HospitalSuggestionEvaluations','Kind') IS NULL
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE is_not_trusted = 0 AND name IN ('CK_HospitalSuggestionDecisions_Source', 'CK_HospitalSuggestionDecisions_Model', 'CK_HospitalSuggestionSettings_History', 'CK_HospitalSuggestionEvaluations_Kind')) <> 4
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE name IN ('CK_HospitalSuggestionDecisions_Source', 'CK_HospitalSuggestionDecisions_Model') AND definition LIKE '%''ModelOrder''%') <> 2
    THROW 53987, 'SQL-204 did not land: a column or a check is missing or not trusted.', 1;
