-- ACCOUNTING PHASE 1 — payment reminders by aging stage (ACCOUNTING-GAPS-BRIEF item 14).
-- Four NEW tables; nothing existing is altered, no data is written, and no trigger is created.
-- Idempotent and additive: safe to run more than once. Apply BEFORE the code that reads these tables:
-- the reminder screens, the Accounting.DunningLetters report, AND the daily background run
-- (DocumentExpiryHostedService -> DunningFollowUp), which reads DunningSettings for every company each day and sends
-- nothing unless that company turned automatic reminders on (AutoSend defaults to 0 here and in the code).
--   DunningLevels  : one reminder stage per company: from how many days overdue, how often it repeats, on which
--                    channels, and its texts (Arabic required, English optional) with placeholders.
--   DunningLetters : one reminder written to one customer on one channel: what it said, to whom, the overdue picture
--                    it was based on, and what became of it. An email names its row in the company outbox
--                    (CommMessages) with no FK on purpose: the outbox is the Comm module's and is purged on its own terms.
--   DunningSettings: one row per company: automatic sending (off by default), the letter language, the minimum amount.
--   DunningHolds   : customers no reminder may reach while the hold lasts (one row per customer; lifting ends it).
-- RUN ON ONE CONNECTION with sqlcmd -I -b (XACT_ABORT rolls everything back on any failure). Ends with a read-back
-- that THROWS 51763 if any object is missing or untrusted.
-- UpdatedBy/SentBy/CreatedBy carry no FK to Employees on purpose: the record outlives a removed employee.
SET XACT_ABORT ON;
-- the foreign keys take a schema-stability lock on Customers: give up after 60 seconds (error 1222, rolled back whole by
-- XACT_ABORT) instead of queueing behind a blocker
SET LOCK_TIMEOUT 60000;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.Customers','U') IS NULL
 THROW 51762,'The customer table (Customers) must exist first.',1;

IF OBJECT_ID('dbo.DunningLevels','U') IS NULL
CREATE TABLE dbo.DunningLevels (
  [ID]          int IDENTITY(1,1) NOT NULL CONSTRAINT PK_DunningLevels PRIMARY KEY,
  [CompanyID]   int NOT NULL,
  [Seq]         int NOT NULL CONSTRAINT CK_DunningLevels_Seq CHECK ([Seq] BETWEEN 1 AND 9),
  [Name]        nvarchar(100) NOT NULL CONSTRAINT CK_DunningLevels_Name CHECK (LEN([Name]) > 0),
  [NameEn]      nvarchar(100) NULL,
  [DaysOverdue] int NOT NULL CONSTRAINT CK_DunningLevels_Days CHECK ([DaysOverdue] BETWEEN 1 AND 3650),
  [RepeatDays]  int NOT NULL CONSTRAINT CK_DunningLevels_Repeat CHECK ([RepeatDays] BETWEEN 0 AND 365),
  [SendEmail]   bit NOT NULL CONSTRAINT DF_DunningLevels_SendEmail DEFAULT (1),
  [SendSms]     bit NOT NULL CONSTRAINT DF_DunningLevels_SendSms DEFAULT (0),
  [SubjectAr]   nvarchar(200) NOT NULL,
  [SubjectEn]   nvarchar(200) NULL,
  [BodyAr]      nvarchar(max) NOT NULL,
  [BodyEn]      nvarchar(max) NULL,
  [SmsAr]       nvarchar(480) NULL,
  [SmsEn]       nvarchar(480) NULL,
  [IsActive]    bit NOT NULL CONSTRAINT DF_DunningLevels_Active DEFAULT (1),
  [UpdatedBy]   int NOT NULL,
  [UpdatedAt]   datetime2 NOT NULL CONSTRAINT DF_DunningLevels_UpdatedAt DEFAULT (SYSUTCDATETIME()),
  -- a stage reaches the customer on at least one channel
  CONSTRAINT CK_DunningLevels_Channel CHECK ([SendEmail] = 1 OR [SendSms] = 1)
);
-- Each index is created through EXEC and only when its columns exist: a pre-existing table of another shape must reach
-- the read-back below and be refused there by name (THROW 51763), not stop the whole batch at compile time.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_DunningLevels_Seq' AND object_id = OBJECT_ID('dbo.DunningLevels'))
   AND COL_LENGTH(N'dbo.DunningLevels',N'CompanyID') IS NOT NULL AND COL_LENGTH(N'dbo.DunningLevels',N'Seq') IS NOT NULL
 EXEC(N'CREATE UNIQUE INDEX UX_DunningLevels_Seq ON dbo.DunningLevels ([CompanyID],[Seq]);');

