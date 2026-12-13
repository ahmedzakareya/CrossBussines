-- ==========================================================================================
-- Dental phase 0b — a dental procedure's consumables leave the dental store when the work is done. Each procedure names
-- its kit in the existing HospitalProcedureKits (the theatre's table: a catalogue service → a bundle item with a bill of
-- materials); the dental store is a row of the existing HospitalUnitKits with Unit = 'Dental'.
--   HospitalDentalPlanLines  KitIssuedAt  datetime2 NULL  when the line's kit left the store (once; cleared by an undo,
--                                                          which brings the kit back in at the cost it left at)
--   CK_HospitalUnitKits_Unit                              + 'Dental'
-- No row is changed. Idempotent (COL_LENGTH guard; the CHECK is rebuilt only while it lacks 'Dental').
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalDentalPlanLines','U') IS NULL
    THROW 51993, 'Run hospital_h15_dental.sql first.', 1;
IF OBJECT_ID('dbo.HospitalUnitKits','U') IS NULL OR OBJECT_ID('dbo.HospitalProcedureKits','U') IS NULL
    THROW 51994, 'Run hospital_h122_unit_kits.sql and hospital_h37_theatre_kits.sql first.', 1;

IF COL_LENGTH('dbo.HospitalDentalPlanLines', 'KitIssuedAt') IS NULL
    ALTER TABLE dbo.HospitalDentalPlanLines ADD KitIssuedAt datetime2 NULL;

IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalUnitKits_Unit' AND definition NOT LIKE '%''Dental''%')
BEGIN
    ALTER TABLE dbo.HospitalUnitKits DROP CONSTRAINT CK_HospitalUnitKits_Unit;
    ALTER TABLE dbo.HospitalUnitKits WITH CHECK ADD CONSTRAINT CK_HospitalUnitKits_Unit CHECK (Unit IN ('Dialysis','Chemo','Physio','EyeOct','EyeVf','DentalOrtho','Dental'));
END

COMMIT TRANSACTION;
