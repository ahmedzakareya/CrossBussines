-- ==========================================================================================
-- Hospital SQL-126 - simulated devices for demonstrations (owner request 2026-12-22: "every demonstration of the
-- system has the device linking in it"). A simulated device is an ordinary interface marked as simulated: it sends
-- realistic messages (a bedside monitor, a laboratory analyser, an ECG cart) through the SAME receive path a real
-- device uses, every one of them named SIMULATED-..., and its message log says so.
--
--   HospitalInterfaces.IsSimulated         bit NOT NULL DEFAULT 0   (0: a real device, as before)
--   HospitalInterfaceMessages.Channel      adds 'SIM' beside 'HTTPS' and 'MLLP'
--
-- No data written: every existing interface stays a real device (0). Idempotent.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalInterfaces','U') IS NULL OR OBJECT_ID('dbo.HospitalInterfaceMessages','U') IS NULL
    THROW 52710, 'Run the interfaces slices first (hospital_h215_interfaces.sql and hospital_interface_messages.sql).', 1;

IF COL_LENGTH('dbo.HospitalInterfaces','IsSimulated') IS NULL
    ALTER TABLE dbo.HospitalInterfaces ADD IsSimulated bit NOT NULL CONSTRAINT DF_HospitalInterfaces_IsSimulated DEFAULT (0);

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalInterfaceMessages_Channel' AND definition LIKE '%''SIM''%')
BEGIN
    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalInterfaceMessages_Channel')
        ALTER TABLE dbo.HospitalInterfaceMessages DROP CONSTRAINT CK_HospitalInterfaceMessages_Channel;
    EXEC(N'ALTER TABLE dbo.HospitalInterfaceMessages WITH CHECK ADD CONSTRAINT CK_HospitalInterfaceMessages_Channel CHECK (Channel IN (''HTTPS'',''MLLP'',''SIM''))');
END

-- read back: the column as written, not nullable, with its default; the channel check trusted and naming SIM
IF NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalInterfaces') AND c.name = 'IsSimulated'
                 AND t.name = 'bit' AND c.is_nullable = 0 AND c.default_object_id <> 0)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalInterfaceMessages_Channel'
                  AND is_not_trusted = 0 AND definition LIKE '%''SIM''%' AND definition LIKE '%''HTTPS''%' AND definition LIKE '%''MLLP''%')
    THROW 52711, 'hospital_simulated_devices.sql did not read back as written.', 1;

COMMIT TRANSACTION;
