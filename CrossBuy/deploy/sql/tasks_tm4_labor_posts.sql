-- TASKS TM-4 / MANUFACTURING gap 14 0.6 - what a task has posted to its work order, so later hours can be posted too.
-- TaskCostService posted a task's labour to its work order ONCE (TaskItems.LaborPostedAt), so hours logged after that
-- first post could never reach the work order. A work-order labour line does not say which task it came from, and its
-- journal entry names only the work order, so "what this task already posted" could not be read back.
-- ONE NEW table; nothing existing is altered, no data is written, no trigger is created.
--   dbo.TaskLaborPosts   one row per labour line a task posted (through the existing writer, ManufService.AddLaborAsync
--                        -> StockService.AddWorkOrderLaborAsync): the task, the work order, the labour line, the employee,
--                        the hours and the amount. When hours go down, the line is removed through the existing
--                        RemoveWorkOrderLaborAsync (a counter-entry; the ledger keeps both) and this row is marked
--                        RemovedAt - never deleted. Posted hours = SUM(Hours) of the rows with RemovedAt NULL.
-- LaborId has NO foreign key on purpose: RemoveWorkOrderLaborAsync deletes the labour row after its counter-entry, and
--   this row must outlive it as the record that it was posted and removed. UNIQUE (LaborId) keeps one post per line.
-- Additive and idempotent: a re-run creates nothing that exists and changes nothing. No DROP.
-- RUN with sqlcmd -I -b on ONE connection (QUOTED_IDENTIFIER ON for the filtered indexes; XACT_ABORT rolls everything
-- back on any failure). Read-back THROWS 52194 if anything is missing or of the wrong shape.
-- It REPORTS (never refuses) every DISABLED trigger on TaskItems, ManufWorkOrders and ManufWorkOrderLabor, before any THROW.
-- DEPLOY ORDER: this slice BEFORE the code that maps TaskLaborPosts.
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 60000;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
SET NOCOUNT ON;
BEGIN TRANSACTION;

-- report, never refuse: a disabled guard on a table this one points to. FIRST, before any THROW.
DECLARE @t sysname, @p sysname;
DECLARE dis CURSOR LOCAL FAST_FORWARD FOR
 SELECT OBJECT_NAME(parent_id), name FROM sys.triggers
 WHERE is_disabled = 1 AND parent_id IN (OBJECT_ID('dbo.TaskItems'), OBJECT_ID('dbo.ManufWorkOrders'), OBJECT_ID('dbo.ManufWorkOrderLabor'));
OPEN dis; FETCH NEXT FROM dis INTO @p, @t;
WHILE @@FETCH_STATUS = 0
BEGIN
  PRINT CONCAT(N'NOTE: trigger ', @t, N' on dbo.', @p, N' is DISABLED. This slice does not change it; report it.');
  FETCH NEXT FROM dis INTO @p, @t;
END
CLOSE dis; DEALLOCATE dis;

IF OBJECT_ID('dbo.TaskItems','U') IS NULL OR OBJECT_ID('dbo.ManufWorkOrders','U') IS NULL OR OBJECT_ID('dbo.ManufWorkOrderLabor','U') IS NULL
 THROW 52190,'dbo.TaskItems, ManufWorkOrders or ManufWorkOrderLabor is missing. Stop and look.',1;
IF COL_LENGTH('dbo.TaskItems','LaborPostedAt') IS NULL
 THROW 52191,'dbo.TaskItems.LaborPostedAt is missing: apply tasks_tm4_labor.sql first.',1;
-- a table of this name that exists without our key columns is not ours to reinterpret
IF OBJECT_ID('dbo.TaskLaborPosts','U') IS NOT NULL AND (COL_LENGTH('dbo.TaskLaborPosts','TaskId') IS NULL OR COL_LENGTH('dbo.TaskLaborPosts','LaborId') IS NULL
   OR COL_LENGTH('dbo.TaskLaborPosts','RemovedAt') IS NULL)
 THROW 52192,'A dbo.TaskLaborPosts table already exists with another shape. Stop and look.',1;

