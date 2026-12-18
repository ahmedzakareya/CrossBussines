-- Payroll policy settings (owner 2026-12-18: a policy choice is a company setting, not a fixed answer; GAPS section 8 P0-3).
-- TWO NEW columns on dbo.AccountingSettings, each defaulting to what the product does today, so nothing changes until a
-- company picks the other option on Accounting > Roles & settings > Accounting policies. A setting never rewrites a
-- payroll entry already posted.
--   PayrollPostingDetail       nvarchar(20) NOT NULL DEFAULT N'Grouped'
--       Grouped      the payroll entry debits salaries and employer insurance grouped by cost center and branch (today).
--       PerEmployee  one salary line (and one employer-insurance line) per employee, same cost center and branch.
--   PayrollRerunAfterReversal  nvarchar(20) NOT NULL DEFAULT N'Allowed'
--       Allowed  a month whose payroll run was reversed can be run and posted again.
--       Blocked  a reversed month stays closed: its payroll cannot be posted again.
-- Each column carries a CHECK of its own values, pinned to this table.
-- Additive and idempotent: a re-run adds nothing that exists. No data is written; existing rows take the default.
-- RUN with sqlcmd -I -b on ONE connection (XACT_ABORT rolls everything back on any failure). A read-back THROWs
-- 53111 if a column, its type, length, nullability, default or check differs from this file.
-- DEPLOY ORDER: this slice BEFORE the code that maps the two columns (EF reads them on every AccountingSettings query).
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

IF OBJECT_ID('dbo.AccountingSettings','U') IS NULL OR COL_LENGTH('dbo.AccountingSettings','CompanyID') IS NULL
 THROW 53110,'dbo.AccountingSettings (CompanyID) is missing. Stop and look.',1;

IF COL_LENGTH('dbo.AccountingSettings','PayrollPostingDetail') IS NULL
 ALTER TABLE [dbo].[AccountingSettings] ADD [PayrollPostingDetail] nvarchar(20) NOT NULL
  CONSTRAINT [DF_AccountingSettings_PayrollPostingDetail] DEFAULT (N'Grouped');

IF COL_LENGTH('dbo.AccountingSettings','PayrollRerunAfterReversal') IS NULL
 ALTER TABLE [dbo].[AccountingSettings] ADD [PayrollRerunAfterReversal] nvarchar(20) NOT NULL
  CONSTRAINT [DF_AccountingSettings_PayrollRerunAfterReversal] DEFAULT (N'Allowed');

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = N'CK_AccountingSettings_PayrollPostingDetail' AND parent_object_id = OBJECT_ID(N'dbo.AccountingSettings'))
 EXEC(N'ALTER TABLE [dbo].[AccountingSettings] WITH CHECK ADD CONSTRAINT [CK_AccountingSettings_PayrollPostingDetail]
        CHECK ([PayrollPostingDetail] IN (N''Grouped'', N''PerEmployee''))');

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = N'CK_AccountingSettings_PayrollRerunAfterReversal' AND parent_object_id = OBJECT_ID(N'dbo.AccountingSettings'))
 EXEC(N'ALTER TABLE [dbo].[AccountingSettings] WITH CHECK ADD CONSTRAINT [CK_AccountingSettings_PayrollRerunAfterReversal]
        CHECK ([PayrollRerunAfterReversal] IN (N''Allowed'', N''Blocked''))');

-- read-back: exactly the shape above, or nothing at all
IF (SELECT COUNT(*) FROM sys.columns c
    JOIN sys.default_constraints d ON d.parent_object_id = c.object_id AND d.parent_column_id = c.column_id
    WHERE c.object_id = OBJECT_ID(N'dbo.AccountingSettings')
      AND ((c.name = N'PayrollPostingDetail' AND d.definition = N'(N''Grouped'')')
        OR (c.name = N'PayrollRerunAfterReversal'    AND d.definition = N'(N''Allowed'')'))
      AND TYPE_NAME(c.system_type_id) = N'nvarchar' AND c.max_length = 40 AND c.is_nullable = 0) <> 2
 OR (SELECT COUNT(*) FROM sys.check_constraints
     WHERE parent_object_id = OBJECT_ID(N'dbo.AccountingSettings') AND is_disabled = 0 AND is_not_trusted = 0
       AND name IN (N'CK_AccountingSettings_PayrollPostingDetail', N'CK_AccountingSettings_PayrollRerunAfterReversal')) <> 2
 THROW 53111,'dbo.AccountingSettings payroll policy columns do not match this slice (type, length, nullability, default or check). Stop and look.',1;

COMMIT TRANSACTION;
PRINT N'hr_payroll_policy_settings: OK';
