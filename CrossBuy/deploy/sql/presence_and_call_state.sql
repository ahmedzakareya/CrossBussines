-- ==========================================================================================
-- Communication SQL-186 - presence and call state in SQL (gap §3 P0.3, Primary 2026-12-26). Who is connected, who is
-- in a call and which connection carries each side of a call were kept in the memory of the one running process: a
-- restart forgot them all (everyone "off" until they reloaded, a call "busy" for ever or ended by a guess), and a
-- second process could never know them. They now live in rows; the process only routes messages.
--
--   PresenceInstances              one running process (IRuntimeInstanceInfo.InstanceId, new at every start) and its
--                                  lease: LastBeatAt touched every 20 s; a process silent for 90 s, or with StoppedAt
--                                  set, is dead and its connections go with it
--   PresenceConnections            one open hub connection: company, employee, hub ('chat' | 'calls'), the app or a
--                                  browser, the process carrying it; inserted on connect, deleted on disconnect, and
--                                  LastSeenAt touched for ALL of a process's rows by ONE set-based UPDATE per beat
--   HospitalCalls                  + CallerConnectionId, CalleeConnectionId (the connection carrying each side),
--                                  + CallerAwayAt, CalleeAwayAt (since when that side has had no connection: the call
--                                  ends at that moment once it passes 90 s, unless the side comes back)
--   HospitalCallParticipants       + ConnectionId, AwayAt (the same, for each member of a group call)
--
-- NO DATA WRITTEN: new tables start empty, new columns NULL (a call answered before this slice has no connection on
-- record; the heartbeat takes its sides as away from the first beat, and a tab that resumes it takes its place).
-- Idempotent. Needs hospital_h176_calls.sql (HospitalCalls) and hospital_h176_group_calls.sql (HospitalCallParticipants) first.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalCalls','U') IS NULL OR OBJECT_ID('dbo.HospitalCallParticipants','U') IS NULL
    THROW 53861, 'Run the hospital calls slices first: dbo.HospitalCalls or dbo.HospitalCallParticipants does not exist.', 1;

IF OBJECT_ID('dbo.PresenceInstances','U') IS NULL
    CREATE TABLE dbo.PresenceInstances (
        InstanceId   uniqueidentifier NOT NULL CONSTRAINT PK_PresenceInstances PRIMARY KEY,
        Machine      nvarchar(100)    NOT NULL,
        StartedAt    datetime2        NOT NULL,
        LastBeatAt   datetime2        NOT NULL,
        StoppedAt    datetime2        NULL
    );

IF OBJECT_ID('dbo.PresenceConnections','U') IS NULL
    CREATE TABLE dbo.PresenceConnections (
        ConnectionId nvarchar(100)    NOT NULL CONSTRAINT PK_PresenceConnections PRIMARY KEY,
        CompanyId    int              NOT NULL,
        EmployeeId   int              NOT NULL,
        Hub          nvarchar(10)     NOT NULL CONSTRAINT CK_PresenceConnections_Hub CHECK (Hub IN (N'chat', N'calls')),
        IsApp        bit              NOT NULL,
        InstanceId   uniqueidentifier NOT NULL,
        ConnectedAt  datetime2        NOT NULL,
        LastSeenAt   datetime2        NOT NULL
    );

-- a company's snapshot reads its fresh rows; a person's "another connection?" reads theirs
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_PresenceConnections_Person' AND object_id = OBJECT_ID('dbo.PresenceConnections'))
    EXEC(N'CREATE INDEX IX_PresenceConnections_Person ON dbo.PresenceConnections (CompanyId, EmployeeId) INCLUDE (Hub, IsApp, LastSeenAt)');
-- a process's beat touches all its rows; retiring a dead process finds them
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_PresenceConnections_Instance' AND object_id = OBJECT_ID('dbo.PresenceConnections'))
    EXEC(N'CREATE INDEX IX_PresenceConnections_Instance ON dbo.PresenceConnections (InstanceId)');

IF COL_LENGTH('dbo.HospitalCalls', 'CallerConnectionId') IS NULL ALTER TABLE dbo.HospitalCalls ADD CallerConnectionId nvarchar(100) NULL;
IF COL_LENGTH('dbo.HospitalCalls', 'CalleeConnectionId') IS NULL ALTER TABLE dbo.HospitalCalls ADD CalleeConnectionId nvarchar(100) NULL;
IF COL_LENGTH('dbo.HospitalCalls', 'CallerAwayAt') IS NULL ALTER TABLE dbo.HospitalCalls ADD CallerAwayAt datetime2 NULL;
IF COL_LENGTH('dbo.HospitalCalls', 'CalleeAwayAt') IS NULL ALTER TABLE dbo.HospitalCalls ADD CalleeAwayAt datetime2 NULL;
IF COL_LENGTH('dbo.HospitalCallParticipants', 'ConnectionId') IS NULL ALTER TABLE dbo.HospitalCallParticipants ADD ConnectionId nvarchar(100) NULL;
IF COL_LENGTH('dbo.HospitalCallParticipants', 'AwayAt') IS NULL ALTER TABLE dbo.HospitalCallParticipants ADD AwayAt datetime2 NULL;

-- read back: both tables with their keys and check, both indexes, the six columns as written
IF NOT EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = 'PK_PresenceInstances' AND parent_object_id = OBJECT_ID('dbo.PresenceInstances') AND type = 'PK')
   OR NOT EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = 'PK_PresenceConnections' AND parent_object_id = OBJECT_ID('dbo.PresenceConnections') AND type = 'PK')
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_PresenceConnections_Hub' AND parent_object_id = OBJECT_ID('dbo.PresenceConnections') AND is_disabled = 0 AND is_not_trusted = 0)
   OR (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.PresenceInstances')) <> 5
   OR (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.PresenceConnections')) <> 8
    THROW 53862, 'presence_and_call_state.sql: the presence tables did not read back as written.', 1;

IF NOT EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.indexes i ON i.object_id = ic.object_id AND i.index_id = ic.index_id
               WHERE i.object_id = OBJECT_ID('dbo.PresenceConnections') AND i.name = 'IX_PresenceConnections_Person' AND ic.key_ordinal = 1
               AND COL_NAME(ic.object_id, ic.column_id) = 'CompanyId' AND i.is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.indexes i ON i.object_id = ic.object_id AND i.index_id = ic.index_id
               WHERE i.object_id = OBJECT_ID('dbo.PresenceConnections') AND i.name = 'IX_PresenceConnections_Instance' AND ic.key_ordinal = 1
               AND COL_NAME(ic.object_id, ic.column_id) = 'InstanceId' AND i.is_disabled = 0)
   OR (SELECT COUNT(*) FROM sys.columns WHERE is_nullable = 1 AND (
           (object_id = OBJECT_ID('dbo.HospitalCalls') AND ((name IN ('CallerConnectionId','CalleeConnectionId') AND system_type_id = TYPE_ID('nvarchar') AND max_length = 200)
                                                         OR (name IN ('CallerAwayAt','CalleeAwayAt') AND system_type_id = TYPE_ID('datetime2'))))
        OR (object_id = OBJECT_ID('dbo.HospitalCallParticipants') AND ((name = 'ConnectionId' AND system_type_id = TYPE_ID('nvarchar') AND max_length = 200)
                                                         OR (name = 'AwayAt' AND system_type_id = TYPE_ID('datetime2')))))) <> 6
    THROW 53863, 'presence_and_call_state.sql: the indexes or the call columns did not read back as written.', 1;

COMMIT TRANSACTION;