IF OBJECT_ID('dbo.TaskLaborPosts','U') IS NULL
CREATE TABLE dbo.TaskLaborPosts (
  [ID]           int IDENTITY(1,1) NOT NULL CONSTRAINT PK_TaskLaborPosts PRIMARY KEY,
  [CompanyId]    int NOT NULL CONSTRAINT CK_TaskLaborPosts_Company CHECK ([CompanyId] > 0),
  [TaskId]       int NOT NULL CONSTRAINT FK_TaskLaborPosts_Task REFERENCES dbo.TaskItems([ID]),
  [WorkOrderId]  int NOT NULL CONSTRAINT FK_TaskLaborPosts_WorkOrder REFERENCES dbo.ManufWorkOrders([ID]),
  [LaborId]      int NOT NULL,
  [EmployeeId]   int NOT NULL,
  [Hours]        decimal(19,4) NOT NULL CONSTRAINT CK_TaskLaborPosts_Hours CHECK ([Hours] > 0),
  [Amount]       decimal(19,4) NOT NULL CONSTRAINT CK_TaskLaborPosts_Amount CHECK ([Amount] >= 0),
  [CreatedBy]    nvarchar(256) NULL,
  [CreatedAt]    datetime2 NOT NULL CONSTRAINT DF_TaskLaborPosts_CreatedAt DEFAULT (SYSUTCDATETIME()),
  [RemovedBy]    nvarchar(256) NULL,
  [RemovedAt]    datetime2 NULL,
  CONSTRAINT CK_TaskLaborPosts_Removed CHECK ([RemovedAt] IS NULL OR [RemovedAt] >= [CreatedAt])
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_TaskLaborPosts_Labor' AND object_id = OBJECT_ID('dbo.TaskLaborPosts'))
 CREATE UNIQUE INDEX UX_TaskLaborPosts_Labor ON dbo.TaskLaborPosts ([LaborId]);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_TaskLaborPosts_Task' AND object_id = OBJECT_ID('dbo.TaskLaborPosts'))
 CREATE INDEX IX_TaskLaborPosts_Task ON dbo.TaskLaborPosts ([CompanyId], [TaskId]) INCLUDE ([EmployeeId], [Hours], [LaborId]) WHERE [RemovedAt] IS NULL;

-- read-back
DECLARE @ok int = 0;
SELECT @ok =
   (SELECT COUNT(*) FROM sys.tables WHERE object_id = OBJECT_ID('dbo.TaskLaborPosts'))
 + (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.TaskLaborPosts')
      AND name IN (N'ID',N'CompanyId',N'TaskId',N'WorkOrderId',N'LaborId',N'EmployeeId',N'Hours',N'Amount',N'CreatedBy',N'CreatedAt',N'RemovedBy',N'RemovedAt'))
 + (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.TaskLaborPosts') AND name IN (N'Hours',N'Amount') AND precision = 19 AND scale = 4)
 + (SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID('dbo.TaskLaborPosts')
      AND name IN (N'FK_TaskLaborPosts_Task',N'FK_TaskLaborPosts_WorkOrder') AND is_disabled = 0 AND is_not_trusted = 0)
 + (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.TaskLaborPosts')
      AND name IN (N'CK_TaskLaborPosts_Company',N'CK_TaskLaborPosts_Hours',N'CK_TaskLaborPosts_Amount',N'CK_TaskLaborPosts_Removed') AND is_disabled = 0 AND is_not_trusted = 0)
 + (SELECT COUNT(*) FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.TaskLaborPosts') AND name = N'UX_TaskLaborPosts_Labor' AND is_unique = 1)
 + (SELECT COUNT(*) FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.TaskLaborPosts') AND name = N'IX_TaskLaborPosts_Task' AND has_filter = 1);
-- 1 table + 12 columns + 2 precisions + 2 keys + 4 checks + 2 indexes = 23
IF @ok <> 23
BEGIN
  DECLARE @msg nvarchar(200) = CONCAT(N'dbo.TaskLaborPosts read-back found ', @ok, N' of 23 expected parts. Rolled back; stop and look.');
  THROW 52194, @msg, 1;
END

COMMIT TRANSACTION;
PRINT N'tasks_tm4_labor_posts: dbo.TaskLaborPosts in place (read-back 23/23).';
