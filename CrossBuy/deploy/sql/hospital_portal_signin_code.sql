-- ==========================================================================================
-- Hospital SQL-127 - two-step sign-in for the patient portal (assessment report, Phase B). Where the company turns it
-- on, the right password no longer signs the patient in: a 6-digit code goes to the account's email, and the patient
-- types it within 10 minutes. Five wrong codes end the attempt. Only hashes of the code and of the browser's ticket
-- are kept.
--
--   HospitalPortalSignInCodes  one pending two-step sign-in
--   HospitalPortalSettings     + SignInCode (off by default: every company signs in as before)
--
-- A new table and one column. No data written. Idempotent.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalPortalSettings','U') IS NULL OR OBJECT_ID('dbo.HospitalPortalAccounts','U') IS NULL
    THROW 52720, 'Run the portal slices first (hospital_h23_portal_rules.sql, hospital_h24_portal_accounts.sql).', 1;

IF OBJECT_ID('dbo.HospitalPortalSignInCodes','U') IS NULL
BEGIN
    CREATE TABLE dbo.HospitalPortalSignInCodes (
        ID          int IDENTITY(1,1) NOT NULL,
        CompanyId   int            NOT NULL,
        AccountId   int            NOT NULL,
        TicketHash  varchar(64)    NOT NULL,
        CodeHash    varchar(64)    NOT NULL,
        CreatedAt   datetime2      NOT NULL,
        ExpiresAt   datetime2      NOT NULL,
        Tries       int            NOT NULL,
        UsedAt      datetime2      NULL,
        CONSTRAINT PK_HospitalPortalSignInCodes PRIMARY KEY (ID),
        CONSTRAINT FK_HospitalPortalSignInCodes_Account FOREIGN KEY (AccountId) REFERENCES dbo.HospitalPortalAccounts(ID),
        CONSTRAINT CK_HospitalPortalSignInCodes_Tries CHECK (Tries >= 0)
    );
    CREATE UNIQUE INDEX IX_HospitalPortalSignInCodes_TicketHash ON dbo.HospitalPortalSignInCodes (TicketHash);
    CREATE INDEX IX_HospitalPortalSignInCodes_AccountId ON dbo.HospitalPortalSignInCodes (AccountId);
END

IF COL_LENGTH('dbo.HospitalPortalSettings', 'SignInCode') IS NULL
    ALTER TABLE dbo.HospitalPortalSettings ADD SignInCode bit NOT NULL CONSTRAINT DF_HospitalPortalSettings_SignInCode DEFAULT 0;

-- read back: the table with its unique ticket index and its check, and the column as written
IF OBJECT_ID('dbo.HospitalPortalSignInCodes','U') IS NULL
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.HospitalPortalSignInCodes') AND name = 'IX_HospitalPortalSignInCodes_TicketHash' AND is_unique = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalPortalSignInCodes') AND name = 'CK_HospitalPortalSignInCodes_Tries' AND is_not_trusted = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id WHERE c.object_id = OBJECT_ID('dbo.HospitalPortalSignInCodes')
          AND c.name = 'TicketHash' AND t.name = 'varchar' AND c.max_length = 64)
   OR NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HospitalPortalSettings') AND name = 'SignInCode' AND is_nullable = 0)
    THROW 52721, 'hospital_portal_signin_code.sql did not read back as written.', 1;

COMMIT TRANSACTION;
