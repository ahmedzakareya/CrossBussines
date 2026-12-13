/* ================================================================================================
   CLIENT PORTAL — the three tables the external portal reads and writes.

   WHY THIS FILE EXISTS. The portal's code (BL/Portal, ClientPortalController) maps PortalUsers,
   PortalContactRequests and ClientDocumentPublications, but no script in deploy/sql created them:
   they existed only on the dev database, built by EF. On CrossBuyDB2 every portal request therefore
   failed on its first read (Msg 208), and so did the CRM screen that links a contact to the portal.
   Found 2026-12-12 while building the portal assistant (plan item 4).

   SHAPE. Taken from the EF model in Models/Context/Portal (lengths, filtered unique indexes, names)
   and checked against CrossBuyDev, where EF had already built the first two. portal_user_photo.sql
   adds PhotoPath to an existing table; here the column is created with the table, and that script
   stays harmless to run after this one.

   ADDITIVE AND IDEMPOTENT. Every object is created only when absent; nothing is dropped and no row
   is written. Run with sqlcmd -I (QUOTED_IDENTIFIER ON) so the filtered indexes build.
   ================================================================================================ */
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
GO
-- ^ A batch of its own: QUOTED_IDENTIFIER is read when a batch is PARSED, so the filtered indexes below
--   build even from a tool that does not set it on the connection (SSMS, a deploy runner) — not only
--   under sqlcmd -I. (Raised by the TARGET tab's review, 2026-12-13.)

IF OBJECT_ID(N'dbo.PortalUsers', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.PortalUsers (
        Id                  INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_PortalUsers PRIMARY KEY,
        CompanyID           INT            NOT NULL,
        CustomerId          INT            NOT NULL,
        UserId              NVARCHAR(450)  NULL,
        ContactName         NVARCHAR(200)  NOT NULL,
        Email               NVARCHAR(200)  NULL,
        Phone               NVARCHAR(64)   NULL,
        Capabilities        NVARCHAR(400)  NULL,
        IsActive            BIT            NOT NULL CONSTRAINT DF_PortalUsers_IsActive DEFAULT (1),
        CreatedAt           DATETIME2      NOT NULL CONSTRAINT DF_PortalUsers_CreatedAt DEFAULT (SYSUTCDATETIME()),
        CreatedByEmployeeId INT            NULL,
        LastSeenAt          DATETIME2      NULL,
        PhotoPath           NVARCHAR(400)  NULL
    );
END;

IF COL_LENGTH(N'dbo.PortalUsers', N'PhotoPath') IS NULL
    ALTER TABLE dbo.PortalUsers ADD PhotoPath NVARCHAR(400) NULL;

-- ONE SIGN-IN, ONE PORTAL IDENTITY, database-wide — unique on UserId alone, no CompanyID, as the EF model
-- states. PortalContextAccessor resolves the caller by UserId and must find exactly one row: a login that
-- named two customers (or two companies) would make "whose portal is this?" ambiguous. A person who deals
-- with two companies gets two logins. Deliberate, not an omission.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_PortalUsers_UserId' AND object_id = OBJECT_ID(N'dbo.PortalUsers'))
    CREATE UNIQUE INDEX UX_PortalUsers_UserId ON dbo.PortalUsers (UserId) WHERE [UserId] IS NOT NULL;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_PortalUsers_Company_Customer' AND object_id = OBJECT_ID(N'dbo.PortalUsers'))
    CREATE INDEX IX_PortalUsers_Company_Customer ON dbo.PortalUsers (CompanyID, CustomerId) INCLUDE (IsActive);

IF OBJECT_ID(N'dbo.PortalContactRequests', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.PortalContactRequests (
        Id                  INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_PortalContactRequests PRIMARY KEY,
        CompanyID           INT            NOT NULL,
        CustomerId          INT            NOT NULL,
        PortalUserId        INT            NOT NULL,
        QuotationId         INT            NULL,
        RequestedAt         DATETIME2      NOT NULL CONSTRAINT DF_PortalContactRequests_RequestedAt DEFAULT (SYSUTCDATETIME()),
        Message             NVARCHAR(1000) NULL,
        Status              NVARCHAR(32)   NOT NULL CONSTRAINT DF_PortalContactRequests_Status DEFAULT (N'REQUESTED'),
        HandledAt           DATETIME2      NULL,
        HandledByEmployeeId INT            NULL
    );
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_PortalContactRequests_Company_Status' AND object_id = OBJECT_ID(N'dbo.PortalContactRequests'))
    CREATE INDEX IX_PortalContactRequests_Company_Status ON dbo.PortalContactRequests (CompanyID, Status, RequestedAt)
        INCLUDE (CustomerId, QuotationId, PortalUserId);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_PortalContactRequests_Company_Customer_Quotation' AND object_id = OBJECT_ID(N'dbo.PortalContactRequests'))
    CREATE INDEX IX_PortalContactRequests_Company_Customer_Quotation ON dbo.PortalContactRequests (CompanyID, CustomerId, QuotationId)
        INCLUDE (Status);

IF OBJECT_ID(N'dbo.ClientDocumentPublications', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ClientDocumentPublications (
        Id                    BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ClientDocumentPublications PRIMARY KEY,
        CompanyID             INT           NOT NULL,
        CustomerId            INT           NOT NULL,
        PlatformDocumentId    BIGINT        NOT NULL,
        PublishedByEmployeeId INT           NOT NULL,
        PublishedAt           DATETIME2     NOT NULL,
        RevokedAt             DATETIME2     NULL,
        RevokedByEmployeeId   INT           NULL,
        Note                  NVARCHAR(400) NULL,
        -- RESTRICT, never cascade: withdrawing a grant never removes the document, and deleting a
        -- document under a live grant fails loudly (ClientDocumentPublicationModel).
        CONSTRAINT FK_ClientDocumentPublications_PlatformDocuments_PlatformDocumentId
            FOREIGN KEY (PlatformDocumentId) REFERENCES dbo.PlatformDocuments (Id)
    );
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_ClientDocumentPublications_Live' AND object_id = OBJECT_ID(N'dbo.ClientDocumentPublications'))
    CREATE UNIQUE INDEX UX_ClientDocumentPublications_Live ON dbo.ClientDocumentPublications (PlatformDocumentId, CustomerId)
        WHERE [RevokedAt] IS NULL;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ClientDocumentPublications_Customer' AND object_id = OBJECT_ID(N'dbo.ClientDocumentPublications'))
    CREATE INDEX IX_ClientDocumentPublications_Customer ON dbo.ClientDocumentPublications (CompanyID, CustomerId, PublishedAt)
        WHERE [RevokedAt] IS NULL;
