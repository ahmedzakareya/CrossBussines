-- ==========================================================================================
-- Hospital SQL-154 - a continuous infusion order has no dose hours.
-- SQL-148 made a continuous intravenous order carry its rate (RateMlH), and the order is saved with no dose hours: the
-- infusion runs at its rate and the nurse starts it. The medication orders' first check (H14) still asked every order
-- that is not "as needed" for its hours, so writing any continuous infusion failed. The check now allows one more kind:
-- a scheduled order with no hours when it carries a rate. Everything else is as before.
--
--   HospitalMedOrders  CK_HospitalMedOrders_Schedule
--      before: (AsNeeded = 1 AND Hours IS NULL) OR (AsNeeded = 0 AND Hours IS NOT NULL AND Hours <> '')
--      after:  the same, OR (AsNeeded = 0 AND Hours IS NULL AND RateMlH IS NOT NULL)
--
-- Idempotent. No data written.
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

IF OBJECT_ID('dbo.HospitalMedOrders','U') IS NULL OR COL_LENGTH('dbo.HospitalMedOrders','RateMlH') IS NULL
    THROW 53560, 'Run the medication orders slice and hospital_iv_rate.sql (SQL-148) first.', 1;

-- replaced only while it is still the first one (it does not name the rate yet)
IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalMedOrders_Schedule' AND parent_object_id = OBJECT_ID('dbo.HospitalMedOrders')
           AND definition NOT LIKE '%RateMlH%')
    ALTER TABLE dbo.HospitalMedOrders DROP CONSTRAINT CK_HospitalMedOrders_Schedule;

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalMedOrders_Schedule')
    EXEC(N'ALTER TABLE dbo.HospitalMedOrders WITH CHECK ADD CONSTRAINT CK_HospitalMedOrders_Schedule CHECK (
        (AsNeeded = 1 AND Hours IS NULL)
     OR (AsNeeded = 0 AND Hours IS NOT NULL AND Hours <> N'''')
     OR (AsNeeded = 0 AND Hours IS NULL AND RateMlH IS NOT NULL))');

-- read back: the check, trusted, naming the rate
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalMedOrders_Schedule' AND parent_object_id = OBJECT_ID('dbo.HospitalMedOrders')
               AND is_not_trusted = 0 AND is_disabled = 0 AND definition LIKE '%RateMlH%')
    THROW 53561, 'hospital_infusion_schedule.sql did not read back as written.', 1;

COMMIT TRANSACTION;
