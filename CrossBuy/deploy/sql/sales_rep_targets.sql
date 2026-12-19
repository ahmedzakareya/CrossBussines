-- Monthly sales-rep targets (GAPS section 19 PHASE 1: targets per rep per month).
-- Until now a rep had only the daily target of a route, counted on each day the rep had visits: a month with three
-- idle days looked as good as a full month, and nobody could set what the rep should collect.
--   dbo.SalesRepTargets
--     ID               int IDENTITY   PK
--     CompanyID        int NOT NULL   CHECK > 0
--     RepEmployeeID    int NOT NULL   FK -> Employee(ID)
--     PeriodMonth      date NOT NULL  the first day of the month (CHECK DAY = 1)
--     SalesTarget      decimal(18,3) NOT NULL CHECK >= 0   the value of live orders the rep should bring in the month
--     CollectionTarget decimal(18,3) NOT NULL DEFAULT 0 CHECK >= 0   what the rep should collect in the month
--     CreatedBy        nvarchar(100) NULL, CreatedAt datetime2(3) NOT NULL
--     UpdatedBy        nvarchar(100) NULL, UpdatedAt datetime2(3) NULL
--   UX_SalesRepTargets_Company_Rep_Month UNIQUE (CompanyID, RepEmployeeID, PeriodMonth): one target per rep per month.
-- A month with no row keeps today's rule (the routes' daily target on each day with visits).
-- Additive and idempotent: a re-run adds nothing that exists. No data is written.
-- RUN with sqlcmd -I -b on ONE connection (XACT_ABORT rolls everything back on any failure). A read-back THROWs
-- 52601 if the table, a column, a check, the key or the index differs from this file.
-- DEPLOY ORDER: this slice BEFORE the code that maps dbo.SalesRepTargets.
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

IF OBJECT_ID('dbo.Employee','U') IS NULL
 THROW 52600,'dbo.Employee is missing. Stop and look.',1;

IF OBJECT_ID('dbo.SalesRepTargets','U') IS NULL
 CREATE TABLE [dbo].[SalesRepTargets] (
  [ID]               int IDENTITY(1,1) NOT NULL CONSTRAINT [PK_SalesRepTargets] PRIMARY KEY CLUSTERED,
  [CompanyID]        int            NOT NULL CONSTRAINT [CK_SalesRepTargets_Company] CHECK ([CompanyID] > 0),
  [RepEmployeeID]    int            NOT NULL CONSTRAINT [FK_SalesRepTargets_Rep] FOREIGN KEY REFERENCES [dbo].[Employee] ([ID]),
  [PeriodMonth]      date           NOT NULL CONSTRAINT [CK_SalesRepTargets_Month] CHECK (DAY([PeriodMonth]) = 1),
  [SalesTarget]      decimal(18,3)  NOT NULL CONSTRAINT [CK_SalesRepTargets_Sales] CHECK ([SalesTarget] >= 0),
  [CollectionTarget] decimal(18,3)  NOT NULL CONSTRAINT [DF_SalesRepTargets_Collection] DEFAULT (0)
                                             CONSTRAINT [CK_SalesRepTargets_Collection] CHECK ([CollectionTarget] >= 0),
  [CreatedBy]        nvarchar(100)  NULL,
  [CreatedAt]        datetime2(3)   NOT NULL,
  [UpdatedBy]        nvarchar(100)  NULL,
  [UpdatedAt]        datetime2(3)   NULL
 );

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_SalesRepTargets_Company_Rep_Month' AND object_id = OBJECT_ID(N'dbo.SalesRepTargets'))
 CREATE UNIQUE INDEX [UX_SalesRepTargets_Company_Rep_Month] ON [dbo].[SalesRepTargets] ([CompanyID], [RepEmployeeID], [PeriodMonth]);

-- read-back: exactly the shape above, or nothing at all
IF (SELECT COUNT(*) FROM sys.columns c WHERE c.object_id = OBJECT_ID(N'dbo.SalesRepTargets') AND (
      (c.name = N'ID'               AND TYPE_NAME(c.system_type_id) = N'int'       AND c.is_identity = 1 AND c.is_nullable = 0)
   OR (c.name = N'CompanyID'        AND TYPE_NAME(c.system_type_id) = N'int'       AND c.is_nullable = 0)
   OR (c.name = N'RepEmployeeID'    AND TYPE_NAME(c.system_type_id) = N'int'       AND c.is_nullable = 0)
   OR (c.name = N'PeriodMonth'      AND TYPE_NAME(c.system_type_id) = N'date'      AND c.is_nullable = 0)
   OR (c.name = N'SalesTarget'      AND TYPE_NAME(c.system_type_id) = N'decimal'   AND c.precision = 18 AND c.scale = 3 AND c.is_nullable = 0)
   OR (c.name = N'CollectionTarget' AND TYPE_NAME(c.system_type_id) = N'decimal'   AND c.precision = 18 AND c.scale = 3 AND c.is_nullable = 0)
   OR (c.name = N'CreatedBy'        AND TYPE_NAME(c.system_type_id) = N'nvarchar'  AND c.max_length = 200 AND c.is_nullable = 1)
   OR (c.name = N'CreatedAt'        AND TYPE_NAME(c.system_type_id) = N'datetime2' AND c.scale = 3 AND c.is_nullable = 0)
   OR (c.name = N'UpdatedBy'        AND TYPE_NAME(c.system_type_id) = N'nvarchar'  AND c.max_length = 200 AND c.is_nullable = 1)
   OR (c.name = N'UpdatedAt'        AND TYPE_NAME(c.system_type_id) = N'datetime2' AND c.scale = 3 AND c.is_nullable = 1))) <> 10
 OR (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.SalesRepTargets')) <> 10
 OR (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID(N'dbo.SalesRepTargets')
       AND name IN (N'CK_SalesRepTargets_Company', N'CK_SalesRepTargets_Month', N'CK_SalesRepTargets_Sales', N'CK_SalesRepTargets_Collection')
       AND is_disabled = 0 AND is_not_trusted = 0) <> 4
 OR NOT EXISTS (SELECT 1 FROM sys.default_constraints WHERE name = N'DF_SalesRepTargets_Collection'
                AND parent_object_id = OBJECT_ID(N'dbo.SalesRepTargets') AND definition = N'((0))')
 OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_SalesRepTargets_Rep'
                AND parent_object_id = OBJECT_ID(N'dbo.SalesRepTargets') AND referenced_object_id = OBJECT_ID(N'dbo.Employee')
                AND is_disabled = 0 AND is_not_trusted = 0)
 OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_SalesRepTargets_Company_Rep_Month'
                AND object_id = OBJECT_ID(N'dbo.SalesRepTargets') AND is_unique = 1 AND has_filter = 0)
 THROW 52601,'dbo.SalesRepTargets does not match this slice (a column, a check, the default, the key or the index). Stop and look.',1;

COMMIT TRANSACTION;
PRINT N'sales_rep_targets: OK';
