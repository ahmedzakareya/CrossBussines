-- ==========================================================================================
-- Hospital SQL-169 - a dental implant carries its UDI (sg73): the dentist scans the implant's GS1 label ((01) GTIN
-- (17) expiry (10) lot (21) serial) and the GTIN, serial, expiry and the code itself are kept beside the lot, so a
-- recall naming a GTIN and a lot finds the dental implants of that lot, and through them the patients.
--
--   HospitalImplants  + Gtin nvarchar(14) NULL, Serial nvarchar(60) NULL, ExpiryDate date NULL, Udi nvarchar(120) NULL
--                     + IX_HospitalImplants_GtinLot (CompanyId, Gtin, Lot) WHERE Gtin IS NOT NULL
--                     + CK_HospitalImplants_Gtin (14 digits or NULL)
--
-- Idempotent. No data written: implants recorded by lot alone keep NULL. Only new, nullable columns.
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

IF OBJECT_ID('dbo.HospitalImplants','U') IS NULL
    THROW 53169, 'Run the dental cases slice first (hospital_h17_dental_cases.sql).', 1;

IF COL_LENGTH('dbo.HospitalImplants','Gtin') IS NULL ALTER TABLE dbo.HospitalImplants ADD Gtin nvarchar(14) NULL;
IF COL_LENGTH('dbo.HospitalImplants','Serial') IS NULL ALTER TABLE dbo.HospitalImplants ADD Serial nvarchar(60) NULL;
IF COL_LENGTH('dbo.HospitalImplants','ExpiryDate') IS NULL ALTER TABLE dbo.HospitalImplants ADD ExpiryDate date NULL;
IF COL_LENGTH('dbo.HospitalImplants','Udi') IS NULL ALTER TABLE dbo.HospitalImplants ADD Udi nvarchar(120) NULL;

-- the index and the check name columns added above, so they are compiled after them
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalImplants') AND name = 'IX_HospitalImplants_GtinLot')
    EXEC sp_executesql N'CREATE INDEX IX_HospitalImplants_GtinLot ON dbo.HospitalImplants (CompanyId, Gtin, Lot) WHERE Gtin IS NOT NULL';
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalImplants_Gtin')
    EXEC sp_executesql N'ALTER TABLE dbo.HospitalImplants WITH CHECK ADD CONSTRAINT CK_HospitalImplants_Gtin CHECK (Gtin IS NULL OR (LEN(Gtin) = 14 AND Gtin NOT LIKE ''%[^0-9]%''))';

-- read back: the four columns, the index and the trusted check
IF (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalImplants') AND name IN ('Gtin', 'Serial', 'ExpiryDate', 'Udi') AND is_nullable = 1) <> 4
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalImplants') AND name = 'IX_HospitalImplants_GtinLot' AND has_filter = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalImplants_Gtin' AND is_not_trusted = 0)
    THROW 53170, 'hospital_dental_implant_udi.sql did not read back as written.', 1;

COMMIT TRANSACTION;
