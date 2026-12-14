-- ==========================================================================================
-- Dental phase 3f - the patient accepts a treatment-plan phase in the patient portal, with an electronic signature.
--
--   HospitalDentalPlanPhases.SignedPortalAccountId  the portal account that signed (NULL = decided at the desk)
--   HospitalDentalPlanPhases.SignedFromIp           the address the signature came from (nvarchar(45): IPv6 fits)
--
-- The typed name goes into the existing Signatory column, the time into DecidedAt; DecidedByEmployeeId stays NULL.
-- Additive, idempotent, both columns NULLable: no existing row is written or checked.
-- Refuses loudly: a missing table THROWs 51811; a column that did not land THROWs 51812.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;

IF OBJECT_ID('dbo.HospitalDentalPlanPhases','U') IS NULL
    THROW 51811, 'HospitalDentalPlanPhases is missing: apply the dental treatment-plan slices first, then run this again.', 1;

BEGIN TRANSACTION;

IF COL_LENGTH('dbo.HospitalDentalPlanPhases','SignedPortalAccountId') IS NULL
    ALTER TABLE dbo.HospitalDentalPlanPhases ADD SignedPortalAccountId int NULL;

IF COL_LENGTH('dbo.HospitalDentalPlanPhases','SignedFromIp') IS NULL
    ALTER TABLE dbo.HospitalDentalPlanPhases ADD SignedFromIp nvarchar(45) NULL;

COMMIT TRANSACTION;

IF COL_LENGTH('dbo.HospitalDentalPlanPhases','SignedPortalAccountId') IS NULL OR COL_LENGTH('dbo.HospitalDentalPlanPhases','SignedFromIp') IS NULL
    THROW 51812, 'A 3f column did not land on HospitalDentalPlanPhases: read sys.columns and run this again.', 1;
