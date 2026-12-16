-- ACCOUNTING item 22 — IFRS 16 leases, lessee side (ACCOUNTING-GAPS-BRIEF item 22).
-- Two NEW tables; nothing existing is altered, no data is written, no trigger is created.
--   dbo.Leases               one lease: fixed monthly payments over TermMonths at AnnualRate (the lessee's incremental
--                            borrowing rate), in arrears or in advance, and the six accounts its entries post to.
--                            InitialLiability / RouAmount / RecognitionJournalEntryId stay NULL while Draft and are frozen
--                            when the lease is activated (Dr right-of-use asset / Cr lease liability / Cr payment account
--                            for initial direct costs).
--   dbo.LeaseScheduleLines   one row per month: opening liability, interest, payment, principal, closing liability and
--                            depreciation of the right-of-use asset; posted at most once (UX_LeaseScheduleLines_Entry).
-- Every entry is made by JournalEntryService (the code that ships with this slice); nothing here writes the ledger.
-- BRANCH: (CompanyID, BranchId) REFERENCES dbo.Branches (CompanyID, ID), the composite key from SQL-96
--   (UQ_Branches_Company_ID), so a lease can never carry another company's branch. This slice REFUSES (52181) if SQL-96
--   has not been applied.
-- TERM: CHECK TermMonths BETWEEN 13 AND 600. IFRS 16's short-term exemption keeps leases of 12 months or less off the
--   balance sheet; those belong to the prepaid schedule (item 18).
-- Additive and idempotent: a re-run creates nothing that exists and changes nothing. No DROP.
-- RUN with sqlcmd -I -b on ONE connection (QUOTED_IDENTIFIER ON for the filtered index; XACT_ABORT rolls everything back
-- on any failure). Read-back THROWS 52184 if anything is missing or of the wrong shape.
-- It REPORTS (never refuses) every DISABLED trigger on Accounts, JournalEntries, Branches and Vendors, before any THROW.
-- DEPLOY ORDER: this slice BEFORE item 22's code (the model maps both tables).
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 60000;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
SET NOCOUNT ON;
BEGIN TRANSACTION;

-- report, never refuse: a disabled guard on a table these tables point to. FIRST, before any THROW.
DECLARE @t sysname, @p sysname;
DECLARE dis CURSOR LOCAL FAST_FORWARD FOR
 SELECT OBJECT_NAME(parent_id), name FROM sys.triggers
 WHERE is_disabled = 1 AND parent_id IN (OBJECT_ID('dbo.Accounts'), OBJECT_ID('dbo.JournalEntries'), OBJECT_ID('dbo.JournalEntryLines'),
                                  OBJECT_ID('dbo.Branches'), OBJECT_ID('dbo.Vendors'), OBJECT_ID('dbo.CostCenters'));
OPEN dis; FETCH NEXT FROM dis INTO @p, @t;
WHILE @@FETCH_STATUS = 0
BEGIN
  PRINT CONCAT(N'NOTE: trigger ', @t, N' on dbo.', @p, N' is DISABLED. This slice does not change it; report it.');
  FETCH NEXT FROM dis INTO @p, @t;
END
CLOSE dis; DEALLOCATE dis;

IF OBJECT_ID('dbo.Accounts','U') IS NULL OR OBJECT_ID('dbo.JournalEntries','U') IS NULL OR OBJECT_ID('dbo.CostCenters','U') IS NULL
   OR OBJECT_ID('dbo.Branches','U') IS NULL OR OBJECT_ID('dbo.Vendors','U') IS NULL
 THROW 52180,'dbo.Accounts, JournalEntries, CostCenters, Branches or Vendors is missing. Stop and look.',1;
IF NOT EXISTS (SELECT 1 FROM sys.key_constraints WHERE parent_object_id = OBJECT_ID('dbo.Branches') AND name = N'UQ_Branches_Company_ID')
 THROW 52181,'UQ_Branches_Company_ID is missing: apply SQL-96 (accounting_item17_branch_dimension.sql) first.',1;
