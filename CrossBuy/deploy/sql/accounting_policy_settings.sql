-- Accounting policy settings (owner 2026-12-18: a policy choice is a company setting, not a fixed answer).
-- TWO NEW columns on dbo.AccountingSettings, each defaulting to TODAY'S behaviour, so nothing changes until a company
-- picks the other option on Accounting > Roles & settings > Accounting policies. Changing a setting never rewrites a
-- document already posted.
--   PurchaseReturnCostBasis  nvarchar(20) NOT NULL DEFAULT N'Average'   (GAPS section 13 0.2)
--       Average  a purchase return leaves stock at the moving average cost (today).
--       Invoice  it leaves at the cost the original invoice received the goods at.
--   WoPartialReceiptCost     nvarchar(20) NOT NULL DEFAULT N'DayEstimate' (GAPS section 14 0.3b)
--       DayEstimate   every partial receipt of a work order is booked at that day's estimate (today).
--       FirstReceipt  every later receipt of the order reuses the unit cost its first receipt was booked at.
-- Each column carries a CHECK of its own values, pinned to this table.
-- Additive and idempotent: a re-run adds nothing that exists. No data is written; existing rows take the default.
-- RUN with sqlcmd -I -b on ONE connection (XACT_ABORT rolls everything back on any failure). A read-back THROWs
-- 52571 if a column, its type, length, nullability, default or check differs from this file.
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
 THROW 52570,'dbo.AccountingSettings (CompanyID) is missing. Stop and look.',1;

IF COL_LENGTH('dbo.AccountingSettings','PurchaseReturnCostBasis') IS NULL
 ALTER TABLE [dbo].[AccountingSettings] ADD [PurchaseReturnCostBasis] nvarchar(20) NOT NULL
  CONSTRAINT [DF_AccountingSettings_PurchaseReturnCostBasis] DEFAULT (N'Average');

IF COL_LENGTH('dbo.AccountingSettings','WoPartialReceiptCost') IS NULL
 ALTER TABLE [dbo].[AccountingSettings] ADD [WoPartialReceiptCost] nvarchar(20) NOT NULL
  CONSTRAINT [DF_AccountingSettings_WoPartialReceiptCost] DEFAULT (N'DayEstimate');

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = N'CK_AccountingSettings_PurchaseReturnCostBasis' AND parent_object_id = OBJECT_ID(N'dbo.AccountingSettings'))
 EXEC(N'ALTER TABLE [dbo].[AccountingSettings] WITH CHECK ADD CONSTRAINT [CK_AccountingSettings_PurchaseReturnCostBasis]
        CHECK ([PurchaseReturnCostBasis] IN (N''Average'', N''Invoice''))');

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = N'CK_AccountingSettings_WoPartialReceiptCost' AND parent_object_id = OBJECT_ID(N'dbo.AccountingSettings'))
 EXEC(N'ALTER TABLE [dbo].[AccountingSettings] WITH CHECK ADD CONSTRAINT [CK_AccountingSettings_WoPartialReceiptCost]
        CHECK ([WoPartialReceiptCost] IN (N''DayEstimate'', N''FirstReceipt''))');

-- read-back: exactly the shape above, or nothing at all
IF (SELECT COUNT(*) FROM sys.columns c
    JOIN sys.default_constraints d ON d.parent_object_id = c.object_id AND d.parent_column_id = c.column_id
    WHERE c.object_id = OBJECT_ID(N'dbo.AccountingSettings')
      AND ((c.name = N'PurchaseReturnCostBasis' AND d.definition = N'(N''Average'')')
        OR (c.name = N'WoPartialReceiptCost'    AND d.definition = N'(N''DayEstimate'')'))
      AND TYPE_NAME(c.system_type_id) = N'nvarchar' AND c.max_length = 40 AND c.is_nullable = 0) <> 2
 OR (SELECT COUNT(*) FROM sys.check_constraints
     WHERE parent_object_id = OBJECT_ID(N'dbo.AccountingSettings') AND is_disabled = 0 AND is_not_trusted = 0
       AND name IN (N'CK_AccountingSettings_PurchaseReturnCostBasis', N'CK_AccountingSettings_WoPartialReceiptCost')) <> 2
 THROW 52571,'dbo.AccountingSettings policy columns do not match this slice (type, length, nullability, default or check). Stop and look.',1;

COMMIT TRANSACTION;
PRINT N'accounting_policy_settings: OK';
