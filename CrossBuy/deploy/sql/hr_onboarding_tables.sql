-- HR SQL-108 - employee onboarding: the four tables the onboarding screen (Hr/Onboarding/{employeeId}) reads.
-- WHY: the feature shipped in 578c471d (2026-08-30) with CrossBuy/deploy/sql/hr_onboarding.sql, which said of
-- itself "NOT EXECUTED BY THIS BATCH" and was never applied: on live (TARGET, 2026-12-18) the four tables are absent
-- and the screen fails with SQL 208. This slice brings that script to the house standard; the SHAPES are unchanged,
-- column for column and index for index, so a database where the old script already ran is a no-op here.
-- FOUR NEW tables; nothing existing is altered, no data is written, no trigger is created. No DROP.
--   dbo.OnboardingTemplates      a company's checklist template; at most ONE default per company (filtered unique index).
--   dbo.OnboardingTemplateItems  the template's items; RequiredDocumentTypeID names a document TYPE, never a document.
--   dbo.EmployeeOnboardings      one plan per employee per company (unique index), FK to dbo.Employee.
--   dbo.EmployeeOnboardingItems  the plan's items, with completion and waiver (who, why, when).
-- RequiredDocumentTypeID has NO foreign key on purpose: PlatformDocumentTypes belongs to the document platform, and
--   an unknown type id is treated by the service exactly like a missing document (the requirement is not met).
-- EmployeeOnboardings.TemplateID has NO foreign key on purpose: it is provenance; editing a template must not
--   rewrite a plan already in flight.
-- Additive and idempotent: a re-run creates nothing that exists and changes nothing.
-- RUN with sqlcmd -I -b on ONE connection (QUOTED_IDENTIFIER ON for the filtered indexes; XACT_ABORT rolls everything
-- back on any failure). A COLUMN CENSUS then a read-back THROW 52566 if any name, type, length, nullability, key,
-- default or index differs, or if a table carries a column this slice does not know.
-- It REPORTS (never refuses) every DISABLED trigger on dbo.Employee, before any THROW.
-- DEPLOY ORDER: this slice BEFORE (or with) the code; the code that maps these tables is already deployed.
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

-- report, never refuse: a disabled guard on the table this one points to. FIRST, before any THROW.
DECLARE @t sysname;
DECLARE dis CURSOR LOCAL FAST_FORWARD FOR
 SELECT name FROM sys.triggers WHERE is_disabled = 1 AND parent_id = OBJECT_ID('dbo.Employee');
OPEN dis; FETCH NEXT FROM dis INTO @t;
WHILE @@FETCH_STATUS = 0
BEGIN
  PRINT CONCAT(N'NOTE: trigger ', @t, N' on dbo.Employee is DISABLED. This slice does not change it; report it.');
  FETCH NEXT FROM dis INTO @t;
END
CLOSE dis; DEALLOCATE dis;

IF OBJECT_ID('dbo.Employee','U') IS NULL OR COL_LENGTH('dbo.Employee','ID') IS NULL
 THROW 52560,'dbo.Employee (ID) is missing. Stop and look.',1;
-- a table of one of these names that exists without our key columns is not ours to reinterpret
IF OBJECT_ID('dbo.OnboardingTemplates','U') IS NOT NULL AND (COL_LENGTH('dbo.OnboardingTemplates','CompanyID') IS NULL OR COL_LENGTH('dbo.OnboardingTemplates','IsDefault') IS NULL)
 THROW 52561,'A dbo.OnboardingTemplates table already exists with another shape. Stop and look.',1;
IF OBJECT_ID('dbo.OnboardingTemplateItems','U') IS NOT NULL AND (COL_LENGTH('dbo.OnboardingTemplateItems','TemplateID') IS NULL OR COL_LENGTH('dbo.OnboardingTemplateItems','ItemKey') IS NULL)
 THROW 52562,'A dbo.OnboardingTemplateItems table already exists with another shape. Stop and look.',1;
IF OBJECT_ID('dbo.EmployeeOnboardings','U') IS NOT NULL AND (COL_LENGTH('dbo.EmployeeOnboardings','EmployeeID') IS NULL OR COL_LENGTH('dbo.EmployeeOnboardings','Status') IS NULL)
 THROW 52563,'A dbo.EmployeeOnboardings table already exists with another shape. Stop and look.',1;
