-- ==========================================================================================
-- Hospital SQL-187 - sg104: one practitioner row per employee.
--
-- The practitioner screen let an employee be linked to a second practitioner row, and every lookup from the signed-in
-- employee to "my" practitioner (the signer of a birth, a death, a consent, a sick leave; the doctor of a dental session;
-- the requester on a printed report; the department of an EWS response) took whichever row SQL returned first. With two
-- rows the doctor named was a guess (found on case eight, cardiology, before any link was made).
-- The screen now refuses the second link under the employee field, every lookup goes through one ordered helper, and
-- this index makes the rule hold whatever writes the table.
--
--   HospitalPractitioners  UX_HospitalPractitioners_Employee: (CompanyId, EmployeeId) unique WHERE EmployeeId IS NOT NULL
--                          (a visiting doctor with no employee is not limited)
--
-- Blast radius: one filtered unique index on an existing table. No column, no key, no trigger, no data written.
-- If an employee already has two rows the slice refuses and names them: which row stays is a person's decision, never
-- this script's. Idempotent. Needs hospital_h4_outpatient.sql first.
-- Guard error 53709; read-back error 53710.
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

IF OBJECT_ID('dbo.HospitalPractitioners','U') IS NULL
    THROW 53709, 'Run the outpatient slice (hospital_h4_outpatient.sql) first.', 1;

-- an employee with two rows: refuse, and say who
DECLARE @dup nvarchar(2000) = (
    SELECT STRING_AGG(CONCAT('company ', CompanyId, ' employee ', EmployeeId, ' (', n, ' rows)'), '; ')
    FROM (SELECT CompanyId, EmployeeId, COUNT(*) AS n FROM dbo.HospitalPractitioners
          WHERE EmployeeId IS NOT NULL GROUP BY CompanyId, EmployeeId HAVING COUNT(*) > 1) d);
IF @dup IS NOT NULL
BEGIN
    DECLARE @msg nvarchar(2048) = CONCAT('An employee is linked to more than one practitioner row: ', @dup,
        '. Unlink the extra rows on the practitioner screen, then run this slice again.');
    THROW 53709, @msg, 1;
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_HospitalPractitioners_Employee' AND object_id = OBJECT_ID('dbo.HospitalPractitioners'))
    CREATE UNIQUE INDEX UX_HospitalPractitioners_Employee ON dbo.HospitalPractitioners (CompanyId, EmployeeId) WHERE EmployeeId IS NOT NULL;

-- read back: what was written is what is there
IF NOT EXISTS (SELECT 1 FROM sys.indexes i
               WHERE i.name = 'UX_HospitalPractitioners_Employee' AND i.object_id = OBJECT_ID('dbo.HospitalPractitioners')
                 AND i.is_unique = 1 AND i.has_filter = 1 AND i.filter_definition = N'([EmployeeId] IS NOT NULL)'
                 AND (SELECT COUNT(*) FROM sys.index_columns ic WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 0) = 2
                 AND EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                             WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.key_ordinal = 1 AND c.name = 'CompanyId')
                 AND EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                             WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.key_ordinal = 2 AND c.name = 'EmployeeId'))
    THROW 53710, 'hospital_practitioner_employee.sql: the unique index did not read back as written.', 1;

COMMIT TRANSACTION;
