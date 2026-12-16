-- ==========================================================================================
-- Dental phase 1 - ortho ceph: a cephalometric tracing of an orthodontic case.
--
--   HospitalOrthoCephs   one tracing: the case it belongs to, the lateral cephalogram it is drawn on (a picture already
--                        attached to an imaging order, HospitalRadImages - the bytes are never copied), when the film
--                        was taken and at which stage of the case (Initial, Progress, Final), and the landmarks placed
--                        on it as JSON ({"S":[x,y],"N":[x,y],...}, picture pixels). The angles (SNA, SNB, ANB, SN-MP,
--                        FMA, IMPA, U1-SN, interincisal) are computed from the landmarks on every read, never stored.
--                        A tracing is voided with a reason, never deleted.
--
-- A tracing belongs to its case's company and to its picture's company: both keys are composite, (CompanyId, CaseId)
-- against HospitalOrthoCases (CompanyId, ID) and (CompanyId, RadImageId) against HospitalRadImages (CompanyId, ID).
-- Those two parents gain UNIQUE (CompanyId, ID) for it: ID is already their primary key, so no existing row can break
-- the new key (it is checked before it is added: THROW 52261 when duplicates exist, which would mean a damaged table).
-- Points must be a valid JSON object (ISJSON(Points, OBJECT) = 1, v2; v1 only checked the outer braces and is upgraded).
-- Codes are compared under Latin1_General_BIN (a lower-case stage is refused though the collation is case-insensitive).
-- A missing parent table THROWs 52260 before anything; everything is read back at the end (THROW 52262 rolls the whole
-- change back). LOCK_TIMEOUT: a schema lock not granted within 60 s raises 1222 and XACT_ABORT rolls everything back.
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

IF OBJECT_ID(N'dbo.HospitalOrthoCases', N'U') IS NULL OR OBJECT_ID(N'dbo.HospitalRadImages', N'U') IS NULL
    THROW 52260, 'HospitalOrthoCases or HospitalRadImages is missing: apply the hospital H31 and dental ortho slices first, then run this again.', 1;

BEGIN TRANSACTION;

-- the parents' (CompanyId, ID) keys
IF NOT EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = N'UQ_HospitalOrthoCases_Company_ID' AND parent_object_id = OBJECT_ID(N'dbo.HospitalOrthoCases'))
BEGIN
    IF EXISTS (SELECT CompanyId, ID FROM dbo.HospitalOrthoCases GROUP BY CompanyId, ID HAVING COUNT(*) > 1)
        THROW 52261, 'HospitalOrthoCases holds the same (CompanyId, ID) twice: the table is damaged; nothing was changed.', 1;
    ALTER TABLE dbo.HospitalOrthoCases ADD CONSTRAINT UQ_HospitalOrthoCases_Company_ID UNIQUE (CompanyId, ID);
END;
IF NOT EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = N'UQ_HospitalRadImages_Company_ID' AND parent_object_id = OBJECT_ID(N'dbo.HospitalRadImages'))
BEGIN
    IF EXISTS (SELECT CompanyId, ID FROM dbo.HospitalRadImages GROUP BY CompanyId, ID HAVING COUNT(*) > 1)
        THROW 52261, 'HospitalRadImages holds the same (CompanyId, ID) twice: the table is damaged; nothing was changed.', 1;
    ALTER TABLE dbo.HospitalRadImages ADD CONSTRAINT UQ_HospitalRadImages_Company_ID UNIQUE (CompanyId, ID);
END;

IF OBJECT_ID(N'dbo.HospitalOrthoCephs', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.HospitalOrthoCephs
    (
        ID                   int IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalOrthoCephs PRIMARY KEY,
        CompanyId            int            NOT NULL,
        CaseId               int            NOT NULL,
        RadImageId           int            NOT NULL,
        Stage                varchar(10)    NOT NULL,
        TakenOn              date           NOT NULL,
        Points               nvarchar(1000) NOT NULL CONSTRAINT DF_HospitalOrthoCephs_Points DEFAULT (N'{}'),
        Note                 nvarchar(500)  NULL,
        CreatedAt            datetime2      NOT NULL,
        CreatedByEmployeeId  int            NOT NULL,
        UpdatedAt            datetime2      NULL,
        UpdatedByEmployeeId  int            NULL,
        VoidedAt             datetime2      NULL,
        VoidedByEmployeeId   int            NULL,
        VoidReason           nvarchar(300)  NULL,
        CONSTRAINT FK_HospitalOrthoCephs_Case FOREIGN KEY (CompanyId, CaseId) REFERENCES dbo.HospitalOrthoCases (CompanyId, ID),
        CONSTRAINT FK_HospitalOrthoCephs_Image FOREIGN KEY (CompanyId, RadImageId) REFERENCES dbo.HospitalRadImages (CompanyId, ID),
        CONSTRAINT CK_HospitalOrthoCephs_Stage CHECK (Stage COLLATE Latin1_General_BIN IN ('Initial', 'Progress', 'Final')),
        -- the landmarks are a valid JSON object (ISJSON with OBJECT needs SQL Server 2022+; live and local both qualify)
        CONSTRAINT CK_HospitalOrthoCephs_Points CHECK (ISJSON(Points, OBJECT) = 1),
        -- a voided tracing says when, by whom and why; a live one says none of it
        CONSTRAINT CK_HospitalOrthoCephs_Void CHECK ((VoidedAt IS NULL AND VoidedByEmployeeId IS NULL AND VoidReason IS NULL)
                                                  OR (VoidedAt IS NOT NULL AND VoidedByEmployeeId IS NOT NULL AND VoidReason IS NOT NULL))
    );
END;

-- v2: the Points CHECK is a real JSON-object test (ISJSON(..., OBJECT), SQL Server 2022+), not a brace shape that
-- accepted N'{not json}'. A table created by v1 has its brace CHECK replaced; WITH CHECK validates every existing row,
-- so a bad row refuses loudly (547) and everything rolls back.
IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_HospitalOrthoCephs_Points'
             AND parent_object_id = OBJECT_ID(N'dbo.HospitalOrthoCephs') AND definition NOT LIKE N'%isjson%')
