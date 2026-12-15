-- ==========================================================================================
-- Dental phase 1d - the endodontic (root canal) record of a tooth.
--
--   HospitalDentalEndoRecords   one root canal treatment of one tooth, across its visits: the pulpal and periapical
--                               diagnosis (AAE terms), the plan line it carries out, its state (Open, Obturated,
--                               Abandoned), how it was obturated (method, sealer, when) and the note.
--   HospitalDentalEndoCanals    each canal of that treatment: its name (MB, MB2, DB, P ...), the working length in mm
--                               to a named reference point, how the length was found (apex locator, radiograph or
--                               both), the master apical file (ISO size and taper), and whether it is filled.
--
-- Domains are CHECKed on the columns themselves (codes compared under Latin1_General_BIN, so a lower-case value is
-- refused even though the database collation is case-insensitive). One open treatment per tooth of a patient
-- (filtered unique index), one row per canal of a treatment (unique index). New tables only: no existing row is read
-- or written. A missing parent table THROWs 51891 before anything; everything is read back at the end (THROW 51892
-- rolls the whole change back).
-- LOCK_TIMEOUT: a schema lock not granted within 60 s raises 1222 and XACT_ABORT rolls everything back.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 60000;

IF OBJECT_ID(N'dbo.HospitalPatients', N'U') IS NULL OR OBJECT_ID(N'dbo.HospitalDentalPlanLines', N'U') IS NULL
    THROW 51891, 'HospitalPatients or HospitalDentalPlanLines is missing: apply the hospital and dental slices first, then run this again.', 1;

BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.HospitalDentalEndoRecords', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.HospitalDentalEndoRecords
    (
        ID                   int IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalDentalEndoRecords PRIMARY KEY,
        CompanyId            int            NOT NULL,
        PatientId            int            NOT NULL CONSTRAINT FK_HospitalDentalEndoRecords_Patient REFERENCES dbo.HospitalPatients (ID),
        Tooth                tinyint        NOT NULL,
        PlanLineId           int            NULL CONSTRAINT FK_HospitalDentalEndoRecords_PlanLine REFERENCES dbo.HospitalDentalPlanLines (ID),
        PractitionerId       int            NULL,
        PulpDiagnosis        varchar(30)    NOT NULL,
        PeriapicalDiagnosis  varchar(40)    NOT NULL,
        Status               varchar(12)    NOT NULL CONSTRAINT DF_HospitalDentalEndoRecords_Status DEFAULT ('Open'),
        ObturationMethod     varchar(24)    NULL,
        Sealer               nvarchar(60)   NULL,
        ObturatedAt          datetime2      NULL,
        ClosedReason         nvarchar(300)  NULL,
        Note                 nvarchar(1000) NULL,
        OpenedAt             datetime2      NOT NULL,
        OpenedByEmployeeId   int            NOT NULL,
        UpdatedAt            datetime2      NULL,
        UpdatedByEmployeeId  int            NULL,
        CONSTRAINT CK_HospitalDentalEndoRecords_Tooth CHECK ((Tooth BETWEEN 11 AND 48 AND Tooth % 10 BETWEEN 1 AND 8 AND Tooth / 10 BETWEEN 1 AND 4)
                                                          OR (Tooth BETWEEN 51 AND 85 AND Tooth % 10 BETWEEN 1 AND 5 AND Tooth / 10 BETWEEN 5 AND 8)),
        CONSTRAINT CK_HospitalDentalEndoRecords_Pulp CHECK (PulpDiagnosis COLLATE Latin1_General_BIN IN ('Normal', 'ReversiblePulpitis', 'SymptomaticIrreversible', 'AsymptomaticIrreversible', 'Necrosis', 'PreviouslyTreated', 'PreviouslyInitiated')),
        CONSTRAINT CK_HospitalDentalEndoRecords_Periapical CHECK (PeriapicalDiagnosis COLLATE Latin1_General_BIN IN ('Normal', 'SymptomaticApicalPeriodontitis', 'AsymptomaticApicalPeriodontitis', 'ChronicApicalAbscess', 'AcuteApicalAbscess', 'CondensingOsteitis')),
        CONSTRAINT CK_HospitalDentalEndoRecords_Status CHECK (Status COLLATE Latin1_General_BIN IN ('Open', 'Obturated', 'Abandoned')),
        CONSTRAINT CK_HospitalDentalEndoRecords_Method CHECK (ObturationMethod IS NULL OR ObturationMethod COLLATE Latin1_General_BIN IN ('LateralCondensation', 'WarmVertical', 'SingleCone', 'CarrierBased', 'ContinuousWave')),
        -- an obturated treatment says how and when; an abandoned one says why; an open one has neither
        CONSTRAINT CK_HospitalDentalEndoRecords_State CHECK (
               (Status = 'Open' AND ObturatedAt IS NULL AND ObturationMethod IS NULL AND ClosedReason IS NULL)
            OR (Status = 'Obturated' AND ObturatedAt IS NOT NULL AND ObturationMethod IS NOT NULL)
            OR (Status = 'Abandoned' AND ObturatedAt IS NULL AND ClosedReason IS NOT NULL))
    );
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_HospitalDentalEndoRecords_OpenTooth' AND object_id = OBJECT_ID(N'dbo.HospitalDentalEndoRecords'))
    EXEC(N'CREATE UNIQUE INDEX UX_HospitalDentalEndoRecords_OpenTooth ON dbo.HospitalDentalEndoRecords (CompanyId, PatientId, Tooth) WHERE Status = ''Open''');
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_HospitalDentalEndoRecords_Patient' AND object_id = OBJECT_ID(N'dbo.HospitalDentalEndoRecords'))
    CREATE INDEX IX_HospitalDentalEndoRecords_Patient ON dbo.HospitalDentalEndoRecords (CompanyId, PatientId, Tooth);

