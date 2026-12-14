-- ACCOUNTING PHASE 1 — fixed assets done right (ACCOUNTING-GAPS-BRIEF item 16): declining-balance and units-of-production
-- methods besides straight-line, part-month (daily) proration, revaluation, impairment, and transfer between branches or
-- cost centres.
-- Additive and idempotent: safe to run more than once. Nothing is dropped, no existing value is changed, no data is written,
-- and no trigger is created. Apply BEFORE the code that reads the new columns.
--   FixedAssets        + 9 columns, each NULL or with a named default that keeps today's behaviour for every existing row
--                        (straight-line, whole months, nothing impaired, no branch). Code that inserts without them
--                        (the goods-receipt capitalisation in StockService, an older build) still inserts valid rows.
--   AssetCategories    + 4 columns (all NULL): the declining factor and the three accounts a revaluation or an impairment
--                        posts to. A category without them simply cannot be revalued or impaired; the code refuses and
--                        names the category. No account is ever guessed.
--   FixedAssetAdjustments (new): one row per revaluation, impairment, transfer or disposal, with the carrying amount before
--                        and after, the split between equity and profit or loss, and its journal entry. Never deleted: a
--                        wrong revaluation is corrected by another one.
--   FixedAssetUsages   (new): the units an asset produced in a month, for the units-of-production method. One row per asset
--                        per month; the code refuses a month that has already been depreciated.
-- Blast radius: the monthly depreciation run, disposal, and the goods-receipt capitalisation write FixedAssets. The CHECKs
-- added to FixedAssets and AssetCategories accept every value any of them writes today (DepreciationMethod 'StraightLine',
-- the defaults below), and this script REFUSES (THROW 51765) rather than adding a CHECK that existing rows break.
-- No hosted service reads or writes these tables.
-- RUN ON ONE CONNECTION with sqlcmd -I -b (XACT_ABORT rolls everything back on any failure). Ends with a read-back that
-- THROWS 51766 if any object is missing, untrusted or disabled.
-- CreatedBy carries no FK to Employees on purpose: the record outlives a removed employee.
SET XACT_ABORT ON;
-- the ALTERs and foreign keys take schema locks on FixedAssets, AssetCategories, Accounts, CostCenters, Branches and
-- JournalEntries: give up after 60 seconds (error 1222, rolled back whole by XACT_ABORT) instead of queueing behind a blocker
SET LOCK_TIMEOUT 60000;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.FixedAssets','U') IS NULL OR OBJECT_ID('dbo.AssetCategories','U') IS NULL OR OBJECT_ID('dbo.Accounts','U') IS NULL
   OR OBJECT_ID('dbo.CostCenters','U') IS NULL OR OBJECT_ID('dbo.Branches','U') IS NULL OR OBJECT_ID('dbo.JournalEntries','U') IS NULL
 THROW 51764,'FixedAssets, AssetCategories, Accounts, CostCenters, Branches and JournalEntries must exist first.',1;

-- An integrity key refuses loudly: a method outside the three this code knows would break the CHECK below. Name the rows.
IF EXISTS (SELECT 1 FROM dbo.FixedAssets WHERE ([DepreciationMethod] IS NULL OR [DepreciationMethod] NOT IN (N'StraightLine',N'DecliningBalance',N'UnitsOfProduction')))
   OR EXISTS (SELECT 1 FROM dbo.AssetCategories WHERE ([DepreciationMethod] IS NULL OR [DepreciationMethod] NOT IN (N'StraightLine',N'DecliningBalance',N'UnitsOfProduction')))
