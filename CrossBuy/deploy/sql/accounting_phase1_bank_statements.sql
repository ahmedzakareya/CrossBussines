-- ACCOUNTING PHASE 1 — bank statement import and matching (ACCOUNTING-GAPS-BRIEF item 9).
-- Two NEW tables; nothing existing is altered, no data is written, and no trigger is created.
-- Idempotent and additive: safe to run more than once. Apply BEFORE the code that reads these tables.
--   BankStatements     : one imported statement file (Excel, CSV or MT940) of one bank account.
--   BankStatementLines : its lines; each line may be matched to ONE posted ledger line of that bank's GL account.
-- Nothing here is posted. A line with no ledger line can become a journal (posted through JournalEntryService);
-- closing a statement writes the existing BankReconciliations row and links it here.
-- RUN ON ONE CONNECTION with sqlcmd -I -b (QUOTED_IDENTIFIER ON for the filtered index; XACT_ABORT rolls
-- everything back on any failure).
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.BankAccounts','U') IS NULL OR OBJECT_ID('dbo.JournalEntryLines','U') IS NULL OR OBJECT_ID('dbo.BankReconciliations','U') IS NULL
 THROW 51761,'The banking schema (BankAccounts, JournalEntryLines, BankReconciliations) must exist first.',1;

IF OBJECT_ID('dbo.BankStatements','U') IS NULL
CREATE TABLE dbo.BankStatements (
  [ID]                   int IDENTITY(1,1) NOT NULL CONSTRAINT PK_BankStatements PRIMARY KEY,
  [CompanyID]            int NOT NULL,
  [BankAccountId]        int NOT NULL CONSTRAINT FK_BankStatements_Bank REFERENCES dbo.BankAccounts([ID]),
  [FileName]             nvarchar(260) NOT NULL,
  [Format]               nvarchar(10) NOT NULL CONSTRAINT CK_BankStatements_Format CHECK ([Format] IN (N'Excel',N'Csv',N'Mt940')),
  -- the SHA-256 of the file's bytes: the same file cannot be imported twice for one bank
  [FileHash]             char(64) NOT NULL,
  [PeriodFrom]           date NOT NULL,
  [PeriodTo]             date NOT NULL,
  [OpeningBalance]       decimal(19,4) NULL,
  [ClosingBalance]       decimal(19,4) NULL,
  [LineCount]            int NOT NULL CONSTRAINT CK_BankStatements_LineCount CHECK ([LineCount] > 0),
  [BankReconciliationId] int NULL CONSTRAINT FK_BankStatements_Reconciliation REFERENCES dbo.BankReconciliations([ID]),
  [CreatedBy]            int NULL,
  [CreatedAt]            datetime2 NOT NULL CONSTRAINT DF_BankStatements_CreatedAt DEFAULT (SYSUTCDATETIME()),
  [ClosedBy]             int NULL,
  [ClosedAt]             datetime2 NULL,
  CONSTRAINT CK_BankStatements_Period CHECK ([PeriodTo] >= [PeriodFrom]),
  -- closed means reconciled: both or neither
  CONSTRAINT CK_BankStatements_Closed CHECK (([BankReconciliationId] IS NULL AND [ClosedAt] IS NULL) OR ([BankReconciliationId] IS NOT NULL AND [ClosedAt] IS NOT NULL))
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_BankStatements_File' AND object_id = OBJECT_ID('dbo.BankStatements'))
 CREATE UNIQUE INDEX UX_BankStatements_File ON dbo.BankStatements ([CompanyID], [BankAccountId], [FileHash]);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_BankStatements_Bank' AND object_id = OBJECT_ID('dbo.BankStatements'))
 CREATE INDEX IX_BankStatements_Bank ON dbo.BankStatements ([CompanyID], [BankAccountId], [PeriodTo]);

IF OBJECT_ID('dbo.BankStatementLines','U') IS NULL
CREATE TABLE dbo.BankStatementLines (
  [ID]                 int IDENTITY(1,1) NOT NULL CONSTRAINT PK_BankStatementLines PRIMARY KEY,
  [CompanyID]          int NOT NULL,
  [BankStatementId]    int NOT NULL CONSTRAINT FK_BankStatementLines_Statement REFERENCES dbo.BankStatements([ID]),
  [RowNo]             int NOT NULL,
  [ValueDate]          date NOT NULL,
  -- signed as the bank sees it: positive = money into the account (a deposit), negative = money out
  [Amount]             decimal(19,4) NOT NULL CONSTRAINT CK_BankStatementLines_Amount CHECK ([Amount] <> 0),
  [Reference]          nvarchar(100) NULL,
  [Description]        nvarchar(400) NULL,
  [JournalEntryLineId] int NULL CONSTRAINT FK_BankStatementLines_Ledger REFERENCES dbo.JournalEntryLines([ID]),
  [MatchKind]          nvarchar(10) NULL CONSTRAINT CK_BankStatementLines_MatchKind CHECK ([MatchKind] IN (N'Auto',N'Manual',N'Journal')),
  [MatchedBy]          int NULL,
  [MatchedAt]          datetime2 NULL,
  -- a match is a ledger line, how it was made and when; an unmatched line has none of the three
  CONSTRAINT CK_BankStatementLines_Match CHECK (([JournalEntryLineId] IS NULL AND [MatchKind] IS NULL AND [MatchedAt] IS NULL)
                                            OR ([JournalEntryLineId] IS NOT NULL AND [MatchKind] IS NOT NULL AND [MatchedAt] IS NOT NULL))
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_BankStatementLines_RowNo' AND object_id = OBJECT_ID('dbo.BankStatementLines'))
 CREATE UNIQUE INDEX UX_BankStatementLines_RowNo ON dbo.BankStatementLines ([BankStatementId], [RowNo]);
-- one ledger line answers one statement line, across every statement
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_BankStatementLines_Ledger' AND object_id = OBJECT_ID('dbo.BankStatementLines'))
 CREATE UNIQUE INDEX UX_BankStatementLines_Ledger ON dbo.BankStatementLines ([JournalEntryLineId]) WHERE [JournalEntryLineId] IS NOT NULL;

COMMIT TRANSACTION;
SELECT t.name AS [Table], (SELECT COUNT(*) FROM sys.partitions p WHERE p.object_id = t.object_id AND p.index_id IN (0,1) AND p.rows > 0) AS NonEmptyPartitions
FROM sys.tables t WHERE t.name IN (N'BankStatements',N'BankStatementLines') ORDER BY t.name;
