-- ==========================================================================================
-- Hospital SQL-181 - sg99: cash is taken in the coins a drawer holds.
--
-- A bill computed to the fils (KWD 1.686) could not be paid in coins when the smallest coin is 0.005, so the drawer was
-- counted short or over at the end of every shift. Each currency now names its smallest coin; where the hospital turns
-- cash rounding on, cash that settles a bill pays what is due rounded to that coin, and the difference posts to its own
-- account in the same receipt entry. Card and transfer stay exact. The till's count is unchanged (it counts the coins).
--
--   Currencies               + CashStep decimal(19,4) NULL   (the smallest coin; NULL = cash is taken exact)
--                            CK_Currencies_CashStep: NULL or above zero
--                            seeded where empty from the coins the till is counted in: KWD 0.005, JOD 0.05,
--                            SAR, AED and EGP 0.25 (any other currency stays NULL)
--   HospitalBillingSettings  + RoundCash bit NOT NULL DF_HospitalBillingSettings_RoundCash 0 (off: as before)
--                            + CashRoundingAccountId int NULL   (no key, as every account column of this table)
--                            CK_HospitalBillingSettings_RoundCash: off, or on with its account
--   HospitalPayments         + Rounding decimal(18,4) NULL   (what rounding settled besides the cash; NULL = none)
--                            CK_HospitalPayments_Rounding: NULL or not zero
--
-- Blast radius: three existing tables, four new columns (one NOT NULL with a default, so every company reads as off), one
-- default and three trusted checks. No key, no index, no trigger. Data written: CashStep on the five named currencies
-- where it is NULL - read by nothing until a module turns rounding on. Idempotent. Needs hospital_h6_billing.sql first.
-- Guard error 53703; read-back error 53704.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.Currencies','U') IS NULL OR OBJECT_ID('dbo.HospitalBillingSettings','U') IS NULL OR OBJECT_ID('dbo.HospitalPayments','U') IS NULL
    THROW 53703, 'Run the hospital billing slice (billing settings and payments) first.', 1;

-- 1. the smallest coin of a currency
IF COL_LENGTH('dbo.Currencies','CashStep') IS NULL
    ALTER TABLE dbo.Currencies ADD CashStep decimal(19,4) NULL;
-- 2. the hospital's switch and its own account
IF COL_LENGTH('dbo.HospitalBillingSettings','RoundCash') IS NULL
    ALTER TABLE dbo.HospitalBillingSettings ADD RoundCash bit NOT NULL CONSTRAINT DF_HospitalBillingSettings_RoundCash DEFAULT (0);
IF COL_LENGTH('dbo.HospitalBillingSettings','CashRoundingAccountId') IS NULL
    ALTER TABLE dbo.HospitalBillingSettings ADD CashRoundingAccountId int NULL;
-- 3. what a payment's rounding settled
IF COL_LENGTH('dbo.HospitalPayments','Rounding') IS NULL
    ALTER TABLE dbo.HospitalPayments ADD Rounding decimal(18,4) NULL;
-- the statements below name the columns added above, so they are compiled after them
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_Currencies_CashStep')
    EXEC sp_executesql N'ALTER TABLE dbo.Currencies WITH CHECK ADD CONSTRAINT CK_Currencies_CashStep CHECK (CashStep IS NULL OR CashStep > 0)';
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalBillingSettings_RoundCash')
    EXEC sp_executesql N'ALTER TABLE dbo.HospitalBillingSettings WITH CHECK ADD CONSTRAINT CK_HospitalBillingSettings_RoundCash CHECK (RoundCash = 0 OR CashRoundingAccountId IS NOT NULL)';
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalPayments_Rounding')
    EXEC sp_executesql N'ALTER TABLE dbo.HospitalPayments WITH CHECK ADD CONSTRAINT CK_HospitalPayments_Rounding CHECK (Rounding IS NULL OR Rounding <> 0)';
-- 4. the seed: the smallest coin the till is counted in (CashRounding.Coins), only where none is set
EXEC sp_executesql N'UPDATE dbo.Currencies SET CashStep = CASE Code WHEN N''KWD'' THEN 0.005 WHEN N''JOD'' THEN 0.05 ELSE 0.25 END
    WHERE CashStep IS NULL AND Code IN (N''KWD'', N''JOD'', N''SAR'', N''AED'', N''EGP'')';

-- read back: what was written is what is there
IF NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.Currencies') AND c.name = 'CashStep' AND t.name = 'decimal' AND c.precision = 19 AND c.scale = 4 AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalBillingSettings') AND c.name = 'RoundCash' AND t.name = 'bit' AND c.is_nullable = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalBillingSettings') AND c.name = 'CashRoundingAccountId' AND t.name = 'int' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalPayments') AND c.name = 'Rounding' AND t.name = 'decimal' AND c.precision = 18 AND c.scale = 4 AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.default_constraints WHERE name = 'DF_HospitalBillingSettings_RoundCash')
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_Currencies_CashStep' AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalBillingSettings_RoundCash' AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalPayments_Rounding' AND is_not_trusted = 0 AND is_disabled = 0)
    THROW 53704, 'hospital_cash_rounding.sql did not read back as written.', 1;
COMMIT TRANSACTION;
