-- ==========================================================================================
-- Hospital SQL-197 - the code status (D1 of the downtime pack, Primary 2026-12-28): whether the patient is to be
-- resuscitated, recorded by a doctor and shown wherever the patient is cared for, on screen and on the downtime paper.
--
--   HospitalCodeStatuses         one row per decision, never changed: the status (a code), the limits when it is
--                                Limited, who it was decided with, the reason, the doctor and the time. The patient's
--                                code status is the latest row. A trigger refuses any change and any delete; the one
--                                way through is a patient merge, which moves a row to the surviving file (PatientId only)
--                                inside its own transaction, under the session key cb.hospital.merge.
--   HospitalCodeStatusSettings   one row per company: the days after which a decision is due for review (0 = never),
--                                whether a patient with none recorded shows "not recorded", and whether the first
--                                decision needs a reason too. No row = the defaults (0, shown, no).
--
-- Idempotent. No data written. No earlier table changes.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalPatients','U') IS NULL OR OBJECT_ID('dbo.Employee','U') IS NULL
    THROW 53950, 'Run the hospital slices first: HospitalPatients or Employee is missing.', 1;

IF OBJECT_ID('dbo.HospitalCodeStatuses','U') IS NULL
    CREATE TABLE dbo.HospitalCodeStatuses (
        ID                   int IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalCodeStatuses PRIMARY KEY,
        CompanyId            int NOT NULL,
        PatientId            int NOT NULL,
        Status               varchar(10) NOT NULL,
        Limits               nvarchar(500) NULL,
        DecidedWith          varchar(10) NOT NULL,
        Reason               nvarchar(500) NULL,
        SetByEmployeeId      int NOT NULL,
        SetAt                datetime2 NOT NULL
    );

IF OBJECT_ID('dbo.FK_HospitalCodeStatuses_Patient','F') IS NULL
    ALTER TABLE dbo.HospitalCodeStatuses WITH CHECK ADD CONSTRAINT FK_HospitalCodeStatuses_Patient
        FOREIGN KEY (PatientId) REFERENCES dbo.HospitalPatients (ID);
IF OBJECT_ID('dbo.FK_HospitalCodeStatuses_SetBy','F') IS NULL
    ALTER TABLE dbo.HospitalCodeStatuses WITH CHECK ADD CONSTRAINT FK_HospitalCodeStatuses_SetBy
        FOREIGN KEY (SetByEmployeeId) REFERENCES dbo.Employee (ID);

IF OBJECT_ID('dbo.CK_HospitalCodeStatuses_Status','C') IS NULL
    ALTER TABLE dbo.HospitalCodeStatuses WITH CHECK ADD CONSTRAINT CK_HospitalCodeStatuses_Status
        CHECK (Status COLLATE Latin1_General_BIN2 IN ('Full', 'DNR', 'DNI', 'DNR_DNI', 'Limited'));
IF OBJECT_ID('dbo.CK_HospitalCodeStatuses_DecidedWith','C') IS NULL
    ALTER TABLE dbo.HospitalCodeStatuses WITH CHECK ADD CONSTRAINT CK_HospitalCodeStatuses_DecidedWith
        CHECK (DecidedWith COLLATE Latin1_General_BIN2 IN ('Patient', 'Family', 'Proxy', 'Team'));
-- the codes are exact (BIN2: a case-insensitive database would take 'dnr'). Limited says what is and is not done; the other statuses say it by themselves
IF OBJECT_ID('dbo.CK_HospitalCodeStatuses_LimitsWhenLimited','C') IS NULL
    ALTER TABLE dbo.HospitalCodeStatuses WITH CHECK ADD CONSTRAINT CK_HospitalCodeStatuses_LimitsWhenLimited
        CHECK ((Status = 'Limited' AND LEN(LTRIM(RTRIM(ISNULL(Limits, N'')))) > 0) OR (Status <> 'Limited' AND Limits IS NULL));

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalCodeStatuses') AND name = 'IX_HospitalCodeStatuses_CompanyId_PatientId_SetAt')
    CREATE INDEX IX_HospitalCodeStatuses_CompanyId_PatientId_SetAt ON dbo.HospitalCodeStatuses (CompanyId, PatientId, SetAt) INCLUDE (Status);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalCodeStatuses') AND name = 'IX_HospitalCodeStatuses_PatientId')
    CREATE INDEX IX_HospitalCodeStatuses_PatientId ON dbo.HospitalCodeStatuses (PatientId);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalCodeStatuses') AND name = 'IX_HospitalCodeStatuses_SetByEmployeeId')
    CREATE INDEX IX_HospitalCodeStatuses_SetByEmployeeId ON dbo.HospitalCodeStatuses (SetByEmployeeId);

