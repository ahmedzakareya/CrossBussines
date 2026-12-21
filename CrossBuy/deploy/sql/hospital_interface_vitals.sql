-- ==========================================================================================
-- Hospital SQL-121 - bedside monitors as a machine interface (owner 2026-12-20: device linking comes first): a
-- monitor or its central station sends each set of vital signs (HL7 v2 ORU^R01) by HTTPS or MLLP with its own key,
-- instead of a nurse pasting it on Inpatient > Bedside monitors. The set goes through the same receive path and
-- still waits for a nurse to accept it before it is charted.
--
--   HospitalInterfaces      Kind may be 'VitalSigns'
--
-- A widened CHECK only. No table is created, no data written. Idempotent.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalInterfaces','U') IS NULL
    THROW 52670, 'Run the hospital interface slice first.', 1;

IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalInterfaces_Kind' AND definition NOT LIKE '%VitalSigns%')
    ALTER TABLE dbo.HospitalInterfaces DROP CONSTRAINT CK_HospitalInterfaces_Kind;
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalInterfaces_Kind')
    ALTER TABLE dbo.HospitalInterfaces WITH CHECK ADD CONSTRAINT CK_HospitalInterfaces_Kind CHECK (Kind IN ('LabResults', 'ImagingWorklist', 'CardioResults', 'ClinicalRead', 'NerveResults', 'VitalSigns'));

-- read back: one trusted kind check that takes every kind, the earlier ones included
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalInterfaces_Kind' AND is_not_trusted = 0
               AND definition LIKE '%LabResults%' AND definition LIKE '%ImagingWorklist%' AND definition LIKE '%CardioResults%'
               AND definition LIKE '%ClinicalRead%' AND definition LIKE '%NerveResults%' AND definition LIKE '%VitalSigns%')
    THROW 52671, 'hospital_interface_vitals.sql did not read back as written.', 1;

COMMIT TRANSACTION;
