-- ACCOUNTING PHASE 1 — prepaid expenses and deferred revenue (ACCOUNTING-GAPS-BRIEF item 18).
-- Two NEW tables; nothing existing is altered, no data is written, and no trigger is created.
-- Idempotent and additive: safe to run more than once. Apply BEFORE the code that reads these tables.
--   AmortizationSchedules : an amount on a balance-sheet account released to P&L over N months.
--   AmortizationLines     : one row per month (UNIQUE per schedule and number), posted at most once.
-- RUN ON ONE CONNECTION with sqlcmd -I -b (QUOTED_IDENTIFIER ON for the filtered index; XACT_ABORT rolls
-- everything back on any failure).
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.Accounts','U') IS NULL OR OBJECT_ID('dbo.JournalEntries','U') IS NULL OR OBJECT_ID('dbo.CostCenters','U') IS NULL
 THROW 51740,'The accounting schema (Accounts, JournalEntries, CostCenters) must exist first.',1;

IF OBJECT_ID('dbo.AmortizationSchedules','U') IS NULL
CREATE TABLE dbo.AmortizationSchedules (
  [ID]               int IDENTITY(1,1) NOT NULL CONSTRAINT PK_AmortizationSchedules PRIMARY KEY,
  [CompanyID]        int NOT NULL,
  [Kind]             nvarchar(20) NOT NULL CONSTRAINT CK_AmortizationSchedules_Kind CHECK ([Kind] IN (N'Prepaid',N'Deferred')),
  [Name]             nvarchar(200) NOT NULL,
  [NameEn]           nvarchar(200) NULL,
  [TotalAmount]      decimal(19,4) NOT NULL CONSTRAINT CK_AmortizationSchedules_Total CHECK ([TotalAmount] > 0),
  [Months]           int NOT NULL CONSTRAINT CK_AmortizationSchedules_Months CHECK ([Months] BETWEEN 1 AND 120),
  [StartDate]        date NOT NULL,
  [BalanceAccountId] int NOT NULL CONSTRAINT FK_AmortizationSchedules_Balance REFERENCES dbo.Accounts([ID]),
  [PlAccountId]      int NOT NULL CONSTRAINT FK_AmortizationSchedules_Pl REFERENCES dbo.Accounts([ID]),
  [CostCenterId]     int NULL CONSTRAINT FK_AmortizationSchedules_CostCenter REFERENCES dbo.CostCenters([ID]),
  [Status]           nvarchar(20) NOT NULL CONSTRAINT CK_AmortizationSchedules_Status CHECK ([Status] IN (N'Active',N'Completed',N'Cancelled')),
  [CreatedBy]        int NULL,
  [CreatedAt]        datetime2 NOT NULL CONSTRAINT DF_AmortizationSchedules_CreatedAt DEFAULT (SYSUTCDATETIME()),
  [UpdatedBy]        int NULL,
  [UpdatedAt]        datetime2 NULL,
  CONSTRAINT CK_AmortizationSchedules_Accounts CHECK ([BalanceAccountId] <> [PlAccountId])
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AmortizationSchedules_Company' AND object_id = OBJECT_ID('dbo.AmortizationSchedules'))
 CREATE INDEX IX_AmortizationSchedules_Company ON dbo.AmortizationSchedules ([CompanyID], [Status]);

IF OBJECT_ID('dbo.AmortizationLines','U') IS NULL
CREATE TABLE dbo.AmortizationLines (
  [ID]             int IDENTITY(1,1) NOT NULL CONSTRAINT PK_AmortizationLines PRIMARY KEY,
  [ScheduleId]     int NOT NULL CONSTRAINT FK_AmortizationLines_Schedule REFERENCES dbo.AmortizationSchedules([ID]) ON DELETE CASCADE,
  [No]             int NOT NULL CONSTRAINT CK_AmortizationLines_No CHECK ([No] >= 1),
  [PostingDate]    date NOT NULL,
  [Amount]         decimal(19,4) NOT NULL CONSTRAINT CK_AmortizationLines_Amount CHECK ([Amount] >= 0),
  [Status]         nvarchar(20) NOT NULL CONSTRAINT CK_AmortizationLines_Status CHECK ([Status] IN (N'Pending',N'Posted',N'Draft',N'Failed',N'Cancelled')),
  [JournalEntryId] int NULL CONSTRAINT FK_AmortizationLines_Entry REFERENCES dbo.JournalEntries([ID]),
  [Error]          nvarchar(400) NULL,
  [PostedBy]       int NULL,
  [PostedAt]       datetime2 NULL,
  CONSTRAINT CK_AmortizationLines_EntryWhenPosted CHECK ([Status] NOT IN (N'Posted',N'Draft') OR [JournalEntryId] IS NOT NULL)
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_AmortizationLines_No' AND object_id = OBJECT_ID('dbo.AmortizationLines'))
 CREATE UNIQUE INDEX UX_AmortizationLines_No ON dbo.AmortizationLines ([ScheduleId], [No]);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_AmortizationLines_Entry' AND object_id = OBJECT_ID('dbo.AmortizationLines'))
 CREATE UNIQUE INDEX UX_AmortizationLines_Entry ON dbo.AmortizationLines ([JournalEntryId]) WHERE [JournalEntryId] IS NOT NULL;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AmortizationLines_Due' AND object_id = OBJECT_ID('dbo.AmortizationLines'))
 CREATE INDEX IX_AmortizationLines_Due ON dbo.AmortizationLines ([Status], [PostingDate]) INCLUDE ([ScheduleId]);

COMMIT TRANSACTION;
SELECT t.name AS [Table], (SELECT COUNT(*) FROM sys.partitions p WHERE p.object_id = t.object_id AND p.index_id IN (0,1) AND p.rows > 0) AS NonEmptyPartitions
FROM sys.tables t WHERE t.name IN (N'AmortizationSchedules',N'AmortizationLines') ORDER BY t.name;
