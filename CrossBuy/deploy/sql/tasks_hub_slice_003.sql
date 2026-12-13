-- =============================================================================================
-- TASKS HUB, slice 003: recurring tasks, sub-tasks, and followers.
-- Additive and idempotent. Nothing is dropped; one existing table gains one NULLable column. SQL BEFORE CODE.
-- Design: docs/CrossBuy_Tasks_Hub_Design.md section 10 (market comparison, owner 2026-12-12: «رتب ونفذ»).
--
-- 1. dbo.TaskRecurrences: a task that repeats on a calendar («جرد الثلاجة كل أحد»). One row is the
--    DEFINITION; each occurrence is an ordinary TaskItem raised by the task generator. Its source link is
--    (EntityType 'TaskRecurrence', EntityId = this ID), and its dedup key in TaskAutoLogs is
--    TaskProjection:Recurring:{id}:{yyyyMMdd}:. So one day can never raise the same occurrence twice, and
--    no column on TaskItems is needed. A missed day (server down) is NOT back-filled: history is never faked.
-- 2. dbo.TaskItems.ParentTaskId: a sub-task points at its parent in the same company. NULL = a top-level task.
--    A checklist line stays what it is: a line with no assignee. A sub-task is a real task.
-- 3. dbo.EntityFollowers: a person follows a record and hears about it without owning it. It is PLATFORM data
--    (EntityType + EntityId, the same polymorphic pair as TagAssignments), so CRM and the other modules
--    reuse it, as EntityRegistry.SupportsFollowers already anticipates. Tasks is its first caller.
--
-- CompanyId NOT NULL everywhere, no company default anywhere.
-- Run with sqlcmd -I (QUOTED_IDENTIFIER ON): the filtered index needs it.
-- =============================================================================================

IF OBJECT_ID(N'dbo.TaskRecurrences', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.TaskRecurrences (
        ID                  INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_TaskRecurrences PRIMARY KEY,
        CompanyId           INT            NOT NULL,
        Title               NVARCHAR(300)  NOT NULL,   -- Arabic (required, house rule for a named row)
        TitleEn             NVARCHAR(300)  NULL,       -- English twin; falls back to Title
        Description         NVARCHAR(2000) NULL,
        Priority            NVARCHAR(16)   NOT NULL CONSTRAINT DF_TaskRecurrences_Priority DEFAULT (N'Normal'),
        AssigneeEmployeeId  INT            NULL,       -- NULL = the type's team queue, or unassigned
        TaskTypeCode        NVARCHAR(80)   NULL,       -- lets a team take the occurrences over (Tasks → Teams)
        Frequency           NVARCHAR(10)   NOT NULL,   -- Daily | Weekly | Monthly
        IntervalCount       INT            NOT NULL CONSTRAINT DF_TaskRecurrences_Interval DEFAULT (1),   -- every N days/weeks/months
        WeekDays            NVARCHAR(20)   NULL,       -- Weekly: comma list of 0..6 (0 = Sunday); NULL = the start date's weekday
        MonthDay            INT            NULL,       -- Monthly: 1..31, clamped to the month's last day; NULL = the start date's day
        DueAfterDays        INT            NOT NULL CONSTRAINT DF_TaskRecurrences_DueAfter DEFAULT (0),   -- the occurrence is due this many days after it is raised
        StartDate           DATE           NOT NULL,
        EndDate             DATE           NULL,
        IsActive            BIT            NOT NULL CONSTRAINT DF_TaskRecurrences_IsActive DEFAULT (1),
        LastRunDate         DATE           NULL,       -- the last day an occurrence was raised (display only; the ledger dedups)
        CreatedAt           DATETIME2      NOT NULL,
        CreatedByEmployeeId INT            NULL,
        UpdatedAt           DATETIME2      NULL,
        UpdatedByEmployeeId INT            NULL,
        CONSTRAINT CK_TaskRecurrences_Frequency CHECK (Frequency IN (N'Daily', N'Weekly', N'Monthly')),
        CONSTRAINT CK_TaskRecurrences_Interval CHECK (IntervalCount BETWEEN 1 AND 12),
        CONSTRAINT CK_TaskRecurrences_MonthDay CHECK (MonthDay IS NULL OR MonthDay BETWEEN 1 AND 31),
        CONSTRAINT CK_TaskRecurrences_DueAfter CHECK (DueAfterDays BETWEEN 0 AND 60),
        CONSTRAINT CK_TaskRecurrences_Window CHECK (EndDate IS NULL OR EndDate >= StartDate)
    );
END
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_TaskRecurrences_Company_Active' AND object_id = OBJECT_ID(N'dbo.TaskRecurrences'))
    CREATE INDEX IX_TaskRecurrences_Company_Active ON dbo.TaskRecurrences (CompanyId, IsActive);
GO

IF COL_LENGTH(N'dbo.TaskItems', N'ParentTaskId') IS NULL
    ALTER TABLE dbo.TaskItems ADD ParentTaskId INT NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_TaskItems_Parent' AND parent_object_id = OBJECT_ID(N'dbo.TaskItems'))
    ALTER TABLE dbo.TaskItems WITH CHECK ADD CONSTRAINT FK_TaskItems_Parent FOREIGN KEY (ParentTaskId) REFERENCES dbo.TaskItems (ID);
GO
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_TaskItems_ParentNotSelf' AND parent_object_id = OBJECT_ID(N'dbo.TaskItems'))
    ALTER TABLE dbo.TaskItems WITH CHECK ADD CONSTRAINT CK_TaskItems_ParentNotSelf CHECK (ParentTaskId IS NULL OR ParentTaskId <> ID);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_TaskItems_Parent' AND object_id = OBJECT_ID(N'dbo.TaskItems'))
    CREATE INDEX IX_TaskItems_Parent ON dbo.TaskItems (CompanyId, ParentTaskId) WHERE ParentTaskId IS NOT NULL;
GO

IF OBJECT_ID(N'dbo.EntityFollowers', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.EntityFollowers (
        ID                  BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_EntityFollowers PRIMARY KEY,
        CompanyId           INT           NOT NULL,
        EntityType          NVARCHAR(64)  NOT NULL,   -- a registered EntityRegistry code, never free text
        EntityId            INT           NOT NULL,
        EmployeeId          INT           NOT NULL,
        CreatedAt           DATETIME2     NOT NULL,
        CreatedByEmployeeId INT           NULL         -- who added the follower (the person themself, or a colleague)
    );
END
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_EntityFollowers_One' AND object_id = OBJECT_ID(N'dbo.EntityFollowers'))
    CREATE UNIQUE INDEX UX_EntityFollowers_One ON dbo.EntityFollowers (CompanyId, EntityType, EntityId, EmployeeId);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_EntityFollowers_Employee' AND object_id = OBJECT_ID(N'dbo.EntityFollowers'))
    CREATE INDEX IX_EntityFollowers_Employee ON dbo.EntityFollowers (CompanyId, EmployeeId, EntityType);
GO
