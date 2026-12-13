-- ==========================================================================================
-- Dental phase 0a — the lab's charge reaches payables and the ledger. A lab case received from the lab becomes a
-- supplier bill (a purchase invoice through PayableService: Dr the dental lab expense account, Cr the supplier) in
-- the same transaction as the receipt, once the lab is linked to a supplier and the expense account is mapped.
--   HospitalDentalLabs       VendorId                    int NULL  the supplier record the lab bills as
--   HospitalDentalLabCases   PurchaseInvoiceId           int NULL  the bill raised for the case (set once)
--   HospitalBillingSettings  DentalLabExpenseAccountId   int NULL  the expense account lab work is charged to
-- All NULL by default: an unlinked lab or an unmapped account leaves a case "received, not billed", never refused.
-- No row is changed. Idempotent (COL_LENGTH guards).
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

-- Each table is guarded on its own: the billing settings column lands even where the dental slices (h16) are not run
-- (a hospital without dentistry), and the dental columns land wherever h16 is.
IF OBJECT_ID('dbo.HospitalBillingSettings','U') IS NULL
    THROW 51992, 'Run the hospital billing slices (hospital_h6_billing.sql) first.', 1;

IF OBJECT_ID('dbo.HospitalDentalLabs','U') IS NOT NULL AND COL_LENGTH('dbo.HospitalDentalLabs', 'VendorId') IS NULL
    ALTER TABLE dbo.HospitalDentalLabs ADD VendorId int NULL;
IF OBJECT_ID('dbo.HospitalDentalLabCases','U') IS NOT NULL AND COL_LENGTH('dbo.HospitalDentalLabCases', 'PurchaseInvoiceId') IS NULL
    ALTER TABLE dbo.HospitalDentalLabCases ADD PurchaseInvoiceId int NULL;
IF COL_LENGTH('dbo.HospitalBillingSettings', 'DentalLabExpenseAccountId') IS NULL
    ALTER TABLE dbo.HospitalBillingSettings ADD DentalLabExpenseAccountId int NULL;

COMMIT TRANSACTION;
