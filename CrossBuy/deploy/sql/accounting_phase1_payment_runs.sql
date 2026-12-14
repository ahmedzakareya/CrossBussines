-- ACCOUNTING PHASE 1 — the supplier payment run (ACCOUNTING-GAPS-BRIEF item 13).
-- Three NEW tables; nothing existing is altered, no data is written, and no trigger is created.
-- Idempotent and additive: safe to run more than once. Apply BEFORE the code that reads these tables
-- (no background service reads them; the payment-run screens, the supplier bank details screen and the
-- Accounting.PaymentRuns report do).
--   PaymentRuns       : one batch of supplier payments from one bank account on one date: Draft -> Approved -> Paid,
--                       or Cancelled. Approval is by a second person (never the one who made the run); each status
--                       carries its proof (who and when).
--   PaymentRunLines   : one supplier invoice in a run, with the amount to pay it. While the run is open the line holds
--                       the invoice (IsOpen = 1), so one invoice can never sit in two open runs; paying or cancelling
--                       the run releases it, and a paid line names the payment voucher that settled it.
--   VendorBankAccounts: one bank account per supplier (beneficiary, IBAN, bank), for the bank transfer file.
-- RUN ON ONE CONNECTION with sqlcmd -I -b (QUOTED_IDENTIFIER ON for the filtered indexes; XACT_ABORT rolls
-- everything back on any failure). Ends with a read-back that THROWS 51763 if any object is missing or untrusted.
-- CreatedBy/ApprovedBy/PaidBy/CancelledBy/UpdatedBy carry no FK to Employees on purpose: the record outlives a
-- removed employee.
SET XACT_ABORT ON;
-- foreign keys take a schema-stability lock on BankAccounts, Currencies, Vendors, PurchaseInvoices and Payments: give
-- up after 60 seconds (error 1222, rolled back whole by XACT_ABORT) instead of queueing behind a blocker
SET LOCK_TIMEOUT 60000;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.BankAccounts','U') IS NULL OR OBJECT_ID('dbo.Currencies','U') IS NULL OR OBJECT_ID('dbo.Vendors','U') IS NULL
   OR OBJECT_ID('dbo.PurchaseInvoices','U') IS NULL OR OBJECT_ID('dbo.Payments','U') IS NULL
 THROW 51762,'The accounting schema (BankAccounts, Currencies, Vendors, PurchaseInvoices, Payments) must exist first.',1;

IF OBJECT_ID('dbo.PaymentRuns','U') IS NULL
CREATE TABLE dbo.PaymentRuns (
  [ID]            int IDENTITY(1,1) NOT NULL CONSTRAINT PK_PaymentRuns PRIMARY KEY,
  [CompanyID]     int NOT NULL,
  [RunNo]         nvarchar(30) NULL,
  [BankAccountId] int NOT NULL CONSTRAINT FK_PaymentRuns_Bank REFERENCES dbo.BankAccounts([ID]),
  [CurrencyId]    int NULL CONSTRAINT FK_PaymentRuns_Currency REFERENCES dbo.Currencies([ID]),
  [PayDate]       date NOT NULL,
  [DueBy]         date NOT NULL,
  [Status]        nvarchar(20) NOT NULL CONSTRAINT DF_PaymentRuns_Status DEFAULT (N'Draft'),
  [Total]         decimal(19,4) NOT NULL CONSTRAINT CK_PaymentRuns_Total CHECK ([Total] > 0),
  [Notes]         nvarchar(400) NULL,
  [CreatedBy]     int NOT NULL,
  [CreatedAt]     datetime2 NOT NULL CONSTRAINT DF_PaymentRuns_CreatedAt DEFAULT (SYSUTCDATETIME()),
  [ApprovedBy]    int NULL,
  [ApprovedAt]    datetime2 NULL,
  [PaidBy]        int NULL,
  [PaidAt]        datetime2 NULL,
  [CancelledBy]   int NULL,
  [CancelledAt]   datetime2 NULL,
  [CancelReason]  nvarchar(400) NULL,
  [FileExportedAt] datetime2 NULL,
  CONSTRAINT CK_PaymentRuns_Status CHECK ([Status] IN (N'Draft',N'Approved',N'Paid',N'Cancelled')),
  -- a status carries its proof
  CONSTRAINT CK_PaymentRuns_Approved CHECK (([Status] IN (N'Approved',N'Paid') AND [ApprovedBy] IS NOT NULL AND [ApprovedAt] IS NOT NULL)
                                         OR ([Status] = N'Draft' AND [ApprovedBy] IS NULL AND [ApprovedAt] IS NULL)
                                         OR [Status] = N'Cancelled'),
  CONSTRAINT CK_PaymentRuns_Paid CHECK (([Status] = N'Paid' AND [PaidBy] IS NOT NULL AND [PaidAt] IS NOT NULL)
                                     OR ([Status] <> N'Paid' AND [PaidBy] IS NULL AND [PaidAt] IS NULL)),
  CONSTRAINT CK_PaymentRuns_Cancelled CHECK (([Status] = N'Cancelled' AND [CancelledBy] IS NOT NULL AND [CancelledAt] IS NOT NULL AND [CancelReason] IS NOT NULL)
                                          OR ([Status] <> N'Cancelled' AND [CancelledBy] IS NULL AND [CancelledAt] IS NULL AND [CancelReason] IS NULL)),
  -- segregation of duties: the person who made the run never approves it
  CONSTRAINT CK_PaymentRuns_Maker CHECK ([ApprovedBy] IS NULL OR [ApprovedBy] <> [CreatedBy])
);
-- Each index is created through EXEC and only when its columns exist: a pre-existing table of another shape must reach
-- the read-back below and be refused there by name (THROW 51763), not stop the whole batch at compile time.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_PaymentRuns_No' AND object_id = OBJECT_ID('dbo.PaymentRuns'))
   AND COL_LENGTH(N'dbo.PaymentRuns',N'CompanyID') IS NOT NULL AND COL_LENGTH(N'dbo.PaymentRuns',N'RunNo') IS NOT NULL
 EXEC(N'CREATE UNIQUE INDEX UX_PaymentRuns_No ON dbo.PaymentRuns ([CompanyID],[RunNo]) WHERE [RunNo] IS NOT NULL;');
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_PaymentRuns_Status' AND object_id = OBJECT_ID('dbo.PaymentRuns'))
   AND COL_LENGTH(N'dbo.PaymentRuns',N'CompanyID') IS NOT NULL AND COL_LENGTH(N'dbo.PaymentRuns',N'Status') IS NOT NULL AND COL_LENGTH(N'dbo.PaymentRuns',N'PayDate') IS NOT NULL
 EXEC(N'CREATE INDEX IX_PaymentRuns_Status ON dbo.PaymentRuns ([CompanyID],[Status],[PayDate]);');

