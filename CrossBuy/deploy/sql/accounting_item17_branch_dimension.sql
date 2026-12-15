-- ACCOUNTING item 17 — the branch dimension, and the control/heading distinction (ACCOUNTING-GAPS-BRIEF item 17).
-- 1. dbo.JournalEntries.BranchId int NULL      the branch an entry belongs to.
--    FK_JournalEntries_Branch: (CompanyID, BranchId) REFERENCES dbo.Branches (CompanyID, ID) — COMPOSITE on purpose.
--    Branches belong to several companies (measured: four companies hold branches), so a plain FK to Branches(ID) would
--    let a company-1 entry carry another company's branch. The composite key makes that unrepresentable. It needs
--    UQ_Branches_Company_ID UNIQUE (CompanyID, ID) on dbo.Branches (ID is already the key, so no row can violate it).
-- 2. dbo.JournalEntryLines.BranchId int NULL   a line's branch (payroll splits one entry across employees' branches).
--    A line has no CompanyID column, so the same rule is enforced by TR_JournalEntryLines_BranchCompany: an insert or
--    update whose branch belongs to another company than the line's entry THROWS 52176. Plus FK_JournalEntryLines_Branch
--    (BranchId) REFERENCES dbo.Branches (ID), so a branch in use cannot be deleted.
-- 3. dbo.Accounts.IsControl bit NOT NULL DEFAULT 0   a non-postable account that SYSTEM entries post to through a
--    sub-ledger (receivables, payables). A heading is non-postable and NOT control: nothing may post to it. The writer
--    (JournalEntryService) used to let any system entry post to any non-postable account; from the code that ships with
--    this slice, a system entry may post to a non-postable account only when it is IsControl.
--    SEED: the two sub-ledger control codes, 1102 (receivables) and 2101 (payables) — the default codes of the account
--    map's ArControl and ApControl roles — and only where they are NON-postable (a postable 1102 needs no flag).
--    System lines on non-postable accounts sit on exactly these two and on no other account, measured 2026-12-15:
--    on local CrossBuyDB2 1102 holds 1378 such lines and 2101 holds 221; on the live server (measured by TARGET,
--    read-only) 1102 holds 1173 and 2101 holds 201, all company 1.
--    THE SEED RUNS ONLY IN THE RUN THAT CREATES THE COLUMN. A re-run never sets the flag again, so a person who later
--    clears it on purpose is not overruled (if system lines still sit on that account, the re-run then refuses 52174
--    instead: proved under rollback), and a company whose chart arrives later is flagged by a decision, not by a re-run. It is not company-scoped: the codes are the platform's default chart codes in every company.
--    Pre-flight proxy: before this slice, «IsControl = 0» and «Code not 1102/2101» are the same set (a brand-new
--    column defaulting to 0, seeded on exactly those codes). They stop agreeing once any account is flagged by hand.
--    The account map's per-ROLE IsControl (C#) is a different question: «moving this role needs a zero balance». The
--    per-ACCOUNT flag answers «may a system entry post here». The receivables and payables roles accept only an IsControl
--    account or their default code; the VAT and retained-earnings roles take ordinary postable accounts.
-- INTEGRITY REFUSES LOUDLY: after the seed, any SYSTEM line on a non-postable account that is not IsControl THROWS 52174,
--    naming how many and the first account. Nothing is changed to make room: the slice never moves a line or flips a flag
--    beyond the two seeded codes.
-- EXISTING ENTRIES: every BranchId stays NULL («بدون فرع»). No backfill; history is not assigned to a branch after the fact.
-- No index on the new columns: at today's size a scan is cheap, and a filtered index would impose SET-option demands on
--    every connection that writes the ledger.
-- Additive. Idempotent in these words: it re-runs cleanly UNLESS a person has changed something since (a hand-cleared
-- IsControl on an account system lines still post to makes a re-run refuse 52174). No DROP. Data written: Accounts.IsControl on the two seeded codes only (an UPDATE outside the
-- application, so no AccountingFieldAudits row: it initialises a new column, it changes no existing value).
-- RUN with sqlcmd -I -b on ONE connection. Read-back THROWS 52175 if anything is missing or of the wrong shape.
-- It also REPORTS (never refuses) every DISABLED trigger on JournalEntries, JournalEntryLines, Accounts and Branches,
-- before any THROW, so a guard switched off and never switched back on is seen by whoever runs this, failed runs included.
-- DEPLOY ORDER: this slice BEFORE item 17's code: the model maps all three columns, so EF selects them on every
-- journal entry, journal line and account read.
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

