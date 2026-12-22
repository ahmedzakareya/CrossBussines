-- Hospital SQL-133 - the emergency visit's note and bill, and the ward's diagnosis history (hospital batch 2b).
-- WHY: an ER visit had no encounter, so a doctor could not write or sign a visit note there and nothing was billed;
-- and a stay's working diagnosis could only be typed at admission, never corrected with a record of the change.
-- ONE column added, ONE table created; no row is written, no trigger is created, nothing is dropped.
--   dbo.HospitalErVisits.AppointmentId   int NULL, FK to dbo.HospitalAppointments(ID); at most one visit per
--       appointment (filtered unique index). The code sets it once, when a doctor first has a known patient past the
--       waiting room: the appointment's encounter is the visit note; signing it bills the visit.
--   dbo.HospitalAdmissionDiagnosisChanges  every change to dbo.HospitalAdmissions.Diagnosis: before, after, why, who,
--       when. FK to dbo.HospitalAdmissions(ID). A CHECK refuses a row whose before and after are the same text.
-- Additive and idempotent: a re-run creates nothing that exists and changes nothing.
-- RUN with sqlcmd -I -b on ONE connection (QUOTED_IDENTIFIER ON for the filtered index; XACT_ABORT rolls everything
-- back on any failure). Statements that name the new column run through EXEC: a batch that adds a column cannot
-- compile a later statement that names it. A COLUMN CENSUS then a read-back THROW 52786 if any name, type, length,
-- nullability, key, check or index differs, or if the new table carries a column this slice does not know.
-- It REPORTS (never refuses) every DISABLED trigger on the two tables it points to, before any THROW.
-- DEPLOY ORDER: this slice BEFORE the code that maps the column and the table (the code reads both on every ER board
-- load and on every diagnosis window).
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

-- report, never refuse: a disabled guard on a table this slice points to. FIRST, before any THROW.
DECLARE @t sysname, @p sysname;
DECLARE dis CURSOR LOCAL FAST_FORWARD FOR
 SELECT name, OBJECT_NAME(parent_id) FROM sys.triggers WHERE is_disabled = 1
   AND parent_id IN (OBJECT_ID('dbo.HospitalErVisits'), OBJECT_ID('dbo.HospitalAdmissions'), OBJECT_ID('dbo.HospitalAppointments'));
OPEN dis; FETCH NEXT FROM dis INTO @t, @p;
WHILE @@FETCH_STATUS = 0
BEGIN
  PRINT CONCAT(N'NOTE: trigger ', @t, N' on dbo.', @p, N' is DISABLED. This slice does not change it; report it.');
  FETCH NEXT FROM dis INTO @t, @p;
END
CLOSE dis; DEALLOCATE dis;

IF OBJECT_ID('dbo.HospitalErVisits','U') IS NULL OR OBJECT_ID('dbo.HospitalAppointments','U') IS NULL OR OBJECT_ID('dbo.HospitalAdmissions','U') IS NULL
   OR COL_LENGTH('dbo.HospitalAppointments','ID') IS NULL OR COL_LENGTH('dbo.HospitalAdmissions','ID') IS NULL OR COL_LENGTH('dbo.HospitalAdmissions','Diagnosis') IS NULL
 THROW 52780,'dbo.HospitalErVisits, dbo.HospitalAppointments or dbo.HospitalAdmissions (ID, Diagnosis) is missing. Run the hospital slices (h3, h4, h13) first; stop and look.',1;
-- a column of this name that is not a nullable int is not ours to reinterpret
IF COL_LENGTH('dbo.HospitalErVisits','AppointmentId') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalErVisits') AND name = N'AppointmentId' AND TYPE_NAME(user_type_id) = N'int' AND is_nullable = 1)
 THROW 52781,'dbo.HospitalErVisits.AppointmentId already exists with another type or nullability. Stop and look.',1;
IF OBJECT_ID('dbo.HospitalAdmissionDiagnosisChanges','U') IS NOT NULL
   AND (COL_LENGTH('dbo.HospitalAdmissionDiagnosisChanges','AdmissionId') IS NULL OR COL_LENGTH('dbo.HospitalAdmissionDiagnosisChanges','NewDiagnosis') IS NULL)
 THROW 52782,'A dbo.HospitalAdmissionDiagnosisChanges table already exists with another shape. Stop and look.',1;

