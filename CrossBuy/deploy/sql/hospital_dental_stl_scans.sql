-- Hospital SQL-134 - dental P2c: an imaging order may hold an intraoral surface scan (STL), read by the built-in 3D viewer.
-- WHY: intraoral scanners (D0801-D0804) export STL; the order could keep only JPEG, PNG, WebP and DICOM, so a scan had
-- nowhere to go in the patient's record.
--   dbo.HospitalRadImages  CK_HospitalRadImages_Type  - also allows N'model/stl' (every type it allowed before stays).
-- No row is written or changed; no table, column or index is created or dropped; no trigger is touched.
-- Idempotent: the check is rebuilt only while it does not yet allow STL. A row whose type the new check would refuse
-- stops the slice with the count (the old check allowed only types the new one keeps, so this is a floor, not a path).
-- RUN with sqlcmd -I -b on ONE connection. Read-back THROW 52791 if the check is missing, disabled, untrusted, or does
-- not name every type.
-- DEPLOY ORDER: this slice BEFORE the code that sniffs STL (an STL upload fails the check until it is installed;
-- nothing else reads it).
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

IF OBJECT_ID('dbo.HospitalRadImages','U') IS NULL OR COL_LENGTH('dbo.HospitalRadImages','ContentType') IS NULL
 THROW 52790,'dbo.HospitalRadImages (ContentType) is missing. Run hospital_h31_rad_images.sql and hospital_gap01_rad_images_dicom.sql first; stop and look.',1;

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_HospitalRadImages_Type'
               AND parent_object_id = OBJECT_ID('dbo.HospitalRadImages') AND definition LIKE N'%model/stl%')
BEGIN
  DECLARE @bad int;
  EXEC sp_executesql N'SELECT @b = COUNT(*) FROM dbo.HospitalRadImages WHERE ContentType NOT IN (N''image/jpeg'', N''image/png'', N''image/webp'', N''application/dicom'', N''model/stl'');',
    N'@b int OUTPUT', @b = @bad OUTPUT;
  IF @bad <> 0
  BEGIN
    DECLARE @bmsg nvarchar(200) = CONCAT(N'dbo.HospitalRadImages has ', @bad, N' row(s) of a type the check does not allow. Rolled back; stop and look.');
    THROW 52790, @bmsg, 1;
  END
  IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_HospitalRadImages_Type' AND parent_object_id = OBJECT_ID('dbo.HospitalRadImages'))
    ALTER TABLE dbo.HospitalRadImages DROP CONSTRAINT CK_HospitalRadImages_Type;
  EXEC(N'ALTER TABLE dbo.HospitalRadImages WITH CHECK ADD CONSTRAINT CK_HospitalRadImages_Type
    CHECK (ContentType IN (N''image/jpeg'', N''image/png'', N''image/webp'', N''application/dicom'', N''model/stl''));');
END

-- read-back: the check is there, enabled, trusted, and names every type
DECLARE @def nvarchar(max) = (SELECT definition FROM sys.check_constraints WHERE name = N'CK_HospitalRadImages_Type'
   AND parent_object_id = OBJECT_ID('dbo.HospitalRadImages') AND is_disabled = 0 AND is_not_trusted = 0);
IF @def IS NULL OR @def NOT LIKE N'%image/jpeg%' OR @def NOT LIKE N'%image/png%' OR @def NOT LIKE N'%image/webp%'
   OR @def NOT LIKE N'%application/dicom%' OR @def NOT LIKE N'%model/stl%'
 THROW 52791,'CK_HospitalRadImages_Type does not read back as five types, enabled and trusted. Rolled back; stop and look.',1;

COMMIT TRANSACTION;
PRINT N'hospital_dental_stl_scans: CK_HospitalRadImages_Type allows JPEG, PNG, WebP, DICOM and STL (read-back 5/5).';