BEGIN
  DECLARE @bad nvarchar(2048) = LEFT(N'Rows with an unknown depreciation method (fix them first): '
    + ISNULL((SELECT N'FixedAssets#' + CAST([ID] AS nvarchar(12)) + N'=' + ISNULL([DepreciationMethod], N'NULL') + N' ' FROM dbo.FixedAssets
              WHERE ([DepreciationMethod] IS NULL OR [DepreciationMethod] NOT IN (N'StraightLine',N'DecliningBalance',N'UnitsOfProduction')) FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), N'')
    + ISNULL((SELECT N'AssetCategories#' + CAST([ID] AS nvarchar(12)) + N'=' + ISNULL([DepreciationMethod], N'NULL') + N' ' FROM dbo.AssetCategories
              WHERE ([DepreciationMethod] IS NULL OR [DepreciationMethod] NOT IN (N'StraightLine',N'DecliningBalance',N'UnitsOfProduction')) FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), N''), 2048);
  THROW 51765, @bad, 1;
END

-- ---------------------------------------------------------------- FixedAssets: new columns
IF COL_LENGTH(N'dbo.FixedAssets',N'DecliningFactor') IS NULL
 ALTER TABLE dbo.FixedAssets ADD [DecliningFactor] decimal(9,4) NULL;            -- 2 = double-declining; only for DecliningBalance
IF COL_LENGTH(N'dbo.FixedAssets',N'TotalUnits') IS NULL
 ALTER TABLE dbo.FixedAssets ADD [TotalUnits] decimal(19,4) NULL;                -- the units it will produce over its life; only for UnitsOfProduction
IF COL_LENGTH(N'dbo.FixedAssets',N'UnitsUsed') IS NULL
 ALTER TABLE dbo.FixedAssets ADD [UnitsUsed] decimal(19,4) NOT NULL CONSTRAINT DF_FixedAssets_UnitsUsed DEFAULT (0);
IF COL_LENGTH(N'dbo.FixedAssets',N'ProrationBasis') IS NULL
 ALTER TABLE dbo.FixedAssets ADD [ProrationBasis] nvarchar(10) NOT NULL CONSTRAINT DF_FixedAssets_ProrationBasis DEFAULT (N'FullMonth');
IF COL_LENGTH(N'dbo.FixedAssets',N'AccumulatedImpairment') IS NULL
 ALTER TABLE dbo.FixedAssets ADD [AccumulatedImpairment] decimal(19,4) NOT NULL CONSTRAINT DF_FixedAssets_AccumImpairment DEFAULT (0);
IF COL_LENGTH(N'dbo.FixedAssets',N'RevaluationSurplus') IS NULL
 ALTER TABLE dbo.FixedAssets ADD [RevaluationSurplus] decimal(19,4) NOT NULL CONSTRAINT DF_FixedAssets_RevalSurplus DEFAULT (0);
IF COL_LENGTH(N'dbo.FixedAssets',N'ChargedLosses') IS NULL                       -- decreases charged to profit or loss, not yet reversed
 ALTER TABLE dbo.FixedAssets ADD [ChargedLosses] decimal(19,4) NOT NULL CONSTRAINT DF_FixedAssets_ChargedLosses DEFAULT (0);
IF COL_LENGTH(N'dbo.FixedAssets',N'RemeasuredAt') IS NULL                        -- last revaluation or impairment: straight-line then spreads what is left
 ALTER TABLE dbo.FixedAssets ADD [RemeasuredAt] date NULL;
IF COL_LENGTH(N'dbo.FixedAssets',N'BranchId') IS NULL
 ALTER TABLE dbo.FixedAssets ADD [BranchId] int NULL;

-- The constraints name columns added above, so each goes through EXEC (a static statement would not compile in this batch).
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_FixedAssets_Method' AND parent_object_id = OBJECT_ID(N'dbo.FixedAssets'))
 EXEC(N'ALTER TABLE dbo.FixedAssets WITH CHECK ADD CONSTRAINT CK_FixedAssets_Method CHECK ([DepreciationMethod] IS NOT NULL AND [DepreciationMethod] IN (N''StraightLine'',N''DecliningBalance'',N''UnitsOfProduction''));');
