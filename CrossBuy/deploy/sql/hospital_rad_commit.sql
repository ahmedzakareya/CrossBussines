-- ==========================================================================================
-- Hospital SQL-166 - an imaging machine asks whether its pictures are safely kept (DICOM Storage Commitment, p115).
-- The owner's second review: device linking.
--
-- A CT or an X-ray machine sends its pictures to the store port (SQL-146) and keeps its own copies until the receiver
-- says it holds them. It asks with an N-ACTION naming each picture (SOP Class + SOP Instance UID); the answer comes
-- back later as an N-EVENT-REPORT listing the pictures kept and the ones not kept. A picture counts as kept only when
-- it is on an imaging order of the machine's own company, its file is in the File Manager, its size is the size we
-- filed, and its SHA-256 is the one we computed from the very bytes we filed.
--
--   HospitalRadImages          + Sha256 char(64) NULL: lowercase hex of the bytes handed to the File Manager when the
--                               picture was filed. NULL for pictures filed before this slice (they are checked by
--                               re-reading the file's DICOM header instead)
--   HospitalRadCommitRequests  one row per question a machine asked: the machine (calling AE), its transaction UID
--                               (unique per company and machine), the order the pictures are on when they all are on
--                               one, the counts asked / kept / not kept, its state, the tries to answer the machine and
--                               when the next is due, when it was answered, and the last refusal
--   HospitalRadCommitItems     one row per picture asked about: the UIDs as asked, the picture they matched (set to
--                               NULL if that picture is later removed), and the answer
--
-- Blast radius: two new tables (no rows); one nullable column on HospitalRadImages, with a check. No data written.
-- Idempotent. Needs the radiology tables and hospital_dicom_store.sql (SQL-146) first.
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

IF OBJECT_ID('dbo.HospitalRadOrders','U') IS NULL OR OBJECT_ID('dbo.HospitalRadImages','U') IS NULL
   OR COL_LENGTH('dbo.HospitalRadImages','DicomSopInstanceUid') IS NULL
    THROW 53601, 'Run the radiology slices and the DICOM store slice (SQL-146) first.', 1;

IF COL_LENGTH('dbo.HospitalRadImages','Sha256') IS NULL
    ALTER TABLE dbo.HospitalRadImages ADD Sha256 char(64) NULL;
IF OBJECT_ID('dbo.CK_HospitalRadImages_Sha256','C') IS NULL
    EXEC(N'ALTER TABLE dbo.HospitalRadImages WITH CHECK ADD CONSTRAINT CK_HospitalRadImages_Sha256 CHECK (Sha256 IS NULL OR (LEN(Sha256) = 64 AND Sha256 COLLATE Latin1_General_BIN NOT LIKE ''%[^0-9a-f]%''));');

IF OBJECT_ID('dbo.HospitalRadCommitRequests','U') IS NULL
BEGIN
    CREATE TABLE dbo.HospitalRadCommitRequests (
        ID              int IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalRadCommitRequests PRIMARY KEY,
        CompanyId       int            NOT NULL,
        RadOrderId      int            NULL,
        CallingAe       nvarchar(16)   NOT NULL,
        TransactionUid  nvarchar(64)   NOT NULL,
        RequestedCount  int            NOT NULL,
        CommittedCount  int            NULL,
        FailedCount     int            NULL,
        State           nvarchar(16)   NOT NULL,
        Attempts        int            NOT NULL CONSTRAINT DF_HospitalRadCommitRequests_Attempts DEFAULT (0),
        NextTryAt       datetime2      NULL,
        SentAt          datetime2      NULL,
        Refusal         nvarchar(200)  NULL,
        CreatedAt       datetime2      NOT NULL,
        UpdatedAt       datetime2      NOT NULL,
        CONSTRAINT CK_HospitalRadCommitRequests_State CHECK (State IN (N'Queued', N'Sent', N'Unreachable', N'Refused')),
        CONSTRAINT CK_HospitalRadCommitRequests_Counts CHECK (RequestedCount >= 0 AND Attempts >= 0
            AND (CommittedCount IS NULL OR CommittedCount >= 0) AND (FailedCount IS NULL OR FailedCount >= 0)),
        CONSTRAINT FK_HospitalRadCommitRequests_Order FOREIGN KEY (RadOrderId) REFERENCES dbo.HospitalRadOrders(ID)
    );
    CREATE UNIQUE INDEX UX_HospitalRadCommitRequests_Company_Ae_Tx ON dbo.HospitalRadCommitRequests (CompanyId, CallingAe, TransactionUid);
    CREATE INDEX IX_HospitalRadCommitRequests_Company_State_Next ON dbo.HospitalRadCommitRequests (CompanyId, State, NextTryAt);
    CREATE INDEX IX_HospitalRadCommitRequests_CompanyId_RadOrderId ON dbo.HospitalRadCommitRequests (CompanyId, RadOrderId);
END

IF OBJECT_ID('dbo.HospitalRadCommitItems','U') IS NULL
BEGIN
    CREATE TABLE dbo.HospitalRadCommitItems (
        ID              int IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalRadCommitItems PRIMARY KEY,
        CompanyId       int            NOT NULL,
        RequestId       int            NOT NULL,
        SopClassUid     nvarchar(64)   NOT NULL,
        SopInstanceUid  nvarchar(64)   NOT NULL,
        ImageId         int            NULL,
        Result          nvarchar(16)   NULL,
        FailReason      nvarchar(16)   NULL,
        CONSTRAINT CK_HospitalRadCommitItems_Result CHECK (Result IS NULL OR Result IN (N'Committed', N'Failed')),
        CONSTRAINT FK_HospitalRadCommitItems_Request FOREIGN KEY (RequestId) REFERENCES dbo.HospitalRadCommitRequests(ID) ON DELETE CASCADE,
        CONSTRAINT FK_HospitalRadCommitItems_Image FOREIGN KEY (ImageId) REFERENCES dbo.HospitalRadImages(ID) ON DELETE SET NULL
    );
    CREATE UNIQUE INDEX UX_HospitalRadCommitItems_Request_Sop ON dbo.HospitalRadCommitItems (RequestId, SopInstanceUid);
    CREATE INDEX IX_HospitalRadCommitItems_ImageId ON dbo.HospitalRadCommitItems (ImageId);
END

-- read back: the hash column and its trusted check; both tables, their unique keys, trusted checks and keys
IF NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalRadImages') AND c.name = 'Sha256' AND t.name = 'char' AND c.max_length = 64 AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalRadImages_Sha256' AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalRadCommitRequests') AND name = 'UX_HospitalRadCommitRequests_Company_Ae_Tx' AND is_unique = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalRadCommitRequests_State' AND is_not_trusted = 0 AND is_disabled = 0
                  AND definition LIKE '%''Queued''%' AND definition LIKE '%''Sent''%' AND definition LIKE '%''Unreachable''%' AND definition LIKE '%''Refused''%')
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalRadCommitRequests_Counts' AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalRadCommitRequests_Order' AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalRadCommitItems') AND name = 'UX_HospitalRadCommitItems_Request_Sop' AND is_unique = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalRadCommitItems_Result' AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalRadCommitItems_Request' AND is_not_trusted = 0 AND is_disabled = 0 AND delete_referential_action = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalRadCommitItems_Image' AND is_not_trusted = 0 AND is_disabled = 0 AND delete_referential_action = 2)
    THROW 53602, 'hospital_rad_commit.sql did not read back as written.', 1;

COMMIT TRANSACTION;
