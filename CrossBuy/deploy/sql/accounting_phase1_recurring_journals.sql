-- ACCOUNTING PHASE 1 — recurring journals and auto-reversing accruals (ACCOUNTING-GAPS-BRIEF items 3, 4).
-- Four NEW tables; nothing existing is altered, and no trigger is created (so EF's write path is unchanged).
-- Idempotent and additive: safe to run more than once. Apply BEFORE the code that reads these tables.
--   RecurringJournals / RecurringJournalLines : a template made from a posted manual entry, with a schedule.
--   RecurringJournalRuns  : one row per template and due date (UNIQUE), so a date can never post twice.
--   JournalAutoReversals  : a posted entry to be reversed on a date (UNIQUE per entry).
-- RUN ON ONE CONNECTION with sqlcmd -I -b (XACT_ABORT rolls everything back on any failure).
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.JournalEntries','U') IS NULL OR OBJECT_ID('dbo.Accounts','U') IS NULL
 THROW 51720,'The accounting schema (JournalEntries, Accounts) must exist first.',1;

IF OBJECT_ID('dbo.RecurringJournals','U') IS NULL
CREATE TABLE dbo.RecurringJournals (
  [ID]                int IDENTITY(1,1) NOT NULL CONSTRAINT PK_RecurringJournals PRIMARY KEY,
  [CompanyID]         int NOT NULL,
  [Name]              nvarchar(200) NOT NULL,
  [NameEn]            nvarchar(200) NULL,
  [Frequency]         nvarchar(20) NOT NULL CONSTRAINT CK_RecurringJournals_Frequency CHECK ([Frequency] IN (N'Monthly',N'Quarterly',N'Yearly')),
  [DayOfMonth]        tinyint NOT NULL CONSTRAINT CK_RecurringJournals_Day CHECK ([DayOfMonth] BETWEEN 0 AND 28),
  [StartDate]         date NOT NULL,
  [EndDate]           date NULL,
  [NextRunDate]       date NOT NULL,
  [LastRunDate]       date NULL,
  [AutoPost]          bit NOT NULL CONSTRAINT DF_RecurringJournals_AutoPost DEFAULT (1),
  [ReverseNextPeriod] bit NOT NULL CONSTRAINT DF_RecurringJournals_Reverse DEFAULT (0),
  [IsActive]          bit NOT NULL CONSTRAINT DF_RecurringJournals_Active DEFAULT (1),
  [SourceEntryId]     int NULL,
  [CreatedBy]         int NULL,
  [CreatedAt]         datetime2 NOT NULL CONSTRAINT DF_RecurringJournals_CreatedAt DEFAULT (SYSUTCDATETIME()),
  [UpdatedBy]         int NULL,
  [UpdatedAt]         datetime2 NULL,
  [DeletedAt]         datetime2 NULL,
  CONSTRAINT CK_RecurringJournals_Dates CHECK ([EndDate] IS NULL OR [EndDate] >= [StartDate])
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RecurringJournals_Due' AND object_id = OBJECT_ID('dbo.RecurringJournals'))
 CREATE INDEX IX_RecurringJournals_Due ON dbo.RecurringJournals ([CompanyID], [IsActive], [NextRunDate]) WHERE [DeletedAt] IS NULL;

IF OBJECT_ID('dbo.RecurringJournalLines','U') IS NULL
CREATE TABLE dbo.RecurringJournalLines (
  [ID]                 int IDENTITY(1,1) NOT NULL CONSTRAINT PK_RecurringJournalLines PRIMARY KEY,
  [RecurringJournalId] int NOT NULL CONSTRAINT FK_RecurringJournalLines_Journal REFERENCES dbo.RecurringJournals([ID]) ON DELETE CASCADE,
  [LineNo]             int NOT NULL,
  [AccountId]          int NOT NULL CONSTRAINT FK_RecurringJournalLines_Account REFERENCES dbo.Accounts([ID]),
  [Debit]              decimal(19,4) NOT NULL CONSTRAINT DF_RecurringJournalLines_Debit DEFAULT (0),
  [Credit]             decimal(19,4) NOT NULL CONSTRAINT DF_RecurringJournalLines_Credit DEFAULT (0),
  [CostCenterId]       int NULL,
  [ProjectId]          int NULL,
  [Description]        nvarchar(500) NULL,
  [DescriptionEn]      nvarchar(500) NULL,
  CONSTRAINT CK_RecurringJournalLines_Side CHECK ([Debit] >= 0 AND [Credit] >= 0 AND ([Debit] = 0 OR [Credit] = 0))
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RecurringJournalLines_Journal' AND object_id = OBJECT_ID('dbo.RecurringJournalLines'))
 CREATE INDEX IX_RecurringJournalLines_Journal ON dbo.RecurringJournalLines ([RecurringJournalId]);

IF OBJECT_ID('dbo.RecurringJournalRuns','U') IS NULL
CREATE TABLE dbo.RecurringJournalRuns (
  [ID]                 int IDENTITY(1,1) NOT NULL CONSTRAINT PK_RecurringJournalRuns PRIMARY KEY,
  [CompanyID]          int NOT NULL,
  [RecurringJournalId] int NOT NULL CONSTRAINT FK_RecurringJournalRuns_Journal REFERENCES dbo.RecurringJournals([ID]),
  [RunDate]            date NOT NULL,
  [JournalEntryId]     int NULL CONSTRAINT FK_RecurringJournalRuns_Entry REFERENCES dbo.JournalEntries([ID]),
  [Status]             nvarchar(20) NOT NULL,
  [Error]              nvarchar(400) NULL,
  [CreatedBy]          int NULL,
  [CreatedAt]          datetime2 NOT NULL CONSTRAINT DF_RecurringJournalRuns_CreatedAt DEFAULT (SYSUTCDATETIME())
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_RecurringJournalRuns_Date' AND object_id = OBJECT_ID('dbo.RecurringJournalRuns'))
 CREATE UNIQUE INDEX UX_RecurringJournalRuns_Date ON dbo.RecurringJournalRuns ([RecurringJournalId], [RunDate]);

IF OBJECT_ID('dbo.JournalAutoReversals','U') IS NULL
CREATE TABLE dbo.JournalAutoReversals (
  [ID]              int IDENTITY(1,1) NOT NULL CONSTRAINT PK_JournalAutoReversals PRIMARY KEY,
  [CompanyID]       int NOT NULL,
  [JournalEntryId]  int NOT NULL CONSTRAINT FK_JournalAutoReversals_Entry REFERENCES dbo.JournalEntries([ID]),
  [ReverseOn]       date NOT NULL,
  [Status]          nvarchar(20) NOT NULL CONSTRAINT CK_JournalAutoReversals_Status CHECK ([Status] IN (N'Pending',N'Done',N'Cancelled')),
  [ReversalEntryId] int NULL CONSTRAINT FK_JournalAutoReversals_Reversal REFERENCES dbo.JournalEntries([ID]),
  [LastError]       nvarchar(400) NULL,
  [CreatedBy]       int NULL,
  [CreatedAt]       datetime2 NOT NULL CONSTRAINT DF_JournalAutoReversals_CreatedAt DEFAULT (SYSUTCDATETIME()),
  [DoneBy]          int NULL,
  [DoneAt]          datetime2 NULL
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_JournalAutoReversals_Entry' AND object_id = OBJECT_ID('dbo.JournalAutoReversals'))
 CREATE UNIQUE INDEX UX_JournalAutoReversals_Entry ON dbo.JournalAutoReversals ([JournalEntryId]);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_JournalAutoReversals_Due' AND object_id = OBJECT_ID('dbo.JournalAutoReversals'))
 CREATE INDEX IX_JournalAutoReversals_Due ON dbo.JournalAutoReversals ([CompanyID], [Status], [ReverseOn]);

COMMIT TRANSACTION;
SELECT name FROM sys.tables WHERE name IN (N'RecurringJournals',N'RecurringJournalLines',N'RecurringJournalRuns',N'JournalAutoReversals') ORDER BY name;
