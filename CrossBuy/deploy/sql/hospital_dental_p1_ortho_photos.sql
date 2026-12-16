-- ==========================================================================================
-- Dental phase 1 - ortho progress photos: the clinical photo set of an orthodontic case at each stage.
--
--   HospitalOrthoPhotos  one photo: the case it belongs to, the platform document that holds its bytes (PlatformDocuments,
--                        a document of the case, entity type HospitalOrthoCase - the bytes are never kept here), which
--                        photo of the set it is (3 of the face, 3 of the teeth closed, 2 occlusal), the stage of the case
--                        (Initial, Progress, Final), the day it was taken, the file name, type and size, and a caption.
--                        A photo is voided with a reason, never deleted.
--
-- The photo belongs to its case's company: (CompanyId, CaseId) against HospitalOrthoCases (CompanyId, ID). That parent key
-- was added by SQL-101; it is added here too when missing (guarded the same way), so this slice stands alone. DocumentId
-- references PlatformDocuments (Id). Codes are compared under Latin1_General_BIN. A missing parent table THROWs 52270
-- before anything; everything is read back at the end (THROW 52272 rolls the whole change back). LOCK_TIMEOUT: a schema
-- lock not granted within 60 s raises 1222 and XACT_ABORT rolls everything back. Only plain T-SQL: nothing here needs a
-- newer server than SQL Server 2016.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 60000;

IF OBJECT_ID(N'dbo.HospitalOrthoCases', N'U') IS NULL OR OBJECT_ID(N'dbo.PlatformDocuments', N'U') IS NULL
    THROW 52270, 'HospitalOrthoCases or PlatformDocuments is missing: apply the dental ortho and document platform slices first, then run this again.', 1;

BEGIN TRANSACTION;

-- the case's (CompanyId, ID) key (SQL-101 adds it; here only when missing)
IF NOT EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = N'UQ_HospitalOrthoCases_Company_ID' AND parent_object_id = OBJECT_ID(N'dbo.HospitalOrthoCases'))
BEGIN
    IF EXISTS (SELECT CompanyId, ID FROM dbo.HospitalOrthoCases GROUP BY CompanyId, ID HAVING COUNT(*) > 1)
        THROW 52271, 'HospitalOrthoCases holds the same (CompanyId, ID) twice: the table is damaged; nothing was changed.', 1;
    ALTER TABLE dbo.HospitalOrthoCases ADD CONSTRAINT UQ_HospitalOrthoCases_Company_ID UNIQUE (CompanyId, ID);
END;

