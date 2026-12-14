-- ==========================================================================================
-- Dental phase 3g - after the treatment: the care-instructions SMS, and the patient rating a dental session
-- (in the hospital on the tablet, or in the patient portal).
--
--   CK_HospitalSmsMessages_Kind          + 'AfterCare'
--   CK_HospitalSmsTemplates_Kind         + 'AfterCare'
--   CK_HospitalSurveyQuestions_Kind      + 'Dental'
--   CK_HospitalSurveyResponses_Kind      + 'Dental'
--   HospitalSurveyResponses.DentalSessionId    int NULL   the dental session rated (Kind = Dental)
--   HospitalSurveyResponses.PortalAccountId    int NULL   the portal account that answered (NULL = taken in the hospital)
--   HospitalSurveyResponses.CollectedByEmployeeId  NOT NULL -> NULL (a portal answer has no employee)
--   CK_HospitalSurveyResponses_Episode   rewritten: each kind names exactly its own episode, Dental -> DentalSessionId
--   CK_HospitalSurveyResponses_Collector NEW: an employee or a portal account answered (never neither)
--   UX_HospitalSurveyResponses_DentalSession  one rating per session (filtered unique)
--
-- Widening only for the kinds. The new Collector CHECK is checked against the existing rows: they all carry an
-- employee (the column was NOT NULL), and the script counts them first - a row with neither THROWs 51823 naming it.
-- One transaction, one batch (statements that name the new columns run through EXEC). Everything is read back at the
-- end: anything missing, untrusted or disabled THROWs 51822 and the whole change is rolled back.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;

IF OBJECT_ID(N'dbo.HospitalSmsMessages', N'U') IS NULL OR OBJECT_ID(N'dbo.HospitalSmsTemplates', N'U') IS NULL
   OR OBJECT_ID(N'dbo.HospitalSurveyQuestions', N'U') IS NULL OR OBJECT_ID(N'dbo.HospitalSurveyResponses', N'U') IS NULL
   OR OBJECT_ID(N'dbo.HospitalDentalSessions', N'U') IS NULL
    THROW 51821, 'A table this needs is missing: apply hospital_h70_sms.sql, hospital_h65_surveys.sql and hospital_h179_dental_sessions.sql first.', 1;

BEGIN TRANSACTION;

-- ---- SMS kinds ----
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_HospitalSmsMessages_Kind'
               AND parent_object_id = OBJECT_ID(N'dbo.HospitalSmsMessages') AND definition LIKE N'%''AfterCare''%')
BEGIN
    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_HospitalSmsMessages_Kind' AND parent_object_id = OBJECT_ID(N'dbo.HospitalSmsMessages'))
        ALTER TABLE dbo.HospitalSmsMessages DROP CONSTRAINT CK_HospitalSmsMessages_Kind;
    ALTER TABLE dbo.HospitalSmsMessages WITH CHECK ADD CONSTRAINT CK_HospitalSmsMessages_Kind
        CHECK (Kind IN ('Booked','Reminder','NoShow','LabReady','Custom','Recall','AfterCare'));
END;

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_HospitalSmsTemplates_Kind'
               AND parent_object_id = OBJECT_ID(N'dbo.HospitalSmsTemplates') AND definition LIKE N'%''AfterCare''%')
BEGIN
    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_HospitalSmsTemplates_Kind' AND parent_object_id = OBJECT_ID(N'dbo.HospitalSmsTemplates'))
        ALTER TABLE dbo.HospitalSmsTemplates DROP CONSTRAINT CK_HospitalSmsTemplates_Kind;
    ALTER TABLE dbo.HospitalSmsTemplates WITH CHECK ADD CONSTRAINT CK_HospitalSmsTemplates_Kind
        CHECK (Kind IN ('Booked','Reminder','NoShow','LabReady','Recall','AfterCare'));
END;

-- ---- survey kinds ----
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_HospitalSurveyQuestions_Kind'
               AND parent_object_id = OBJECT_ID(N'dbo.HospitalSurveyQuestions') AND definition LIKE N'%''Dental''%')
BEGIN
    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_HospitalSurveyQuestions_Kind' AND parent_object_id = OBJECT_ID(N'dbo.HospitalSurveyQuestions'))
        ALTER TABLE dbo.HospitalSurveyQuestions DROP CONSTRAINT CK_HospitalSurveyQuestions_Kind;
    ALTER TABLE dbo.HospitalSurveyQuestions WITH CHECK ADD CONSTRAINT CK_HospitalSurveyQuestions_Kind
        CHECK (Kind IN ('Visit','Stay','Emergency','Dental'));
END;

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_HospitalSurveyResponses_Kind'
               AND parent_object_id = OBJECT_ID(N'dbo.HospitalSurveyResponses') AND definition LIKE N'%''Dental''%')
BEGIN
    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_HospitalSurveyResponses_Kind' AND parent_object_id = OBJECT_ID(N'dbo.HospitalSurveyResponses'))
        ALTER TABLE dbo.HospitalSurveyResponses DROP CONSTRAINT CK_HospitalSurveyResponses_Kind;
    ALTER TABLE dbo.HospitalSurveyResponses WITH CHECK ADD CONSTRAINT CK_HospitalSurveyResponses_Kind
        CHECK (Kind IN ('Visit','Stay','Emergency','Dental'));
END;

