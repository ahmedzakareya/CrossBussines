-- ==========================================================================================
-- Hospital SQL-177 - the anaesthesia chart keeps the respiratory rate and the temperature (p125 B3).
-- The owner's second review: device linking.
--
-- A theatre monitor sends the respiratory rate and the temperature with the pulse, the pressure, SpO2 and EtCO2. The
-- anaesthesia chart's readings entry kept only the last four, so a reading taken from the monitor lost the other two
-- without a word. The chart now keeps all six, typed by hand or taken from the monitor:
--
--   HospitalAnaesthesiaEntries  + RespRate int          NULL  (breaths a minute, 0 to 80)
--                               + TempC    decimal(4,1) NULL  (degrees Celsius, 30.0 to 45.0)
--
-- The ranges are the ward's (the NEWS2 refusal the chart already applies), held by two checks.
-- Blast radius: two nullable columns on one existing table, two checks over them; every existing row is NULL in both,
-- so the checks are trusted at once. No data written. Idempotent. Needs H202 (hospital_h202_anaesthesia.sql) first.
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

IF OBJECT_ID('dbo.HospitalAnaesthesiaEntries','U') IS NULL
    THROW 53617, 'Run hospital_h202_anaesthesia.sql first.', 1;

IF COL_LENGTH('dbo.HospitalAnaesthesiaEntries','RespRate') IS NULL ALTER TABLE dbo.HospitalAnaesthesiaEntries ADD RespRate int NULL;
IF COL_LENGTH('dbo.HospitalAnaesthesiaEntries','TempC') IS NULL ALTER TABLE dbo.HospitalAnaesthesiaEntries ADD TempC decimal(4,1) NULL;

-- the checks name the columns added above, so they are compiled after them
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalAnaesthesiaEntries_RespRate')
    EXEC sp_executesql N'ALTER TABLE dbo.HospitalAnaesthesiaEntries WITH CHECK ADD CONSTRAINT CK_HospitalAnaesthesiaEntries_RespRate CHECK (RespRate IS NULL OR RespRate BETWEEN 0 AND 80)';
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalAnaesthesiaEntries_TempC')
    EXEC sp_executesql N'ALTER TABLE dbo.HospitalAnaesthesiaEntries WITH CHECK ADD CONSTRAINT CK_HospitalAnaesthesiaEntries_TempC CHECK (TempC IS NULL OR TempC BETWEEN 30.0 AND 45.0)';

-- read back: both columns with their types, both checks trusted
IF NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalAnaesthesiaEntries') AND c.name = 'RespRate' AND t.name = 'int' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalAnaesthesiaEntries') AND c.name = 'TempC' AND t.name = 'decimal' AND c.precision = 4 AND c.scale = 1 AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalAnaesthesiaEntries_RespRate' AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalAnaesthesiaEntries_TempC' AND is_not_trusted = 0 AND is_disabled = 0)
    THROW 53618, 'hospital_anaesthesia_vitals.sql did not read back as written.', 1;

COMMIT TRANSACTION;
