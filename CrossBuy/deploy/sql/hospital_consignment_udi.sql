-- ==========================================================================================
-- Hospital SQL-145 - supplier implants carry their UDI (the owner's second review, 2026-12-24): a consignment implant
-- may be received by scanning its GS1 UDI ((01) GTIN (17) expiry (10) lot (21) serial). The serial, lot and expiry come
-- from the code; the GTIN and the code are kept, so a supplier's recall naming a GTIN and a lot finds every implant,
-- and through it every patient who received one.
--
--   HospitalConsignments  + Gtin nvarchar(14) NULL, Udi nvarchar(120) NULL
--                         + IX_HospitalConsignments_GtinLot (CompanyId, Gtin, Lot) WHERE Gtin IS NOT NULL
--
-- Idempotent. No data written: implants received by serial alone keep NULL. Only new, nullable columns.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalConsignments','U') IS NULL
    THROW 53148, 'Run the consignment slice first (hospital_h38_consignment.sql).', 1;

IF COL_LENGTH('dbo.HospitalConsignments','Gtin') IS NULL ALTER TABLE dbo.HospitalConsignments ADD Gtin nvarchar(14) NULL;
IF COL_LENGTH('dbo.HospitalConsignments','Udi') IS NULL  ALTER TABLE dbo.HospitalConsignments ADD Udi nvarchar(120) NULL;

-- the index and the check name columns added above, so they are compiled after them
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalConsignments') AND name = 'IX_HospitalConsignments_GtinLot')
    EXEC sp_executesql N'CREATE INDEX IX_HospitalConsignments_GtinLot ON dbo.HospitalConsignments (CompanyId, Gtin, Lot) WHERE Gtin IS NOT NULL';
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalConsignments_Gtin')
    EXEC sp_executesql N'ALTER TABLE dbo.HospitalConsignments WITH CHECK ADD CONSTRAINT CK_HospitalConsignments_Gtin CHECK (Gtin IS NULL OR (LEN(Gtin) = 14 AND Gtin NOT LIKE ''%[^0-9]%''))';

-- read back: the two columns, the index and the trusted check
IF (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalConsignments') AND name IN ('Gtin', 'Udi') AND is_nullable = 1) <> 2
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalConsignments') AND name = 'IX_HospitalConsignments_GtinLot' AND has_filter = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalConsignments_Gtin' AND is_not_trusted = 0)
    THROW 53149, 'hospital_consignment_udi.sql did not read back as written.', 1;

COMMIT TRANSACTION;
