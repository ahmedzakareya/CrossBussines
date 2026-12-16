-- ==========================================================================================
-- AI-2 - the durable record of every act the page assistant was asked to run.
--
--   AiActRuns  one confirmed attempt: the act and the screen, the employee and the company, the request's trail id,
--              what the person confirmed (PlanJson: the confirm card's sentence and fields, at most 4000 characters),
--              how it ended (Running / Ran / Refused / Error), the refusal code, the record it wrote (id and link),
--              and when it started and finished.
--
-- Written in two phases around the act, each in a connection of its own: a Running row BEFORE the act (if it cannot be
-- written, the act does not run), then the same row finished AFTER it. A row still Running is evidence that the act
-- may have run and its end was never recorded; the screen never shows it as done. Rows are never updated otherwise and
-- never deleted.
--
-- CompanyId > 0 always; the EF model adds the global company filter. No foreign key to employees or companies: a
-- record of what happened must survive any later change to the people and companies it names. Codes are compared under Latin1_General_BIN. Everything is
-- read back at the end (THROW 52281 rolls the whole change back). LOCK_TIMEOUT: a schema lock not granted within 60 s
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

IF OBJECT_ID(N'dbo.AiActRuns', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.AiActRuns', N'PlanJson') IS NULL
    THROW 52280, 'A table named AiActRuns exists without the expected columns: it is not this slice''s table; nothing was changed.', 1;

BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.AiActRuns', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AiActRuns
    (
        [Id]             bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_AiActRuns PRIMARY KEY,
        [CompanyId]      int              NOT NULL,
        [EmployeeId]     int              NULL,
        [ActKey]         varchar(120)     NOT NULL,
        [Page]           varchar(120)     NOT NULL,
        [CorrelationId]  uniqueidentifier NULL,
        [PlanJson]       nvarchar(4000)   NULL,
        [Outcome]        varchar(10)      NOT NULL,
        [Code]           varchar(40)      NULL,
        [EntityId]       int              NULL,
        [EntityUrl]      nvarchar(400)    NULL,
        [StartedUtc]     datetime2        NOT NULL,
        [FinishedUtc]    datetime2        NULL,
        CONSTRAINT CK_AiActRuns_Company CHECK ([CompanyId] > 0),
        CONSTRAINT CK_AiActRuns_Outcome CHECK ([Outcome] COLLATE Latin1_General_BIN IN ('Running', 'Ran', 'Refused', 'Error')),
        -- a Running row has no end; every other row has one, no earlier than its start
        CONSTRAINT CK_AiActRuns_Finished CHECK (([Outcome] COLLATE Latin1_General_BIN = 'Running' AND [FinishedUtc] IS NULL)
                                             OR ([Outcome] COLLATE Latin1_General_BIN <> 'Running' AND [FinishedUtc] IS NOT NULL AND [FinishedUtc] >= [StartedUtc]))
    );
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AiActRuns_Company_Started' AND object_id = OBJECT_ID(N'dbo.AiActRuns'))
    CREATE INDEX IX_AiActRuns_Company_Started ON dbo.AiActRuns ([CompanyId], [StartedUtc]);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AiActRuns_Company_Employee' AND object_id = OBJECT_ID(N'dbo.AiActRuns'))
    CREATE INDEX IX_AiActRuns_Company_Employee ON dbo.AiActRuns ([CompanyId], [EmployeeId], [StartedUtc]);

-- read-back: the table with its 13 columns, its 3 CHECKs trusted and enabled, and both indexes
IF OBJECT_ID(N'dbo.AiActRuns', N'U') IS NULL
   OR (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.AiActRuns')) <> 13
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID(N'dbo.AiActRuns')
          AND name LIKE N'CK[_]AiActRuns[_]%' AND is_not_trusted = 0 AND is_disabled = 0) <> 3
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AiActRuns_Company_Started' AND object_id = OBJECT_ID(N'dbo.AiActRuns'))
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AiActRuns_Company_Employee' AND object_id = OBJECT_ID(N'dbo.AiActRuns'))
    THROW 52281, 'AiActRuns did not land whole (the table, a column, a CHECK or an index is missing, untrusted or disabled); everything was rolled back.', 1;

COMMIT TRANSACTION;
