-- ==========================================================================================
-- Hospital SQL-120 - device link health (owner 2026-12-20: device linking comes first): every message a results
-- interface (lab analyser, ECG, nerve function device) received and the acknowledgement it got back, so the interface
-- screen shows at once a device that went silent or keeps being refused; and, per interface, the hours of silence
-- after which it is flagged (no row: never flagged, as before).
--
--   HospitalInterfaceMessages  (new)   no message body is kept: time, channel, AA/AE/AR, control id, the reply text
--   HospitalInterfaceWatches   (new)   the silence alarm, one row per interface that has one
--
-- New tables only; HospitalInterfaces is not altered. Idempotent.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalInterfaces','U') IS NULL
    THROW 52660, 'Run the hospital interface slice first.', 1;

IF OBJECT_ID('dbo.HospitalInterfaceMessages','U') IS NULL
BEGIN
    CREATE TABLE dbo.HospitalInterfaceMessages (
        ID bigint IDENTITY(1,1) NOT NULL,
        CompanyId int NOT NULL,
        InterfaceId int NOT NULL,
        ReceivedAt datetime2 NOT NULL,
        Channel nvarchar(5) NOT NULL,
        Ack nvarchar(2) NOT NULL,
        MessageId nvarchar(60) NULL,
        Detail nvarchar(500) NULL,
        CONSTRAINT PK_HospitalInterfaceMessages PRIMARY KEY (ID),
        CONSTRAINT FK_HospitalInterfaceMessages_Interface FOREIGN KEY (InterfaceId) REFERENCES dbo.HospitalInterfaces (ID),
        CONSTRAINT CK_HospitalInterfaceMessages_Channel CHECK (Channel IN ('HTTPS', 'MLLP')),
        CONSTRAINT CK_HospitalInterfaceMessages_Ack CHECK (Ack IN ('AA', 'AE', 'AR'))
    );
    CREATE INDEX IX_HospitalInterfaceMessages_CompanyId_InterfaceId_ReceivedAt ON dbo.HospitalInterfaceMessages (CompanyId, InterfaceId, ReceivedAt);
END

IF OBJECT_ID('dbo.HospitalInterfaceWatches','U') IS NULL
BEGIN
    CREATE TABLE dbo.HospitalInterfaceWatches (
        InterfaceId int NOT NULL,
        CompanyId int NOT NULL,
        QuietAfterHours int NOT NULL,
        UpdatedAt datetime2 NOT NULL,
        UpdatedByEmployeeId int NULL,
        CONSTRAINT PK_HospitalInterfaceWatches PRIMARY KEY (InterfaceId),
        CONSTRAINT FK_HospitalInterfaceWatches_Interface FOREIGN KEY (InterfaceId) REFERENCES dbo.HospitalInterfaces (ID),
        CONSTRAINT CK_HospitalInterfaceWatches_Hours CHECK (QuietAfterHours BETWEEN 1 AND 720)
    );
END

-- read back: both tables, their columns, trusted keys and checks
IF (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalInterfaceMessages')) <> 8
   OR (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalInterfaceWatches')) <> 5
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalInterfaceMessages_Interface' AND is_not_trusted = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalInterfaceWatches_Interface' AND is_not_trusted = 0)
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalInterfaceMessages') AND is_not_trusted = 0) <> 2
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalInterfaceWatches') AND is_not_trusted = 0) <> 1
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_HospitalInterfaceMessages_CompanyId_InterfaceId_ReceivedAt')
    THROW 52661, 'hospital_interface_messages.sql did not read back as written.', 1;

COMMIT TRANSACTION;
