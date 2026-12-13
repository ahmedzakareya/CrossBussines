-- ==========================================================================================
-- Hospital GAP-1 — an imaging order may hold DICOM files, read by the built-in viewer (owner, 2026-12-13: close the
-- benchmark's gaps except external integrations; the first is a DICOM viewer inside the order).
--   HospitalRadImages  CK_HospitalRadImages_Type  — also allows N'application/dicom'
--
-- No row is changed. Idempotent: the constraint is rebuilt only while it does not yet allow DICOM.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalRadImages','U') IS NULL
    THROW 51990, 'Run hospital_h31_rad_images.sql first.', 1;

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalRadImages_Type'
               AND parent_object_id = OBJECT_ID('dbo.HospitalRadImages') AND definition LIKE '%application/dicom%')
BEGIN
    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalRadImages_Type' AND parent_object_id = OBJECT_ID('dbo.HospitalRadImages'))
        ALTER TABLE dbo.HospitalRadImages DROP CONSTRAINT CK_HospitalRadImages_Type;
    ALTER TABLE dbo.HospitalRadImages ADD CONSTRAINT CK_HospitalRadImages_Type
        CHECK (ContentType IN (N'image/jpeg', N'image/png', N'image/webp', N'application/dicom'));
END

COMMIT TRANSACTION;
