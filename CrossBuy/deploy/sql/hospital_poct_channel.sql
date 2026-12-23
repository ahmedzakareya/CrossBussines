-- ==========================================================================================
-- Hospital SQL-132 - point-of-care devices that speak POCT1-A (owner request 2026-12-22, phase 4 of linking the
-- hospital to every medical device). Bedside glucose meters, blood gas and coagulation readers speak POCT1-A (CLSI
-- POCT1-A2, XML over TCP). A port of the device listener can now speak POCT1A; each patient test becomes a laboratory
-- order on the patient's stay, collected at the bedside, and is filed through the laboratory's own receive path. The
-- interface's message log records the channel it came on.
--
--   HospitalInterfaceMessages.Channel      adds 'POCT' beside 'HTTPS', 'MLLP', 'SIM' and 'ASTM'
--
-- No data written. Idempotent. Needs hospital_astm_channel.sql (SQL-130) first: the check it widens names ASTM.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalInterfaceMessages','U') IS NULL
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalInterfaceMessages_Channel' AND definition LIKE '%''ASTM''%')
    THROW 52770, 'Run hospital_astm_channel.sql (SQL-130) first.', 1;

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalInterfaceMessages_Channel' AND definition LIKE '%''POCT''%')
BEGIN
    ALTER TABLE dbo.HospitalInterfaceMessages DROP CONSTRAINT CK_HospitalInterfaceMessages_Channel;
    EXEC(N'ALTER TABLE dbo.HospitalInterfaceMessages WITH CHECK ADD CONSTRAINT CK_HospitalInterfaceMessages_Channel CHECK (Channel IN (''HTTPS'',''MLLP'',''SIM'',''ASTM'',''POCT''))');
END

-- read back: the channel check trusted and naming all five channels
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalInterfaceMessages_Channel' AND is_not_trusted = 0
               AND definition LIKE '%''HTTPS''%' AND definition LIKE '%''MLLP''%' AND definition LIKE '%''SIM''%' AND definition LIKE '%''ASTM''%' AND definition LIKE '%''POCT''%')
    THROW 52771, 'hospital_poct_channel.sql did not read back as written.', 1;

COMMIT TRANSACTION;
