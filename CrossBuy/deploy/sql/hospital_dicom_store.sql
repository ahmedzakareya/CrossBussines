-- ==========================================================================================
-- Hospital SQL-146 - a scanner's pictures arrive by DICOM C-STORE (the owner's second review, item 9, 2026-12-24).
-- A CT, an X-ray room or an ultrasound sends each picture to the hospital's DICOM store port; it is filed on the open
-- imaging order its accession number names, through the same path as the HTTPS device upload. The same picture sent
-- twice (its SOP Instance UID) is filed once, on both channels. Each picture is written to the device interface's
-- message log on a new channel, DICOM.
--
--   HospitalRadImages          + DicomSopInstanceUid nvarchar(64) NULL
--                              + UX_HospitalRadImages_Company_Sop UNIQUE (CompanyId, DicomSopInstanceUid)
--                                WHERE DicomSopInstanceUid IS NOT NULL
--   HospitalInterfaceMessages  CK_HospitalInterfaceMessages_Channel adds 'DICOM' beside HTTPS, MLLP, SIM, ASTM, POCT
--
-- NOTE: the filtered index makes every INSERT/UPDATE/DELETE on dbo.HospitalRadImages need SET QUOTED_IDENTIFIER ON
-- (Msg 1934 otherwise). EF sets it; no raw SQL or sqlcmd path writes this table today. Any new one must set it too
-- (sqlcmd: -I).
--
-- Idempotent. No data written: every picture filed before keeps NULL (not deduplicated). Needs hospital_gap01b
-- (HospitalRadImages' DICOM columns) and hospital_poct_channel.sql (SQL-132) first.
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

IF OBJECT_ID('dbo.HospitalRadImages','U') IS NULL OR COL_LENGTH('dbo.HospitalRadImages','DicomSeriesUid') IS NULL
   OR OBJECT_ID('dbo.HospitalInterfaceMessages','U') IS NULL
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalInterfaceMessages_Channel' AND definition LIKE '%''POCT''%')
    THROW 53150, 'Run hospital_gap01b_rad_images_series.sql and hospital_poct_channel.sql (SQL-132) first.', 1;

IF COL_LENGTH('dbo.HospitalRadImages','DicomSopInstanceUid') IS NULL
    ALTER TABLE dbo.HospitalRadImages ADD DicomSopInstanceUid nvarchar(64) NULL;

-- the index names the column added above, so it is compiled after it
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalRadImages') AND name = 'UX_HospitalRadImages_Company_Sop')
    EXEC sp_executesql N'CREATE UNIQUE INDEX UX_HospitalRadImages_Company_Sop ON dbo.HospitalRadImages (CompanyId, DicomSopInstanceUid) WHERE DicomSopInstanceUid IS NOT NULL';

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalInterfaceMessages_Channel' AND definition LIKE '%''DICOM''%')
BEGIN
    ALTER TABLE dbo.HospitalInterfaceMessages DROP CONSTRAINT CK_HospitalInterfaceMessages_Channel;
    EXEC(N'ALTER TABLE dbo.HospitalInterfaceMessages WITH CHECK ADD CONSTRAINT CK_HospitalInterfaceMessages_Channel CHECK (Channel IN (''HTTPS'',''MLLP'',''SIM'',''ASTM'',''POCT'',''DICOM''))');
END

-- read back: the column, the unique filtered index, and the trusted channel check naming all six channels
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalRadImages') AND name = 'DicomSopInstanceUid' AND is_nullable = 1 AND max_length = 128)
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalRadImages') AND name = 'UX_HospitalRadImages_Company_Sop' AND is_unique = 1 AND has_filter = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalInterfaceMessages_Channel' AND is_not_trusted = 0
                  AND definition LIKE '%''HTTPS''%' AND definition LIKE '%''MLLP''%' AND definition LIKE '%''SIM''%'
                  AND definition LIKE '%''ASTM''%' AND definition LIKE '%''POCT''%' AND definition LIKE '%''DICOM''%')
    THROW 53151, 'hospital_dicom_store.sql did not read back as written.', 1;

COMMIT TRANSACTION;
