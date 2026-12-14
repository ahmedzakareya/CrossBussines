-- ACCOUNTING PHASE 1 — Kuwaiti levies on companies: zakat, NLST, KFAS (ACCOUNTING-GAPS-BRIEF item 2).
-- Three NEW tables; nothing existing is altered, no data is written, and no trigger is created.
-- Idempotent and additive: safe to run more than once. Apply BEFORE the code that reads these tables.
--   KwLevySettings     : one row per company: the profit add-back account (board remuneration) and whether an
--                        accountant has reviewed the rules (until then the screens say they are built from
--                        published sources only).
--   KwLevyRules        : one row per company and levy (Zakat | Nlst | Kfas): applies or not, rate, the accounts the
--                        accrual posts to, the KFAS statutory-reserve parameters, the due-date rule, the sources.
--   KwLevyComputations : one calculation of one levy for one fiscal year: every figure and input it used (a
--                        snapshot of the rule), and the accrual journal once posted. A posted calculation is
--                        corrected by reversing its journal, never by editing it.
-- Rates and rules come from published sources (see C:\CrossBuy\ACCOUNTING-KW-LEVIES-RESEARCH.md) and are
-- EDITABLE settings, not code.
-- RUN ON ONE CONNECTION with sqlcmd -I -b (QUOTED_IDENTIFIER ON for the filtered indexes; XACT_ABORT rolls
-- everything back on any failure). Ends with a read-back that THROWS 51763 if any object is missing or untrusted.
-- UpdatedBy/CreatedBy/ReversedBy carry no FK to Employees on purpose: the record outlives a removed employee.
SET XACT_ABORT ON;
-- foreign keys take a schema-stability lock on Accounts, FiscalYears and JournalEntries: give up after 60 seconds
-- (error 1222, rolled back whole by XACT_ABORT) instead of queueing behind a blocker
SET LOCK_TIMEOUT 60000;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.Accounts','U') IS NULL OR OBJECT_ID('dbo.JournalEntries','U') IS NULL OR OBJECT_ID('dbo.FiscalYears','U') IS NULL
 THROW 51762,'The accounting schema (Accounts, JournalEntries, FiscalYears) must exist first.',1;

