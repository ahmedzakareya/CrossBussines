-- ==========================================================================================
-- Dental phase 3i - clinic chains: the dental chairs, visits and lab cases carry a branch.
--
--   HospitalDentalChairs.BranchId    int NULL  the branch the chair stands in; NULL = the facility's own (every branch)
--   HospitalDentalVisits.BranchId    int NULL  the branch its chair stood in when it was booked (kept if the chair moves)
--   HospitalDentalLabCases.BranchId  int NULL  the branch of whoever prescribed it
--   FK_HospitalDentalChairs_Branches, FK_HospitalDentalVisits_Branches, FK_HospitalDentalLabCases_Branches -> dbo.Branches(ID)
--
-- Additive, NULLable, no backfill: existing chairs belong to no branch (shown in every branch, as today) and
-- existing visits and cases stay unassigned. Each new foreign key is counted against the existing rows first
-- (a row naming a branch that does not exist THROWs 51842 naming it). Everything is read back at the end:
-- THROW 51843 rolls the whole change back. A missing table THROWs 51841 before anything.
-- LOCK_TIMEOUT: a schema lock not granted within 60 s raises 1222, and XACT_ABORT rolls everything back, rather
-- than queueing behind a busy table (and making every reader of it queue behind this script).
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 60000;

IF OBJECT_ID(N'dbo.HospitalDentalChairs', N'U') IS NULL OR OBJECT_ID(N'dbo.HospitalDentalVisits', N'U') IS NULL
   OR OBJECT_ID(N'dbo.HospitalDentalLabCases', N'U') IS NULL OR OBJECT_ID(N'dbo.Branches', N'U') IS NULL
    THROW 51841, 'HospitalDentalChairs, HospitalDentalVisits, HospitalDentalLabCases or Branches is missing: apply the dental practice slices first, then run this again.', 1;

BEGIN TRANSACTION;

IF COL_LENGTH('dbo.HospitalDentalChairs', 'BranchId') IS NULL
    ALTER TABLE dbo.HospitalDentalChairs ADD BranchId int NULL;
IF COL_LENGTH('dbo.HospitalDentalVisits', 'BranchId') IS NULL
    ALTER TABLE dbo.HospitalDentalVisits ADD BranchId int NULL;
IF COL_LENGTH('dbo.HospitalDentalLabCases', 'BranchId') IS NULL
    ALTER TABLE dbo.HospitalDentalLabCases ADD BranchId int NULL;

DECLARE @bad int, @first int, @msg nvarchar(400);

IF OBJECT_ID(N'dbo.FK_HospitalDentalChairs_Branches', N'F') IS NULL
BEGIN
    EXEC sp_executesql N'SELECT @n = COUNT(*), @f = MIN(x.ID) FROM dbo.HospitalDentalChairs x WHERE x.BranchId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Branches b WHERE b.ID = x.BranchId)',
        N'@n int OUTPUT, @f int OUTPUT', @n = @bad OUTPUT, @f = @first OUTPUT;
    IF @bad > 0
    BEGIN
        SET @msg = CONCAT(N'', @bad, N' dental chair(s) name a branch that does not exist (first ID ', @first, N'). Clear their BranchId or choose a real branch, then run this again. Nothing was changed.');
        THROW 51842, @msg, 1;
    END;
    EXEC(N'ALTER TABLE dbo.HospitalDentalChairs WITH CHECK ADD CONSTRAINT FK_HospitalDentalChairs_Branches FOREIGN KEY (BranchId) REFERENCES dbo.Branches(ID)');
END;

IF OBJECT_ID(N'dbo.FK_HospitalDentalVisits_Branches', N'F') IS NULL
BEGIN
    EXEC sp_executesql N'SELECT @n = COUNT(*), @f = MIN(x.ID) FROM dbo.HospitalDentalVisits x WHERE x.BranchId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Branches b WHERE b.ID = x.BranchId)',
        N'@n int OUTPUT, @f int OUTPUT', @n = @bad OUTPUT, @f = @first OUTPUT;
    IF @bad > 0
    BEGIN
        SET @msg = CONCAT(N'', @bad, N' dental visit(s) name a branch that does not exist (first ID ', @first, N'). Clear their BranchId or choose a real branch, then run this again. Nothing was changed.');
        THROW 51842, @msg, 1;
    END;
    EXEC(N'ALTER TABLE dbo.HospitalDentalVisits WITH CHECK ADD CONSTRAINT FK_HospitalDentalVisits_Branches FOREIGN KEY (BranchId) REFERENCES dbo.Branches(ID)');
END;

IF OBJECT_ID(N'dbo.FK_HospitalDentalLabCases_Branches', N'F') IS NULL
BEGIN
    EXEC sp_executesql N'SELECT @n = COUNT(*), @f = MIN(x.ID) FROM dbo.HospitalDentalLabCases x WHERE x.BranchId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Branches b WHERE b.ID = x.BranchId)',
        N'@n int OUTPUT, @f int OUTPUT', @n = @bad OUTPUT, @f = @first OUTPUT;
    IF @bad > 0
    BEGIN
        SET @msg = CONCAT(N'', @bad, N' dental lab case(s) name a branch that does not exist (first ID ', @first, N'). Clear their BranchId or choose a real branch, then run this again. Nothing was changed.');
        THROW 51842, @msg, 1;
    END;
    EXEC(N'ALTER TABLE dbo.HospitalDentalLabCases WITH CHECK ADD CONSTRAINT FK_HospitalDentalLabCases_Branches FOREIGN KEY (BranchId) REFERENCES dbo.Branches(ID)');
END;

IF COL_LENGTH('dbo.HospitalDentalChairs', 'BranchId') IS NULL
   OR COL_LENGTH('dbo.HospitalDentalVisits', 'BranchId') IS NULL
   OR COL_LENGTH('dbo.HospitalDentalLabCases', 'BranchId') IS NULL
   OR (SELECT COUNT(*) FROM sys.foreign_keys WHERE name IN (N'FK_HospitalDentalChairs_Branches', N'FK_HospitalDentalVisits_Branches', N'FK_HospitalDentalLabCases_Branches')
          AND referenced_object_id = OBJECT_ID(N'dbo.Branches') AND is_not_trusted = 0 AND is_disabled = 0) <> 3
    THROW 51843, 'Dental phase 3i did not land whole (a column or a foreign key is missing, untrusted or disabled); everything was rolled back.', 1;

COMMIT TRANSACTION;
