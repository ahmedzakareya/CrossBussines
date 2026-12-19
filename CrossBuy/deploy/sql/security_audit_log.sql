-- Security audit log (GAPS section 21 items 0.7 and 0.11): a durable, append-only record of security changes.
-- First writers: the three module role screens (Accounting, Inventory, CRM). Every role assigned or removed is one row
-- with the company, the time, who did it, whom it concerns, what changed, the reason given and the caller's address.
-- Until now a role removed was a row deleted, and nothing anywhere said who removed it or why.
--   dbo.SecurityAuditLog
--     ID                bigint IDENTITY   PK
--     CompanyID         int NOT NULL      CHECK > 0: an entry no company sees is no evidence at all
--     OccurredAt        datetime2(3) NOT NULL (UTC, written by the application)
--     Category          nvarchar(40) NOT NULL   e.g. RoleGranted, RoleRemoved
--     Scope             nvarchar(40) NULL       the module: Accounting, Inventory, Crm
--     ActorEmployeeId   int NULL                who acted
--     SubjectEmployeeId int NULL                whom it concerns
--     Detail            nvarchar(1000) NULL     what changed, e.g. role=ChiefAccountant branch=3
--     Reason            nvarchar(400) NULL      the reason the actor typed
--     IpAddress         nvarchar(64) NULL
--   IX_SecurityAuditLog_Company_Time (CompanyID, OccurredAt DESC)
--   TR_SecurityAuditLog_AppendOnly: any UPDATE or DELETE is refused (THROW 53122) and rolled back.
-- Additive and idempotent: a re-run adds nothing that exists. No data is written.
-- RUN with sqlcmd -I -b on ONE connection (XACT_ABORT rolls everything back on any failure). A read-back THROWs
-- 53121 if the table, a column, the index, the check or the trigger differs from this file.
-- DEPLOY ORDER: this slice BEFORE the code that maps dbo.SecurityAuditLog (the role screens write to it).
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

IF OBJECT_ID('dbo.SecurityAuditLog','U') IS NULL
 CREATE TABLE [dbo].[SecurityAuditLog] (
  [ID]                bigint IDENTITY(1,1) NOT NULL CONSTRAINT [PK_SecurityAuditLog] PRIMARY KEY CLUSTERED,
  [CompanyID]         int            NOT NULL CONSTRAINT [CK_SecurityAuditLog_Company] CHECK ([CompanyID] > 0),
  [OccurredAt]        datetime2(3)   NOT NULL,
  [Category]          nvarchar(40)   NOT NULL,
  [Scope]             nvarchar(40)   NULL,
  [ActorEmployeeId]   int            NULL,
  [SubjectEmployeeId] int            NULL,
  [Detail]            nvarchar(1000) NULL,
  [Reason]            nvarchar(400)  NULL,
  [IpAddress]         nvarchar(64)   NULL
 );

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SecurityAuditLog_Company_Time' AND object_id = OBJECT_ID(N'dbo.SecurityAuditLog'))
 CREATE INDEX [IX_SecurityAuditLog_Company_Time] ON [dbo].[SecurityAuditLog] ([CompanyID], [OccurredAt] DESC);

IF OBJECT_ID(N'dbo.TR_SecurityAuditLog_AppendOnly', N'TR') IS NULL
 EXEC(N'CREATE TRIGGER [dbo].[TR_SecurityAuditLog_AppendOnly] ON [dbo].[SecurityAuditLog] AFTER UPDATE, DELETE AS
BEGIN
 SET NOCOUNT ON;
 IF EXISTS (SELECT 1 FROM deleted)
  THROW 53122, N''dbo.SecurityAuditLog is append-only: an entry is never changed or deleted.'', 1;
END');

-- read-back: exactly the shape above, or nothing at all
IF (SELECT COUNT(*) FROM sys.columns c WHERE c.object_id = OBJECT_ID(N'dbo.SecurityAuditLog') AND (
      (c.name = N'ID'                AND TYPE_NAME(c.system_type_id) = N'bigint'    AND c.is_identity = 1 AND c.is_nullable = 0)
   OR (c.name = N'CompanyID'         AND TYPE_NAME(c.system_type_id) = N'int'       AND c.is_nullable = 0)
   OR (c.name = N'OccurredAt'        AND TYPE_NAME(c.system_type_id) = N'datetime2' AND c.scale = 3 AND c.is_nullable = 0)
   OR (c.name = N'Category'          AND TYPE_NAME(c.system_type_id) = N'nvarchar'  AND c.max_length = 80   AND c.is_nullable = 0)
   OR (c.name = N'Scope'             AND TYPE_NAME(c.system_type_id) = N'nvarchar'  AND c.max_length = 80   AND c.is_nullable = 1)
   OR (c.name = N'ActorEmployeeId'   AND TYPE_NAME(c.system_type_id) = N'int'       AND c.is_nullable = 1)
   OR (c.name = N'SubjectEmployeeId' AND TYPE_NAME(c.system_type_id) = N'int'       AND c.is_nullable = 1)
   OR (c.name = N'Detail'            AND TYPE_NAME(c.system_type_id) = N'nvarchar'  AND c.max_length = 2000 AND c.is_nullable = 1)
   OR (c.name = N'Reason'            AND TYPE_NAME(c.system_type_id) = N'nvarchar'  AND c.max_length = 800  AND c.is_nullable = 1)
   OR (c.name = N'IpAddress'         AND TYPE_NAME(c.system_type_id) = N'nvarchar'  AND c.max_length = 128  AND c.is_nullable = 1))) <> 10
 OR (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.SecurityAuditLog')) <> 10
 OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_SecurityAuditLog_Company'
                AND parent_object_id = OBJECT_ID(N'dbo.SecurityAuditLog') AND is_disabled = 0 AND is_not_trusted = 0)
 OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SecurityAuditLog_Company_Time' AND object_id = OBJECT_ID(N'dbo.SecurityAuditLog'))
 OR NOT EXISTS (SELECT 1 FROM sys.triggers t JOIN sys.trigger_events e ON e.object_id = t.object_id
                WHERE t.name = N'TR_SecurityAuditLog_AppendOnly' AND t.parent_id = OBJECT_ID(N'dbo.SecurityAuditLog')
                  AND t.is_disabled = 0 AND e.type_desc = N'DELETE')
 OR NOT EXISTS (SELECT 1 FROM sys.triggers t JOIN sys.trigger_events e ON e.object_id = t.object_id
                WHERE t.name = N'TR_SecurityAuditLog_AppendOnly' AND t.parent_id = OBJECT_ID(N'dbo.SecurityAuditLog')
                  AND t.is_disabled = 0 AND e.type_desc = N'UPDATE')
 THROW 53121,'dbo.SecurityAuditLog does not match this slice (a column, the index, the check or the append-only trigger). Stop and look.',1;

COMMIT TRANSACTION;
PRINT N'security_audit_log: OK';
