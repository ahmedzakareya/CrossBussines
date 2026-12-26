-- ==========================================================================================
-- Hospital SQL-179 - sg94c: a test or a scan cancelled before work starts, from a visit as from a stay.
--
-- A stay's test or scan (H75) could be cancelled before work started; a visit's (clinic or emergency) could not, once it
-- had reached the lab or radiology: a wrong STAT order stayed in the worklist and on the bill. A visit's line now keeps
-- why, when and by whom it was cancelled (the department's own order is deleted, as for a stay), and the bill line it was
-- charged on, so the charge comes off an open bill or a closed bill gets a credit note. Who may cancel is a setting:
--
--   HospitalEncounterOrders  + CancelledAt datetime2 NULL, CancelledByEmployeeId int NULL, CancelReason nvarchar(300) NULL
--                            CK_HospitalEncounterOrders_Cancel: all three set, or none
--                            + BillLineId int NULL   (the line charged at signing; no key - an open bill's line is
--                            removed when the order is cancelled, and this is cleared with it)
--   HospitalBillingSettings  + OrderCancelBy nvarchar(10) NULL   (NULL = only the ordering doctor, the default;
--                            Doctors = any doctor; Clinical = doctors and nurses - visits and stays alike)
--                            CK_HospitalBillingSettings_OrderCancelBy: NULL, Doctors or Clinical
--
-- Blast radius: two existing tables, five new NULL columns, two checks, all trusted. No key, no index, no trigger, no
-- data written. Every existing line reads as not cancelled and not linked; every company as the ordering doctor only.
-- Idempotent. Needs hospital_h6_billing.sql first. Guard error 53697; read-back error 53698.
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
    THROW 53697, 'Run the hospital billing slice (visit orders and billing settings) first.', 1;

-- 1. a visit's line cancelled after it reached the department, and the bill line it was charged on
IF COL_LENGTH('dbo.HospitalEncounterOrders','CancelledAt') IS NULL
    ALTER TABLE dbo.HospitalEncounterOrders ADD CancelledAt datetime2 NULL;
IF COL_LENGTH('dbo.HospitalEncounterOrders','CancelledByEmployeeId') IS NULL
    ALTER TABLE dbo.HospitalEncounterOrders ADD CancelledByEmployeeId int NULL;
IF COL_LENGTH('dbo.HospitalEncounterOrders','CancelReason') IS NULL
    ALTER TABLE dbo.HospitalEncounterOrders ADD CancelReason nvarchar(300) NULL;
IF COL_LENGTH('dbo.HospitalEncounterOrders','BillLineId') IS NULL
    ALTER TABLE dbo.HospitalEncounterOrders ADD BillLineId int NULL;
-- 2. the setting: the ordering doctor only (NULL) unless a company widens it
IF COL_LENGTH('dbo.HospitalBillingSettings','OrderCancelBy') IS NULL
    ALTER TABLE dbo.HospitalBillingSettings ADD OrderCancelBy nvarchar(10) NULL;
-- the statements below name the columns added above, so they are compiled after them
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalEncounterOrders_Cancel')
    EXEC sp_executesql N'ALTER TABLE dbo.HospitalEncounterOrders WITH CHECK ADD CONSTRAINT CK_HospitalEncounterOrders_Cancel CHECK ((CancelledAt IS NULL AND CancelledByEmployeeId IS NULL AND CancelReason IS NULL) OR (CancelledAt IS NOT NULL AND CancelledByEmployeeId IS NOT NULL AND CancelReason IS NOT NULL))';
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalBillingSettings_OrderCancelBy')
    EXEC sp_executesql N'ALTER TABLE dbo.HospitalBillingSettings WITH CHECK ADD CONSTRAINT CK_HospitalBillingSettings_OrderCancelBy CHECK (OrderCancelBy IS NULL OR OrderCancelBy IN (N''Doctors'', N''Clinical''))';

-- read back: what was written is what is there
IF NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalEncounterOrders') AND c.name = 'CancelledAt' AND t.name = 'datetime2' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalEncounterOrders') AND c.name = 'CancelledByEmployeeId' AND t.name = 'int' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalEncounterOrders') AND c.name = 'CancelReason' AND t.name = 'nvarchar' AND c.max_length = 600 AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalEncounterOrders') AND c.name = 'BillLineId' AND t.name = 'int' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalBillingSettings') AND c.name = 'OrderCancelBy' AND t.name = 'nvarchar' AND c.max_length = 20 AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalEncounterOrders_Cancel' AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalBillingSettings_OrderCancelBy' AND is_not_trusted = 0 AND is_disabled = 0)
    THROW 53698, 'hospital_order_cancel.sql did not read back as written.', 1;
COMMIT TRANSACTION;
