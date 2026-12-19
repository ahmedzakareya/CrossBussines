-- GAPS section 19 PHASE 0 (sales representatives): three additive columns and one unique index.
--   AccountingSettings.RepCollectionRight nvarchar(20) NOT NULL DEFAULT N'Pay'   (0.1)
--       Pay       a rep collects from a customer only with the accounting "pay" right (today's behaviour).
--       OwnRoute  a rep may also collect - into a cash account only - from a customer on one of HIS active routes,
--                 without "pay" (which also opens supplier payments, payroll and transfers).
--   SalesOrders.RepEmployeeID int NULL, FK -> Employee(ID)   (0.4) the rep who took the order on the phone.
--   SalesOrders.ClientKey nvarchar(64) NULL                    (0.4) the phone's own key for the order, so a retry on a
--       weak network returns the first order instead of saving a second one.
--   UX_SalesOrders_Company_ClientKey UNIQUE (CompanyID, ClientKey) WHERE ClientKey IS NOT NULL.
-- Additive and idempotent: a re-run adds nothing that exists. No data is written; existing rows take the default / NULL.
-- RUN with sqlcmd -I -b on ONE connection (XACT_ABORT rolls everything back on any failure). A read-back THROWs
-- 52591 if a column, its type, length, nullability, default, check, key or index differs from this file.
-- DEPLOY ORDER: this slice BEFORE the code that maps the three columns.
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
 OR OBJECT_ID('dbo.SalesOrders','U') IS NULL OR COL_LENGTH('dbo.SalesOrders','CompanyID') IS NULL
 OR OBJECT_ID('dbo.Employee','U') IS NULL
 THROW 52590,'dbo.AccountingSettings, dbo.SalesOrders or dbo.Employee is missing. Stop and look.',1;

IF COL_LENGTH('dbo.AccountingSettings','RepCollectionRight') IS NULL
 ALTER TABLE [dbo].[AccountingSettings] ADD [RepCollectionRight] nvarchar(20) NOT NULL
  CONSTRAINT [DF_AccountingSettings_RepCollectionRight] DEFAULT (N'Pay');

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = N'CK_AccountingSettings_RepCollectionRight' AND parent_object_id = OBJECT_ID(N'dbo.AccountingSettings'))
 EXEC(N'ALTER TABLE [dbo].[AccountingSettings] WITH CHECK ADD CONSTRAINT [CK_AccountingSettings_RepCollectionRight]
        CHECK ([RepCollectionRight] IN (N''Pay'', N''OwnRoute''))');

IF COL_LENGTH('dbo.SalesOrders','RepEmployeeID') IS NULL
 ALTER TABLE [dbo].[SalesOrders] ADD [RepEmployeeID] int NULL;

IF COL_LENGTH('dbo.SalesOrders','ClientKey') IS NULL
 ALTER TABLE [dbo].[SalesOrders] ADD [ClientKey] nvarchar(64) NULL;

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_SalesOrders_RepEmployee' AND parent_object_id = OBJECT_ID(N'dbo.SalesOrders'))
 EXEC(N'ALTER TABLE [dbo].[SalesOrders] WITH CHECK ADD CONSTRAINT [FK_SalesOrders_RepEmployee]
        FOREIGN KEY ([RepEmployeeID]) REFERENCES [dbo].[Employee] ([ID])');

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_SalesOrders_Company_ClientKey' AND object_id = OBJECT_ID(N'dbo.SalesOrders'))
 EXEC(N'CREATE UNIQUE INDEX [UX_SalesOrders_Company_ClientKey] ON [dbo].[SalesOrders] ([CompanyID], [ClientKey])
        WHERE [ClientKey] IS NOT NULL');

-- read-back: exactly the shape above, or nothing at all
IF NOT EXISTS (SELECT 1 FROM sys.columns c
    JOIN sys.default_constraints d ON d.parent_object_id = c.object_id AND d.parent_column_id = c.column_id
    WHERE c.object_id = OBJECT_ID(N'dbo.AccountingSettings') AND c.name = N'RepCollectionRight'
      AND d.definition = N'(N''Pay'')' AND TYPE_NAME(c.system_type_id) = N'nvarchar' AND c.max_length = 40 AND c.is_nullable = 0)
 OR NOT EXISTS (SELECT 1 FROM sys.check_constraints
     WHERE parent_object_id = OBJECT_ID(N'dbo.AccountingSettings') AND name = N'CK_AccountingSettings_RepCollectionRight'
       AND is_disabled = 0 AND is_not_trusted = 0)
 OR NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.SalesOrders') AND name = N'RepEmployeeID'
     AND TYPE_NAME(system_type_id) = N'int' AND is_nullable = 1)
 OR NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.SalesOrders') AND name = N'ClientKey'
     AND TYPE_NAME(system_type_id) = N'nvarchar' AND max_length = 128 AND is_nullable = 1)
 OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_SalesOrders_RepEmployee'
     AND parent_object_id = OBJECT_ID(N'dbo.SalesOrders') AND referenced_object_id = OBJECT_ID(N'dbo.Employee')
     AND is_disabled = 0 AND is_not_trusted = 0)
 OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_SalesOrders_Company_ClientKey' AND object_id = OBJECT_ID(N'dbo.SalesOrders')
     AND is_unique = 1 AND has_filter = 1 AND filter_definition = N'([ClientKey] IS NOT NULL)')
 THROW 52591,'The section 19 phase 0 columns do not match this slice (type, length, nullability, default, check, key or index). Stop and look.',1;

COMMIT TRANSACTION;
PRINT N'sales_rep_phase0: OK';
