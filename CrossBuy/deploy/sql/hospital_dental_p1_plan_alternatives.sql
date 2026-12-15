-- ==========================================================================================
-- Dental phase 1 - plan alternatives: a treatment plan phase may be an ALTERNATIVE to another phase of the same plan
-- (the same gap closed by an implant, or a bridge, or a partial denture). The phases of one choice are its options and
-- the patient accepts one; accepting it declines the choice's other pending options in the same save (the application).
--
--   HospitalDentalPlanPhases.OptionOf   int NULL - the phase this one is an alternative to: always the choice's FIRST
--                                       option (NULL on an ordinary phase and on the first option itself).
--
-- The key: (CompanyId, PlanId, OptionOf) references the phases' new UNIQUE (CompanyId, PlanId, ID), so an option can
-- only name a phase of its own plan and its own company - never one of another plan, never one hidden from its company.
-- A phase is not an alternative to itself (CHECK). That OptionOf always names a first option (no chains) is the
-- application's rule (HospitalDentalOptionRules: every alternative is added against the choice's key).
--
-- A new NULL-able column and three new constraints: no existing row is written (every row keeps OptionOf NULL, which
-- every constraint accepts). A missing table THROWs 51891 before anything; everything is read back at the end (THROW
-- 51892 rolls the whole change back). The statements naming the new column run through sp_executesql, so the batch
-- compiles before the column exists.
-- REQUIRED BY THE CODE: the EF model maps OptionOf, so every read of a plan phase (the plans, the chart, the KPIs, the
-- portal's plans) fails without this column. Apply before any build that carries it.
-- LOCK_TIMEOUT: a schema lock not granted within 60 s raises 1222 and XACT_ABORT rolls everything back.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 60000;

IF OBJECT_ID(N'dbo.HospitalDentalPlanPhases', N'U') IS NULL
    THROW 51891, 'HospitalDentalPlanPhases is missing: apply the dental slices first, then run this again.', 1;

BEGIN TRANSACTION;

IF COL_LENGTH(N'dbo.HospitalDentalPlanPhases', N'OptionOf') IS NULL
    ALTER TABLE dbo.HospitalDentalPlanPhases ADD OptionOf int NULL;

-- the key an option names: a phase of the same plan and company
IF OBJECT_ID(N'dbo.UQ_HospitalDentalPlanPhases_Company_Plan_ID', N'UQ') IS NULL
    ALTER TABLE dbo.HospitalDentalPlanPhases ADD CONSTRAINT UQ_HospitalDentalPlanPhases_Company_Plan_ID UNIQUE (CompanyId, PlanId, ID);

IF OBJECT_ID(N'dbo.FK_HospitalDentalPlanPhases_OptionOf', N'F') IS NULL
    EXEC sys.sp_executesql N'ALTER TABLE dbo.HospitalDentalPlanPhases WITH CHECK ADD CONSTRAINT FK_HospitalDentalPlanPhases_OptionOf
        FOREIGN KEY (CompanyId, PlanId, OptionOf) REFERENCES dbo.HospitalDentalPlanPhases (CompanyId, PlanId, ID);';

IF OBJECT_ID(N'dbo.CK_HospitalDentalPlanPhases_OptionOf', N'C') IS NULL
    EXEC sys.sp_executesql N'ALTER TABLE dbo.HospitalDentalPlanPhases WITH CHECK ADD CONSTRAINT CK_HospitalDentalPlanPhases_OptionOf
        CHECK (OptionOf IS NULL OR OptionOf <> ID);';

-- read-back: the column (int, NULL-able); the unique key; the foreign key trusted and enabled on exactly the three pairs
-- CompanyId -> CompanyId, PlanId -> PlanId, OptionOf -> ID; the CHECK trusted
IF NOT EXISTS (SELECT 1 FROM sys.columns c WHERE c.object_id = OBJECT_ID(N'dbo.HospitalDentalPlanPhases') AND c.name = N'OptionOf'
                   AND c.system_type_id = TYPE_ID(N'int') AND c.is_nullable = 1)
   OR OBJECT_ID(N'dbo.UQ_HospitalDentalPlanPhases_Company_Plan_ID', N'UQ') IS NULL
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys fk
                  WHERE fk.name = N'FK_HospitalDentalPlanPhases_OptionOf' AND fk.parent_object_id = OBJECT_ID(N'dbo.HospitalDentalPlanPhases')
                    AND fk.referenced_object_id = OBJECT_ID(N'dbo.HospitalDentalPlanPhases') AND fk.is_not_trusted = 0 AND fk.is_disabled = 0
                    AND (SELECT COUNT(*) FROM sys.foreign_key_columns c WHERE c.constraint_object_id = fk.object_id) = 3
                    AND EXISTS (SELECT 1 FROM sys.foreign_key_columns c WHERE c.constraint_object_id = fk.object_id AND COL_NAME(c.parent_object_id, c.parent_column_id) = N'CompanyId' AND COL_NAME(c.referenced_object_id, c.referenced_column_id) = N'CompanyId')
                    AND EXISTS (SELECT 1 FROM sys.foreign_key_columns c WHERE c.constraint_object_id = fk.object_id AND COL_NAME(c.parent_object_id, c.parent_column_id) = N'PlanId' AND COL_NAME(c.referenced_object_id, c.referenced_column_id) = N'PlanId')
                    AND EXISTS (SELECT 1 FROM sys.foreign_key_columns c WHERE c.constraint_object_id = fk.object_id AND COL_NAME(c.parent_object_id, c.parent_column_id) = N'OptionOf' AND COL_NAME(c.referenced_object_id, c.referenced_column_id) = N'ID'))
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints k WHERE k.name = N'CK_HospitalDentalPlanPhases_OptionOf' AND k.parent_object_id = OBJECT_ID(N'dbo.HospitalDentalPlanPhases') AND k.is_not_trusted = 0 AND k.is_disabled = 0)
    THROW 51892, 'Plan alternatives: the read-back did not find the column and its three constraints as written; nothing was kept.', 1;

COMMIT TRANSACTION;
PRINT 'Plan alternatives: HospitalDentalPlanPhases.OptionOf with its key and check, read back.';
