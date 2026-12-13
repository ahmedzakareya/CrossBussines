-- ==========================================================================================
-- Hospital GAP-1b — a DICOM file's place in its study, read from its header when it is attached, so the imaging order
-- shows ONE tile per series (a CT of 300 slices is one tile, not 300) and the built-in viewer loads a series only
-- when it is opened.
--   HospitalRadImages  DicomSeriesUid  nvarchar(64)  NULL  (0020,000E) the series it belongs to
--   HospitalRadImages  DicomSeries     nvarchar(120) NULL  (0008,103E) the series' description
--   HospitalRadImages  DicomModality   nvarchar(16)  NULL  (0008,0060) CT, MR, DX ...
--   HospitalRadImages  DicomInstance   int           NULL  (0020,0013) its place in the series
-- All NULL for a picture (JPEG/PNG/WebP). No row is changed. Idempotent (COL_LENGTH guards).
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalRadImages','U') IS NULL
    THROW 51990, 'Run hospital_h31_rad_images.sql first.', 1;

IF COL_LENGTH('dbo.HospitalRadImages', 'DicomSeriesUid') IS NULL ALTER TABLE dbo.HospitalRadImages ADD DicomSeriesUid nvarchar(64) NULL;
IF COL_LENGTH('dbo.HospitalRadImages', 'DicomSeries') IS NULL ALTER TABLE dbo.HospitalRadImages ADD DicomSeries nvarchar(120) NULL;
IF COL_LENGTH('dbo.HospitalRadImages', 'DicomModality') IS NULL ALTER TABLE dbo.HospitalRadImages ADD DicomModality nvarchar(16) NULL;
IF COL_LENGTH('dbo.HospitalRadImages', 'DicomInstance') IS NULL ALTER TABLE dbo.HospitalRadImages ADD DicomInstance int NULL;

COMMIT TRANSACTION;
