-- =============================================================================================
-- AI INVOICE READING, slice 001: the supplier's own invoice number, and what the reader learns.
-- Additive and idempotent. Nothing is altered or dropped. SQL BEFORE CODE.
-- Owner request 2026-12-10 («نفذ كل اقتراحاتك»), after the research on what invoice capture lacks.
--
-- 1) PurchaseInvoices.VendorInvoiceNo / VendorInvoiceKey
--    The number the SUPPLIER printed on its invoice (PI-2026-06061) - not our own InvoiceNo. Until now it
--    could only be written into Notes, so nothing could ask "was this supplier invoice recorded before?".
--    VendorInvoiceKey is the same number NORMALISED (upper case, letters and digits only, leading zeros
--    off) so «PI-2026-06061», «pi 2026 6061» and «PI2026006061» are one key. A duplicate is the same key
--    for the same vendor in the same company.
--    NOT UNIQUE in the database, deliberately: editing an invoice reverses and re-posts it, and a
--    reversed invoice keeps its number. The check lives in the code, which skips reversed rows.
--
-- 2) AiVendorItemAliases
--    How a SUPPLIER names an item (as read off its invoice) -> the item it is in this company. Written
--    only when a person SAVES an invoice that came from a reading: the item they kept is the answer. The
--    next invoice from that supplier finds the item by this row before any guessing. The newest answer
--    wins (a person who changes an item corrects the row); Uses counts how often it was confirmed.
--    ReadKey is the reading's distinctive words, stemmed and sorted (InvoiceReading.Key), so word order
--    and the Arabic article do not make two rows of one name.
--
-- CompanyID NOT NULL, no company default anywhere.
-- Run with sqlcmd -I (QUOTED_IDENTIFIER ON): the filtered index needs it.
-- =============================================================================================

IF COL_LENGTH(N'dbo.PurchaseInvoices', N'VendorInvoiceNo') IS NULL
    ALTER TABLE dbo.PurchaseInvoices ADD VendorInvoiceNo NVARCHAR(60) NULL;
GO
IF COL_LENGTH(N'dbo.PurchaseInvoices', N'VendorInvoiceKey') IS NULL
    ALTER TABLE dbo.PurchaseInvoices ADD VendorInvoiceKey NVARCHAR(60) NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_PurchaseInvoices_VendorInvoiceKey' AND object_id = OBJECT_ID(N'dbo.PurchaseInvoices'))
    CREATE INDEX IX_PurchaseInvoices_VendorInvoiceKey ON dbo.PurchaseInvoices (CompanyID, VendorId, VendorInvoiceKey)
        WHERE VendorInvoiceKey IS NOT NULL;
GO

IF OBJECT_ID(N'dbo.AiVendorItemAliases', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AiVendorItemAliases (
        ID                  INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_AiVendorItemAliases PRIMARY KEY,
        CompanyID           INT            NOT NULL,
        VendorId            INT            NOT NULL,
        ReadKey             NVARCHAR(200)  NOT NULL,   -- the reading's stems, sorted
        ReadAs              NVARCHAR(200)  NOT NULL,   -- the reading as printed (not "ReadText": READTEXT is a T-SQL keyword), for a person to see
        ItemId              INT            NOT NULL CONSTRAINT FK_AiVendorItemAliases_Item REFERENCES dbo.Items (ID),
        Uses                INT            NOT NULL CONSTRAINT DF_AiVendorItemAliases_Uses DEFAULT (1),
        CreatedAt           DATETIME2      NOT NULL,
        CreatedByEmployeeId INT            NULL,
        UpdatedAt           DATETIME2      NULL,
        UpdatedByEmployeeId INT            NULL,
        CONSTRAINT CK_AiVendorItemAliases_Uses CHECK (Uses >= 1)
    );
END
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_AiVendorItemAliases_Key' AND object_id = OBJECT_ID(N'dbo.AiVendorItemAliases'))
    CREATE UNIQUE INDEX UX_AiVendorItemAliases_Key ON dbo.AiVendorItemAliases (CompanyID, VendorId, ReadKey);
GO
