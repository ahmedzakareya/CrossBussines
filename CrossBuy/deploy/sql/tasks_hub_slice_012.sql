-- =============================================================================================
-- TASKS HUB, slice 012: OFFLINE SYNC RECEIPTS for the mobile app (owner 2026-12-14: «yes» to the prototype pages
-- tasks-offline · task-offline · tasks-sync). Purely additive and idempotent: one new table, one default, one
-- CHECK, one unique index. Nothing is dropped or re-created. SQL BEFORE CODE. Design: docs/CrossBuy_Tasks_Hub_Design.md §10.21.
--
-- dbo.TaskSyncReceipts: one row per action the phone queued while it had no connection (mark done, comment,
-- timer, sub-task, a task for oneself). The phone gives every action its own id (ClientActionId); the row is
-- written BEFORE the action runs, and the unique index refuses a second row for the same id. So an action that
-- is sent twice — the connection dropped after the server did the work but before the phone heard the answer —
-- is done ONCE. Outcome: Pending (running now) | Done | Failed.
-- ResultId is what the action made, when it made something (a comment, a sub-task, a task, a time entry).
--
-- ONE TRANSACTION, SELF-VERIFYING (TARGET review, 2026-12-14). The unique index IS the exactly-once guarantee, so
-- the table never exists without it: table, default, CHECK and index are created in one XACT_ABORT transaction,
-- and the script then reads its own objects back and THROWS if any is missing, not unique, untrusted or disabled.
-- A run on a database where the first version of this slice left the table without its default adds the default.
--
-- NO FOREIGN KEYS, BY DESIGN. A receipt is an append-only log of what a phone sent, kept so a resend is answered
-- from it. It must outlive what it names: TaskService.DeleteAsync removes task rows, and an FK to TaskItems would
-- either block that delete or (CASCADE) erase the record that stops a late resend from running a second time.
-- TaskId is therefore nullable and unconstrained (create actions name no task). CompanyId and EmployeeId come
-- from the signed-in BusinessContext, never from the request, and every read is (CompanyId, EmployeeId)-scoped.
--
-- CompanyId NOT NULL; no company default anywhere; no data written.
-- =============================================================================================
SET XACT_ABORT ON;
SET NOCOUNT ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.TaskSyncReceipts', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.TaskSyncReceipts (
        [ID]             INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_TaskSyncReceipts PRIMARY KEY,
        [CompanyId]      INT               NOT NULL,
        [EmployeeId]     INT               NOT NULL,
        [ClientActionId] UNIQUEIDENTIFIER  NOT NULL,
        [Kind]           NVARCHAR(20)      NOT NULL,
        [TaskId]         INT               NULL,
        [Outcome]        NVARCHAR(10)      NOT NULL CONSTRAINT CK_TaskSyncReceipts_Outcome CHECK ([Outcome] IN (N'Pending', N'Done', N'Failed')),
        [ResultId]       BIGINT            NULL,
        [DeviceAt]       DATETIME2         NULL,
        [CreatedAt]      DATETIME2         NOT NULL CONSTRAINT DF_TaskSyncReceipts_CreatedAt DEFAULT (SYSUTCDATETIME())
    );
END;

IF NOT EXISTS (SELECT 1 FROM sys.default_constraints WHERE name = N'DF_TaskSyncReceipts_CreatedAt' AND parent_object_id = OBJECT_ID(N'dbo.TaskSyncReceipts'))
    ALTER TABLE dbo.TaskSyncReceipts ADD CONSTRAINT DF_TaskSyncReceipts_CreatedAt DEFAULT (SYSUTCDATETIME()) FOR [CreatedAt];

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_TaskSyncReceipts_Action' AND object_id = OBJECT_ID(N'dbo.TaskSyncReceipts'))
    EXEC (N'CREATE UNIQUE INDEX UX_TaskSyncReceipts_Action ON dbo.TaskSyncReceipts ([CompanyId], [EmployeeId], [ClientActionId]);');

-- Read back: every object exactly as the code relies on it, or nothing is committed.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_TaskSyncReceipts_Action' AND object_id = OBJECT_ID(N'dbo.TaskSyncReceipts')
               AND is_unique = 1 AND is_disabled = 0 AND has_filter = 0)
    THROW 51012, N'tasks_hub_slice_012: UX_TaskSyncReceipts_Action is missing, not unique, filtered or disabled. Nothing was committed.', 1;
IF (SELECT COUNT(*) FROM sys.index_columns ic JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
    JOIN sys.indexes i ON i.object_id = ic.object_id AND i.index_id = ic.index_id
    WHERE i.name = N'UX_TaskSyncReceipts_Action' AND i.object_id = OBJECT_ID(N'dbo.TaskSyncReceipts')
      AND c.name IN (N'CompanyId', N'EmployeeId', N'ClientActionId') AND ic.is_included_column = 0) <> 3
    THROW 51012, N'tasks_hub_slice_012: UX_TaskSyncReceipts_Action does not cover (CompanyId, EmployeeId, ClientActionId). Nothing was committed.', 1;
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_TaskSyncReceipts_Outcome' AND parent_object_id = OBJECT_ID(N'dbo.TaskSyncReceipts')
               AND is_not_trusted = 0 AND is_disabled = 0)
    THROW 51012, N'tasks_hub_slice_012: CK_TaskSyncReceipts_Outcome is missing, untrusted or disabled. Nothing was committed.', 1;
IF NOT EXISTS (SELECT 1 FROM sys.default_constraints WHERE name = N'DF_TaskSyncReceipts_CreatedAt' AND parent_object_id = OBJECT_ID(N'dbo.TaskSyncReceipts'))
    THROW 51012, N'tasks_hub_slice_012: DF_TaskSyncReceipts_CreatedAt is missing. Nothing was committed.', 1;
IF (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.TaskSyncReceipts')
    AND name IN (N'ID', N'CompanyId', N'EmployeeId', N'ClientActionId', N'Kind', N'TaskId', N'Outcome', N'ResultId', N'DeviceAt', N'CreatedAt')) <> 10
    THROW 51012, N'tasks_hub_slice_012: dbo.TaskSyncReceipts does not have its 10 columns. Nothing was committed.', 1;

COMMIT TRANSACTION;
PRINT N'tasks_hub_slice_012: TaskSyncReceipts verified (unique index, trusted CHECK, CreatedAt default, 10 columns).';