-- ---- response columns ----
IF COL_LENGTH('dbo.HospitalSurveyResponses', 'DentalSessionId') IS NULL
    ALTER TABLE dbo.HospitalSurveyResponses ADD DentalSessionId int NULL;

IF COL_LENGTH('dbo.HospitalSurveyResponses', 'PortalAccountId') IS NULL
    ALTER TABLE dbo.HospitalSurveyResponses ADD PortalAccountId int NULL;

IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.HospitalSurveyResponses') AND name = N'CollectedByEmployeeId' AND is_nullable = 0)
    ALTER TABLE dbo.HospitalSurveyResponses ALTER COLUMN CollectedByEmployeeId int NULL;

-- ---- the episode: each kind names exactly its own ----
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_HospitalSurveyResponses_Episode'
               AND parent_object_id = OBJECT_ID(N'dbo.HospitalSurveyResponses') AND definition LIKE N'%DentalSessionId%')
BEGIN
    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_HospitalSurveyResponses_Episode' AND parent_object_id = OBJECT_ID(N'dbo.HospitalSurveyResponses'))
        ALTER TABLE dbo.HospitalSurveyResponses DROP CONSTRAINT CK_HospitalSurveyResponses_Episode;
    EXEC(N'ALTER TABLE dbo.HospitalSurveyResponses WITH CHECK ADD CONSTRAINT CK_HospitalSurveyResponses_Episode CHECK (
           (Kind = ''Visit''     AND EncounterId IS NOT NULL AND AdmissionId IS NULL AND ErVisitId IS NULL AND DentalSessionId IS NULL)
        OR (Kind = ''Stay''      AND AdmissionId IS NOT NULL AND EncounterId IS NULL AND ErVisitId IS NULL AND DentalSessionId IS NULL)
        OR (Kind = ''Emergency'' AND ErVisitId IS NOT NULL AND EncounterId IS NULL AND AdmissionId IS NULL AND DentalSessionId IS NULL)
        OR (Kind = ''Dental''    AND DentalSessionId IS NOT NULL AND EncounterId IS NULL AND AdmissionId IS NULL AND ErVisitId IS NULL))');
END;

-- ---- who answered: an employee or a portal account (checked against the existing rows first) ----
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_HospitalSurveyResponses_Collector' AND parent_object_id = OBJECT_ID(N'dbo.HospitalSurveyResponses'))
BEGIN
    DECLARE @bad int, @first nvarchar(20);
    EXEC sp_executesql N'SELECT @n = COUNT(*), @f = MIN(ResponseNo) FROM dbo.HospitalSurveyResponses WHERE CollectedByEmployeeId IS NULL AND PortalAccountId IS NULL',
        N'@n int OUTPUT, @f nvarchar(20) OUTPUT', @n = @bad OUTPUT, @f = @first OUTPUT;
    IF @bad > 0
    BEGIN
        DECLARE @msg nvarchar(400) = CONCAT(N'', @bad, N' survey response(s) name neither an employee nor a portal account (first: ', @first,
            N'). Set CollectedByEmployeeId on them to the employee who took them, then run this again. Nothing was changed.');
        THROW 51823, @msg, 1;
    END;
    EXEC(N'ALTER TABLE dbo.HospitalSurveyResponses WITH CHECK ADD CONSTRAINT CK_HospitalSurveyResponses_Collector
        CHECK (CollectedByEmployeeId IS NOT NULL OR PortalAccountId IS NOT NULL)');
END;

-- ---- one rating per dental session ----
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_HospitalSurveyResponses_DentalSession' AND object_id = OBJECT_ID(N'dbo.HospitalSurveyResponses'))
    EXEC(N'CREATE UNIQUE INDEX UX_HospitalSurveyResponses_DentalSession ON dbo.HospitalSurveyResponses (CompanyId, DentalSessionId) WHERE DentalSessionId IS NOT NULL');

-- ---- read everything back ----
IF (SELECT COUNT(*) FROM sys.check_constraints WHERE is_not_trusted = 0 AND is_disabled = 0 AND (
        (name = N'CK_HospitalSmsMessages_Kind'          AND definition LIKE N'%''AfterCare''%' AND definition LIKE N'%''Recall''%')
     OR (name = N'CK_HospitalSmsTemplates_Kind'         AND definition LIKE N'%''AfterCare''%' AND definition LIKE N'%''Recall''%')
     OR (name = N'CK_HospitalSurveyQuestions_Kind'      AND definition LIKE N'%''Dental''%')
     OR (name = N'CK_HospitalSurveyResponses_Kind'      AND definition LIKE N'%''Dental''%')
     OR (name = N'CK_HospitalSurveyResponses_Episode'   AND definition LIKE N'%DentalSessionId%')
     OR (name = N'CK_HospitalSurveyResponses_Collector' AND definition LIKE N'%PortalAccountId%'))) <> 6
   OR COL_LENGTH('dbo.HospitalSurveyResponses', 'DentalSessionId') IS NULL
   OR COL_LENGTH('dbo.HospitalSurveyResponses', 'PortalAccountId') IS NULL
   OR EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.HospitalSurveyResponses') AND name = N'CollectedByEmployeeId' AND is_nullable = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_HospitalSurveyResponses_DentalSession' AND object_id = OBJECT_ID(N'dbo.HospitalSurveyResponses') AND is_unique = 1)
    THROW 51822, 'Dental phase 3g did not land whole (a CHECK, a column or the index is missing, untrusted or disabled); everything was rolled back.', 1;

COMMIT TRANSACTION;
