-- ==========================================================================================
-- Hospital SQL-122 - the cash limit (owner 2026-12-20: the limit follows the country and is a setting, never a
-- constant): the most a bill takes in cash in all, and a patient's deposits in one day, in the facility's
-- currency. Kuwait limits a health facility to 10 KWD in cash (Ministerial Decision 110/2026); the settings screen
-- names that limit for a company in Kuwait, and the company sets it.
--
--   HospitalBillingSettings.CashLimit  decimal(18,3) NULL  (NULL: no limit, as before; never negative)
--
-- One nullable column and its check. No data written: every company keeps no limit until it sets one. Idempotent.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalBillingSettings','U') IS NULL
    THROW 52680, 'Run the hospital billing slice first.', 1;

IF COL_LENGTH('dbo.HospitalBillingSettings','CashLimit') IS NULL
    ALTER TABLE dbo.HospitalBillingSettings ADD CashLimit decimal(18,3) NULL;

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalBillingSettings_CashLimit')
    EXEC(N'ALTER TABLE dbo.HospitalBillingSettings WITH CHECK ADD CONSTRAINT CK_HospitalBillingSettings_CashLimit CHECK (CashLimit IS NULL OR CashLimit >= 0)');

-- read back: the column as written, nullable, and its trusted check
IF NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalBillingSettings') AND c.name = 'CashLimit'
                 AND t.name = 'decimal' AND c.precision = 18 AND c.scale = 3 AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalBillingSettings_CashLimit' AND is_not_trusted = 0)
    THROW 52681, 'hospital_cash_limit.sql did not read back as written.', 1;

COMMIT TRANSACTION;
