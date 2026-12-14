-- ACCOUNTING PHASE 1 — cheques we write, and the due-date follow-up for every cheque (ACCOUNTING-GAPS-BRIEF item 10).
-- Two NEW tables; nothing existing is altered, no data is written, and no trigger is created.
-- Idempotent and additive: safe to run more than once. Apply BEFORE the code that reads these tables.
--   IssuedCheques  : one cheque written on one of our bank accounts: number, payee (a supplier, through a payment
--                    voucher, or anyone else, through the account it pays), amount, the date written on it (later than
--                    the issue date = post-dated), and the entries that issued and cleared it. A cheque is corrected by
--                    voiding it (its issue entry is reversed), never by editing or deleting it.
--   ChequeSettings : one row per company: the cheques-payable account the issue entries credit, and how many days
--                    ahead a cheque's due date becomes a follow-up task.
-- Received cheques keep their existing table (ReceiptCheques, cheques_under_collection.sql), untouched.
-- RUN ON ONE CONNECTION with sqlcmd -I -b (QUOTED_IDENTIFIER ON for the filtered indexes; XACT_ABORT rolls
-- everything back on any failure). Ends with a read-back that THROWS 51763 if any object is missing or untrusted.
-- CreatedBy/UpdatedBy carry no FK to Employees on purpose: the record outlives a removed employee.
SET XACT_ABORT ON;
-- foreign keys take a schema-stability lock on Accounts, BankAccounts, Vendors, Payments and JournalEntries: give up
-- after 60 seconds (error 1222, rolled back whole by XACT_ABORT) instead of queueing behind a blocker
SET LOCK_TIMEOUT 60000;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.Accounts','U') IS NULL OR OBJECT_ID('dbo.JournalEntries','U') IS NULL OR OBJECT_ID('dbo.BankAccounts','U') IS NULL
   OR OBJECT_ID('dbo.Vendors','U') IS NULL OR OBJECT_ID('dbo.Payments','U') IS NULL
 THROW 51762,'The accounting schema (Accounts, JournalEntries, BankAccounts, Vendors, Payments) must exist first.',1;

