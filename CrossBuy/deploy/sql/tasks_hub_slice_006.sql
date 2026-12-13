-- =============================================================================================
-- TASKS HUB, slice 006: the weak points found by the market review (owner 2026-12-13: «اشتغل علي نقاط الضعف»).
-- Purely additive and idempotent: nullable columns, one new table, CHECK constraints under NEW names.
-- Nothing is dropped or re-created (TARGET's caution after slice 004). SQL BEFORE CODE.
-- Design: docs/CrossBuy_Tasks_Hub_Design.md §10.12.
--
-- 1. A CAP ON EACH MEMBER'S OPEN WORK (ServiceNow AWA "capacity"):
--    TaskTeams.MaxOpenPerMember INT NULL. A member already holding that many open tasks is skipped by every
--    hand-out (by turns, least busy, by skill); when every member is full the task waits in the queue. NULL = no cap.
-- 2. SKILL LEVELS AND EXPIRY (ServiceNow skill levels, Dynamics 365 characteristics with an expiry):
--    TaskSkills.Level TINYINT NULL       1 مبتدئ | 2 متمكّن | 3 خبير — the manager's level; NULL = derived from the work.
--    TaskSkills.ValidUntil DATE NULL     the manager's «qualified» lapses after this day.
--    TaskTypes.MinSkillLevel TINYINT NULL the least level a type's tasks need when routed by skill; NULL = any.
--    TaskTypeCourses.ValidMonths INT NULL a completed course qualifies only this many months; NULL = for good.
-- 3. STAGES PER TASK TYPE (Zoho Blueprint-like), without touching the three load-bearing statuses:
--    dbo.TaskTypeStages: the company's own stages of one task type, each mapped to a Category
--    (New | InProgress | Done) so every Done-based screen keeps working, with an optional list of allowed next stages.
--    TaskItems.StageCode NVARCHAR(40) NULL: the task's current stage; NULL = the type has no stages.
--
-- CompanyId NOT NULL on the new table; no company default anywhere; no data written.
-- =============================================================================================

IF COL_LENGTH(N'dbo.TaskTeams', N'MaxOpenPerMember') IS NULL
    ALTER TABLE dbo.TaskTeams ADD MaxOpenPerMember INT NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_TaskTeams_MaxOpen')
    ALTER TABLE dbo.TaskTeams WITH CHECK ADD CONSTRAINT CK_TaskTeams_MaxOpen CHECK (MaxOpenPerMember IS NULL OR MaxOpenPerMember BETWEEN 1 AND 500);
GO

IF COL_LENGTH(N'dbo.TaskSkills', N'Level') IS NULL
    ALTER TABLE dbo.TaskSkills ADD Level TINYINT NULL;
GO
IF COL_LENGTH(N'dbo.TaskSkills', N'ValidUntil') IS NULL
    ALTER TABLE dbo.TaskSkills ADD ValidUntil DATE NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_TaskSkills_Level')
    ALTER TABLE dbo.TaskSkills WITH CHECK ADD CONSTRAINT CK_TaskSkills_Level CHECK (Level IS NULL OR Level BETWEEN 1 AND 3);
GO

IF COL_LENGTH(N'dbo.TaskTypes', N'MinSkillLevel') IS NULL
    ALTER TABLE dbo.TaskTypes ADD MinSkillLevel TINYINT NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_TaskTypes_MinSkillLevel')
    ALTER TABLE dbo.TaskTypes WITH CHECK ADD CONSTRAINT CK_TaskTypes_MinSkillLevel CHECK (MinSkillLevel IS NULL OR MinSkillLevel BETWEEN 1 AND 3);
GO

IF COL_LENGTH(N'dbo.TaskTypeCourses', N'ValidMonths') IS NULL
    ALTER TABLE dbo.TaskTypeCourses ADD ValidMonths INT NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_TaskTypeCourses_ValidMonths')
    ALTER TABLE dbo.TaskTypeCourses WITH CHECK ADD CONSTRAINT CK_TaskTypeCourses_ValidMonths CHECK (ValidMonths IS NULL OR ValidMonths BETWEEN 1 AND 120);
GO

IF OBJECT_ID(N'dbo.TaskTypeStages', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.TaskTypeStages (
        ID                  INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_TaskTypeStages PRIMARY KEY,
        CompanyId           INT            NOT NULL,
        TaskTypeCode        NVARCHAR(80)   NOT NULL,   -- TaskTypes.Code of the same company
        Code                NVARCHAR(40)   NOT NULL,   -- stable key, unique per company + type
        NameAr              NVARCHAR(100)  NOT NULL,
        NameEn              NVARCHAR(100)  NULL,
        Category            NVARCHAR(16)   NOT NULL CONSTRAINT CK_TaskTypeStages_Category CHECK (Category IN (N'New', N'InProgress', N'Done')),
        SortOrder           INT            NOT NULL CONSTRAINT DF_TaskTypeStages_Sort DEFAULT (0),
        NextCodes           NVARCHAR(400)  NULL,       -- comma-separated codes a task may move to; NULL = any stage
        IsActive            BIT            NOT NULL CONSTRAINT DF_TaskTypeStages_Active DEFAULT (1),
        CreatedByEmployeeId INT            NOT NULL,
        CreatedAt           DATETIME2      NOT NULL
    );
END
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_TaskTypeStages_Code' AND object_id = OBJECT_ID(N'dbo.TaskTypeStages'))
    CREATE UNIQUE INDEX UX_TaskTypeStages_Code ON dbo.TaskTypeStages (CompanyId, TaskTypeCode, Code);
GO

IF COL_LENGTH(N'dbo.TaskItems', N'StageCode') IS NULL
    ALTER TABLE dbo.TaskItems ADD StageCode NVARCHAR(40) NULL;
GO
