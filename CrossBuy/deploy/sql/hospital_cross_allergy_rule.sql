-- ==========================================================================================
-- Hospital SQL-192 - a penicillin allergy meeting a cephalosporin (sg110). Order 1061 (ceftriaxone for a patient recorded
-- as allergic to penicillin) went through with its caution in a toast after the save, nothing kept, and the pharmacy's
-- screens did not check it at all. The pharmacy now chooses what the order asks, and a caution read is kept.
--
--   HospitalPharmacySettings   + CrossAllergy varchar(7) NOT NULL DEFAULT 'reason', CHECK IN ('reason','caution')
--                                 'reason' (the default): the order stops until the doctor writes why it is still right;
--                                 'caution': it goes once the doctor ticks that the caution was read.
--   HospitalAlertOverrides     + Acknowledged bit NOT NULL DEFAULT 0 - the row is a caution ticked as read (no reason),
--                                 not an alert gone past.
--
-- Two columns, no data written: existing override rows read 0 (they are overrides), and every company reads 'reason'.
-- Idempotent.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalPharmacySettings','U') IS NULL OR OBJECT_ID('dbo.HospitalAlertOverrides','U') IS NULL
    THROW 53900, 'Run the pharmacy and drug-safety slices first (hospital_h73_drug_safety.sql).', 1;

IF COL_LENGTH('dbo.HospitalPharmacySettings', 'CrossAllergy') IS NULL
    ALTER TABLE dbo.HospitalPharmacySettings ADD CrossAllergy varchar(7) NOT NULL
        CONSTRAINT DF_HospitalPharmacySettings_CrossAllergy DEFAULT 'reason'
        CONSTRAINT CK_HospitalPharmacySettings_CrossAllergy CHECK (CrossAllergy IN ('reason', 'caution'));

IF COL_LENGTH('dbo.HospitalAlertOverrides', 'Acknowledged') IS NULL
    ALTER TABLE dbo.HospitalAlertOverrides ADD Acknowledged bit NOT NULL
        CONSTRAINT DF_HospitalAlertOverrides_Acknowledged DEFAULT 0;

-- read back: both columns as written, and the check trusted
IF NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalPharmacySettings') AND c.name = 'CrossAllergy' AND t.name = 'varchar' AND c.max_length = 7 AND c.is_nullable = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalPharmacySettings')
                  AND name = 'CK_HospitalPharmacySettings_CrossAllergy' AND is_not_trusted = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
                  WHERE c.object_id = OBJECT_ID('dbo.HospitalAlertOverrides') AND c.name = 'Acknowledged' AND t.name = 'bit' AND c.is_nullable = 0)
    THROW 53901, 'hospital_cross_allergy_rule.sql did not read back as written.', 1;

COMMIT TRANSACTION;
GO
