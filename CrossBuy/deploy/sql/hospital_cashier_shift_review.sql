-- ==========================================================================================
-- Hospital SQL-205 - the cashier counts blind, the supervisor closes (owner 2026-12-30: the amount that should be in the
-- drawer is seen only by the supervisor who closes the shift).
--   HospitalCashierShifts.Status       Open -> Counted (the cashier counted) -> Closed (a supervisor), or Recount (a supervisor
--                                      asked for the count again) -> Counted.
--   CountedAt, CountedByEmployeeId     when and by whom the drawer was counted last.
--   RecountNote                        why the supervisor asked for the count again.
--   ClosedByEmployeeId, VarianceReason who closed the shift, and the reason they wrote for a difference.
--   LeftInDrawer, HandoverToEmployeeId what stays in the drawer, and the employee who takes it; the rest goes to the treasury.
--   TakenFromShiftId, FloatVariance    the shift this drawer was taken from, and the gap between what was left in it and what
--                                      the new cashier counted.
--   HospitalShiftCounts                every count of every drawer, as it was entered.
--
-- Idempotent. No data written: the shifts closed before keep their rows as they are.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalCashierShifts','U') IS NULL OR OBJECT_ID('dbo.Employee','U') IS NULL
    THROW 53988, 'Run hospital_h6_billing.sql first.', 1;

IF COL_LENGTH('dbo.HospitalCashierShifts','CountedAt') IS NULL
    ALTER TABLE dbo.HospitalCashierShifts ADD CountedAt datetime2 NULL;
IF COL_LENGTH('dbo.HospitalCashierShifts','CountedByEmployeeId') IS NULL
    ALTER TABLE dbo.HospitalCashierShifts ADD CountedByEmployeeId int NULL CONSTRAINT FK_HospitalCashierShifts_CountedBy REFERENCES dbo.Employee(ID);
IF COL_LENGTH('dbo.HospitalCashierShifts','RecountNote') IS NULL
    ALTER TABLE dbo.HospitalCashierShifts ADD RecountNote nvarchar(300) NULL;
IF COL_LENGTH('dbo.HospitalCashierShifts','ClosedByEmployeeId') IS NULL
    ALTER TABLE dbo.HospitalCashierShifts ADD ClosedByEmployeeId int NULL CONSTRAINT FK_HospitalCashierShifts_ClosedBy REFERENCES dbo.Employee(ID);
IF COL_LENGTH('dbo.HospitalCashierShifts','VarianceReason') IS NULL
    ALTER TABLE dbo.HospitalCashierShifts ADD VarianceReason nvarchar(300) NULL;
IF COL_LENGTH('dbo.HospitalCashierShifts','LeftInDrawer') IS NULL
    ALTER TABLE dbo.HospitalCashierShifts ADD LeftInDrawer decimal(18,4) NULL;
IF COL_LENGTH('dbo.HospitalCashierShifts','HandoverToEmployeeId') IS NULL
    ALTER TABLE dbo.HospitalCashierShifts ADD HandoverToEmployeeId int NULL CONSTRAINT FK_HospitalCashierShifts_HandoverTo REFERENCES dbo.Employee(ID);
IF COL_LENGTH('dbo.HospitalCashierShifts','TakenFromShiftId') IS NULL
    ALTER TABLE dbo.HospitalCashierShifts ADD TakenFromShiftId int NULL CONSTRAINT FK_HospitalCashierShifts_TakenFrom REFERENCES dbo.HospitalCashierShifts(ID);
IF COL_LENGTH('dbo.HospitalCashierShifts','FloatVariance') IS NULL
    ALTER TABLE dbo.HospitalCashierShifts ADD FloatVariance decimal(18,4) NULL;

-- the status check is widened only while it does not name the new states
IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalCashierShifts_Status' AND definition NOT LIKE '%''Recount''%')
    ALTER TABLE dbo.HospitalCashierShifts DROP CONSTRAINT CK_HospitalCashierShifts_Status;

IF OBJECT_ID('dbo.HospitalShiftCounts','U') IS NULL
BEGIN
    CREATE TABLE dbo.HospitalShiftCounts (
        ID                  int IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalShiftCounts PRIMARY KEY,
        CompanyId           int            NOT NULL,
        ShiftId             int            NOT NULL CONSTRAINT FK_HospitalShiftCounts_Shift REFERENCES dbo.HospitalCashierShifts(ID),
        Kind                nvarchar(20)   NOT NULL,
        Counted             decimal(18,4)  NOT NULL,
        CountJson           nvarchar(2000) NOT NULL,
        Note                nvarchar(300)  NULL,
        At                  datetime2      NOT NULL,
        ByEmployeeId        int            NOT NULL CONSTRAINT FK_HospitalShiftCounts_By REFERENCES dbo.Employee(ID),
        CONSTRAINT CK_HospitalShiftCounts_Kind CHECK (Kind IN ('Cashier','Recount','Supervisor')),
        CONSTRAINT CK_HospitalShiftCounts_Counted CHECK (Counted >= 0)
    );
    CREATE INDEX IX_HospitalShiftCounts_Shift ON dbo.HospitalShiftCounts (CompanyId, ShiftId);
END
COMMIT TRANSACTION;
GO
-- the checks and the index name the new columns, so they come in their own batch
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
IF OBJECT_ID('dbo.CK_HospitalCashierShifts_Status','C') IS NULL
    ALTER TABLE dbo.HospitalCashierShifts WITH CHECK ADD CONSTRAINT CK_HospitalCashierShifts_Status
        CHECK (Status IN ('Open','Counted','Recount','Closed'));
IF OBJECT_ID('dbo.CK_HospitalCashierShifts_Counted','C') IS NULL
    ALTER TABLE dbo.HospitalCashierShifts WITH CHECK ADD CONSTRAINT CK_HospitalCashierShifts_Counted
        CHECK (Status IN ('Open','Recount') OR CountedCash IS NOT NULL);
IF OBJECT_ID('dbo.CK_HospitalCashierShifts_Left','C') IS NULL
    ALTER TABLE dbo.HospitalCashierShifts WITH CHECK ADD CONSTRAINT CK_HospitalCashierShifts_Left
        CHECK (LeftInDrawer IS NULL OR LeftInDrawer = 0 OR (LeftInDrawer > 0 AND LeftInDrawer <= CountedCash AND HandoverToEmployeeId IS NOT NULL));
-- a drawer is taken once
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_HospitalCashierShifts_TakenFrom')
    CREATE UNIQUE INDEX UX_HospitalCashierShifts_TakenFrom ON dbo.HospitalCashierShifts (TakenFromShiftId) WHERE TakenFromShiftId IS NOT NULL;
GO
-- read-back
IF (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalCashierShifts') AND name IN
        ('CountedAt','CountedByEmployeeId','RecountNote','ClosedByEmployeeId','VarianceReason','LeftInDrawer','HandoverToEmployeeId','TakenFromShiftId','FloatVariance')) <> 9
   OR OBJECT_ID('dbo.HospitalShiftCounts','U') IS NULL
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE is_not_trusted = 0 AND name IN ('CK_HospitalCashierShifts_Status','CK_HospitalCashierShifts_Counted','CK_HospitalCashierShifts_Left','CK_HospitalShiftCounts_Kind','CK_HospitalShiftCounts_Counted')) <> 5
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalCashierShifts_Status' AND definition LIKE '%''Recount''%')
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_HospitalCashierShifts_TakenFrom' AND is_unique = 1)
    THROW 53989, 'SQL-205 did not land: a column, the counts table, a check or the index is missing.', 1;
