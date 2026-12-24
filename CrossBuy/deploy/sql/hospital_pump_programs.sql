-- ==========================================================================================
-- Hospital SQL-141 - the pump link both ways (the device-linking evaluation's second gap, IHE PIV): the nurse sends a
-- medication order's infusion (the drug, the rate, the volume to be infused) to the pump at the patient's bed as HL7 v2
-- RGV^O15 (IHE PCD-03); the pump, or its maker's gateway, takes it or refuses it, and its next reading is compared with
-- the programme. The pump is never started from the system: the nurse checks the programme on the pump and starts it.
--
--   HospitalPumpPrograms    one programme sent, as it went, with what the pump answered and how its reading compared
--   HospitalPumpGateways    where a real pumps-and-ventilators interface sends its programmes (host and port, MLLP)
--
-- Idempotent. No data written. No earlier table changes.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalInterfaces','U') IS NULL
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalInterfaces_Kind' AND definition LIKE '%TherapyDevices%')
   OR OBJECT_ID('dbo.HospitalTherapyReadings','U') IS NULL
    THROW 53142, 'Run the pumps and ventilators slice first (hospital_therapy_devices.sql).', 1;

IF OBJECT_ID('dbo.HospitalPumpPrograms','U') IS NULL
    CREATE TABLE dbo.HospitalPumpPrograms (
        ID                   int IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalPumpPrograms PRIMARY KEY,
        CompanyId            int NOT NULL,
        InterfaceId          int NOT NULL,
        Device               nvarchar(60) NOT NULL,
        AdmissionId          int NOT NULL,
        PatientId            int NOT NULL,
        OrderId              int NOT NULL,
        BedCode              nvarchar(30) NULL,
        Drug                 nvarchar(200) NOT NULL,
        Dose                 nvarchar(60) NULL,
        RateMlH              decimal(9,2) NOT NULL CONSTRAINT CK_HospitalPumpPrograms_Rate CHECK (RateMlH > 0),
        VtbiMl               decimal(9,2) NULL,
        Status               nvarchar(10) NOT NULL CONSTRAINT CK_HospitalPumpPrograms_Status CHECK (Status IN ('Accepted', 'Rejected', 'Failed', 'Verified', 'Mismatch')),
        MessageId            nvarchar(60) NOT NULL,
        Raw                  nvarchar(max) NOT NULL,
        AckCode              nvarchar(4) NULL,
        Detail               nvarchar(500) NULL,
        SentAt               datetime2 NOT NULL,
        SentByEmployeeId     int NULL,
        ReadingId            int NULL,
        CheckedAt            datetime2 NULL
    );
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_HospitalPumpPrograms_CompanyId_Device_Status' AND object_id = OBJECT_ID('dbo.HospitalPumpPrograms'))
    CREATE INDEX IX_HospitalPumpPrograms_CompanyId_Device_Status ON dbo.HospitalPumpPrograms (CompanyId, Device, Status);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_HospitalPumpPrograms_CompanyId_SentAt' AND object_id = OBJECT_ID('dbo.HospitalPumpPrograms'))
    CREATE INDEX IX_HospitalPumpPrograms_CompanyId_SentAt ON dbo.HospitalPumpPrograms (CompanyId, SentAt);

IF OBJECT_ID('dbo.HospitalPumpGateways','U') IS NULL
    CREATE TABLE dbo.HospitalPumpGateways (
        InterfaceId          int NOT NULL CONSTRAINT PK_HospitalPumpGateways PRIMARY KEY,
        CompanyId            int NOT NULL,
        Host                 nvarchar(200) NOT NULL,
        Port                 int NOT NULL CONSTRAINT CK_HospitalPumpGateways_Port CHECK (Port BETWEEN 1 AND 65535),
        UpdatedAt            datetime2 NOT NULL,
        UpdatedByEmployeeId  int NULL
    );

-- read back: both tables, their three checks and two indexes
IF (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalPumpPrograms')) <> 21
   OR (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalPumpGateways')) <> 6
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id IN (OBJECT_ID('dbo.HospitalPumpPrograms'), OBJECT_ID('dbo.HospitalPumpGateways')) AND is_not_trusted = 0) <> 3
   OR (SELECT COUNT(*) FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalPumpPrograms') AND name LIKE 'IX[_]HospitalPumpPrograms[_]%') <> 2
    THROW 53143, 'hospital_pump_programs.sql did not read back as written.', 1;

COMMIT TRANSACTION;
