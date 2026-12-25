-- ==========================================================================================
-- Hospital SQL-164 - the SNOMED CT import table holds two kinds of import, structure only (sg53, Primary 2026-12-25, item 3c).
-- SQL-162's HospitalSnomedImports was the allergen pairs' import. The diagnosis catalogue's import (ICD-10 -> SNOMED CT) uses
-- the same table, file record and apply-once flow, told apart by its kind:
--
--   HospitalSnomedImports.Kind  varchar(10) NOT NULL DEFAULT 'pairs', CK_HospitalSnomedImports_Kind ('pairs' or 'dx')
--
-- The rows already there are pairs' imports: the NOT NULL column's default fills them as it is added, no data step. MUST LAND with the code that
-- maps Kind (sg53): that model reads the column, so every read of the table fails without this slice.
--
-- Idempotent: the column is added only when missing, with its default and its check (added with the column: trusted); the
-- read-back THROWs if the column is missing or of another length, or the default or the check is missing, untrusted or disabled.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalSnomedImports','U') IS NULL
    THROW 53597, 'Run hospital_snomed_import.sql (SQL-162) first.', 1;

IF COL_LENGTH('dbo.HospitalSnomedImports', 'Kind') IS NULL
    ALTER TABLE dbo.HospitalSnomedImports ADD Kind varchar(10) NOT NULL
        CONSTRAINT DF_HospitalSnomedImports_Kind DEFAULT ('pairs')
        CONSTRAINT CK_HospitalSnomedImports_Kind CHECK (Kind IN ('pairs', 'dx'));

-- read back: the column at 10 bytes, its default and its check trusted and enabled
IF COL_LENGTH('dbo.HospitalSnomedImports', 'Kind') <> 10
   OR NOT EXISTS (SELECT 1 FROM sys.default_constraints WHERE name = 'DF_HospitalSnomedImports_Kind' AND parent_object_id = OBJECT_ID('dbo.HospitalSnomedImports'))
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalSnomedImports_Kind' AND is_not_trusted = 0 AND is_disabled = 0)
    THROW 53598, 'hospital_snomed_import_kind.sql did not read back as written.', 1;

COMMIT TRANSACTION;
