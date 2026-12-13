-- =================================================================================================
-- JournalEntryLines: an index on the column every journal is read back through (2026-12-13).
--
-- JournalEntryLines.JournalEntryId carries the foreign key FK_JEL_JE and NO index, so every
-- "the lines of this entry" read scans the whole table. Found by the month-close readiness check
-- (AccountingPeriodControlService.ReadinessAsync, "posted journals that do not balance"): for each
-- posted entry of the month it sums the debits and the credits of that entry's lines, i.e. two full
-- scans per entry, each taking a shared lock on every row it reads. On CrossBuyDB2 (256 entries in
-- November 2026, 7,104 lines) that query ran 33 s under READ COMMITTED (1.4 s with NOLOCK) and hit
-- the 30 s command timeout, so the Fiscal Periods screen's Close and the assistant's month close
-- both failed with a 500.
--
-- Additive and idempotent: one nonclustered index, created only when absent. Debit and Credit are
-- INCLUDEd so the balance check is answered from the index alone. No data changes.
-- =================================================================================================
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'[dbo].[JournalEntryLines]', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes
                   WHERE object_id = OBJECT_ID(N'[dbo].[JournalEntryLines]') AND name = N'IX_JEL_JournalEntry')
BEGIN
    CREATE NONCLUSTERED INDEX [IX_JEL_JournalEntry]
        ON [dbo].[JournalEntryLines] ([JournalEntryId])
        INCLUDE ([Debit], [Credit]);
END
GO
