-- PROJECTS gap section 12 phase 1 - the variation-order workflow (SYSTEM-GAPS-MASTER section 12, 2026-12-18).
-- A variation order used to go Draft -> Approved in one click and change the BOQ and the contract value at once. The workflow is now:
--   Draft -> Submitted -> (Returned -> Submitted) | ClientPending | Rejected ;  ClientPending -> Approved | Rejected.
-- Only Approved (the CLIENT's acceptance) touches the BOQ and the contract; its time extension moves the project end date.
-- This slice adds the columns that record each step and two CHECKs:
--   SubmittedAt/By, ClientSentAt/By, ClientRef nvarchar(80), RejectedAt/By, DecisionNote nvarchar(500),
--   TimeExtensionDays int NOT NULL DEFAULT 0 (CK_VariationOrders_TimeExtension: 0..3650),
--   CK_VariationOrders_Status: Status IN the six values above.
-- Additive and idempotent: safe to run more than once. Nothing is dropped, no row is rewritten (all data is test data; existing
-- Draft/Approved rows already satisfy the status CHECK, and the new day count defaults to 0).
-- AN INTEGRITY KEY REFUSES LOUDLY: if a row already holds a status outside the six, the slice THROWS 52122 with the count and the
-- first offending id BEFORE the CHECK is attempted. It never rewrites a status.
-- DEPLOY ORDER: this slice BEFORE the code (the code reads and writes the new columns).
-- RUN ON ONE CONNECTION with sqlcmd -I -b; XACT_ABORT rolls everything back on any failure. Ends with a read-back that THROWS 52126.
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

IF OBJECT_ID('dbo.VariationOrders','U') IS NULL
 THROW 52120,'dbo.VariationOrders does not exist as a table (projects_p6d_variation.sql first). Stop and look.',1;
IF COL_LENGTH('dbo.VariationOrders','Status') IS NULL
 THROW 52121,'dbo.VariationOrders.Status is missing. Stop and look.',1;

-- the pre-count: any status outside the six (read under a lock so none is born before the CHECK)
DECLARE @bad int, @firstId int, @msg nvarchar(400);
SELECT @bad = COUNT(*) FROM dbo.VariationOrders WITH (HOLDLOCK, UPDLOCK)
 WHERE Status IS NULL OR Status NOT IN (N'Draft', N'Submitted', N'Returned', N'ClientPending', N'Approved', N'Rejected');
IF @bad > 0
BEGIN
  SELECT TOP (1) @firstId = ID FROM dbo.VariationOrders
   WHERE Status IS NULL OR Status NOT IN (N'Draft', N'Submitted', N'Returned', N'ClientPending', N'Approved', N'Rejected') ORDER BY ID;
  SET @msg = CONCAT(N'dbo.VariationOrders already holds ', @bad, N' row(s) with a status outside the workflow (first: ID ', @firstId,
    N'). Look at them; this slice does not rewrite a status.');
  THROW 52122, @msg, 1;
END

IF COL_LENGTH('dbo.VariationOrders','SubmittedAt')  IS NULL ALTER TABLE dbo.VariationOrders ADD SubmittedAt  datetime2 NULL;
IF COL_LENGTH('dbo.VariationOrders','SubmittedBy')  IS NULL ALTER TABLE dbo.VariationOrders ADD SubmittedBy  int NULL;
IF COL_LENGTH('dbo.VariationOrders','ClientSentAt') IS NULL ALTER TABLE dbo.VariationOrders ADD ClientSentAt datetime2 NULL;
IF COL_LENGTH('dbo.VariationOrders','ClientSentBy') IS NULL ALTER TABLE dbo.VariationOrders ADD ClientSentBy int NULL;
IF COL_LENGTH('dbo.VariationOrders','ClientRef')    IS NULL ALTER TABLE dbo.VariationOrders ADD ClientRef    nvarchar(80) NULL;
IF COL_LENGTH('dbo.VariationOrders','RejectedAt')   IS NULL ALTER TABLE dbo.VariationOrders ADD RejectedAt   datetime2 NULL;
IF COL_LENGTH('dbo.VariationOrders','RejectedBy')   IS NULL ALTER TABLE dbo.VariationOrders ADD RejectedBy   int NULL;
IF COL_LENGTH('dbo.VariationOrders','DecisionNote') IS NULL ALTER TABLE dbo.VariationOrders ADD DecisionNote nvarchar(500) NULL;
IF COL_LENGTH('dbo.VariationOrders','TimeExtensionDays') IS NULL
 ALTER TABLE dbo.VariationOrders ADD TimeExtensionDays int NOT NULL CONSTRAINT DF_VariationOrders_TimeExtensionDays DEFAULT (0);

-- the CHECKs reference the new column, so they run as their own statements (a batch is compiled before its ALTERs run)
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.VariationOrders') AND name = N'CK_VariationOrders_Status')
 EXEC (N'ALTER TABLE dbo.VariationOrders WITH CHECK ADD CONSTRAINT CK_VariationOrders_Status
   CHECK (Status IN (N''Draft'', N''Submitted'', N''Returned'', N''ClientPending'', N''Approved'', N''Rejected''));');
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.VariationOrders') AND name = N'CK_VariationOrders_TimeExtension')
 EXEC (N'ALTER TABLE dbo.VariationOrders WITH CHECK ADD CONSTRAINT CK_VariationOrders_TimeExtension
   CHECK (TimeExtensionDays >= 0 AND TimeExtensionDays <= 3650);');

-- read-back: every column with its type, length and nullability; both CHECKs trusted and enabled
DECLARE @cols int;
SELECT @cols = COUNT(*) FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
 WHERE c.object_id = OBJECT_ID('dbo.VariationOrders') AND (
      (c.name = N'SubmittedAt'  AND t.name = N'datetime2' AND c.is_nullable = 1)
   OR (c.name = N'SubmittedBy'  AND t.name = N'int'       AND c.is_nullable = 1)
   OR (c.name = N'ClientSentAt' AND t.name = N'datetime2' AND c.is_nullable = 1)
   OR (c.name = N'ClientSentBy' AND t.name = N'int'       AND c.is_nullable = 1)
   OR (c.name = N'ClientRef'    AND t.name = N'nvarchar'  AND c.max_length = 160 AND c.is_nullable = 1)
   OR (c.name = N'RejectedAt'   AND t.name = N'datetime2' AND c.is_nullable = 1)
   OR (c.name = N'RejectedBy'   AND t.name = N'int'       AND c.is_nullable = 1)
   OR (c.name = N'DecisionNote' AND t.name = N'nvarchar'  AND c.max_length = 1000 AND c.is_nullable = 1)
   OR (c.name = N'TimeExtensionDays' AND t.name = N'int'  AND c.is_nullable = 0));
IF @cols <> 9
 THROW 52123,'dbo.VariationOrders workflow columns are missing or of the wrong type/length/nullability. Stop and look.',1;
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.VariationOrders')
   AND name = N'CK_VariationOrders_Status' AND is_disabled = 0 AND is_not_trusted = 0)
 THROW 52124,'CK_VariationOrders_Status is missing, disabled or not trusted. Stop and look.',1;
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.VariationOrders')
   AND name = N'CK_VariationOrders_TimeExtension' AND is_disabled = 0 AND is_not_trusted = 0)
 THROW 52125,'CK_VariationOrders_TimeExtension is missing, disabled or not trusted. Stop and look.',1;
IF NOT EXISTS (SELECT 1 FROM sys.default_constraints d JOIN sys.columns c ON c.object_id = d.parent_object_id AND c.column_id = d.parent_column_id
   WHERE d.parent_object_id = OBJECT_ID('dbo.VariationOrders') AND c.name = N'TimeExtensionDays' AND REPLACE(REPLACE(d.definition, N'(', N''), N')', N'') = N'0')
 THROW 52126,'TimeExtensionDays has no DEFAULT (0). Stop and look.',1;

COMMIT TRANSACTION;
PRINT 'projects_phase1_variation_workflow: workflow columns and CHECKs in place.';
