-- ACCOUNTING PHASE 0 - EMERGENCY HOLD (2026-12-13).
-- TR_JournalEntryLines_PostedImmutable (accounting_phase0_controls.sql) fires on INSERT/UPDATE/DELETE.
-- The deployed application does not yet declare it to EF, so EF writes journal lines with
-- INSERT ... OUTPUT, which SQL Server refuses on a table with an enabled trigger: EVERY journal posting
-- fails ("Could not save changes because the target table has database triggers").
-- This script DISABLES that one trigger (it is not dropped, so nothing about it is lost) until a build
-- that declares it (CrossDbContext HasTrigger) is running; then re-enable with:
--   ENABLE TRIGGER dbo.TR_JournalEntryLines_PostedImmutable ON dbo.JournalEntryLines;
-- TR_JournalEntries_PostedNoDelete is NOT touched: JournalEntries already writes without OUTPUT.
-- Idempotent. RUN with sqlcmd -I -b.
SET XACT_ABORT ON;
SET NOCOUNT ON;
IF OBJECT_ID(N'dbo.TR_JournalEntryLines_PostedImmutable', N'TR') IS NOT NULL
   AND EXISTS (SELECT 1 FROM sys.triggers WHERE name = N'TR_JournalEntryLines_PostedImmutable' AND is_disabled = 0)
BEGIN
  DISABLE TRIGGER dbo.TR_JournalEntryLines_PostedImmutable ON dbo.JournalEntryLines;
  PRINT 'TR_JournalEntryLines_PostedImmutable disabled.';
END
ELSE PRINT 'Nothing to do (trigger absent or already disabled).';
SELECT name, is_disabled FROM sys.triggers WHERE name LIKE N'TR_JournalEntr%';
