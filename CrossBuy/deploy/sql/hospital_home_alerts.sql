-- ==========================================================================================
-- Hospital SQL-193 - home readings, stage 3 (p137): alert limits. A home reading outside the patient's limits
-- creates ONE task a day for the patient's care team (through the Tasks system); the patient is told their
-- team was told. The limits are the doctor's for one patient, or else the company's defaults. Never NEWS2.
--
--   HospitalHomeReadingLimits   one patient's alert limits, set by a doctor on the patient's trend
--   HospitalPortalSettings      + HomeAlerts (on by default: it acts only where home readings are on)
--                               + the default alert limits (the hospital's policy, mg/dL for blood sugar)
--
-- A new table and nine columns. No data written. Idempotent.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalPortalSettings','U') IS NULL OR OBJECT_ID('dbo.HospitalPatients','U') IS NULL
   OR COL_LENGTH('dbo.HospitalPortalSettings', 'HomeReadings') IS NULL
    THROW 53910, 'Run hospital_home_readings.sql (SQL-189) first.', 1;

IF OBJECT_ID('dbo.HospitalHomeReadingLimits','U') IS NULL
BEGIN
    CREATE TABLE dbo.HospitalHomeReadingLimits (
        ID               int IDENTITY(1,1) NOT NULL,
        CompanyId        int        NOT NULL,
        PatientId        int        NOT NULL,
        SysLow           int        NOT NULL,
        SysHigh          int        NOT NULL,
        DiaLow           int        NOT NULL,
        DiaHigh          int        NOT NULL,
        PulseLow         int        NOT NULL,
        PulseHigh        int        NOT NULL,
        GlucoseLow       int        NOT NULL,
        GlucoseHigh      int        NOT NULL,
        SetByEmployeeId  int        NULL,
        SetAt            datetime2  NOT NULL,
        CONSTRAINT PK_HospitalHomeReadingLimits PRIMARY KEY (ID),
        CONSTRAINT FK_HospitalHomeReadingLimits_Patient FOREIGN KEY (PatientId) REFERENCES dbo.HospitalPatients(ID),
        -- each lower limit is below its upper one
        CONSTRAINT CK_HospitalHomeReadingLimits_Order CHECK (SysLow < SysHigh AND DiaLow < DiaHigh AND PulseLow < PulseHigh AND GlucoseLow < GlucoseHigh)
    );
    CREATE UNIQUE INDEX IX_HospitalHomeReadingLimits_CompanyId_PatientId ON dbo.HospitalHomeReadingLimits (CompanyId, PatientId);
    CREATE INDEX IX_HospitalHomeReadingLimits_PatientId ON dbo.HospitalHomeReadingLimits (PatientId);
END

IF COL_LENGTH('dbo.HospitalPortalSettings', 'HomeAlerts') IS NULL
    ALTER TABLE dbo.HospitalPortalSettings ADD HomeAlerts bit NOT NULL CONSTRAINT DF_HospitalPortalSettings_HomeAlerts DEFAULT 1;
IF COL_LENGTH('dbo.HospitalPortalSettings', 'HomeAlertSysLow') IS NULL
    ALTER TABLE dbo.HospitalPortalSettings ADD HomeAlertSysLow int NOT NULL CONSTRAINT DF_HospitalPortalSettings_HomeAlertSysLow DEFAULT 90;
IF COL_LENGTH('dbo.HospitalPortalSettings', 'HomeAlertSysHigh') IS NULL
    ALTER TABLE dbo.HospitalPortalSettings ADD HomeAlertSysHigh int NOT NULL CONSTRAINT DF_HospitalPortalSettings_HomeAlertSysHigh DEFAULT 160;
IF COL_LENGTH('dbo.HospitalPortalSettings', 'HomeAlertDiaLow') IS NULL
    ALTER TABLE dbo.HospitalPortalSettings ADD HomeAlertDiaLow int NOT NULL CONSTRAINT DF_HospitalPortalSettings_HomeAlertDiaLow DEFAULT 50;
IF COL_LENGTH('dbo.HospitalPortalSettings', 'HomeAlertDiaHigh') IS NULL
    ALTER TABLE dbo.HospitalPortalSettings ADD HomeAlertDiaHigh int NOT NULL CONSTRAINT DF_HospitalPortalSettings_HomeAlertDiaHigh DEFAULT 100;
IF COL_LENGTH('dbo.HospitalPortalSettings', 'HomeAlertPulseLow') IS NULL
    ALTER TABLE dbo.HospitalPortalSettings ADD HomeAlertPulseLow int NOT NULL CONSTRAINT DF_HospitalPortalSettings_HomeAlertPulseLow DEFAULT 45;
IF COL_LENGTH('dbo.HospitalPortalSettings', 'HomeAlertPulseHigh') IS NULL
    ALTER TABLE dbo.HospitalPortalSettings ADD HomeAlertPulseHigh int NOT NULL CONSTRAINT DF_HospitalPortalSettings_HomeAlertPulseHigh DEFAULT 120;
IF COL_LENGTH('dbo.HospitalPortalSettings', 'HomeAlertGlucoseLow') IS NULL
    ALTER TABLE dbo.HospitalPortalSettings ADD HomeAlertGlucoseLow int NOT NULL CONSTRAINT DF_HospitalPortalSettings_HomeAlertGlucoseLow DEFAULT 70;
IF COL_LENGTH('dbo.HospitalPortalSettings', 'HomeAlertGlucoseHigh') IS NULL
    ALTER TABLE dbo.HospitalPortalSettings ADD HomeAlertGlucoseHigh int NOT NULL CONSTRAINT DF_HospitalPortalSettings_HomeAlertGlucoseHigh DEFAULT 300;

-- read back: the table with its one-per-patient index and its order check, and the columns as written
IF OBJECT_ID('dbo.HospitalHomeReadingLimits','U') IS NULL
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalHomeReadingLimits') AND name = 'IX_HospitalHomeReadingLimits_CompanyId_PatientId' AND is_unique = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalHomeReadingLimits') AND name = 'CK_HospitalHomeReadingLimits_Order' AND is_not_trusted = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID('dbo.HospitalHomeReadingLimits') AND name = 'FK_HospitalHomeReadingLimits_Patient' AND is_not_trusted = 0)
   OR (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalPortalSettings') AND is_nullable = 0
          AND name IN ('HomeAlerts','HomeAlertSysLow','HomeAlertSysHigh','HomeAlertDiaLow','HomeAlertDiaHigh',
                       'HomeAlertPulseLow','HomeAlertPulseHigh','HomeAlertGlucoseLow','HomeAlertGlucoseHigh')) <> 9
    THROW 53911, 'hospital_home_alerts.sql did not read back as written.', 1;

COMMIT TRANSACTION;