-- a declining-balance asset names its factor, and a units-of-production asset its total units (a NULL would pass a bare > 0)
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_FixedAssets_Factor' AND parent_object_id = OBJECT_ID(N'dbo.FixedAssets'))
 EXEC(N'ALTER TABLE dbo.FixedAssets WITH CHECK ADD CONSTRAINT CK_FixedAssets_Factor CHECK ([DepreciationMethod] <> N''DecliningBalance'' OR ([DecliningFactor] IS NOT NULL AND [DecliningFactor] > 0 AND [DecliningFactor] <= 4));');
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_FixedAssets_Units' AND parent_object_id = OBJECT_ID(N'dbo.FixedAssets'))
 EXEC(N'ALTER TABLE dbo.FixedAssets WITH CHECK ADD CONSTRAINT CK_FixedAssets_Units CHECK ([DepreciationMethod] <> N''UnitsOfProduction'' OR ([TotalUnits] IS NOT NULL AND [TotalUnits] > 0));');
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_FixedAssets_UnitsUsed' AND parent_object_id = OBJECT_ID(N'dbo.FixedAssets'))
 EXEC(N'ALTER TABLE dbo.FixedAssets WITH CHECK ADD CONSTRAINT CK_FixedAssets_UnitsUsed CHECK ([UnitsUsed] >= 0);');
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_FixedAssets_Proration' AND parent_object_id = OBJECT_ID(N'dbo.FixedAssets'))
 EXEC(N'ALTER TABLE dbo.FixedAssets WITH CHECK ADD CONSTRAINT CK_FixedAssets_Proration CHECK ([ProrationBasis] IN (N''FullMonth'',N''Daily''));');
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_FixedAssets_Remeasure' AND parent_object_id = OBJECT_ID(N'dbo.FixedAssets'))
 EXEC(N'ALTER TABLE dbo.FixedAssets WITH CHECK ADD CONSTRAINT CK_FixedAssets_Remeasure CHECK ([AccumulatedImpairment] >= 0 AND [RevaluationSurplus] >= 0 AND [ChargedLosses] >= 0);');
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_FixedAssets_Branch' AND parent_object_id = OBJECT_ID(N'dbo.FixedAssets'))
 EXEC(N'ALTER TABLE dbo.FixedAssets WITH CHECK ADD CONSTRAINT FK_FixedAssets_Branch FOREIGN KEY ([BranchId]) REFERENCES dbo.Branches([ID]);');

-- ---------------------------------------------------------------- AssetCategories: new columns
IF COL_LENGTH(N'dbo.AssetCategories',N'DecliningFactor') IS NULL
 ALTER TABLE dbo.AssetCategories ADD [DecliningFactor] decimal(9,4) NULL;
IF COL_LENGTH(N'dbo.AssetCategories',N'RevaluationSurplusAccountId') IS NULL
 ALTER TABLE dbo.AssetCategories ADD [RevaluationSurplusAccountId] int NULL;   -- equity: increases go here
IF COL_LENGTH(N'dbo.AssetCategories',N'ImpairmentLossAccountId') IS NULL
 ALTER TABLE dbo.AssetCategories ADD [ImpairmentLossAccountId] int NULL;       -- profit or loss: impairments and revaluation decreases
