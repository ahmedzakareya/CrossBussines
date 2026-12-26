-- ==========================================================================================
-- Hospital SQL-191 - the sign-in code from an authenticator app (sg109; the second review, item 6). Where the company
-- asks for the sign-in code (SQL-127), it chooses how the code reaches the account: by email, as before, or from an
-- authenticator app for an account that has set one up (the others keep the email, so no one is locked out).
--
--   HospitalPortalSettings   + SignInCodeBy varchar(5) NOT NULL DEFAULT 'email', CHECK IN ('email','app')
--
-- The app's key and the "set up" flag are ASP.NET Identity's own (AspNetUserTokens, AspNetUsers.TwoFactorEnabled):
-- no table here. One column, no data written (every company reads 'email', as before). Idempotent.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalPortalSettings','U') IS NULL OR COL_LENGTH('dbo.HospitalPortalSettings', 'SignInCode') IS NULL
   OR OBJECT_ID('dbo.AspNetUserTokens','U') IS NULL
    THROW 53890, 'Run the portal slices first (hospital_h23_portal_rules.sql, hospital_portal_signin_code.sql).', 1;

IF COL_LENGTH('dbo.HospitalPortalSettings', 'SignInCodeBy') IS NULL
    ALTER TABLE dbo.HospitalPortalSettings ADD SignInCodeBy varchar(5) NOT NULL
        CONSTRAINT DF_HospitalPortalSettings_SignInCodeBy DEFAULT 'email'
        CONSTRAINT CK_HospitalPortalSettings_SignInCodeBy CHECK (SignInCodeBy IN ('email', 'app'));

-- read back: the column as written and its check, trusted
IF NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalPortalSettings') AND c.name = 'SignInCodeBy' AND t.name = 'varchar' AND c.max_length = 5 AND c.is_nullable = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalPortalSettings')
                  AND name = 'CK_HospitalPortalSettings_SignInCodeBy' AND is_not_trusted = 0)
    THROW 53891, 'hospital_portal_authenticator.sql did not read back as written.', 1;

COMMIT TRANSACTION;
GO
