-- ==========================================================================================
-- Hospital SQL-144 - the early warning score fits the patient (the second review's first item): a child under 16 is
-- scored on Bedside PEWS by age band, a woman pregnant or within 42 days of a birth is read on the obstetric chart
-- (MEOWS: red and yellow readings), everyone else on NEWS2 as before. The scale a set was read on is kept with it,
-- with the three things PEWS reads that NEWS2 does not, and the MEOWS counts.
--
--   HospitalObservations  + Scale (NEWS2/PEWS/MEOWS; NULL = a set kept before this slice, read on NEWS2)
--                         + CapRefillSlow, RespEffort, OxygenFlow (PEWS)   + MeowsRed, MeowsYellow (MEOWS)
--
-- Idempotent. No data written: earlier sets keep NULL and stay NEWS2. Only new, nullable columns.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalObservations','U') IS NULL
    THROW 53146, 'Run the ward observations slice first (hospital_h71_observations.sql).', 1;

IF COL_LENGTH('dbo.HospitalObservations','Scale') IS NULL         ALTER TABLE dbo.HospitalObservations ADD Scale nvarchar(6) NULL;
IF COL_LENGTH('dbo.HospitalObservations','CapRefillSlow') IS NULL ALTER TABLE dbo.HospitalObservations ADD CapRefillSlow bit NULL;
IF COL_LENGTH('dbo.HospitalObservations','RespEffort') IS NULL    ALTER TABLE dbo.HospitalObservations ADD RespEffort nvarchar(10) NULL;
IF COL_LENGTH('dbo.HospitalObservations','OxygenFlow') IS NULL    ALTER TABLE dbo.HospitalObservations ADD OxygenFlow nvarchar(6) NULL;
IF COL_LENGTH('dbo.HospitalObservations','MeowsRed') IS NULL      ALTER TABLE dbo.HospitalObservations ADD MeowsRed int NULL;
IF COL_LENGTH('dbo.HospitalObservations','MeowsYellow') IS NULL   ALTER TABLE dbo.HospitalObservations ADD MeowsYellow int NULL;

-- the checks name columns added above, so they are compiled after them
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalObservations_Scale')
    EXEC sp_executesql N'ALTER TABLE dbo.HospitalObservations WITH CHECK ADD CONSTRAINT CK_HospitalObservations_Scale CHECK (Scale IS NULL OR Scale IN (''NEWS2'', ''PEWS'', ''MEOWS''))';
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalObservations_RespEffort')
    EXEC sp_executesql N'ALTER TABLE dbo.HospitalObservations WITH CHECK ADD CONSTRAINT CK_HospitalObservations_RespEffort CHECK (RespEffort IS NULL OR RespEffort IN (''Normal'', ''Mild'', ''Moderate'', ''Severe''))';
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalObservations_OxygenFlow')
    EXEC sp_executesql N'ALTER TABLE dbo.HospitalObservations WITH CHECK ADD CONSTRAINT CK_HospitalObservations_OxygenFlow CHECK (OxygenFlow IS NULL OR OxygenFlow IN (''None'', ''Low'', ''High''))';
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalObservations_Meows')
    EXEC sp_executesql N'ALTER TABLE dbo.HospitalObservations WITH CHECK ADD CONSTRAINT CK_HospitalObservations_Meows CHECK ((MeowsRed IS NULL OR MeowsRed BETWEEN 0 AND 7) AND (MeowsYellow IS NULL OR MeowsYellow BETWEEN 0 AND 7))';

-- read back: the six columns and their four trusted checks
IF (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalObservations')
        AND name IN ('Scale', 'CapRefillSlow', 'RespEffort', 'OxygenFlow', 'MeowsRed', 'MeowsYellow') AND is_nullable = 1) <> 6
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalObservations') AND is_not_trusted = 0
        AND name IN ('CK_HospitalObservations_Scale', 'CK_HospitalObservations_RespEffort', 'CK_HospitalObservations_OxygenFlow', 'CK_HospitalObservations_Meows')) <> 4
    THROW 53147, 'hospital_early_warning_scales.sql did not read back as written.', 1;

COMMIT TRANSACTION;