IF OBJECT_ID('dbo.EmployeeOnboardingItems','U') IS NOT NULL AND (COL_LENGTH('dbo.EmployeeOnboardingItems','OnboardingID') IS NULL OR COL_LENGTH('dbo.EmployeeOnboardingItems','WaiverReason') IS NULL)
 THROW 52564,'A dbo.EmployeeOnboardingItems table already exists with another shape. Stop and look.',1;

IF OBJECT_ID('dbo.OnboardingTemplates','U') IS NULL
CREATE TABLE dbo.OnboardingTemplates (
  [ID]                  int IDENTITY(1,1) NOT NULL CONSTRAINT PK_OnboardingTemplates PRIMARY KEY,
  [CompanyID]           int NOT NULL,
  [NameAr]              nvarchar(200) NOT NULL,
  [NameEn]              nvarchar(200) NOT NULL,
  [IsActive]            bit NOT NULL CONSTRAINT DF_OnbTpl_Active DEFAULT (1),
  [IsDefault]           bit NOT NULL CONSTRAINT DF_OnbTpl_Default DEFAULT (0),
  [DefaultDurationDays] int NULL,
  [CreatedBy]           int NULL,
  [CreatedAt]           datetime2(7) NULL,
  [UpdatedBy]           int NULL,
  [UpdatedAt]           datetime2(7) NULL
);
-- at most one default per company: a filtered unique index cannot be raced, a check-then-insert can
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_OnbTpl_Company_Default' AND object_id = OBJECT_ID('dbo.OnboardingTemplates'))
 CREATE UNIQUE INDEX UX_OnbTpl_Company_Default ON dbo.OnboardingTemplates ([CompanyID]) WHERE [IsDefault] = 1;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_OnbTpl_Company' AND object_id = OBJECT_ID('dbo.OnboardingTemplates'))
 CREATE INDEX IX_OnbTpl_Company ON dbo.OnboardingTemplates ([CompanyID], [IsActive]);