-- a table of this name that exists without our key columns is not ours to reinterpret
IF (OBJECT_ID('dbo.Leases','U') IS NOT NULL AND (COL_LENGTH('dbo.Leases','LeaseNo') IS NULL OR COL_LENGTH('dbo.Leases','LiabilityAccountId') IS NULL))
   OR (OBJECT_ID('dbo.LeaseScheduleLines','U') IS NOT NULL AND (COL_LENGTH('dbo.LeaseScheduleLines','LeaseId') IS NULL OR COL_LENGTH('dbo.LeaseScheduleLines','ClosingLiability') IS NULL))
 THROW 52182,'A dbo.Leases or dbo.LeaseScheduleLines table already exists with another shape. Stop and look.',1;

IF OBJECT_ID('dbo.Leases','U') IS NULL
CREATE TABLE dbo.Leases (
  [ID]                         int IDENTITY(1,1) NOT NULL CONSTRAINT PK_Leases PRIMARY KEY,
  [CompanyID]                  int NOT NULL,
  [LeaseNo]                    nvarchar(40) NOT NULL,
  [Name]                       nvarchar(200) NOT NULL,
  [NameEn]                     nvarchar(200) NULL,
  [VendorId]                   int NULL CONSTRAINT FK_Leases_Vendor REFERENCES dbo.Vendors([ID]),
  [BranchId]                   int NULL,
  [CostCenterId]               int NULL CONSTRAINT FK_Leases_CostCenter REFERENCES dbo.CostCenters([ID]),
  [StartDate]                  date NOT NULL,
  [TermMonths]                 int NOT NULL CONSTRAINT CK_Leases_Term CHECK ([TermMonths] BETWEEN 13 AND 600),
  [PaymentAmount]              decimal(19,4) NOT NULL CONSTRAINT CK_Leases_Payment CHECK ([PaymentAmount] > 0),
  [PaymentTiming]              nvarchar(10) NOT NULL CONSTRAINT CK_Leases_Timing CHECK ([PaymentTiming] IN (N'Arrears',N'Advance')),
  [AnnualRate]                 decimal(9,6) NOT NULL CONSTRAINT CK_Leases_Rate CHECK ([AnnualRate] >= 0 AND [AnnualRate] < 1),
  [InitialDirectCosts]         decimal(19,4) NOT NULL CONSTRAINT DF_Leases_Idc DEFAULT (0) CONSTRAINT CK_Leases_Idc CHECK ([InitialDirectCosts] >= 0),
  [RouAssetAccountId]          int NOT NULL CONSTRAINT FK_Leases_RouAsset REFERENCES dbo.Accounts([ID]),
  [RouAccumDepAccountId]       int NOT NULL CONSTRAINT FK_Leases_RouAccumDep REFERENCES dbo.Accounts([ID]),
  [LiabilityAccountId]         int NOT NULL CONSTRAINT FK_Leases_Liability REFERENCES dbo.Accounts([ID]),
  [InterestAccountId]          int NOT NULL CONSTRAINT FK_Leases_Interest REFERENCES dbo.Accounts([ID]),
  [DepreciationAccountId]      int NOT NULL CONSTRAINT FK_Leases_Depreciation REFERENCES dbo.Accounts([ID]),
  [PaymentAccountId]           int NOT NULL CONSTRAINT FK_Leases_Payment REFERENCES dbo.Accounts([ID]),
  [InitialLiability]           decimal(19,4) NULL,
  [RouAmount]                  decimal(19,4) NULL,
  [RecognitionJournalEntryId]  int NULL CONSTRAINT FK_Leases_Recognition REFERENCES dbo.JournalEntries([ID]),
  [Status]                     nvarchar(20) NOT NULL CONSTRAINT CK_Leases_Status CHECK ([Status] IN (N'Draft',N'Active',N'Completed',N'Cancelled')),
  [CreatedBy]                  int NULL,
  [CreatedAt]                  datetime2 NOT NULL CONSTRAINT DF_Leases_CreatedAt DEFAULT (SYSUTCDATETIME()),
  [UpdatedBy]                  int NULL,
  [UpdatedAt]                  datetime2 NULL,
  CONSTRAINT FK_Leases_Branch FOREIGN KEY ([CompanyID], [BranchId]) REFERENCES dbo.Branches ([CompanyID], [ID]),
  -- the six accounts are six different accounts: any two equal would net a posting to nothing
  -- (interest = liability: no expense and no accretion; depreciation = accumulated depreciation: no write-down)
  CONSTRAINT CK_Leases_Accounts CHECK ([RouAssetAccountId] <> [RouAccumDepAccountId] AND [RouAssetAccountId] <> [LiabilityAccountId]
                                   AND [RouAssetAccountId] <> [InterestAccountId] AND [RouAssetAccountId] <> [DepreciationAccountId]
                                   AND [RouAssetAccountId] <> [PaymentAccountId]
                                   AND [RouAccumDepAccountId] <> [LiabilityAccountId] AND [RouAccumDepAccountId] <> [InterestAccountId]
                                   AND [RouAccumDepAccountId] <> [DepreciationAccountId] AND [RouAccumDepAccountId] <> [PaymentAccountId]
                                   AND [LiabilityAccountId] <> [InterestAccountId] AND [LiabilityAccountId] <> [DepreciationAccountId]
                                   AND [LiabilityAccountId] <> [PaymentAccountId]
                                   AND [InterestAccountId] <> [DepreciationAccountId] AND [InterestAccountId] <> [PaymentAccountId]
                                   AND [DepreciationAccountId] <> [PaymentAccountId]),
  -- activated means recognised: the figures and the entry exist together
  CONSTRAINT CK_Leases_Recognised CHECK ([Status] = N'Draft'
                                   OR ([InitialLiability] IS NOT NULL AND [RouAmount] IS NOT NULL AND [RecognitionJournalEntryId] IS NOT NULL)
                                   OR ([Status] = N'Cancelled' AND [RecognitionJournalEntryId] IS NULL))
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_Leases_No' AND object_id = OBJECT_ID('dbo.Leases'))
 CREATE UNIQUE INDEX UX_Leases_No ON dbo.Leases ([CompanyID], [LeaseNo]);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Leases_Company' AND object_id = OBJECT_ID('dbo.Leases'))
 CREATE INDEX IX_Leases_Company ON dbo.Leases ([CompanyID], [Status]);

IF OBJECT_ID('dbo.LeaseScheduleLines','U') IS NULL
CREATE TABLE dbo.LeaseScheduleLines (
  [ID]               int IDENTITY(1,1) NOT NULL CONSTRAINT PK_LeaseScheduleLines PRIMARY KEY,
  [LeaseId]          int NOT NULL CONSTRAINT FK_LeaseScheduleLines_Lease REFERENCES dbo.Leases([ID]),
  [No]               int NOT NULL CONSTRAINT CK_LeaseScheduleLines_No CHECK ([No] >= 1),
  [PeriodDate]       date NOT NULL,
  [OpeningLiability] decimal(19,4) NOT NULL,
  [Interest]         decimal(19,4) NOT NULL CONSTRAINT CK_LeaseScheduleLines_Interest CHECK ([Interest] >= 0),
  [Payment]          decimal(19,4) NOT NULL CONSTRAINT CK_LeaseScheduleLines_Payment CHECK ([Payment] > 0),
  [Principal]        decimal(19,4) NOT NULL,
  [ClosingLiability] decimal(19,4) NOT NULL CONSTRAINT CK_LeaseScheduleLines_Closing CHECK ([ClosingLiability] >= 0),
  [Depreciation]     decimal(19,4) NOT NULL CONSTRAINT CK_LeaseScheduleLines_Depreciation CHECK ([Depreciation] >= 0),
  [Status]           nvarchar(20) NOT NULL CONSTRAINT CK_LeaseScheduleLines_Status CHECK ([Status] IN (N'Pending',N'Posted',N'Draft',N'Failed',N'Cancelled')),
  [JournalEntryId]   int NULL CONSTRAINT FK_LeaseScheduleLines_Entry REFERENCES dbo.JournalEntries([ID]),
  [Error]            nvarchar(400) NULL,
  [PostedBy]         int NULL,
  [PostedAt]         datetime2 NULL,
  -- each month is internally consistent: payment = interest + principal, closing = opening - principal
  CONSTRAINT CK_LeaseScheduleLines_Arithmetic CHECK ([Payment] = [Interest] + [Principal] AND [ClosingLiability] = [OpeningLiability] - [Principal]),
  CONSTRAINT CK_LeaseScheduleLines_EntryWhenPosted CHECK ([Status] NOT IN (N'Posted',N'Draft') OR [JournalEntryId] IS NOT NULL)
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_LeaseScheduleLines_No' AND object_id = OBJECT_ID('dbo.LeaseScheduleLines'))
 CREATE UNIQUE INDEX UX_LeaseScheduleLines_No ON dbo.LeaseScheduleLines ([LeaseId], [No]);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_LeaseScheduleLines_Entry' AND object_id = OBJECT_ID('dbo.LeaseScheduleLines'))
 CREATE UNIQUE INDEX UX_LeaseScheduleLines_Entry ON dbo.LeaseScheduleLines ([JournalEntryId]) WHERE [JournalEntryId] IS NOT NULL;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_LeaseScheduleLines_Due' AND object_id = OBJECT_ID('dbo.LeaseScheduleLines'))
 CREATE INDEX IX_LeaseScheduleLines_Due ON dbo.LeaseScheduleLines ([Status], [PeriodDate]) INCLUDE ([LeaseId]);

-- read-back
DECLARE @ok int = 0;
SELECT @ok =
   (SELECT COUNT(*) FROM sys.tables WHERE object_id IN (OBJECT_ID('dbo.Leases'), OBJECT_ID('dbo.LeaseScheduleLines')))
 -- the branch key is composite: exactly (CompanyID, BranchId) -> (CompanyID, ID), enabled and trusted
 + (SELECT CASE WHEN COUNT(*) = 2 THEN 1 ELSE 0 END FROM sys.foreign_keys fk
    JOIN sys.foreign_key_columns fc ON fc.constraint_object_id = fk.object_id
    JOIN sys.columns pc ON pc.object_id = fc.parent_object_id AND pc.column_id = fc.parent_column_id
    JOIN sys.columns rc ON rc.object_id = fc.referenced_object_id AND rc.column_id = fc.referenced_column_id
    WHERE fk.name = N'FK_Leases_Branch' AND fk.parent_object_id = OBJECT_ID('dbo.Leases')
      AND fk.referenced_object_id = OBJECT_ID('dbo.Branches') AND fk.is_disabled = 0 AND fk.is_not_trusted = 0
      AND ((pc.name = N'CompanyID' AND rc.name = N'CompanyID') OR (pc.name = N'BranchId' AND rc.name = N'ID')))
 + (SELECT COUNT(*) FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.Leases') AND name = N'UX_Leases_No' AND is_unique = 1)
 + (SELECT COUNT(*) FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.LeaseScheduleLines') AND name = N'UX_LeaseScheduleLines_No' AND is_unique = 1)
 + (SELECT COUNT(*) FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.LeaseScheduleLines') AND name = N'UX_LeaseScheduleLines_Entry' AND is_unique = 1 AND has_filter = 1)
 + (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.Leases')
      AND name IN (N'CK_Leases_Term', N'CK_Leases_Timing', N'CK_Leases_Rate', N'CK_Leases_Accounts', N'CK_Leases_Recognised') AND is_disabled = 0 AND is_not_trusted = 0)
 + (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.LeaseScheduleLines')
      AND name IN (N'CK_LeaseScheduleLines_Arithmetic', N'CK_LeaseScheduleLines_Interest', N'CK_LeaseScheduleLines_EntryWhenPosted') AND is_disabled = 0 AND is_not_trusted = 0);
IF @ok <> 14
 THROW 52184,'Item 22 read-back failed: a lease table, the composite branch key, a unique index or a check constraint is missing, disabled or of the wrong shape. Stop and look.',1;

COMMIT TRANSACTION;
PRINT 'accounting_item22_leases: dbo.Leases and dbo.LeaseScheduleLines, keys, checks and indexes in place.';