IF OBJECT_ID('dbo.IssuedCheques','U') IS NULL
CREATE TABLE dbo.IssuedCheques (
  [ID]               int IDENTITY(1,1) NOT NULL CONSTRAINT PK_IssuedCheques PRIMARY KEY,
  [CompanyID]        int NOT NULL,
  [ChequeNo]         nvarchar(40) NOT NULL,
  [BankAccountId]    int NOT NULL CONSTRAINT FK_IssuedCheques_Bank REFERENCES dbo.BankAccounts([ID]),
  [PayeeName]        nvarchar(200) NOT NULL,
  -- a supplier is paid through a payment voucher; anyone else through the account the cheque pays
  [VendorId]         int NULL CONSTRAINT FK_IssuedCheques_Vendor REFERENCES dbo.Vendors([ID]),
  [PaymentId]        int NULL CONSTRAINT FK_IssuedCheques_Payment REFERENCES dbo.Payments([ID]),
  [DebitAccountId]   int NULL CONSTRAINT FK_IssuedCheques_Debit REFERENCES dbo.Accounts([ID]),
  [Amount]           decimal(19,4) NOT NULL CONSTRAINT CK_IssuedCheques_Amount CHECK ([Amount] > 0),
  [IssueDate]        date NOT NULL,
  -- the date written on the cheque; later than IssueDate = post-dated
  [DueDate]          date NOT NULL,
  [Memo]             nvarchar(400) NULL,
  [Status]           nvarchar(20) NOT NULL CONSTRAINT DF_IssuedCheques_Status DEFAULT (N'Outstanding')
                     CONSTRAINT CK_IssuedCheques_Status CHECK ([Status] IN (N'Outstanding',N'Cleared',N'Voided')),
  [IssueEntryId]     int NULL CONSTRAINT FK_IssuedCheques_IssueEntry REFERENCES dbo.JournalEntries([ID]),
  -- frozen at issue, so clearing credits back the same account even if the setting changes later
  [PayableAccountId] int NOT NULL CONSTRAINT FK_IssuedCheques_Payable REFERENCES dbo.Accounts([ID]),
  [ClearedDate]      date NULL,
  [ClearingEntryId]  int NULL CONSTRAINT FK_IssuedCheques_ClearingEntry REFERENCES dbo.JournalEntries([ID]),
  [VoidedAt]         datetime2 NULL,
  [VoidReason]       nvarchar(400) NULL,
  [CreatedBy]        int NULL,
  [CreatedAt]        datetime2 NOT NULL CONSTRAINT DF_IssuedCheques_CreatedAt DEFAULT (SYSUTCDATETIME()),
  [UpdatedBy]        int NULL,
  [UpdatedAt]        datetime2 NULL,
  CONSTRAINT CK_IssuedCheques_Dates CHECK ([DueDate] >= [IssueDate]),
  -- exactly one way of paying: a supplier (with its payment voucher) or an account
  CONSTRAINT CK_IssuedCheques_Payee CHECK (([VendorId] IS NOT NULL AND [PaymentId] IS NOT NULL AND [DebitAccountId] IS NULL)
                                        OR ([VendorId] IS NULL AND [PaymentId] IS NULL AND [DebitAccountId] IS NOT NULL)),
  -- a status carries its proof
  CONSTRAINT CK_IssuedCheques_Cleared CHECK (([Status] = N'Cleared' AND [ClearingEntryId] IS NOT NULL AND [ClearedDate] IS NOT NULL)
                                          OR ([Status] <> N'Cleared' AND [ClearingEntryId] IS NULL AND [ClearedDate] IS NULL)),
  CONSTRAINT CK_IssuedCheques_Voided CHECK (([Status] = N'Voided' AND [VoidedAt] IS NOT NULL AND [VoidReason] IS NOT NULL)
                                         OR ([Status] <> N'Voided' AND [VoidedAt] IS NULL AND [VoidReason] IS NULL))
  -- deliberately NO "cleared on or after the cheque date" rule: a cheque is payable when presented (the Geneva rule
  -- Kuwait follows), so a bank may pay a post-dated cheque early; the register records what the bank did, and the
  -- service asks for the reason and writes it into the clearing entry
);
-- one live cheque per number per bank account; a voided cheque keeps its number in the register
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_IssuedCheques_No' AND object_id = OBJECT_ID('dbo.IssuedCheques'))
 CREATE UNIQUE INDEX UX_IssuedCheques_No ON dbo.IssuedCheques ([CompanyID],[BankAccountId],[ChequeNo]) WHERE [Status] <> N'Voided';
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_IssuedCheques_Payment' AND object_id = OBJECT_ID('dbo.IssuedCheques'))
 CREATE UNIQUE INDEX UX_IssuedCheques_Payment ON dbo.IssuedCheques ([PaymentId]) WHERE [PaymentId] IS NOT NULL;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_IssuedCheques_Due' AND object_id = OBJECT_ID('dbo.IssuedCheques'))
 CREATE INDEX IX_IssuedCheques_Due ON dbo.IssuedCheques ([CompanyID],[Status],[DueDate]);

