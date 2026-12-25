-- ==========================================================================================
-- Hospital SQL-162 - SNOMED CT map imports (sg50a, Primary 2026-12-25): one row per CSV file a pharmacist uploads to fill the
-- hospital's own SNOMED CT allergy map (SQL-159). The file itself lives on the document platform (the File Manager), owned by
-- this row through HospitalSnomedImportDocumentOwnerResolver: the row is the evidence of who imported what, when, and with
-- what result. This slice ships no SNOMED code and writes no data.
--
--   HospitalSnomedImports      ID, CompanyId, DocumentId (the stored CSV, FK PlatformDocuments; NULL only between the row's
--                              insert and the file's upload, which fill it in one request), FileName, the preview's counts
--                              (Lines, Added, Changed, Unchanged, Refused, all >= 0), CreatedAt/By, AppliedAt/By (NULL until
--                              applied; an import applies once: the application sets AppliedAt only WHERE AppliedAt IS NULL)
--
-- Idempotent: the table, its key, check and indexes are added only when missing. The read-back THROWs if any is missing, the
-- check or the foreign key is untrusted, or the column count differs.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalSnomedAllergenCodes','U') IS NULL OR OBJECT_ID('dbo.PlatformDocuments','U') IS NULL
    THROW 53588, 'Run hospital_snomed_allergy.sql (SQL-159) and comm_documents_001.sql first.', 1;

IF OBJECT_ID('dbo.HospitalSnomedImports','U') IS NULL
BEGIN
    CREATE TABLE dbo.HospitalSnomedImports (
        ID int IDENTITY(1,1) NOT NULL,
        CompanyId int NOT NULL,
        DocumentId bigint NULL,
        FileName nvarchar(200) NOT NULL,
        Lines int NOT NULL,
        Added int NOT NULL,
        Changed int NOT NULL,
        Unchanged int NOT NULL,
        Refused int NOT NULL,
        CreatedAt datetime2 NOT NULL,
        CreatedByEmployeeId int NULL,
        AppliedAt datetime2 NULL,
        AppliedByEmployeeId int NULL,
        CONSTRAINT PK_HospitalSnomedImports PRIMARY KEY (ID),
        CONSTRAINT FK_HospitalSnomedImports_Document FOREIGN KEY (DocumentId) REFERENCES dbo.PlatformDocuments (Id),
        CONSTRAINT CK_HospitalSnomedImports_Counts CHECK (Lines >= 0 AND Added >= 0 AND Changed >= 0 AND Unchanged >= 0 AND Refused >= 0
            AND Added + Changed + Unchanged + Refused <= Lines AND (AppliedAt IS NULL OR DocumentId IS NOT NULL))
    );
    CREATE INDEX IX_HospitalSnomedImports_Company ON dbo.HospitalSnomedImports (CompanyId, CreatedAt);
    CREATE INDEX IX_HospitalSnomedImports_Document ON dbo.HospitalSnomedImports (DocumentId);
END;

-- read back: the table and its column count, the check and the foreign key trusted and enabled, both indexes
IF (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalSnomedImports')) <> 13
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalSnomedImports_Counts' AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalSnomedImports_Document' AND is_not_trusted = 0 AND is_disabled = 0)
   OR (SELECT COUNT(*) FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalSnomedImports') AND name IN ('IX_HospitalSnomedImports_Company','IX_HospitalSnomedImports_Document')) <> 2
    THROW 53589, 'hospital_snomed_import.sql did not read back as written.', 1;

COMMIT TRANSACTION;
