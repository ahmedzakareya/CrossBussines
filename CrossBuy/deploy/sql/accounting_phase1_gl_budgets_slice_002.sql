-- ACCOUNTING PHASE 1 — GL budgets, slice 002: a foreign key from a budget line to its cost centre.
-- Raised by the TARGET tab when it applied slice 001 (SQL-57): GlBudgetLines.AccountId and GlBudgetId have
-- foreign keys but CostCenterId did not, so the database would accept a line pointing at a cost centre that
-- does not exist. The application already refuses one (GlBudgetService.SaveLineAsync checks the cost centre
-- belongs to the company); this makes the database refuse it too, for any other writer.
-- One constraint only; no table, column, data or trigger is touched. Idempotent: safe to run more than once.
-- Refuses (THROW 51731) instead of creating an untrusted key if any existing line already points nowhere.
-- RUN ON ONE CONNECTION with sqlcmd -I -b, AFTER accounting_phase1_gl_budgets.sql.
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.GlBudgetLines','U') IS NULL OR OBJECT_ID('dbo.CostCenters','U') IS NULL
 THROW 51731,'GlBudgetLines (accounting_phase1_gl_budgets.sql) and CostCenters must exist first.',1;

IF OBJECT_ID('dbo.FK_GlBudgetLines_CostCenter','F') IS NULL
BEGIN
  IF EXISTS (SELECT 1 FROM dbo.GlBudgetLines l WHERE l.[CostCenterId] IS NOT NULL
             AND NOT EXISTS (SELECT 1 FROM dbo.CostCenters c WHERE c.[ID] = l.[CostCenterId]))
    THROW 51731,'A budget line points at a cost centre that does not exist; repair it before adding the key.',1;
  ALTER TABLE dbo.GlBudgetLines WITH CHECK
    ADD CONSTRAINT FK_GlBudgetLines_CostCenter FOREIGN KEY ([CostCenterId]) REFERENCES dbo.CostCenters([ID]);
END

COMMIT TRANSACTION;
SELECT name, is_not_trusted FROM sys.foreign_keys WHERE name = N'FK_GlBudgetLines_CostCenter';
