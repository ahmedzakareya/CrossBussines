-- ==========================================================================================
-- Hospital SQL-196 - sg112: the free revisit (case eight).
--
-- A patient who came back three hours later to hear his results was charged the full consultation again: there was no
-- way to say «مراجعة مجانية خلال N يومًا». A company now sets a window in calendar days (and whether any doctor of the
-- department counts, or only the same one); a consultation service may set its own window. A visit signed within the
-- window of a PAID consultation is charged its consultation at 0, once per paid visit, and the 0 line names the paid
-- bill it came from:
--
--   HospitalBillingSettings  + FreeRevisitDays      int NOT NULL DEFAULT 0   (0 = off, the default: every visit is charged)
--                            + FreeRevisitAnyDoctor bit NOT NULL DEFAULT 0   (off: only the same doctor's visit counts)
--                            CK_HospitalBillingSettings_FreeRevisitDays: 0 to 365
--   HospitalServices         + FreeRevisitDays      int NULL   (NULL = the company's window; 0 = never free for this service)
--                            CK_HospitalServices_FreeRevisitDays: NULL or 0 to 365
--   HospitalBillLines        + FreeRevisitOfBillId  int NULL   (the paid bill a 0 consultation is the free revisit of)
--                            FK_HospitalBillLines_FreeRevisitOfBill -> HospitalBills(ID)
--
-- Blast radius: three existing tables, four new columns (two NOT NULL with a default of 0, so every company stays off and
-- nothing changes until a manager turns it on), two defaults, two checks and one key, all trusted. No index, no trigger.
-- No data written beyond the defaults. Idempotent. Needs the hospital billing slice (hospital_h6_billing.sql) first.
-- Guard error 54002; read-back error 54003.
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

IF OBJECT_ID('dbo.HospitalBillingSettings','U') IS NULL OR OBJECT_ID('dbo.HospitalServices','U') IS NULL
   OR OBJECT_ID('dbo.HospitalBillLines','U') IS NULL OR OBJECT_ID('dbo.HospitalBills','U') IS NULL
    THROW 54002, 'Run the hospital billing slice (billing settings, services, bills and bill lines) first.', 1;

-- 1. the company's window, off by default
IF COL_LENGTH('dbo.HospitalBillingSettings','FreeRevisitDays') IS NULL
    ALTER TABLE dbo.HospitalBillingSettings ADD FreeRevisitDays int NOT NULL CONSTRAINT DF_HospitalBillingSettings_FreeRevisitDays DEFAULT 0;
IF COL_LENGTH('dbo.HospitalBillingSettings','FreeRevisitAnyDoctor') IS NULL
    ALTER TABLE dbo.HospitalBillingSettings ADD FreeRevisitAnyDoctor bit NOT NULL CONSTRAINT DF_HospitalBillingSettings_FreeRevisitAnyDoctor DEFAULT 0;
-- 2. a consultation service's own window
IF COL_LENGTH('dbo.HospitalServices','FreeRevisitDays') IS NULL
    ALTER TABLE dbo.HospitalServices ADD FreeRevisitDays int NULL;
-- 3. the paid bill a free revisit came from
IF COL_LENGTH('dbo.HospitalBillLines','FreeRevisitOfBillId') IS NULL
    ALTER TABLE dbo.HospitalBillLines ADD FreeRevisitOfBillId int NULL;
-- the statements below name the columns added above, so they are compiled after them
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalBillingSettings_FreeRevisitDays')
    EXEC sp_executesql N'ALTER TABLE dbo.HospitalBillingSettings WITH CHECK ADD CONSTRAINT CK_HospitalBillingSettings_FreeRevisitDays CHECK (FreeRevisitDays BETWEEN 0 AND 365)';
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalServices_FreeRevisitDays')
    EXEC sp_executesql N'ALTER TABLE dbo.HospitalServices WITH CHECK ADD CONSTRAINT CK_HospitalServices_FreeRevisitDays CHECK (FreeRevisitDays IS NULL OR FreeRevisitDays BETWEEN 0 AND 365)';
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalBillLines_FreeRevisitOfBill')
    EXEC sp_executesql N'ALTER TABLE dbo.HospitalBillLines WITH CHECK ADD CONSTRAINT FK_HospitalBillLines_FreeRevisitOfBill FOREIGN KEY (FreeRevisitOfBillId) REFERENCES dbo.HospitalBills(ID)';

-- read back: what was written is what is there
IF NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalBillingSettings') AND c.name = 'FreeRevisitDays' AND t.name = 'int' AND c.is_nullable = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalBillingSettings') AND c.name = 'FreeRevisitAnyDoctor' AND t.name = 'bit' AND c.is_nullable = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalServices') AND c.name = 'FreeRevisitDays' AND t.name = 'int' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalBillLines') AND c.name = 'FreeRevisitOfBillId' AND t.name = 'int' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.default_constraints WHERE name = 'DF_HospitalBillingSettings_FreeRevisitDays' AND definition LIKE '%0%')
   OR NOT EXISTS (SELECT 1 FROM sys.default_constraints WHERE name = 'DF_HospitalBillingSettings_FreeRevisitAnyDoctor' AND definition LIKE '%0%')
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalBillingSettings_FreeRevisitDays' AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalServices_FreeRevisitDays' AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalBillLines_FreeRevisitOfBill' AND is_not_trusted = 0 AND is_disabled = 0)
    THROW 54003, 'hospital_free_revisit.sql did not read back as written.', 1;
COMMIT TRANSACTION;
