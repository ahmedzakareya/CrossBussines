-- ==========================================================================================
-- Hospital SQL-136 - snapshots of the remote exam (owner request 2026-12-22, phase 2 of linking the hospital to its
-- devices). During a remote exam the hospital side keeps a still of a device's screen or video on the patient's record
-- (a document in the File Manager - no new table). The consultant abroad may ASK for one: a new kind of set-up message
-- on the exam's channel, 'snap', which the hospital side answers by taking it (or not).
--
--   HospitalConsultSessionSignals.Kind     adds 'snap' beside 'hello', 'offer', 'answer', 'ice', 'tracks' and 'bye'
--
-- No data written. Idempotent. Needs hospital_consult_exam_sessions.sql (SQL-124) first: the check it widens is its.
-- The check keeps its name, so SQL-124's own read-back (eight checks) still holds after this slice.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalConsultSessionSignals','U') IS NULL
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalConsultSessionSignals_Kind' AND definition LIKE '%''tracks''%')
    THROW 52795, 'Run hospital_consult_exam_sessions.sql (SQL-124) first.', 1;

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalConsultSessionSignals_Kind' AND definition LIKE '%''snap''%')
BEGIN
    ALTER TABLE dbo.HospitalConsultSessionSignals DROP CONSTRAINT CK_HospitalConsultSessionSignals_Kind;
    EXEC(N'ALTER TABLE dbo.HospitalConsultSessionSignals WITH CHECK ADD CONSTRAINT CK_HospitalConsultSessionSignals_Kind CHECK (Kind IN (N''hello'', N''offer'', N''answer'', N''ice'', N''tracks'', N''bye'', N''snap''))');
END

-- read back: the kind check trusted and naming all seven kinds
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalConsultSessionSignals_Kind' AND is_not_trusted = 0 AND is_disabled = 0
               AND definition LIKE '%''hello''%' AND definition LIKE '%''offer''%' AND definition LIKE '%''answer''%' AND definition LIKE '%''ice''%'
               AND definition LIKE '%''tracks''%' AND definition LIKE '%''bye''%' AND definition LIKE '%''snap''%')
    THROW 52796, 'hospital_consult_exam_snapshot.sql did not read back as written.', 1;

COMMIT TRANSACTION;
