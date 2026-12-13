-- ACCOUNTING PHASE 1 — petty cash and custody (ACCOUNTING-GAPS-BRIEF item 11).
-- Three NEW tables; nothing existing is altered, no data is written, and no trigger is created.
-- Idempotent and additive: safe to run more than once. Apply BEFORE the code that reads these tables.
--   PettyCashFunds      : cash one employee holds for the company, on its own asset account, up to a float limit.
--   PettyCashMovements  : a top-up, an expense claim or a return of cash; each posted at most once.
--   PettyCashClaimLines : the receipts of an expense claim, one expense account each.
-- A fund's balance is not stored: it is the ledger balance of its account.
-- RUN ON ONE CONNECTION with sqlcmd -I -b (QUOTED_IDENTIFIER ON for the filtered indexes; XACT_ABORT rolls
-- everything back on any failure).
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.Accounts','U') IS NULL OR OBJECT_ID('dbo.JournalEntries','U') IS NULL OR OBJECT_ID('dbo.CostCenters','U') IS NULL OR OBJECT_ID('dbo.Employee','U') IS NULL
 THROW 51750,'The accounting schema (Accounts, JournalEntries, CostCenters) and dbo.Employee must exist first.',1;

IF OBJECT_ID('dbo.PettyCashFunds','U') IS NULL
CREATE TABLE dbo.PettyCashFunds (
  [ID]                  int IDENTITY(1,1) NOT NULL CONSTRAINT PK_PettyCashFunds PRIMARY KEY,
  [CompanyID]           int NOT NULL,
  [Name]                nvarchar(200) NOT NULL,
  [NameEn]              nvarchar(200) NULL,
  [CustodianEmployeeId] int NOT NULL CONSTRAINT FK_PettyCashFunds_Custodian REFERENCES dbo.Employee([ID]),
  [AccountId]           int NOT NULL CONSTRAINT FK_PettyCashFunds_Account REFERENCES dbo.Accounts([ID]),
  [FloatLimit]          decimal(19,4) NOT NULL CONSTRAINT CK_PettyCashFunds_Float CHECK ([FloatLimit] > 0),
  [Status]              nvarchar(20) NOT NULL CONSTRAINT CK_PettyCashFunds_Status CHECK ([Status] IN (N'Open',N'Closed')),
  [CreatedBy]           int NULL,
  [CreatedAt]           datetime2 NOT NULL CONSTRAINT DF_PettyCashFunds_CreatedAt DEFAULT (SYSUTCDATETIME()),
  [UpdatedBy]           int NULL,
  [UpdatedAt]           datetime2 NULL,
  [ClosedBy]            int NULL,
  [ClosedAt]            datetime2 NULL
);
-- One open fund per account: two funds on one account would each see the other's money as its own.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_PettyCashFunds_OpenAccount' AND object_id = OBJECT_ID('dbo.PettyCashFunds'))
 CREATE UNIQUE INDEX UX_PettyCashFunds_OpenAccount ON dbo.PettyCashFunds ([AccountId]) WHERE [Status] = N'Open';
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_PettyCashFunds_Company' AND object_id = OBJECT_ID('dbo.PettyCashFunds'))
 CREATE INDEX IX_PettyCashFunds_Company ON dbo.PettyCashFunds ([CompanyID], [Status]) INCLUDE ([CustodianEmployeeId]);

