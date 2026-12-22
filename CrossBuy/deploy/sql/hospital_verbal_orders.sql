-- ==========================================================================================
-- Hospital SQL-129 - verbal and telephone medication orders, read back and signed (assessment report, Phase B).
-- Where the hospital allows it (pharmacy settings), a nurse writes the order a doctor gives aloud or by telephone,
-- reads it back and ticks that the doctor confirmed it; the order stands in the doctor's name, and the doctor signs
-- it within the hours the hospital sets.
--
--   HospitalMedOrders          + OrderMode (Verbal / Phone; empty for the doctor's own written order),
--                                ReceivedByEmployeeId, ReadBackAt, SignedAt, SignedByEmployeeId
--   HospitalPharmacySettings   + VerbalOrders (off by default: no company changes behaviour), VerbalSignHours (24)
--
-- Seven columns and two check constraints. No data written. Idempotent.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalMedOrders','U') IS NULL OR OBJECT_ID('dbo.HospitalPharmacySettings','U') IS NULL
    THROW 52740, 'Run the pharmacy and nursing slices first (hospital_h10_pharmacy.sql, hospital_h14_nursing.sql).', 1;

IF COL_LENGTH('dbo.HospitalMedOrders', 'OrderMode') IS NULL
    ALTER TABLE dbo.HospitalMedOrders ADD OrderMode varchar(8) NULL;
IF COL_LENGTH('dbo.HospitalMedOrders', 'ReceivedByEmployeeId') IS NULL
    ALTER TABLE dbo.HospitalMedOrders ADD ReceivedByEmployeeId int NULL;
IF COL_LENGTH('dbo.HospitalMedOrders', 'ReadBackAt') IS NULL
    ALTER TABLE dbo.HospitalMedOrders ADD ReadBackAt datetime2 NULL;
IF COL_LENGTH('dbo.HospitalMedOrders', 'SignedAt') IS NULL
    ALTER TABLE dbo.HospitalMedOrders ADD SignedAt datetime2 NULL;
IF COL_LENGTH('dbo.HospitalMedOrders', 'SignedByEmployeeId') IS NULL
    ALTER TABLE dbo.HospitalMedOrders ADD SignedByEmployeeId int NULL;
IF COL_LENGTH('dbo.HospitalPharmacySettings', 'VerbalOrders') IS NULL
    ALTER TABLE dbo.HospitalPharmacySettings ADD VerbalOrders bit NOT NULL CONSTRAINT DF_HospitalPharmacySettings_VerbalOrders DEFAULT 0;
IF COL_LENGTH('dbo.HospitalPharmacySettings', 'VerbalSignHours') IS NULL
    ALTER TABLE dbo.HospitalPharmacySettings ADD VerbalSignHours int NOT NULL CONSTRAINT DF_HospitalPharmacySettings_VerbalSignHours DEFAULT 24;

-- the checks name columns added above, so they compile when they run
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalMedOrders') AND name = 'CK_HospitalMedOrders_OrderMode')
    EXEC(N'ALTER TABLE dbo.HospitalMedOrders WITH CHECK ADD CONSTRAINT CK_HospitalMedOrders_OrderMode CHECK (OrderMode IS NULL OR OrderMode IN (''Verbal'', ''Phone''));');
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalPharmacySettings') AND name = 'CK_HospitalPharmacySettings_VerbalSignHours')
    EXEC(N'ALTER TABLE dbo.HospitalPharmacySettings WITH CHECK ADD CONSTRAINT CK_HospitalPharmacySettings_VerbalSignHours CHECK (VerbalSignHours BETWEEN 1 AND 168);');

-- read back: the seven columns as written and both checks trusted
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalMedOrders') AND name = 'OrderMode' AND is_nullable = 1 AND max_length = 8)
   OR NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalMedOrders') AND name = 'ReceivedByEmployeeId' AND is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalMedOrders') AND name = 'ReadBackAt' AND is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalMedOrders') AND name = 'SignedAt' AND is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalMedOrders') AND name = 'SignedByEmployeeId' AND is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalPharmacySettings') AND name = 'VerbalOrders' AND is_nullable = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalPharmacySettings') AND name = 'VerbalSignHours' AND is_nullable = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalMedOrders') AND name = 'CK_HospitalMedOrders_OrderMode' AND is_not_trusted = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalPharmacySettings') AND name = 'CK_HospitalPharmacySettings_VerbalSignHours' AND is_not_trusted = 0)
    THROW 52741, 'hospital_verbal_orders.sql did not read back as written.', 1;

COMMIT TRANSACTION;
