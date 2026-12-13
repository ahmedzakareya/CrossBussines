-- ==========================================================================================
-- Hospital GAP-2 - drug safety on the ACTIVE INGREDIENT, with the dose stored as numbers and limits by age.
--
--   HospitalDrugs.BrandNames                       the trade names a medicine is also written as ("Panadol, Adol, بنادول"),
--                                                  so a brand typed in an order resolves to its active ingredient
--   HospitalMedOrders.DoseAmount, DoseUnit         the dose as the order screen read it ("٥٠٠ مجم" -> 500 mg); NULL when
--                                                  the written dose could not be read (the order keeps its text)
--   HospitalDoseLimits.MinSingle                   the smallest usual single dose (below it: a warning, never a stop)
--   HospitalDoseLimits.MinAgeYears, MaxAgeYears    the age band a limit applies to (from <= age < to); NULL = any age
--
-- Additive, nullable, idempotent. Each table is guarded on its own: a database without one of them is skipped,
-- never half-done.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalDrugs','U') IS NOT NULL AND COL_LENGTH('dbo.HospitalDrugs','BrandNames') IS NULL
    ALTER TABLE dbo.HospitalDrugs ADD BrandNames nvarchar(300) NULL;

IF OBJECT_ID('dbo.HospitalMedOrders','U') IS NOT NULL AND COL_LENGTH('dbo.HospitalMedOrders','DoseAmount') IS NULL
    ALTER TABLE dbo.HospitalMedOrders ADD DoseAmount decimal(12,3) NULL;
IF OBJECT_ID('dbo.HospitalMedOrders','U') IS NOT NULL AND COL_LENGTH('dbo.HospitalMedOrders','DoseUnit') IS NULL
    ALTER TABLE dbo.HospitalMedOrders ADD DoseUnit nvarchar(10) NULL;

IF OBJECT_ID('dbo.HospitalDoseLimits','U') IS NOT NULL AND COL_LENGTH('dbo.HospitalDoseLimits','MinSingle') IS NULL
    ALTER TABLE dbo.HospitalDoseLimits ADD MinSingle decimal(12,3) NULL;
IF OBJECT_ID('dbo.HospitalDoseLimits','U') IS NOT NULL AND COL_LENGTH('dbo.HospitalDoseLimits','MinAgeYears') IS NULL
    ALTER TABLE dbo.HospitalDoseLimits ADD MinAgeYears decimal(5,2) NULL;
IF OBJECT_ID('dbo.HospitalDoseLimits','U') IS NOT NULL AND COL_LENGTH('dbo.HospitalDoseLimits','MaxAgeYears') IS NULL
    ALTER TABLE dbo.HospitalDoseLimits ADD MaxAgeYears decimal(5,2) NULL;

COMMIT TRANSACTION;
