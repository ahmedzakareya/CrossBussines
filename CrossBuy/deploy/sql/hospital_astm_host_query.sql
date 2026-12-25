-- ==========================================================================================
-- Hospital SQL-172 - an analyser asks for its orders (ASTM host query, p122).
-- The owner's second review: device linking.
--
-- An analyser that scans a tube's barcode asks the system which tests to run on it (an ASTM Q record); the system
-- answers on the same link with the patient (P) and the order (O, in the analyser's own test codes). The patient's
-- file number, sex and date of birth are always sent (the analyser's reference ranges need them); the NAME is the
-- hospital's choice, per interface:
--
--   HospitalInterfaces   + SendsPatientName (NULL or 1 = the name is sent, the default; 0 = it is not)
--
-- A restricted file never sends a name, whatever the choice. What each answer sent is kept in the interface's own
-- message log (no new table).
--
-- Blast radius: one nullable column on an existing table. No data written; no check (a bit has no wrong value).
-- Idempotent. Needs H215 (hospital_h215_interfaces.sql) first.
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

IF OBJECT_ID('dbo.HospitalInterfaces','U') IS NULL
    THROW 53611, 'Run hospital_h215_interfaces.sql first.', 1;

IF COL_LENGTH('dbo.HospitalInterfaces','SendsPatientName') IS NULL ALTER TABLE dbo.HospitalInterfaces ADD SendsPatientName bit NULL;

-- read back: the column with its type and nullability
IF NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalInterfaces') AND c.name = 'SendsPatientName' AND t.name = 'bit' AND c.is_nullable = 1)
    THROW 53612, 'hospital_astm_host_query.sql did not read back as written.', 1;

COMMIT TRANSACTION;
