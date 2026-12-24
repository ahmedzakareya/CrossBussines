-- ==========================================================================================
-- Hospital SQL-155 - the early-warning response (Primary 2026-12-25, item 1 of the hospital backlog): an early-warning
-- alert (NEWS2, PEWS, MEOWS) is kept until someone answers it with a clinical act, and sent up the line when nobody
-- does; a score that keeps rising without crossing a threshold raises its own alert. Both are company settings,
-- off by default: with no settings row the hospital works exactly as before.
--
--   HospitalEwsAlerts     one row per kept alert: the set and the task that raised it, its scale and kind, the time it
--                         must be answered by, the answer (nurse or doctor, with a note) and the two escalation steps
--   HospitalEwsSettings   one row per company: the two switches and their minutes and hours
--
-- Idempotent. No data written. No earlier table changes.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalObservations','U') IS NULL OR OBJECT_ID('dbo.HospitalNursingTasks','U') IS NULL
   OR COL_LENGTH('dbo.HospitalObservations','Scale') IS NULL OR COL_LENGTH('dbo.HospitalObservations','MeowsYellow') IS NULL
    THROW 53580, 'Run the nursing slices and SQL-144 (the early warning scale) first.', 1;

IF OBJECT_ID('dbo.HospitalEwsAlerts','U') IS NULL
    CREATE TABLE dbo.HospitalEwsAlerts (
        ID                     int IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalEwsAlerts PRIMARY KEY,
        CompanyId              int NOT NULL,
        AdmissionId            int NOT NULL,
        PatientId              int NOT NULL,
        ObservationId          int NOT NULL,
        TaskId                 int NULL,
        Scale                  nvarchar(8) NOT NULL,
        Kind                   nvarchar(10) NOT NULL,
        Risk                   nvarchar(12) NULL,
        FromScore              int NULL,
        ToScore                int NULL,
        RaisedAt               datetime2 NOT NULL,
        ResponseDueAt          datetime2 NOT NULL,
        AnsweredAt             datetime2 NULL,
        AnsweredByEmployeeId   int NULL,
        AnswerKind             nvarchar(8) NULL,
        AnswerNote             nvarchar(500) NULL,
        EscalatedAt            datetime2 NULL,
        EscalatedToEmployeeId  int NULL,
        OnCallAt               datetime2 NULL,
        OnCallEmployeeId       int NULL
    );

IF OBJECT_ID('dbo.FK_HospitalEwsAlerts_Admission','F') IS NULL
    ALTER TABLE dbo.HospitalEwsAlerts WITH CHECK ADD CONSTRAINT FK_HospitalEwsAlerts_Admission FOREIGN KEY (AdmissionId) REFERENCES dbo.HospitalAdmissions (ID);
IF OBJECT_ID('dbo.FK_HospitalEwsAlerts_Patient','F') IS NULL
    ALTER TABLE dbo.HospitalEwsAlerts WITH CHECK ADD CONSTRAINT FK_HospitalEwsAlerts_Patient FOREIGN KEY (PatientId) REFERENCES dbo.HospitalPatients (ID);
IF OBJECT_ID('dbo.FK_HospitalEwsAlerts_Observation','F') IS NULL
    ALTER TABLE dbo.HospitalEwsAlerts WITH CHECK ADD CONSTRAINT FK_HospitalEwsAlerts_Observation FOREIGN KEY (ObservationId) REFERENCES dbo.HospitalObservations (ID);
IF OBJECT_ID('dbo.FK_HospitalEwsAlerts_Task','F') IS NULL
    ALTER TABLE dbo.HospitalEwsAlerts WITH CHECK ADD CONSTRAINT FK_HospitalEwsAlerts_Task FOREIGN KEY (TaskId) REFERENCES dbo.HospitalNursingTasks (ID);

IF OBJECT_ID('dbo.CK_HospitalEwsAlerts_Kind','C') IS NULL
    ALTER TABLE dbo.HospitalEwsAlerts WITH CHECK ADD CONSTRAINT CK_HospitalEwsAlerts_Kind CHECK (Kind IN (N'Threshold', N'Trend') AND Scale IN (N'NEWS2', N'PEWS', N'MEOWS'));
-- an answer is whole or absent: its time, its kind (nurse or doctor) and a note, never part of them
IF OBJECT_ID('dbo.CK_HospitalEwsAlerts_Answer','C') IS NULL
    ALTER TABLE dbo.HospitalEwsAlerts WITH CHECK ADD CONSTRAINT CK_HospitalEwsAlerts_Answer CHECK (
        (AnsweredAt IS NULL AND AnswerKind IS NULL AND AnswerNote IS NULL)
        OR (AnsweredAt IS NOT NULL AND AnswerKind IS NOT NULL AND AnswerNote IS NOT NULL AND AnswerKind IN (N'Nurse', N'Doctor') AND LEN(AnswerNote) > 0));
