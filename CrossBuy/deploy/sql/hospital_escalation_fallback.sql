-- ==========================================================================================
-- Hospital SQL-157 - the escalation fallback (sg33, Primary 2026-12-25): when a patient has no attending doctor, an
-- unanswered device alarm or early warning goes straight to the on-call doctor of a department the company names,
-- instead of reaching nobody. Shared by both chains (SQL-142 device alarms, SQL-155 early-warning response).
--
--   HospitalEscalationSettings   one row per company: the department whose on-call doctor takes a patient with no
--                                attending doctor. No row, or no department = nobody, and the screens say so in red.
--
-- Idempotent. No data written. No earlier table changes.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalDepartments','U') IS NULL
    THROW 53582, 'Run the hospital departments slice first.', 1;

IF OBJECT_ID('dbo.HospitalEscalationSettings','U') IS NULL
    CREATE TABLE dbo.HospitalEscalationSettings (
        CompanyId                int NOT NULL CONSTRAINT PK_HospitalEscalationSettings PRIMARY KEY,
        NoAttendingDepartmentId  int NULL,
        UpdatedAt                datetime2 NOT NULL,
        UpdatedByEmployeeId      int NULL
    );

IF OBJECT_ID('dbo.FK_HospitalEscalationSettings_Department','F') IS NULL
    ALTER TABLE dbo.HospitalEscalationSettings WITH CHECK ADD CONSTRAINT FK_HospitalEscalationSettings_Department
        FOREIGN KEY (NoAttendingDepartmentId) REFERENCES dbo.HospitalDepartments (ID);

-- read back: the table, its four columns and its one trusted key
IF (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalEscalationSettings')) <> 4
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID('dbo.HospitalEscalationSettings')
        AND name = 'FK_HospitalEscalationSettings_Department' AND is_not_trusted = 0 AND is_disabled = 0)
    THROW 53583, 'hospital_escalation_fallback.sql did not read back as written.', 1;

COMMIT TRANSACTION;
