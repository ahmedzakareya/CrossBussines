-- ACCOUNTING PHASE 1 — field-level audit log (ACCOUNTING-GAPS-BRIEF item 21): who changed which field of accounting master
-- data or a journal, from what, to what.
-- Additive and idempotent: safe to run more than once. Nothing existing is altered or dropped and no data is written.
--   AccountingFieldAudits (new): one row per changed property of a watched record (Operation 'U'), or per deleted record
--                        (Operation 'D'). Written by AccountingAuditInterceptor IN THE SAME SaveChanges BATCH as the change,
--                        so a rolled-back change leaves no audit row and a committed change always has one.
--                        No foreign key to the audited rows on purpose: the history of a deleted record must survive it.
--                        No foreign key to Employees either: the record outlives a removed employee.
--   AccountingFieldAuditIds (new): the SEQUENCE the IDs come from. EF reserves a block of 50 per round trip (HiLo), so an
--                        audit row needs no OUTPUT clause and no identity read-back. The increment MUST stay 50: EF hands
--                        out the 50 numbers after each value it reads, and a smaller increment here would hand the same
--                        number to two rows. The read-back below refuses any other increment.
--   RecordedAt (column): when the DATABASE saw the row. Not in the entity class, so EF never sends it and the default fills
--                        it; TR_AccountingFieldAudits_RecordedByServer (AFTER INSERT) refuses a row whose RecordedAt is more
--                        than 5 minutes from the server's clock (wide enough for a slow statement on a slow server, and still
--                        six orders of magnitude tighter than the ten years retention reads), so a hand-written INSERT cannot backdate it either.
--                        OccurredAt is when the application says the change happened (useful); RecordedAt is evidence, and
--                        it is the ONLY time the retention test below reads.
--   TR_AccountingFieldAudits_AppendOnly (new): an INSTEAD OF UPDATE, DELETE trigger. An UPDATE is always refused
--                        (THROW 51782): an audit trail that can be edited is not evidence. A DELETE is refused too, with one
--                        exception decided now rather than later (RETENTION): rows RECORDED MORE THAN TEN YEARS AGO may be deleted by a
--                        session that first declares itself the retention job, with
--                        EXEC sp_set_session_context N'cb.audit.prune', N'retention';
--                        Ten years is the longest period the commercial laws we serve ask books to be kept. A row younger
--                        than that cannot be removed by anyone through DML, flag or no flag. The flag is NOT a permission:
--                        any session that can DELETE can set it. It prevents an accident; the age test is the gate. The
--                        retention job clears the flag when it finishes.
--                        The model declares the trigger with HasTrigger.
-- WHAT THE TRIGGERS DO NOT STOP: TRUNCATE TABLE, DROP TABLE and DISABLE TRIGGER fire no trigger, and BULK INSERT / bcp
-- fire none unless FIRE_TRIGGERS is asked for (so a bulk load could bring its own RecordedAt). The guarantee is that no
-- row can be changed or removed one at a time through DML; a login with ALTER on the table can still wipe it.
-- MEASURED ON LIVE (TARGET's pre-flight, 2026-12-15): the application's own login is db_owner there. So the append-only
-- guarantee holds against the application's DML; it does NOT hold against the login the application uses, which can
-- disable these triggers or drop the table. Read this table as evidence with that in mind.
-- SIZE: values are capped at 4000 characters, the largest nvarchar kept in-row, so no LOB page is ever allocated. A value
-- that was cut is marked in its own column, ValueTruncated, never by a marker inside the text.
-- Blast radius: nothing reads or writes this table today. After the code ships, every SaveChanges that touches a watched
-- accounting entity also inserts into it; nothing updates it. No hosted service reads it.
-- RUN ON ONE CONNECTION with sqlcmd -I -b (XACT_ABORT rolls everything back on any failure, across the GO batches).
-- Ends with a read-back that THROWS 51783 if any object is missing, untrusted or disabled.
SET XACT_ABORT ON;
-- creating the table and its trigger takes schema locks only on the new objects: give up after 60 seconds anyway
SET LOCK_TIMEOUT 60000;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;
BEGIN TRANSACTION;

-- an object of this name but of another shape (a view, a synonym) would make every IF ... IS NULL below skip silently
IF OBJECT_ID('dbo.AccountingFieldAudits') IS NOT NULL AND OBJECT_ID('dbo.AccountingFieldAudits','U') IS NULL
 THROW 51781,'dbo.AccountingFieldAudits exists but is not a table. Stop and look.',1;
IF OBJECT_ID('dbo.AccountingFieldAuditIds') IS NOT NULL AND OBJECT_ID('dbo.AccountingFieldAuditIds','SO') IS NULL
 THROW 51781,'dbo.AccountingFieldAuditIds exists but is not a sequence. Stop and look.',1;

IF OBJECT_ID('dbo.AccountingFieldAuditIds','SO') IS NULL
 EXEC(N'CREATE SEQUENCE dbo.AccountingFieldAuditIds AS bigint START WITH 1 INCREMENT BY 50 NO CYCLE;');

IF OBJECT_ID('dbo.AccountingFieldAudits','U') IS NULL
CREATE TABLE dbo.AccountingFieldAudits (
  -- from the sequence, supplied by EF (HiLo); no default, so a row written outside EF must say where its ID came from
  [ID]              bigint NOT NULL CONSTRAINT PK_AccountingFieldAudits PRIMARY KEY,
  -- the audited record's own company. A row with no company would be evidence no company-filtered screen ever shows.
  [CompanyID]       int NOT NULL CONSTRAINT CK_AccountingFieldAudits_Company CHECK ([CompanyID] IS NOT NULL AND [CompanyID] > 0),
  [EntityType]      nvarchar(80) NOT NULL CONSTRAINT CK_AccountingFieldAudits_EntityType CHECK (LEN([EntityType]) > 0),
  [EntityId]        nvarchar(40) NOT NULL CONSTRAINT CK_AccountingFieldAudits_EntityId CHECK (LEN([EntityId]) > 0),
  [Property]        nvarchar(80) NOT NULL CONSTRAINT CK_AccountingFieldAudits_Property CHECK (LEN([Property]) > 0),
  [OldValue]        nvarchar(4000) NULL,
  [NewValue]        nvarchar(4000) NULL,
  -- 1 when OldValue or NewValue was cut at 4000 characters
  [ValueTruncated]  bit NOT NULL CONSTRAINT DF_AccountingFieldAudits_ValueTruncated DEFAULT (0),
  -- U = a field changed, D = the record was deleted. An insert is not audited: the row's own CreatedBy/CreatedAt say it.
  [Operation]       char(1) NOT NULL CONSTRAINT CK_AccountingFieldAudits_Operation CHECK ([Operation] IS NOT NULL AND [Operation] IN ('U','D')),
  -- the person, when there is a signed-in session; NULL for a hosted service, a seed or an import with no session
  [ActorEmployeeId] int NULL CONSTRAINT CK_AccountingFieldAudits_Actor CHECK ([ActorEmployeeId] IS NULL OR [ActorEmployeeId] > 0),
  -- where the change came from: 'web', 'system', 'depreciation-run', an AI act's name...
  [Source]          nvarchar(40) NOT NULL CONSTRAINT CK_AccountingFieldAudits_Source CHECK (LEN([Source]) > 0),
  -- set by the interceptor (UTC); the default covers a row written by hand
  [OccurredAt]      datetime2 NOT NULL CONSTRAINT DF_AccountingFieldAudits_OccurredAt DEFAULT (SYSUTCDATETIME()),
  -- set by the database only (see the header); the retention test reads this, never OccurredAt
  [RecordedAt]      datetime2 NOT NULL CONSTRAINT DF_AccountingFieldAudits_RecordedAt DEFAULT (SYSUTCDATETIME()),
  -- one per SaveChanges: groups the fields one save changed together
  [CorrelationId]   uniqueidentifier NOT NULL
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AccountingFieldAudits_Record' AND object_id = OBJECT_ID('dbo.AccountingFieldAudits'))
   AND COL_LENGTH(N'dbo.AccountingFieldAudits',N'CompanyID') IS NOT NULL AND COL_LENGTH(N'dbo.AccountingFieldAudits',N'EntityType') IS NOT NULL
   AND COL_LENGTH(N'dbo.AccountingFieldAudits',N'EntityId') IS NOT NULL AND COL_LENGTH(N'dbo.AccountingFieldAudits',N'OccurredAt') IS NOT NULL
 EXEC(N'CREATE INDEX IX_AccountingFieldAudits_Record ON dbo.AccountingFieldAudits ([CompanyID],[EntityType],[EntityId],[OccurredAt]);');
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AccountingFieldAudits_Company' AND object_id = OBJECT_ID('dbo.AccountingFieldAudits'))
   AND COL_LENGTH(N'dbo.AccountingFieldAudits',N'CompanyID') IS NOT NULL AND COL_LENGTH(N'dbo.AccountingFieldAudits',N'OccurredAt') IS NOT NULL
 EXEC(N'CREATE INDEX IX_AccountingFieldAudits_Company ON dbo.AccountingFieldAudits ([CompanyID],[OccurredAt]) INCLUDE ([EntityType],[ActorEmployeeId],[Source]);');
GO

-- append-only, enforced by the database and not only by the absence of a method; the one way out is retention
CREATE OR ALTER TRIGGER dbo.TR_AccountingFieldAudits_AppendOnly ON dbo.AccountingFieldAudits INSTEAD OF UPDATE, DELETE AS
BEGIN
 SET NOCOUNT ON;
 IF NOT EXISTS (SELECT 1 FROM deleted) RETURN;
 IF EXISTS (SELECT 1 FROM inserted)
  THROW 51782,'The accounting change log is append-only: a row cannot be changed.',1;
 IF ISNULL(CAST(SESSION_CONTEXT(N'cb.audit.prune') AS nvarchar(20)), N'') <> N'retention'
    OR EXISTS (SELECT 1 FROM deleted WHERE RecordedAt >= DATEADD(year, -10, SYSUTCDATETIME()))
  THROW 51782,'The accounting change log is append-only: only the retention job may delete, and only rows older than ten years.',1;
 -- an INSTEAD OF trigger does not fire again for its own statement on its own table
 DELETE a FROM dbo.AccountingFieldAudits a JOIN deleted d ON d.ID = a.ID;
END;
GO

-- RecordedAt is the server's word: a row that brings its own, other than now, is refused
CREATE OR ALTER TRIGGER dbo.TR_AccountingFieldAudits_RecordedByServer ON dbo.AccountingFieldAudits AFTER INSERT AS
BEGIN
 SET NOCOUNT ON;
 -- compared, not subtracted: DATEDIFF(second) overflows past 68 years and would refuse with the wrong error (535)
 IF EXISTS (SELECT 1 FROM inserted WHERE RecordedAt < DATEADD(minute, -5, SYSUTCDATETIME()) OR RecordedAt > DATEADD(minute, 5, SYSUTCDATETIME()))
  THROW 51784,'The accounting change log sets RecordedAt itself: a row cannot bring its own.',1;
END;
GO

-- READ-BACK: every column, constraint, index, the sequence and both triggers must exist, be trusted and be enabled.
DECLARE @miss TABLE (n nvarchar(300) NOT NULL);
INSERT @miss (n) SELECT N'AccountingFieldAudits.' + c.c
FROM (VALUES (N'ID'),(N'CompanyID'),(N'EntityType'),(N'EntityId'),(N'Property'),(N'OldValue'),(N'NewValue'),(N'ValueTruncated'),
             (N'Operation'),(N'ActorEmployeeId'),(N'Source'),(N'OccurredAt'),(N'RecordedAt'),(N'CorrelationId')) c(c)
WHERE COL_LENGTH(N'dbo.AccountingFieldAudits', c.c) IS NULL;
-- the column types the model maps to (max_length in bytes: nvarchar(4000) = 8000)
INSERT @miss (n) SELECT N'type ' + k.c
FROM (VALUES (N'ID',N'bigint',8),(N'CompanyID',N'int',4),(N'Operation',N'char',1),(N'ActorEmployeeId',N'int',4),(N'OccurredAt',N'datetime2',8),(N'RecordedAt',N'datetime2',8),
             (N'CorrelationId',N'uniqueidentifier',16),(N'OldValue',N'nvarchar',8000),(N'NewValue',N'nvarchar',8000),(N'ValueTruncated',N'bit',1)) k(c, t, len)
WHERE NOT EXISTS (SELECT 1 FROM sys.columns col JOIN sys.types ty ON ty.user_type_id = col.user_type_id
                  WHERE col.object_id = OBJECT_ID('dbo.AccountingFieldAudits') AND col.name = k.c AND ty.name = k.t AND col.max_length = k.len);
-- the ID comes from the sequence, so the column must NOT be an identity
IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.AccountingFieldAudits') AND name = N'ID' AND is_identity = 1)
  INSERT @miss (n) VALUES (N'ID is an identity (expected: from AccountingFieldAuditIds)');
IF NOT EXISTS (SELECT 1 FROM sys.sequences s JOIN sys.types ty ON ty.user_type_id = s.user_type_id
               WHERE s.object_id = OBJECT_ID('dbo.AccountingFieldAuditIds','SO') AND ty.name = N'bigint' AND CAST(s.increment AS bigint) = 50 AND s.is_cycling = 0)
  INSERT @miss (n) VALUES (N'AccountingFieldAuditIds (bigint, increment 50, no cycle)');
INSERT @miss (n) SELECT k.n
FROM (VALUES (N'CK_AccountingFieldAudits_Company'),(N'CK_AccountingFieldAudits_EntityType'),(N'CK_AccountingFieldAudits_EntityId'),
             (N'CK_AccountingFieldAudits_Property'),(N'CK_AccountingFieldAudits_Operation'),(N'CK_AccountingFieldAudits_Actor'),
             (N'CK_AccountingFieldAudits_Source')) k(n)
WHERE NOT EXISTS (SELECT 1 FROM sys.check_constraints cc WHERE cc.name = k.n AND cc.parent_object_id = OBJECT_ID('dbo.AccountingFieldAudits')
                  AND cc.is_disabled = 0 AND cc.is_not_trusted = 0);
INSERT @miss (n) SELECT k.n
FROM (VALUES (N'PK_AccountingFieldAudits'),(N'IX_AccountingFieldAudits_Record'),(N'IX_AccountingFieldAudits_Company')) k(n)
WHERE NOT EXISTS (SELECT 1 FROM sys.indexes i WHERE i.name = k.n AND i.object_id = OBJECT_ID('dbo.AccountingFieldAudits') AND i.is_disabled = 0);
INSERT @miss (n) SELECT k.n
FROM (VALUES (N'DF_AccountingFieldAudits_OccurredAt'),(N'DF_AccountingFieldAudits_RecordedAt'),(N'DF_AccountingFieldAudits_ValueTruncated')) k(n)
WHERE NOT EXISTS (SELECT 1 FROM sys.default_constraints d WHERE d.name = k.n AND d.parent_object_id = OBJECT_ID('dbo.AccountingFieldAudits'));
-- the trigger: present, enabled, INSTEAD OF, and firing on both UPDATE and DELETE, each pinned to this table
IF NOT EXISTS (SELECT 1 FROM sys.triggers t WHERE t.name = N'TR_AccountingFieldAudits_AppendOnly' AND t.parent_id = OBJECT_ID('dbo.AccountingFieldAudits')
               AND t.is_disabled = 0 AND t.is_instead_of_trigger = 1)
  INSERT @miss (n) VALUES (N'TR_AccountingFieldAudits_AppendOnly');
INSERT @miss (n) SELECT N'TR_AccountingFieldAudits_AppendOnly on ' + k.e
FROM (VALUES (N'UPDATE'),(N'DELETE')) k(e)
WHERE NOT EXISTS (SELECT 1 FROM sys.trigger_events te JOIN sys.triggers t ON t.object_id = te.object_id
                  WHERE t.name = N'TR_AccountingFieldAudits_AppendOnly' AND t.parent_id = OBJECT_ID('dbo.AccountingFieldAudits')
                    AND te.type_desc = k.e);
IF NOT EXISTS (SELECT 1 FROM sys.triggers t JOIN sys.trigger_events te ON te.object_id = t.object_id
               WHERE t.name = N'TR_AccountingFieldAudits_RecordedByServer' AND t.parent_id = OBJECT_ID('dbo.AccountingFieldAudits')
                 AND t.is_disabled = 0 AND t.is_instead_of_trigger = 0 AND te.type_desc = N'INSERT')
  INSERT @miss (n) VALUES (N'TR_AccountingFieldAudits_RecordedByServer (AFTER INSERT)');
IF (SELECT COUNT(*) FROM @miss) > 0
BEGIN
  DECLARE @msg nvarchar(2048) = LEFT(N'SQL-93 read-back failed, missing or untrusted: '
    + (SELECT n + N' ' FROM @miss FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 2048);
  THROW 51783, @msg, 1;
END

COMMIT TRANSACTION;
