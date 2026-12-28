-- ==========================================================================================
-- Hospital SQL-199 - expressed breast milk, labelled and scanned at the cot (sg115, Primary 2026-12-28; HIMSS EMRAM
-- stage 7: human milk verified at the bedside). A mother's milk is kept as bags for her own baby (the birth links them;
-- donor milk is not supported yet); each bag's use-by follows how it is kept, from the company's hours; at the feed the
-- baby's band and the bag's label are scanned (HospitalBedsideScans, kind HumanMilk).
--
--   HospitalMilkBags       one row per bag: its label number, mother, baby, the birth that links them, when it was
--                          expressed, its volume, how it is kept (Fridge | Frozen | Thawed) and when it was frozen and
--                          thawed, its use-by, and whether it is still kept, fed (how much, by whom) or discarded (why).
--                          A frozen bag has never been thawed: a thawed bag is never frozen again.
--   HospitalMilkSettings   one row per company: the fridge hours, the freezer days and the hours after thawing. No row =
--                          the defaults (48 hours, 90 days, 24 hours).
--   HospitalBedsideScans   its kind check gains 'HumanMilk' (dropped and recreated; the column is nvarchar(12)).
--
-- Idempotent. No data written.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalPatients','U') IS NULL OR OBJECT_ID('dbo.HospitalBirths','U') IS NULL OR OBJECT_ID('dbo.HospitalBedsideScans','U') IS NULL
    THROW 54010, 'Run the hospital slices first: HospitalPatients, HospitalBirths or HospitalBedsideScans is missing.', 1;

IF OBJECT_ID('dbo.HospitalMilkBags','U') IS NULL
    CREATE TABLE dbo.HospitalMilkBags (
        ID                     int IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalMilkBags PRIMARY KEY,
        CompanyId              int NOT NULL,
        BagNo                  nvarchar(20) NOT NULL,
        MotherPatientId        int NOT NULL,
        BabyPatientId          int NOT NULL,
        BirthId                int NOT NULL,
        ExpressedAt            datetime2 NOT NULL,
        VolumeMl               int NOT NULL,
        Storage                nvarchar(10) NOT NULL,
        FrozenAt               datetime2 NULL,
        ThawedAt               datetime2 NULL,
        UseBy                  datetime2 NOT NULL,
        Status                 nvarchar(10) NOT NULL,
        FedAt                  datetime2 NULL,
        FedMl                  int NULL,
        FedByEmployeeId        int NULL,
        DiscardedAt            datetime2 NULL,
        DiscardReason          nvarchar(300) NULL,
        DiscardedByEmployeeId  int NULL,
        CreatedAt              datetime2 NOT NULL,
        CreatedByEmployeeId    int NULL
    );

IF OBJECT_ID('dbo.FK_HospitalMilkBags_Mother','F') IS NULL
    ALTER TABLE dbo.HospitalMilkBags WITH CHECK ADD CONSTRAINT FK_HospitalMilkBags_Mother FOREIGN KEY (MotherPatientId) REFERENCES dbo.HospitalPatients(ID);
IF OBJECT_ID('dbo.FK_HospitalMilkBags_Baby','F') IS NULL
    ALTER TABLE dbo.HospitalMilkBags WITH CHECK ADD CONSTRAINT FK_HospitalMilkBags_Baby FOREIGN KEY (BabyPatientId) REFERENCES dbo.HospitalPatients(ID);
IF OBJECT_ID('dbo.FK_HospitalMilkBags_Birth','F') IS NULL
    ALTER TABLE dbo.HospitalMilkBags WITH CHECK ADD CONSTRAINT FK_HospitalMilkBags_Birth FOREIGN KEY (BirthId) REFERENCES dbo.HospitalBirths(ID);

IF OBJECT_ID('dbo.CK_HospitalMilkBags_Storage','C') IS NULL
    ALTER TABLE dbo.HospitalMilkBags WITH CHECK ADD CONSTRAINT CK_HospitalMilkBags_Storage
        CHECK (Storage IN (N'Fridge', N'Frozen', N'Thawed')
           AND (Storage <> N'Frozen' OR (FrozenAt IS NOT NULL AND ThawedAt IS NULL))
           AND (Storage <> N'Thawed' OR ThawedAt IS NOT NULL)
           AND (Storage <> N'Fridge' OR (FrozenAt IS NULL AND ThawedAt IS NULL)));
IF OBJECT_ID('dbo.CK_HospitalMilkBags_Status','C') IS NULL
    ALTER TABLE dbo.HospitalMilkBags WITH CHECK ADD CONSTRAINT CK_HospitalMilkBags_Status
        CHECK (Status IN (N'Stored', N'Fed', N'Discarded')
           AND ((Status = N'Fed' AND FedAt IS NOT NULL AND FedMl IS NOT NULL) OR (Status <> N'Fed' AND FedAt IS NULL AND FedMl IS NULL))
           AND ((Status = N'Discarded' AND DiscardedAt IS NOT NULL AND LEN(LTRIM(RTRIM(ISNULL(DiscardReason, N'')))) > 0)
                OR (Status <> N'Discarded' AND DiscardedAt IS NULL AND DiscardReason IS NULL)));
