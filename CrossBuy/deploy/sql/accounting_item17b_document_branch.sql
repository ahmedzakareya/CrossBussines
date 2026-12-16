-- ACCOUNTING item 17b - the branch on back-office documents (ACCOUNTING-GAPS-BRIEF item 17).
-- Item 17a (SQL-96) gave JournalEntries/JournalEntryLines a BranchId and made POS, stock, fixed assets and payroll fill
-- it. A back-office sales invoice, purchase invoice, receipt or payment had nowhere to keep its branch, so an edit
-- (which reverses and re-posts) could not carry it again. This slice gives each of the four documents a branch:
--   dbo.SalesInvoices.BranchId, dbo.PurchaseInvoices.BranchId, dbo.Receipts.BranchId, dbo.Payments.BranchId
--   int NULL, each with the COMPOSITE key (CompanyID, BranchId) -> dbo.Branches (CompanyID, ID) from SQL-96
--   (UQ_Branches_Company_ID), so a document can never carry another company's branch; NULL means "no branch", as before.
-- Returns take the branch of the invoice they return; they get no column.
-- Existing rows stay NULL: nothing is back-filled (all data is test data; history keeps the branch it was posted with).
-- Additive and idempotent: a re-run creates nothing that exists and changes nothing. No DROP, no trigger, no data.
-- REFUSES (52301) without SQL-96. Read-back THROWS 52303 if a column, key or index is missing or of the wrong shape.
-- It REPORTS (never refuses) every DISABLED trigger on the four tables and on Branches, before any THROW.
-- RUN with sqlcmd -I -b on ONE connection (QUOTED_IDENTIFIER ON for the filtered indexes; XACT_ABORT rolls everything
-- back on any failure). Plain T-SQL, nothing newer than SQL Server 2016.
-- DEPLOY ORDER: this slice BEFORE item 17b's code (the model maps the four columns).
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

-- report, never refuse: a disabled guard on a table this slice touches. FIRST, before any THROW.
DECLARE @t sysname, @p sysname;
DECLARE dis CURSOR LOCAL FAST_FORWARD FOR
 SELECT OBJECT_NAME(parent_id), name FROM sys.triggers
 WHERE is_disabled = 1 AND parent_id IN (OBJECT_ID('dbo.SalesInvoices'), OBJECT_ID('dbo.PurchaseInvoices'), OBJECT_ID('dbo.Receipts'),
                                  OBJECT_ID('dbo.Payments'), OBJECT_ID('dbo.Branches'));
OPEN dis; FETCH NEXT FROM dis INTO @p, @t;
WHILE @@FETCH_STATUS = 0
BEGIN
  PRINT CONCAT(N'NOTE: trigger ', @t, N' on dbo.', @p, N' is DISABLED. This slice does not change it; report it.');
  FETCH NEXT FROM dis INTO @p, @t;
END
CLOSE dis; DEALLOCATE dis;

IF OBJECT_ID('dbo.SalesInvoices','U') IS NULL OR OBJECT_ID('dbo.PurchaseInvoices','U') IS NULL OR OBJECT_ID('dbo.Receipts','U') IS NULL
   OR OBJECT_ID('dbo.Payments','U') IS NULL OR OBJECT_ID('dbo.Branches','U') IS NULL
 THROW 52300,'dbo.SalesInvoices, PurchaseInvoices, Receipts, Payments or Branches is missing. Stop and look.',1;
IF NOT EXISTS (SELECT 1 FROM sys.key_constraints WHERE parent_object_id = OBJECT_ID('dbo.Branches') AND name = N'UQ_Branches_Company_ID')
 THROW 52301,'UQ_Branches_Company_ID is missing: apply SQL-96 (accounting_item17_branch_dimension.sql) first.',1;
-- a BranchId that exists already with another type is not ours to reinterpret
IF EXISTS (SELECT 1 FROM sys.columns c WHERE c.name = N'BranchId'
             AND c.object_id IN (OBJECT_ID('dbo.SalesInvoices'), OBJECT_ID('dbo.PurchaseInvoices'), OBJECT_ID('dbo.Receipts'), OBJECT_ID('dbo.Payments'))
             AND (c.system_type_id <> TYPE_ID('int') OR c.is_nullable = 0))
 THROW 52302,'A BranchId column already exists on one of the four documents with another type or NOT NULL. Stop and look.',1;

