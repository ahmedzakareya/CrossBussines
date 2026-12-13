-- =============================================================================================
-- TASKS HUB, slice 007: SAVED VIEWS on the task list (owner 2026-12-13 «موافق» to the market-gap order 4 → 3 → 2 → 1;
-- item 4 = bulk actions + saved filters/views). Bulk actions need NO schema; this slice is the saved views only.
-- Purely additive and idempotent: one new table, one filtered unique index. Nothing is dropped or re-created.
-- SQL BEFORE CODE. Design: docs/CrossBuy_Tasks_Hub_Design.md §10.13.
--
-- dbo.TaskSavedViews: one employee's named filter set on /Tasks/Index (Scope mine) or /Tasks/All (Scope all).
-- It stores the list's own parameters only (tab, search, assignee, status, priority, sort); the list's
-- authorisation still decides which rows appear. Personal: read and written only for (CompanyId, EmployeeId).
-- Removal is soft (DeletedAt). At most one IsDefault per (company, employee, scope) — enforced by the service.
--
-- CompanyId NOT NULL; no company default anywhere; no data written.
-- =============================================================================================

IF OBJECT_ID(N'dbo.TaskSavedViews', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.TaskSavedViews (
        ID          INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_TaskSavedViews PRIMARY KEY,
        CompanyId   INT            NOT NULL,
        EmployeeId  INT            NOT NULL,
        [Name]      NVARCHAR(60)   NOT NULL,
        [Scope]     NVARCHAR(10)   NOT NULL CONSTRAINT CK_TaskSavedViews_Scope CHECK ([Scope] IN (N'mine', N'all')),
        ViewKey     NVARCHAR(20)   NULL,
        Q           NVARCHAR(200)  NULL,
        AssigneeId  INT            NULL,
        [Status]    NVARCHAR(20)   NULL,
        [Priority]  NVARCHAR(20)   NULL,
        Sort        NVARCHAR(30)   NULL,
        IsDefault   BIT            NOT NULL CONSTRAINT DF_TaskSavedViews_IsDefault DEFAULT (0),
        CreatedAt   DATETIME2      NOT NULL,
        DeletedAt   DATETIME2      NULL
    );
END
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_TaskSavedViews_Name' AND object_id = OBJECT_ID(N'dbo.TaskSavedViews'))
    CREATE UNIQUE INDEX UX_TaskSavedViews_Name ON dbo.TaskSavedViews (CompanyId, EmployeeId, [Scope], [Name]) WHERE DeletedAt IS NULL;
GO
