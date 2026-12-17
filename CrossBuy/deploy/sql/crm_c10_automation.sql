-- ==========================================================================================
-- CRM C10 - the automation engine. Additive only: four nullable columns on the existing rules table and one new table.
--
--   CrmAutomationRules.OwnerEmployeeId  the employee whose CRM rights the rule's actions run with - never elevated rights.
--                                       NULL = a rule written before C10: it does not run ("no-owner") until someone
--                                       saves it, and the rules screen marks it in red. No backfill here: whom a rule
--                                       runs as is the owner's choice, not this slice's.
--   CrmAutomationRules.ConditionsJson   [{F,Op,V}] - every condition must hold (AND); NULL = always.
--   CrmAutomationRules.ActionsJson      [{Kind,A,B,C,N}] up to five; NULL = the rule's legacy single action columns.
--   CrmAutomationRules.TriggerAfter     timed triggers: hours (lead not contacted) or days (deal idle).
--   CrmAutomationRuns                   every run, append-only: the rule, the record, whom it ran as, who or what caused
--                                       it, how deep in a chain, and the result (Done, Partial, Refused, Failed, Stopped).
--
-- CompanyId > 0 always; the EF model adds the global company filter. No foreign key to rules or employees: the record
-- of a run must survive a deleted rule or a departed employee. If CrmAutomationRuns already exists (a local database that
-- took the first draft of this slice) its missing CompanyId CHECK is added WITH CHECK. Everything is read back at the end
-- (THROW 52413 rolls the whole change back). LOCK_TIMEOUT: a schema lock not granted within 60 s raises 1222 and
-- XACT_ABORT rolls everything back. Only plain T-SQL: nothing here needs a newer server than SQL Server 2016.
-- Requires sqlcmd -I.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 60000;

IF OBJECT_ID(N'dbo.CrmAutomationRules', N'U') IS NULL
    THROW 52410, 'dbo.CrmAutomationRules does not exist: this slice extends it and cannot run first; nothing was changed.', 1;

IF OBJECT_ID(N'dbo.CrmAutomationRuns', N'U') IS NOT NULL
   AND (COL_LENGTH(N'dbo.CrmAutomationRuns', N'RunAsEmployeeId') IS NULL OR COL_LENGTH(N'dbo.CrmAutomationRuns', N'ActionsRun') IS NULL)
    THROW 52411, 'A table named CrmAutomationRuns exists without the expected columns: it is not this slice''s table; nothing was changed.', 1;

BEGIN TRANSACTION;

IF COL_LENGTH(N'dbo.CrmAutomationRules', N'OwnerEmployeeId') IS NULL
    ALTER TABLE dbo.CrmAutomationRules ADD [OwnerEmployeeId] int NULL;
IF COL_LENGTH(N'dbo.CrmAutomationRules', N'ConditionsJson') IS NULL
    ALTER TABLE dbo.CrmAutomationRules ADD [ConditionsJson] nvarchar(2000) NULL;
IF COL_LENGTH(N'dbo.CrmAutomationRules', N'ActionsJson') IS NULL
    ALTER TABLE dbo.CrmAutomationRules ADD [ActionsJson] nvarchar(4000) NULL;
IF COL_LENGTH(N'dbo.CrmAutomationRules', N'TriggerAfter') IS NULL
    ALTER TABLE dbo.CrmAutomationRules ADD [TriggerAfter] int NULL;

