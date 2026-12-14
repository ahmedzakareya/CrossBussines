-- ==========================================================================================
-- Dental phase 3h - insurance claims carry the tooth and surfaces of a dental line.
--
--   HospitalClaimLines.Tooth      tinyint     NULL   the FDI tooth number, frozen from the treatment-plan line billed
--   HospitalClaimLines.Surfaces   varchar(5)  NULL   its surfaces (M O D B L, I on front teeth), as the plan line has them
--   CK_HospitalClaimLines_Surfaces  surfaces only on a line with a tooth (the same rule as the plan line's)
--
-- Additive, NULLable. Existing claim lines are NOT backfilled: a claim already built is a document as it was sent.
-- The new CHECK is counted against the existing rows first (they are all NULL, so none can fail); a failing row
-- THROWs 51832 naming it. Everything is read back at the end: THROW 51833 rolls the whole change back.
-- A missing table THROWs 51831 before anything.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;

IF OBJECT_ID(N'dbo.HospitalClaimLines', N'U') IS NULL
    THROW 51831, 'HospitalClaimLines is missing: apply the hospital insurance slices first, then run this again.', 1;

BEGIN TRANSACTION;

IF COL_LENGTH('dbo.HospitalClaimLines', 'Tooth') IS NULL
    ALTER TABLE dbo.HospitalClaimLines ADD Tooth tinyint NULL;

IF COL_LENGTH('dbo.HospitalClaimLines', 'Surfaces') IS NULL
    ALTER TABLE dbo.HospitalClaimLines ADD Surfaces varchar(5) NULL;

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_HospitalClaimLines_Surfaces' AND parent_object_id = OBJECT_ID(N'dbo.HospitalClaimLines'))
BEGIN
    DECLARE @bad int, @first int;
    EXEC sp_executesql N'SELECT @n = COUNT(*), @f = MIN(ID) FROM dbo.HospitalClaimLines WHERE Surfaces IS NOT NULL AND Tooth IS NULL',
        N'@n int OUTPUT, @f int OUTPUT', @n = @bad OUTPUT, @f = @first OUTPUT;
    IF @bad > 0
    BEGIN
        DECLARE @msg nvarchar(400) = CONCAT(N'', @bad, N' claim line(s) carry surfaces without a tooth (first ID ', @first,
            N'). Set their Tooth from the treatment-plan line, or clear Surfaces, then run this again. Nothing was changed.');
        THROW 51832, @msg, 1;
    END;
    EXEC(N'ALTER TABLE dbo.HospitalClaimLines WITH CHECK ADD CONSTRAINT CK_HospitalClaimLines_Surfaces CHECK (Surfaces IS NULL OR Tooth IS NOT NULL)');
END;

IF COL_LENGTH('dbo.HospitalClaimLines', 'Tooth') IS NULL
   OR COL_LENGTH('dbo.HospitalClaimLines', 'Surfaces') IS NULL
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_HospitalClaimLines_Surfaces' AND parent_object_id = OBJECT_ID(N'dbo.HospitalClaimLines')
                  AND is_not_trusted = 0 AND is_disabled = 0)
    THROW 51833, 'Dental phase 3h did not land whole (a column or the CHECK is missing, untrusted or disabled); everything was rolled back.', 1;

COMMIT TRANSACTION;