IF OBJECT_ID('dbo.KwLevySettings','U') IS NULL
CREATE TABLE dbo.KwLevySettings (
  [ID]                        int IDENTITY(1,1) NOT NULL CONSTRAINT PK_KwLevySettings PRIMARY KEY,
  [CompanyID]                 int NOT NULL,
  -- the board's remuneration is added back: every base is profit BEFORE it
  [BoardRemunerationAccountId] int NULL CONSTRAINT FK_KwLevySettings_Board REFERENCES dbo.Accounts([ID]),
  [ReviewedByName]            nvarchar(200) NULL,
  [ReviewedAt]                datetime2 NULL,
  [UpdatedBy]                 int NULL,
  [UpdatedAt]                 datetime2 NULL,
  CONSTRAINT CK_KwLevySettings_Review CHECK (([ReviewedByName] IS NULL AND [ReviewedAt] IS NULL) OR ([ReviewedByName] IS NOT NULL AND [ReviewedAt] IS NOT NULL))
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_KwLevySettings_Company' AND object_id = OBJECT_ID('dbo.KwLevySettings'))
 CREATE UNIQUE INDEX UX_KwLevySettings_Company ON dbo.KwLevySettings ([CompanyID]);

IF OBJECT_ID('dbo.KwLevyRules','U') IS NULL
CREATE TABLE dbo.KwLevyRules (
  [ID]                     int IDENTITY(1,1) NOT NULL CONSTRAINT PK_KwLevyRules PRIMARY KEY,
  [CompanyID]              int NOT NULL,
  [LevyCode]               nvarchar(10) NOT NULL CONSTRAINT CK_KwLevyRules_Code CHECK ([LevyCode] IN (N'Zakat',N'Nlst',N'Kfas')),
  [IsApplicable]           bit NOT NULL CONSTRAINT DF_KwLevyRules_Applicable DEFAULT (0),
  -- a percentage: 1.0 = 1 %
  [RatePct]                decimal(9,4) NOT NULL CONSTRAINT CK_KwLevyRules_Rate CHECK ([RatePct] >= 0 AND [RatePct] <= 100),
  [ExpenseAccountId]       int NULL CONSTRAINT FK_KwLevyRules_Expense REFERENCES dbo.Accounts([ID]),
  [PayableAccountId]       int NULL CONSTRAINT FK_KwLevyRules_Payable REFERENCES dbo.Accounts([ID]),
  -- KFAS: profit after the statutory reserve transfer and after losses brought forward
  [DeductStatutoryReserve] bit NOT NULL CONSTRAINT DF_KwLevyRules_Reserve DEFAULT (0),
  [StatutoryReservePct]    decimal(9,4) NOT NULL CONSTRAINT DF_KwLevyRules_ReservePct DEFAULT (10) CONSTRAINT CK_KwLevyRules_ReservePct CHECK ([StatutoryReservePct] >= 0 AND [StatutoryReservePct] <= 100),
  [OffsetLossesBroughtForward] bit NOT NULL CONSTRAINT DF_KwLevyRules_Losses DEFAULT (0),
  -- due on day DueDay of the DueMonths-th month after the year end (15th of the 4th month by default)
  [DueMonths]              int NOT NULL CONSTRAINT DF_KwLevyRules_DueMonths DEFAULT (4) CONSTRAINT CK_KwLevyRules_DueMonths CHECK ([DueMonths] BETWEEN 0 AND 24),
  [DueDay]                 int NOT NULL CONSTRAINT DF_KwLevyRules_DueDay DEFAULT (15) CONSTRAINT CK_KwLevyRules_DueDay CHECK ([DueDay] BETWEEN 1 AND 31),
  [Sources]                nvarchar(2000) NULL,
  [UpdatedBy]              int NULL,
  [UpdatedAt]              datetime2 NULL,
  -- the accrual's two sides are different accounts
  CONSTRAINT CK_KwLevyRules_Accounts CHECK ([ExpenseAccountId] IS NULL OR [PayableAccountId] IS NULL OR [ExpenseAccountId] <> [PayableAccountId])
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_KwLevyRules_Levy' AND object_id = OBJECT_ID('dbo.KwLevyRules'))
 CREATE UNIQUE INDEX UX_KwLevyRules_Levy ON dbo.KwLevyRules ([CompanyID], [LevyCode]);

IF OBJECT_ID('dbo.KwLevyComputations','U') IS NULL
CREATE TABLE dbo.KwLevyComputations (
  [ID]                  int IDENTITY(1,1) NOT NULL CONSTRAINT PK_KwLevyComputations PRIMARY KEY,
  [CompanyID]           int NOT NULL,
  [LevyCode]            nvarchar(10) NOT NULL CONSTRAINT CK_KwLevyComputations_Code CHECK ([LevyCode] IN (N'Zakat',N'Nlst',N'Kfas')),
  [FiscalYearId]        int NOT NULL CONSTRAINT FK_KwLevyComputations_Year REFERENCES dbo.FiscalYears([ID]),
  [ProfitBeforeLevies]  decimal(19,4) NOT NULL,
  [Deductions]          decimal(19,4) NOT NULL CONSTRAINT CK_KwLevyComputations_Deductions CHECK ([Deductions] >= 0),
  [Base]                decimal(19,4) NOT NULL,
  [RatePct]             decimal(9,4) NOT NULL,
  [Credits]             decimal(19,4) NOT NULL CONSTRAINT CK_KwLevyComputations_Credits CHECK ([Credits] >= 0),
  [Amount]              decimal(19,4) NOT NULL CONSTRAINT CK_KwLevyComputations_Amount CHECK ([Amount] >= 0),
  -- every input of the calculation as it was typed, and the rule's values at the time (JSON)
  [Inputs]              nvarchar(max) NOT NULL,
  [DueDate]             date NOT NULL,
  [Status]              nvarchar(10) NOT NULL CONSTRAINT CK_KwLevyComputations_Status CHECK ([Status] IN (N'Posted',N'Draft',N'Reversed')),
  [JournalEntryId]      int NULL CONSTRAINT FK_KwLevyComputations_Entry REFERENCES dbo.JournalEntries([ID]),
  [CreatedBy]           int NULL,
  [CreatedAt]           datetime2 NOT NULL CONSTRAINT DF_KwLevyComputations_CreatedAt DEFAULT (SYSUTCDATETIME()),
  [ReversedBy]          int NULL,
  [ReversedAt]          datetime2 NULL,
  -- an accrual of zero posts nothing; any other amount has its journal
  -- an amount above zero is always accrued by a journal; a Draft is a computation whose accrual journal was saved as a
  -- DRAFT entry (above the approval threshold), so a Draft always names its entry too. Only a Posted zero needs none.
  CONSTRAINT CK_KwLevyComputations_Entry CHECK ([JournalEntryId] IS NOT NULL OR ([Amount] = 0 AND [Status] <> N'Draft')),
  -- reversed means a reversal date; nothing else has one
  CONSTRAINT CK_KwLevyComputations_Reversed CHECK (([Status] = N'Reversed' AND [ReversedAt] IS NOT NULL) OR ([Status] <> N'Reversed' AND [ReversedAt] IS NULL))
);
-- one live calculation per levy and fiscal year: the next one needs the previous one reversed
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_KwLevyComputations_Live' AND object_id = OBJECT_ID('dbo.KwLevyComputations'))
 CREATE UNIQUE INDEX UX_KwLevyComputations_Live ON dbo.KwLevyComputations ([CompanyID], [LevyCode], [FiscalYearId]) WHERE [Status] <> N'Reversed';
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_KwLevyComputations_Entry' AND object_id = OBJECT_ID('dbo.KwLevyComputations'))
 CREATE UNIQUE INDEX UX_KwLevyComputations_Entry ON dbo.KwLevyComputations ([JournalEntryId]) WHERE [JournalEntryId] IS NOT NULL;

-- READ-BACK: an IF OBJECT_ID ... IS NULL skip on a table of another shape would otherwise end "successfully" on the
-- wrong schema. Every column, constraint and index this slice relies on must exist, be trusted and be enabled.
DECLARE @miss TABLE (n nvarchar(300) NOT NULL);
INSERT @miss (n) SELECT c.t + N'.' + c.c
FROM (VALUES (N'KwLevySettings',N'ID'),
             (N'KwLevySettings',N'CompanyID'),
             (N'KwLevySettings',N'BoardRemunerationAccountId'),
             (N'KwLevySettings',N'ReviewedByName'),
             (N'KwLevySettings',N'ReviewedAt'),
             (N'KwLevySettings',N'UpdatedBy'),
             (N'KwLevySettings',N'UpdatedAt'),
             (N'KwLevyRules',N'ID'),
             (N'KwLevyRules',N'CompanyID'),
             (N'KwLevyRules',N'LevyCode'),
             (N'KwLevyRules',N'IsApplicable'),
             (N'KwLevyRules',N'RatePct'),
             (N'KwLevyRules',N'ExpenseAccountId'),
             (N'KwLevyRules',N'PayableAccountId'),
             (N'KwLevyRules',N'DeductStatutoryReserve'),
             (N'KwLevyRules',N'StatutoryReservePct'),
             (N'KwLevyRules',N'OffsetLossesBroughtForward'),
             (N'KwLevyRules',N'DueMonths'),
             (N'KwLevyRules',N'DueDay'),
             (N'KwLevyRules',N'Sources'),
             (N'KwLevyRules',N'UpdatedBy'),
             (N'KwLevyRules',N'UpdatedAt'),
             (N'KwLevyComputations',N'ID'),
             (N'KwLevyComputations',N'CompanyID'),
             (N'KwLevyComputations',N'LevyCode'),
             (N'KwLevyComputations',N'FiscalYearId'),
             (N'KwLevyComputations',N'ProfitBeforeLevies'),
             (N'KwLevyComputations',N'Deductions'),
             (N'KwLevyComputations',N'Base'),
             (N'KwLevyComputations',N'RatePct'),
             (N'KwLevyComputations',N'Credits'),
             (N'KwLevyComputations',N'Amount'),
             (N'KwLevyComputations',N'Inputs'),
             (N'KwLevyComputations',N'DueDate'),
             (N'KwLevyComputations',N'Status'),
             (N'KwLevyComputations',N'JournalEntryId'),
             (N'KwLevyComputations',N'CreatedBy'),
             (N'KwLevyComputations',N'CreatedAt'),
             (N'KwLevyComputations',N'ReversedBy'),
             (N'KwLevyComputations',N'ReversedAt')) c(t, c)
WHERE COL_LENGTH(N'dbo.' + c.t, c.c) IS NULL;
INSERT @miss (n) SELECT k.n
FROM (VALUES (N'FK_KwLevySettings_Board'),(N'FK_KwLevyRules_Expense'),(N'FK_KwLevyRules_Payable'),(N'FK_KwLevyComputations_Year'),(N'FK_KwLevyComputations_Entry')) k(n)
WHERE NOT EXISTS (SELECT 1 FROM sys.foreign_keys f WHERE f.name = k.n AND f.is_not_trusted = 0 AND f.is_disabled = 0 AND f.parent_object_id IN (OBJECT_ID(N'dbo.KwLevySettings'), OBJECT_ID(N'dbo.KwLevyRules'), OBJECT_ID(N'dbo.KwLevyComputations')));
INSERT @miss (n) SELECT k.n
FROM (VALUES (N'CK_KwLevySettings_Review'),(N'CK_KwLevyRules_Code'),(N'CK_KwLevyRules_Rate'),(N'CK_KwLevyRules_ReservePct'),(N'CK_KwLevyRules_DueMonths'),(N'CK_KwLevyRules_DueDay'),(N'CK_KwLevyRules_Accounts'),(N'CK_KwLevyComputations_Code'),(N'CK_KwLevyComputations_Deductions'),(N'CK_KwLevyComputations_Credits'),(N'CK_KwLevyComputations_Amount'),(N'CK_KwLevyComputations_Status'),(N'CK_KwLevyComputations_Entry'),(N'CK_KwLevyComputations_Reversed')) k(n)
WHERE NOT EXISTS (SELECT 1 FROM sys.check_constraints x WHERE x.name = k.n AND x.is_not_trusted = 0 AND x.is_disabled = 0 AND x.parent_object_id IN (OBJECT_ID(N'dbo.KwLevySettings'), OBJECT_ID(N'dbo.KwLevyRules'), OBJECT_ID(N'dbo.KwLevyComputations')));
INSERT @miss (n) SELECT k.n
FROM (VALUES (N'dbo.KwLevySettings',N'PK_KwLevySettings',1,0),(N'dbo.KwLevySettings',N'UX_KwLevySettings_Company',1,0),(N'dbo.KwLevyRules',N'PK_KwLevyRules',1,0),(N'dbo.KwLevyRules',N'UX_KwLevyRules_Levy',1,0),(N'dbo.KwLevyComputations',N'PK_KwLevyComputations',1,0),(N'dbo.KwLevyComputations',N'UX_KwLevyComputations_Live',1,1),(N'dbo.KwLevyComputations',N'UX_KwLevyComputations_Entry',1,1)) k(t, n, u, f)
WHERE NOT EXISTS (SELECT 1 FROM sys.indexes i WHERE i.object_id = OBJECT_ID(k.t) AND i.name = k.n AND i.is_unique = k.u AND i.has_filter = k.f AND i.is_disabled = 0);
INSERT @miss (n) SELECT k.n
FROM (VALUES (N'dbo.KwLevyRules',N'DF_KwLevyRules_Applicable'),(N'dbo.KwLevyRules',N'DF_KwLevyRules_Reserve'),(N'dbo.KwLevyRules',N'DF_KwLevyRules_ReservePct'),(N'dbo.KwLevyRules',N'DF_KwLevyRules_Losses'),(N'dbo.KwLevyRules',N'DF_KwLevyRules_DueMonths'),(N'dbo.KwLevyRules',N'DF_KwLevyRules_DueDay'),(N'dbo.KwLevyComputations',N'DF_KwLevyComputations_CreatedAt')) k(t, n)
WHERE NOT EXISTS (SELECT 1 FROM sys.default_constraints d WHERE d.name = k.n AND d.parent_object_id = OBJECT_ID(k.t));
-- the assertion is the COUNT; the list is only the message (built with FOR XML, not by aggregate concatenation)
IF (SELECT COUNT(*) FROM @miss) > 0
BEGIN
  DECLARE @msg nvarchar(2048) = LEFT(N'Kuwait levies slice read-back failed; missing, untrusted or disabled: '
    + (SELECT n + N' ' FROM @miss FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 2048);
  THROW 51763, @msg, 1;
END

COMMIT TRANSACTION;
SELECT t.name AS [Table], (SELECT COUNT(*) FROM sys.partitions p WHERE p.object_id = t.object_id AND p.index_id IN (0,1) AND p.rows > 0) AS NonEmptyPartitions
FROM sys.tables t WHERE t.name IN (N'KwLevySettings',N'KwLevyRules',N'KwLevyComputations') ORDER BY t.name;
