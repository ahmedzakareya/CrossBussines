-- ==========================================================================================
-- Dental phase 3 - the recall message: a new SMS kind "Recall" for the patients whose hygiene recall is due.
--
--   CK_HospitalSmsMessages_Kind   + 'Recall'  (Booked, Reminder, NoShow, LabReady, Custom, Recall)
--   CK_HospitalSmsTemplates_Kind  + 'Recall'  (Booked, Reminder, NoShow, LabReady, Recall)
--
-- Widening only: every existing row already passes the new CHECK, so nothing is written. Each CHECK is replaced
-- only when it does not already name 'Recall' (idempotent). At the end both are read back: if either is missing,
-- not trusted or does not name 'Recall' the script THROWs and the transaction is rolled back.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.HospitalSmsMessages', N'U') IS NULL OR OBJECT_ID(N'dbo.HospitalSmsTemplates', N'U') IS NULL
    THROW 51801, 'The SMS tables are missing: apply hospital_h70_sms.sql first.', 1;

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_HospitalSmsMessages_Kind'
               AND parent_object_id = OBJECT_ID(N'dbo.HospitalSmsMessages') AND definition LIKE N'%''Recall''%')
BEGIN
    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_HospitalSmsMessages_Kind' AND parent_object_id = OBJECT_ID(N'dbo.HospitalSmsMessages'))
        ALTER TABLE dbo.HospitalSmsMessages DROP CONSTRAINT CK_HospitalSmsMessages_Kind;
    ALTER TABLE dbo.HospitalSmsMessages WITH CHECK ADD CONSTRAINT CK_HospitalSmsMessages_Kind
        CHECK (Kind IN ('Booked','Reminder','NoShow','LabReady','Custom','Recall'));
END;

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_HospitalSmsTemplates_Kind'
               AND parent_object_id = OBJECT_ID(N'dbo.HospitalSmsTemplates') AND definition LIKE N'%''Recall''%')
BEGIN
    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_HospitalSmsTemplates_Kind' AND parent_object_id = OBJECT_ID(N'dbo.HospitalSmsTemplates'))
        ALTER TABLE dbo.HospitalSmsTemplates DROP CONSTRAINT CK_HospitalSmsTemplates_Kind;
    ALTER TABLE dbo.HospitalSmsTemplates WITH CHECK ADD CONSTRAINT CK_HospitalSmsTemplates_Kind
        CHECK (Kind IN ('Booked','Reminder','NoShow','LabReady','Recall'));
END;

IF (SELECT COUNT(*) FROM sys.check_constraints
    WHERE name IN (N'CK_HospitalSmsMessages_Kind', N'CK_HospitalSmsTemplates_Kind')
      AND definition LIKE N'%''Recall''%' AND is_not_trusted = 0 AND is_disabled = 0) <> 2
    THROW 51802, 'The SMS kind checks did not end up allowing Recall; nothing was changed.', 1;

COMMIT TRANSACTION;
