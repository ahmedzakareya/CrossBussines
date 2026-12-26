-- ==========================================================================================
-- Hospital SQL-182 - a remote exam that nobody is in closes by itself (p129, Primary 2026-12-26). A live exam used
-- to end only when the doctor ended it or the consultant's access (the grant) ended under it; a room both sides left
-- without pressing End stayed "live" for the rest of the grant. Now each side's poll or set-up message stamps the
-- session's last activity (at most once a minute), and a session with no activity for the company's idle limit is
-- closed - lazily by the next poll or message, and every five minutes by the hospital's sweep - with the reason 'idle'.
--
--   HospitalConsultSessions.LastActivityAt   datetime2 NULL (NULL on a session from before this slice: it counts from
--                                            its start, or the consultant's joining)
--   HospitalConsultSessions.EndReason        check widened: 'doctor', 'access' and now 'idle'
--   HospitalConsultSettings.IdleMinutes      int NOT NULL DEFAULT 60, between 5 and 1440 (Fee and access rules)
--
-- No charge effect: a consultation's fee sits on the grant (HospitalConsultGrants.Fee), never on a session.
-- No data written. Idempotent. Needs hospital_consult_exam_sessions.sql (SQL-124) and hospital_external_consult.sql
-- first: the check it widens and the settings table it adds to are theirs. The check keeps its name, so SQL-124's
-- own read-back still holds after this slice.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalConsultSessions','U') IS NULL OR OBJECT_ID('dbo.HospitalConsultSettings','U') IS NULL
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalConsultSessions_EndReason' AND definition LIKE '%''access''%')
    THROW 53701, 'Run hospital_consult_exam_sessions.sql (SQL-124) and hospital_external_consult.sql first.', 1;

IF COL_LENGTH('dbo.HospitalConsultSessions', 'LastActivityAt') IS NULL
    ALTER TABLE dbo.HospitalConsultSessions ADD LastActivityAt datetime2 NULL;

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalConsultSessions_EndReason' AND definition LIKE '%''idle''%')
BEGIN
    ALTER TABLE dbo.HospitalConsultSessions DROP CONSTRAINT CK_HospitalConsultSessions_EndReason;
    EXEC(N'ALTER TABLE dbo.HospitalConsultSessions WITH CHECK ADD CONSTRAINT CK_HospitalConsultSessions_EndReason CHECK (EndReason IS NULL OR EndReason IN (N''doctor'', N''access'', N''idle''))');
END

IF COL_LENGTH('dbo.HospitalConsultSettings', 'IdleMinutes') IS NULL
    ALTER TABLE dbo.HospitalConsultSettings ADD IdleMinutes int NOT NULL CONSTRAINT DF_HospitalConsultSettings_IdleMinutes DEFAULT 60
        CONSTRAINT CK_HospitalConsultSettings_IdleMinutes CHECK (IdleMinutes BETWEEN 5 AND 1440);

-- read back: both columns as written, the end-reason check trusted and naming all three reasons, the idle limit's
-- default and range trusted
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalConsultSessions') AND name = 'LastActivityAt'
               AND system_type_id = TYPE_ID('datetime2') AND is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalConsultSettings') AND name = 'IdleMinutes'
               AND system_type_id = TYPE_ID('int') AND is_nullable = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalConsultSessions_EndReason' AND is_not_trusted = 0 AND is_disabled = 0
               AND definition LIKE '%''doctor''%' AND definition LIKE '%''access''%' AND definition LIKE '%''idle''%')
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalConsultSettings_IdleMinutes' AND is_not_trusted = 0 AND is_disabled = 0
               AND definition LIKE '%(5)%' AND definition LIKE '%(1440)%')
   OR NOT EXISTS (SELECT 1 FROM sys.default_constraints WHERE name = 'DF_HospitalConsultSettings_IdleMinutes' AND definition LIKE '%(60)%')
    THROW 53702, 'hospital_consult_idle_close.sql did not read back as written.', 1;

COMMIT TRANSACTION;
