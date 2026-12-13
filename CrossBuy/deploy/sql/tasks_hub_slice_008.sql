-- =============================================================================================
-- TASKS HUB, slice 008: WORKING HOURS, WEEKENDS AND HOLIDAYS in task deadlines and escalation (owner 2026-12-13
-- «موافق», item 3 of the market-gap order 4 → 3 → 2 → 1), plus two guards TARGET asked for on slice 007.
-- Purely additive and idempotent. SQL BEFORE CODE. Design: docs/CrossBuy_Tasks_Hub_Design.md §10.14.
--
-- 1. dbo.TaskWorkCalendarSettings: one row per company — IsEnabled, the working day's start and end (local wall
--    clock, same day: DayEnd > DayStart) and the time zone they are read in. The weekly rest days are NOT stored
--    here (they are the HR rule pack's HrRules.Weekend) and neither are holidays (dbo.OfficialHolidays): read,
--    never copied. No row = disabled = plain calendar time, exactly the behaviour before this slice.
-- 2. TaskSavedViews (slice 007), per TARGET's review:
--    UX_TaskSavedViews_OneDefault — at most one default view per (company, employee, list), now a DATABASE rule
--    (two concurrent "make default" requests can no longer both win); and a SYSUTCDATETIME() default on CreatedAt.
--
-- FAILURE MODE, stated plainly: there is no transaction around the batches. If a later batch fails, the earlier
-- ones stay applied; every batch is guarded, so re-running the whole file completes it.
-- Filtered indexes need QUOTED_IDENTIFIER ON: it is set at the top of each such batch, not left to the caller.
-- CompanyId NOT NULL; no company default anywhere; no data written.
-- =============================================================================================

IF OBJECT_ID(N'dbo.TaskWorkCalendarSettings', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.TaskWorkCalendarSettings (
        ID                  INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_TaskWorkCalendarSettings PRIMARY KEY,
        CompanyId           INT            NOT NULL,
        IsEnabled           BIT            NOT NULL CONSTRAINT DF_TaskWorkCalendarSettings_IsEnabled DEFAULT (0),
        DayStart            TIME(0)        NOT NULL CONSTRAINT DF_TaskWorkCalendarSettings_DayStart DEFAULT ('08:00'),
        DayEnd              TIME(0)        NOT NULL CONSTRAINT DF_TaskWorkCalendarSettings_DayEnd DEFAULT ('16:00'),
        TimeZoneId          NVARCHAR(64)   NOT NULL CONSTRAINT DF_TaskWorkCalendarSettings_Zone DEFAULT (N'Arab Standard Time'),
        UpdatedByEmployeeId INT            NULL,
        UpdatedAt           DATETIME2      NULL,
        CreatedAt           DATETIME2      NOT NULL CONSTRAINT DF_TaskWorkCalendarSettings_CreatedAt DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT CK_TaskWorkCalendarSettings_Day CHECK (DayEnd > DayStart)
    );
END
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_TaskWorkCalendarSettings_Company' AND object_id = OBJECT_ID(N'dbo.TaskWorkCalendarSettings'))
    CREATE UNIQUE INDEX UX_TaskWorkCalendarSettings_Company ON dbo.TaskWorkCalendarSettings (CompanyId);
GO

SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
IF OBJECT_ID(N'dbo.TaskSavedViews', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_TaskSavedViews_OneDefault' AND object_id = OBJECT_ID(N'dbo.TaskSavedViews'))
    CREATE UNIQUE INDEX UX_TaskSavedViews_OneDefault ON dbo.TaskSavedViews (CompanyId, EmployeeId, [Scope]) WHERE IsDefault = 1 AND DeletedAt IS NULL;
GO
IF OBJECT_ID(N'dbo.TaskSavedViews', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.default_constraints WHERE name = N'DF_TaskSavedViews_CreatedAt' AND parent_object_id = OBJECT_ID(N'dbo.TaskSavedViews'))
    ALTER TABLE dbo.TaskSavedViews ADD CONSTRAINT DF_TaskSavedViews_CreatedAt DEFAULT (SYSUTCDATETIME()) FOR CreatedAt;
GO
