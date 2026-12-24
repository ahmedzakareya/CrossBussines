-- ==========================================================================================
-- Hospital SQL-151 - the pharmacy's cart fill supplies a continuous infusion in BAGS (Primary 2026-12-24): one
-- delivery per bag, the bags the fill window needs less the running bag and the bags already waiting. How the bags
-- are counted is the pharmacy's choice:
--
--   HospitalPharmacySettings.InfusionFillWholeBags bit NULL  (NULL or 0 = round up: a part of a bag needed sends a
--                                                             whole one, the safer rule; 1 = only whole bags needed)
--
-- No data written: every settings row keeps NULL, the round-up rule. No check needed on a bit. No trigger on the
-- table, so no HasTrigger. HARD: EF maps the column, so every read of the pharmacy settings fails without it. Needs
-- hospital_infusion_pause.sql (SQL-150) first: the bag hang hours cap a bag's useful volume. Idempotent.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalPharmacySettings','U') IS NULL OR COL_LENGTH('dbo.HospitalPharmacySettings','BagHangHours') IS NULL
    THROW 53470, 'Run the hospital pharmacy slice and hospital_infusion_pause.sql (SQL-150) first.', 1;

IF COL_LENGTH('dbo.HospitalPharmacySettings','InfusionFillWholeBags') IS NULL
    ALTER TABLE dbo.HospitalPharmacySettings ADD InfusionFillWholeBags bit NULL;

-- read back: a nullable bit
IF NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalPharmacySettings') AND c.name = 'InfusionFillWholeBags' AND t.name = 'bit' AND c.is_nullable = 1)
    THROW 53471, 'hospital_infusion_fill.sql: InfusionFillWholeBags did not read back as a nullable bit.', 1;

COMMIT TRANSACTION;
