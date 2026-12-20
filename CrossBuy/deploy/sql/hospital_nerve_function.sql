-- ==========================================================================================
-- Hospital SQL-117 - nerve function test (Sudoscan; owner 2026-12-20): the electrochemical skin conductance of each
-- hand and each foot, requested by a doctor, read by the device (HL7 over HTTPS or MLLP) or typed from its printout,
-- and signed by the doctor with the grade the system works out.
--
--   HospitalNerveStudies    (new)
--   HospitalInterfaces      Kind may be 'NerveResults'
--
-- New table and a widened CHECK only. Idempotent.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalPatients','U') IS NULL
    THROW 52630, 'Run the hospital slices first.', 1;
IF OBJECT_ID('dbo.HospitalInterfaces','U') IS NULL
    THROW 52631, 'Run the hospital interface slice first.', 1;

IF OBJECT_ID('dbo.HospitalNerveStudies','U') IS NULL
BEGIN
    CREATE TABLE dbo.HospitalNerveStudies (
        ID int IDENTITY(1,1) NOT NULL,
        CompanyId int NOT NULL,
        StudyNo nvarchar(20) NOT NULL,
        PatientId int NOT NULL,
        Indication nvarchar(500) NOT NULL,
        Status nvarchar(10) NOT NULL,
        RequestedAt datetime2 NOT NULL,
        RequestedByEmployeeId int NULL,
        HandLeft decimal(5,1) NULL,
        HandRight decimal(5,1) NULL,
        FootLeft decimal(5,1) NULL,
        FootRight decimal(5,1) NULL,
        CanRisk int NULL,
        Grade nvarchar(10) NULL,
        Interpretation nvarchar(2000) NULL,
        ReportedAt datetime2 NULL,
        ReportedByEmployeeId int NULL,
        DeviceName nvarchar(60) NULL,
        DeviceInterpretation nvarchar(1000) NULL,
        DeviceReadAt datetime2 NULL,
        CONSTRAINT PK_HospitalNerveStudies PRIMARY KEY (ID),
        CONSTRAINT FK_HospitalNerveStudies_Patient FOREIGN KEY (PatientId) REFERENCES dbo.HospitalPatients (ID),
        CONSTRAINT CK_HospitalNerveStudies_Status CHECK (Status IN ('Requested', 'Reported')),
        CONSTRAINT CK_HospitalNerveStudies_Grade CHECK (Grade IS NULL OR Grade IN ('Normal', 'Moderate', 'Severe')),
        CONSTRAINT CK_HospitalNerveStudies_Esc CHECK ((HandLeft IS NULL OR HandLeft BETWEEN 0 AND 150) AND (HandRight IS NULL OR HandRight BETWEEN 0 AND 150)
            AND (FootLeft IS NULL OR FootLeft BETWEEN 0 AND 150) AND (FootRight IS NULL OR FootRight BETWEEN 0 AND 150)),
        CONSTRAINT CK_HospitalNerveStudies_Can CHECK (CanRisk IS NULL OR CanRisk BETWEEN 0 AND 100),
        CONSTRAINT CK_HospitalNerveStudies_Reported CHECK (Status <> 'Reported' OR (Interpretation IS NOT NULL AND ReportedAt IS NOT NULL AND Grade IS NOT NULL
            AND HandLeft IS NOT NULL AND HandRight IS NOT NULL AND FootLeft IS NOT NULL AND FootRight IS NOT NULL))
    );
    CREATE UNIQUE INDEX IX_HospitalNerveStudies_CompanyId_StudyNo ON dbo.HospitalNerveStudies (CompanyId, StudyNo);
    CREATE INDEX IX_HospitalNerveStudies_CompanyId_Status ON dbo.HospitalNerveStudies (CompanyId, Status);
    CREATE INDEX IX_HospitalNerveStudies_CompanyId_PatientId ON dbo.HospitalNerveStudies (CompanyId, PatientId);
END

IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalInterfaces_Kind' AND definition NOT LIKE '%NerveResults%')
    ALTER TABLE dbo.HospitalInterfaces DROP CONSTRAINT CK_HospitalInterfaces_Kind;
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalInterfaces_Kind')
    ALTER TABLE dbo.HospitalInterfaces WITH CHECK ADD CONSTRAINT CK_HospitalInterfaces_Kind CHECK (Kind IN ('LabResults', 'ImagingWorklist', 'CardioResults', 'ClinicalRead', 'NerveResults'));

-- read back: the table, its 20 columns, its trusted key and checks, and the widened interface kinds
IF (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalNerveStudies')) <> 20
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalNerveStudies_Patient' AND is_not_trusted = 0)
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalNerveStudies') AND is_not_trusted = 0) <> 5
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalInterfaces_Kind' AND definition LIKE '%NerveResults%' AND is_not_trusted = 0)
    THROW 52632, 'hospital_nerve_function.sql did not read back as written.', 1;

COMMIT TRANSACTION;