IF OBJECT_ID('dbo.CK_HospitalMilkBags_Volume','C') IS NULL
    ALTER TABLE dbo.HospitalMilkBags WITH CHECK ADD CONSTRAINT CK_HospitalMilkBags_Volume
        CHECK (VolumeMl BETWEEN 1 AND 500 AND (FedMl IS NULL OR FedMl BETWEEN 1 AND VolumeMl));
IF OBJECT_ID('dbo.CK_HospitalMilkBags_TwoPeople','C') IS NULL
    ALTER TABLE dbo.HospitalMilkBags WITH CHECK ADD CONSTRAINT CK_HospitalMilkBags_TwoPeople
        CHECK (MotherPatientId <> BabyPatientId);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalMilkBags') AND name = 'IX_HospitalMilkBags_CompanyId_BagNo')
    CREATE UNIQUE INDEX IX_HospitalMilkBags_CompanyId_BagNo ON dbo.HospitalMilkBags (CompanyId, BagNo);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalMilkBags') AND name = 'IX_HospitalMilkBags_CompanyId_BabyPatientId_Status')
    CREATE INDEX IX_HospitalMilkBags_CompanyId_BabyPatientId_Status ON dbo.HospitalMilkBags (CompanyId, BabyPatientId, Status);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalMilkBags') AND name = 'IX_HospitalMilkBags_MotherPatientId')
    CREATE INDEX IX_HospitalMilkBags_MotherPatientId ON dbo.HospitalMilkBags (MotherPatientId);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalMilkBags') AND name = 'IX_HospitalMilkBags_BirthId')
    CREATE INDEX IX_HospitalMilkBags_BirthId ON dbo.HospitalMilkBags (BirthId);

IF OBJECT_ID('dbo.HospitalMilkSettings','U') IS NULL
    CREATE TABLE dbo.HospitalMilkSettings (
        CompanyId            int NOT NULL CONSTRAINT PK_HospitalMilkSettings PRIMARY KEY,
        FridgeHours          int NOT NULL,
        FreezerDays          int NOT NULL,
        ThawedHours          int NOT NULL,
        UpdatedAt            datetime2 NOT NULL,
        UpdatedByEmployeeId  int NULL
    );

IF OBJECT_ID('dbo.CK_HospitalMilkSettings_Hours','C') IS NULL
    ALTER TABLE dbo.HospitalMilkSettings WITH CHECK ADD CONSTRAINT CK_HospitalMilkSettings_Hours
        CHECK (FridgeHours BETWEEN 1 AND 96 AND FreezerDays BETWEEN 1 AND 365 AND ThawedHours BETWEEN 1 AND 24);

-- the bedside scan's kind check gains HumanMilk: recreated only while it does not name it yet
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalBedsideScans')
        AND name = 'CK_HospitalBedsideScans_Kind' AND definition LIKE '%HumanMilk%')
BEGIN
    IF OBJECT_ID('dbo.CK_HospitalBedsideScans_Kind','C') IS NOT NULL
        ALTER TABLE dbo.HospitalBedsideScans DROP CONSTRAINT CK_HospitalBedsideScans_Kind;
    ALTER TABLE dbo.HospitalBedsideScans WITH CHECK ADD
        CONSTRAINT CK_HospitalBedsideScans_Kind CHECK (Kind IN ('Medication', 'Specimen', 'Blood', 'Baby', 'HumanMilk'));
END;

-- read back: both tables with their columns, every key and check trusted on its own table
IF (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalMilkBags')) <> 21
   OR (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalMilkSettings')) <> 6
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalMilkBags')
        AND name IN ('CK_HospitalMilkBags_Storage', 'CK_HospitalMilkBags_Status', 'CK_HospitalMilkBags_Volume', 'CK_HospitalMilkBags_TwoPeople')
        AND is_not_trusted = 0 AND is_disabled = 0) <> 4
   OR (SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID('dbo.HospitalMilkBags')
        AND name IN ('FK_HospitalMilkBags_Mother', 'FK_HospitalMilkBags_Baby', 'FK_HospitalMilkBags_Birth') AND is_not_trusted = 0 AND is_disabled = 0) <> 3
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalMilkBags') AND name = 'IX_HospitalMilkBags_CompanyId_BagNo' AND is_unique = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalMilkSettings')
        AND name = 'CK_HospitalMilkSettings_Hours' AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalBedsideScans')
        AND name = 'CK_HospitalBedsideScans_Kind' AND definition LIKE '%HumanMilk%' AND is_not_trusted = 0 AND is_disabled = 0)
    THROW 54011, 'hospital_milk_bags.sql did not read back as written.', 1;

COMMIT TRANSACTION;