IF OBJECT_ID(N'dbo.HospitalDentalEndoCanals', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.HospitalDentalEndoCanals
    (
        ID                    int IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalDentalEndoCanals PRIMARY KEY,
        CompanyId             int           NOT NULL,
        RecordId              int           NOT NULL CONSTRAINT FK_HospitalDentalEndoCanals_Record REFERENCES dbo.HospitalDentalEndoRecords (ID),
        Canal                 varchar(4)    NOT NULL,
        WorkingLength         decimal(4,1)  NULL,
        ReferencePoint        nvarchar(30)  NULL,
        LengthBy              varchar(12)   NULL,
        FileSize              smallint      NULL,
        Taper                 tinyint       NULL,
        Obturated             bit           NOT NULL CONSTRAINT DF_HospitalDentalEndoCanals_Obturated DEFAULT (0),
        RecordedAt            datetime2     NOT NULL,
        RecordedByEmployeeId  int           NOT NULL,
        CONSTRAINT CK_HospitalDentalEndoCanals_Canal CHECK (Canal COLLATE Latin1_General_BIN IN ('MB', 'MB2', 'DB', 'P', 'M', 'ML', 'D', 'DL', 'B', 'L', 'C')),
        CONSTRAINT CK_HospitalDentalEndoCanals_Length CHECK (WorkingLength IS NULL OR WorkingLength BETWEEN 5.0 AND 35.0),
        CONSTRAINT CK_HospitalDentalEndoCanals_LengthBy CHECK (LengthBy IS NULL OR LengthBy COLLATE Latin1_General_BIN IN ('ApexLocator', 'Radiograph', 'Both')),
        CONSTRAINT CK_HospitalDentalEndoCanals_File CHECK (FileSize IS NULL OR FileSize IN (6, 8, 10, 15, 20, 25, 30, 35, 40, 45, 50, 55, 60, 70, 80, 90, 100, 110, 120, 130, 140)),
        CONSTRAINT CK_HospitalDentalEndoCanals_Taper CHECK (Taper IS NULL OR Taper IN (2, 4, 6, 8, 10)),
        -- a filled canal has its length and its master file
        CONSTRAINT CK_HospitalDentalEndoCanals_Filled CHECK (Obturated = 0 OR (WorkingLength IS NOT NULL AND FileSize IS NOT NULL))
    );
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_HospitalDentalEndoCanals_RecordCanal' AND object_id = OBJECT_ID(N'dbo.HospitalDentalEndoCanals'))
    CREATE UNIQUE INDEX UX_HospitalDentalEndoCanals_RecordCanal ON dbo.HospitalDentalEndoCanals (RecordId, Canal);

-- read-back: both tables, their 12 CHECKs (6 each) trusted and enabled, the 3 indexes (the open-tooth one unique and filtered)
IF OBJECT_ID(N'dbo.HospitalDentalEndoRecords', N'U') IS NULL OR OBJECT_ID(N'dbo.HospitalDentalEndoCanals', N'U') IS NULL
   OR (SELECT COUNT(*) FROM sys.check_constraints
        WHERE parent_object_id IN (OBJECT_ID(N'dbo.HospitalDentalEndoRecords'), OBJECT_ID(N'dbo.HospitalDentalEndoCanals'))
          AND name LIKE N'CK_HospitalDentalEndo%' AND is_not_trusted = 0 AND is_disabled = 0) <> 12
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_HospitalDentalEndoRecords_OpenTooth' AND object_id = OBJECT_ID(N'dbo.HospitalDentalEndoRecords') AND is_unique = 1 AND has_filter = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_HospitalDentalEndoRecords_Patient' AND object_id = OBJECT_ID(N'dbo.HospitalDentalEndoRecords'))
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_HospitalDentalEndoCanals_RecordCanal' AND object_id = OBJECT_ID(N'dbo.HospitalDentalEndoCanals') AND is_unique = 1)
    THROW 51892, 'Dental phase 1d did not land whole (a table, a CHECK or an index is missing, untrusted or disabled); everything was rolled back.', 1;

COMMIT TRANSACTION;
