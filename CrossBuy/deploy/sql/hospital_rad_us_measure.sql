-- ==========================================================================================
-- Hospital SQL-168 - the ultrasound machine's own measurements (DICOM OB-GYN Ultrasound Procedure Report, p118).
-- The owner's second review: device linking.
--
-- An ultrasound machine sends, with its pictures, the structured report it writes itself (DICOM PS3.16 TID 5000, in an
-- Enhanced or Comprehensive SR): per fetus the biparietal diameter, head and abdominal circumferences, femur length,
-- crown-rump length, estimated weight and its composite gestational age. It arrives on the store port (SQL-146) under
-- the same device rule as the pictures and fills the measurements of the ultrasound order, instead of a person copying
-- them. The report itself is kept in the File Manager under the order, with its size and SHA-256.
--
--   HospitalRadMeasureReports  one row per report a machine sent for an order: the machine (calling AE), the report's
--                               SOP Instance UID (unique per company), the kept file (DocumentId, SizeBytes, Sha256), the
--                               number of fetuses and of measurements, whether it is the order's applied report (at most
--                               one per order: a filtered unique key), the applied report it replaced, and why a report
--                               that was kept was not applied
--   HospitalRadMeasurements    one row per measurement of one fetus in an applied report, unique per order, report SOP,
--                               fetus and measure; its order and SOP are the report's own (a composite key to it)
--
-- Blast radius: two new tables (no rows). No data written. Idempotent.
-- Needs the radiology tables and hospital_dicom_store.sql (SQL-146) first.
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

IF OBJECT_ID('dbo.HospitalRadOrders','U') IS NULL OR COL_LENGTH('dbo.HospitalRadImages','DicomSopInstanceUid') IS NULL
    THROW 53605, 'Run the radiology slices and the DICOM store slice (SQL-146) first.', 1;

IF OBJECT_ID('dbo.HospitalRadMeasureReports','U') IS NULL
BEGIN
    CREATE TABLE dbo.HospitalRadMeasureReports (
        ID              int IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalRadMeasureReports PRIMARY KEY,
        CompanyId       int            NOT NULL,
        RadOrderId      int            NOT NULL,
        PatientId       int            NOT NULL,
        CallingAe       nvarchar(16)   NOT NULL,
        SopInstanceUid  nvarchar(64)   NOT NULL,
        DocumentId      bigint         NOT NULL,
        SizeBytes       int            NOT NULL,
        Sha256          char(64)       NOT NULL,
        FetusCount      int            NULL,
        MeasureCount    int            NOT NULL,
        Applied         bit            NOT NULL,
        ReplacesSop     nvarchar(64)   NULL,
        Refusal         nvarchar(200)  NULL,
        ReceivedAt      datetime2      NOT NULL,
        CONSTRAINT AK_HospitalRadMeasureReports_Id_Order_Sop UNIQUE (ID, RadOrderId, SopInstanceUid),
        CONSTRAINT CK_HospitalRadMeasureReports_Sha256 CHECK (LEN(Sha256) = 64 AND Sha256 COLLATE Latin1_General_BIN NOT LIKE '%[^0-9a-f]%'),
        CONSTRAINT CK_HospitalRadMeasureReports_Counts CHECK (SizeBytes >= 0 AND MeasureCount >= 0 AND (FetusCount IS NULL OR FetusCount BETWEEN 0 AND 8)),
        CONSTRAINT CK_HospitalRadMeasureReports_Applied CHECK (Applied = 0 OR (Refusal IS NULL AND MeasureCount > 0)),
        CONSTRAINT FK_HospitalRadMeasureReports_Order FOREIGN KEY (RadOrderId) REFERENCES dbo.HospitalRadOrders(ID)
    );
    CREATE UNIQUE INDEX UX_HospitalRadMeasureReports_Company_Sop ON dbo.HospitalRadMeasureReports (CompanyId, SopInstanceUid);
    CREATE UNIQUE INDEX UX_HospitalRadMeasureReports_Order_Applied ON dbo.HospitalRadMeasureReports (CompanyId, RadOrderId) WHERE Applied = 1;
    CREATE INDEX IX_HospitalRadMeasureReports_Company_Order ON dbo.HospitalRadMeasureReports (CompanyId, RadOrderId, ReceivedAt);
END

IF OBJECT_ID('dbo.HospitalRadMeasurements','U') IS NULL
BEGIN
    CREATE TABLE dbo.HospitalRadMeasurements (
        ID              int IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalRadMeasurements PRIMARY KEY,
        CompanyId       int            NOT NULL,
        ReportId        int            NOT NULL,
        RadOrderId      int            NOT NULL,
        SopInstanceUid  nvarchar(64)   NOT NULL,
        Fetus           nvarchar(16)   NOT NULL,
        Measure         nvarchar(8)    NOT NULL,
        Value           decimal(9,1)   NOT NULL,
        CONSTRAINT CK_HospitalRadMeasurements_Measure CHECK (Measure IN (N'BPD', N'HC', N'AC', N'FL', N'CRL', N'EFW', N'GA')),
        CONSTRAINT CK_HospitalRadMeasurements_Value CHECK (Value > 0 AND LEN(Fetus) > 0),
        CONSTRAINT FK_HospitalRadMeasurements_Report FOREIGN KEY (ReportId, RadOrderId, SopInstanceUid) REFERENCES dbo.HospitalRadMeasureReports(ID, RadOrderId, SopInstanceUid) ON DELETE CASCADE
    );
    CREATE UNIQUE INDEX UX_HospitalRadMeasurements_Order_Sop_Fetus_Measure ON dbo.HospitalRadMeasurements (RadOrderId, SopInstanceUid, Fetus, Measure);
    CREATE INDEX IX_HospitalRadMeasurements_Report ON dbo.HospitalRadMeasurements (ReportId, RadOrderId, SopInstanceUid);
END

-- read back: both tables, their unique keys (the applied one filtered), trusted checks and keys
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalRadMeasureReports') AND name = 'UX_HospitalRadMeasureReports_Company_Sop' AND is_unique = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalRadMeasureReports') AND name = 'UX_HospitalRadMeasureReports_Order_Applied'
                  AND is_unique = 1 AND has_filter = 1 AND filter_definition LIKE '%Applied%=%1%')
   OR NOT EXISTS (SELECT 1 FROM sys.key_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalRadMeasureReports') AND name = 'AK_HospitalRadMeasureReports_Id_Order_Sop' AND type = 'UQ')
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE is_not_trusted = 0 AND is_disabled = 0 AND name IN ('CK_HospitalRadMeasureReports_Sha256',
       'CK_HospitalRadMeasureReports_Counts', 'CK_HospitalRadMeasureReports_Applied', 'CK_HospitalRadMeasurements_Measure', 'CK_HospitalRadMeasurements_Value')) <> 5
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalRadMeasureReports_Order' AND is_not_trusted = 0 AND is_disabled = 0 AND delete_referential_action = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalRadMeasurements_Report' AND is_not_trusted = 0 AND is_disabled = 0 AND delete_referential_action = 1)
   OR (SELECT COUNT(*) FROM sys.foreign_key_columns WHERE constraint_object_id = OBJECT_ID('dbo.FK_HospitalRadMeasurements_Report')) <> 3
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalRadMeasurements') AND name = 'UX_HospitalRadMeasurements_Order_Sop_Fetus_Measure' AND is_unique = 1)
    THROW 53606, 'hospital_rad_us_measure.sql did not read back as written.', 1;

COMMIT TRANSACTION;