IF COL_LENGTH('dbo.HospitalErVisits','AppointmentId') IS NULL
 ALTER TABLE dbo.HospitalErVisits ADD [AppointmentId] int NULL;

-- an integrity key must refuse loudly over existing rows: two visits on one appointment, or a visit on an appointment
-- that does not exist, stop the slice with the count instead of failing inside CREATE INDEX / ADD CONSTRAINT
DECLARE @dups int, @orphans int;
EXEC sp_executesql N'SELECT @d = COUNT(*) FROM (SELECT AppointmentId FROM dbo.HospitalErVisits WHERE AppointmentId IS NOT NULL GROUP BY AppointmentId HAVING COUNT(*) > 1) x;
  SELECT @o = COUNT(*) FROM dbo.HospitalErVisits v WHERE v.AppointmentId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.HospitalAppointments a WHERE a.ID = v.AppointmentId);',
  N'@d int OUTPUT, @o int OUTPUT', @d = @dups OUTPUT, @o = @orphans OUTPUT;
IF @dups <> 0
BEGIN
  DECLARE @dmsg nvarchar(200) = CONCAT(N'dbo.HospitalErVisits has ', @dups, N' appointment(s) shared by more than one visit. Rolled back; stop and look.');
  THROW 52783, @dmsg, 1;
END
IF @orphans <> 0
BEGIN
  DECLARE @omsg nvarchar(200) = CONCAT(N'dbo.HospitalErVisits has ', @orphans, N' visit(s) on an appointment that does not exist. Rolled back; stop and look.');
  THROW 52784, @omsg, 1;
END

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_HospitalErVisits_Appointment' AND parent_object_id = OBJECT_ID('dbo.HospitalErVisits'))
 EXEC(N'ALTER TABLE dbo.HospitalErVisits WITH CHECK ADD CONSTRAINT FK_HospitalErVisits_Appointment FOREIGN KEY ([AppointmentId]) REFERENCES dbo.HospitalAppointments ([ID]);');
-- one visit per appointment: a filtered unique index cannot be raced, a check-then-update can
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_HospitalErVisits_Appointment' AND object_id = OBJECT_ID('dbo.HospitalErVisits'))
 EXEC(N'CREATE UNIQUE INDEX UX_HospitalErVisits_Appointment ON dbo.HospitalErVisits ([AppointmentId]) WHERE [AppointmentId] IS NOT NULL;');

