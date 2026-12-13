-- ACCOUNTING PHASE 1 — cash accounts are MARKED, not guessed from a code (ACCOUNTING-GAPS-BRIEF item 19).
-- The cash-flow statement, the dashboard's cash figure, the cheque bank picker and the AI cash insight used
-- "every account whose code starts with 1101". They now read Accounts.CashFlowCategory = 'Cash'.
--
-- This script marks, ONCE PER COMPANY, the postable accounts under 1101 as cash, so nothing changes on the
-- day it is applied. A company that already has any account marked 'Cash' is left alone, so a later
-- correction by an accountant (unmarking a 1101 account, marking a bank coded 1103) is never undone by a re-run.
-- No schema change: CashFlowCategory already exists.
-- RUN ON ONE CONNECTION with sqlcmd -I -b.
SET XACT_ABORT ON;
SET NOCOUNT ON;
BEGIN TRANSACTION;
IF COL_LENGTH('dbo.Accounts','CashFlowCategory') IS NULL
  THROW 51710,'dbo.Accounts.CashFlowCategory must exist first.',1;

UPDATE a SET a.[CashFlowCategory] = N'Cash'
FROM dbo.Accounts a
WHERE a.[Code] LIKE N'1101%' AND a.[IsPostable] = 1
  AND NOT EXISTS (SELECT 1 FROM dbo.Accounts c WHERE c.[CompanyID] = a.[CompanyID] AND c.[CashFlowCategory] = N'Cash');
PRINT CONCAT('Accounts marked as cash: ', @@ROWCOUNT);
COMMIT TRANSACTION;
