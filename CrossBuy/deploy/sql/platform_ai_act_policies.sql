-- ==========================================================================================
-- AI-3 + AI-4 - what the page assistant may run, for whom, and up to what amount (the "assistant controls" screen).
--
--   AiActPolicies       one rule per company, act and role: the act may run or not (Enabled), and the most money one
--                       run may move (MaxAmount, in the company's functional currency; NULL = no ceiling). ActKey '*'
--                       is every act; Role NULL is everybody. The rule ('*', everybody, off) is the company-wide stop.
--                       A rule is never deleted: removing it stamps RemovedAtUtc and RemovedByEmployeeId together.
--   AiActPolicyChanges  every addition, edit and removal: who, when, and the rule before and after (as short JSON),
--                       written in the same SaveChanges as the change itself. Rows are never updated or deleted.
--
-- NO ROWS = TODAY'S BEHAVIOUR: every act enabled, no ceiling. When the table cannot be read, the assistant refuses
-- every act (policy_unavailable), so this slice must land BEFORE the build that reads it.
--
-- CompanyId > 0 always; the EF model adds the global company filter. One live rule per company, act and role (a
-- filtered unique index; NULL roles count as equal). Codes are compared under Latin1_General_BIN. Everything is read
-- back at the end (THROW 52283 rolls the whole change back). LOCK_TIMEOUT: a schema lock not granted within 60 s
-- raises 1222 and XACT_ABORT rolls everything back. Only plain T-SQL: nothing here needs a newer server than SQL
-- Server 2016. Requires sqlcmd -I.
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

IF (OBJECT_ID(N'dbo.AiActPolicies', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.AiActPolicies', N'MaxAmount') IS NULL)
   OR (OBJECT_ID(N'dbo.AiActPolicyChanges', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.AiActPolicyChanges', N'OldJson') IS NULL)
    THROW 52282, 'A table named AiActPolicies or AiActPolicyChanges exists without the expected columns: it is not this slice''s table; nothing was changed.', 1;

BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.AiActPolicies', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AiActPolicies
    (
        [Id]                   int IDENTITY(1,1) NOT NULL CONSTRAINT PK_AiActPolicies PRIMARY KEY,
        [CompanyId]            int            NOT NULL,
        [ActKey]               varchar(120)   NOT NULL,
        [Role]                 varchar(60)    NULL,
        [Enabled]              bit            NOT NULL,
        [MaxAmount]            decimal(19,4)  NULL,
        [CreatedAtUtc]         datetime2      NOT NULL,
        [CreatedByEmployeeId]  int            NULL,
        [UpdatedAtUtc]         datetime2      NULL,
        [UpdatedByEmployeeId]  int            NULL,
        [RemovedAtUtc]         datetime2      NULL,
        [RemovedByEmployeeId]  int            NULL,
        CONSTRAINT CK_AiActPolicies_Company CHECK ([CompanyId] > 0),
        CONSTRAINT CK_AiActPolicies_Act CHECK (LEN([ActKey]) > 0),
        -- a ceiling is never negative, and never set on '*' (every act): money is compared per act
        CONSTRAINT CK_AiActPolicies_Max CHECK ([MaxAmount] IS NULL OR ([MaxAmount] >= 0 AND [ActKey] COLLATE Latin1_General_BIN <> '*')),
        -- removal is stamped whole: both the time and the person, or neither
        CONSTRAINT CK_AiActPolicies_Removed CHECK (([RemovedAtUtc] IS NULL AND [RemovedByEmployeeId] IS NULL) OR [RemovedAtUtc] IS NOT NULL)
    );
END;

IF OBJECT_ID(N'dbo.AiActPolicyChanges', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AiActPolicyChanges
    (
        [Id]            bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_AiActPolicyChanges PRIMARY KEY,
        [CompanyId]     int             NOT NULL,
        [PolicyId]      int             NOT NULL CONSTRAINT FK_AiActPolicyChanges_Policy REFERENCES dbo.AiActPolicies ([Id]),
        [Change]        varchar(10)     NOT NULL,
        [OldJson]       nvarchar(1000)  NULL,
        [NewJson]       nvarchar(1000)  NULL,
        [ByEmployeeId]  int             NULL,
        [AtUtc]         datetime2       NOT NULL,
        CONSTRAINT CK_AiActPolicyChanges_Company CHECK ([CompanyId] > 0),
        -- an addition has no "before", a removal no "after", an edit both
        CONSTRAINT CK_AiActPolicyChanges_Change CHECK (
               ([Change] COLLATE Latin1_General_BIN = 'Add'    AND [OldJson] IS NULL     AND [NewJson] IS NOT NULL)
            OR ([Change] COLLATE Latin1_General_BIN = 'Edit'   AND [OldJson] IS NOT NULL AND [NewJson] IS NOT NULL)
            OR ([Change] COLLATE Latin1_General_BIN = 'Remove' AND [OldJson] IS NOT NULL AND [NewJson] IS NULL))
    );
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AiActPolicies_Company_Act' AND object_id = OBJECT_ID(N'dbo.AiActPolicies'))
    CREATE INDEX IX_AiActPolicies_Company_Act ON dbo.AiActPolicies ([CompanyId], [ActKey]);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_AiActPolicies_Live' AND object_id = OBJECT_ID(N'dbo.AiActPolicies'))
    CREATE UNIQUE INDEX UX_AiActPolicies_Live ON dbo.AiActPolicies ([CompanyId], [ActKey], [Role]) WHERE [RemovedAtUtc] IS NULL;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AiActPolicyChanges_Company_At' AND object_id = OBJECT_ID(N'dbo.AiActPolicyChanges'))
    CREATE INDEX IX_AiActPolicyChanges_Company_At ON dbo.AiActPolicyChanges ([CompanyId], [AtUtc]);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AiActPolicyChanges_PolicyId' AND object_id = OBJECT_ID(N'dbo.AiActPolicyChanges'))
    CREATE INDEX IX_AiActPolicyChanges_PolicyId ON dbo.AiActPolicyChanges ([PolicyId]);

-- read-back: both tables with 12 and 8 columns, 4 + 2 CHECKs and the foreign key trusted and enabled, and 4 indexes
IF OBJECT_ID(N'dbo.AiActPolicies', N'U') IS NULL OR OBJECT_ID(N'dbo.AiActPolicyChanges', N'U') IS NULL
   OR (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.AiActPolicies')) <> 12
   OR (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.AiActPolicyChanges')) <> 8
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID(N'dbo.AiActPolicies')
          AND name LIKE N'CK[_]AiActPolicies[_]%' AND is_not_trusted = 0 AND is_disabled = 0) <> 4
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID(N'dbo.AiActPolicyChanges')
          AND name LIKE N'CK[_]AiActPolicyChanges[_]%' AND is_not_trusted = 0 AND is_disabled = 0) <> 2
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_AiActPolicyChanges_Policy'
          AND parent_object_id = OBJECT_ID(N'dbo.AiActPolicyChanges') AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AiActPolicies_Company_Act' AND object_id = OBJECT_ID(N'dbo.AiActPolicies'))
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_AiActPolicies_Live' AND object_id = OBJECT_ID(N'dbo.AiActPolicies') AND is_unique = 1 AND has_filter = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AiActPolicyChanges_Company_At' AND object_id = OBJECT_ID(N'dbo.AiActPolicyChanges'))
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AiActPolicyChanges_PolicyId' AND object_id = OBJECT_ID(N'dbo.AiActPolicyChanges'))
    THROW 52283, 'AiActPolicies / AiActPolicyChanges did not land whole (a table, a column, a CHECK, the foreign key or an index is missing, untrusted or disabled); everything was rolled back.', 1;

COMMIT TRANSACTION;
