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
-- A canal belongs to its treatment's company: the canal's key is (CompanyId, RecordId) against the treatment's
-- UNIQUE (CompanyId, ID), so a canal of another company than its treatment cannot be written (the company filter would
-- otherwise hide it from the treatment's own company, and the record would read as if that canal was never treated).
-- PractitionerId names a HospitalPractitioners row, as in the other dental tables, and stays NULL-able by decision: a
-- treatment may be opened before its clinician is named (the screen does not ask for one).
-- The state CHECK: a filled (Obturated) treatment PERMITS a sealer (it normally records one); only an open or an
-- abandoned one forbids it.
-- Run with sqlcmd -I (QUOTED_IDENTIFIER ON): the open-tooth index is filtered. The application's SqlClient defaults
-- already write filtered indexes on this database (JournalEntries, Notifications, BusinessEvents, TaskItems).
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

IF OBJECT_ID(N'dbo.HospitalPatients', N'U') IS NULL OR OBJECT_ID(N'dbo.HospitalDentalPlanLines', N'U') IS NULL OR OBJECT_ID(N'dbo.HospitalPractitioners', N'U') IS NULL
    THROW 51891, 'HospitalPatients, HospitalDentalPlanLines or HospitalPractitioners is missing: apply the hospital and dental slices first, then run this again.', 1;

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
        PractitionerId       int            NULL CONSTRAINT FK_HospitalDentalEndoRecords_Practitioner REFERENCES dbo.HospitalPractitioners (ID),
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
        -- the key a canal names: a canal is of its treatment's company
        CONSTRAINT UQ_HospitalDentalEndoRecords_Company_ID UNIQUE (CompanyId, ID),
        CONSTRAINT CK_HospitalDentalEndoRecords_Tooth CHECK ((Tooth BETWEEN 11 AND 48 AND Tooth % 10 BETWEEN 1 AND 8 AND Tooth / 10 BETWEEN 1 AND 4)
                                                          OR (Tooth BETWEEN 51 AND 85 AND Tooth % 10 BETWEEN 1 AND 5 AND Tooth / 10 BETWEEN 5 AND 8)),
        CONSTRAINT CK_HospitalDentalEndoRecords_Pulp CHECK (PulpDiagnosis COLLATE Latin1_General_BIN IN ('Normal', 'ReversiblePulpitis', 'SymptomaticIrreversible', 'AsymptomaticIrreversible', 'Necrosis', 'PreviouslyTreated', 'PreviouslyInitiated')),
        CONSTRAINT CK_HospitalDentalEndoRecords_Periapical CHECK (PeriapicalDiagnosis COLLATE Latin1_General_BIN IN ('Normal', 'SymptomaticApicalPeriodontitis', 'AsymptomaticApicalPeriodontitis', 'ChronicApicalAbscess', 'AcuteApicalAbscess', 'CondensingOsteitis')),
        CONSTRAINT CK_HospitalDentalEndoRecords_Status CHECK (Status COLLATE Latin1_General_BIN IN ('Open', 'Obturated', 'Abandoned')),
        CONSTRAINT CK_HospitalDentalEndoRecords_Method CHECK (ObturationMethod IS NULL OR ObturationMethod COLLATE Latin1_General_BIN IN ('LateralCondensation', 'WarmVertical', 'SingleCone', 'CarrierBased', 'ContinuousWave')),
        -- an obturated treatment says how and when, and no reason to stop; an abandoned one says why, and nothing of a
        -- filling; an open one has neither
        CONSTRAINT CK_HospitalDentalEndoRecords_State CHECK (
               (Status = 'Open' AND ObturatedAt IS NULL AND ObturationMethod IS NULL AND Sealer IS NULL AND ClosedReason IS NULL)
            OR (Status = 'Obturated' AND ObturatedAt IS NOT NULL AND ObturationMethod IS NOT NULL AND ClosedReason IS NULL)
            OR (Status = 'Abandoned' AND ObturatedAt IS NULL AND ObturationMethod IS NULL AND Sealer IS NULL AND ClosedReason IS NOT NULL))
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
        RecordId              int           NOT NULL,
        Canal                 varchar(4)    NOT NULL,
        WorkingLength         decimal(4,1)  NULL,
        ReferencePoint        nvarchar(30)  NULL,
        LengthBy              varchar(12)   NULL,
        FileSize              smallint      NULL,
        Taper                 tinyint       NULL,
        Obturated             bit           NOT NULL CONSTRAINT DF_HospitalDentalEndoCanals_Obturated DEFAULT (0),
        RecordedAt            datetime2     NOT NULL,
        RecordedByEmployeeId  int           NOT NULL,
        -- the canal's treatment, in the canal's own company
        CONSTRAINT FK_HospitalDentalEndoCanals_Record FOREIGN KEY (CompanyId, RecordId) REFERENCES dbo.HospitalDentalEndoRecords (CompanyId, ID),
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

-- read-back: both tables, their 12 CHECKs (6 each) trusted and enabled, the 3 indexes (the open-tooth one unique and filtered),
-- the (CompanyId, ID) key, and the canal's key on exactly (CompanyId, RecordId), trusted and enabled
IF OBJECT_ID(N'dbo.HospitalDentalEndoRecords', N'U') IS NULL OR OBJECT_ID(N'dbo.HospitalDentalEndoCanals', N'U') IS NULL
   OR (SELECT COUNT(*) FROM sys.check_constraints
        WHERE parent_object_id IN (OBJECT_ID(N'dbo.HospitalDentalEndoRecords'), OBJECT_ID(N'dbo.HospitalDentalEndoCanals'))
          AND name LIKE N'CK_HospitalDentalEndo%' AND is_not_trusted = 0 AND is_disabled = 0) <> 12
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_HospitalDentalEndoRecords_OpenTooth' AND object_id = OBJECT_ID(N'dbo.HospitalDentalEndoRecords') AND is_unique = 1 AND has_filter = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_HospitalDentalEndoRecords_Patient' AND object_id = OBJECT_ID(N'dbo.HospitalDentalEndoRecords'))
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_HospitalDentalEndoCanals_RecordCanal' AND object_id = OBJECT_ID(N'dbo.HospitalDentalEndoCanals') AND is_unique = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = N'UQ_HospitalDentalEndoRecords_Company_ID' AND parent_object_id = OBJECT_ID(N'dbo.HospitalDentalEndoRecords') AND type = 'UQ')
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys fk WHERE fk.name = N'FK_HospitalDentalEndoCanals_Record' AND fk.parent_object_id = OBJECT_ID(N'dbo.HospitalDentalEndoCanals')
                    AND fk.referenced_object_id = OBJECT_ID(N'dbo.HospitalDentalEndoRecords') AND fk.is_not_trusted = 0 AND fk.is_disabled = 0
                    AND (SELECT COUNT(*) FROM sys.foreign_key_columns c WHERE c.constraint_object_id = fk.object_id) = 2
                    AND EXISTS (SELECT 1 FROM sys.foreign_key_columns c WHERE c.constraint_object_id = fk.object_id AND COL_NAME(c.parent_object_id, c.parent_column_id) = N'CompanyId' AND COL_NAME(c.referenced_object_id, c.referenced_column_id) = N'CompanyId')
                    AND EXISTS (SELECT 1 FROM sys.foreign_key_columns c WHERE c.constraint_object_id = fk.object_id AND COL_NAME(c.parent_object_id, c.parent_column_id) = N'RecordId' AND COL_NAME(c.referenced_object_id, c.referenced_column_id) = N'ID'))
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_HospitalDentalEndoRecords_Practitioner' AND parent_object_id = OBJECT_ID(N'dbo.HospitalDentalEndoRecords') AND is_not_trusted = 0 AND is_disabled = 0)
    THROW 51892, 'Dental phase 1d did not land whole (a table, a CHECK, an index or a key is missing, untrusted, disabled or on the wrong columns); everything was rolled back.', 1;

COMMIT TRANSACTION;