IF OBJECT_ID('dbo.PaymentRunLines','U') IS NULL
CREATE TABLE dbo.PaymentRunLines (
  [ID]                int IDENTITY(1,1) NOT NULL CONSTRAINT PK_PaymentRunLines PRIMARY KEY,
  [CompanyID]         int NOT NULL,
  [PaymentRunId]      int NOT NULL CONSTRAINT FK_PaymentRunLines_Run REFERENCES dbo.PaymentRuns([ID]),
  [VendorId]          int NOT NULL CONSTRAINT FK_PaymentRunLines_Vendor REFERENCES dbo.Vendors([ID]),
  [PurchaseInvoiceId] int NOT NULL CONSTRAINT FK_PaymentRunLines_Invoice REFERENCES dbo.PurchaseInvoices([ID]),
  [Amount]            decimal(19,4) NOT NULL CONSTRAINT CK_PaymentRunLines_Amount CHECK ([Amount] > 0),
  [IsOpen]            bit NOT NULL CONSTRAINT DF_PaymentRunLines_Open DEFAULT (1),
  [PaymentId]         int NULL CONSTRAINT FK_PaymentRunLines_Payment REFERENCES dbo.Payments([ID]),
  -- an open line is not paid yet
  CONSTRAINT CK_PaymentRunLines_Open CHECK ([IsOpen] = 0 OR [PaymentId] IS NULL)
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_PaymentRunLines_Invoice' AND object_id = OBJECT_ID('dbo.PaymentRunLines'))
   AND COL_LENGTH(N'dbo.PaymentRunLines',N'PaymentRunId') IS NOT NULL AND COL_LENGTH(N'dbo.PaymentRunLines',N'PurchaseInvoiceId') IS NOT NULL
 EXEC(N'CREATE UNIQUE INDEX UX_PaymentRunLines_Invoice ON dbo.PaymentRunLines ([PaymentRunId],[PurchaseInvoiceId]);');
-- one invoice in at most one open run
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_PaymentRunLines_OpenInvoice' AND object_id = OBJECT_ID('dbo.PaymentRunLines'))
   AND COL_LENGTH(N'dbo.PaymentRunLines',N'PurchaseInvoiceId') IS NOT NULL AND COL_LENGTH(N'dbo.PaymentRunLines',N'IsOpen') IS NOT NULL
 EXEC(N'CREATE UNIQUE INDEX UX_PaymentRunLines_OpenInvoice ON dbo.PaymentRunLines ([PurchaseInvoiceId]) WHERE [IsOpen] = 1;');

IF OBJECT_ID('dbo.VendorBankAccounts','U') IS NULL
CREATE TABLE dbo.VendorBankAccounts (
  [ID]              int IDENTITY(1,1) NOT NULL CONSTRAINT PK_VendorBankAccounts PRIMARY KEY,
  [CompanyID]       int NOT NULL,
  [VendorId]        int NOT NULL CONSTRAINT FK_VendorBankAccounts_Vendor REFERENCES dbo.Vendors([ID]),
  [BeneficiaryName] nvarchar(200) NOT NULL,
  [Iban]            nvarchar(34) NOT NULL CONSTRAINT CK_VendorBankAccounts_Iban CHECK (LEN([Iban]) BETWEEN 15 AND 34),
  [BankName]        nvarchar(120) NULL,
  [SwiftCode]       nvarchar(11) NULL,
  [UpdatedBy]       int NULL,
  [UpdatedAt]       datetime2 NOT NULL CONSTRAINT DF_VendorBankAccounts_UpdatedAt DEFAULT (SYSUTCDATETIME())
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_VendorBankAccounts_Vendor' AND object_id = OBJECT_ID('dbo.VendorBankAccounts'))
   AND COL_LENGTH(N'dbo.VendorBankAccounts',N'CompanyID') IS NOT NULL AND COL_LENGTH(N'dbo.VendorBankAccounts',N'VendorId') IS NOT NULL
 EXEC(N'CREATE UNIQUE INDEX UX_VendorBankAccounts_Vendor ON dbo.VendorBankAccounts ([CompanyID],[VendorId]);');

-- READ-BACK: an IF OBJECT_ID ... IS NULL skip on a table of another shape would otherwise end "successfully" on the
-- wrong schema. Every column, constraint and index this slice relies on must exist, be trusted and be enabled.
DECLARE @miss TABLE (n nvarchar(300) NOT NULL);
INSERT @miss (n) SELECT c.t + N'.' + c.c
FROM (VALUES (N'PaymentRuns',N'ID'),(N'PaymentRuns',N'CompanyID'),(N'PaymentRuns',N'RunNo'),(N'PaymentRuns',N'BankAccountId'),(N'PaymentRuns',N'CurrencyId'),
             (N'PaymentRuns',N'PayDate'),(N'PaymentRuns',N'DueBy'),(N'PaymentRuns',N'Status'),(N'PaymentRuns',N'Total'),(N'PaymentRuns',N'Notes'),
             (N'PaymentRuns',N'CreatedBy'),(N'PaymentRuns',N'CreatedAt'),(N'PaymentRuns',N'ApprovedBy'),(N'PaymentRuns',N'ApprovedAt'),(N'PaymentRuns',N'PaidBy'),
             (N'PaymentRuns',N'PaidAt'),(N'PaymentRuns',N'CancelledBy'),(N'PaymentRuns',N'CancelledAt'),(N'PaymentRuns',N'CancelReason'),(N'PaymentRuns',N'FileExportedAt'),
             (N'PaymentRunLines',N'ID'),(N'PaymentRunLines',N'CompanyID'),(N'PaymentRunLines',N'PaymentRunId'),(N'PaymentRunLines',N'VendorId'),
             (N'PaymentRunLines',N'PurchaseInvoiceId'),(N'PaymentRunLines',N'Amount'),(N'PaymentRunLines',N'IsOpen'),(N'PaymentRunLines',N'PaymentId'),
             (N'VendorBankAccounts',N'ID'),(N'VendorBankAccounts',N'CompanyID'),(N'VendorBankAccounts',N'VendorId'),(N'VendorBankAccounts',N'BeneficiaryName'),
             (N'VendorBankAccounts',N'Iban'),(N'VendorBankAccounts',N'BankName'),(N'VendorBankAccounts',N'SwiftCode'),(N'VendorBankAccounts',N'UpdatedBy'),
             (N'VendorBankAccounts',N'UpdatedAt')) c(t, c)
WHERE COL_LENGTH(N'dbo.' + c.t, c.c) IS NULL;
-- each FK pinned to its own column and its target column through sys.foreign_key_columns, not by name alone
INSERT @miss (n) SELECT k.n
FROM (VALUES (N'FK_PaymentRuns_Bank',N'dbo.PaymentRuns',N'BankAccountId',N'dbo.BankAccounts'),
             (N'FK_PaymentRuns_Currency',N'dbo.PaymentRuns',N'CurrencyId',N'dbo.Currencies'),
             (N'FK_PaymentRunLines_Run',N'dbo.PaymentRunLines',N'PaymentRunId',N'dbo.PaymentRuns'),
             (N'FK_PaymentRunLines_Vendor',N'dbo.PaymentRunLines',N'VendorId',N'dbo.Vendors'),
             (N'FK_PaymentRunLines_Invoice',N'dbo.PaymentRunLines',N'PurchaseInvoiceId',N'dbo.PurchaseInvoices'),
             (N'FK_PaymentRunLines_Payment',N'dbo.PaymentRunLines',N'PaymentId',N'dbo.Payments'),
             (N'FK_VendorBankAccounts_Vendor',N'dbo.VendorBankAccounts',N'VendorId',N'dbo.Vendors')) k(n, t, c, r)
WHERE NOT EXISTS (SELECT 1 FROM sys.foreign_keys f
                  JOIN sys.foreign_key_columns fc ON fc.constraint_object_id = f.object_id
                  WHERE f.name = k.n AND f.is_not_trusted = 0 AND f.is_disabled = 0
                    AND f.parent_object_id = OBJECT_ID(k.t) AND f.referenced_object_id = OBJECT_ID(k.r)
                    AND fc.parent_object_id = OBJECT_ID(k.t) AND fc.parent_column_id = COLUMNPROPERTY(OBJECT_ID(k.t), k.c, 'ColumnId')
                    AND fc.referenced_column_id = COLUMNPROPERTY(OBJECT_ID(k.r), N'ID', 'ColumnId')
                    AND (SELECT COUNT(*) FROM sys.foreign_key_columns z WHERE z.constraint_object_id = f.object_id) = 1);
INSERT @miss (n) SELECT k.n
FROM (VALUES (N'dbo.PaymentRuns',N'CK_PaymentRuns_Total'),(N'dbo.PaymentRuns',N'CK_PaymentRuns_Status'),(N'dbo.PaymentRuns',N'CK_PaymentRuns_Approved'),
             (N'dbo.PaymentRuns',N'CK_PaymentRuns_Paid'),(N'dbo.PaymentRuns',N'CK_PaymentRuns_Cancelled'),(N'dbo.PaymentRuns',N'CK_PaymentRuns_Maker'),
             (N'dbo.PaymentRunLines',N'CK_PaymentRunLines_Amount'),(N'dbo.PaymentRunLines',N'CK_PaymentRunLines_Open'),
             (N'dbo.VendorBankAccounts',N'CK_VendorBankAccounts_Iban')) k(t, n)
WHERE NOT EXISTS (SELECT 1 FROM sys.check_constraints x WHERE x.name = k.n AND x.is_not_trusted = 0 AND x.is_disabled = 0 AND x.parent_object_id = OBJECT_ID(k.t));
INSERT @miss (n) SELECT k.n
FROM (VALUES (N'dbo.PaymentRuns',N'PK_PaymentRuns',1,0),(N'dbo.PaymentRuns',N'UX_PaymentRuns_No',1,1),(N'dbo.PaymentRuns',N'IX_PaymentRuns_Status',0,0),
             (N'dbo.PaymentRunLines',N'PK_PaymentRunLines',1,0),(N'dbo.PaymentRunLines',N'UX_PaymentRunLines_Invoice',1,0),
             (N'dbo.PaymentRunLines',N'UX_PaymentRunLines_OpenInvoice',1,1),
             (N'dbo.VendorBankAccounts',N'PK_VendorBankAccounts',1,0),(N'dbo.VendorBankAccounts',N'UX_VendorBankAccounts_Vendor',1,0)) k(t, n, u, f)
WHERE NOT EXISTS (SELECT 1 FROM sys.indexes i WHERE i.object_id = OBJECT_ID(k.t) AND i.name = k.n AND i.is_unique = k.u AND i.has_filter = k.f AND i.is_disabled = 0);
INSERT @miss (n) SELECT k.n
FROM (VALUES (N'dbo.PaymentRuns',N'DF_PaymentRuns_Status'),(N'dbo.PaymentRuns',N'DF_PaymentRuns_CreatedAt'),(N'dbo.PaymentRunLines',N'DF_PaymentRunLines_Open'),
             (N'dbo.VendorBankAccounts',N'DF_VendorBankAccounts_UpdatedAt')) k(t, n)
WHERE NOT EXISTS (SELECT 1 FROM sys.default_constraints d WHERE d.name = k.n AND d.parent_object_id = OBJECT_ID(k.t));
-- the assertion is the COUNT; the list is only the message (built with FOR XML, not by aggregate concatenation)
IF (SELECT COUNT(*) FROM @miss) > 0
BEGIN
  DECLARE @msg nvarchar(2048) = LEFT(N'Payment run slice read-back failed; missing, untrusted or disabled: '
    + (SELECT n + N' ' FROM @miss FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 2048);
  THROW 51763, @msg, 1;
END

COMMIT TRANSACTION;
SELECT t.name AS [Table], (SELECT COUNT(*) FROM sys.partitions p WHERE p.object_id = t.object_id AND p.index_id IN (0,1) AND p.rows > 0) AS NonEmptyPartitions
FROM sys.tables t WHERE t.name IN (N'PaymentRuns',N'PaymentRunLines',N'VendorBankAccounts') ORDER BY t.name;
