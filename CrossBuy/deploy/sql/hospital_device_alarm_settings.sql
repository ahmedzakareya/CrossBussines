-- ==========================================================================================
-- Hospital SQL-142 - device alarms are sent up the line from the background as well (owner-approved 2026-12-24): a
-- monitor's alarm that nobody acknowledged reaches the attending doctor, then the on-call doctor, even when nobody is
-- signed in. Until now that ran only when the nursing station or the doctor's alerts were read. A company may turn the
-- background sending off; with no row the default is on.
--
--   HospitalDeviceAlarmSettings    one row per company: BackgroundEscalation (on/off), who changed it and when
--
-- Idempotent. No data written. No earlier table changes.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalDeviceAlarms','U') IS NULL
    THROW 53144, 'Run the device alarms slice first (hospital_device_alarms.sql).', 1;

IF OBJECT_ID('dbo.HospitalDeviceAlarmSettings','U') IS NULL
    CREATE TABLE dbo.HospitalDeviceAlarmSettings (
        CompanyId              int NOT NULL CONSTRAINT PK_HospitalDeviceAlarmSettings PRIMARY KEY,
        BackgroundEscalation   bit NOT NULL CONSTRAINT DF_HospitalDeviceAlarmSettings_Background DEFAULT (1),
        UpdatedAt              datetime2 NOT NULL,
        UpdatedByEmployeeId    int NULL
    );

-- read back: the table, its four columns and its default
IF (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalDeviceAlarmSettings')) <> 4
   OR NOT EXISTS (SELECT 1 FROM sys.default_constraints WHERE name = 'DF_HospitalDeviceAlarmSettings_Background' AND parent_object_id = OBJECT_ID('dbo.HospitalDeviceAlarmSettings'))
    THROW 53145, 'hospital_device_alarm_settings.sql did not read back as written.', 1;

COMMIT TRANSACTION;
