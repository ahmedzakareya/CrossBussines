-- ==========================================================================================
-- Hospital SQL-143 - the owner's second hospital review (2026-12-24): two settings-sized changes.
--
-- 1. No cash at all above the cash limit. SQL-122 holds a bill's cash to the company's limit and lets the rest be paid
--    by card. A company may instead refuse any cash on a bill whose total is above the limit. Off by default: every
--    company keeps the SQL-122 rule until it switches this on.
--      HospitalBillingSettings.NoCashAboveLimit      bit NOT NULL, default 0
--
-- 2. A pharmacist's approval of an interacting pair. A pair with no approval still warns and still stops an order;
--    the screen and the alert say that no pharmacist has approved it yet.
--      HospitalDrugInteractions.ApprovedAt            datetime2 NULL
--      HospitalDrugInteractions.ApprovedByEmployeeId  int NULL
--
-- Additive and idempotent. No data written: existing pairs read as awaiting approval until a pharmacist approves them.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF COL_LENGTH('dbo.HospitalBillingSettings','CashLimit') IS NULL
    THROW 53420, 'Run the cash limit slice first (SQL-122).', 1;
IF OBJECT_ID('dbo.HospitalDrugInteractions','U') IS NULL
    THROW 53420, 'Run the drug safety slice first (hospital_h73_drug_safety.sql).', 1;

IF COL_LENGTH('dbo.HospitalBillingSettings','NoCashAboveLimit') IS NULL
    ALTER TABLE dbo.HospitalBillingSettings ADD NoCashAboveLimit bit NOT NULL
        CONSTRAINT DF_HospitalBillingSettings_NoCashAboveLimit DEFAULT (0);

IF COL_LENGTH('dbo.HospitalDrugInteractions','ApprovedAt') IS NULL
    ALTER TABLE dbo.HospitalDrugInteractions ADD ApprovedAt datetime2 NULL;
IF COL_LENGTH('dbo.HospitalDrugInteractions','ApprovedByEmployeeId') IS NULL
    ALTER TABLE dbo.HospitalDrugInteractions ADD ApprovedByEmployeeId int NULL;

-- read back: each column as written
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalBillingSettings') AND name = 'NoCashAboveLimit'
               AND TYPE_NAME(user_type_id) = 'bit' AND is_nullable = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.default_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalBillingSettings')
               AND name = 'DF_HospitalBillingSettings_NoCashAboveLimit' AND definition = '((0))')
   OR NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalDrugInteractions') AND name = 'ApprovedAt'
               AND TYPE_NAME(user_type_id) = 'datetime2' AND is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalDrugInteractions') AND name = 'ApprovedByEmployeeId'
               AND TYPE_NAME(user_type_id) = 'int' AND is_nullable = 1)
    THROW 53421, 'hospital_cash_ban_and_interaction_approval.sql did not read back as written.', 1;

COMMIT TRANSACTION;
