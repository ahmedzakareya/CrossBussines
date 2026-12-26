-- ==========================================================================================
-- SQL-180 - a library item whose bytes live on the document platform (D2, Primary 2026-12-26).
-- A daily site report attachment used to be written under wwwroot/uploads/library/{company}/ and listed in the File Manager by
-- that path: PrivateFileGate scoped it to the company, but any signed-in employee of the company could open it, with no check
-- of sitereport-read on its project. From this slice on, the upload stores the bytes with the document platform, owned by the
-- report (DailySiteReportDocumentOwnerResolver), and the library item points at that document instead of a path. Every door
-- that serves a library item's bytes takes the document's gate when DocumentId is set.
--
--   LibraryItems.DocumentId   bigint NULL, FK PlatformDocuments(Id). NULL for every existing row (all data is test data: no
--                             backward migration; old rows keep their StoredPath and their file).
--   CK_LibraryItems_Document  a row with a document is a file and has no stored path: the two kinds of file never mix.
--   IX_LibraryItems_Document  filtered on DocumentId IS NOT NULL.
--
-- Idempotent: each piece is added only when missing. The read-back THROWs if any is missing, the check or the foreign key is
-- untrusted or disabled, or the column is not a nullable bigint.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.LibraryItems','U') IS NULL OR OBJECT_ID('dbo.PlatformDocuments','U') IS NULL
    THROW 53699, 'Run library.sql and comm_documents_001.sql first.', 1;

IF COL_LENGTH('dbo.LibraryItems', 'DocumentId') IS NULL
    ALTER TABLE dbo.LibraryItems ADD DocumentId bigint NULL;

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_LibraryItems_Document')
    EXEC (N'ALTER TABLE dbo.LibraryItems WITH CHECK ADD CONSTRAINT FK_LibraryItems_Document FOREIGN KEY (DocumentId) REFERENCES dbo.PlatformDocuments (Id);');

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_LibraryItems_Document')
    EXEC (N'ALTER TABLE dbo.LibraryItems WITH CHECK ADD CONSTRAINT CK_LibraryItems_Document CHECK (DocumentId IS NULL OR (IsFolder = 0 AND StoredPath IS NULL));');

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.LibraryItems') AND name = 'IX_LibraryItems_Document')
    EXEC (N'CREATE INDEX IX_LibraryItems_Document ON dbo.LibraryItems (DocumentId) WHERE DocumentId IS NOT NULL;');

-- read back: the column (nullable bigint), the key and the check trusted and enabled, the filtered index
IF NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.LibraryItems') AND c.name = 'DocumentId' AND t.name = 'bigint' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_LibraryItems_Document' AND parent_object_id = OBJECT_ID('dbo.LibraryItems') AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_LibraryItems_Document' AND parent_object_id = OBJECT_ID('dbo.LibraryItems') AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.LibraryItems') AND name = 'IX_LibraryItems_Document' AND has_filter = 1)
    THROW 53700, 'library_item_document.sql did not read back as written.', 1;

COMMIT TRANSACTION;
