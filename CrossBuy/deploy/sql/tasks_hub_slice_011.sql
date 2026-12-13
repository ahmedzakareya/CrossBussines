-- tasks_hub_slice_011.sql  (Tasks Hub §10.17 — no-code automation rules, market gap #1)
-- «When this happens to a task, and it matches these conditions, do these actions.»
-- Two NEW tables; no existing table is touched.
--   TaskAutomationRules  one fixed-shape rule: trigger, up to 4 conditions, up to 5 actions.
--   TaskAutomationRuns   one row per rule meeting one event; UNIQUE (RuleId, EventUid) makes a
--                        redelivered event act once.
-- Idempotent: every object is guarded by name AND its parent table.
-- Apply BEFORE the code: the code maps both tables.

SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
GO

IF OBJECT_ID(N'dbo.TaskAutomationRules', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.TaskAutomationRules (
        ID                    INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_TaskAutomationRules PRIMARY KEY,
        CompanyId             INT            NOT NULL,
        NameAr                NVARCHAR(150)  NOT NULL,
        NameEn                NVARCHAR(150)  NULL,
        IsActive              BIT            NOT NULL CONSTRAINT DF_TaskAutomationRules_IsActive DEFAULT (0),
        TriggerEvent          NVARCHAR(24)   NOT NULL,
        CondTaskTypeCode      NVARCHAR(80)   NULL,
        CondPriority          NVARCHAR(16)   NULL,
        CondTeamId            INT            NULL,
        CondStatus            NVARCHAR(16)   NULL,
        ActStatus             NVARCHAR(16)   NULL,
        ActPriority           NVARCHAR(16)   NULL,
        ActAssigneeEmployeeId INT            NULL,
        ActDueWorkingDays     INT            NULL,
        ActNotifyEmployeeId   INT            NULL,
        CreatedByEmployeeId   INT            NOT NULL,
        CreatedAt             DATETIME2      NOT NULL CONSTRAINT DF_TaskAutomationRules_CreatedAt DEFAULT (SYSUTCDATETIME()),
        UpdatedByEmployeeId   INT            NULL,
        UpdatedAt             DATETIME2      NULL,
        DeletedAt             DATETIME2      NULL,
        CONSTRAINT CK_TaskAutomationRules_Trigger CHECK (TriggerEvent IN (N'Created', N'StatusChanged', N'Completed', N'BecameOverdue', N'Assigned')),
        CONSTRAINT CK_TaskAutomationRules_CondPriority CHECK (CondPriority IS NULL OR CondPriority IN (N'Low', N'Normal', N'High', N'Urgent')),
        CONSTRAINT CK_TaskAutomationRules_CondStatus CHECK (CondStatus IS NULL OR (TriggerEvent = N'StatusChanged' AND CondStatus IN (N'New', N'InProgress', N'Done'))),
        CONSTRAINT CK_TaskAutomationRules_ActStatus CHECK (ActStatus IS NULL OR ActStatus IN (N'New', N'InProgress', N'Done')),
        CONSTRAINT CK_TaskAutomationRules_ActPriority CHECK (ActPriority IS NULL OR ActPriority IN (N'Low', N'Normal', N'High', N'Urgent')),
        CONSTRAINT CK_TaskAutomationRules_ActDue CHECK (ActDueWorkingDays IS NULL OR ActDueWorkingDays BETWEEN 0 AND 365),
        CONSTRAINT CK_TaskAutomationRules_OneAction CHECK (
            ActStatus IS NOT NULL OR ActPriority IS NOT NULL OR ActAssigneeEmployeeId IS NOT NULL
            OR ActDueWorkingDays IS NOT NULL OR ActNotifyEmployeeId IS NOT NULL)
    );
END
GO

SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_TaskAutomationRules_Active' AND object_id = OBJECT_ID(N'dbo.TaskAutomationRules'))
    CREATE INDEX IX_TaskAutomationRules_Active ON dbo.TaskAutomationRules (CompanyId, TriggerEvent) WHERE IsActive = 1 AND DeletedAt IS NULL;
GO

IF OBJECT_ID(N'dbo.TaskAutomationRuns', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.TaskAutomationRuns (
        ID         INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_TaskAutomationRuns PRIMARY KEY,
        CompanyId  INT              NOT NULL,
        RuleId     INT              NOT NULL CONSTRAINT FK_TaskAutomationRuns_Rule REFERENCES dbo.TaskAutomationRules (ID),
        TaskId     INT              NOT NULL,
        EventUid   UNIQUEIDENTIFIER NOT NULL,
        EventType  NVARCHAR(80)     NOT NULL,
        Outcome    NVARCHAR(16)     NOT NULL,
        DetailAr   NVARCHAR(400)    NULL,
        DetailEn   NVARCHAR(400)    NULL,
        [At]       DATETIME2        NOT NULL CONSTRAINT DF_TaskAutomationRuns_At DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT CK_TaskAutomationRuns_Outcome CHECK (Outcome IN (N'Applied', N'Unchanged', N'Refused', N'LoopGuard'))
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_TaskAutomationRuns_Rule_Event' AND object_id = OBJECT_ID(N'dbo.TaskAutomationRuns'))
    CREATE UNIQUE INDEX UX_TaskAutomationRuns_Rule_Event ON dbo.TaskAutomationRuns (RuleId, EventUid);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_TaskAutomationRuns_Rule_Task' AND object_id = OBJECT_ID(N'dbo.TaskAutomationRuns'))
    CREATE INDEX IX_TaskAutomationRuns_Rule_Task ON dbo.TaskAutomationRuns (RuleId, TaskId, [At]) INCLUDE (Outcome);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_TaskAutomationRuns_Company' AND object_id = OBJECT_ID(N'dbo.TaskAutomationRuns'))
    CREATE INDEX IX_TaskAutomationRuns_Company ON dbo.TaskAutomationRuns (CompanyId, ID DESC);
GO
