-- =============================================================================================
-- TASKS HUB, slice 001: task types, teams, and the work-measurement columns on TaskItems.
-- Additive and idempotent. Nothing is altered or dropped. SQL BEFORE CODE.
-- Design: docs/CrossBuy_Tasks_Hub_Design.md, sections 3 and 5.
--
-- WHY THESE AND NOTHING ELSE
--   * TaskItems gains five NULLABLE, DEFAULT-FREE columns. A default would rewrite the meaning
--     of every task that existed before this slice: a default Origin would claim to know how a
--     legacy task was made, and a default StartedAt would invent a start nobody recorded. Null
--     means "legacy", and the code reads it that way (design section 3).
--   * TaskTypes: a per-company catalogue (Hospital.Consultation, Pharmacy.Dispense and so on).
--     It is the key that duration statistics group by. A task with no type has no statistics,
--     and the service says so (Reason = NoTaskType) rather than inventing a figure.
--   * TaskTeams and TaskTeamMembers: a task can be assigned to a team, not only to a person.
--     There was no team concept anywhere in the schema, only org units (Hierarchicals), and a
--     working team can span several units. HierarchicalId is an optional anchor, not an owner.
--   * NO assignment-history table. Assignment, claim and reassignment are BusinessEvents
--     (Task.Assigned already exists). A second history table would be a second truth.
--
-- Every new table carries CompanyId NOT NULL. There is no company default anywhere: an
-- unresolved company reads nothing and writes nothing.
-- =============================================================================================

-- ---------------------------------------------------------------------------------------------
-- 1. TaskItems: five measurement columns
-- ---------------------------------------------------------------------------------------------
IF COL_LENGTH(N'dbo.TaskItems', N'TaskTypeCode') IS NULL
    ALTER TABLE dbo.TaskItems ADD TaskTypeCode NVARCHAR(80) NULL;
GO
IF COL_LENGTH(N'dbo.TaskItems', N'AssigneeTeamId') IS NULL
    ALTER TABLE dbo.TaskItems ADD AssigneeTeamId INT NULL;
GO
IF COL_LENGTH(N'dbo.TaskItems', N'StartedAt') IS NULL
    ALTER TABLE dbo.TaskItems ADD StartedAt DATETIME2 NULL;
GO
IF COL_LENGTH(N'dbo.TaskItems', N'Origin') IS NULL
    ALTER TABLE dbo.TaskItems ADD Origin NVARCHAR(16) NULL;
GO
IF COL_LENGTH(N'dbo.TaskItems', N'CountsForProductivity') IS NULL
    ALTER TABLE dbo.TaskItems ADD CountsForProductivity BIT NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_TaskItems_Origin')
    ALTER TABLE dbo.TaskItems WITH CHECK ADD CONSTRAINT CK_TaskItems_Origin
        CHECK (Origin IS NULL OR Origin IN (N'Manual', N'Rule', N'Projection', N'WorkDone'));
GO
-- The statistics query: Done tasks of one type, in one company, in a date window.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_TaskItems_Company_Type_Completed'
               AND object_id = OBJECT_ID(N'dbo.TaskItems'))
    CREATE INDEX IX_TaskItems_Company_Type_Completed
        ON dbo.TaskItems (CompanyId, TaskTypeCode, CompletedAt)
        INCLUDE (StartedAt, AssigneeEmployeeId, AssigneeTeamId, Status)
        WHERE TaskTypeCode IS NOT NULL;
GO
-- The team queue: open tasks waiting on a team.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_TaskItems_Company_Team'
               AND object_id = OBJECT_ID(N'dbo.TaskItems'))
    CREATE INDEX IX_TaskItems_Company_Team
        ON dbo.TaskItems (CompanyId, AssigneeTeamId, Status)
        WHERE AssigneeTeamId IS NOT NULL;
GO

-- ---------------------------------------------------------------------------------------------
-- 2. TaskTypes: per-company catalogue
-- ---------------------------------------------------------------------------------------------
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name = N'TaskTypes')
BEGIN
    CREATE TABLE dbo.TaskTypes (
        ID                    INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_TaskTypes PRIMARY KEY,
        CompanyId             INT           NOT NULL,
        Code                  NVARCHAR(80)  NOT NULL,
        NameAr                NVARCHAR(200) NOT NULL,
        NameEn                NVARCHAR(200) NULL,
        Module                NVARCHAR(40)  NOT NULL,
        DefaultTeamId         INT           NULL,
        CountsForProductivity BIT           NOT NULL CONSTRAINT DF_TaskTypes_Counts DEFAULT (1),
        -- A manager's target, used ONLY while there is not yet enough history (design section 5).
        ManualTargetMinutes   INT           NULL,
        IsActive              BIT           NOT NULL CONSTRAINT DF_TaskTypes_Active DEFAULT (1),
        CreatedAt             DATETIME2     NOT NULL,
        CONSTRAINT CK_TaskTypes_Target CHECK (ManualTargetMinutes IS NULL OR ManualTargetMinutes > 0)
    );
    CREATE UNIQUE INDEX UX_TaskTypes_Company_Code ON dbo.TaskTypes (CompanyId, Code);
END
GO

-- ---------------------------------------------------------------------------------------------
-- 3. TaskTeams and TaskTeamMembers
-- ---------------------------------------------------------------------------------------------
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name = N'TaskTeams')
BEGIN
    CREATE TABLE dbo.TaskTeams (
        ID              INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_TaskTeams PRIMARY KEY,
        CompanyId       INT           NOT NULL,
        NameAr          NVARCHAR(200) NOT NULL,
        NameEn          NVARCHAR(200) NULL,
        LeadEmployeeId  INT           NULL,
        HierarchicalId  INT           NULL,
        -- None = a queue that members claim; RoundRobin and LeastLoad pick a member at once,
        -- trying members who are online first.
        AutoAssignMode  NVARCHAR(16)  NOT NULL CONSTRAINT DF_TaskTeams_Mode DEFAULT (N'None'),
        LastAssignedEmployeeId INT    NULL,   -- RoundRobin cursor
        IsActive        BIT           NOT NULL CONSTRAINT DF_TaskTeams_Active DEFAULT (1),
        CreatedAt       DATETIME2     NOT NULL,
        CONSTRAINT CK_TaskTeams_Mode CHECK (AutoAssignMode IN (N'None', N'RoundRobin', N'LeastLoad'))
    );
    CREATE INDEX IX_TaskTeams_Company ON dbo.TaskTeams (CompanyId, IsActive);
END
GO
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name = N'TaskTeamMembers')
BEGIN
    CREATE TABLE dbo.TaskTeamMembers (
        ID          INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_TaskTeamMembers PRIMARY KEY,
        CompanyId   INT       NOT NULL,
        TeamId      INT       NOT NULL CONSTRAINT FK_TaskTeamMembers_Team REFERENCES dbo.TaskTeams (ID),
        EmployeeId  INT       NOT NULL,
        IsLead      BIT       NOT NULL CONSTRAINT DF_TaskTeamMembers_Lead DEFAULT (0),
        CreatedAt   DATETIME2 NOT NULL
    );
    CREATE UNIQUE INDEX UX_TaskTeamMembers_Team_Employee ON dbo.TaskTeamMembers (TeamId, EmployeeId);
    CREATE INDEX IX_TaskTeamMembers_Company_Employee ON dbo.TaskTeamMembers (CompanyId, EmployeeId);
END
GO