IF OBJECT_ID(N'dbo.CrmAutomationRuns', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CrmAutomationRuns
    (
        [ID]               int IDENTITY(1,1) NOT NULL CONSTRAINT PK_CrmAutomationRuns PRIMARY KEY,
        [CompanyId]        int            NOT NULL,
        [RuleId]           int            NOT NULL,
        [TriggerType]      varchar(30)    NOT NULL,
        [EntityType]       varchar(12)    NOT NULL,
        [EntityId]         int            NOT NULL,
        [RunAsEmployeeId]  int            NULL,
        [CausedBy]         nvarchar(256)  NULL,
        [Depth]            tinyint        NOT NULL,
        [Result]           varchar(10)    NOT NULL,
        [ActionsRun]       tinyint        NOT NULL,
        [Detail]           nvarchar(1000) NULL,
        [At]               datetime2      NOT NULL,
        CONSTRAINT CK_CrmAutomationRuns_Company CHECK ([CompanyId] > 0),
        CONSTRAINT CK_CrmAutomationRuns_Entity CHECK ([EntityType] IN ('Lead', 'Opportunity', 'Ticket')),
        CONSTRAINT CK_CrmAutomationRuns_Result CHECK ([Result] IN ('Done', 'Partial', 'Refused', 'Failed', 'Stopped'))
    );
END;

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_CrmAutomationRuns_Company' AND parent_object_id = OBJECT_ID(N'dbo.CrmAutomationRuns'))
    ALTER TABLE dbo.CrmAutomationRuns WITH CHECK ADD CONSTRAINT CK_CrmAutomationRuns_Company CHECK ([CompanyId] > 0);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_CrmAutomationRuns_Record' AND object_id = OBJECT_ID(N'dbo.CrmAutomationRuns'))
    CREATE INDEX IX_CrmAutomationRuns_Record ON dbo.CrmAutomationRuns ([CompanyId], [RuleId], [EntityType], [EntityId], [At]);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_CrmAutomationRuns_At' AND object_id = OBJECT_ID(N'dbo.CrmAutomationRuns'))
    CREATE INDEX IX_CrmAutomationRuns_At ON dbo.CrmAutomationRuns ([CompanyId], [At] DESC);

-- read-back: every column with its type, length and nullability (4 on the rules table, all 13 on the runs table and no
-- others), the identity primary key on ID, the 3 CHECKs trusted and enabled, and both indexes with their key columns
-- in order. Lengths are in bytes (nvarchar(256) = 512).
IF (SELECT COUNT(*)
      FROM (VALUES (N'CrmAutomationRules', N'OwnerEmployeeId', N'int', 4, 1),
                   (N'CrmAutomationRules', N'ConditionsJson', N'nvarchar', 4000, 1),
                   (N'CrmAutomationRules', N'ActionsJson', N'nvarchar', 8000, 1),
                   (N'CrmAutomationRules', N'TriggerAfter', N'int', 4, 1),
                   (N'CrmAutomationRuns', N'ID', N'int', 4, 0),
                   (N'CrmAutomationRuns', N'CompanyId', N'int', 4, 0),
                   (N'CrmAutomationRuns', N'RuleId', N'int', 4, 0),
                   (N'CrmAutomationRuns', N'TriggerType', N'varchar', 30, 0),
                   (N'CrmAutomationRuns', N'EntityType', N'varchar', 12, 0),
                   (N'CrmAutomationRuns', N'EntityId', N'int', 4, 0),
                   (N'CrmAutomationRuns', N'RunAsEmployeeId', N'int', 4, 1),
                   (N'CrmAutomationRuns', N'CausedBy', N'nvarchar', 512, 1),
                   (N'CrmAutomationRuns', N'Depth', N'tinyint', 1, 0),
                   (N'CrmAutomationRuns', N'Result', N'varchar', 10, 0),
                   (N'CrmAutomationRuns', N'ActionsRun', N'tinyint', 1, 0),
                   (N'CrmAutomationRuns', N'Detail', N'nvarchar', 2000, 1),
                   (N'CrmAutomationRuns', N'At', N'datetime2', 8, 0)) AS e (Tbl, Col, Typ, Len, Nul)
      JOIN sys.columns c ON c.object_id = OBJECT_ID(N'dbo.' + e.Tbl) AND c.name = e.Col
      JOIN sys.types t ON t.user_type_id = c.user_type_id
     WHERE t.name = e.Typ AND c.max_length = e.Len AND c.is_nullable = e.Nul) <> 17
   OR (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.CrmAutomationRuns')) <> 13
   OR NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.CrmAutomationRuns') AND name = N'ID' AND is_identity = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.indexes i JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
                   WHERE i.object_id = OBJECT_ID(N'dbo.CrmAutomationRuns') AND i.name = N'PK_CrmAutomationRuns' AND i.is_primary_key = 1
                     AND ic.key_ordinal = 1 AND COL_NAME(ic.object_id, ic.column_id) = N'ID')
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID(N'dbo.CrmAutomationRuns')
          AND name IN (N'CK_CrmAutomationRuns_Company', N'CK_CrmAutomationRuns_Entity', N'CK_CrmAutomationRuns_Result')
          AND is_not_trusted = 0 AND is_disabled = 0) <> 3
   OR (SELECT COUNT(*)
         FROM (VALUES (N'IX_CrmAutomationRuns_Record', 1, N'CompanyId', 0), (N'IX_CrmAutomationRuns_Record', 2, N'RuleId', 0),
                      (N'IX_CrmAutomationRuns_Record', 3, N'EntityType', 0), (N'IX_CrmAutomationRuns_Record', 4, N'EntityId', 0),
                      (N'IX_CrmAutomationRuns_Record', 5, N'At', 0),
                      (N'IX_CrmAutomationRuns_At', 1, N'CompanyId', 0), (N'IX_CrmAutomationRuns_At', 2, N'At', 1)) AS k (Ix, Ord, Col, Dsc)
         JOIN sys.indexes i ON i.object_id = OBJECT_ID(N'dbo.CrmAutomationRuns') AND i.name = k.Ix
         JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.key_ordinal = k.Ord
        WHERE COL_NAME(ic.object_id, ic.column_id) = k.Col AND ic.is_descending_key = k.Dsc) <> 7
   OR (SELECT COUNT(*) FROM sys.index_columns ic JOIN sys.indexes i ON i.object_id = ic.object_id AND i.index_id = ic.index_id
        WHERE i.object_id = OBJECT_ID(N'dbo.CrmAutomationRuns') AND i.name IN (N'IX_CrmAutomationRuns_Record', N'IX_CrmAutomationRuns_At')
          AND ic.key_ordinal > 0) <> 7
    THROW 52413, 'CRM C10 did not land whole (a column, the table, its key, a CHECK or an index is missing, misshapen, untrusted or disabled); everything was rolled back.', 1;

COMMIT TRANSACTION;
