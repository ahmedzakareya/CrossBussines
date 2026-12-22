-- ==========================================================================================
-- Hospital SQL-125 - watching a transfusion (assessment report, Phase A: the transfusion started with two scans, then
-- nothing was recorded). The minimum of the BCSH guideline on the administration of blood components, per bag:
-- a set before the start (within the hour), one 15 minutes after it, one after the end (within the hour), and one
-- whenever a reaction is suspected - which stops the bag.
--
--   HospitalTransfusionChecks  one set of observations for one bag (kept apart from the routine observations)
--   HospitalBloodUnits         + TransfusionEndedAt, TransfusionEndedByEmployeeId, TransfusionStopped
--
-- A new table and three columns. No data written: every bag already started stays running until it is ended.
-- Idempotent.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalBloodUnits','U') IS NULL OR OBJECT_ID('dbo.HospitalPatients','U') IS NULL
   OR COL_LENGTH('dbo.HospitalBloodUnits','TransfusedAt') IS NULL
    THROW 52700, 'Run the blood bank slices first (hospital_h41_blood_bank.sql, hospital_h207_transfusion_scan.sql).', 1;

IF OBJECT_ID('dbo.HospitalTransfusionChecks','U') IS NULL
BEGIN
    CREATE TABLE dbo.HospitalTransfusionChecks (
        ID                 int IDENTITY(1,1) NOT NULL,
        CompanyId          int            NOT NULL,
        UnitId             int            NOT NULL,
        PatientId          int            NOT NULL,
        Phase              varchar(12)    NOT NULL,
        Pulse              int            NULL,
        SystolicBp         int            NULL,
        DiastolicBp        int            NULL,
        TempC              decimal(4,1)   NULL,
        RespRate           int            NULL,
        Symptoms           varchar(120)   NULL,
        Note               nvarchar(300)  NULL,
        TakenAt            datetime2      NOT NULL,
        TakenByEmployeeId  int            NULL,
        CONSTRAINT PK_HospitalTransfusionChecks PRIMARY KEY (ID),
        CONSTRAINT FK_HospitalTransfusionChecks_Unit FOREIGN KEY (UnitId) REFERENCES dbo.HospitalBloodUnits(ID),
        CONSTRAINT FK_HospitalTransfusionChecks_Patient FOREIGN KEY (PatientId) REFERENCES dbo.HospitalPatients(ID),
        CONSTRAINT CK_HospitalTransfusionChecks_Phase CHECK (Phase IN ('Before', 'Start15', 'End', 'Reaction')),
        CONSTRAINT CK_HospitalTransfusionChecks_Reaction CHECK (Phase <> 'Reaction' OR Symptoms IS NOT NULL)
    );
    CREATE INDEX IX_HospitalTransfusionChecks_CompanyId_UnitId ON dbo.HospitalTransfusionChecks (CompanyId, UnitId);
END

IF COL_LENGTH('dbo.HospitalBloodUnits', 'TransfusionEndedAt') IS NULL
    ALTER TABLE dbo.HospitalBloodUnits ADD TransfusionEndedAt datetime2 NULL;
IF COL_LENGTH('dbo.HospitalBloodUnits', 'TransfusionEndedByEmployeeId') IS NULL
    ALTER TABLE dbo.HospitalBloodUnits ADD TransfusionEndedByEmployeeId int NULL;
IF COL_LENGTH('dbo.HospitalBloodUnits', 'TransfusionStopped') IS NULL
    ALTER TABLE dbo.HospitalBloodUnits ADD TransfusionStopped bit NOT NULL CONSTRAINT DF_HospitalBloodUnits_TransfusionStopped DEFAULT 0;

-- read back: the table with its two checks, and the three columns as written
IF OBJECT_ID('dbo.HospitalTransfusionChecks','U') IS NULL
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalTransfusionChecks') AND is_not_trusted = 0
          AND name IN ('CK_HospitalTransfusionChecks_Phase', 'CK_HospitalTransfusionChecks_Reaction')) <> 2
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id WHERE c.object_id = OBJECT_ID('dbo.HospitalTransfusionChecks')
          AND c.name = 'TempC' AND t.name = 'decimal' AND c.precision = 4 AND c.scale = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalBloodUnits') AND name = 'TransfusionEndedAt' AND is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalBloodUnits') AND name = 'TransfusionEndedByEmployeeId' AND is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalBloodUnits') AND name = 'TransfusionStopped' AND is_nullable = 0)
    THROW 52701, 'hospital_transfusion_checks.sql did not read back as written.', 1;

COMMIT TRANSACTION;
