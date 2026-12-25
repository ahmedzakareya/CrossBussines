-- ==========================================================================================
-- Hospital SQL-158 - the accreditation indicators (sg34, Primary 2026-12-25): six measures join the quality screen
-- (early warnings answered on time, ED door to doctor, left without being seen, restraint, restraint checks on time,
-- hospital-acquired pressure injuries), and the incident register gains the kind the last one counts.
--
--   CK_HospitalIncidents_Kind              re-created WITH CHECK with N'PressureInjury' added (a pressure injury
--                                          that began in the hospital; one present on admission is not an incident)
--   CK_HospitalQualityTargets_Indicator    re-created WITH CHECK with the six new codes, so each can take a target
--
-- Idempotent: a check that already names the new values is left alone. No data written. Every existing row
-- passes both checks (the lists only grow); WITH CHECK proves it, and the read-back THROWs if either is untrusted.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalIncidents','U') IS NULL OR OBJECT_ID('dbo.HospitalQualityTargets','U') IS NULL
    THROW 53584, 'Run hospital_h45_incidents.sql and hospital_h81_quality_targets.sql first.', 1;

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalIncidents_Kind' AND parent_object_id = OBJECT_ID('dbo.HospitalIncidents')
        AND definition LIKE '%PressureInjury%')
BEGIN
    IF OBJECT_ID('dbo.CK_HospitalIncidents_Kind','C') IS NOT NULL
        ALTER TABLE dbo.HospitalIncidents DROP CONSTRAINT CK_HospitalIncidents_Kind;
    ALTER TABLE dbo.HospitalIncidents WITH CHECK ADD CONSTRAINT CK_HospitalIncidents_Kind
        CHECK (Kind IN (N'MedicationError', N'Fall', N'WrongPatient', N'EquipmentFailure', N'Infection', N'PressureInjury', N'Other'));
END;

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalQualityTargets_Indicator' AND parent_object_id = OBJECT_ID('dbo.HospitalQualityTargets')
        AND definition LIKE '%RestraintChecks%')
BEGIN
    IF OBJECT_ID('dbo.CK_HospitalQualityTargets_Indicator','C') IS NOT NULL
        ALTER TABLE dbo.HospitalQualityTargets DROP CONSTRAINT CK_HospitalQualityTargets_Indicator;
    ALTER TABLE dbo.HospitalQualityTargets WITH CHECK ADD CONSTRAINT CK_HospitalQualityTargets_Indicator
        CHECK (Indicator IN ('Alos','Occupancy','Readmission30','Mortality','Hai','Falls','MedErrors','MedRec24h','ConsultOnTime','ChartOnTime','Satisfaction','Nps',
                             'EwsOnTime','EdDoorToDoctor','EdLwbs','Restraint','RestraintChecks','PressureInjury'));
END;

-- read back: both checks name the new values, and both are trusted and enabled
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalIncidents_Kind' AND parent_object_id = OBJECT_ID('dbo.HospitalIncidents')
        AND definition LIKE '%PressureInjury%' AND definition LIKE '%MedicationError%' AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalQualityTargets_Indicator' AND parent_object_id = OBJECT_ID('dbo.HospitalQualityTargets')
        AND definition LIKE '%EwsOnTime%' AND definition LIKE '%EdDoorToDoctor%' AND definition LIKE '%EdLwbs%' AND definition LIKE '%RestraintChecks%'
        AND definition LIKE '%PressureInjury%' AND definition LIKE '%Nps%' AND is_not_trusted = 0 AND is_disabled = 0)
    THROW 53585, 'hospital_quality_accreditation.sql did not read back as written.', 1;

COMMIT TRANSACTION;