IF COL_LENGTH(N'dbo.AssetCategories',N'AccumImpairmentAccountId') IS NULL
 ALTER TABLE dbo.AssetCategories ADD [AccumImpairmentAccountId] int NULL;      -- contra-asset: accumulated impairment
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_AssetCategories_Method' AND parent_object_id = OBJECT_ID(N'dbo.AssetCategories'))
 EXEC(N'ALTER TABLE dbo.AssetCategories WITH CHECK ADD CONSTRAINT CK_AssetCategories_Method CHECK ([DepreciationMethod] IS NOT NULL AND [DepreciationMethod] IN (N''StraightLine'',N''DecliningBalance'',N''UnitsOfProduction''));');
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_AssetCategories_Factor' AND parent_object_id = OBJECT_ID(N'dbo.AssetCategories'))
 EXEC(N'ALTER TABLE dbo.AssetCategories WITH CHECK ADD CONSTRAINT CK_AssetCategories_Factor CHECK ([DecliningFactor] IS NULL OR ([DecliningFactor] > 0 AND [DecliningFactor] <= 4));');
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_AssetCategories_RevalSurplusAcc' AND parent_object_id = OBJECT_ID(N'dbo.AssetCategories'))
 EXEC(N'ALTER TABLE dbo.AssetCategories WITH CHECK ADD CONSTRAINT FK_AssetCategories_RevalSurplusAcc FOREIGN KEY ([RevaluationSurplusAccountId]) REFERENCES dbo.Accounts([ID]);');
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_AssetCategories_ImpairLossAcc' AND parent_object_id = OBJECT_ID(N'dbo.AssetCategories'))
 EXEC(N'ALTER TABLE dbo.AssetCategories WITH CHECK ADD CONSTRAINT FK_AssetCategories_ImpairLossAcc FOREIGN KEY ([ImpairmentLossAccountId]) REFERENCES dbo.Accounts([ID]);');
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_AssetCategories_AccumImpairAcc' AND parent_object_id = OBJECT_ID(N'dbo.AssetCategories'))
 EXEC(N'ALTER TABLE dbo.AssetCategories WITH CHECK ADD CONSTRAINT FK_AssetCategories_AccumImpairAcc FOREIGN KEY ([AccumImpairmentAccountId]) REFERENCES dbo.Accounts([ID]);');