-- written once: no change and no delete. A patient merge (HospitalPatientMergeService) moves a row to the surviving
-- file inside its transaction with the session key set; even then only PatientId may differ.
EXEC(N'CREATE OR ALTER TRIGGER dbo.TR_HospitalCodeStatuses_WrittenOnce ON dbo.HospitalCodeStatuses AFTER UPDATE, DELETE AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS (SELECT 1 FROM deleted) RETURN;
    IF NOT EXISTS (SELECT 1 FROM inserted)
        THROW 51795, ''A code status is never deleted: record a new one.'', 1;
    IF ISNULL(CAST(SESSION_CONTEXT(N''cb.hospital.merge'') AS nvarchar(10)), N'''') <> N''merge''
       OR EXISTS (SELECT ID, CompanyId, Status, Limits, DecidedWith, Reason, SetByEmployeeId, SetAt FROM inserted
                  EXCEPT SELECT ID, CompanyId, Status, Limits, DecidedWith, Reason, SetByEmployeeId, SetAt FROM deleted)
        THROW 51795, ''A code status is never changed: record a new one. Only a patient merge moves it to the surviving file.'', 1;
END;');

IF OBJECT_ID('dbo.HospitalCodeStatusSettings','U') IS NULL
    CREATE TABLE dbo.HospitalCodeStatusSettings (
        CompanyId            int NOT NULL CONSTRAINT PK_HospitalCodeStatusSettings PRIMARY KEY,
        ReviewDays           int NOT NULL,
        NotRecordedShows     bit NOT NULL,
        ReasonOnFirst        bit NOT NULL,
        UpdatedAt            datetime2 NOT NULL,
        UpdatedByEmployeeId  int NULL
    );

IF OBJECT_ID('dbo.CK_HospitalCodeStatusSettings_ReviewDays','C') IS NULL
    ALTER TABLE dbo.HospitalCodeStatusSettings WITH CHECK ADD CONSTRAINT CK_HospitalCodeStatusSettings_ReviewDays
        CHECK (ReviewDays BETWEEN 0 AND 365);

-- read back: both tables with their columns, every check and key trusted, and the trigger enabled
IF (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalCodeStatuses')) <> 9
   OR (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalCodeStatusSettings')) <> 6
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalCodeStatuses')
        AND name IN ('CK_HospitalCodeStatuses_Status', 'CK_HospitalCodeStatuses_DecidedWith', 'CK_HospitalCodeStatuses_LimitsWhenLimited')
        AND is_not_trusted = 0 AND is_disabled = 0) <> 3
   OR (SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID('dbo.HospitalCodeStatuses')
        AND name IN ('FK_HospitalCodeStatuses_Patient', 'FK_HospitalCodeStatuses_SetBy') AND is_not_trusted = 0 AND is_disabled = 0) <> 2
   OR NOT EXISTS (SELECT 1 FROM sys.triggers WHERE parent_id = OBJECT_ID('dbo.HospitalCodeStatuses')
        AND name = 'TR_HospitalCodeStatuses_WrittenOnce' AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalCodeStatusSettings')
        AND name = 'CK_HospitalCodeStatusSettings_ReviewDays' AND is_not_trusted = 0 AND is_disabled = 0)
    THROW 53951, 'hospital_code_status.sql did not read back as written.', 1;

COMMIT TRANSACTION;
