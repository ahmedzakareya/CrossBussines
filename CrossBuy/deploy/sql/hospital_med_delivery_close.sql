-- ==========================================================================================
-- Hospital SQL-183 - sg101: a medicine delivery is closed through its own steps, never left behind.
--
-- A dose given straight from the nursing chart while its delivery was still on its way skipped the delivery's bill line,
-- and a discharge stopped the stay's orders but left a received delivery open for ever (MR-000018, test patient 30).
-- The chart now refuses that dose and points to the delivery; a discharge refuses while a delivery is open, unless the
-- hospital chose to cancel it with its return to the pharmacy; and a delivery whose dose was already charted directly is
-- closed on that chart entry: no second entry, the bill line added, nothing returned to stock.
--
--   HospitalPharmacySettings  + DischargeReturnsDeliveries bit NULL  (NULL or 0 = a discharge refuses while a delivery is
--                                                                      open, the default; 1 = it cancels it, the dose back
--                                                                      to the pharmacy store)
--   HospitalMedDeliveries     + ChartLinkReason nvarchar(300) NULL     (why the dose was charted directly)
--                             + ChartLinkedByEmployeeId int NULL       (who closed the delivery on the chart entry)
--                             + ChartLinkedAt datetime2 NULL           (when)
--                             CK_HospitalMedDeliveries_ChartLink: the three together, and only on a given delivery
--                             UX_HospitalMedDeliveries_MarEntryId: one chart entry closes one delivery at most
--
-- Blast radius: two existing tables, four nullable columns, one trusted check and one filtered unique index. No key, no
-- trigger, no data written. The unique index refuses loudly if two deliveries already name one chart entry (none do in a
-- delivery-made entry: each step 5 writes its own). Idempotent. Needs hospital_h21_med_routing.sql and the pharmacy
-- settings first. Guard error 53705; read-back error 53706.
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

IF OBJECT_ID('dbo.HospitalMedDeliveries','U') IS NULL OR OBJECT_ID('dbo.HospitalPharmacySettings','U') IS NULL
    THROW 53705, 'Run the medication routing slice (hospital_h21_med_routing.sql) and the pharmacy settings first.', 1;

-- 1. the hospital's choice for a discharge with a delivery still open
IF COL_LENGTH('dbo.HospitalPharmacySettings','DischargeReturnsDeliveries') IS NULL
    ALTER TABLE dbo.HospitalPharmacySettings ADD DischargeReturnsDeliveries bit NULL;
-- 2. a delivery closed on a dose the chart already holds
IF COL_LENGTH('dbo.HospitalMedDeliveries','ChartLinkReason') IS NULL
    ALTER TABLE dbo.HospitalMedDeliveries ADD ChartLinkReason nvarchar(300) NULL;
IF COL_LENGTH('dbo.HospitalMedDeliveries','ChartLinkedByEmployeeId') IS NULL
    ALTER TABLE dbo.HospitalMedDeliveries ADD ChartLinkedByEmployeeId int NULL;
IF COL_LENGTH('dbo.HospitalMedDeliveries','ChartLinkedAt') IS NULL
    ALTER TABLE dbo.HospitalMedDeliveries ADD ChartLinkedAt datetime2 NULL;
-- the statements below name the columns added above, so they are compiled after them
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalMedDeliveries_ChartLink' AND parent_object_id = OBJECT_ID('dbo.HospitalMedDeliveries'))
    EXEC sp_executesql N'ALTER TABLE dbo.HospitalMedDeliveries WITH CHECK ADD CONSTRAINT CK_HospitalMedDeliveries_ChartLink CHECK (
        (ChartLinkedAt IS NULL AND ChartLinkReason IS NULL AND ChartLinkedByEmployeeId IS NULL)
        OR (ChartLinkedAt IS NOT NULL AND ChartLinkReason IS NOT NULL AND MarEntryId IS NOT NULL AND Stage = 5))';
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_HospitalMedDeliveries_MarEntryId' AND object_id = OBJECT_ID('dbo.HospitalMedDeliveries'))
    EXEC sp_executesql N'CREATE UNIQUE INDEX UX_HospitalMedDeliveries_MarEntryId ON dbo.HospitalMedDeliveries (MarEntryId) WHERE MarEntryId IS NOT NULL';

-- read back: what was written is what is there
IF NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalPharmacySettings') AND c.name = 'DischargeReturnsDeliveries' AND t.name = 'bit' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalMedDeliveries') AND c.name = 'ChartLinkReason' AND t.name = 'nvarchar' AND c.max_length = 600 AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalMedDeliveries') AND c.name = 'ChartLinkedByEmployeeId' AND t.name = 'int' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalMedDeliveries') AND c.name = 'ChartLinkedAt' AND t.name = 'datetime2' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalMedDeliveries_ChartLink' AND parent_object_id = OBJECT_ID('dbo.HospitalMedDeliveries')
                  AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_HospitalMedDeliveries_MarEntryId' AND object_id = OBJECT_ID('dbo.HospitalMedDeliveries')
                  AND is_unique = 1 AND has_filter = 1)
    THROW 53706, 'hospital_med_delivery_close.sql: the columns, the check or the unique index did not read back as written.', 1;

COMMIT TRANSACTION;
