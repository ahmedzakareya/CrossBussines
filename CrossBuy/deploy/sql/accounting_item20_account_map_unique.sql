-- ACCOUNTING item 20 — the account map: ONE mapping per role per company (ACCOUNTING-GAPS-BRIEF item 20).
-- The account map lives in dbo.PostingRules, in rows with SourceType = N'AccountMap' (ComponentCode = the role,
-- DebitAccountId = the account). Two rows for one role would make the resolver read whichever SQL returns first, so the
-- role would silently answer with an arbitrary account. This slice adds the integrity key that makes a second row impossible:
--   UX_PostingRules_AccountMap (new): UNIQUE (CompanyID, SourceType, ComponentCode) WHERE SourceType = N'AccountMap'.
--   Filtered, so the Payroll rows (and any other SourceType) are untouched: their uniqueness is not this slice's question.
-- Additive and idempotent: safe to run more than once. Nothing existing is altered or dropped and no data is written.
-- AN INTEGRITY KEY REFUSES LOUDLY: if existing rows already break it, the slice THROWS 51786 with the number of offending
-- groups and the first one's company and role BEFORE the index is attempted. It never deletes or merges a row to make
-- room: which of two mappings is right is the company's decision, not this script's.
-- Blast radius: only rows with SourceType = N'AccountMap' are indexed; today none exist anywhere until item 20's code
-- writes them, so on a database where the code has not run the index is empty. Readers of PostingRules
-- (AccountingPostingService x2, HrLoans, PettyCashService) all filter SourceType = N'Payroll' and never see these rows.
-- RUN ON ONE CONNECTION with sqlcmd -I -b (QUOTED_IDENTIFIER ON is required by a filtered index; XACT_ABORT rolls back
-- everything on any failure). Ends with a read-back that THROWS 51787 if the index is missing or of the wrong shape.
-- AFTER THIS INDEX EXISTS, EVERY connection that writes to dbo.PostingRules needs the seven SET options below (QUOTED_IDENTIFIER,
-- ANSI_NULLS, ANSI_PADDING, ANSI_WARNINGS, ARITHABORT, CONCAT_NULL_YIELDS_NULL ON; NUMERIC_ROUNDABORT OFF), or its INSERT/UPDATE/
-- DELETE fails with error 1934. The application's SqlClient connections have them by default; a FUTURE slice that writes to
-- PostingRules must run with sqlcmd -I too, or its 1934 will read like corruption when it is only a missing option.
-- DEPLOY ORDER: this slice BEFORE item 20's code (so no duplicate can be born in between), and SQL-93 before that code too:
-- PostingRule is an audited type, so changing or clearing a mapping writes to dbo.AccountingFieldAudits.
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

IF OBJECT_ID('dbo.PostingRules','U') IS NULL
 THROW 51785,'dbo.PostingRules does not exist as a table. Stop and look.',1;

-- the pre-count: every (company, role) with more than one AccountMap row
DECLARE @groups int, @firstCo int, @firstRole nvarchar(120), @msg nvarchar(400);
SELECT @groups = COUNT(*) FROM (
  SELECT CompanyID, ComponentCode FROM dbo.PostingRules WITH (HOLDLOCK)
  WHERE SourceType = N'AccountMap' GROUP BY CompanyID, ComponentCode HAVING COUNT(*) > 1) d;
IF @groups > 0
BEGIN
  SELECT TOP (1) @firstCo = CompanyID, @firstRole = ComponentCode FROM dbo.PostingRules
  WHERE SourceType = N'AccountMap' GROUP BY CompanyID, ComponentCode HAVING COUNT(*) > 1 ORDER BY CompanyID, ComponentCode;
  SET @msg = CONCAT(N'The account map already holds ', @groups, N' role(s) mapped more than once (first: company ', @firstCo,
    N', role ', @firstRole, N'). Decide which mapping each keeps, remove the other row through the screen, then run this again.');
  THROW 51786, @msg, 1;
END

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.PostingRules') AND name = N'UX_PostingRules_AccountMap')
 CREATE UNIQUE NONCLUSTERED INDEX UX_PostingRules_AccountMap
  ON dbo.PostingRules (CompanyID, SourceType, ComponentCode)
  WHERE SourceType = N'AccountMap';

-- read-back: the index exists, is unique, is filtered on exactly this predicate, keys exactly these three columns in order
DECLARE @ok bit = 0;
SELECT @ok = 1 FROM sys.indexes i
WHERE i.object_id = OBJECT_ID('dbo.PostingRules') AND i.name = N'UX_PostingRules_AccountMap'
  AND i.is_unique = 1 AND i.has_filter = 1 AND i.is_disabled = 0
  AND REPLACE(REPLACE(REPLACE(i.filter_definition, N' ', N''), N'(', N''), N')', N'') = N'[SourceType]=N''AccountMap'''
  -- exactly three key columns, in this order (no STRING_AGG: it needs a recent compatibility level)
  AND (SELECT COUNT(*) FROM sys.index_columns ic WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 0) = 3
  AND (SELECT COUNT(*) FROM sys.index_columns ic JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
       WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 0
         AND ((ic.key_ordinal = 1 AND c.name = N'CompanyID') OR (ic.key_ordinal = 2 AND c.name = N'SourceType') OR (ic.key_ordinal = 3 AND c.name = N'ComponentCode'))) = 3;
IF @ok = 0
 THROW 51787,'UX_PostingRules_AccountMap is missing, not unique, disabled, or not filtered on SourceType = N''AccountMap'' over (CompanyID, SourceType, ComponentCode). Stop and look.',1;

COMMIT TRANSACTION;
PRINT 'accounting_item20_account_map_unique: UX_PostingRules_AccountMap in place.';
