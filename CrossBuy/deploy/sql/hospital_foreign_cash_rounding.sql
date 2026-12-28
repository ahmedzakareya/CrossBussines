-- ==========================================================================================
-- Hospital SQL-198 - sg114: cash on a foreign-currency bill is taken in that currency's coins.
--
-- sg99 rounded cash to the smallest coin only on bills in the facility's currency; a foreign-currency bill (paid in its
-- own currency after it is closed) was taken exact. Now cash that settles a foreign bill pays what is due rounded to the
-- smallest coin of the bill's currency (Currencies.CashStep, the setting on the Currencies screen; a currency with none
-- is still taken exact). The rounding is posted at the day's rate to the same cash rounding account, in the same receipt
-- entry. A payment keeps its rounding in the bill's currency (Rounding, as sg99) and, new here, in the facility's
-- currency, so the shift can show it in the currency the drawer is counted in.
--
--   HospitalPayments  + BaseRounding decimal(18,4) NULL   (Rounding at the day's rate; NULL on a facility-currency bill
--                                                          and when there is no rounding)
--                     CK_HospitalPayments_BaseRounding: NULL, or set with Rounding and BaseAmount (a foreign payment)
--
-- Blast radius: one existing table, one new nullable column, one trusted check (every existing row has it NULL). No key,
-- no index, no trigger, no data written. Idempotent. Needs hospital_cash_rounding.sql (SQL-181) first.
-- Guard error 53960; read-back error 53961.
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

IF OBJECT_ID('dbo.HospitalPayments','U') IS NULL OR COL_LENGTH('dbo.HospitalPayments','Rounding') IS NULL OR COL_LENGTH('dbo.HospitalPayments','BaseAmount') IS NULL
    THROW 53960, 'Run the hospital cash rounding slice (hospital_cash_rounding.sql) first.', 1;

-- 1. a foreign payment's rounding in the facility's currency
IF COL_LENGTH('dbo.HospitalPayments','BaseRounding') IS NULL
    ALTER TABLE dbo.HospitalPayments ADD BaseRounding decimal(18,4) NULL;
-- the statement below names the column added above, so it is compiled after it
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalPayments_BaseRounding')
    EXEC sp_executesql N'ALTER TABLE dbo.HospitalPayments WITH CHECK ADD CONSTRAINT CK_HospitalPayments_BaseRounding
        CHECK (BaseRounding IS NULL OR (Rounding IS NOT NULL AND BaseAmount IS NOT NULL))';

-- read back: what was written is what is there
IF NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalPayments') AND c.name = 'BaseRounding' AND t.name = 'decimal' AND c.precision = 18 AND c.scale = 4 AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalPayments_BaseRounding' AND parent_object_id = OBJECT_ID('dbo.HospitalPayments') AND is_not_trusted = 0 AND is_disabled = 0)
    THROW 53961, 'hospital_foreign_cash_rounding.sql did not read back as written.', 1;
COMMIT TRANSACTION;
