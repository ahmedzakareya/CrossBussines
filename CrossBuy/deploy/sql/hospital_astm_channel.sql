-- ==========================================================================================
-- Hospital SQL-130 - laboratory analysers that speak ASTM (owner request 2026-12-22, phase 4 of linking the hospital
-- to every medical device). Many haematology and chemistry analysers speak ASTM (E1381 link, E1394 records) rather
-- than HL7. A port of the device listener can now speak ASTM; each order of an ASTM message is filed through the
-- laboratory's own receive path, and the interface's message log records the channel it came on.
--
--   HospitalInterfaceMessages.Channel      adds 'ASTM' beside 'HTTPS', 'MLLP' and 'SIM'
--
-- No data written. Idempotent. Needs hospital_simulated_devices.sql (SQL-126) first: the check it widens names SIM.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalInterfaceMessages','U') IS NULL
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalInterfaceMessages_Channel' AND definition LIKE '%''SIM''%')
    THROW 52750, 'Run hospital_interface_messages.sql and hospital_simulated_devices.sql (SQL-126) first.', 1;

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalInterfaceMessages_Channel' AND definition LIKE '%''ASTM''%')
BEGIN
    ALTER TABLE dbo.HospitalInterfaceMessages DROP CONSTRAINT CK_HospitalInterfaceMessages_Channel;
    EXEC(N'ALTER TABLE dbo.HospitalInterfaceMessages WITH CHECK ADD CONSTRAINT CK_HospitalInterfaceMessages_Channel CHECK (Channel IN (''HTTPS'',''MLLP'',''SIM'',''ASTM''))');
END

-- read back: the channel check trusted and naming all four channels
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalInterfaceMessages_Channel' AND is_not_trusted = 0
               AND definition LIKE '%''HTTPS''%' AND definition LIKE '%''MLLP''%' AND definition LIKE '%''SIM''%' AND definition LIKE '%''ASTM''%')
    THROW 52751, 'hospital_astm_channel.sql did not read back as written.', 1;

COMMIT TRANSACTION;
