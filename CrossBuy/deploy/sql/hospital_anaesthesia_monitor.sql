-- ==========================================================================================
-- Hospital SQL-175 - the theatre monitor's readings wait on the anaesthesia record (p125 B1).
-- The owner's second review: device linking.
--
-- A monitor in theatre sends what the ward's monitors send (HL7 v2 ORU^R01), with end-tidal CO2 besides. Its readings
-- belong to the operation in progress in the room it names (or to the patient it names, in theatre or in recovery),
-- and wait there for the anaesthetist, who alone takes each into the chart or refuses it:
--
--   HospitalDeviceVitals        + EtCo2         int NULL  (end-tidal CO2, mmHg)
--                               + AnaesthesiaId int NULL  (the anaesthesia record the reading waits on; NULL = a ward
--                                                          reading, as before), key to HospitalAnaesthesias
--   HospitalAnaesthesiaEntries  + DeviceVitalId int NULL  (the monitor reading a chart entry was taken from; NULL = typed
--                                                          by hand, as before), key to HospitalDeviceVitals, one entry
--                                                          per reading
--
-- Blast radius: three nullable columns on two existing tables, two checked keys (no cascade), two indexes, both filtered
-- to non-NULL rows, so every existing row (all NULL) fits the unique one. No data written. Idempotent. Needs H201
-- (hospital_h201_device_vitals.sql) and H202 (hospital_h202_anaesthesia.sql) first.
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

IF OBJECT_ID('dbo.HospitalDeviceVitals','U') IS NULL OR OBJECT_ID('dbo.HospitalAnaesthesias','U') IS NULL OR OBJECT_ID('dbo.HospitalAnaesthesiaEntries','U') IS NULL
    THROW 53615, 'Run hospital_h201_device_vitals.sql and hospital_h202_anaesthesia.sql first.', 1;

IF COL_LENGTH('dbo.HospitalDeviceVitals','EtCo2') IS NULL ALTER TABLE dbo.HospitalDeviceVitals ADD EtCo2 int NULL;
IF COL_LENGTH('dbo.HospitalDeviceVitals','AnaesthesiaId') IS NULL ALTER TABLE dbo.HospitalDeviceVitals ADD AnaesthesiaId int NULL;
IF COL_LENGTH('dbo.HospitalAnaesthesiaEntries','DeviceVitalId') IS NULL ALTER TABLE dbo.HospitalAnaesthesiaEntries ADD DeviceVitalId int NULL;

-- the keys and indexes name the columns added above, so they are compiled after them
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalDeviceVitals_Anaesthesia')
    EXEC sp_executesql N'ALTER TABLE dbo.HospitalDeviceVitals WITH CHECK ADD CONSTRAINT FK_HospitalDeviceVitals_Anaesthesia FOREIGN KEY (AnaesthesiaId) REFERENCES dbo.HospitalAnaesthesias (ID)';
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalAnaesthesiaEntries_DeviceVital')
    EXEC sp_executesql N'ALTER TABLE dbo.HospitalAnaesthesiaEntries WITH CHECK ADD CONSTRAINT FK_HospitalAnaesthesiaEntries_DeviceVital FOREIGN KEY (DeviceVitalId) REFERENCES dbo.HospitalDeviceVitals (ID)';

-- the record's waiting readings; one chart entry per monitor reading
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalDeviceVitals') AND name = 'IX_HospitalDeviceVitals_Anaesthesia')
    EXEC sp_executesql N'CREATE INDEX IX_HospitalDeviceVitals_Anaesthesia ON dbo.HospitalDeviceVitals (CompanyId, AnaesthesiaId, Status) WHERE AnaesthesiaId IS NOT NULL';
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalAnaesthesiaEntries') AND name = 'UX_HospitalAnaesthesiaEntries_DeviceVital')
    EXEC sp_executesql N'CREATE UNIQUE INDEX UX_HospitalAnaesthesiaEntries_DeviceVital ON dbo.HospitalAnaesthesiaEntries (CompanyId, DeviceVitalId) WHERE DeviceVitalId IS NOT NULL';

-- read back: the three columns, both trusted keys, both filtered indexes (the second unique)
IF NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalDeviceVitals') AND c.name = 'EtCo2' AND t.name = 'int' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalDeviceVitals') AND c.name = 'AnaesthesiaId' AND t.name = 'int' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalAnaesthesiaEntries') AND c.name = 'DeviceVitalId' AND t.name = 'int' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalDeviceVitals_Anaesthesia' AND is_not_trusted = 0 AND is_disabled = 0 AND delete_referential_action = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalAnaesthesiaEntries_DeviceVital' AND is_not_trusted = 0 AND is_disabled = 0 AND delete_referential_action = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalDeviceVitals') AND name = 'IX_HospitalDeviceVitals_Anaesthesia' AND has_filter = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalAnaesthesiaEntries') AND name = 'UX_HospitalAnaesthesiaEntries_DeviceVital' AND is_unique = 1 AND has_filter = 1)
    THROW 53616, 'hospital_anaesthesia_monitor.sql did not read back as written.', 1;

COMMIT TRANSACTION;
