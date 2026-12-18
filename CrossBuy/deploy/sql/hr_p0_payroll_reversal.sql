-- HR section 8 PHASE 0 item 3 - a posted payroll run is reversed, never deleted (SYSTEM-GAPS-MASTER section 8 P0-3).
-- PostPayrollRunAsync used to DELETE the period's payslips and insert them again, and nothing could undo a posted run.
-- From this slice a run is reversed: its journal entry through JournalEntryService.ReverseAsync, its payslips and its
-- loan deductions MARKED reversed and kept. A reversed period can then be run again. So:
--   dbo.Payslips                + [ReversedAt] datetime2 NULL, [ReversedByEmployeeId] int NULL, [ReversalEntryId] int NULL
--   dbo.EmployeeLoanDeductions  + [ReversedAt] datetime2 NULL, [ReversalEntryId] int NULL
-- and each period key becomes FILTERED to the live rows (a reversed row no longer blocks the re-run):
--   UX_Payslip_Emp_Period (UNIQUE CONSTRAINT, CompanyID+Year+Month+EmployeeID)  is DROPPED explicitly, replaced by
--   UX_Payslips_Live_Period          UNIQUE INDEX (CompanyID, Year, Month, EmployeeID) WHERE [ReversedAt] IS NULL
--   UX_EmployeeLoanDeductions_Loan_Period (UNIQUE INDEX, LoanID+Year+Month)      is DROPPED explicitly, replaced by
--   UX_EmployeeLoanDeductions_Live_Period UNIQUE INDEX (LoanID, Year, Month)    WHERE [ReversedAt] IS NULL
-- A database that never had the old key (fresh or drifted) gets the new one; a re-run finds everything in place.
-- REFUSES (53101) if live rows already duplicate a period key: nothing is cleaned up here (all data is test data;
-- the duplicates are reported for a person to look at). Read-back THROWS 53103 if an old key survives, a new key is
-- missing, unfiltered or of the wrong columns, or a column is missing or of the wrong type.
-- It REPORTS (never refuses) every DISABLED trigger on the two tables, before any THROW.
-- RUN with sqlcmd -I -b on ONE connection (QUOTED_IDENTIFIER ON for the filtered indexes; XACT_ABORT rolls everything
-- back on any failure). Plain T-SQL, nothing newer than SQL Server 2017 (STRING_AGG in the read-back; live is 2022).
-- DEPLOY ORDER: this slice BEFORE P0-3's code (the model maps the five columns and the two filtered keys).
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 60000;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
SET NOCOUNT ON;
BEGIN TRANSACTION;

-- report, never refuse: a disabled guard on a table this slice touches. FIRST, before any THROW.
DECLARE @t sysname, @p sysname;
DECLARE dis CURSOR LOCAL FAST_FORWARD FOR
 SELECT OBJECT_NAME(parent_id), name FROM sys.triggers
 WHERE is_disabled = 1 AND parent_id IN (OBJECT_ID('dbo.Payslips'), OBJECT_ID('dbo.EmployeeLoanDeductions'));
OPEN dis; FETCH NEXT FROM dis INTO @p, @t;
WHILE @@FETCH_STATUS = 0
BEGIN
  PRINT CONCAT(N'NOTE: trigger ', @t, N' on dbo.', @p, N' is DISABLED. This slice does not change it; report it.');
  FETCH NEXT FROM dis INTO @p, @t;
END
CLOSE dis; DEALLOCATE dis;

IF OBJECT_ID('dbo.Payslips','U') IS NULL OR OBJECT_ID('dbo.EmployeeLoanDeductions','U') IS NULL
 THROW 53100,'dbo.Payslips or dbo.EmployeeLoanDeductions is missing. Stop and look.',1;
-- a column that exists already with another type is not ours to reinterpret
IF EXISTS (SELECT 1 FROM sys.columns c WHERE c.object_id = OBJECT_ID('dbo.Payslips')
             AND ((c.name = N'ReversedAt' AND (c.system_type_id <> TYPE_ID('datetime2') OR c.is_nullable = 0))
               OR (c.name IN (N'ReversedByEmployeeId', N'ReversalEntryId') AND (c.system_type_id <> TYPE_ID('int') OR c.is_nullable = 0))))
   OR EXISTS (SELECT 1 FROM sys.columns c WHERE c.object_id = OBJECT_ID('dbo.EmployeeLoanDeductions')
             AND ((c.name = N'ReversedAt' AND (c.system_type_id <> TYPE_ID('datetime2') OR c.is_nullable = 0))
               OR (c.name = N'ReversalEntryId' AND (c.system_type_id <> TYPE_ID('int') OR c.is_nullable = 0))))
 THROW 53102,'A reversal column already exists with another type or NOT NULL. Stop and look.',1;

