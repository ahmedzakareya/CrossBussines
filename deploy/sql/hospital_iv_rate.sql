-- ==========================================================================================
-- Hospital SQL-148 - an infusion order carries its rate as numbers (structured IV rate).
-- A continuous intravenous order states its rate and unit (mL/h, or a dose rate: mcg/kg/min, mg/h, units/h with the
-- dosing weight and the bag's strength), the volume to be infused and the duration. The rate in mL/h is worked out by
-- the server at order entry and kept with the order; the pump programme reads it instead of parsing the dose text.
-- An order is never edited after entry (it is stopped and written again), so RateMlH is computed on one path only.
--
--   HospitalMedOrders  + RateValue decimal(10,3) NULL, RateUnit nvarchar(16) NULL
--                      + WeightKg decimal(6,2) NULL
--                      + ConcAmount decimal(12,4) NULL, ConcUnit nvarchar(8) NULL, ConcVolumeMl decimal(10,2) NULL
--                      + RateMlH decimal(10,2) NULL, VtbiMl decimal(10,2) NULL, DurationMin int NULL
--                      + CK_HospitalMedOrders_IvRate (units, ranges, and what each unit needs)
--
-- Idempotent. No data written: every order written before keeps NULL (its rate is still read from its text).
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

IF OBJECT_ID('dbo.HospitalMedOrders','U') IS NULL OR COL_LENGTH('dbo.HospitalMedOrders','DoseAmount') IS NULL
    THROW 53440, 'Run the medication orders slice and hospital_gap02_drug_safety.sql first.', 1;

IF COL_LENGTH('dbo.HospitalMedOrders','RateValue') IS NULL    ALTER TABLE dbo.HospitalMedOrders ADD RateValue decimal(10,3) NULL;
IF COL_LENGTH('dbo.HospitalMedOrders','RateUnit') IS NULL     ALTER TABLE dbo.HospitalMedOrders ADD RateUnit nvarchar(16) NULL;
IF COL_LENGTH('dbo.HospitalMedOrders','WeightKg') IS NULL     ALTER TABLE dbo.HospitalMedOrders ADD WeightKg decimal(6,2) NULL;
IF COL_LENGTH('dbo.HospitalMedOrders','ConcAmount') IS NULL   ALTER TABLE dbo.HospitalMedOrders ADD ConcAmount decimal(12,4) NULL;
IF COL_LENGTH('dbo.HospitalMedOrders','ConcUnit') IS NULL     ALTER TABLE dbo.HospitalMedOrders ADD ConcUnit nvarchar(8) NULL;
IF COL_LENGTH('dbo.HospitalMedOrders','ConcVolumeMl') IS NULL ALTER TABLE dbo.HospitalMedOrders ADD ConcVolumeMl decimal(10,2) NULL;
IF COL_LENGTH('dbo.HospitalMedOrders','RateMlH') IS NULL      ALTER TABLE dbo.HospitalMedOrders ADD RateMlH decimal(10,2) NULL;
IF COL_LENGTH('dbo.HospitalMedOrders','VtbiMl') IS NULL       ALTER TABLE dbo.HospitalMedOrders ADD VtbiMl decimal(10,2) NULL;
IF COL_LENGTH('dbo.HospitalMedOrders','DurationMin') IS NULL  ALTER TABLE dbo.HospitalMedOrders ADD DurationMin int NULL;

-- the check names the columns added above, so it is compiled after them
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalMedOrders_IvRate')
    -- every comparison is NULL-guarded: a CHECK that comes out UNKNOWN passes, so a bare WeightKg >= 0.3 would let a NULL in
    EXEC(N'ALTER TABLE dbo.HospitalMedOrders WITH CHECK ADD CONSTRAINT CK_HospitalMedOrders_IvRate CHECK ((
        (RateUnit IS NULL AND RateValue IS NULL AND RateMlH IS NULL AND WeightKg IS NULL AND ConcAmount IS NULL AND ConcUnit IS NULL AND ConcVolumeMl IS NULL)
     OR (RateUnit IS NOT NULL AND RateUnit IN (N''mL/h'',N''mcg/kg/min'',N''mg/h'',N''units/h'')
         AND RateValue IS NOT NULL AND RateValue > 0 AND RateMlH IS NOT NULL AND RateMlH >= 0.1 AND RateMlH <= 999
         AND (RateUnit <> N''mcg/kg/min'' OR (WeightKg IS NOT NULL AND WeightKg >= 0.3 AND WeightKg <= 400))
         AND (RateUnit = N''mL/h'' OR (ConcAmount IS NOT NULL AND ConcAmount > 0 AND ConcVolumeMl IS NOT NULL AND ConcVolumeMl > 0
                                       AND ConcUnit IS NOT NULL AND ConcUnit IN (N''mcg'',N''mg'',N''units''))))
    ) AND (VtbiMl IS NULL OR (RateUnit IS NOT NULL AND VtbiMl > 0 AND VtbiMl <= 5000))
      AND (DurationMin IS NULL OR (RateUnit IS NOT NULL AND DurationMin >= 1 AND DurationMin <= 10080)))');

-- read back: the nine columns, nullable, and the trusted check
IF (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalMedOrders') AND is_nullable = 1
    AND name IN ('RateValue','RateUnit','WeightKg','ConcAmount','ConcUnit','ConcVolumeMl','RateMlH','VtbiMl','DurationMin')) <> 9
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalMedOrders_IvRate' AND is_not_trusted = 0 AND is_disabled = 0)
    THROW 53441, 'hospital_iv_rate.sql did not read back as written.', 1;

COMMIT TRANSACTION;
