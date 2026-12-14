-- =============================================================================================
-- TASKS HUB, slice 012: OFFLINE SYNC RECEIPTS for the mobile app (owner 2026-12-14: «yes» to the prototype pages
-- tasks-offline · task-offline · tasks-sync). Purely additive and idempotent: one new table, one unique index.
-- Nothing is dropped or re-created. SQL BEFORE CODE. Design: docs/CrossBuy_Tasks_Hub_Design.md §10.21.
--
-- dbo.TaskSyncReceipts: one row per action the phone queued while it had no connection (mark done, comment,
-- timer, sub-task, a task for oneself). The phone gives every action its own id (ClientActionId); the row is
-- written BEFORE the action runs, and the unique index refuses a second row for the same id. So an action that
-- is sent twice — the connection dropped after the server did the work but before the phone heard the answer —
-- is done ONCE. Outcome: Pending (running now) | Done | Failed.
-- ResultId is what the action made, when it made something (a comment, a sub-task, a task, a time entry).
--
-- CompanyId NOT NULL; no company default anywhere; no data written.
-- =============================================================================================

IF OBJECT_ID(N'dbo.TaskSyncReceipts', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.TaskSyncReceipts (
        ID              INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_TaskSyncReceipts PRIMARY KEY,
        CompanyId       INT               NOT NULL,
        EmployeeId      INT               NOT NULL,
        ClientActionId  UNIQUEIDENTIFIER  NOT NULL,
        Kind            NVARCHAR(20)      NOT NULL,
        TaskId          INT               NULL,
        Outcome         NVARCHAR(10)      NOT NULL CONSTRAINT CK_TaskSyncReceipts_Outcome CHECK (Outcome IN (N'Pending', N'Done', N'Failed')),
        ResultId        BIGINT            NULL,
        DeviceAt        DATETIME2         NULL,
        CreatedAt       DATETIME2         NOT NULL
    );
END
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_TaskSyncReceipts_Action' AND object_id = OBJECT_ID(N'dbo.TaskSyncReceipts'))
    CREATE UNIQUE INDEX UX_TaskSyncReceipts_Action ON dbo.TaskSyncReceipts (CompanyId, EmployeeId, ClientActionId);
GO
