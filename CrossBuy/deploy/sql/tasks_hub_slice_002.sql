-- =============================================================================================
-- TASKS HUB, slice 002: handover of a long-running task.
-- Additive and idempotent. Nothing is altered or dropped. SQL BEFORE CODE.
-- Design: docs/CrossBuy_Tasks_Hub_Design.md, section 4b (owner request, 2026-12-09).
--
-- WHY A TABLE AND NOT ONLY EVENTS
--   A handover has a WAITING state: it is requested, and the task stays with its holder until
--   the receiver accepts. Something must hold "pending" so the receiver can see it and answer it,
--   and so a second request can be refused while one is open. Events record what HAPPENED
--   (Task.HandoverRequested / Accepted / Declined / Withdrawn); this row holds what is still OPEN
--   and the note the receiver must read. The note lives here, not in an event payload, because
--   the receiver reads it on the task and it may be long.
--
-- ONE OPEN HANDOVER PER TASK is enforced by the database (a filtered unique index), not only by
-- the service: two people pressing "hand over" at the same moment cannot both succeed.
--
-- AUDIT COLUMNS, A DECISION: no CreatedBy/UpdatedBy/DeletedAt. This is an append-only decision record:
-- RequestedAt + RequestedByEmployeeId and DecidedAt + DecidedByEmployeeId ARE its audit trail, a row is
-- never edited after its decision and never deleted, and every step is also a BusinessEvent.
--
-- CompanyId NOT NULL, no company default anywhere.
-- Run with sqlcmd -I (QUOTED_IDENTIFIER ON): the filtered index needs it.
-- =============================================================================================

IF OBJECT_ID(N'dbo.TaskHandovers', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.TaskHandovers (
        ID                    INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_TaskHandovers PRIMARY KEY,
        CompanyId             INT            NOT NULL,
        TaskId                INT            NOT NULL CONSTRAINT FK_TaskHandovers_Task REFERENCES dbo.TaskItems (ID),
        FromEmployeeId        INT            NOT NULL,   -- the holder at the time of the request
        ToEmployeeId          INT            NOT NULL,   -- the proposed receiver
        RequestedByEmployeeId INT            NOT NULL,   -- the holder, the team lead or the holder's manager
        Note                  NVARCHAR(2000) NOT NULL,   -- what is done, what remains, where things are
        RemainingMinutes      INT            NULL,       -- the sender's estimate; null = not stated
        Status                NVARCHAR(16)   NOT NULL CONSTRAINT DF_TaskHandovers_Status DEFAULT (N'Pending'),
        RequestedAt           DATETIME2      NOT NULL,
        DecidedAt             DATETIME2      NULL,
        DecidedByEmployeeId   INT            NULL,
        DecisionReason        NVARCHAR(500)  NULL,       -- required by the service when Declined
        CONSTRAINT CK_TaskHandovers_Status CHECK (Status IN (N'Pending', N'Accepted', N'Declined', N'Withdrawn')),
        CONSTRAINT CK_TaskHandovers_NotSelf CHECK (FromEmployeeId <> ToEmployeeId),
        CONSTRAINT CK_TaskHandovers_Remaining CHECK (RemainingMinutes IS NULL OR RemainingMinutes >= 0)
    );
END
GO
-- A decline always carries its reason, in the database too (the service already requires it).
-- Added separately so it also reaches a table created by an earlier run of this slice.
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_TaskHandovers_DeclineReason' AND parent_object_id = OBJECT_ID(N'dbo.TaskHandovers'))
    ALTER TABLE dbo.TaskHandovers WITH CHECK ADD CONSTRAINT CK_TaskHandovers_DeclineReason
        CHECK (Status <> N'Declined' OR (DecisionReason IS NOT NULL AND LEN(DecisionReason) > 0));
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_TaskHandovers_OnePending' AND object_id = OBJECT_ID(N'dbo.TaskHandovers'))
    CREATE UNIQUE INDEX UX_TaskHandovers_OnePending ON dbo.TaskHandovers (TaskId) WHERE Status = N'Pending';
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_TaskHandovers_Company_To' AND object_id = OBJECT_ID(N'dbo.TaskHandovers'))
    CREATE INDEX IX_TaskHandovers_Company_To ON dbo.TaskHandovers (CompanyId, ToEmployeeId, Status);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_TaskHandovers_Task' AND object_id = OBJECT_ID(N'dbo.TaskHandovers'))
    CREATE INDEX IX_TaskHandovers_Task ON dbo.TaskHandovers (TaskId, RequestedAt);
GO
