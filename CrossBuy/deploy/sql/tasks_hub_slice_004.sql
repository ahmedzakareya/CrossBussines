-- =============================================================================================
-- TASKS HUB, slice 004: routing a task to the person who can do it (skill-based assignment).
-- Additive and idempotent. Nothing existing is dropped except ONE check constraint, re-created wider. SQL BEFORE CODE.
-- Design: docs/CrossBuy_Tasks_Hub_Design.md §10.10 (owner 2026-12-12: «تمام ابدا»).
--
-- WHERE A SKILL COMES FROM. Mostly from what the system already records, so nobody has to type a skills list:
--   * the person's finished tasks of the same type (count and on-time share), read live from TaskItems;
--   * a training course linked to the type, completed by the person (TrainingEnrollments, HR's own table);
--   * the latest submitted appraisal score: a light tie-breaker only, because its criteria are general;
--   * a manager's own word, which overrides the rest: «مؤهل» (qualified) or «مستبعد» (not to be given this type).
-- Only the last two are new data, so only they need tables:
--
-- 1. dbo.TaskSkills: the manager's word for one person and one task type. Stance Qualified | Excluded.
--    One row per (company, person, type); clearing the word deletes the row (it is a setting, not history:
--    who set it and when travels with the row while it stands).
-- 2. dbo.TaskTypeCourses: a training course that qualifies for a task type. HR's TrainingCourses is not touched:
--    the link lives on the Tasks side.
-- 3. TaskTeams.AutoAssignMode gains 'Skill': a team in this mode hands each new task to the best-fitting member
--    at once. CK_TaskTeams_Mode is dropped and re-created with the extra value; NVARCHAR(16) already fits it.
--
-- CompanyId NOT NULL everywhere, no company default anywhere.
-- =============================================================================================

IF OBJECT_ID(N'dbo.TaskSkills', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.TaskSkills (
        ID                  INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_TaskSkills PRIMARY KEY,
        CompanyId           INT            NOT NULL,
        EmployeeId          INT            NOT NULL,
        TaskTypeCode        NVARCHAR(80)   NOT NULL,   -- TaskTypes.Code of the same company
        Stance              NVARCHAR(16)   NOT NULL,   -- Qualified | Excluded
        Note                NVARCHAR(300)  NULL,       -- why, in the manager's words (optional)
        SetByEmployeeId     INT            NOT NULL,
        SetAt               DATETIME2      NOT NULL,
        CONSTRAINT CK_TaskSkills_Stance CHECK (Stance IN (N'Qualified', N'Excluded'))
    );
END
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_TaskSkills_One' AND object_id = OBJECT_ID(N'dbo.TaskSkills'))
    CREATE UNIQUE INDEX UX_TaskSkills_One ON dbo.TaskSkills (CompanyId, TaskTypeCode, EmployeeId);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_TaskSkills_Employee' AND object_id = OBJECT_ID(N'dbo.TaskSkills'))
    CREATE INDEX IX_TaskSkills_Employee ON dbo.TaskSkills (CompanyId, EmployeeId);
GO

IF OBJECT_ID(N'dbo.TaskTypeCourses', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.TaskTypeCourses (
        ID                  INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_TaskTypeCourses PRIMARY KEY,
        CompanyId           INT            NOT NULL,
        TaskTypeCode        NVARCHAR(80)   NOT NULL,
        CourseId            INT            NOT NULL,   -- TrainingCourses.ID of the same company
        CreatedByEmployeeId INT            NOT NULL,
        CreatedAt           DATETIME2      NOT NULL
    );
END
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_TaskTypeCourses_One' AND object_id = OBJECT_ID(N'dbo.TaskTypeCourses'))
    CREATE UNIQUE INDEX UX_TaskTypeCourses_One ON dbo.TaskTypeCourses (CompanyId, TaskTypeCode, CourseId);
GO

-- The team mode check, widened by one value. Re-created only while it does not already allow 'Skill'.
IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_TaskTeams_Mode' AND parent_object_id = OBJECT_ID(N'dbo.TaskTeams')
           AND definition NOT LIKE N'%Skill%')
    ALTER TABLE dbo.TaskTeams DROP CONSTRAINT CK_TaskTeams_Mode;
GO
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_TaskTeams_Mode' AND parent_object_id = OBJECT_ID(N'dbo.TaskTeams'))
    ALTER TABLE dbo.TaskTeams WITH CHECK ADD CONSTRAINT CK_TaskTeams_Mode CHECK (AutoAssignMode IN (N'None', N'RoundRobin', N'LeastLoad', N'Skill'));
GO
