-- ==========================================================================================
-- Hospital SQL-138 - the English text of a drug's restriction. A restricted or non-formulary medicine carries who
-- may prescribe it, or why it is off the list (RestrictionNote, H133). It had one language: an English screen showed
-- the Arabic note. RestrictionNoteEn is its English twin; a screen reads the note of its own language and falls back
-- to the other when that one is empty.
--
--   HospitalDrugs.RestrictionNoteEn     nvarchar(300) NULL
--
-- Additive, nullable, idempotent. No data written.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalDrugs','U') IS NULL OR COL_LENGTH('dbo.HospitalDrugs','RestrictionNote') IS NULL
    THROW 53140, 'Run the drug master slice first (hospital_h133_drug_master.sql).', 1;

IF COL_LENGTH('dbo.HospitalDrugs','RestrictionNoteEn') IS NULL
    ALTER TABLE dbo.HospitalDrugs ADD RestrictionNoteEn nvarchar(300) NULL;

-- read back: the column is there, nvarchar(300), nullable
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalDrugs') AND name = 'RestrictionNoteEn'
               AND TYPE_NAME(user_type_id) = 'nvarchar' AND max_length = 600 AND is_nullable = 1)
    THROW 53141, 'hospital_drug_restriction_en.sql did not read back as written.', 1;

COMMIT TRANSACTION;
