-- ACCOUNTING PHASE 1 — letters of guarantee and letters of credit (ACCOUNTING-GAPS-BRIEF item 12).
-- Two NEW tables; nothing existing is altered, no data is written, and no trigger is created.
-- Idempotent and additive: safe to run more than once. Apply BEFORE the code that reads these tables.
--   BankInstruments      : one letter (Guarantee | Credit) issued by one bank: face amount, expiry, cash margin.
--   BankInstrumentEvents : its margin, fees, extensions, release or claim; each money event points at its entry.
-- The face amount is off the balance sheet (exposure); only margins, fees, releases and claims are posted.
-- RUN ON ONE CONNECTION with sqlcmd -I -b (QUOTED_IDENTIFIER ON for the filtered index; XACT_ABORT rolls
-- everything back on any failure).
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.Accounts','U') IS NULL OR OBJECT_ID('dbo.JournalEntries','U') IS NULL OR OBJECT_ID('dbo.BankAccounts','U') IS NULL
 THROW 51760,'The accounting schema (Accounts, JournalEntries, BankAccounts) must exist first.',1;

IF OBJECT_ID('dbo.BankInstruments','U') IS NULL
CREATE TABLE dbo.BankInstruments (
  [ID]              int IDENTITY(1,1) NOT NULL CONSTRAINT PK_BankInstruments PRIMARY KEY,
  [CompanyID]       int NOT NULL,
  [Kind]            nvarchar(20) NOT NULL CONSTRAINT CK_BankInstruments_Kind CHECK ([Kind] IN (N'Guarantee',N'Credit')),
  [Reference]       nvarchar(60) NOT NULL,
  [BankAccountId]   int NOT NULL CONSTRAINT FK_BankInstruments_Bank REFERENCES dbo.BankAccounts([ID]),
  [Beneficiary]     nvarchar(200) NOT NULL,
  [Purpose]         nvarchar(400) NULL,
  [Amount]          decimal(19,4) NOT NULL CONSTRAINT CK_BankInstruments_Amount CHECK ([Amount] > 0),
  [IssueDate]       date NOT NULL,
  [ExpiryDate]      date NOT NULL,
  [MarginAmount]    decimal(19,4) NOT NULL CONSTRAINT CK_BankInstruments_Margin CHECK ([MarginAmount] >= 0),
  [MarginAccountId] int NULL CONSTRAINT FK_BankInstruments_MarginAccount REFERENCES dbo.Accounts([ID]),
  [Status]          nvarchar(20) NOT NULL CONSTRAINT CK_BankInstruments_Status CHECK ([Status] IN (N'Active',N'Released',N'Claimed')),
  [CreatedBy]       int NULL,
  [CreatedAt]       datetime2 NOT NULL CONSTRAINT DF_BankInstruments_CreatedAt DEFAULT (SYSUTCDATETIME()),
  [UpdatedBy]       int NULL,
  [UpdatedAt]       datetime2 NULL,
  [ClosedAt]        datetime2 NULL,
  CONSTRAINT CK_BankInstruments_Dates CHECK ([ExpiryDate] >= [IssueDate]),
  CONSTRAINT CK_BankInstruments_MarginCap CHECK ([MarginAmount] <= [Amount]),
  -- A margin needs the account it sits on; no margin, no account.
  CONSTRAINT CK_BankInstruments_MarginAccount CHECK (([MarginAmount] = 0 AND [MarginAccountId] IS NULL) OR ([MarginAmount] > 0 AND [MarginAccountId] IS NOT NULL))
);
-- One letter per bank reference and kind in a company: the same bank number cannot be registered twice.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_BankInstruments_Reference' AND object_id = OBJECT_ID('dbo.BankInstruments'))
 CREATE UNIQUE INDEX UX_BankInstruments_Reference ON dbo.BankInstruments ([CompanyID], [Kind], [BankAccountId], [Reference]);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_BankInstruments_Expiry' AND object_id = OBJECT_ID('dbo.BankInstruments'))
 CREATE INDEX IX_BankInstruments_Expiry ON dbo.BankInstruments ([CompanyID], [Status], [ExpiryDate]);

IF OBJECT_ID('dbo.BankInstrumentEvents','U') IS NULL
CREATE TABLE dbo.BankInstrumentEvents (
  [ID]             int IDENTITY(1,1) NOT NULL CONSTRAINT PK_BankInstrumentEvents PRIMARY KEY,
  [InstrumentId]   int NOT NULL CONSTRAINT FK_BankInstrumentEvents_Instrument REFERENCES dbo.BankInstruments([ID]),
  [Kind]           nvarchar(20) NOT NULL CONSTRAINT CK_BankInstrumentEvents_Kind CHECK ([Kind] IN (N'Margin',N'Fee',N'Extension',N'Release',N'Claim')),
  [EventDate]      date NOT NULL,
  [Amount]         decimal(19,4) NOT NULL CONSTRAINT CK_BankInstrumentEvents_Amount CHECK ([Amount] >= 0),
  [NewExpiry]      date NULL,
  [PreviousExpiry] date NULL,
  [AccountId]      int NULL CONSTRAINT FK_BankInstrumentEvents_Account REFERENCES dbo.Accounts([ID]),
  [JournalEntryId] int NULL CONSTRAINT FK_BankInstrumentEvents_Entry REFERENCES dbo.JournalEntries([ID]),
  [Note]           nvarchar(400) NULL,
  [CreatedBy]      int NULL,
  [CreatedAt]      datetime2 NOT NULL CONSTRAINT DF_BankInstrumentEvents_CreatedAt DEFAULT (SYSUTCDATETIME()),
  -- An extension records both dates; a margin, a fee or a claim always has its entry.
  CONSTRAINT CK_BankInstrumentEvents_Extension CHECK ([Kind] <> N'Extension' OR ([NewExpiry] IS NOT NULL AND [PreviousExpiry] IS NOT NULL AND [NewExpiry] > [PreviousExpiry])),
  CONSTRAINT CK_BankInstrumentEvents_Entry CHECK ([Kind] NOT IN (N'Margin',N'Fee',N'Claim') OR [JournalEntryId] IS NOT NULL)
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_BankInstrumentEvents_Entry' AND object_id = OBJECT_ID('dbo.BankInstrumentEvents'))
 CREATE UNIQUE INDEX UX_BankInstrumentEvents_Entry ON dbo.BankInstrumentEvents ([JournalEntryId]) WHERE [JournalEntryId] IS NOT NULL;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_BankInstrumentEvents_Instrument' AND object_id = OBJECT_ID('dbo.BankInstrumentEvents'))
 CREATE INDEX IX_BankInstrumentEvents_Instrument ON dbo.BankInstrumentEvents ([InstrumentId], [EventDate]);

COMMIT TRANSACTION;
SELECT t.name AS [Table], (SELECT COUNT(*) FROM sys.partitions p WHERE p.object_id = t.object_id AND p.index_id IN (0,1) AND p.rows > 0) AS NonEmptyPartitions
FROM sys.tables t WHERE t.name IN (N'BankInstruments',N'BankInstrumentEvents') ORDER BY t.name;