IF OBJECT_ID('dbo.PettyCashMovements','U') IS NULL
CREATE TABLE dbo.PettyCashMovements (
  [ID]             int IDENTITY(1,1) NOT NULL CONSTRAINT PK_PettyCashMovements PRIMARY KEY,
  [FundId]         int NOT NULL CONSTRAINT FK_PettyCashMovements_Fund REFERENCES dbo.PettyCashFunds([ID]),
  [Kind]           nvarchar(20) NOT NULL CONSTRAINT CK_PettyCashMovements_Kind CHECK ([Kind] IN (N'TopUp',N'Claim',N'Return')),
  [MovementDate]   date NOT NULL,
  [Amount]         decimal(19,4) NOT NULL CONSTRAINT CK_PettyCashMovements_Amount CHECK ([Amount] > 0),
  [CashAccountId]  int NULL CONSTRAINT FK_PettyCashMovements_Cash REFERENCES dbo.Accounts([ID]),
  [Description]    nvarchar(400) NULL,
  [Status]         nvarchar(20) NOT NULL CONSTRAINT CK_PettyCashMovements_Status CHECK ([Status] IN (N'Submitted',N'Posted',N'Draft',N'Rejected')),
  [JournalEntryId] int NULL CONSTRAINT FK_PettyCashMovements_Entry REFERENCES dbo.JournalEntries([ID]),
  [RejectReason]   nvarchar(400) NULL,
  [CreatedBy]      int NULL,
  [CreatedAt]      datetime2 NOT NULL CONSTRAINT DF_PettyCashMovements_CreatedAt DEFAULT (SYSUTCDATETIME()),
  [DecidedBy]      int NULL,
  [DecidedAt]      datetime2 NULL,
  -- A top-up or a return names its cash side; a claim does not (its other side is its lines).
  CONSTRAINT CK_PettyCashMovements_CashSide CHECK (([Kind] = N'Claim' AND [CashAccountId] IS NULL) OR ([Kind] <> N'Claim' AND [CashAccountId] IS NOT NULL)),
  CONSTRAINT CK_PettyCashMovements_EntryWhenPosted CHECK ([Status] NOT IN (N'Posted',N'Draft') OR [JournalEntryId] IS NOT NULL),
  CONSTRAINT CK_PettyCashMovements_ReasonWhenRejected CHECK ([Status] <> N'Rejected' OR [RejectReason] IS NOT NULL)
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_PettyCashMovements_Entry' AND object_id = OBJECT_ID('dbo.PettyCashMovements'))
 CREATE UNIQUE INDEX UX_PettyCashMovements_Entry ON dbo.PettyCashMovements ([JournalEntryId]) WHERE [JournalEntryId] IS NOT NULL;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_PettyCashMovements_Fund' AND object_id = OBJECT_ID('dbo.PettyCashMovements'))
 CREATE INDEX IX_PettyCashMovements_Fund ON dbo.PettyCashMovements ([FundId], [Status]) INCLUDE ([Kind], [Amount]);

IF OBJECT_ID('dbo.PettyCashClaimLines','U') IS NULL
CREATE TABLE dbo.PettyCashClaimLines (
  [ID]           int IDENTITY(1,1) NOT NULL CONSTRAINT PK_PettyCashClaimLines PRIMARY KEY,
  [MovementId]   int NOT NULL CONSTRAINT FK_PettyCashClaimLines_Movement REFERENCES dbo.PettyCashMovements([ID]) ON DELETE CASCADE,
  [AccountId]    int NOT NULL CONSTRAINT FK_PettyCashClaimLines_Account REFERENCES dbo.Accounts([ID]),
  [Amount]       decimal(19,4) NOT NULL CONSTRAINT CK_PettyCashClaimLines_Amount CHECK ([Amount] > 0),
  [CostCenterId] int NULL CONSTRAINT FK_PettyCashClaimLines_CostCenter REFERENCES dbo.CostCenters([ID]),
  [Description]  nvarchar(400) NULL,
  [ReceiptNo]    nvarchar(60) NULL
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_PettyCashClaimLines_Movement' AND object_id = OBJECT_ID('dbo.PettyCashClaimLines'))
 CREATE INDEX IX_PettyCashClaimLines_Movement ON dbo.PettyCashClaimLines ([MovementId]);

COMMIT TRANSACTION;
SELECT t.name AS [Table], (SELECT COUNT(*) FROM sys.partitions p WHERE p.object_id = t.object_id AND p.index_id IN (0,1) AND p.rows > 0) AS NonEmptyPartitions
FROM sys.tables t WHERE t.name IN (N'PettyCashFunds',N'PettyCashMovements',N'PettyCashClaimLines') ORDER BY t.name;