-- the new keys must hold over the LIVE rows. Before this slice every row is live; on a re-run a reversed row and the
-- re-run's live row legitimately share a period, so only rows with ReversedAt IS NULL count (dynamic: the column may be
-- absent on the first run).
DECLARE @dupPay int = 0, @dupLoan int = 0;
IF COL_LENGTH(N'dbo.Payslips', N'ReversedAt') IS NULL
  SELECT @dupPay = COUNT(*) FROM (SELECT 1 AS x FROM dbo.Payslips GROUP BY [CompanyID], [Year], [Month], [EmployeeID] HAVING COUNT(*) > 1) d;
ELSE
  EXEC sp_executesql N'SELECT @n = COUNT(*) FROM (SELECT 1 AS x FROM dbo.Payslips WHERE [ReversedAt] IS NULL GROUP BY [CompanyID], [Year], [Month], [EmployeeID] HAVING COUNT(*) > 1) d;', N'@n int OUTPUT', @n = @dupPay OUTPUT;
IF COL_LENGTH(N'dbo.EmployeeLoanDeductions', N'ReversedAt') IS NULL
  SELECT @dupLoan = COUNT(*) FROM (SELECT 1 AS x FROM dbo.EmployeeLoanDeductions GROUP BY [LoanID], [Year], [Month] HAVING COUNT(*) > 1) d;
ELSE
  EXEC sp_executesql N'SELECT @n = COUNT(*) FROM (SELECT 1 AS x FROM dbo.EmployeeLoanDeductions WHERE [ReversedAt] IS NULL GROUP BY [LoanID], [Year], [Month] HAVING COUNT(*) > 1) d;', N'@n int OUTPUT', @n = @dupLoan OUTPUT;
IF @dupPay > 0
BEGIN
  PRINT CONCAT(N'dbo.Payslips: ', @dupPay, N' employee-month(s) hold two live payslips.');
  THROW 53101,'dbo.Payslips holds two live payslips for one employee and month. Nothing was changed; look at them first.',1;
END
IF @dupLoan > 0
BEGIN
  PRINT CONCAT(N'dbo.EmployeeLoanDeductions: ', @dupLoan, N' loan-month(s) hold two live deductions.');
  THROW 53101,'dbo.EmployeeLoanDeductions holds two live deductions for one loan and month. Nothing was changed; look at them first.',1;
END

IF COL_LENGTH(N'dbo.Payslips', N'ReversedAt') IS NULL ALTER TABLE dbo.Payslips ADD [ReversedAt] datetime2 NULL;
IF COL_LENGTH(N'dbo.Payslips', N'ReversedByEmployeeId') IS NULL ALTER TABLE dbo.Payslips ADD [ReversedByEmployeeId] int NULL;
IF COL_LENGTH(N'dbo.Payslips', N'ReversalEntryId') IS NULL ALTER TABLE dbo.Payslips ADD [ReversalEntryId] int NULL;
IF COL_LENGTH(N'dbo.EmployeeLoanDeductions', N'ReversedAt') IS NULL ALTER TABLE dbo.EmployeeLoanDeductions ADD [ReversedAt] datetime2 NULL;
IF COL_LENGTH(N'dbo.EmployeeLoanDeductions', N'ReversalEntryId') IS NULL ALTER TABLE dbo.EmployeeLoanDeductions ADD [ReversalEntryId] int NULL;

-- the old, unfiltered keys go: dropped by name AND parent, so a same-named object on another table is never touched
IF EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = N'UX_Payslip_Emp_Period' AND parent_object_id = OBJECT_ID(N'dbo.Payslips'))
  ALTER TABLE dbo.Payslips DROP CONSTRAINT [UX_Payslip_Emp_Period];
IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_Payslip_Emp_Period' AND object_id = OBJECT_ID(N'dbo.Payslips'))
  DROP INDEX [UX_Payslip_Emp_Period] ON dbo.Payslips;
IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_EmployeeLoanDeductions_Loan_Period' AND object_id = OBJECT_ID(N'dbo.EmployeeLoanDeductions'))
  DROP INDEX [UX_EmployeeLoanDeductions_Loan_Period] ON dbo.EmployeeLoanDeductions;

-- dynamic SQL: the filter names a column this same batch has just added
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_Payslips_Live_Period' AND object_id = OBJECT_ID(N'dbo.Payslips'))
  EXEC (N'CREATE UNIQUE NONCLUSTERED INDEX [UX_Payslips_Live_Period] ON dbo.Payslips ([CompanyID], [Year], [Month], [EmployeeID]) WHERE [ReversedAt] IS NULL;');
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_EmployeeLoanDeductions_Live_Period' AND object_id = OBJECT_ID(N'dbo.EmployeeLoanDeductions'))
  EXEC (N'CREATE UNIQUE NONCLUSTERED INDEX [UX_EmployeeLoanDeductions_Live_Period] ON dbo.EmployeeLoanDeductions ([LoanID], [Year], [Month]) WHERE [ReversedAt] IS NULL;');

-- read-back: five columns of the right type, both old keys gone, both new keys unique, filtered and of the right columns
IF (SELECT COUNT(*) FROM sys.columns c WHERE c.object_id = OBJECT_ID('dbo.Payslips') AND c.is_nullable = 1
      AND ((c.name = N'ReversedAt' AND c.system_type_id = TYPE_ID('datetime2'))
        OR (c.name IN (N'ReversedByEmployeeId', N'ReversalEntryId') AND c.system_type_id = TYPE_ID('int')))) <> 3
   OR (SELECT COUNT(*) FROM sys.columns c WHERE c.object_id = OBJECT_ID('dbo.EmployeeLoanDeductions') AND c.is_nullable = 1
      AND ((c.name = N'ReversedAt' AND c.system_type_id = TYPE_ID('datetime2'))
        OR (c.name = N'ReversalEntryId' AND c.system_type_id = TYPE_ID('int')))) <> 2
 THROW 53103,'Read-back: a reversal column is missing or of the wrong type.',1;
IF EXISTS (SELECT 1 FROM sys.indexes WHERE name IN (N'UX_Payslip_Emp_Period', N'UX_EmployeeLoanDeductions_Loan_Period')
             AND object_id IN (OBJECT_ID('dbo.Payslips'), OBJECT_ID('dbo.EmployeeLoanDeductions')))
   OR EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = N'UX_Payslip_Emp_Period' AND parent_object_id = OBJECT_ID('dbo.Payslips'))
 THROW 53103,'Read-back: an old unfiltered period key survived; it must be gone.',1;
IF NOT EXISTS (SELECT 1 FROM sys.indexes i WHERE i.object_id = OBJECT_ID('dbo.Payslips') AND i.name = N'UX_Payslips_Live_Period'
                 AND i.is_unique = 1 AND i.has_filter = 1 AND i.filter_definition = N'([ReversedAt] IS NULL)'
                 AND (SELECT STRING_AGG(COL_NAME(ic.object_id, ic.column_id), N',') WITHIN GROUP (ORDER BY ic.key_ordinal)
                      FROM sys.index_columns ic WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 0)
                     = N'CompanyID,Year,Month,EmployeeID')
 THROW 53103,'Read-back: UX_Payslips_Live_Period is missing, not unique, unfiltered or of the wrong columns.',1;
IF NOT EXISTS (SELECT 1 FROM sys.indexes i WHERE i.object_id = OBJECT_ID('dbo.EmployeeLoanDeductions') AND i.name = N'UX_EmployeeLoanDeductions_Live_Period'
                 AND i.is_unique = 1 AND i.has_filter = 1 AND i.filter_definition = N'([ReversedAt] IS NULL)'
                 AND (SELECT STRING_AGG(COL_NAME(ic.object_id, ic.column_id), N',') WITHIN GROUP (ORDER BY ic.key_ordinal)
                      FROM sys.index_columns ic WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 0)
                     = N'LoanID,Year,Month')
 THROW 53103,'Read-back: UX_EmployeeLoanDeductions_Live_Period is missing, not unique, unfiltered or of the wrong columns.',1;

COMMIT TRANSACTION;
PRINT N'hr_p0_payroll_reversal: OK';
