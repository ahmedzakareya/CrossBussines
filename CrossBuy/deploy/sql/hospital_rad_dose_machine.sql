-- ==========================================================================================
-- Hospital SQL-167 - the imaging machine's radiation dose report (DICOM X-Ray Radiation Dose SR, p117).
-- The owner's second review: device linking.
--
-- A CT or an X-ray machine sends, after the exam, a structured report of the radiation it gave: for a CT the
-- CTDIvol and DLP of every acquisition and the DLP total, for a projection or fluoroscopy room the dose-area
-- product, the dose at the reference point and the fluoroscopy time. It arrives on the store port (SQL-146) under the
-- same device rule as the pictures and fills the dose of the order that H243 already keeps (one row per order),
-- instead of a person typing it. The report itself is kept in the File Manager under the order, with its size and
-- SHA-256, so a disputed value can be checked against what the machine sent.
--
--   HospitalRadDoses       + Source (Manual | Machine; existing rows are Manual), the machine (calling AE) and the
--                            report's SOP Instance UID (unique per company), the kept file (DocumentId, SizeBytes,
--                            Sha256), whether the DLP was summed from the events, the number of events, the dose at
--                            the reference point, the fluoroscopy time, the body region the machine named when it maps
--                            to none of ours, and the last refusal of a machine report and when
--   HospitalPacsSettings   + DoseAlertMsv (the patient's cumulative effective dose that turns the line red; NULL = off)
--                          + DoseWindowDays (the window of that cumulative line; NULL = the last 12 months, as today)
--
-- Blast radius: columns added to two existing tables, all NULL except Source (NOT NULL, DEFAULT 'Manual', which fills
-- the rows already there); checks and one filtered unique index. No data written beyond that default.
-- Idempotent. Needs H243 (hospital_h243_rad_quality.sql) and H199 (hospital_h199_pacs.sql) first.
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

IF OBJECT_ID('dbo.HospitalRadDoses','U') IS NULL OR OBJECT_ID('dbo.HospitalPacsSettings','U') IS NULL
    THROW 53603, 'Run hospital_h243_rad_quality.sql and hospital_h199_pacs.sql first.', 1;

IF COL_LENGTH('dbo.HospitalRadDoses','Source') IS NULL
    ALTER TABLE dbo.HospitalRadDoses ADD Source nvarchar(8) NOT NULL CONSTRAINT DF_HospitalRadDoses_Source DEFAULT (N'Manual');
IF COL_LENGTH('dbo.HospitalRadDoses','CallingAe') IS NULL       ALTER TABLE dbo.HospitalRadDoses ADD CallingAe nvarchar(16) NULL;
IF COL_LENGTH('dbo.HospitalRadDoses','SopInstanceUid') IS NULL  ALTER TABLE dbo.HospitalRadDoses ADD SopInstanceUid nvarchar(64) NULL;
IF COL_LENGTH('dbo.HospitalRadDoses','DocumentId') IS NULL      ALTER TABLE dbo.HospitalRadDoses ADD DocumentId bigint NULL;
IF COL_LENGTH('dbo.HospitalRadDoses','SizeBytes') IS NULL       ALTER TABLE dbo.HospitalRadDoses ADD SizeBytes int NULL;
IF COL_LENGTH('dbo.HospitalRadDoses','Sha256') IS NULL          ALTER TABLE dbo.HospitalRadDoses ADD Sha256 char(64) NULL;
IF COL_LENGTH('dbo.HospitalRadDoses','DlpSummed') IS NULL       ALTER TABLE dbo.HospitalRadDoses ADD DlpSummed bit NULL;
IF COL_LENGTH('dbo.HospitalRadDoses','EventCount') IS NULL      ALTER TABLE dbo.HospitalRadDoses ADD EventCount int NULL;
IF COL_LENGTH('dbo.HospitalRadDoses','DoseRpMgy') IS NULL       ALTER TABLE dbo.HospitalRadDoses ADD DoseRpMgy decimal(10,2) NULL;
IF COL_LENGTH('dbo.HospitalRadDoses','FluoroSeconds') IS NULL   ALTER TABLE dbo.HospitalRadDoses ADD FluoroSeconds int NULL;
IF COL_LENGTH('dbo.HospitalRadDoses','MachineRegion') IS NULL   ALTER TABLE dbo.HospitalRadDoses ADD MachineRegion nvarchar(64) NULL;
IF COL_LENGTH('dbo.HospitalRadDoses','Refusal') IS NULL         ALTER TABLE dbo.HospitalRadDoses ADD Refusal nvarchar(200) NULL;
IF COL_LENGTH('dbo.HospitalRadDoses','RefusedAt') IS NULL       ALTER TABLE dbo.HospitalRadDoses ADD RefusedAt datetime2 NULL;
IF COL_LENGTH('dbo.HospitalPacsSettings','DoseAlertMsv') IS NULL   ALTER TABLE dbo.HospitalPacsSettings ADD DoseAlertMsv decimal(7,2) NULL;
IF COL_LENGTH('dbo.HospitalPacsSettings','DoseWindowDays') IS NULL ALTER TABLE dbo.HospitalPacsSettings ADD DoseWindowDays int NULL;

-- the checks and the index name the new columns, so they compile in a batch of their own
IF OBJECT_ID('dbo.CK_HospitalRadDoses_Source','C') IS NULL
    EXEC(N'ALTER TABLE dbo.HospitalRadDoses WITH CHECK ADD CONSTRAINT CK_HospitalRadDoses_Source CHECK (Source IN (N''Manual'', N''Machine'') AND (Source = N''Manual'' OR SopInstanceUid IS NOT NULL));');
IF OBJECT_ID('dbo.CK_HospitalRadDoses_Sha256','C') IS NULL
    EXEC(N'ALTER TABLE dbo.HospitalRadDoses WITH CHECK ADD CONSTRAINT CK_HospitalRadDoses_Sha256 CHECK (Sha256 IS NULL OR (LEN(Sha256) = 64 AND Sha256 COLLATE Latin1_General_BIN NOT LIKE ''%[^0-9a-f]%''));');
IF OBJECT_ID('dbo.CK_HospitalRadDoses_Machine','C') IS NULL
    EXEC(N'ALTER TABLE dbo.HospitalRadDoses WITH CHECK ADD CONSTRAINT CK_HospitalRadDoses_Machine CHECK ((EventCount IS NULL OR EventCount >= 0) AND (FluoroSeconds IS NULL OR FluoroSeconds >= 0)
        AND (DoseRpMgy IS NULL OR DoseRpMgy >= 0) AND (SizeBytes IS NULL OR SizeBytes >= 0));');
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalRadDoses') AND name = 'UX_HospitalRadDoses_Company_Sop')
    EXEC(N'CREATE UNIQUE INDEX UX_HospitalRadDoses_Company_Sop ON dbo.HospitalRadDoses (CompanyId, SopInstanceUid) WHERE SopInstanceUid IS NOT NULL;');
IF OBJECT_ID('dbo.CK_HospitalPacsSettings_Dose','C') IS NULL
    EXEC(N'ALTER TABLE dbo.HospitalPacsSettings WITH CHECK ADD CONSTRAINT CK_HospitalPacsSettings_Dose CHECK ((DoseAlertMsv IS NULL OR DoseAlertMsv > 0)
        AND (DoseWindowDays IS NULL OR DoseWindowDays BETWEEN 1 AND 3650));');

-- read back: every column with its type and nullability, the default, the trusted checks and the filtered unique index
IF NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalRadDoses') AND c.name = 'Source' AND t.name = 'nvarchar' AND c.max_length = 16 AND c.is_nullable = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.default_constraints WHERE name = 'DF_HospitalRadDoses_Source' AND definition LIKE '%Manual%')
   OR (SELECT COUNT(*) FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
       WHERE c.object_id = OBJECT_ID('dbo.HospitalRadDoses') AND c.is_nullable = 1 AND (
            (c.name = 'CallingAe' AND t.name = 'nvarchar' AND c.max_length = 32)
         OR (c.name = 'SopInstanceUid' AND t.name = 'nvarchar' AND c.max_length = 128)
         OR (c.name = 'DocumentId' AND t.name = 'bigint')
         OR (c.name = 'SizeBytes' AND t.name = 'int')
         OR (c.name = 'Sha256' AND t.name = 'char' AND c.max_length = 64)
         OR (c.name = 'DlpSummed' AND t.name = 'bit')
         OR (c.name = 'EventCount' AND t.name = 'int')
         OR (c.name = 'DoseRpMgy' AND t.name = 'decimal' AND c.precision = 10 AND c.scale = 2)
         OR (c.name = 'FluoroSeconds' AND t.name = 'int')
         OR (c.name = 'MachineRegion' AND t.name = 'nvarchar' AND c.max_length = 128)
         OR (c.name = 'Refusal' AND t.name = 'nvarchar' AND c.max_length = 400)
         OR (c.name = 'RefusedAt' AND t.name = 'datetime2'))) <> 12
   OR (SELECT COUNT(*) FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
       WHERE c.object_id = OBJECT_ID('dbo.HospitalPacsSettings') AND c.is_nullable = 1 AND (
            (c.name = 'DoseAlertMsv' AND t.name = 'decimal' AND c.precision = 7 AND c.scale = 2)
         OR (c.name = 'DoseWindowDays' AND t.name = 'int'))) <> 2
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE is_not_trusted = 0 AND is_disabled = 0
       AND name IN ('CK_HospitalRadDoses_Source', 'CK_HospitalRadDoses_Sha256', 'CK_HospitalRadDoses_Machine', 'CK_HospitalPacsSettings_Dose')) <> 4
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalRadDoses') AND name = 'UX_HospitalRadDoses_Company_Sop'
                  AND is_unique = 1 AND has_filter = 1 AND filter_definition LIKE '%SopInstanceUid%IS NOT NULL%')
    THROW 53604, 'hospital_rad_dose_machine.sql did not read back as written.', 1;

COMMIT TRANSACTION;