IF OBJECT_ID('dbo.CK_HospitalEwsAlerts_Due','C') IS NULL
    ALTER TABLE dbo.HospitalEwsAlerts WITH CHECK ADD CONSTRAINT CK_HospitalEwsAlerts_Due CHECK (ResponseDueAt >= RaisedAt);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_HospitalEwsAlerts_CompanyId_AdmissionId_Scale' AND object_id = OBJECT_ID('dbo.HospitalEwsAlerts'))
    EXEC(N'CREATE INDEX IX_HospitalEwsAlerts_CompanyId_AdmissionId_Scale ON dbo.HospitalEwsAlerts (CompanyId, AdmissionId, Scale) WHERE AnsweredAt IS NULL;');
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_HospitalEwsAlerts_CompanyId_ResponseDueAt' AND object_id = OBJECT_ID('dbo.HospitalEwsAlerts'))
    EXEC(N'CREATE INDEX IX_HospitalEwsAlerts_CompanyId_ResponseDueAt ON dbo.HospitalEwsAlerts (CompanyId, ResponseDueAt) WHERE AnsweredAt IS NULL;');
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_HospitalEwsAlerts_CompanyId_RaisedAt' AND object_id = OBJECT_ID('dbo.HospitalEwsAlerts'))
    CREATE INDEX IX_HospitalEwsAlerts_CompanyId_RaisedAt ON dbo.HospitalEwsAlerts (CompanyId, RaisedAt);
-- one alert per task: a task is answered once
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_HospitalEwsAlerts_TaskId' AND object_id = OBJECT_ID('dbo.HospitalEwsAlerts'))
    EXEC(N'CREATE UNIQUE INDEX IX_HospitalEwsAlerts_TaskId ON dbo.HospitalEwsAlerts (TaskId) WHERE TaskId IS NOT NULL;');

IF OBJECT_ID('dbo.HospitalEwsSettings','U') IS NULL
    CREATE TABLE dbo.HospitalEwsSettings (
        CompanyId              int NOT NULL CONSTRAINT PK_HospitalEwsSettings PRIMARY KEY,
        TrackResponse          bit NOT NULL CONSTRAINT DF_HospitalEwsSettings_Track DEFAULT (0),
        TrendOn                bit NOT NULL CONSTRAINT DF_HospitalEwsSettings_Trend DEFAULT (0),
        TrendRise              int NOT NULL CONSTRAINT DF_HospitalEwsSettings_Rise DEFAULT (2),
        TrendHours             int NOT NULL CONSTRAINT DF_HospitalEwsSettings_Hours DEFAULT (12),
        MinutesHigh            int NOT NULL CONSTRAINT DF_HospitalEwsSettings_High DEFAULT (15),
        MinutesMedium          int NOT NULL CONSTRAINT DF_HospitalEwsSettings_Medium DEFAULT (30),
        MinutesLow             int NOT NULL CONSTRAINT DF_HospitalEwsSettings_Low DEFAULT (60),
        MinutesTrend           int NOT NULL CONSTRAINT DF_HospitalEwsSettings_TrendMin DEFAULT (60),
        OnCallAfterMinutes     int NOT NULL CONSTRAINT DF_HospitalEwsSettings_OnCall DEFAULT (15),
        UpdatedAt              datetime2 NOT NULL,
        UpdatedByEmployeeId    int NULL
    );

-- the same ranges the screen refuses in red
IF OBJECT_ID('dbo.CK_HospitalEwsSettings_Ranges','C') IS NULL
    ALTER TABLE dbo.HospitalEwsSettings WITH CHECK ADD CONSTRAINT CK_HospitalEwsSettings_Ranges CHECK (
        TrendRise BETWEEN 1 AND 10 AND TrendHours BETWEEN 1 AND 48
        AND MinutesHigh BETWEEN 5 AND 240 AND MinutesMedium BETWEEN 5 AND 240 AND MinutesLow BETWEEN 5 AND 240
        AND MinutesTrend BETWEEN 5 AND 240 AND OnCallAfterMinutes BETWEEN 5 AND 240);

-- read back: both tables, their columns, four trusted keys, four trusted checks, four indexes (three filtered)
IF (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalEwsAlerts')) <> 21
   OR (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalEwsSettings')) <> 12
   OR (SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID('dbo.HospitalEwsAlerts') AND is_not_trusted = 0 AND is_disabled = 0
        AND name IN ('FK_HospitalEwsAlerts_Admission','FK_HospitalEwsAlerts_Patient','FK_HospitalEwsAlerts_Observation','FK_HospitalEwsAlerts_Task')) <> 4
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE is_not_trusted = 0 AND is_disabled = 0
        AND name IN ('CK_HospitalEwsAlerts_Kind','CK_HospitalEwsAlerts_Answer','CK_HospitalEwsAlerts_Due','CK_HospitalEwsSettings_Ranges')) <> 4
   OR (SELECT COUNT(*) FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalEwsAlerts') AND has_filter = 1
        AND name IN ('IX_HospitalEwsAlerts_CompanyId_AdmissionId_Scale','IX_HospitalEwsAlerts_CompanyId_ResponseDueAt','IX_HospitalEwsAlerts_TaskId')) <> 3
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalEwsAlerts') AND name = 'IX_HospitalEwsAlerts_TaskId' AND is_unique = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalEwsAlerts') AND name = 'IX_HospitalEwsAlerts_CompanyId_RaisedAt')
   OR (SELECT COUNT(*) FROM sys.default_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalEwsSettings')) <> 9
    THROW 53581, 'hospital_ews_response.sql did not read back as written.', 1;

COMMIT TRANSACTION;