-- ---------------------------------------------------------------- FixedAssetAdjustments
IF OBJECT_ID('dbo.FixedAssetAdjustments','U') IS NULL
CREATE TABLE dbo.FixedAssetAdjustments (
  [ID]               int IDENTITY(1,1) NOT NULL CONSTRAINT PK_FixedAssetAdjustments PRIMARY KEY,
  [CompanyID]        int NOT NULL,
  [FixedAssetId]     int NOT NULL CONSTRAINT FK_FixedAssetAdjustments_Asset REFERENCES dbo.FixedAssets([ID]),
  [Kind]             nvarchar(20) NOT NULL CONSTRAINT CK_FixedAssetAdjustments_Kind CHECK ([Kind] IN (N'Revaluation',N'Impairment',N'Transfer',N'Disposal')),
  [EffectiveDate]    date NOT NULL,
  [CarryingBefore]   decimal(19,4) NOT NULL,
  [CarryingAfter]    decimal(19,4) NOT NULL,
  [Amount]           decimal(19,4) NOT NULL CONSTRAINT DF_FixedAssetAdjustments_Amount DEFAULT (0),  -- fair value, recoverable amount or proceeds
  [ToSurplus]        decimal(19,4) NOT NULL CONSTRAINT DF_FixedAssetAdjustments_ToSurplus DEFAULT (0),  -- + into equity, - out of it
  [ToProfitOrLoss]   decimal(19,4) NOT NULL CONSTRAINT DF_FixedAssetAdjustments_ToPl DEFAULT (0),      -- + a gain, - a loss
  [Depreciation]     decimal(19,4) NOT NULL CONSTRAINT DF_FixedAssetAdjustments_Depreciation DEFAULT (0),  -- a disposal's last part-month
  [FromCostCenterId] int NULL CONSTRAINT FK_FixedAssetAdjustments_FromCc REFERENCES dbo.CostCenters([ID]),
  [ToCostCenterId]   int NULL CONSTRAINT FK_FixedAssetAdjustments_ToCc REFERENCES dbo.CostCenters([ID]),
  [FromBranchId]     int NULL CONSTRAINT FK_FixedAssetAdjustments_FromBranch REFERENCES dbo.Branches([ID]),
  [ToBranchId]       int NULL CONSTRAINT FK_FixedAssetAdjustments_ToBranch REFERENCES dbo.Branches([ID]),
  [JournalEntryId]   int NULL CONSTRAINT FK_FixedAssetAdjustments_Journal REFERENCES dbo.JournalEntries([ID]),
  [Reason]           nvarchar(400) NOT NULL CONSTRAINT CK_FixedAssetAdjustments_Reason CHECK (LEN([Reason]) > 0),
  [CreatedBy]        int NOT NULL,
  [CreatedAt]        datetime2 NOT NULL CONSTRAINT DF_FixedAssetAdjustments_CreatedAt DEFAULT (SYSUTCDATETIME()),
  CONSTRAINT CK_FixedAssetAdjustments_Amounts CHECK ([CarryingBefore] >= 0 AND [CarryingAfter] >= 0 AND [Amount] >= 0 AND [Depreciation] >= 0),
  -- a person made it: a NULL would pass a bare > 0 (a CHECK passes UNKNOWN)
  CONSTRAINT CK_FixedAssetAdjustments_By CHECK ([CreatedBy] IS NOT NULL AND [CreatedBy] > 0),
  -- a transfer moves the asset somewhere: to another cost centre or another branch
  CONSTRAINT CK_FixedAssetAdjustments_Transfer CHECK ([Kind] <> N'Transfer'
     OR ISNULL([FromCostCenterId],0) <> ISNULL([ToCostCenterId],0) OR ISNULL([FromBranchId],0) <> ISNULL([ToBranchId],0)),
  -- everything but a branch-only transfer moves money, so it names its journal entry
  CONSTRAINT CK_FixedAssetAdjustments_Journal CHECK ([JournalEntryId] IS NOT NULL
     OR ([Kind] = N'Transfer' AND ISNULL([FromCostCenterId],0) = ISNULL([ToCostCenterId],0)))
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_FixedAssetAdjustments_Asset' AND object_id = OBJECT_ID('dbo.FixedAssetAdjustments'))
   AND COL_LENGTH(N'dbo.FixedAssetAdjustments',N'FixedAssetId') IS NOT NULL AND COL_LENGTH(N'dbo.FixedAssetAdjustments',N'EffectiveDate') IS NOT NULL
 EXEC(N'CREATE INDEX IX_FixedAssetAdjustments_Asset ON dbo.FixedAssetAdjustments ([FixedAssetId],[EffectiveDate]);');
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_FixedAssetAdjustments_Company' AND object_id = OBJECT_ID('dbo.FixedAssetAdjustments'))
   AND COL_LENGTH(N'dbo.FixedAssetAdjustments',N'CompanyID') IS NOT NULL AND COL_LENGTH(N'dbo.FixedAssetAdjustments',N'EffectiveDate') IS NOT NULL
 EXEC(N'CREATE INDEX IX_FixedAssetAdjustments_Company ON dbo.FixedAssetAdjustments ([CompanyID],[EffectiveDate]);');

-- ---------------------------------------------------------------- FixedAssetUsages
IF OBJECT_ID('dbo.FixedAssetUsages','U') IS NULL
CREATE TABLE dbo.FixedAssetUsages (
  [ID]           int IDENTITY(1,1) NOT NULL CONSTRAINT PK_FixedAssetUsages PRIMARY KEY,
  [CompanyID]    int NOT NULL,
  [FixedAssetId] int NOT NULL CONSTRAINT FK_FixedAssetUsages_Asset REFERENCES dbo.FixedAssets([ID]),
  [PeriodDate]   date NOT NULL CONSTRAINT CK_FixedAssetUsages_MonthEnd CHECK ([PeriodDate] = EOMONTH([PeriodDate])),
  [Units]        decimal(19,4) NOT NULL CONSTRAINT CK_FixedAssetUsages_Units CHECK ([Units] >= 0),
  [Note]         nvarchar(200) NULL,
  [UpdatedBy]    int NOT NULL CONSTRAINT CK_FixedAssetUsages_By CHECK ([UpdatedBy] IS NOT NULL AND [UpdatedBy] > 0),
  [UpdatedAt]    datetime2 NOT NULL CONSTRAINT DF_FixedAssetUsages_UpdatedAt DEFAULT (SYSUTCDATETIME())
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_FixedAssetUsages_Month' AND object_id = OBJECT_ID('dbo.FixedAssetUsages'))
   AND COL_LENGTH(N'dbo.FixedAssetUsages',N'FixedAssetId') IS NOT NULL AND COL_LENGTH(N'dbo.FixedAssetUsages',N'PeriodDate') IS NOT NULL
 EXEC(N'CREATE UNIQUE INDEX UX_FixedAssetUsages_Month ON dbo.FixedAssetUsages ([FixedAssetId],[PeriodDate]);');

-- READ-BACK: an IF ... IS NULL skip on an object of another shape would otherwise end "successfully" on the wrong schema.
-- Every column, constraint and index this slice relies on must exist, be trusted and be enabled.
DECLARE @miss TABLE (n nvarchar(300) NOT NULL);
INSERT @miss (n) SELECT c.t + N'.' + c.c
FROM (VALUES (N'FixedAssets',N'DecliningFactor'),(N'FixedAssets',N'TotalUnits'),(N'FixedAssets',N'UnitsUsed'),(N'FixedAssets',N'ProrationBasis'),
             (N'FixedAssets',N'AccumulatedImpairment'),(N'FixedAssets',N'RevaluationSurplus'),(N'FixedAssets',N'ChargedLosses'),
             (N'FixedAssets',N'RemeasuredAt'),(N'FixedAssets',N'BranchId'),
             (N'AssetCategories',N'DecliningFactor'),(N'AssetCategories',N'RevaluationSurplusAccountId'),(N'AssetCategories',N'ImpairmentLossAccountId'),
             (N'AssetCategories',N'AccumImpairmentAccountId'),
             (N'FixedAssetAdjustments',N'ID'),(N'FixedAssetAdjustments',N'CompanyID'),(N'FixedAssetAdjustments',N'FixedAssetId'),(N'FixedAssetAdjustments',N'Kind'),
             (N'FixedAssetAdjustments',N'EffectiveDate'),(N'FixedAssetAdjustments',N'CarryingBefore'),(N'FixedAssetAdjustments',N'CarryingAfter'),
             (N'FixedAssetAdjustments',N'Amount'),(N'FixedAssetAdjustments',N'ToSurplus'),(N'FixedAssetAdjustments',N'ToProfitOrLoss'),
             (N'FixedAssetAdjustments',N'Depreciation'),(N'FixedAssetAdjustments',N'FromCostCenterId'),(N'FixedAssetAdjustments',N'ToCostCenterId'),
             (N'FixedAssetAdjustments',N'FromBranchId'),(N'FixedAssetAdjustments',N'ToBranchId'),(N'FixedAssetAdjustments',N'JournalEntryId'),
             (N'FixedAssetAdjustments',N'Reason'),(N'FixedAssetAdjustments',N'CreatedBy'),(N'FixedAssetAdjustments',N'CreatedAt'),
             (N'FixedAssetUsages',N'ID'),(N'FixedAssetUsages',N'CompanyID'),(N'FixedAssetUsages',N'FixedAssetId'),(N'FixedAssetUsages',N'PeriodDate'),
             (N'FixedAssetUsages',N'Units'),(N'FixedAssetUsages',N'Note'),(N'FixedAssetUsages',N'UpdatedBy'),(N'FixedAssetUsages',N'UpdatedAt')) c(t, c)
WHERE COL_LENGTH(N'dbo.' + c.t, c.c) IS NULL;
-- each FK pinned to its own column and its target column through sys.foreign_key_columns, not by name alone
INSERT @miss (n) SELECT k.n
FROM (VALUES (N'FK_FixedAssets_Branch',N'dbo.FixedAssets',N'BranchId',N'dbo.Branches'),
             (N'FK_AssetCategories_RevalSurplusAcc',N'dbo.AssetCategories',N'RevaluationSurplusAccountId',N'dbo.Accounts'),
             (N'FK_AssetCategories_ImpairLossAcc',N'dbo.AssetCategories',N'ImpairmentLossAccountId',N'dbo.Accounts'),
             (N'FK_AssetCategories_AccumImpairAcc',N'dbo.AssetCategories',N'AccumImpairmentAccountId',N'dbo.Accounts'),
             (N'FK_FixedAssetAdjustments_Asset',N'dbo.FixedAssetAdjustments',N'FixedAssetId',N'dbo.FixedAssets'),
             (N'FK_FixedAssetAdjustments_FromCc',N'dbo.FixedAssetAdjustments',N'FromCostCenterId',N'dbo.CostCenters'),
             (N'FK_FixedAssetAdjustments_ToCc',N'dbo.FixedAssetAdjustments',N'ToCostCenterId',N'dbo.CostCenters'),
             (N'FK_FixedAssetAdjustments_FromBranch',N'dbo.FixedAssetAdjustments',N'FromBranchId',N'dbo.Branches'),
             (N'FK_FixedAssetAdjustments_ToBranch',N'dbo.FixedAssetAdjustments',N'ToBranchId',N'dbo.Branches'),
             (N'FK_FixedAssetAdjustments_Journal',N'dbo.FixedAssetAdjustments',N'JournalEntryId',N'dbo.JournalEntries'),
             (N'FK_FixedAssetUsages_Asset',N'dbo.FixedAssetUsages',N'FixedAssetId',N'dbo.FixedAssets')) k(n, t, c, r)
WHERE NOT EXISTS (SELECT 1 FROM sys.foreign_keys f
                  JOIN sys.foreign_key_columns fc ON fc.constraint_object_id = f.object_id
                  WHERE f.name = k.n AND f.is_not_trusted = 0 AND f.is_disabled = 0
                    AND f.parent_object_id = OBJECT_ID(k.t) AND f.referenced_object_id = OBJECT_ID(k.r)
                    AND fc.parent_object_id = OBJECT_ID(k.t) AND fc.parent_column_id = COLUMNPROPERTY(OBJECT_ID(k.t), k.c, 'ColumnId')
                    AND fc.referenced_column_id = COLUMNPROPERTY(OBJECT_ID(k.r), N'ID', 'ColumnId')
                    AND (SELECT COUNT(*) FROM sys.foreign_key_columns z WHERE z.constraint_object_id = f.object_id) = 1);
INSERT @miss (n) SELECT k.n
FROM (VALUES (N'dbo.FixedAssets',N'CK_FixedAssets_Method'),(N'dbo.FixedAssets',N'CK_FixedAssets_Factor'),(N'dbo.FixedAssets',N'CK_FixedAssets_Units'),
             (N'dbo.FixedAssets',N'CK_FixedAssets_UnitsUsed'),(N'dbo.FixedAssets',N'CK_FixedAssets_Proration'),(N'dbo.FixedAssets',N'CK_FixedAssets_Remeasure'),
             (N'dbo.AssetCategories',N'CK_AssetCategories_Method'),(N'dbo.AssetCategories',N'CK_AssetCategories_Factor'),
             (N'dbo.FixedAssetAdjustments',N'CK_FixedAssetAdjustments_Kind'),(N'dbo.FixedAssetAdjustments',N'CK_FixedAssetAdjustments_Reason'),
             (N'dbo.FixedAssetAdjustments',N'CK_FixedAssetAdjustments_Amounts'),(N'dbo.FixedAssetAdjustments',N'CK_FixedAssetAdjustments_By'),
             (N'dbo.FixedAssetAdjustments',N'CK_FixedAssetAdjustments_Transfer'),(N'dbo.FixedAssetAdjustments',N'CK_FixedAssetAdjustments_Journal'),
             (N'dbo.FixedAssetUsages',N'CK_FixedAssetUsages_MonthEnd'),(N'dbo.FixedAssetUsages',N'CK_FixedAssetUsages_Units'),
             (N'dbo.FixedAssetUsages',N'CK_FixedAssetUsages_By')) k(t, n)
WHERE NOT EXISTS (SELECT 1 FROM sys.check_constraints x WHERE x.name = k.n AND x.is_not_trusted = 0 AND x.is_disabled = 0 AND x.parent_object_id = OBJECT_ID(k.t));
INSERT @miss (n) SELECT k.n
FROM (VALUES (N'dbo.FixedAssetAdjustments',N'PK_FixedAssetAdjustments',1,0),(N'dbo.FixedAssetAdjustments',N'IX_FixedAssetAdjustments_Asset',0,0),
             (N'dbo.FixedAssetAdjustments',N'IX_FixedAssetAdjustments_Company',0,0),
             (N'dbo.FixedAssetUsages',N'PK_FixedAssetUsages',1,0),(N'dbo.FixedAssetUsages',N'UX_FixedAssetUsages_Month',1,0)) k(t, n, u, f)
WHERE NOT EXISTS (SELECT 1 FROM sys.indexes i WHERE i.object_id = OBJECT_ID(k.t) AND i.name = k.n AND i.is_unique = k.u AND i.has_filter = k.f AND i.is_disabled = 0);
INSERT @miss (n) SELECT k.n
FROM (VALUES (N'dbo.FixedAssets',N'DF_FixedAssets_UnitsUsed'),(N'dbo.FixedAssets',N'DF_FixedAssets_ProrationBasis'),
             (N'dbo.FixedAssets',N'DF_FixedAssets_AccumImpairment'),(N'dbo.FixedAssets',N'DF_FixedAssets_RevalSurplus'),
             (N'dbo.FixedAssets',N'DF_FixedAssets_ChargedLosses'),
             (N'dbo.FixedAssetAdjustments',N'DF_FixedAssetAdjustments_Amount'),(N'dbo.FixedAssetAdjustments',N'DF_FixedAssetAdjustments_ToSurplus'),
             (N'dbo.FixedAssetAdjustments',N'DF_FixedAssetAdjustments_ToPl'),(N'dbo.FixedAssetAdjustments',N'DF_FixedAssetAdjustments_Depreciation'),
             (N'dbo.FixedAssetAdjustments',N'DF_FixedAssetAdjustments_CreatedAt'),
             (N'dbo.FixedAssetUsages',N'DF_FixedAssetUsages_UpdatedAt')) k(t, n)
WHERE NOT EXISTS (SELECT 1 FROM sys.default_constraints d WHERE d.name = k.n AND d.parent_object_id = OBJECT_ID(k.t));
-- existing rows must keep today's behaviour: whole-month proration by default (Daily would re-time every old asset)
IF NOT EXISTS (SELECT 1 FROM sys.default_constraints d WHERE d.name = N'DF_FixedAssets_ProrationBasis' AND d.parent_object_id = OBJECT_ID(N'dbo.FixedAssets')
               AND REPLACE(REPLACE(REPLACE(d.definition, N'(', N''), N')', N''), N'N''', N'''') = N'''FullMonth''')
  INSERT @miss (n) VALUES (N'DF_FixedAssets_ProrationBasis=FullMonth');
-- the new columns are nullable or defaulted: an old build that inserts without them must still succeed
INSERT @miss (n) SELECT N'FixedAssets.' + c.name + N' NOT NULL without a default'
FROM sys.columns c WHERE c.object_id = OBJECT_ID(N'dbo.FixedAssets') AND c.is_nullable = 0 AND c.default_object_id = 0
  AND c.name IN (N'DecliningFactor',N'TotalUnits',N'UnitsUsed',N'ProrationBasis',N'AccumulatedImpairment',N'RevaluationSurplus',N'ChargedLosses',N'RemeasuredAt',N'BranchId');
-- the assertion is the COUNT; the list is only the message (built with FOR XML, not by aggregate concatenation)
IF (SELECT COUNT(*) FROM @miss) > 0
BEGIN
  DECLARE @msg nvarchar(2048) = LEFT(N'Fixed-assets slice read-back failed; missing, untrusted or disabled: '
    + (SELECT n + N' ' FROM @miss FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 2048);
  THROW 51766, @msg, 1;
END

COMMIT TRANSACTION;
SELECT t.name AS [Table], (SELECT COUNT(*) FROM sys.partitions p WHERE p.object_id = t.object_id AND p.index_id IN (0,1) AND p.rows > 0) AS NonEmptyPartitions
FROM sys.tables t WHERE t.name IN (N'FixedAssetAdjustments',N'FixedAssetUsages') ORDER BY t.name;
