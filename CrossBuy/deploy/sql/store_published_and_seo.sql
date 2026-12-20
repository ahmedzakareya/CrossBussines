-- ==========================================================================================
-- Store SQL-118 - GAPS section 22 PHASE 1: an item is published to the online store by a flag of its own, not by the
-- accident of its code starting with 'STORE-', and carries the shop's own words: a search-engine title and
-- description and a long description (Arabic and English), and a display order.
--
--   Items.StorePublished          bit NOT NULL DEFAULT 0
--   Items.StoreSortOrder          int NULL (>= 0; empty = after the ordered ones)
--   Items.StoreSeoTitle(En)       nvarchar(70) NULL
--   Items.StoreSeoDescription(En) nvarchar(160) NULL
--   Items.StoreDescription(En)    nvarchar(4000) NULL
--   IX_Items_StorePublished       (CompanyID, StoreSortOrder) WHERE StorePublished = 1
--
-- When the flag column is first added, the items the store shows today (code 'STORE-%') are marked published, so the
-- catalogue looks the same before and after. That is the column's starting value, written once in the same
-- transaction; a re-run writes nothing. Idempotent.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.Items','U') IS NULL
    THROW 52640, 'dbo.Items is missing.', 1;

DECLARE @added bit = 0;
IF COL_LENGTH('dbo.Items', 'StorePublished') IS NULL
BEGIN
    ALTER TABLE dbo.Items ADD StorePublished bit NOT NULL CONSTRAINT DF_Items_StorePublished DEFAULT (0);
    SET @added = 1;
END
IF COL_LENGTH('dbo.Items', 'StoreSortOrder') IS NULL
    ALTER TABLE dbo.Items ADD StoreSortOrder int NULL;
IF COL_LENGTH('dbo.Items', 'StoreSeoTitle') IS NULL
    ALTER TABLE dbo.Items ADD StoreSeoTitle nvarchar(70) NULL;
IF COL_LENGTH('dbo.Items', 'StoreSeoTitleEn') IS NULL
    ALTER TABLE dbo.Items ADD StoreSeoTitleEn nvarchar(70) NULL;
IF COL_LENGTH('dbo.Items', 'StoreSeoDescription') IS NULL
    ALTER TABLE dbo.Items ADD StoreSeoDescription nvarchar(160) NULL;
IF COL_LENGTH('dbo.Items', 'StoreSeoDescriptionEn') IS NULL
    ALTER TABLE dbo.Items ADD StoreSeoDescriptionEn nvarchar(160) NULL;
IF COL_LENGTH('dbo.Items', 'StoreDescription') IS NULL
    ALTER TABLE dbo.Items ADD StoreDescription nvarchar(4000) NULL;
IF COL_LENGTH('dbo.Items', 'StoreDescriptionEn') IS NULL
    ALTER TABLE dbo.Items ADD StoreDescriptionEn nvarchar(4000) NULL;

IF @added = 1
    EXEC (N'UPDATE dbo.Items SET StorePublished = 1 WHERE ItemCode LIKE N''STORE-%'';');

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_Items_StoreSortOrder')
    EXEC (N'ALTER TABLE dbo.Items WITH CHECK ADD CONSTRAINT CK_Items_StoreSortOrder CHECK (StoreSortOrder IS NULL OR StoreSortOrder >= 0);');

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.Items') AND name = 'IX_Items_StorePublished')
    EXEC (N'CREATE INDEX IX_Items_StorePublished ON dbo.Items (CompanyID, StoreSortOrder) WHERE StorePublished = 1;');

-- read back: eight columns of the right type and size, the default, the trusted check and the filtered index
IF (SELECT COUNT(*) FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
    WHERE c.object_id = OBJECT_ID('dbo.Items') AND (
           (c.name = 'StorePublished' AND t.name = 'bit' AND c.is_nullable = 0)
        OR (c.name = 'StoreSortOrder' AND t.name = 'int' AND c.is_nullable = 1)
        OR (c.name IN ('StoreSeoTitle', 'StoreSeoTitleEn') AND t.name = 'nvarchar' AND c.max_length = 140 AND c.is_nullable = 1)
        OR (c.name IN ('StoreSeoDescription', 'StoreSeoDescriptionEn') AND t.name = 'nvarchar' AND c.max_length = 320 AND c.is_nullable = 1)
        OR (c.name IN ('StoreDescription', 'StoreDescriptionEn') AND t.name = 'nvarchar' AND c.max_length = 8000 AND c.is_nullable = 1))) <> 8
   OR NOT EXISTS (SELECT 1 FROM sys.default_constraints WHERE name = 'DF_Items_StorePublished' AND parent_object_id = OBJECT_ID('dbo.Items'))
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_Items_StoreSortOrder' AND is_not_trusted = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.Items') AND name = 'IX_Items_StorePublished' AND has_filter = 1)
    THROW 52641, 'store_published_and_seo.sql did not read back as written.', 1;

COMMIT TRANSACTION;
