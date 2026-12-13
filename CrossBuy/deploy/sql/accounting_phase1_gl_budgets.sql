-- ACCOUNTING PHASE 1 — GL budgets (ACCOUNTING-GAPS-BRIEF item 7).
-- Two NEW tables; nothing existing is altered, no data is written, and no trigger is created.
-- Idempotent and additive: safe to run more than once. Apply BEFORE the code that reads these tables.
--   GlBudgets     : one version of a fiscal year's budget (Draft / Approved; at most ONE active per year).
--   GlBudgetLines : an account (optionally one cost centre of it) x twelve months, unique per budget.
-- RUN ON ONE CONNECTION with sqlcmd -I -b (QUOTED_IDENTIFIER ON for the filtered indexes; XACT_ABORT rolls
-- everything back on any failure).
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.Accounts','U') IS NULL OR OBJECT_ID('dbo.FiscalYears','U') IS NULL
 THROW 51730,'The accounting schema (Accounts, FiscalYears) must exist first.',1;

IF OBJECT_ID('dbo.GlBudgets','U') IS NULL
CREATE TABLE dbo.GlBudgets (
  [ID]            int IDENTITY(1,1) NOT NULL CONSTRAINT PK_GlBudgets PRIMARY KEY,
  [CompanyID]     int NOT NULL,
  [FiscalYearId]  int NOT NULL CONSTRAINT FK_GlBudgets_FiscalYear REFERENCES dbo.FiscalYears([ID]),
  [Name]          nvarchar(200) NOT NULL,
  [NameEn]        nvarchar(200) NULL,
  [Version]       int NOT NULL CONSTRAINT CK_GlBudgets_Version CHECK ([Version] >= 1),
  [Status]        nvarchar(20) NOT NULL CONSTRAINT CK_GlBudgets_Status CHECK ([Status] IN (N'Draft',N'Approved')),
  [IsActive]      bit NOT NULL CONSTRAINT DF_GlBudgets_IsActive DEFAULT (0),
  [WarnOnPosting] bit NOT NULL CONSTRAINT DF_GlBudgets_Warn DEFAULT (1),
  [CopiedFromId]  int NULL,
  [ApprovedBy]    int NULL,
  [ApprovedAt]    datetime2 NULL,
  [CreatedBy]     int NULL,
  [CreatedAt]     datetime2 NOT NULL CONSTRAINT DF_GlBudgets_CreatedAt DEFAULT (SYSUTCDATETIME()),
  [UpdatedBy]     int NULL,
  [UpdatedAt]     datetime2 NULL,
  [DeletedAt]     datetime2 NULL,
  -- only an approved version can be the active one
  CONSTRAINT CK_GlBudgets_ActiveApproved CHECK ([IsActive] = 0 OR [Status] = N'Approved')
);
-- one version number per year, and at most ONE active budget per year (both ignore deleted rows)
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_GlBudgets_Version' AND object_id = OBJECT_ID('dbo.GlBudgets'))
 CREATE UNIQUE INDEX UX_GlBudgets_Version ON dbo.GlBudgets ([CompanyID], [FiscalYearId], [Version]) WHERE [DeletedAt] IS NULL;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_GlBudgets_Active' AND object_id = OBJECT_ID('dbo.GlBudgets'))
 CREATE UNIQUE INDEX UX_GlBudgets_Active ON dbo.GlBudgets ([CompanyID], [FiscalYearId]) WHERE [IsActive] = 1 AND [DeletedAt] IS NULL;

IF OBJECT_ID('dbo.GlBudgetLines','U') IS NULL
CREATE TABLE dbo.GlBudgetLines (
  [ID]           int IDENTITY(1,1) NOT NULL CONSTRAINT PK_GlBudgetLines PRIMARY KEY,
  [GlBudgetId]   int NOT NULL CONSTRAINT FK_GlBudgetLines_Budget REFERENCES dbo.GlBudgets([ID]) ON DELETE CASCADE,
  [AccountId]    int NOT NULL CONSTRAINT FK_GlBudgetLines_Account REFERENCES dbo.Accounts([ID]),
  [CostCenterId] int NULL,
  [M01] decimal(19,4) NOT NULL CONSTRAINT DF_GlBudgetLines_M01 DEFAULT (0),
  [M02] decimal(19,4) NOT NULL CONSTRAINT DF_GlBudgetLines_M02 DEFAULT (0),
  [M03] decimal(19,4) NOT NULL CONSTRAINT DF_GlBudgetLines_M03 DEFAULT (0),
  [M04] decimal(19,4) NOT NULL CONSTRAINT DF_GlBudgetLines_M04 DEFAULT (0),
  [M05] decimal(19,4) NOT NULL CONSTRAINT DF_GlBudgetLines_M05 DEFAULT (0),
  [M06] decimal(19,4) NOT NULL CONSTRAINT DF_GlBudgetLines_M06 DEFAULT (0),
  [M07] decimal(19,4) NOT NULL CONSTRAINT DF_GlBudgetLines_M07 DEFAULT (0),
  [M08] decimal(19,4) NOT NULL CONSTRAINT DF_GlBudgetLines_M08 DEFAULT (0),
  [M09] decimal(19,4) NOT NULL CONSTRAINT DF_GlBudgetLines_M09 DEFAULT (0),
  [M10] decimal(19,4) NOT NULL CONSTRAINT DF_GlBudgetLines_M10 DEFAULT (0),
  [M11] decimal(19,4) NOT NULL CONSTRAINT DF_GlBudgetLines_M11 DEFAULT (0),
  [M12] decimal(19,4) NOT NULL CONSTRAINT DF_GlBudgetLines_M12 DEFAULT (0)
);
-- one line per account and cost centre in a budget (NULL cost centre = the account as a whole; a unique index
-- treats NULLs as equal, so the whole-account line is unique too)
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_GlBudgetLines_Key' AND object_id = OBJECT_ID('dbo.GlBudgetLines'))
 CREATE UNIQUE INDEX UX_GlBudgetLines_Key ON dbo.GlBudgetLines ([GlBudgetId], [AccountId], [CostCenterId]);

COMMIT TRANSACTION;
SELECT N'GlBudgets' AS [Table], COUNT(*) AS [Rows] FROM dbo.GlBudgets
UNION ALL SELECT N'GlBudgetLines', COUNT(*) FROM dbo.GlBudgetLines;
