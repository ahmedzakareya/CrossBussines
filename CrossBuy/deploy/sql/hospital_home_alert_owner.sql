-- ==========================================================================================
-- Hospital SQL-194 - home readings, stage 3b (p137b): who gets the alert when no doctor is known.
-- An out-of-range home reading goes to the attending doctor of an open stay, else the doctor of the
-- latest finished visit, else (new) the member of the clinical staff the portal settings name here.
-- Left empty, the task stays unassigned and the settings screen says so in red.
--
--   HospitalPortalSettings      + HomeAlertEmployeeId int NULL -> Employee (the hospital's policy)
--
-- One nullable column with its key. No data written. Idempotent.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalPortalSettings','U') IS NULL OR OBJECT_ID('dbo.Employee','U') IS NULL
   OR COL_LENGTH('dbo.HospitalPortalSettings', 'HomeAlerts') IS NULL
    THROW 53912, 'Run hospital_home_alerts.sql (SQL-193) first.', 1;

IF COL_LENGTH('dbo.HospitalPortalSettings', 'HomeAlertEmployeeId') IS NULL
    ALTER TABLE dbo.HospitalPortalSettings ADD HomeAlertEmployeeId int NULL CONSTRAINT FK_HospitalPortalSettings_HomeAlertEmployee REFERENCES dbo.Employee(ID);

-- read back: the column, nullable int, and its key to Employee
IF NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalPortalSettings') AND c.name = 'HomeAlertEmployeeId' AND t.name = 'int' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalPortalSettings_HomeAlertEmployee'
                  AND parent_object_id = OBJECT_ID('dbo.HospitalPortalSettings') AND referenced_object_id = OBJECT_ID('dbo.Employee'))
    THROW 53913, 'hospital_home_alert_owner.sql did not read back as written.', 1;

COMMIT TRANSACTION;
