-- ==========================================================================================
-- Hospital SQL-131 - the structured patient handover, I-PASS (assessment report, Phase B). At the end of a shift the
-- nurse writes, for each patient, how ill the patient is (stable / under watch / unstable), the patient summary, the
-- action list and what to do if the patient worsens; a nurse of the following shift accepts it by saying back, in
-- their own words, what they took over. The ward's free handover note stays as it was.
--
--   HospitalPatientHandovers   one row per patient per shift (unique), the giver and the receiver with their times
--
-- One new table. No data written. Idempotent.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalWards','U') IS NULL OR OBJECT_ID('dbo.HospitalAdmissions','U') IS NULL OR OBJECT_ID('dbo.HospitalPatients','U') IS NULL
    THROW 52760, 'Run the ward and admission slices first (hospital_h1_facility.sql, hospital_h3_admissions.sql).', 1;

IF OBJECT_ID('dbo.HospitalPatientHandovers','U') IS NULL
BEGIN
    CREATE TABLE dbo.HospitalPatientHandovers (
        ID                    int IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalPatientHandovers PRIMARY KEY,
        CompanyId             int             NOT NULL,
        WardId                int             NOT NULL,
        AdmissionId           int             NOT NULL,
        PatientId             int             NOT NULL,
        ShiftDate             date            NOT NULL,
        Shift                 varchar(8)      NOT NULL,
        Severity              varchar(10)     NOT NULL,
        Summary               nvarchar(1000)  NOT NULL,
        Actions               nvarchar(1000)  NULL,
        Contingency           nvarchar(1000)  NULL,
        GivenAt               datetime2       NOT NULL,
        GivenByEmployeeId     int             NULL,
        AcceptedAt            datetime2       NULL,
        AcceptedByEmployeeId  int             NULL,
        Synthesis             nvarchar(500)   NULL,
        CONSTRAINT CK_HospitalPatientHandovers_Shift CHECK (Shift IN ('Day','Evening','Night')),
        CONSTRAINT CK_HospitalPatientHandovers_Severity CHECK (Severity IN ('Stable','Watcher','Unstable')),
        CONSTRAINT CK_HospitalPatientHandovers_Accepted CHECK ((AcceptedAt IS NULL AND Synthesis IS NULL) OR (AcceptedAt IS NOT NULL AND Synthesis IS NOT NULL)),
        CONSTRAINT FK_HospitalPatientHandovers_Ward FOREIGN KEY (WardId) REFERENCES dbo.HospitalWards(ID),
        CONSTRAINT FK_HospitalPatientHandovers_Admission FOREIGN KEY (AdmissionId) REFERENCES dbo.HospitalAdmissions(ID),
        CONSTRAINT FK_HospitalPatientHandovers_Patient FOREIGN KEY (PatientId) REFERENCES dbo.HospitalPatients(ID)
    );
    CREATE UNIQUE INDEX UX_HospitalPatientHandovers_Shift ON dbo.HospitalPatientHandovers (CompanyId, AdmissionId, ShiftDate, Shift);
    CREATE INDEX IX_HospitalPatientHandovers_Ward ON dbo.HospitalPatientHandovers (CompanyId, WardId, ShiftDate);
END

-- read back: the table, its three checks trusted, its keys and its two indexes
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalPatientHandovers') AND name = 'Synthesis' AND is_nullable = 1)
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalPatientHandovers') AND is_not_trusted = 0) <> 3
   OR (SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID('dbo.HospitalPatientHandovers') AND is_not_trusted = 0) <> 3
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalPatientHandovers') AND name = 'UX_HospitalPatientHandovers_Shift' AND is_unique = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalPatientHandovers') AND name = 'IX_HospitalPatientHandovers_Ward')
    THROW 52761, 'hospital_patient_handover.sql did not read back as written.', 1;

COMMIT TRANSACTION;
