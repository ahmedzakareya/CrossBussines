-- ==========================================================================================
-- Hospital SQL-189 - home readings from the patient portal (p136, device linking stage 1). Where the company turns
-- it on, the patient enters a home blood pressure or glucose reading on the portal; the doctor sees it on the
-- patient's vital-sign trend as its own series, labelled as home. It is never counted in a NEWS2 score.
--
--   HospitalHomeReadings     one reading the patient entered (append-only)
--   HospitalPortalSettings   + HomeReadings (off by default: every company works as before)
--                            + the plausibility limits, the oldest reading accepted and the glucose entry unit
--                              (the hospital's policy; the defaults refuse only what no home device shows)
--
-- A new table and eleven columns. No data written. Idempotent.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalPortalSettings','U') IS NULL OR OBJECT_ID('dbo.HospitalPortalAccounts','U') IS NULL
   OR OBJECT_ID('dbo.HospitalPatients','U') IS NULL
    THROW 53871, 'Run the portal slices first (hospital_h23_portal_rules.sql, hospital_h24_portal_accounts.sql).', 1;

IF OBJECT_ID('dbo.HospitalHomeReadings','U') IS NULL
BEGIN
    CREATE TABLE dbo.HospitalHomeReadings (
        ID           int IDENTITY(1,1) NOT NULL,
        CompanyId    int            NOT NULL,
        PatientId    int            NOT NULL,
        AccountId    int            NOT NULL,
        Kind         varchar(10)    NOT NULL,
        Systolic     int            NULL,
        Diastolic    int            NULL,
        Pulse        int            NULL,
        GlucoseMgDl  int            NULL,
        MealTiming   varchar(10)    NULL,
        MeasuredAt   datetime2      NOT NULL,
        Source       varchar(10)    NOT NULL,
        ClientToken  varchar(36)    NOT NULL,
        CreatedAt    datetime2      NOT NULL,
        CONSTRAINT PK_HospitalHomeReadings PRIMARY KEY (ID),
        CONSTRAINT FK_HospitalHomeReadings_Patient FOREIGN KEY (PatientId) REFERENCES dbo.HospitalPatients(ID),
        CONSTRAINT FK_HospitalHomeReadings_Account FOREIGN KEY (AccountId) REFERENCES dbo.HospitalPortalAccounts(ID),
        CONSTRAINT CK_HospitalHomeReadings_Kind CHECK (Kind IN ('bp','glucose')),
        CONSTRAINT CK_HospitalHomeReadings_Source CHECK (Source IN ('portal')),
        CONSTRAINT CK_HospitalHomeReadings_Meal CHECK (MealTiming IS NULL OR MealTiming IN ('fasting','before','after','random')),
        -- a blood pressure row carries both pressures and no glucose; a glucose row the reverse
        CONSTRAINT CK_HospitalHomeReadings_Shape CHECK (
            (Kind = 'bp' AND Systolic IS NOT NULL AND Diastolic IS NOT NULL AND Systolic > Diastolic AND GlucoseMgDl IS NULL AND MealTiming IS NULL)
         OR (Kind = 'glucose' AND GlucoseMgDl IS NOT NULL AND Systolic IS NULL AND Diastolic IS NULL AND Pulse IS NULL))
    );
    CREATE UNIQUE INDEX IX_HospitalHomeReadings_PatientId_ClientToken ON dbo.HospitalHomeReadings (PatientId, ClientToken);
    CREATE INDEX IX_HospitalHomeReadings_CompanyId_PatientId_MeasuredAt ON dbo.HospitalHomeReadings (CompanyId, PatientId, MeasuredAt);
    CREATE INDEX IX_HospitalHomeReadings_AccountId ON dbo.HospitalHomeReadings (AccountId);
END

IF COL_LENGTH('dbo.HospitalPortalSettings', 'HomeReadings') IS NULL
    ALTER TABLE dbo.HospitalPortalSettings ADD HomeReadings bit NOT NULL CONSTRAINT DF_HospitalPortalSettings_HomeReadings DEFAULT 0;
IF COL_LENGTH('dbo.HospitalPortalSettings', 'HomeSysMin') IS NULL
    ALTER TABLE dbo.HospitalPortalSettings ADD HomeSysMin int NOT NULL CONSTRAINT DF_HospitalPortalSettings_HomeSysMin DEFAULT 60;
IF COL_LENGTH('dbo.HospitalPortalSettings', 'HomeSysMax') IS NULL
    ALTER TABLE dbo.HospitalPortalSettings ADD HomeSysMax int NOT NULL CONSTRAINT DF_HospitalPortalSettings_HomeSysMax DEFAULT 260;
IF COL_LENGTH('dbo.HospitalPortalSettings', 'HomeDiaMin') IS NULL
    ALTER TABLE dbo.HospitalPortalSettings ADD HomeDiaMin int NOT NULL CONSTRAINT DF_HospitalPortalSettings_HomeDiaMin DEFAULT 30;
IF COL_LENGTH('dbo.HospitalPortalSettings', 'HomeDiaMax') IS NULL
    ALTER TABLE dbo.HospitalPortalSettings ADD HomeDiaMax int NOT NULL CONSTRAINT DF_HospitalPortalSettings_HomeDiaMax DEFAULT 160;
IF COL_LENGTH('dbo.HospitalPortalSettings', 'HomePulseMin') IS NULL
    ALTER TABLE dbo.HospitalPortalSettings ADD HomePulseMin int NOT NULL CONSTRAINT DF_HospitalPortalSettings_HomePulseMin DEFAULT 30;
IF COL_LENGTH('dbo.HospitalPortalSettings', 'HomePulseMax') IS NULL
    ALTER TABLE dbo.HospitalPortalSettings ADD HomePulseMax int NOT NULL CONSTRAINT DF_HospitalPortalSettings_HomePulseMax DEFAULT 220;
IF COL_LENGTH('dbo.HospitalPortalSettings', 'HomeGlucoseMin') IS NULL
    ALTER TABLE dbo.HospitalPortalSettings ADD HomeGlucoseMin int NOT NULL CONSTRAINT DF_HospitalPortalSettings_HomeGlucoseMin DEFAULT 20;
IF COL_LENGTH('dbo.HospitalPortalSettings', 'HomeGlucoseMax') IS NULL
    ALTER TABLE dbo.HospitalPortalSettings ADD HomeGlucoseMax int NOT NULL CONSTRAINT DF_HospitalPortalSettings_HomeGlucoseMax DEFAULT 600;
IF COL_LENGTH('dbo.HospitalPortalSettings', 'HomeMaxAgeDays') IS NULL
    ALTER TABLE dbo.HospitalPortalSettings ADD HomeMaxAgeDays int NOT NULL CONSTRAINT DF_HospitalPortalSettings_HomeMaxAgeDays DEFAULT 30;
IF COL_LENGTH('dbo.HospitalPortalSettings', 'HomeGlucoseUnit') IS NULL
    ALTER TABLE dbo.HospitalPortalSettings ADD HomeGlucoseUnit varchar(6) NOT NULL CONSTRAINT DF_HospitalPortalSettings_HomeGlucoseUnit DEFAULT 'mg/dL';

-- read back: the table with its unique token index and its shape check, and the columns as written
IF OBJECT_ID('dbo.HospitalHomeReadings','U') IS NULL
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalHomeReadings') AND name = 'IX_HospitalHomeReadings_PatientId_ClientToken' AND is_unique = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalHomeReadings') AND name = 'CK_HospitalHomeReadings_Shape' AND is_not_trusted = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id WHERE c.object_id = OBJECT_ID('dbo.HospitalHomeReadings')
          AND c.name = 'ClientToken' AND t.name = 'varchar' AND c.max_length = 36)
   OR (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalPortalSettings') AND is_nullable = 0
          AND name IN ('HomeReadings','HomeSysMin','HomeSysMax','HomeDiaMin','HomeDiaMax','HomePulseMin','HomePulseMax',
                       'HomeGlucoseMin','HomeGlucoseMax','HomeMaxAgeDays','HomeGlucoseUnit')) <> 11
    THROW 53872, 'hospital_home_readings.sql did not read back as written.', 1;

COMMIT TRANSACTION;