IF OBJECT_ID(N'dbo.HospitalOrthoPhotos', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.HospitalOrthoPhotos
    (
        ID                   int IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalOrthoPhotos PRIMARY KEY,
        CompanyId            int            NOT NULL,
        CaseId               int            NOT NULL,
        DocumentId           bigint         NOT NULL,
        [View]               varchar(16)    NOT NULL,
        Stage                varchar(10)    NOT NULL,
        TakenOn              date           NOT NULL,
        FileName             nvarchar(200)  NOT NULL,
        ContentType          varchar(40)    NOT NULL,
        SizeBytes            int            NOT NULL,
        Caption              nvarchar(200)  NULL,
        CreatedAt            datetime2      NOT NULL,
        CreatedByEmployeeId  int            NOT NULL,
        VoidedAt             datetime2      NULL,
        VoidedByEmployeeId   int            NULL,
        VoidReason           nvarchar(300)  NULL,
        CONSTRAINT FK_HospitalOrthoPhotos_Case FOREIGN KEY (CompanyId, CaseId) REFERENCES dbo.HospitalOrthoCases (CompanyId, ID),
        CONSTRAINT FK_HospitalOrthoPhotos_Document FOREIGN KEY (DocumentId) REFERENCES dbo.PlatformDocuments (Id),
        CONSTRAINT CK_HospitalOrthoPhotos_View CHECK ([View] COLLATE Latin1_General_BIN IN ('ExtraFrontal', 'ExtraSmile', 'ExtraProfile',
                                                      'IntraFrontal', 'IntraRight', 'IntraLeft', 'OcclusalUpper', 'OcclusalLower')),
        CONSTRAINT CK_HospitalOrthoPhotos_Stage CHECK (Stage COLLATE Latin1_General_BIN IN ('Initial', 'Progress', 'Final')),
        -- a still photo of at most 15 MB (the same limit the service applies)
        CONSTRAINT CK_HospitalOrthoPhotos_Type CHECK (ContentType COLLATE Latin1_General_BIN IN ('image/jpeg', 'image/png', 'image/webp')),
        CONSTRAINT CK_HospitalOrthoPhotos_Size CHECK (SizeBytes BETWEEN 1 AND 15728640),
        -- a voided photo says when, by whom and why; a live one says none of it
        CONSTRAINT CK_HospitalOrthoPhotos_Void CHECK ((VoidedAt IS NULL AND VoidedByEmployeeId IS NULL AND VoidReason IS NULL)
                                                   OR (VoidedAt IS NOT NULL AND VoidedByEmployeeId IS NOT NULL AND VoidReason IS NOT NULL))
    );
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_HospitalOrthoPhotos_Case' AND object_id = OBJECT_ID(N'dbo.HospitalOrthoPhotos'))
    CREATE INDEX IX_HospitalOrthoPhotos_Case ON dbo.HospitalOrthoPhotos (CompanyId, CaseId, TakenOn);

-- read-back: the parent key, the table, its 5 CHECKs trusted and enabled, the index, and both foreign keys on exactly
-- their columns, trusted and enabled
IF NOT EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = N'UQ_HospitalOrthoCases_Company_ID' AND parent_object_id = OBJECT_ID(N'dbo.HospitalOrthoCases') AND type = 'UQ')
   OR OBJECT_ID(N'dbo.HospitalOrthoPhotos', N'U') IS NULL
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID(N'dbo.HospitalOrthoPhotos')
          AND name LIKE N'CK_HospitalOrthoPhotos_%' AND is_not_trusted = 0 AND is_disabled = 0) <> 5
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_HospitalOrthoPhotos_Case' AND object_id = OBJECT_ID(N'dbo.HospitalOrthoPhotos'))
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys fk
        WHERE fk.name = N'FK_HospitalOrthoPhotos_Case' AND fk.parent_object_id = OBJECT_ID(N'dbo.HospitalOrthoPhotos')
          AND fk.referenced_object_id = OBJECT_ID(N'dbo.HospitalOrthoCases') AND fk.is_not_trusted = 0 AND fk.is_disabled = 0
          AND (SELECT COUNT(*) FROM sys.foreign_key_columns c WHERE c.constraint_object_id = fk.object_id) = 2
          AND EXISTS (SELECT 1 FROM sys.foreign_key_columns c WHERE c.constraint_object_id = fk.object_id
                        AND COL_NAME(c.parent_object_id, c.parent_column_id) = N'CompanyId' AND COL_NAME(c.referenced_object_id, c.referenced_column_id) = N'CompanyId')
          AND EXISTS (SELECT 1 FROM sys.foreign_key_columns c WHERE c.constraint_object_id = fk.object_id
                        AND COL_NAME(c.parent_object_id, c.parent_column_id) = N'CaseId' AND COL_NAME(c.referenced_object_id, c.referenced_column_id) = N'ID'))
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys fk
        WHERE fk.name = N'FK_HospitalOrthoPhotos_Document' AND fk.parent_object_id = OBJECT_ID(N'dbo.HospitalOrthoPhotos')
          AND fk.referenced_object_id = OBJECT_ID(N'dbo.PlatformDocuments') AND fk.is_not_trusted = 0 AND fk.is_disabled = 0
          AND (SELECT COUNT(*) FROM sys.foreign_key_columns c WHERE c.constraint_object_id = fk.object_id) = 1
          AND EXISTS (SELECT 1 FROM sys.foreign_key_columns c WHERE c.constraint_object_id = fk.object_id
                        AND COL_NAME(c.parent_object_id, c.parent_column_id) = N'DocumentId' AND COL_NAME(c.referenced_object_id, c.referenced_column_id) = N'Id'))
    THROW 52272, 'Dental phase 1 ortho photos did not land whole (the key, the table, a CHECK, the index or a foreign key is missing, untrusted, disabled or on the wrong columns); everything was rolled back.', 1;

COMMIT TRANSACTION;
