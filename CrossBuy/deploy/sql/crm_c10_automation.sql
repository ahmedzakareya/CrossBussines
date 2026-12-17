-- CRM C10 — the automation engine. Additive only: four nullable columns on the existing rules table and one new table.
--   CrmAutomationRules.OwnerEmployeeId  the employee whose CRM rights the rule's actions run with — never elevated rights.
--                                       NULL = a rule written before C10: it does not run until someone saves it.
--   CrmAutomationRules.ConditionsJson   [{F,Op,V}] — every condition must hold (AND); NULL = always.
--   CrmAutomationRules.ActionsJson      [{Kind,A,B,C,N}] up to five; NULL = the rule's legacy single action columns.
--   CrmAutomationRules.TriggerAfter     timed triggers: hours (lead not contacted) or days (deal idle).
--   CrmAutomationRuns                   every run, append-only: the rule, the record, whom it ran as, who or what caused
--                                       it, how deep in a chain, and the result (Done, Partial, Refused, Failed, Stopped).
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF COL_LENGTH('dbo.CrmAutomationRules', 'OwnerEmployeeId') IS NULL
    ALTER TABLE dbo.CrmAutomationRules ADD OwnerEmployeeId int NULL;
IF COL_LENGTH('dbo.CrmAutomationRules', 'ConditionsJson') IS NULL
    ALTER TABLE dbo.CrmAutomationRules ADD ConditionsJson nvarchar(2000) NULL;
IF COL_LENGTH('dbo.CrmAutomationRules', 'ActionsJson') IS NULL
    ALTER TABLE dbo.CrmAutomationRules ADD ActionsJson nvarchar(4000) NULL;
IF COL_LENGTH('dbo.CrmAutomationRules', 'TriggerAfter') IS NULL
    ALTER TABLE dbo.CrmAutomationRules ADD TriggerAfter int NULL;

IF OBJECT_ID('dbo.CrmAutomationRuns') IS NULL
CREATE TABLE dbo.CrmAutomationRuns (
    ID int IDENTITY(1,1) NOT NULL CONSTRAINT PK_CrmAutomationRuns PRIMARY KEY,
    CompanyId int NOT NULL,
    RuleId int NOT NULL,
    TriggerType varchar(30) NOT NULL,
    EntityType varchar(12) NOT NULL CONSTRAINT CK_CrmAutomationRuns_Entity CHECK (EntityType IN ('Lead', 'Opportunity', 'Ticket')),
    EntityId int NOT NULL,
    RunAsEmployeeId int NULL,
    CausedBy nvarchar(256) NULL,
    Depth tinyint NOT NULL,
    Result varchar(10) NOT NULL CONSTRAINT CK_CrmAutomationRuns_Result CHECK (Result IN ('Done', 'Partial', 'Refused', 'Failed', 'Stopped')),
    ActionsRun tinyint NOT NULL,
    Detail nvarchar(1000) NULL,
    At datetime2 NOT NULL
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_CrmAutomationRuns_Record' AND object_id = OBJECT_ID('dbo.CrmAutomationRuns'))
    CREATE INDEX IX_CrmAutomationRuns_Record ON dbo.CrmAutomationRuns (CompanyId, RuleId, EntityType, EntityId, At);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_CrmAutomationRuns_At' AND object_id = OBJECT_ID('dbo.CrmAutomationRuns'))
    CREATE INDEX IX_CrmAutomationRuns_At ON dbo.CrmAutomationRuns (CompanyId, At DESC);

COMMIT TRANSACTION;
