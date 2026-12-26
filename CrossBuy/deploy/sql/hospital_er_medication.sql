-- ==========================================================================================
-- Hospital SQL-176 - sg93: a medicine for an emergency visit (case seven, step g).
--
-- A medicine order belonged to an admission only: the emergency department could not order a dose, so the patient got
-- it with no order, no delivery from the pharmacy, no bedside scan and no charge. An order (and the pharmacy's
-- delivery of it) now belongs to an admission OR to an emergency visit:
--
--   HospitalMedOrders      AdmissionId  int NOT NULL -> int NULL   (a ward order keeps its admission, as today)
--                          + ErVisitId  int NULL                   (an emergency visit's order; FK to HospitalErVisits)
--                          CK_HospitalMedOrders_Owner: exactly one of AdmissionId and ErVisitId
--                          IX (CompanyId, ErVisitId, Status)
--                          CK_HospitalMedOrders_Schedule gains one arm: an emergency order is one dose, given now -
--                          no hours, not as needed, no infusion rate (the three ward arms are kept unchanged)
--   HospitalMedDeliveries  AdmissionId  int NOT NULL -> int NULL;  + ErVisitId int NULL (FK); the same owner check;
--                          IX (CompanyId, ErVisitId)
--
-- Changing AdmissionId's nullability needs its foreign key (and, on the orders, its index) dropped and created again,
-- unchanged: FK_HospitalMedOrders_Admission, IX_HospitalMedOrders_Admission (CompanyId, AdmissionId, Status),
-- FK_HospitalMedDeliveries_Admission. Every existing row has an AdmissionId, so both owner checks hold on them and the
-- schedule check keeps every existing row (WITH CHECK, trusted constraints).
--
-- Blast radius: two existing tables: one column made nullable and one nullable column added on each, two keys, three
-- checks (one replaced), two indexes. No data written. Idempotent. Needs the medicine orders (H72), the pharmacy's
-- delivery (hospital_med_routing.sql), the infusion schedule check (hospital_infusion_schedule.sql) and the emergency
-- department (HospitalErVisits) first. No trigger on either table. Guard error 53693; read-back error 53694.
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

IF OBJECT_ID('dbo.HospitalMedOrders','U') IS NULL OR OBJECT_ID('dbo.HospitalMedDeliveries','U') IS NULL
   OR OBJECT_ID('dbo.HospitalErVisits','U') IS NULL OR OBJECT_ID('dbo.HospitalAdmissions','U') IS NULL
   OR COL_LENGTH('dbo.HospitalMedOrders','RateMlH') IS NULL
    THROW 53693, 'Run the medicine orders, the pharmacy delivery, the infusion schedule and the emergency department slices first.', 1;

-- 1. AdmissionId may be null on an order (an emergency order has no admission): its key and index step aside and come back unchanged
IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalMedOrders') AND name = 'AdmissionId' AND is_nullable = 0)
BEGIN
    IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalMedOrders_Admission')
        ALTER TABLE dbo.HospitalMedOrders DROP CONSTRAINT FK_HospitalMedOrders_Admission;
    IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalMedOrders') AND name = 'IX_HospitalMedOrders_Admission')
        DROP INDEX IX_HospitalMedOrders_Admission ON dbo.HospitalMedOrders;
    ALTER TABLE dbo.HospitalMedOrders ALTER COLUMN AdmissionId int NULL;
END
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalMedOrders_Admission')
    ALTER TABLE dbo.HospitalMedOrders WITH CHECK ADD CONSTRAINT FK_HospitalMedOrders_Admission FOREIGN KEY (AdmissionId) REFERENCES dbo.HospitalAdmissions(ID);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalMedOrders') AND name = 'IX_HospitalMedOrders_Admission')
    CREATE INDEX IX_HospitalMedOrders_Admission ON dbo.HospitalMedOrders (CompanyId, AdmissionId, Status);

-- 2. the same on the pharmacy's delivery (its admission key has no index of its own)
IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalMedDeliveries') AND name = 'AdmissionId' AND is_nullable = 0)
BEGIN
    IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalMedDeliveries_Admission')
        ALTER TABLE dbo.HospitalMedDeliveries DROP CONSTRAINT FK_HospitalMedDeliveries_Admission;
    ALTER TABLE dbo.HospitalMedDeliveries ALTER COLUMN AdmissionId int NULL;
END
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalMedDeliveries_Admission')
    ALTER TABLE dbo.HospitalMedDeliveries WITH CHECK ADD CONSTRAINT FK_HospitalMedDeliveries_Admission FOREIGN KEY (AdmissionId) REFERENCES dbo.HospitalAdmissions(ID);

-- 3. the emergency visit an order and its delivery belong to
IF COL_LENGTH('dbo.HospitalMedOrders','ErVisitId') IS NULL ALTER TABLE dbo.HospitalMedOrders ADD ErVisitId int NULL;
IF COL_LENGTH('dbo.HospitalMedDeliveries','ErVisitId') IS NULL ALTER TABLE dbo.HospitalMedDeliveries ADD ErVisitId int NULL;

-- the statements below name the columns added above, so they are compiled after them
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalMedOrders_ErVisit')
    EXEC sp_executesql N'ALTER TABLE dbo.HospitalMedOrders WITH CHECK ADD CONSTRAINT FK_HospitalMedOrders_ErVisit FOREIGN KEY (ErVisitId) REFERENCES dbo.HospitalErVisits(ID)';
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalMedOrders_Owner')
    EXEC sp_executesql N'ALTER TABLE dbo.HospitalMedOrders WITH CHECK ADD CONSTRAINT CK_HospitalMedOrders_Owner CHECK ((AdmissionId IS NULL AND ErVisitId IS NOT NULL) OR (AdmissionId IS NOT NULL AND ErVisitId IS NULL))';
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalMedOrders') AND name = 'IX_HospitalMedOrders_CompanyId_ErVisitId_Status')
    EXEC sp_executesql N'CREATE INDEX IX_HospitalMedOrders_CompanyId_ErVisitId_Status ON dbo.HospitalMedOrders (CompanyId, ErVisitId, Status)';
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalMedDeliveries_ErVisit')
    EXEC sp_executesql N'ALTER TABLE dbo.HospitalMedDeliveries WITH CHECK ADD CONSTRAINT FK_HospitalMedDeliveries_ErVisit FOREIGN KEY (ErVisitId) REFERENCES dbo.HospitalErVisits(ID)';
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalMedDeliveries_Owner')
    EXEC sp_executesql N'ALTER TABLE dbo.HospitalMedDeliveries WITH CHECK ADD CONSTRAINT CK_HospitalMedDeliveries_Owner CHECK ((AdmissionId IS NULL AND ErVisitId IS NOT NULL) OR (AdmissionId IS NOT NULL AND ErVisitId IS NULL))';
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalMedDeliveries') AND name = 'IX_HospitalMedDeliveries_CompanyId_ErVisitId')
    EXEC sp_executesql N'CREATE INDEX IX_HospitalMedDeliveries_CompanyId_ErVisitId ON dbo.HospitalMedDeliveries (CompanyId, ErVisitId)';

-- 4. the schedule check gains the emergency arm: one dose, given now (it is replaced once; a check that already names ErVisitId is kept)
IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalMedOrders_Schedule' AND definition NOT LIKE '%ErVisitId%')
    ALTER TABLE dbo.HospitalMedOrders DROP CONSTRAINT CK_HospitalMedOrders_Schedule;
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalMedOrders_Schedule')
    EXEC sp_executesql N'ALTER TABLE dbo.HospitalMedOrders WITH CHECK ADD CONSTRAINT CK_HospitalMedOrders_Schedule CHECK ((AsNeeded = 1 AND Hours IS NULL) OR (AsNeeded = 0 AND Hours IS NOT NULL AND Hours <> N'''') OR (AsNeeded = 0 AND Hours IS NULL AND RateMlH IS NOT NULL) OR (AsNeeded = 0 AND Hours IS NULL AND RateMlH IS NULL AND ErVisitId IS NOT NULL))';

-- read back: what was written is what is there
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalMedOrders') AND name = 'AdmissionId' AND is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalMedDeliveries') AND name = 'AdmissionId' AND is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalMedOrders') AND c.name = 'ErVisitId' AND t.name = 'int' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalMedDeliveries') AND c.name = 'ErVisitId' AND t.name = 'int' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalMedOrders_Admission' AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalMedOrders_ErVisit' AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalMedDeliveries_Admission' AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_HospitalMedDeliveries_ErVisit' AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalMedOrders_Owner' AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalMedDeliveries_Owner' AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_HospitalMedOrders_Schedule' AND definition LIKE '%ErVisitId%' AND definition LIKE '%RateMlH%' AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalMedOrders') AND name = 'IX_HospitalMedOrders_Admission')
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalMedOrders') AND name = 'IX_HospitalMedOrders_CompanyId_ErVisitId_Status')
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalMedDeliveries') AND name = 'IX_HospitalMedDeliveries_CompanyId_ErVisitId')
   OR EXISTS (SELECT 1 FROM sys.triggers WHERE parent_id IN (OBJECT_ID('dbo.HospitalMedOrders'), OBJECT_ID('dbo.HospitalMedDeliveries')))
    THROW 53694, 'hospital_er_medication.sql did not read back as written.', 1;

COMMIT TRANSACTION;