BEGIN
    ALTER TABLE dbo.HospitalOrthoCephs DROP CONSTRAINT CK_HospitalOrthoCephs_Points;
    ALTER TABLE dbo.HospitalOrthoCephs WITH CHECK ADD CONSTRAINT CK_HospitalOrthoCephs_Points CHECK (ISJSON(Points, OBJECT) = 1);
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_HospitalOrthoCephs_Case' AND object_id = OBJECT_ID(N'dbo.HospitalOrthoCephs'))
    CREATE INDEX IX_HospitalOrthoCephs_Case ON dbo.HospitalOrthoCephs (CompanyId, CaseId, TakenOn);

-- read-back: the two parent keys, the table, its 3 CHECKs trusted and enabled, the index, and both foreign keys on
-- exactly their two column pairs, trusted and enabled
IF NOT EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = N'UQ_HospitalOrthoCases_Company_ID' AND parent_object_id = OBJECT_ID(N'dbo.HospitalOrthoCases') AND type = 'UQ')
   OR NOT EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = N'UQ_HospitalRadImages_Company_ID' AND parent_object_id = OBJECT_ID(N'dbo.HospitalRadImages') AND type = 'UQ')
   OR OBJECT_ID(N'dbo.HospitalOrthoCephs', N'U') IS NULL
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID(N'dbo.HospitalOrthoCephs')
          AND name LIKE N'CK_HospitalOrthoCephs_%' AND is_not_trusted = 0 AND is_disabled = 0) <> 3
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_HospitalOrthoCephs_Points'
          AND parent_object_id = OBJECT_ID(N'dbo.HospitalOrthoCephs') AND definition LIKE N'%isjson%')
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_HospitalOrthoCephs_Case' AND object_id = OBJECT_ID(N'dbo.HospitalOrthoCephs'))
   OR (SELECT COUNT(*) FROM sys.foreign_keys fk
        WHERE fk.parent_object_id = OBJECT_ID(N'dbo.HospitalOrthoCephs') AND fk.is_not_trusted = 0 AND fk.is_disabled = 0
          AND (SELECT COUNT(*) FROM sys.foreign_key_columns c WHERE c.constraint_object_id = fk.object_id) = 2
          AND EXISTS (SELECT 1 FROM sys.foreign_key_columns c WHERE c.constraint_object_id = fk.object_id
                        AND COL_NAME(c.parent_object_id, c.parent_column_id) = N'CompanyId' AND COL_NAME(c.referenced_object_id, c.referenced_column_id) = N'CompanyId')
          AND ((fk.name = N'FK_HospitalOrthoCephs_Case' AND fk.referenced_object_id = OBJECT_ID(N'dbo.HospitalOrthoCases')
                AND EXISTS (SELECT 1 FROM sys.foreign_key_columns c WHERE c.constraint_object_id = fk.object_id
                              AND COL_NAME(c.parent_object_id, c.parent_column_id) = N'CaseId' AND COL_NAME(c.referenced_object_id, c.referenced_column_id) = N'ID'))
            OR (fk.name = N'FK_HospitalOrthoCephs_Image' AND fk.referenced_object_id = OBJECT_ID(N'dbo.HospitalRadImages')
                AND EXISTS (SELECT 1 FROM sys.foreign_key_columns c WHERE c.constraint_object_id = fk.object_id
                              AND COL_NAME(c.parent_object_id, c.parent_column_id) = N'RadImageId' AND COL_NAME(c.referenced_object_id, c.referenced_column_id) = N'ID')))) <> 2
    THROW 52262, 'Dental phase 1 ortho ceph did not land whole (a key, the table, a CHECK, the index or a foreign key is missing, untrusted, disabled or on the wrong columns); everything was rolled back.', 1;

COMMIT TRANSACTION;
