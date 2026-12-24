-- ==========================================================================================
-- Hospital SQL-140 - device alarms (the device-linking evaluation's first gap, IHE ACM): a bedside monitor, or its
-- maker's gateway, reports an alarm (HL7 v2 ORU^R40, IHE PCD-04) on its VitalSigns interface. The alarm is placed on
-- the patient by bed and file number and shown on the nursing station of the patient's ward until a nurse acknowledges
-- it; one nobody acknowledged in time goes to the attending doctor, then to the department's on-call doctor.
--
--   HospitalDeviceAlarms    one alarm, as it came, with its fate (Active, Ended, Refused), who acknowledged it and
--                           whom it was sent to
--
-- Idempotent. No data written. No earlier table changes.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalInterfaces','U') IS NULL
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalInterfaces_Kind' AND definition LIKE '%VitalSigns%')
    THROW 53140, 'Run the hospital interface slices first (hospital_interface_vitals.sql).', 1;

IF OBJECT_ID('dbo.HospitalDeviceAlarms','U') IS NULL
    CREATE TABLE dbo.HospitalDeviceAlarms (
        ID                       int IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalDeviceAlarms PRIMARY KEY,
        CompanyId                int NOT NULL,
        Device                   nvarchar(60) NOT NULL,
        AlertId                  nvarchar(60) NOT NULL,
        MessageId                nvarchar(60) NOT NULL,
        BedCode                  nvarchar(30) NULL,
        Mrn                      nvarchar(30) NULL,
        AdmissionId              int NULL,
        PatientId                int NULL,
        WardId                   int NULL,
        Event                    nvarchar(60) NOT NULL,
        EventText                nvarchar(100) NULL,
        Parameter                nvarchar(10) NULL,
        Value                    decimal(9,2) NULL,
        Unit                     nvarchar(20) NULL,
        Priority                 nvarchar(8) NOT NULL CONSTRAINT CK_HospitalDeviceAlarms_Priority CHECK (Priority IN ('High', 'Medium', 'Low')),
        Kind                     nvarchar(10) NOT NULL CONSTRAINT CK_HospitalDeviceAlarms_Kind CHECK (Kind IN ('Patient', 'Technical')),
        Status                   nvarchar(10) NOT NULL CONSTRAINT CK_HospitalDeviceAlarms_Status CHECK (Status IN ('Active', 'Ended', 'Refused')),
        Detail                   nvarchar(500) NULL,
        Raw                      nvarchar(max) NOT NULL,
        StartedAt                datetime2 NULL,
        ReceivedAt               datetime2 NOT NULL,
        ReceivedByEmployeeId     int NULL,
        EndedAt                  datetime2 NULL,
        AcknowledgedAt           datetime2 NULL,
        AcknowledgedByEmployeeId int NULL,
        AckNote                  nvarchar(300) NULL,
        EscalatedAt              datetime2 NULL,
        EscalatedToEmployeeId    int NULL,
        OnCallAt                 datetime2 NULL,
        OnCallEmployeeId         int NULL
    );
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_HospitalDeviceAlarms_CompanyId_Device_AlertId' AND object_id = OBJECT_ID('dbo.HospitalDeviceAlarms'))
    CREATE INDEX IX_HospitalDeviceAlarms_CompanyId_Device_AlertId ON dbo.HospitalDeviceAlarms (CompanyId, Device, AlertId);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_HospitalDeviceAlarms_CompanyId_Status_WardId' AND object_id = OBJECT_ID('dbo.HospitalDeviceAlarms'))
    CREATE INDEX IX_HospitalDeviceAlarms_CompanyId_Status_WardId ON dbo.HospitalDeviceAlarms (CompanyId, Status, WardId);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_HospitalDeviceAlarms_CompanyId_ReceivedAt' AND object_id = OBJECT_ID('dbo.HospitalDeviceAlarms'))
    CREATE INDEX IX_HospitalDeviceAlarms_CompanyId_ReceivedAt ON dbo.HospitalDeviceAlarms (CompanyId, ReceivedAt);

-- read back: the table, its three checks and three indexes
IF (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalDeviceAlarms')) <> 31
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalDeviceAlarms') AND is_not_trusted = 0) <> 3
   OR (SELECT COUNT(*) FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalDeviceAlarms') AND name LIKE 'IX[_]HospitalDeviceAlarms[_]%') <> 3
    THROW 53141, 'hospital_device_alarms.sql did not read back as written.', 1;

COMMIT TRANSACTION;