IF OBJECT_ID('dbo.OnboardingTemplateItems','U') IS NULL
CREATE TABLE dbo.OnboardingTemplateItems (
  [ID]                     int IDENTITY(1,1) NOT NULL CONSTRAINT PK_OnboardingTemplateItems PRIMARY KEY,
  [CompanyID]              int NOT NULL,
  [TemplateID]             int NOT NULL,
  [ItemKey]                nvarchar(100) NOT NULL,
  [TitleAr]                nvarchar(300) NOT NULL,
  [TitleEn]                nvarchar(300) NOT NULL,
  [DescriptionAr]          nvarchar(1000) NULL,
  [DescriptionEn]          nvarchar(1000) NULL,
  [Responsibility]         nvarchar(30) NOT NULL CONSTRAINT DF_OnbTplItem_Resp DEFAULT ('Hr'),
  [IsMandatory]            bit NOT NULL CONSTRAINT DF_OnbTplItem_Mand DEFAULT (1),
  [DueOffsetDays]          int NULL,
  [SortOrder]              int NOT NULL CONSTRAINT DF_OnbTplItem_Sort DEFAULT (0),
  [RequiredDocumentTypeID] bigint NULL,
  [CreatedBy]              int NULL,
  [CreatedAt]              datetime2(7) NULL,
  [UpdatedBy]              int NULL,
  [UpdatedAt]              datetime2(7) NULL,
  CONSTRAINT FK_OnbTplItem_Template FOREIGN KEY ([TemplateID]) REFERENCES dbo.OnboardingTemplates([ID]) ON DELETE CASCADE
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_OnbTplItem_Template_Key' AND object_id = OBJECT_ID('dbo.OnboardingTemplateItems'))
 CREATE UNIQUE INDEX UX_OnbTplItem_Template_Key ON dbo.OnboardingTemplateItems ([TemplateID], [ItemKey]);

IF OBJECT_ID('dbo.EmployeeOnboardings','U') IS NULL
CREATE TABLE dbo.EmployeeOnboardings (
  [ID]                   int IDENTITY(1,1) NOT NULL CONSTRAINT PK_EmployeeOnboardings PRIMARY KEY,
  [CompanyID]            int NOT NULL,
  [EmployeeID]           int NOT NULL,
  [TemplateID]           int NULL,
  [Status]               nvarchar(20) NOT NULL CONSTRAINT DF_Onb_Status DEFAULT ('NotStarted'),
  [StartedAt]            datetime2(7) NULL,
  [TargetCompletionDate] datetime2(7) NULL,
  [CompletedAt]          datetime2(7) NULL,
  [CompletedBy]          int NULL,
  [Notes]                nvarchar(2000) NULL,
  [CreatedBy]            int NULL,
  [CreatedAt]            datetime2(7) NULL,
  [UpdatedBy]            int NULL,
  [UpdatedAt]            datetime2(7) NULL,
  CONSTRAINT FK_Onb_Employee FOREIGN KEY ([EmployeeID]) REFERENCES dbo.Employee([ID])
);
-- one plan per employee: the service returns an existing plan, and this index makes that true under concurrency
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_Onb_Company_Employee' AND object_id = OBJECT_ID('dbo.EmployeeOnboardings'))
 CREATE UNIQUE INDEX UX_Onb_Company_Employee ON dbo.EmployeeOnboardings ([CompanyID], [EmployeeID]);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Onb_Company_Status' AND object_id = OBJECT_ID('dbo.EmployeeOnboardings'))
 CREATE INDEX IX_Onb_Company_Status ON dbo.EmployeeOnboardings ([CompanyID], [Status]) INCLUDE ([EmployeeID], [TargetCompletionDate]);

IF OBJECT_ID('dbo.EmployeeOnboardingItems','U') IS NULL
CREATE TABLE dbo.EmployeeOnboardingItems (
  [ID]                     int IDENTITY(1,1) NOT NULL CONSTRAINT PK_EmployeeOnboardingItems PRIMARY KEY,
  [CompanyID]              int NOT NULL,
  [OnboardingID]           int NOT NULL,
  [ItemKey]                nvarchar(100) NOT NULL,
  [TitleAr]                nvarchar(300) NOT NULL,
  [TitleEn]                nvarchar(300) NOT NULL,
  [DescriptionAr]          nvarchar(1000) NULL,
  [DescriptionEn]          nvarchar(1000) NULL,
  [Responsibility]         nvarchar(30) NOT NULL CONSTRAINT DF_OnbItem_Resp DEFAULT ('Hr'),
  [ResponsibleEmployeeID]  int NULL,
  [IsMandatory]            bit NOT NULL CONSTRAINT DF_OnbItem_Mand DEFAULT (1),
  [DueDate]                datetime2(7) NULL,
  [SortOrder]              int NOT NULL CONSTRAINT DF_OnbItem_Sort DEFAULT (0),
  [Status]                 nvarchar(20) NOT NULL CONSTRAINT DF_OnbItem_Status DEFAULT ('Pending'),
  [RequiredDocumentTypeID] bigint NULL,
  [CompletedAt]            datetime2(7) NULL,
  [CompletedBy]            int NULL,
  [WaivedAt]               datetime2(7) NULL,
  [WaivedBy]               int NULL,
  [WaiverReason]           nvarchar(1000) NULL,
  [Notes]                  nvarchar(2000) NULL,
  [CreatedBy]              int NULL,
  [CreatedAt]              datetime2(7) NULL,
  [UpdatedBy]              int NULL,
  [UpdatedAt]              datetime2(7) NULL,
  CONSTRAINT FK_OnbItem_Onboarding FOREIGN KEY ([OnboardingID]) REFERENCES dbo.EmployeeOnboardings([ID]) ON DELETE CASCADE
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_OnbItem_Onboarding' AND object_id = OBJECT_ID('dbo.EmployeeOnboardingItems'))
 CREATE INDEX IX_OnbItem_Onboarding ON dbo.EmployeeOnboardingItems ([OnboardingID], [SortOrder]);
-- the overdue query: only rows that can ever be overdue are in it
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_OnbItem_Company_Due_Open' AND object_id = OBJECT_ID('dbo.EmployeeOnboardingItems'))
 CREATE INDEX IX_OnbItem_Company_Due_Open ON dbo.EmployeeOnboardingItems ([CompanyID], [DueDate])
  INCLUDE ([OnboardingID], [TitleAr], [TitleEn], [Responsibility], [IsMandatory])
  WHERE [Status] IN ('Pending','InProgress') AND [DueDate] IS NOT NULL;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_OnbItem_DocType' AND object_id = OBJECT_ID('dbo.EmployeeOnboardingItems'))
 CREATE INDEX IX_OnbItem_DocType ON dbo.EmployeeOnboardingItems ([RequiredDocumentTypeID]) WHERE [RequiredDocumentTypeID] IS NOT NULL;

-- column census: every expected column with its exact type, length (bytes; -1 = not a string) and nullability,
-- and no column this slice does not know.
DECLARE @census TABLE (tbl sysname, col sysname, typ sysname, len_ smallint, nul bit);
INSERT INTO @census (tbl, col, typ, len_, nul) VALUES
  (N'OnboardingTemplates',N'ID',N'int',-1,0),
  (N'OnboardingTemplates',N'CompanyID',N'int',-1,0),
  (N'OnboardingTemplates',N'NameAr',N'nvarchar',400,0),
  (N'OnboardingTemplates',N'NameEn',N'nvarchar',400,0),
  (N'OnboardingTemplates',N'IsActive',N'bit',-1,0),
  (N'OnboardingTemplates',N'IsDefault',N'bit',-1,0),
  (N'OnboardingTemplates',N'DefaultDurationDays',N'int',-1,1),
  (N'OnboardingTemplates',N'CreatedBy',N'int',-1,1),
  (N'OnboardingTemplates',N'CreatedAt',N'datetime2',-1,1),
  (N'OnboardingTemplates',N'UpdatedBy',N'int',-1,1),
  (N'OnboardingTemplates',N'UpdatedAt',N'datetime2',-1,1),
  (N'OnboardingTemplateItems',N'ID',N'int',-1,0),
  (N'OnboardingTemplateItems',N'CompanyID',N'int',-1,0),
  (N'OnboardingTemplateItems',N'TemplateID',N'int',-1,0),
  (N'OnboardingTemplateItems',N'ItemKey',N'nvarchar',200,0),
  (N'OnboardingTemplateItems',N'TitleAr',N'nvarchar',600,0),
  (N'OnboardingTemplateItems',N'TitleEn',N'nvarchar',600,0),
  (N'OnboardingTemplateItems',N'DescriptionAr',N'nvarchar',2000,1),
  (N'OnboardingTemplateItems',N'DescriptionEn',N'nvarchar',2000,1),
  (N'OnboardingTemplateItems',N'Responsibility',N'nvarchar',60,0),
  (N'OnboardingTemplateItems',N'IsMandatory',N'bit',-1,0),
  (N'OnboardingTemplateItems',N'DueOffsetDays',N'int',-1,1),
  (N'OnboardingTemplateItems',N'SortOrder',N'int',-1,0),
  (N'OnboardingTemplateItems',N'RequiredDocumentTypeID',N'bigint',-1,1),
  (N'OnboardingTemplateItems',N'CreatedBy',N'int',-1,1),
  (N'OnboardingTemplateItems',N'CreatedAt',N'datetime2',-1,1),
  (N'OnboardingTemplateItems',N'UpdatedBy',N'int',-1,1),
  (N'OnboardingTemplateItems',N'UpdatedAt',N'datetime2',-1,1),
  (N'EmployeeOnboardings',N'ID',N'int',-1,0),
  (N'EmployeeOnboardings',N'CompanyID',N'int',-1,0),
  (N'EmployeeOnboardings',N'EmployeeID',N'int',-1,0),
  (N'EmployeeOnboardings',N'TemplateID',N'int',-1,1),
  (N'EmployeeOnboardings',N'Status',N'nvarchar',40,0),
  (N'EmployeeOnboardings',N'StartedAt',N'datetime2',-1,1),
  (N'EmployeeOnboardings',N'TargetCompletionDate',N'datetime2',-1,1),
  (N'EmployeeOnboardings',N'CompletedAt',N'datetime2',-1,1),
  (N'EmployeeOnboardings',N'CompletedBy',N'int',-1,1),
  (N'EmployeeOnboardings',N'Notes',N'nvarchar',4000,1),
  (N'EmployeeOnboardings',N'CreatedBy',N'int',-1,1),
  (N'EmployeeOnboardings',N'CreatedAt',N'datetime2',-1,1),
  (N'EmployeeOnboardings',N'UpdatedBy',N'int',-1,1),
  (N'EmployeeOnboardings',N'UpdatedAt',N'datetime2',-1,1),
  (N'EmployeeOnboardingItems',N'ID',N'int',-1,0),
  (N'EmployeeOnboardingItems',N'CompanyID',N'int',-1,0),
  (N'EmployeeOnboardingItems',N'OnboardingID',N'int',-1,0),
  (N'EmployeeOnboardingItems',N'ItemKey',N'nvarchar',200,0),
  (N'EmployeeOnboardingItems',N'TitleAr',N'nvarchar',600,0),
  (N'EmployeeOnboardingItems',N'TitleEn',N'nvarchar',600,0),
  (N'EmployeeOnboardingItems',N'DescriptionAr',N'nvarchar',2000,1),
  (N'EmployeeOnboardingItems',N'DescriptionEn',N'nvarchar',2000,1),
  (N'EmployeeOnboardingItems',N'Responsibility',N'nvarchar',60,0),
  (N'EmployeeOnboardingItems',N'ResponsibleEmployeeID',N'int',-1,1),
  (N'EmployeeOnboardingItems',N'IsMandatory',N'bit',-1,0),
  (N'EmployeeOnboardingItems',N'DueDate',N'datetime2',-1,1),
  (N'EmployeeOnboardingItems',N'SortOrder',N'int',-1,0),
  (N'EmployeeOnboardingItems',N'Status',N'nvarchar',40,0),
  (N'EmployeeOnboardingItems',N'RequiredDocumentTypeID',N'bigint',-1,1),
  (N'EmployeeOnboardingItems',N'CompletedAt',N'datetime2',-1,1),
  (N'EmployeeOnboardingItems',N'CompletedBy',N'int',-1,1),
  (N'EmployeeOnboardingItems',N'WaivedAt',N'datetime2',-1,1),
  (N'EmployeeOnboardingItems',N'WaivedBy',N'int',-1,1),
  (N'EmployeeOnboardingItems',N'WaiverReason',N'nvarchar',2000,1),
  (N'EmployeeOnboardingItems',N'Notes',N'nvarchar',4000,1),
  (N'EmployeeOnboardingItems',N'CreatedBy',N'int',-1,1),
  (N'EmployeeOnboardingItems',N'CreatedAt',N'datetime2',-1,1),
  (N'EmployeeOnboardingItems',N'UpdatedBy',N'int',-1,1),
  (N'EmployeeOnboardingItems',N'UpdatedAt',N'datetime2',-1,1);
DECLARE @matched int = (SELECT COUNT(*) FROM @census e JOIN sys.columns c ON c.object_id = OBJECT_ID(N'dbo.' + e.tbl) AND c.name = e.col
   AND TYPE_NAME(c.user_type_id) = e.typ AND c.is_nullable = e.nul AND (e.len_ = -1 OR c.max_length = e.len_));
DECLARE @extra int = (SELECT COUNT(*) FROM sys.columns c WHERE c.object_id IN (OBJECT_ID('dbo.OnboardingTemplates'), OBJECT_ID('dbo.OnboardingTemplateItems'),
   OBJECT_ID('dbo.EmployeeOnboardings'), OBJECT_ID('dbo.EmployeeOnboardingItems'))
   AND NOT EXISTS (SELECT 1 FROM @census e WHERE OBJECT_ID(N'dbo.' + e.tbl) = c.object_id AND e.col = c.name));
IF @extra <> 0
BEGIN
  DECLARE @xmsg nvarchar(200) = CONCAT(N'Onboarding census found ', @extra, N' column(s) this slice does not know. Rolled back; stop and look.');
  THROW 52565, @xmsg, 1;
END

-- read-back
DECLARE @ok int = 0;
SELECT @ok =
   (SELECT COUNT(*) FROM sys.tables WHERE name IN (N'OnboardingTemplates',N'OnboardingTemplateItems',N'EmployeeOnboardings',N'EmployeeOnboardingItems') AND schema_id = SCHEMA_ID('dbo'))
 + @matched
 + (SELECT COUNT(*) FROM sys.indexes i JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
      JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
      WHERE i.is_primary_key = 1 AND c.name = N'ID' AND c.is_identity = 1
      AND i.object_id IN (OBJECT_ID('dbo.OnboardingTemplates'), OBJECT_ID('dbo.OnboardingTemplateItems'), OBJECT_ID('dbo.EmployeeOnboardings'), OBJECT_ID('dbo.EmployeeOnboardingItems')))
 + (SELECT COUNT(*) FROM sys.foreign_keys WHERE name IN (N'FK_OnbTplItem_Template',N'FK_Onb_Employee',N'FK_OnbItem_Onboarding') AND is_disabled = 0 AND is_not_trusted = 0)
 + (SELECT COUNT(*) FROM sys.foreign_keys WHERE name IN (N'FK_OnbTplItem_Template',N'FK_OnbItem_Onboarding') AND delete_referential_action = 1)
 + (SELECT COUNT(*) FROM sys.default_constraints WHERE name IN (N'DF_OnbTpl_Active',N'DF_OnbTpl_Default',N'DF_OnbTplItem_Resp',N'DF_OnbTplItem_Mand',N'DF_OnbTplItem_Sort',N'DF_Onb_Status',N'DF_OnbItem_Resp',N'DF_OnbItem_Mand',N'DF_OnbItem_Sort',N'DF_OnbItem_Status'))
 + (SELECT COUNT(*) FROM sys.indexes i WHERE (i.name = N'UX_OnbTpl_Company_Default' AND i.object_id = OBJECT_ID('dbo.OnboardingTemplates') AND i.is_unique = 1 AND i.has_filter = 1)
   OR (i.name = N'IX_OnbTpl_Company' AND i.object_id = OBJECT_ID('dbo.OnboardingTemplates') AND i.is_unique = 0 AND i.has_filter = 0)
   OR (i.name = N'UX_OnbTplItem_Template_Key' AND i.object_id = OBJECT_ID('dbo.OnboardingTemplateItems') AND i.is_unique = 1 AND i.has_filter = 0)
   OR (i.name = N'UX_Onb_Company_Employee' AND i.object_id = OBJECT_ID('dbo.EmployeeOnboardings') AND i.is_unique = 1 AND i.has_filter = 0)
   OR (i.name = N'IX_Onb_Company_Status' AND i.object_id = OBJECT_ID('dbo.EmployeeOnboardings') AND i.is_unique = 0 AND i.has_filter = 0)
   OR (i.name = N'IX_OnbItem_Onboarding' AND i.object_id = OBJECT_ID('dbo.EmployeeOnboardingItems') AND i.is_unique = 0 AND i.has_filter = 0)
   OR (i.name = N'IX_OnbItem_Company_Due_Open' AND i.object_id = OBJECT_ID('dbo.EmployeeOnboardingItems') AND i.is_unique = 0 AND i.has_filter = 1)
   OR (i.name = N'IX_OnbItem_DocType' AND i.object_id = OBJECT_ID('dbo.EmployeeOnboardingItems') AND i.is_unique = 0 AND i.has_filter = 1));
-- 4 tables + 67 census columns + 4 identity keys + 3 keys + 2 cascades + 10 defaults + 8 indexes = 98
IF @ok <> 98
BEGIN
  DECLARE @msg nvarchar(200) = CONCAT(N'Onboarding read-back found ', @ok, N' of 98 expected parts. Rolled back; stop and look.');
  THROW 52566, @msg, 1;
END

COMMIT TRANSACTION;
PRINT N'hr_onboarding_tables: the four onboarding tables in place (census 67/67, read-back 98/98).';