IF OBJECT_ID('dbo.JournalEntries','U') IS NULL OR OBJECT_ID('dbo.JournalEntryLines','U') IS NULL
   OR OBJECT_ID('dbo.Accounts','U') IS NULL OR OBJECT_ID('dbo.Branches','U') IS NULL
 THROW 52170,'dbo.JournalEntries, dbo.JournalEntryLines, dbo.Accounts or dbo.Branches is missing. Stop and look.',1;
IF COL_LENGTH('dbo.Branches','CompanyID') IS NULL OR COL_LENGTH('dbo.JournalEntries','CompanyID') IS NULL
 THROW 52171,'dbo.Branches.CompanyID or dbo.JournalEntries.CompanyID is missing. Stop and look.',1;
-- a column of this name that already exists with another type is not ours to reinterpret
IF EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
           WHERE c.name = N'BranchId' AND c.object_id IN (OBJECT_ID('dbo.JournalEntries'), OBJECT_ID('dbo.JournalEntryLines'))
             AND (t.name <> N'int' OR c.is_nullable = 0))
   OR EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
           WHERE c.object_id = OBJECT_ID('dbo.Accounts') AND c.name = N'IsControl' AND (t.name <> N'bit' OR c.is_nullable = 1))
 THROW 52172,'A BranchId or IsControl column already exists with another type or nullability. Stop and look.',1;

-- report, never refuse: a disabled guard on a table this slice touches. FIRST, before any THROW, so it prints on the
-- runs that fail too (a THROW ends the batch).
DECLARE @t sysname, @p sysname;
DECLARE dis CURSOR LOCAL FAST_FORWARD FOR
 SELECT OBJECT_NAME(parent_id), name FROM sys.triggers
 WHERE is_disabled = 1 AND parent_id IN (OBJECT_ID('dbo.JournalEntries'), OBJECT_ID('dbo.JournalEntryLines'), OBJECT_ID('dbo.Accounts'), OBJECT_ID('dbo.Branches'));
OPEN dis; FETCH NEXT FROM dis INTO @p, @t;
WHILE @@FETCH_STATUS = 0
BEGIN
  PRINT CONCAT(N'NOTE: trigger ', @t, N' on dbo.', @p, N' is DISABLED. This slice does not change it; report it.');
  FETCH NEXT FROM dis INTO @p, @t;
END
CLOSE dis; DEALLOCATE dis;

-- 1. the composite key's target, then the entry's branch
IF NOT EXISTS (SELECT 1 FROM sys.key_constraints WHERE parent_object_id = OBJECT_ID('dbo.Branches') AND name = N'UQ_Branches_Company_ID')
 ALTER TABLE dbo.Branches ADD CONSTRAINT UQ_Branches_Company_ID UNIQUE (CompanyID, ID);
IF COL_LENGTH('dbo.JournalEntries','BranchId') IS NULL
 ALTER TABLE dbo.JournalEntries ADD BranchId int NULL;
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID('dbo.JournalEntries') AND name = N'FK_JournalEntries_Branch')
 EXEC(N'ALTER TABLE dbo.JournalEntries WITH CHECK ADD CONSTRAINT FK_JournalEntries_Branch FOREIGN KEY (CompanyID, BranchId) REFERENCES dbo.Branches (CompanyID, ID);');

-- 2. the line's branch, its key and its company guard
IF COL_LENGTH('dbo.JournalEntryLines','BranchId') IS NULL
 ALTER TABLE dbo.JournalEntryLines ADD BranchId int NULL;
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID('dbo.JournalEntryLines') AND name = N'FK_JournalEntryLines_Branch')
 EXEC(N'ALTER TABLE dbo.JournalEntryLines WITH CHECK ADD CONSTRAINT FK_JournalEntryLines_Branch FOREIGN KEY (BranchId) REFERENCES dbo.Branches (ID);');