DECLARE @tbl sysname, @sql nvarchar(max);
DECLARE docs CURSOR LOCAL FAST_FORWARD FOR
 SELECT v.t FROM (VALUES (N'SalesInvoices'), (N'PurchaseInvoices'), (N'Receipts'), (N'Payments')) v(t);
OPEN docs; FETCH NEXT FROM docs INTO @tbl;
WHILE @@FETCH_STATUS = 0
BEGIN
  IF COL_LENGTH(N'dbo.' + @tbl, N'BranchId') IS NULL
    EXEC (N'ALTER TABLE dbo.' + @tbl + N' ADD [BranchId] int NULL;');
  IF OBJECT_ID(N'dbo.FK_' + @tbl + N'_Branch', 'F') IS NULL
  BEGIN
    -- every existing row is NULL, so WITH CHECK validates nothing and leaves the key trusted
    SET @sql = N'ALTER TABLE dbo.' + @tbl + N' WITH CHECK ADD CONSTRAINT FK_' + @tbl + N'_Branch FOREIGN KEY ([CompanyID], [BranchId]) REFERENCES dbo.Branches ([CompanyID], [ID]);';
    EXEC (@sql);
  END
  IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.' + @tbl) AND name = N'IX_' + @tbl + N'_Branch')
  BEGIN
    SET @sql = N'CREATE NONCLUSTERED INDEX IX_' + @tbl + N'_Branch ON dbo.' + @tbl + N' ([CompanyID], [BranchId]) WHERE [BranchId] IS NOT NULL;';
    EXEC (@sql);
  END
  FETCH NEXT FROM docs INTO @tbl;
END
CLOSE docs; DEALLOCATE docs;

-- read-back: four int NULL columns, four trusted composite keys of the right column pairs, four filtered indexes
IF (SELECT COUNT(*) FROM sys.columns c WHERE c.name = N'BranchId' AND c.system_type_id = TYPE_ID('int') AND c.is_nullable = 1
      AND c.object_id IN (OBJECT_ID('dbo.SalesInvoices'), OBJECT_ID('dbo.PurchaseInvoices'), OBJECT_ID('dbo.Receipts'), OBJECT_ID('dbo.Payments'))) <> 4
 THROW 52303,'Read-back: a BranchId column is missing or not int NULL.',1;
IF (SELECT COUNT(*) FROM sys.foreign_keys fk
     WHERE fk.name IN (N'FK_SalesInvoices_Branch', N'FK_PurchaseInvoices_Branch', N'FK_Receipts_Branch', N'FK_Payments_Branch')
       AND fk.referenced_object_id = OBJECT_ID('dbo.Branches') AND fk.is_disabled = 0 AND fk.is_not_trusted = 0
       AND (SELECT COUNT(*) FROM sys.foreign_key_columns k WHERE k.constraint_object_id = fk.object_id) = 2
       AND EXISTS (SELECT 1 FROM sys.foreign_key_columns k WHERE k.constraint_object_id = fk.object_id
                     AND COL_NAME(k.parent_object_id, k.parent_column_id) = N'CompanyID' AND COL_NAME(k.referenced_object_id, k.referenced_column_id) = N'CompanyID')
       AND EXISTS (SELECT 1 FROM sys.foreign_key_columns k WHERE k.constraint_object_id = fk.object_id
                     AND COL_NAME(k.parent_object_id, k.parent_column_id) = N'BranchId' AND COL_NAME(k.referenced_object_id, k.referenced_column_id) = N'ID')) <> 4
 THROW 52303,'Read-back: a composite branch key is missing, disabled, untrusted or of the wrong columns.',1;
IF (SELECT COUNT(*) FROM sys.indexes i WHERE i.has_filter = 1
     AND i.name IN (N'IX_SalesInvoices_Branch', N'IX_PurchaseInvoices_Branch', N'IX_Receipts_Branch', N'IX_Payments_Branch')) <> 4
 THROW 52303,'Read-back: a filtered branch index is missing.',1;

COMMIT TRANSACTION;
PRINT N'SQL-103 accounting_item17b_document_branch: OK';
