-- =============================================================================================
-- TASKS HUB, slice 009: REQUEST FORMS (owner 2026-12-13 «موافق», item 2 of the market-gap order 4 → 3 → 2 → 1).
-- Purely additive and idempotent. SQL BEFORE CODE. Design: docs/CrossBuy_Tasks_Hub_Design.md §10.15.
--
-- 1. dbo.TaskTypes gains four columns that say whether a person may ASK for this kind of work:
--    IsRequestable (any employee who uses Tasks), IsPortalRequestable (a customer through the client portal too),
--    and the hint line shown under the type on the form (RequestHintAr / RequestHintEn). Both flags default to 0:
--    after this slice no type is requestable until a manager opens it, so nothing changes on its own.
-- 2. dbo.TaskRequests: one row per request made through the form. It is the SOURCE of the task it raised
--    (TaskItems.EntityType = 'TaskRequest', EntityId = TaskRequests.ID), and it keeps who asked and through which
--    channel. A customer reads the progress of their request through this row, never the task itself.
--    CK_TaskRequests_Who: an internal request names its employee; a portal request names its customer AND login.
--
-- FAILURE MODE, stated plainly: there is no transaction around the batches. If a later batch fails, the earlier
-- ones stay applied; every batch is guarded, so re-running the whole file completes it.
-- Filtered indexes need QUOTED_IDENTIFIER ON: it is set at the top of each such batch, not left to the caller.
-- CompanyId NOT NULL; no company default anywhere; no data written.
-- =============================================================================================

IF COL_LENGTH(N'dbo.TaskTypes', N'IsRequestable') IS NULL
    ALTER TABLE dbo.TaskTypes ADD IsRequestable BIT NOT NULL CONSTRAINT DF_TaskTypes_IsRequestable DEFAULT (0);
GO
IF COL_LENGTH(N'dbo.TaskTypes', N'IsPortalRequestable') IS NULL
    ALTER TABLE dbo.TaskTypes ADD IsPortalRequestable BIT NOT NULL CONSTRAINT DF_TaskTypes_IsPortalRequestable DEFAULT (0);
GO
IF COL_LENGTH(N'dbo.TaskTypes', N'RequestHintAr') IS NULL
    ALTER TABLE dbo.TaskTypes ADD RequestHintAr NVARCHAR(400) NULL;
GO
IF COL_LENGTH(N'dbo.TaskTypes', N'RequestHintEn') IS NULL
    ALTER TABLE dbo.TaskTypes ADD RequestHintEn NVARCHAR(400) NULL;
GO

IF OBJECT_ID(N'dbo.TaskRequests', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.TaskRequests (
        ID                  INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_TaskRequests PRIMARY KEY,
        CompanyId           INT             NOT NULL,
        TaskTypeCode        NVARCHAR(80)    NOT NULL,
        Channel             NVARCHAR(16)    NOT NULL,
        Subject             NVARCHAR(200)   NOT NULL,
        Details             NVARCHAR(4000)  NULL,
        RequesterEmployeeId INT             NULL,
        CustomerId          INT             NULL,
        PortalUserId        INT             NULL,
        TaskId              INT             NULL,
        CreatedAt           DATETIME2       NOT NULL CONSTRAINT DF_TaskRequests_CreatedAt DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT CK_TaskRequests_Channel CHECK (Channel IN (N'Internal', N'Portal')),
        CONSTRAINT CK_TaskRequests_Who CHECK (
            (Channel = N'Internal' AND RequesterEmployeeId IS NOT NULL)
            OR (Channel = N'Portal' AND CustomerId IS NOT NULL AND PortalUserId IS NOT NULL))
    );
END
GO

SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_TaskRequests_Requester' AND object_id = OBJECT_ID(N'dbo.TaskRequests'))
    CREATE INDEX IX_TaskRequests_Requester ON dbo.TaskRequests (CompanyId, RequesterEmployeeId, ID DESC) WHERE RequesterEmployeeId IS NOT NULL;
GO
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_TaskRequests_Customer' AND object_id = OBJECT_ID(N'dbo.TaskRequests'))
    CREATE INDEX IX_TaskRequests_Customer ON dbo.TaskRequests (CompanyId, CustomerId, ID DESC) WHERE CustomerId IS NOT NULL;
GO