IF OBJECT_ID('dbo.TR_JournalEntryLines_BranchCompany','TR') IS NULL
 EXEC(N'CREATE TRIGGER dbo.TR_JournalEntryLines_BranchCompany ON dbo.JournalEntryLines AFTER INSERT, UPDATE AS
BEGIN
 SET NOCOUNT ON;
 IF EXISTS (SELECT 1 FROM inserted i
            JOIN dbo.JournalEntries e ON e.ID = i.JournalEntryId
            JOIN dbo.Branches b ON b.ID = i.BranchId
            WHERE i.BranchId IS NOT NULL AND b.CompanyID <> e.CompanyID)
  THROW 52176, ''A journal line names a branch of another company than its entry.'', 1;
END');

-- 3. the control flag, its seed, and the loud check
IF COL_LENGTH('dbo.Accounts','IsControl') IS NULL
BEGIN
 ALTER TABLE dbo.Accounts ADD IsControl bit NOT NULL CONSTRAINT DF_Accounts_IsControl DEFAULT (0);
 EXEC(N'UPDATE dbo.Accounts SET IsControl = 1 WHERE Code IN (N''1102'', N''2101'') AND IsPostable = 0;');
END

DECLARE @bad int, @firstCo int, @firstCode nvarchar(40), @msg nvarchar(400);
EXEC sp_executesql N'
SELECT @bad = COUNT(*), @firstCo = MIN(a.CompanyID)
FROM dbo.JournalEntryLines l JOIN dbo.JournalEntries e ON e.ID = l.JournalEntryId JOIN dbo.Accounts a ON a.ID = l.AccountId
WHERE a.IsPostable = 0 AND a.IsControl = 0 AND LTRIM(RTRIM(ISNULL(e.SourceType, N''''))) <> N'''';
SELECT TOP (1) @firstCode = a.Code
FROM dbo.JournalEntryLines l JOIN dbo.JournalEntries e ON e.ID = l.JournalEntryId JOIN dbo.Accounts a ON a.ID = l.AccountId
WHERE a.IsPostable = 0 AND a.IsControl = 0 AND LTRIM(RTRIM(ISNULL(e.SourceType, N''''))) <> N'''' ORDER BY a.CompanyID, a.Code;',
 N'@bad int OUTPUT, @firstCo int OUTPUT, @firstCode nvarchar(40) OUTPUT', @bad = @bad OUTPUT, @firstCo = @firstCo OUTPUT, @firstCode = @firstCode OUTPUT;
IF @bad > 0
BEGIN
  SET @msg = CONCAT(N'System entries already post ', @bad, N' line(s) to non-postable accounts that are not control accounts (first: company ',
    @firstCo, N', account ', @firstCode, N'). Decide whether each such account is a sub-ledger control account, then run this again.');
  THROW 52174, @msg, 1;
END

-- read-back
DECLARE @ok int = 0;
SELECT @ok =
   (SELECT COUNT(*) FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
    WHERE c.name = N'BranchId' AND t.name = N'int' AND c.is_nullable = 1
      AND c.object_id IN (OBJECT_ID('dbo.JournalEntries'), OBJECT_ID('dbo.JournalEntryLines')))
 + (SELECT COUNT(*) FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
    WHERE c.object_id = OBJECT_ID('dbo.Accounts') AND c.name = N'IsControl' AND t.name = N'bit' AND c.is_nullable = 0)
 + (SELECT COUNT(*) FROM sys.key_constraints WHERE parent_object_id = OBJECT_ID('dbo.Branches') AND name = N'UQ_Branches_Company_ID' AND type = 'UQ')
 -- the entry's key is composite: exactly (CompanyID, BranchId) -> (CompanyID, ID)
 + (SELECT CASE WHEN COUNT(*) = 2 THEN 1 ELSE 0 END FROM sys.foreign_keys fk
    JOIN sys.foreign_key_columns fc ON fc.constraint_object_id = fk.object_id
    JOIN sys.columns pc ON pc.object_id = fc.parent_object_id AND pc.column_id = fc.parent_column_id
    JOIN sys.columns rc ON rc.object_id = fc.referenced_object_id AND rc.column_id = fc.referenced_column_id
    WHERE fk.name = N'FK_JournalEntries_Branch' AND fk.parent_object_id = OBJECT_ID('dbo.JournalEntries')
      AND fk.referenced_object_id = OBJECT_ID('dbo.Branches') AND fk.is_disabled = 0 AND fk.is_not_trusted = 0
      AND ((pc.name = N'CompanyID' AND rc.name = N'CompanyID') OR (pc.name = N'BranchId' AND rc.name = N'ID')))
 + (SELECT COUNT(*) FROM sys.foreign_keys WHERE name = N'FK_JournalEntryLines_Branch' AND parent_object_id = OBJECT_ID('dbo.JournalEntryLines')
      AND referenced_object_id = OBJECT_ID('dbo.Branches') AND is_disabled = 0 AND is_not_trusted = 0)
 + (SELECT COUNT(*) FROM sys.triggers WHERE name = N'TR_JournalEntryLines_BranchCompany' AND parent_id = OBJECT_ID('dbo.JournalEntryLines') AND is_disabled = 0);
IF @ok <> 7
 THROW 52175,'Item 17 read-back failed: a BranchId column, IsControl, UQ_Branches_Company_ID, a branch key or TR_JournalEntryLines_BranchCompany is missing, disabled or of the wrong shape. Stop and look.',1;

COMMIT TRANSACTION;
PRINT 'accounting_item17_branch_dimension: BranchId on entries and lines, Accounts.IsControl, keys and guard in place.';