IF OBJECT_ID('dbo.ChequeSettings','U') IS NULL
CREATE TABLE dbo.ChequeSettings (
  [ID]                     int IDENTITY(1,1) NOT NULL CONSTRAINT PK_ChequeSettings PRIMARY KEY,
  [CompanyID]              int NOT NULL,
  [IssuedPayableAccountId] int NULL CONSTRAINT FK_ChequeSettings_Payable REFERENCES dbo.Accounts([ID]),
  [ReminderDays]           int NOT NULL CONSTRAINT DF_ChequeSettings_Reminder DEFAULT (3)
                           CONSTRAINT CK_ChequeSettings_Reminder CHECK ([ReminderDays] BETWEEN 0 AND 60),
  [UpdatedBy]              int NULL,
  [UpdatedAt]              datetime2 NULL
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_ChequeSettings_Company' AND object_id = OBJECT_ID('dbo.ChequeSettings'))
 CREATE UNIQUE INDEX UX_ChequeSettings_Company ON dbo.ChequeSettings ([CompanyID]);

-- v3: v1 of this slice created CK_IssuedCheques_ClearAfterDue ("cleared on or after the cheque date"). An additive
-- IF OBJECT_ID ... IS NULL CREATE cannot take it away from a database where v1 already ran, so it is removed here, by
-- name, only if present. A cheque is payable when presented: an early clearing is legal and is recorded with its reason.
IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_IssuedCheques_ClearAfterDue' AND parent_object_id = OBJECT_ID(N'dbo.IssuedCheques'))
 ALTER TABLE dbo.IssuedCheques DROP CONSTRAINT CK_IssuedCheques_ClearAfterDue;

-- READ-BACK: an IF OBJECT_ID ... IS NULL skip on a table of another shape would otherwise end "successfully" on the
-- wrong schema. Every column, constraint and index this slice relies on must exist, be trusted and be enabled.
DECLARE @miss TABLE (n nvarchar(300) NOT NULL);
INSERT @miss (n) SELECT c.t + N'.' + c.c
FROM (VALUES (N'IssuedCheques',N'ID'),(N'IssuedCheques',N'CompanyID'),(N'IssuedCheques',N'ChequeNo'),(N'IssuedCheques',N'BankAccountId'),
             (N'IssuedCheques',N'PayeeName'),(N'IssuedCheques',N'VendorId'),(N'IssuedCheques',N'PaymentId'),(N'IssuedCheques',N'DebitAccountId'),
             (N'IssuedCheques',N'Amount'),(N'IssuedCheques',N'IssueDate'),(N'IssuedCheques',N'DueDate'),(N'IssuedCheques',N'Memo'),
             (N'IssuedCheques',N'Status'),(N'IssuedCheques',N'IssueEntryId'),(N'IssuedCheques',N'PayableAccountId'),(N'IssuedCheques',N'ClearedDate'),
             (N'IssuedCheques',N'ClearingEntryId'),(N'IssuedCheques',N'VoidedAt'),(N'IssuedCheques',N'VoidReason'),(N'IssuedCheques',N'CreatedBy'),
             (N'IssuedCheques',N'CreatedAt'),(N'IssuedCheques',N'UpdatedBy'),(N'IssuedCheques',N'UpdatedAt'),
             (N'ChequeSettings',N'ID'),(N'ChequeSettings',N'CompanyID'),(N'ChequeSettings',N'IssuedPayableAccountId'),(N'ChequeSettings',N'ReminderDays'),
             (N'ChequeSettings',N'UpdatedBy'),(N'ChequeSettings',N'UpdatedAt')) c(t, c)
WHERE COL_LENGTH(N'dbo.' + c.t, c.c) IS NULL;
-- each FK pinned to its own column and its target column through sys.foreign_key_columns, not by name alone
INSERT @miss (n) SELECT k.n
FROM (VALUES (N'FK_IssuedCheques_Bank',N'dbo.IssuedCheques',N'BankAccountId',N'dbo.BankAccounts'),
             (N'FK_IssuedCheques_Vendor',N'dbo.IssuedCheques',N'VendorId',N'dbo.Vendors'),
             (N'FK_IssuedCheques_Payment',N'dbo.IssuedCheques',N'PaymentId',N'dbo.Payments'),
             (N'FK_IssuedCheques_Debit',N'dbo.IssuedCheques',N'DebitAccountId',N'dbo.Accounts'),
             (N'FK_IssuedCheques_IssueEntry',N'dbo.IssuedCheques',N'IssueEntryId',N'dbo.JournalEntries'),
             (N'FK_IssuedCheques_Payable',N'dbo.IssuedCheques',N'PayableAccountId',N'dbo.Accounts'),
             (N'FK_IssuedCheques_ClearingEntry',N'dbo.IssuedCheques',N'ClearingEntryId',N'dbo.JournalEntries'),
             (N'FK_ChequeSettings_Payable',N'dbo.ChequeSettings',N'IssuedPayableAccountId',N'dbo.Accounts')) k(n, t, c, r)
WHERE NOT EXISTS (SELECT 1 FROM sys.foreign_keys f
                  JOIN sys.foreign_key_columns fc ON fc.constraint_object_id = f.object_id
                  WHERE f.name = k.n AND f.is_not_trusted = 0 AND f.is_disabled = 0
                    AND f.parent_object_id = OBJECT_ID(k.t) AND f.referenced_object_id = OBJECT_ID(k.r)
                    AND fc.parent_object_id = OBJECT_ID(k.t) AND fc.parent_column_id = COLUMNPROPERTY(OBJECT_ID(k.t), k.c, 'ColumnId')
                    AND fc.referenced_column_id = COLUMNPROPERTY(OBJECT_ID(k.r), N'ID', 'ColumnId')
                    AND (SELECT COUNT(*) FROM sys.foreign_key_columns z WHERE z.constraint_object_id = f.object_id) = 1);
INSERT @miss (n) SELECT k.n
FROM (VALUES (N'CK_IssuedCheques_Amount'),(N'CK_IssuedCheques_Status'),(N'CK_IssuedCheques_Dates'),(N'CK_IssuedCheques_Payee'),(N'CK_IssuedCheques_Cleared'),
             (N'CK_IssuedCheques_Voided'),(N'CK_ChequeSettings_Reminder')) k(n)
WHERE NOT EXISTS (SELECT 1 FROM sys.check_constraints x WHERE x.name = k.n AND x.is_not_trusted = 0 AND x.is_disabled = 0 AND x.parent_object_id IN (OBJECT_ID(N'dbo.IssuedCheques'), OBJECT_ID(N'dbo.ChequeSettings')));
-- and what must be ABSENT: a database still carrying v1's early-clearing refusal fails loudly instead of passing
INSERT @miss (n) SELECT N'CK_IssuedCheques_ClearAfterDue(must be absent)'
WHERE EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_IssuedCheques_ClearAfterDue');
INSERT @miss (n) SELECT k.n
FROM (VALUES (N'dbo.IssuedCheques',N'PK_IssuedCheques',1,0),(N'dbo.IssuedCheques',N'UX_IssuedCheques_No',1,1),(N'dbo.IssuedCheques',N'UX_IssuedCheques_Payment',1,1),
             (N'dbo.IssuedCheques',N'IX_IssuedCheques_Due',0,0),(N'dbo.ChequeSettings',N'PK_ChequeSettings',1,0),(N'dbo.ChequeSettings',N'UX_ChequeSettings_Company',1,0)) k(t, n, u, f)
WHERE NOT EXISTS (SELECT 1 FROM sys.indexes i WHERE i.object_id = OBJECT_ID(k.t) AND i.name = k.n AND i.is_unique = k.u AND i.has_filter = k.f AND i.is_disabled = 0);
INSERT @miss (n) SELECT k.n
FROM (VALUES (N'dbo.IssuedCheques',N'DF_IssuedCheques_Status'),(N'dbo.IssuedCheques',N'DF_IssuedCheques_CreatedAt'),(N'dbo.ChequeSettings',N'DF_ChequeSettings_Reminder')) k(t, n)
WHERE NOT EXISTS (SELECT 1 FROM sys.default_constraints d WHERE d.name = k.n AND d.parent_object_id = OBJECT_ID(k.t));
-- the assertion is the COUNT; the list is only the message (built with FOR XML, not by aggregate concatenation)
IF (SELECT COUNT(*) FROM @miss) > 0
BEGIN
  DECLARE @msg nvarchar(2048) = LEFT(N'Issued cheques slice read-back failed; missing, untrusted or disabled: '
    + (SELECT n + N' ' FROM @miss FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 2048);
  THROW 51763, @msg, 1;
END

COMMIT TRANSACTION;
SELECT t.name AS [Table], (SELECT COUNT(*) FROM sys.partitions p WHERE p.object_id = t.object_id AND p.index_id IN (0,1) AND p.rows > 0) AS NonEmptyPartitions
FROM sys.tables t WHERE t.name IN (N'IssuedCheques',N'ChequeSettings') ORDER BY t.name;
