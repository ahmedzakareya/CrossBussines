-- ==========================================================================================
-- Dental phase 3a - the dentist's share of dental work, on the doctors' fee statements (H19).
--
--   HospitalFeeRules.DeductLabCost        a percent rule may take the share AFTER the lab's cost of the work
--                                          (crowns, bridges, dentures); 0 = on what was collected, as before
--   HospitalFeeStatementLines.LabCost     the lab cost deducted on that statement line (NULL = none)
--
-- The dental work itself needs no column: a done plan line already names its bill line (H53) and its dentist
-- (the line's provider, else the plan's dentist); an ortho instalment names its bill line (H167) and the case's
-- dentist. The statement reads those.
--
-- Additive, idempotent. Each table is guarded on its own; a missing one is skipped. Read sys.columns afterwards:
-- a clean exit alone does not prove every column landed.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalFeeRules','U') IS NOT NULL AND COL_LENGTH('dbo.HospitalFeeRules','DeductLabCost') IS NULL
    ALTER TABLE dbo.HospitalFeeRules ADD DeductLabCost bit NOT NULL CONSTRAINT DF_HospitalFeeRules_DeductLabCost DEFAULT(0);

IF OBJECT_ID('dbo.HospitalFeeStatementLines','U') IS NOT NULL AND COL_LENGTH('dbo.HospitalFeeStatementLines','LabCost') IS NULL
    ALTER TABLE dbo.HospitalFeeStatementLines ADD LabCost decimal(18,3) NULL;

COMMIT TRANSACTION;
