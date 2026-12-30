-- ==========================================================================================
-- POS SQL-206 - the till is counted blind and closed by a manager (owner 2026-12-30, the same rule as the hospital's SQL-205:
-- the amount that should be in the drawer is seen only by the one who closes the shift). Restaurant and hypermarket.
--   PosShifts.Status                 Open -> Counted (the cashier counted; ClosingFloat holds the count) -> Closed (a manager).
--   CountedAt, CountedByEmployeeId   when and by whom the drawer was counted.
--   VarianceReason                   what the manager wrote for a difference.
--
-- Idempotent. No data written: the shifts closed before keep their rows as they are.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.PosShifts','U') IS NULL OR OBJECT_ID('dbo.Employee','U') IS NULL
    THROW 53990, 'PosShifts or Employee is missing: run the POS scripts first.', 1;

IF COL_LENGTH('dbo.PosShifts','CountedAt') IS NULL
    ALTER TABLE dbo.PosShifts ADD CountedAt datetime2 NULL;
IF COL_LENGTH('dbo.PosShifts','CountedByEmployeeId') IS NULL
    ALTER TABLE dbo.PosShifts ADD CountedByEmployeeId int NULL CONSTRAINT FK_PosShifts_CountedBy REFERENCES dbo.Employee(ID);
IF COL_LENGTH('dbo.PosShifts','VarianceReason') IS NULL
    ALTER TABLE dbo.PosShifts ADD VarianceReason nvarchar(300) NULL;
COMMIT TRANSACTION;
GO
-- the check names the new columns, so it comes in its own batch
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
IF OBJECT_ID('dbo.CK_PosShifts_Counted','C') IS NULL
    ALTER TABLE dbo.PosShifts WITH CHECK ADD CONSTRAINT CK_PosShifts_Counted
        CHECK (Status IN ('Open','Closed') OR (Status = 'Counted' AND ClosingFloat >= 0 AND ClosingFloat IS NOT NULL AND CountedAt IS NOT NULL));
GO
-- read-back
IF (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.PosShifts') AND name IN ('CountedAt','CountedByEmployeeId','VarianceReason')) <> 3
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_PosShifts_Counted' AND is_not_trusted = 0)
    THROW 53991, 'SQL-206 did not land: a column or the check is missing.', 1;
