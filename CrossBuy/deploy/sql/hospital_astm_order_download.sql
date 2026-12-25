-- ==========================================================================================
-- Hospital SQL-173 - the system sends an analyser its orders unasked (ASTM order download, p123 B2).
-- The owner's second review: device linking.
--
-- Many analysers never ask for their orders: the laboratory system must send each order when its specimen is ready.
-- Per laboratory interface, the hospital chooses whether, and at which step, and which analyser's codes are used:
--
--   HospitalInterfaces        + SendsOrdersOn  nvarchar(12) NULL  (NULL = never, the default and today's behaviour;
--                                                                  'Collected' or 'Received' = at that step)
--                             + AnalyserDevice nvarchar(60) NULL  (the analyser's name: the codes of
--                                                                  HospitalDeviceCodeMaps.Device are sent)
--   HospitalInterfaceOutbox   one row per order waiting to be sent to one interface's analyser, kept until it is taken
--                             (SentAt), with its tries and the last reason it was not; one waiting row per order and
--                             interface. What each send carried goes to the interface's message log (codes only).
--
-- A lab order can be cancelled only while Ordered, before either step: nothing sent is ever cancelled.
--
-- Blast radius: two nullable columns on an existing table; one new empty table with checked keys to the interface
-- and the lab order. No data written. Idempotent. Needs H215 (hospital_h215_interfaces.sql) and the laboratory
-- (hospital_h8_lab.sql) first.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalInterfaces','U') IS NULL OR OBJECT_ID('dbo.HospitalLabOrders','U') IS NULL
    THROW 53613, 'Run hospital_h215_interfaces.sql and hospital_h8_lab.sql first.', 1;

IF COL_LENGTH('dbo.HospitalInterfaces','SendsOrdersOn') IS NULL ALTER TABLE dbo.HospitalInterfaces ADD SendsOrdersOn nvarchar(12) NULL;
IF COL_LENGTH('dbo.HospitalInterfaces','AnalyserDevice') IS NULL ALTER TABLE dbo.HospitalInterfaces ADD AnalyserDevice nvarchar(60) NULL;

-- the check names the column added above, so it is compiled after it
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalInterfaces_SendsOrdersOn')
    EXEC sp_executesql N'ALTER TABLE dbo.HospitalInterfaces WITH CHECK ADD CONSTRAINT CK_HospitalInterfaces_SendsOrdersOn CHECK (SendsOrdersOn IS NULL OR SendsOrdersOn IN (''Collected'', ''Received''))';

IF OBJECT_ID('dbo.HospitalInterfaceOutbox','U') IS NULL
CREATE TABLE dbo.HospitalInterfaceOutbox (
    ID int IDENTITY(1,1) NOT NULL,
    CompanyId int NOT NULL,
    InterfaceId int NOT NULL,
    LabOrderId int NOT NULL,
    AccessionNo nvarchar(30) NOT NULL,
    CreatedAt datetime2 NOT NULL,
    SentAt datetime2 NULL,
    Tries int NOT NULL CONSTRAINT DF_HospitalInterfaceOutbox_Tries DEFAULT (0),
    LastError nvarchar(200) NULL,
    CONSTRAINT PK_HospitalInterfaceOutbox PRIMARY KEY (ID),
    CONSTRAINT FK_HospitalInterfaceOutbox_Interface FOREIGN KEY (InterfaceId) REFERENCES dbo.HospitalInterfaces (ID),
    CONSTRAINT FK_HospitalInterfaceOutbox_LabOrder FOREIGN KEY (LabOrderId) REFERENCES dbo.HospitalLabOrders (ID),
    CONSTRAINT CK_HospitalInterfaceOutbox_Tries CHECK (Tries >= 0)
);

-- one waiting row per order and interface; the next row to send is found by interface
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalInterfaceOutbox') AND name = 'UX_HospitalInterfaceOutbox_Waiting')
    EXEC sp_executesql N'CREATE UNIQUE INDEX UX_HospitalInterfaceOutbox_Waiting ON dbo.HospitalInterfaceOutbox (CompanyId, InterfaceId, LabOrderId) WHERE SentAt IS NULL';
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalInterfaceOutbox') AND name = 'IX_HospitalInterfaceOutbox_Interface')
    EXEC sp_executesql N'CREATE INDEX IX_HospitalInterfaceOutbox_Interface ON dbo.HospitalInterfaceOutbox (InterfaceId, SentAt, ID)';
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalInterfaceOutbox') AND name = 'IX_HospitalInterfaceOutbox_LabOrder')
    EXEC sp_executesql N'CREATE INDEX IX_HospitalInterfaceOutbox_LabOrder ON dbo.HospitalInterfaceOutbox (CompanyId, LabOrderId)';

-- read back: the two columns, the trusted check, the table, both trusted keys, the filtered unique index
IF NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalInterfaces') AND c.name = 'SendsOrdersOn' AND t.name = 'nvarchar' AND c.max_length = 24 AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalInterfaces') AND c.name = 'AnalyserDevice' AND t.name = 'nvarchar' AND c.max_length = 120 AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalInterfaces_SendsOrdersOn' AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalInterfaceOutbox_Interface' AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalInterfaceOutbox_LabOrder' AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalInterfaceOutbox') AND name = 'UX_HospitalInterfaceOutbox_Waiting' AND is_unique = 1 AND has_filter = 1)
    THROW 53614, 'hospital_astm_order_download.sql did not read back as written.', 1;

COMMIT TRANSACTION;
