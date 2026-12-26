-- ==========================================================================================
-- Hospital SQL-185 - sg103: a cardiology study is charged, once, when it is reported.
--
-- An ECG, an echo or a Holter recording was requested and reported with no visit, no bill and no line: the study cost the
-- patient nothing although the price list holds ECG and echo services (found on case eight, cardiology, test patient 42).
-- A study now belongs to the visit it was requested on, and its report adds the service the hospital maps to its kind
-- on that visit's bill (or, when that bill is already closed, on the patient's own open bill, said on screen). A kind
-- with no service mapped refuses the report, unless the hospital chose that cardiology studies are not charged.
--
--   HospitalBillingSettings  + CardioEcgServiceId int NULL     (the service an ECG is charged as)
--                            + CardioEchoServiceId int NULL    (an echocardiogram)
--                            + CardioHolterServiceId int NULL  (a Holter recording)
--                            + CardioStudiesFree bit NOT NULL DEFAULT 0  (1 = cardiology studies are not charged)
--   HospitalCardioStudies    + EncounterId int NULL            (the visit the study was requested on)
--                            + BillLineId int NULL             (the bill line its report added)
--                            UX_HospitalCardioStudies_BillLineId: one line is one study's at most
--
-- Blast radius: two existing tables, six columns (five nullable, one bit with a default), one default and one filtered
-- unique index. No key, no trigger, no data written: studies reported before this slice keep no line (no backward
-- charge). Idempotent. Needs hospital_h6_billing.sql and hospital_h218_cardiology.sql first.
-- Guard error 53707; read-back error 53708.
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

IF OBJECT_ID('dbo.HospitalBillingSettings','U') IS NULL OR OBJECT_ID('dbo.HospitalCardioStudies','U') IS NULL
    THROW 53707, 'Run the hospital billing slice and the cardiology slice (hospital_h218_cardiology.sql) first.', 1;

-- 1. the service each kind of study is charged as, and the hospital's choice not to charge them
IF COL_LENGTH('dbo.HospitalBillingSettings','CardioEcgServiceId') IS NULL
    ALTER TABLE dbo.HospitalBillingSettings ADD CardioEcgServiceId int NULL;
IF COL_LENGTH('dbo.HospitalBillingSettings','CardioEchoServiceId') IS NULL
    ALTER TABLE dbo.HospitalBillingSettings ADD CardioEchoServiceId int NULL;
IF COL_LENGTH('dbo.HospitalBillingSettings','CardioHolterServiceId') IS NULL
    ALTER TABLE dbo.HospitalBillingSettings ADD CardioHolterServiceId int NULL;
IF COL_LENGTH('dbo.HospitalBillingSettings','CardioStudiesFree') IS NULL
    ALTER TABLE dbo.HospitalBillingSettings ADD CardioStudiesFree bit NOT NULL CONSTRAINT DF_HospitalBillingSettings_CardioStudiesFree DEFAULT (0);
-- 2. the study's visit and the line its report added
IF COL_LENGTH('dbo.HospitalCardioStudies','EncounterId') IS NULL
    ALTER TABLE dbo.HospitalCardioStudies ADD EncounterId int NULL;
IF COL_LENGTH('dbo.HospitalCardioStudies','BillLineId') IS NULL
    ALTER TABLE dbo.HospitalCardioStudies ADD BillLineId int NULL;
-- the statement below names a column added above, so it is compiled after it
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_HospitalCardioStudies_BillLineId' AND object_id = OBJECT_ID('dbo.HospitalCardioStudies'))
    EXEC sp_executesql N'CREATE UNIQUE INDEX UX_HospitalCardioStudies_BillLineId ON dbo.HospitalCardioStudies (BillLineId) WHERE BillLineId IS NOT NULL';

-- read back: what was written is what is there
IF NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalBillingSettings') AND c.name = 'CardioEcgServiceId' AND t.name = 'int' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalBillingSettings') AND c.name = 'CardioEchoServiceId' AND t.name = 'int' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalBillingSettings') AND c.name = 'CardioHolterServiceId' AND t.name = 'int' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalBillingSettings') AND c.name = 'CardioStudiesFree' AND t.name = 'bit' AND c.is_nullable = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.default_constraints WHERE name = 'DF_HospitalBillingSettings_CardioStudiesFree' AND parent_object_id = OBJECT_ID('dbo.HospitalBillingSettings'))
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalCardioStudies') AND c.name = 'EncounterId' AND t.name = 'int' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalCardioStudies') AND c.name = 'BillLineId' AND t.name = 'int' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_HospitalCardioStudies_BillLineId' AND object_id = OBJECT_ID('dbo.HospitalCardioStudies')
                  AND is_unique = 1 AND has_filter = 1)
    THROW 53708, 'hospital_cardio_charge.sql: the columns, the default or the unique index did not read back as written.', 1;

COMMIT TRANSACTION;
