-- ACCOUNTING PHASE 0 — correctness controls (ACCOUNTING-GAPS-BRIEF, 2026-12-13).
-- Idempotent and additive: safe to run more than once. Apply BEFORE the code that reads these columns.
--
--  1. YearEndClosings: who closed the year, who reopened it, when and why.
--  2. YearEndClosings: at most ONE live closing per company and fiscal year (a re-run cannot close twice).
--  3. VatReturns.CarryForwardApplied: the carried-forward VAT credit a return used.
--  4. Posted journals are immutable IN THE DATABASE, not only in application code:
--       * no line of a Posted/Reversed entry may be deleted, or have its account, amounts, currency,
--         dimensions or entry changed (descriptions stay editable);
--       * no line may be added to a Posted/Reversed entry;
--       * no Posted/Reversed entry may be deleted.
--     Corrections are reversing entries (JournalEntryService.ReverseAsync), never edits.
--     Pattern: TR_JournalEntries_FunctionalEvidenceImmutable (journal_functional_currency_snapshot.sql).
-- RUN ON ONE CONNECTION: the transaction opens in the first batch and commits in the last, across GO
-- separators. Use sqlcmd -I -b (XACT_ABORT rolls the whole script back on any failure). Do NOT paste it into a
-- tool that opens a new connection per batch.
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.YearEndClosings','U') IS NULL OR OBJECT_ID('dbo.VatReturns','U') IS NULL
 OR OBJECT_ID('dbo.JournalEntries','U') IS NULL OR OBJECT_ID('dbo.JournalEntryLines','U') IS NULL
 THROW 51700,'The accounting schema (YearEndClosings, VatReturns, JournalEntries, JournalEntryLines) must exist first.',1;

-- 1. year-close actor and reopen evidence
IF COL_LENGTH('dbo.YearEndClosings','ClosedBy') IS NULL
 ALTER TABLE dbo.YearEndClosings ADD ClosedBy int NULL;
IF COL_LENGTH('dbo.YearEndClosings','ReopenedBy') IS NULL
 ALTER TABLE dbo.YearEndClosings ADD ReopenedBy int NULL;
IF COL_LENGTH('dbo.YearEndClosings','ReopenedAt') IS NULL
 ALTER TABLE dbo.YearEndClosings ADD ReopenedAt datetime2 NULL;
IF COL_LENGTH('dbo.YearEndClosings','ReopenReason') IS NULL
 ALTER TABLE dbo.YearEndClosings ADD ReopenReason nvarchar(500) NULL;

-- 3. VAT carry-forward used by a return
IF COL_LENGTH('dbo.VatReturns','CarryForwardApplied') IS NULL
 ALTER TABLE dbo.VatReturns ADD CarryForwardApplied decimal(19,4) NOT NULL CONSTRAINT DF_VatReturns_CarryForwardApplied DEFAULT(0);
GO

-- 2. one live closing per company/year. Built only when existing data allows it: duplicates left by the
--    old re-runnable close are REPORTED, never deleted (they each carry a posted closing entry that must be
--    reversed by an accountant). The code lock in ClosingService.CloseYearAsync prevents new ones meanwhile.
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID('dbo.YearEndClosings') AND name='UX_YearEndClosings_Company_Year_Closed')
BEGIN
 IF EXISTS(SELECT CompanyID, FiscalYearId FROM dbo.YearEndClosings WHERE Status='Closed' GROUP BY CompanyID, FiscalYearId HAVING COUNT(*)>1)
 BEGIN
  DECLARE @dups nvarchar(max) = (SELECT STRING_AGG(CONCAT('company ',CompanyID,' year ',FiscalYearId,' (',n,' closings)'), '; ')
   FROM (SELECT CompanyID, FiscalYearId, COUNT(*) n FROM dbo.YearEndClosings WHERE Status='Closed' GROUP BY CompanyID, FiscalYearId HAVING COUNT(*)>1) d);
  PRINT CONCAT('WARNING: UX_YearEndClosings_Company_Year_Closed NOT created — duplicate live closings exist: ', @dups,
   '. Reverse the extra closing entries, mark those rows Reopened, then run this script again.');
 END
 ELSE
  CREATE UNIQUE INDEX UX_YearEndClosings_Company_Year_Closed ON dbo.YearEndClosings(CompanyID, FiscalYearId) WHERE Status='Closed';
END
GO

-- 4a. lines of a posted entry
CREATE OR ALTER TRIGGER dbo.TR_JournalEntryLines_PostedImmutable ON dbo.JournalEntryLines AFTER INSERT, UPDATE, DELETE AS
BEGIN
 SET NOCOUNT ON;
 -- DELETE (or the old side of an UPDATE that moved a line) of a line whose entry is posted
 IF EXISTS(SELECT 1 FROM deleted d JOIN dbo.JournalEntries e ON e.ID=d.JournalEntryId WHERE e.Status IN('Posted','Reversed')
   AND NOT EXISTS(SELECT 1 FROM inserted i WHERE i.ID=d.ID))
  THROW 51701,'A line of a posted journal entry cannot be deleted. Correct it with a reversing entry.',1;
 -- UPDATE of anything but the descriptions on a posted entry's line (every column bracketed: LineNo is a reserved word)
 IF EXISTS(SELECT d.[ID],d.[JournalEntryId],d.[LineNo],d.[AccountId],d.[Debit],d.[Credit],d.[CostCenterId],d.[ProjectId],d.[EmployeeId],d.[CurrencyId],d.[ForeignAmount],d.[ExchangeRate]
   FROM deleted d JOIN dbo.JournalEntries e ON e.ID=d.JournalEntryId WHERE e.Status IN('Posted','Reversed') AND EXISTS(SELECT 1 FROM inserted i WHERE i.ID=d.ID)
   EXCEPT SELECT i.[ID],i.[JournalEntryId],i.[LineNo],i.[AccountId],i.[Debit],i.[Credit],i.[CostCenterId],i.[ProjectId],i.[EmployeeId],i.[CurrencyId],i.[ForeignAmount],i.[ExchangeRate] FROM inserted i)
  THROW 51702,'A line of a posted journal entry cannot be changed. Correct it with a reversing entry.',1;
 -- INSERT of a new line into a posted entry (lines are written while the entry is still a draft)
 IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.JournalEntries e ON e.ID=i.JournalEntryId WHERE e.Status IN('Posted','Reversed')
   AND NOT EXISTS(SELECT 1 FROM deleted d WHERE d.ID=i.ID))
  THROW 51703,'A line cannot be added to a posted journal entry.',1;
END;
GO

-- 4b. a posted entry itself cannot be deleted
CREATE OR ALTER TRIGGER dbo.TR_JournalEntries_PostedNoDelete ON dbo.JournalEntries AFTER DELETE AS
BEGIN
 SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM deleted WHERE Status IN('Posted','Reversed'))
  THROW 51704,'A posted journal entry cannot be deleted. Correct it with a reversing entry.',1;
END;
GO
COMMIT TRANSACTION;
