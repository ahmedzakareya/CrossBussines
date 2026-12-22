-- Hospital SQL-124 - remote exam sessions (owner request 2026-12-22: "a consultant in Germany examines a patient here
-- in Kuwait, using our devices over our own calls, and the results stay with us"). A live exam held over the hospital's
-- own video call on a LIVE external-consult grant: the hospital side shares the room camera, the device computer's
-- screen, the device's video output and a digital stethoscope; the consultant joins from the consultant portal. The
-- picture and the sound go peer to peer and are never stored; only the session and its set-up messages are.
--   dbo.HospitalConsultSessions        one exam on one grant: started by whom and when, when the consultant joined,
--                                      when and why it ended (the doctor, or the access ended under it)
--   dbo.HospitalConsultSessionSignals  the call's set-up messages between the two sides (offer, answer, candidates,
--                                      the names of the hospital's streams)
-- At most one LIVE session per grant (a filtered unique index). Additive and idempotent: a re-run adds nothing that
-- exists. No data is written.
-- RUN with sqlcmd -I -b on ONE connection (XACT_ABORT). A read-back raises 52701 on any difference.
-- DEPLOY ORDER: after hospital_external_consult.sql (SQL-116), and BEFORE the code that maps these tables.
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

IF OBJECT_ID('dbo.HospitalConsultGrants','U') IS NULL OR OBJECT_ID('dbo.Employee','U') IS NULL
    THROW 52700, 'Run the external consultants slice (hospital_external_consult.sql, SQL-116) first.', 1;

IF OBJECT_ID(N'dbo.HospitalConsultSessions', N'U') IS NULL
    CREATE TABLE dbo.HospitalConsultSessions (
        ID                  int IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalConsultSessions PRIMARY KEY,
        CompanyId           int           NOT NULL CONSTRAINT CK_HospitalConsultSessions_Company CHECK (CompanyId > 0),
        GrantId             int           NOT NULL CONSTRAINT FK_HospitalConsultSessions_Grant REFERENCES dbo.HospitalConsultGrants(ID),
        Status              nvarchar(10)  NOT NULL CONSTRAINT DF_HospitalConsultSessions_Status DEFAULT N'Live'
                            CONSTRAINT CK_HospitalConsultSessions_Status CHECK (Status IN (N'Live', N'Ended')),
        StartedAt           datetime2     NOT NULL,
        StartedByEmployeeId int           NOT NULL CONSTRAINT FK_HospitalConsultSessions_StartedBy REFERENCES dbo.Employee(ID),
        ConsultantJoinedAt  datetime2     NULL,
        EndedAt             datetime2     NULL,
        EndedByEmployeeId   int           NULL CONSTRAINT FK_HospitalConsultSessions_EndedBy REFERENCES dbo.Employee(ID),
        EndReason           nvarchar(10)  NULL CONSTRAINT CK_HospitalConsultSessions_EndReason CHECK (EndReason IS NULL OR EndReason IN (N'doctor', N'access')),
        CONSTRAINT CK_HospitalConsultSessions_End CHECK ((Status = N'Live' AND EndedAt IS NULL AND EndReason IS NULL AND EndedByEmployeeId IS NULL)
                                                      OR (Status = N'Ended' AND EndedAt IS NOT NULL AND EndReason IS NOT NULL))
    );
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_HospitalConsultSessions_LiveGrant' AND object_id = OBJECT_ID(N'dbo.HospitalConsultSessions'))
    CREATE UNIQUE INDEX UX_HospitalConsultSessions_LiveGrant ON dbo.HospitalConsultSessions (CompanyId, GrantId) WHERE Status = N'Live';

IF OBJECT_ID(N'dbo.HospitalConsultSessionSignals', N'U') IS NULL
    CREATE TABLE dbo.HospitalConsultSessionSignals (
        ID          bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalConsultSessionSignals PRIMARY KEY,
        CompanyId   int             NOT NULL CONSTRAINT CK_HospitalConsultSessionSignals_Company CHECK (CompanyId > 0),
        SessionId   int             NOT NULL CONSTRAINT FK_HospitalConsultSessionSignals_Session REFERENCES dbo.HospitalConsultSessions(ID),
        FromSide    nvarchar(1)     NOT NULL CONSTRAINT CK_HospitalConsultSessionSignals_Side CHECK (FromSide IN (N'D', N'C')),
        Kind        nvarchar(10)    NOT NULL CONSTRAINT CK_HospitalConsultSessionSignals_Kind CHECK (Kind IN (N'hello', N'offer', N'answer', N'ice', N'tracks', N'bye')),
        Payload     nvarchar(max)   NULL CONSTRAINT CK_HospitalConsultSessionSignals_Payload CHECK (Payload IS NULL OR LEN(Payload) <= 20000),
        At          datetime2       NOT NULL
    );
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_HospitalConsultSessionSignals_Session' AND object_id = OBJECT_ID(N'dbo.HospitalConsultSessionSignals'))
    CREATE INDEX IX_HospitalConsultSessionSignals_Session ON dbo.HospitalConsultSessionSignals (CompanyId, SessionId, ID);
GO

IF OBJECT_ID(N'dbo.HospitalConsultSessions', N'U') IS NULL OR OBJECT_ID(N'dbo.HospitalConsultSessionSignals', N'U') IS NULL
 OR (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.HospitalConsultSessions')) <> 10
 OR (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.HospitalConsultSessionSignals')) <> 7
 OR (SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id IN (OBJECT_ID(N'dbo.HospitalConsultSessions'), OBJECT_ID(N'dbo.HospitalConsultSessionSignals'))
       AND is_disabled = 0 AND is_not_trusted = 0) <> 4
 OR (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id IN (OBJECT_ID(N'dbo.HospitalConsultSessions'), OBJECT_ID(N'dbo.HospitalConsultSessionSignals'))
       AND is_disabled = 0 AND is_not_trusted = 0) <> 8
 OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_HospitalConsultSessions_LiveGrant' AND object_id = OBJECT_ID(N'dbo.HospitalConsultSessions')
       AND is_unique = 1 AND has_filter = 1)
 OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_HospitalConsultSessionSignals_Session' AND object_id = OBJECT_ID(N'dbo.HospitalConsultSessionSignals'))
    THROW 52701, 'The remote exam tables do not match this slice (a table, a column, a key, a check or an index). Stop and look.', 1;

COMMIT TRANSACTION;
PRINT N'hospital_consult_exam_sessions: OK';
