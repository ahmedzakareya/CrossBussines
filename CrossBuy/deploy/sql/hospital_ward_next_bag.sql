-- ==========================================================================================
-- Hospital SQL-156 - who asks the pharmacy for an infusion's next bag (Primary 2026-12-25). The nursing station's
-- «ask for the next bag» makes a delivery, which is the pharmacy's right. Whether the ward may ask too is the
-- pharmacy's choice, and the default is how it was:
--
--   HospitalPharmacySettings.WardAsksNextBag bit NULL  (NULL or 0 = the pharmacy's right only, as before;
--                                                      1 = the ward's right (Admit) may ask as well)
--
-- No data written: every settings row keeps NULL. No check needed on a bit. No trigger on the table, so no
-- HasTrigger. HARD: EF maps the column, so every read of the pharmacy settings fails without it. Needs
-- hospital_infusion_fill.sql (SQL-151) first. Idempotent.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalPharmacySettings','U') IS NULL OR COL_LENGTH('dbo.HospitalPharmacySettings','InfusionFillWholeBags') IS NULL
    THROW 53562, 'Run the hospital pharmacy slice and hospital_infusion_fill.sql (SQL-151) first.', 1;

IF COL_LENGTH('dbo.HospitalPharmacySettings','WardAsksNextBag') IS NULL
    ALTER TABLE dbo.HospitalPharmacySettings ADD WardAsksNextBag bit NULL;

-- read back: a nullable bit
IF NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalPharmacySettings') AND c.name = 'WardAsksNextBag' AND t.name = 'bit' AND c.is_nullable = 1)
    THROW 53563, 'hospital_ward_next_bag.sql: WardAsksNextBag did not read back as a nullable bit.', 1;

COMMIT TRANSACTION;
