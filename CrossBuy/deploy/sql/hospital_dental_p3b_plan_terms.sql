-- ==========================================================================================
-- Dental phase 3b - payment terms on ANY treatment plan (until now only an orthodontic contract had instalments).
--
--   HospitalDentalPlans.DepositRequired   the deposit the patient pays before the work starts (NULL = none)
--   HospitalDentalPlans.Instalments       how many monthly instalments the rest is split into (NULL = paid as done)
--   HospitalDentalPlans.FirstDueOn        the date the first instalment falls due
--   HospitalPatientDeposits.DentalPlanId  the plan a deposit was taken for (H143 deposits; NULL = a general deposit)
--
-- The money itself is an H143 patient deposit: taken into the cashier's shift and posted to the patient-deposits
-- account, then used on the bills the plan's work produces. No new money table.
--
-- Additive, idempotent, every column NULLable (no row is written). Each table is guarded on its own; a missing one
-- is skipped. Read sys.columns afterwards: a clean exit alone does not prove every column landed.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalDentalPlans','U') IS NOT NULL AND COL_LENGTH('dbo.HospitalDentalPlans','DepositRequired') IS NULL
    ALTER TABLE dbo.HospitalDentalPlans ADD DepositRequired decimal(18,3) NULL;

IF OBJECT_ID('dbo.HospitalDentalPlans','U') IS NOT NULL AND COL_LENGTH('dbo.HospitalDentalPlans','Instalments') IS NULL
    ALTER TABLE dbo.HospitalDentalPlans ADD Instalments int NULL;

IF OBJECT_ID('dbo.HospitalDentalPlans','U') IS NOT NULL AND COL_LENGTH('dbo.HospitalDentalPlans','FirstDueOn') IS NULL
    ALTER TABLE dbo.HospitalDentalPlans ADD FirstDueOn date NULL;

IF OBJECT_ID('dbo.HospitalPatientDeposits','U') IS NOT NULL AND COL_LENGTH('dbo.HospitalPatientDeposits','DentalPlanId') IS NULL
    ALTER TABLE dbo.HospitalPatientDeposits ADD DentalPlanId int NULL;

-- the plan's deposits are read on every plan page: a seek, not a scan (live is SQL Express)
IF OBJECT_ID('dbo.HospitalPatientDeposits','U') IS NOT NULL AND COL_LENGTH('dbo.HospitalPatientDeposits','DentalPlanId') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_HospitalPatientDeposits_DentalPlan' AND object_id = OBJECT_ID('dbo.HospitalPatientDeposits'))
    EXEC('CREATE INDEX IX_HospitalPatientDeposits_DentalPlan ON dbo.HospitalPatientDeposits (CompanyId, DentalPlanId) WHERE DentalPlanId IS NOT NULL');

COMMIT TRANSACTION;
