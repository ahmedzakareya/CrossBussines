-- ==========================================================================================
-- Hospital SQL-178 - sg94b: an emergency visit's urgent and STAT orders leave at once (case seven, step f).
--
-- A visit note's test or scan reached the lab or radiology only when the note was signed, and always as Routine: an
-- emergency doctor could not send a STAT blood count or chest film while still writing. An order line now carries its
-- priority, and an emergency visit's Urgent or STAT line is released to the department when the note is saved; it stays
-- on the note and reaches the visit's bill at signing, once, like every other order:
--
--   HospitalEncounterOrders  + Priority   nvarchar(10) NOT NULL DEFAULT N'Routine'  (Routine, Urgent, Stat)
--                            + ReleasedAt datetime2 NULL   (when the line left before the signature; null = at signing)
--                            CK_HospitalEncounterOrders_Priority: one of the three
--                            CK_HospitalEncounterOrders_Released: only an Urgent or Stat line is released early
--   HospitalBillingSettings  + ErStatFromEsi tinyint NULL  (a new emergency order starts as Stat at this triage level
--                            or a more urgent one; NULL = off, the default)
--                            CK_HospitalBillingSettings_ErStatFromEsi: NULL or 1 to 5
--
-- Blast radius: two existing tables, three new columns (one NOT NULL with a default, so every existing line becomes
-- Routine and unreleased, which is what it was), one default and three checks, all trusted. No key, no index, no
-- trigger. No data written beyond the default. Idempotent. Needs the visit orders and the billing settings
-- (hospital_h6_billing.sql) first. Guard error 53695; read-back error 53696.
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

IF OBJECT_ID('dbo.HospitalEncounterOrders','U') IS NULL OR OBJECT_ID('dbo.HospitalBillingSettings','U') IS NULL
    THROW 53695, 'Run the hospital billing slice (visit orders and billing settings) first.', 1;

-- 1. an order line's priority and the moment it left early
IF COL_LENGTH('dbo.HospitalEncounterOrders','Priority') IS NULL
    ALTER TABLE dbo.HospitalEncounterOrders ADD Priority nvarchar(10) NOT NULL CONSTRAINT DF_HospitalEncounterOrders_Priority DEFAULT N'Routine';
IF COL_LENGTH('dbo.HospitalEncounterOrders','ReleasedAt') IS NULL
    ALTER TABLE dbo.HospitalEncounterOrders ADD ReleasedAt datetime2 NULL;
-- 2. the setting: off (NULL) unless a company picks a triage level
IF COL_LENGTH('dbo.HospitalBillingSettings','ErStatFromEsi') IS NULL
    ALTER TABLE dbo.HospitalBillingSettings ADD ErStatFromEsi tinyint NULL;
-- the statements below name the columns added above, so they are compiled after them
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalEncounterOrders_Priority')
    EXEC sp_executesql N'ALTER TABLE dbo.HospitalEncounterOrders WITH CHECK ADD CONSTRAINT CK_HospitalEncounterOrders_Priority CHECK (Priority IN (N''Routine'', N''Urgent'', N''Stat''))';
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalEncounterOrders_Released')
    EXEC sp_executesql N'ALTER TABLE dbo.HospitalEncounterOrders WITH CHECK ADD CONSTRAINT CK_HospitalEncounterOrders_Released CHECK (ReleasedAt IS NULL OR Priority <> N''Routine'')';
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalBillingSettings_ErStatFromEsi')
    EXEC sp_executesql N'ALTER TABLE dbo.HospitalBillingSettings WITH CHECK ADD CONSTRAINT CK_HospitalBillingSettings_ErStatFromEsi CHECK (ErStatFromEsi IS NULL OR ErStatFromEsi BETWEEN 1 AND 5)';

-- read back: what was written is what is there
IF NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalEncounterOrders') AND c.name = 'Priority' AND t.name = 'nvarchar' AND c.max_length = 20 AND c.is_nullable = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalEncounterOrders') AND c.name = 'ReleasedAt' AND t.name = 'datetime2' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalBillingSettings') AND c.name = 'ErStatFromEsi' AND t.name = 'tinyint' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.default_constraints WHERE name = 'DF_HospitalEncounterOrders_Priority' AND definition LIKE '%Routine%')
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalEncounterOrders_Priority' AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalEncounterOrders_Released' AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalBillingSettings_ErStatFromEsi' AND is_not_trusted = 0 AND is_disabled = 0)
    THROW 53696, 'hospital_er_order_priority.sql did not read back as written.', 1;
COMMIT TRANSACTION;