IF OBJECT_ID('dbo.HospitalAdmissionDiagnosisChanges','U') IS NULL
CREATE TABLE dbo.HospitalAdmissionDiagnosisChanges (
  [ID]                  int IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalAdmissionDiagnosisChanges PRIMARY KEY,
  [CompanyId]           int NOT NULL,
  [AdmissionId]         int NOT NULL CONSTRAINT FK_HospitalAdmissionDxChanges_Admission REFERENCES dbo.HospitalAdmissions ([ID]),
  [OldDiagnosis]        nvarchar(400) NULL,
  [NewDiagnosis]        nvarchar(400) NOT NULL,
  [Reason]              nvarchar(300) NULL,
  [ChangedAt]           datetime2(7) NOT NULL,
  [ChangedByEmployeeId] int NULL,
  -- saving the same text is not a change (the service refuses it first; this is the floor under it)
  CONSTRAINT CK_HospitalAdmissionDxChanges_Changed CHECK (ISNULL([OldDiagnosis], N'') <> [NewDiagnosis])
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_HospitalAdmissionDxChanges_Admission' AND object_id = OBJECT_ID('dbo.HospitalAdmissionDiagnosisChanges'))
 CREATE INDEX IX_HospitalAdmissionDxChanges_Admission ON dbo.HospitalAdmissionDiagnosisChanges ([CompanyId], [AdmissionId]);

-- column census: the added column and every column of the new table, by name, type, length (bytes) and nullability
DECLARE @census TABLE (tbl sysname, col sysname, typ sysname, len_ int, nul bit);
INSERT INTO @census (tbl, col, typ, len_, nul) VALUES
  (N'HospitalErVisits',N'AppointmentId',N'int',-1,1),
  (N'HospitalAdmissionDiagnosisChanges',N'ID',N'int',-1,0),
  (N'HospitalAdmissionDiagnosisChanges',N'CompanyId',N'int',-1,0),
  (N'HospitalAdmissionDiagnosisChanges',N'AdmissionId',N'int',-1,0),
  (N'HospitalAdmissionDiagnosisChanges',N'OldDiagnosis',N'nvarchar',800,1),
  (N'HospitalAdmissionDiagnosisChanges',N'NewDiagnosis',N'nvarchar',800,0),
  (N'HospitalAdmissionDiagnosisChanges',N'Reason',N'nvarchar',600,1),
  (N'HospitalAdmissionDiagnosisChanges',N'ChangedAt',N'datetime2',-1,0),
  (N'HospitalAdmissionDiagnosisChanges',N'ChangedByEmployeeId',N'int',-1,1);
DECLARE @matched int = (SELECT COUNT(*) FROM @census e JOIN sys.columns c ON c.object_id = OBJECT_ID(N'dbo.' + e.tbl) AND c.name = e.col
   AND TYPE_NAME(c.user_type_id) = e.typ AND c.is_nullable = e.nul AND (e.len_ = -1 OR c.max_length = e.len_));
DECLARE @extra int = (SELECT COUNT(*) FROM sys.columns c WHERE c.object_id = OBJECT_ID('dbo.HospitalAdmissionDiagnosisChanges')
   AND NOT EXISTS (SELECT 1 FROM @census e WHERE e.tbl = N'HospitalAdmissionDiagnosisChanges' AND e.col = c.name));
IF @extra <> 0
BEGIN
  DECLARE @xmsg nvarchar(200) = CONCAT(N'Diagnosis-change census found ', @extra, N' column(s) this slice does not know. Rolled back; stop and look.');
  THROW 52785, @xmsg, 1;
END

-- read-back
DECLARE @ok int = 0;
SELECT @ok =
   (SELECT COUNT(*) FROM sys.tables WHERE name = N'HospitalAdmissionDiagnosisChanges' AND schema_id = SCHEMA_ID('dbo'))
 + @matched
 + (SELECT COUNT(*) FROM sys.indexes i JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
      JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
      WHERE i.is_primary_key = 1 AND c.name = N'ID' AND c.is_identity = 1 AND i.object_id = OBJECT_ID('dbo.HospitalAdmissionDiagnosisChanges'))
 + (SELECT COUNT(*) FROM sys.foreign_keys WHERE is_disabled = 0 AND is_not_trusted = 0
      AND ((name = N'FK_HospitalErVisits_Appointment' AND parent_object_id = OBJECT_ID('dbo.HospitalErVisits') AND referenced_object_id = OBJECT_ID('dbo.HospitalAppointments'))
        OR (name = N'FK_HospitalAdmissionDxChanges_Admission' AND parent_object_id = OBJECT_ID('dbo.HospitalAdmissionDiagnosisChanges') AND referenced_object_id = OBJECT_ID('dbo.HospitalAdmissions'))))
 + (SELECT COUNT(*) FROM sys.check_constraints WHERE name = N'CK_HospitalAdmissionDxChanges_Changed' AND parent_object_id = OBJECT_ID('dbo.HospitalAdmissionDiagnosisChanges')
      AND is_disabled = 0 AND is_not_trusted = 0)
 + (SELECT COUNT(*) FROM sys.indexes i WHERE (i.name = N'UX_HospitalErVisits_Appointment' AND i.object_id = OBJECT_ID('dbo.HospitalErVisits') AND i.is_unique = 1 AND i.has_filter = 1)
   OR (i.name = N'IX_HospitalAdmissionDxChanges_Admission' AND i.object_id = OBJECT_ID('dbo.HospitalAdmissionDiagnosisChanges') AND i.is_unique = 0 AND i.has_filter = 0));
-- 1 table + 9 census columns + 1 identity key + 2 keys + 1 check + 2 indexes = 16
IF @ok <> 16
BEGIN
  DECLARE @msg nvarchar(200) = CONCAT(N'ER note / diagnosis-change read-back found ', @ok, N' of 16 expected parts. Rolled back; stop and look.');
  THROW 52786, @msg, 1;
END

COMMIT TRANSACTION;
PRINT N'hospital_er_encounter_dx_changes: ER visit appointment link and the diagnosis history in place (census 9/9, read-back 16/16).';
