-- ==========================================================================================
-- Hospital SQL-137 - infusion pumps and ventilators, READ ONLY (the device-linking study, phase 5): a pump or a
-- ventilator, or its maker's gateway, sends what it is doing (HL7 v2 ORU^R01, IHE PCD-01, IEEE 11073 MDC codes) by
-- HTTPS or MLLP with its own key. Each device's reading is shown on Inpatient > Pumps and ventilators and in the
-- remote exam room, placed on the patient by bed and file number. It is never charted and nothing is sent back to
-- the device: the system does not control a pump or a ventilator.
--
--   HospitalInterfaces          Kind may be 'TherapyDevices'
--   HospitalTherapyReadings     one device's reading, as it came, with its fate (Shown, Refused, Duplicate)
--
-- Idempotent. No data written.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalInterfaces','U') IS NULL
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalInterfaces_Kind' AND definition LIKE '%VitalSigns%')
    THROW 53130, 'Run the hospital interface slices first (hospital_interface_vitals.sql).', 1;

IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalInterfaces_Kind' AND definition NOT LIKE '%TherapyDevices%')
    ALTER TABLE dbo.HospitalInterfaces DROP CONSTRAINT CK_HospitalInterfaces_Kind;
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalInterfaces_Kind')
    ALTER TABLE dbo.HospitalInterfaces WITH CHECK ADD CONSTRAINT CK_HospitalInterfaces_Kind CHECK (Kind IN ('LabResults', 'ImagingWorklist', 'CardioResults', 'ClinicalRead', 'NerveResults', 'VitalSigns', 'TherapyDevices'));

IF OBJECT_ID('dbo.HospitalTherapyReadings','U') IS NULL
    CREATE TABLE dbo.HospitalTherapyReadings (
        ID                  int IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalTherapyReadings PRIMARY KEY,
        CompanyId           int NOT NULL,
        Device              nvarchar(60) NOT NULL,
        DeviceKind          nvarchar(12) NOT NULL CONSTRAINT CK_HospitalTherapyReadings_Kind CHECK (DeviceKind IN ('Pump', 'Ventilator')),
        MessageId           nvarchar(60) NOT NULL,
        BedCode             nvarchar(30) NULL,
        Mrn                 nvarchar(30) NULL,
        AdmissionId         int NULL,
        PatientId           int NULL,
        TakenAt             datetime2 NULL,
        Drug                nvarchar(100) NULL,
        RateMlH             decimal(7,2) NULL,
        VolumeInfusedMl     decimal(8,1) NULL,
        VtbiMl              decimal(8,1) NULL,
        PumpState           nvarchar(30) NULL,
        VentMode            nvarchar(30) NULL,
        RespRate            decimal(5,1) NULL,
        TidalVolumeMl       decimal(6,0) NULL,
        PeepCmH2O           decimal(4,1) NULL,
        FiO2Pct             decimal(5,1) NULL,
        PeakCmH2O           decimal(4,1) NULL,
        Status              nvarchar(12) NOT NULL CONSTRAINT CK_HospitalTherapyReadings_Status CHECK (Status IN ('Shown', 'Refused', 'Duplicate')),
        Detail              nvarchar(500) NULL,
        Raw                 nvarchar(max) NOT NULL,
        ReceivedAt          datetime2 NOT NULL,
        ReceivedByEmployeeId int NULL
    );
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_HospitalTherapyReadings_CompanyId_Device_MessageId' AND object_id = OBJECT_ID('dbo.HospitalTherapyReadings'))
    CREATE INDEX IX_HospitalTherapyReadings_CompanyId_Device_MessageId ON dbo.HospitalTherapyReadings (CompanyId, Device, MessageId);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_HospitalTherapyReadings_CompanyId_PatientId_ReceivedAt' AND object_id = OBJECT_ID('dbo.HospitalTherapyReadings'))
    CREATE INDEX IX_HospitalTherapyReadings_CompanyId_PatientId_ReceivedAt ON dbo.HospitalTherapyReadings (CompanyId, PatientId, ReceivedAt);

-- read back: the kind check takes every kind, the earlier ones included; the table, its two checks and two indexes
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalInterfaces_Kind' AND is_not_trusted = 0
               AND definition LIKE '%LabResults%' AND definition LIKE '%ImagingWorklist%' AND definition LIKE '%CardioResults%'
               AND definition LIKE '%ClinicalRead%' AND definition LIKE '%NerveResults%' AND definition LIKE '%VitalSigns%' AND definition LIKE '%TherapyDevices%')
   OR (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalTherapyReadings')) <> 26
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalTherapyReadings')) <> 2
   OR (SELECT COUNT(*) FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalTherapyReadings') AND name LIKE 'IX[_]HospitalTherapyReadings[_]%') <> 2
    THROW 53131, 'hospital_therapy_devices.sql did not read back as written.', 1;

COMMIT TRANSACTION;