IF OBJECT_ID('dbo.DunningLetters','U') IS NULL
CREATE TABLE dbo.DunningLetters (
  [ID]            int IDENTITY(1,1) NOT NULL CONSTRAINT PK_DunningLetters PRIMARY KEY,
  [CompanyID]     int NOT NULL,
  [CustomerId]    int NOT NULL CONSTRAINT FK_DunningLetters_Customer REFERENCES dbo.Customers([ID]),
  [LevelId]       int NOT NULL CONSTRAINT FK_DunningLetters_Level REFERENCES dbo.DunningLevels([ID]),
  [Seq]           int NOT NULL,
  [Channel]       nvarchar(10) NOT NULL CONSTRAINT CK_DunningLetters_Channel CHECK ([Channel] IN (N'Email',N'Sms')),
  [Recipient]     nvarchar(200) NOT NULL CONSTRAINT CK_DunningLetters_Recipient CHECK (LEN([Recipient]) > 0),
  [Subject]       nvarchar(200) NULL,
  [Body]          nvarchar(max) NOT NULL,
  [OverdueTotal]  decimal(19,4) NOT NULL CONSTRAINT CK_DunningLetters_Total CHECK ([OverdueTotal] > 0),
  [OldestDays]    int NOT NULL CONSTRAINT CK_DunningLetters_Days CHECK ([OldestDays] > 0),
  [InvoiceCount]  int NOT NULL CONSTRAINT CK_DunningLetters_Count CHECK ([InvoiceCount] > 0),
  [Status]        nvarchar(10) NOT NULL CONSTRAINT DF_DunningLetters_Status DEFAULT (N'Queued'),
  [Error]         nvarchar(400) NULL,
  [CommMessageId] int NULL,
  [Mode]          nvarchar(10) NOT NULL CONSTRAINT DF_DunningLetters_Mode DEFAULT (N'Manual'),
  [SentBy]        int NULL,
  [CreatedAt]     datetime2 NOT NULL CONSTRAINT DF_DunningLetters_CreatedAt DEFAULT (SYSUTCDATETIME()),
  [SentAt]        datetime2 NULL,
  CONSTRAINT CK_DunningLetters_Status CHECK ([Status] IN (N'Queued',N'Sent',N'Failed')),
  -- a person sent it by hand (named), or the daily run sent it because the company turned automatic reminders on.
  -- IS NOT NULL is spelled out: a NULL SentBy makes [SentBy] > 0 UNKNOWN, and a CHECK lets UNKNOWN through
  CONSTRAINT CK_DunningLetters_Mode CHECK (([Mode] = N'Manual' AND [SentBy] IS NOT NULL AND [SentBy] > 0) OR ([Mode] = N'Auto' AND [SentBy] IS NULL)),
  -- a status carries its proof
  CONSTRAINT CK_DunningLetters_Sent CHECK (([Status] = N'Sent' AND [SentAt] IS NOT NULL) OR ([Status] <> N'Sent' AND [SentAt] IS NULL)),
  CONSTRAINT CK_DunningLetters_Failed CHECK ([Status] <> N'Failed' OR [Error] IS NOT NULL),
  -- only an email goes through the company outbox
  CONSTRAINT CK_DunningLetters_Outbox CHECK ([CommMessageId] IS NULL OR [Channel] = N'Email')
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_DunningLetters_Customer' AND object_id = OBJECT_ID('dbo.DunningLetters'))
   AND COL_LENGTH(N'dbo.DunningLetters',N'CompanyID') IS NOT NULL AND COL_LENGTH(N'dbo.DunningLetters',N'CustomerId') IS NOT NULL AND COL_LENGTH(N'dbo.DunningLetters',N'CreatedAt') IS NOT NULL
 EXEC(N'CREATE INDEX IX_DunningLetters_Customer ON dbo.DunningLetters ([CompanyID],[CustomerId],[CreatedAt]);');
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_DunningLetters_Created' AND object_id = OBJECT_ID('dbo.DunningLetters'))
   AND COL_LENGTH(N'dbo.DunningLetters',N'CompanyID') IS NOT NULL AND COL_LENGTH(N'dbo.DunningLetters',N'CreatedAt') IS NOT NULL
 EXEC(N'CREATE INDEX IX_DunningLetters_Created ON dbo.DunningLetters ([CompanyID],[CreatedAt]);');

IF OBJECT_ID('dbo.DunningSettings','U') IS NULL
CREATE TABLE dbo.DunningSettings (
  [ID]        int IDENTITY(1,1) NOT NULL CONSTRAINT PK_DunningSettings PRIMARY KEY,
  [CompanyID] int NOT NULL,
  -- OFF until a person turns it on
  [AutoSend]  bit NOT NULL CONSTRAINT DF_DunningSettings_AutoSend DEFAULT (0),
  [Language]  nvarchar(4) NOT NULL CONSTRAINT DF_DunningSettings_Language DEFAULT (N'both'),
  [MinAmount] decimal(19,4) NOT NULL CONSTRAINT DF_DunningSettings_MinAmount DEFAULT (0),
  [UpdatedBy] int NOT NULL,
  [UpdatedAt] datetime2 NOT NULL CONSTRAINT DF_DunningSettings_UpdatedAt DEFAULT (SYSUTCDATETIME()),
  CONSTRAINT CK_DunningSettings_Language CHECK ([Language] IN (N'ar',N'en',N'both')),
  CONSTRAINT CK_DunningSettings_MinAmount CHECK ([MinAmount] >= 0)
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_DunningSettings_Company' AND object_id = OBJECT_ID('dbo.DunningSettings'))
   AND COL_LENGTH(N'dbo.DunningSettings',N'CompanyID') IS NOT NULL
 EXEC(N'CREATE UNIQUE INDEX UX_DunningSettings_Company ON dbo.DunningSettings ([CompanyID]);');

IF OBJECT_ID('dbo.DunningHolds','U') IS NULL
CREATE TABLE dbo.DunningHolds (
  [ID]         int IDENTITY(1,1) NOT NULL CONSTRAINT PK_DunningHolds PRIMARY KEY,
  [CompanyID]  int NOT NULL,
  [CustomerId] int NOT NULL CONSTRAINT FK_DunningHolds_Customer REFERENCES dbo.Customers([ID]),
  [Reason]     nvarchar(200) NOT NULL CONSTRAINT CK_DunningHolds_Reason CHECK (LEN([Reason]) > 0),
  [Until]      date NULL,
  [CreatedBy]  int NOT NULL,
  [CreatedAt]  datetime2 NOT NULL CONSTRAINT DF_DunningHolds_CreatedAt DEFAULT (SYSUTCDATETIME())
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_DunningHolds_Customer' AND object_id = OBJECT_ID('dbo.DunningHolds'))
   AND COL_LENGTH(N'dbo.DunningHolds',N'CompanyID') IS NOT NULL AND COL_LENGTH(N'dbo.DunningHolds',N'CustomerId') IS NOT NULL
 EXEC(N'CREATE UNIQUE INDEX UX_DunningHolds_Customer ON dbo.DunningHolds ([CompanyID],[CustomerId]);');

-- READ-BACK: an IF OBJECT_ID ... IS NULL skip on a table of another shape would otherwise end "successfully" on the
-- wrong schema. Every column, constraint and index this slice relies on must exist, be trusted and be enabled.
DECLARE @miss TABLE (n nvarchar(300) NOT NULL);
INSERT @miss (n) SELECT c.t + N'.' + c.c
FROM (VALUES (N'DunningLevels',N'ID'),(N'DunningLevels',N'CompanyID'),(N'DunningLevels',N'Seq'),(N'DunningLevels',N'Name'),(N'DunningLevels',N'NameEn'),
             (N'DunningLevels',N'DaysOverdue'),(N'DunningLevels',N'RepeatDays'),(N'DunningLevels',N'SendEmail'),(N'DunningLevels',N'SendSms'),
             (N'DunningLevels',N'SubjectAr'),(N'DunningLevels',N'SubjectEn'),(N'DunningLevels',N'BodyAr'),(N'DunningLevels',N'BodyEn'),
             (N'DunningLevels',N'SmsAr'),(N'DunningLevels',N'SmsEn'),(N'DunningLevels',N'IsActive'),(N'DunningLevels',N'UpdatedBy'),(N'DunningLevels',N'UpdatedAt'),
             (N'DunningLetters',N'ID'),(N'DunningLetters',N'CompanyID'),(N'DunningLetters',N'CustomerId'),(N'DunningLetters',N'LevelId'),(N'DunningLetters',N'Seq'),
             (N'DunningLetters',N'Channel'),(N'DunningLetters',N'Recipient'),(N'DunningLetters',N'Subject'),(N'DunningLetters',N'Body'),
             (N'DunningLetters',N'OverdueTotal'),(N'DunningLetters',N'OldestDays'),(N'DunningLetters',N'InvoiceCount'),(N'DunningLetters',N'Status'),
             (N'DunningLetters',N'Error'),(N'DunningLetters',N'CommMessageId'),(N'DunningLetters',N'Mode'),(N'DunningLetters',N'SentBy'),
             (N'DunningLetters',N'CreatedAt'),(N'DunningLetters',N'SentAt'),
             (N'DunningSettings',N'ID'),(N'DunningSettings',N'CompanyID'),(N'DunningSettings',N'AutoSend'),(N'DunningSettings',N'Language'),
             (N'DunningSettings',N'MinAmount'),(N'DunningSettings',N'UpdatedBy'),(N'DunningSettings',N'UpdatedAt'),
             (N'DunningHolds',N'ID'),(N'DunningHolds',N'CompanyID'),(N'DunningHolds',N'CustomerId'),(N'DunningHolds',N'Reason'),(N'DunningHolds',N'Until'),
             (N'DunningHolds',N'CreatedBy'),(N'DunningHolds',N'CreatedAt')) c(t, c)
WHERE COL_LENGTH(N'dbo.' + c.t, c.c) IS NULL;
-- each FK pinned to its own column and its target column through sys.foreign_key_columns, not by name alone
INSERT @miss (n) SELECT k.n
FROM (VALUES (N'FK_DunningLetters_Customer',N'dbo.DunningLetters',N'CustomerId',N'dbo.Customers'),
             (N'FK_DunningLetters_Level',N'dbo.DunningLetters',N'LevelId',N'dbo.DunningLevels'),
             (N'FK_DunningHolds_Customer',N'dbo.DunningHolds',N'CustomerId',N'dbo.Customers')) k(n, t, c, r)
WHERE NOT EXISTS (SELECT 1 FROM sys.foreign_keys f
                  JOIN sys.foreign_key_columns fc ON fc.constraint_object_id = f.object_id
                  WHERE f.name = k.n AND f.is_not_trusted = 0 AND f.is_disabled = 0
                    AND f.parent_object_id = OBJECT_ID(k.t) AND f.referenced_object_id = OBJECT_ID(k.r)
                    AND fc.parent_object_id = OBJECT_ID(k.t) AND fc.parent_column_id = COLUMNPROPERTY(OBJECT_ID(k.t), k.c, 'ColumnId')
                    AND fc.referenced_column_id = COLUMNPROPERTY(OBJECT_ID(k.r), N'ID', 'ColumnId')
                    AND (SELECT COUNT(*) FROM sys.foreign_key_columns z WHERE z.constraint_object_id = f.object_id) = 1);
INSERT @miss (n) SELECT k.n
FROM (VALUES (N'dbo.DunningLevels',N'CK_DunningLevels_Seq'),(N'dbo.DunningLevels',N'CK_DunningLevels_Name'),(N'dbo.DunningLevels',N'CK_DunningLevels_Days'),
             (N'dbo.DunningLevels',N'CK_DunningLevels_Repeat'),(N'dbo.DunningLevels',N'CK_DunningLevels_Channel'),
             (N'dbo.DunningLetters',N'CK_DunningLetters_Channel'),(N'dbo.DunningLetters',N'CK_DunningLetters_Recipient'),(N'dbo.DunningLetters',N'CK_DunningLetters_Total'),
             (N'dbo.DunningLetters',N'CK_DunningLetters_Days'),(N'dbo.DunningLetters',N'CK_DunningLetters_Count'),(N'dbo.DunningLetters',N'CK_DunningLetters_Status'),
             (N'dbo.DunningLetters',N'CK_DunningLetters_Mode'),(N'dbo.DunningLetters',N'CK_DunningLetters_Sent'),(N'dbo.DunningLetters',N'CK_DunningLetters_Failed'),
             (N'dbo.DunningLetters',N'CK_DunningLetters_Outbox'),
             (N'dbo.DunningSettings',N'CK_DunningSettings_Language'),(N'dbo.DunningSettings',N'CK_DunningSettings_MinAmount'),
             (N'dbo.DunningHolds',N'CK_DunningHolds_Reason')) k(t, n)
WHERE NOT EXISTS (SELECT 1 FROM sys.check_constraints x WHERE x.name = k.n AND x.is_not_trusted = 0 AND x.is_disabled = 0 AND x.parent_object_id = OBJECT_ID(k.t));
INSERT @miss (n) SELECT k.n
FROM (VALUES (N'dbo.DunningLevels',N'PK_DunningLevels',1,0),(N'dbo.DunningLevels',N'UX_DunningLevels_Seq',1,0),
             (N'dbo.DunningLetters',N'PK_DunningLetters',1,0),(N'dbo.DunningLetters',N'IX_DunningLetters_Customer',0,0),(N'dbo.DunningLetters',N'IX_DunningLetters_Created',0,0),
             (N'dbo.DunningSettings',N'PK_DunningSettings',1,0),(N'dbo.DunningSettings',N'UX_DunningSettings_Company',1,0),
             (N'dbo.DunningHolds',N'PK_DunningHolds',1,0),(N'dbo.DunningHolds',N'UX_DunningHolds_Customer',1,0)) k(t, n, u, f)
WHERE NOT EXISTS (SELECT 1 FROM sys.indexes i WHERE i.object_id = OBJECT_ID(k.t) AND i.name = k.n AND i.is_unique = k.u AND i.has_filter = k.f AND i.is_disabled = 0);
INSERT @miss (n) SELECT k.n
FROM (VALUES (N'dbo.DunningLevels',N'DF_DunningLevels_SendEmail'),(N'dbo.DunningLevels',N'DF_DunningLevels_SendSms'),(N'dbo.DunningLevels',N'DF_DunningLevels_Active'),
             (N'dbo.DunningLevels',N'DF_DunningLevels_UpdatedAt'),
             (N'dbo.DunningLetters',N'DF_DunningLetters_Status'),(N'dbo.DunningLetters',N'DF_DunningLetters_Mode'),(N'dbo.DunningLetters',N'DF_DunningLetters_CreatedAt'),
             (N'dbo.DunningSettings',N'DF_DunningSettings_AutoSend'),(N'dbo.DunningSettings',N'DF_DunningSettings_Language'),
             (N'dbo.DunningSettings',N'DF_DunningSettings_MinAmount'),(N'dbo.DunningSettings',N'DF_DunningSettings_UpdatedAt'),
             (N'dbo.DunningHolds',N'DF_DunningHolds_CreatedAt')) k(t, n)
WHERE NOT EXISTS (SELECT 1 FROM sys.default_constraints d WHERE d.name = k.n AND d.parent_object_id = OBJECT_ID(k.t));
-- automatic sending must default to OFF: a default of 1 would let the daily run send for a company nobody asked
IF NOT EXISTS (SELECT 1 FROM sys.default_constraints d WHERE d.name = N'DF_DunningSettings_AutoSend' AND d.parent_object_id = OBJECT_ID(N'dbo.DunningSettings')
               AND REPLACE(REPLACE(d.definition, N'(', N''), N')', N'') = N'0')
  INSERT @miss (n) VALUES (N'DF_DunningSettings_AutoSend=0');
-- the assertion is the COUNT; the list is only the message (built with FOR XML, not by aggregate concatenation)
IF (SELECT COUNT(*) FROM @miss) > 0
BEGIN
  DECLARE @msg nvarchar(2048) = LEFT(N'Dunning slice read-back failed; missing, untrusted or disabled: '
    + (SELECT n + N' ' FROM @miss FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 2048);
  THROW 51763, @msg, 1;
END

COMMIT TRANSACTION;
SELECT t.name AS [Table], (SELECT COUNT(*) FROM sys.partitions p WHERE p.object_id = t.object_id AND p.index_id IN (0,1) AND p.rows > 0) AS NonEmptyPartitions
FROM sys.tables t WHERE t.name IN (N'DunningLevels',N'DunningLetters',N'DunningSettings',N'DunningHolds') ORDER BY t.name;
