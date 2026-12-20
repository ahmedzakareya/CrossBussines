-- External consultants (owner request 2026-12-20: "a doctor in Germany reads the patient's readings from Kuwait").
-- A doctor outside the hospital - another country, another institution - reads named patients' records for a limited
-- time, after the patient's (or guardian's) consent is recorded, and writes an opinion the treating doctor accepts or
-- declines. Nothing is copied abroad: the consultant reads through the portal. Whole hospital (wards, clinics, dental).
--   dbo.HospitalConsultants      one external doctor of a hospital (company); UserId = their portal sign-in
--   dbo.HospitalConsultGrants    one patient opened to one consultant: question, window, consent, revocation, fee snapshot
--   dbo.HospitalConsultOpinions  what the consultant wrote back, and the treating doctor's decision
--   dbo.HospitalConsultSettings  per company: is a consultation paid, the default fee, the longest window (days)
--   dbo.HospitalConsultReads     every time the consultant opened the record (when, from which address): the patient's trail
-- Additive and idempotent: a re-run adds nothing that exists. No data is written.
-- RUN with sqlcmd -I -b on ONE connection (XACT_ABORT). A read-back THROWs 52621 on any difference.
-- DEPLOY ORDER: this slice BEFORE the code that maps these tables.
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

IF OBJECT_ID(N'dbo.HospitalConsultants', N'U') IS NULL
    CREATE TABLE dbo.HospitalConsultants (
        ID                  int IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalConsultants PRIMARY KEY,
        CompanyId           int            NOT NULL CONSTRAINT CK_HospitalConsultants_Company CHECK (CompanyId > 0),
        UserId              nvarchar(450)  NULL,
        Name                nvarchar(200)  NOT NULL,
        NameEn              nvarchar(200)  NULL,
        Specialty           nvarchar(200)  NULL,
        Institution         nvarchar(200)  NULL,
        Country             nvarchar(100)  NULL,
        LicenseNo           nvarchar(100)  NULL,
        Email               nvarchar(200)  NULL,
        Phone               nvarchar(40)   NULL,
        Fee                 decimal(18,3)  NULL CONSTRAINT CK_HospitalConsultants_Fee CHECK (Fee IS NULL OR Fee >= 0),
        IsActive            bit            NOT NULL CONSTRAINT DF_HospitalConsultants_Active DEFAULT 1,
        CreatedAt           datetime2      NOT NULL,
        CreatedByEmployeeId int            NULL CONSTRAINT FK_HospitalConsultants_CreatedBy REFERENCES dbo.Employee(ID)
    );
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_HospitalConsultants_User' AND object_id = OBJECT_ID(N'dbo.HospitalConsultants'))
    CREATE UNIQUE INDEX UX_HospitalConsultants_User ON dbo.HospitalConsultants (UserId) WHERE UserId IS NOT NULL;

IF OBJECT_ID(N'dbo.HospitalConsultGrants', N'U') IS NULL
    CREATE TABLE dbo.HospitalConsultGrants (
        ID                       int IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalConsultGrants PRIMARY KEY,
        CompanyId                int            NOT NULL CONSTRAINT CK_HospitalConsultGrants_Company CHECK (CompanyId > 0),
        ConsultantId             int            NOT NULL CONSTRAINT FK_HospitalConsultGrants_Consultant REFERENCES dbo.HospitalConsultants(ID),
        PatientId                int            NOT NULL CONSTRAINT FK_HospitalConsultGrants_Patient REFERENCES dbo.HospitalPatients(ID),
        Question                 nvarchar(1000) NOT NULL,
        ValidFrom                datetime2      NOT NULL,
        ValidTo                  datetime2      NOT NULL,
        ConsentBy                nvarchar(200)  NOT NULL,
        ConsentRelation          nvarchar(50)   NOT NULL,
        ConsentAt                datetime2      NOT NULL,
        ConsentRecordedByEmployeeId int         NOT NULL CONSTRAINT FK_HospitalConsultGrants_ConsentBy REFERENCES dbo.Employee(ID),
        RequestedByEmployeeId    int            NOT NULL CONSTRAINT FK_HospitalConsultGrants_RequestedBy REFERENCES dbo.Employee(ID),
        Fee                      decimal(18,3)  NULL CONSTRAINT CK_HospitalConsultGrants_Fee CHECK (Fee IS NULL OR Fee >= 0),
        RevokedAt                datetime2      NULL,
        RevokedByEmployeeId      int            NULL CONSTRAINT FK_HospitalConsultGrants_RevokedBy REFERENCES dbo.Employee(ID),
        RevokeReason             nvarchar(400)  NULL,
        CreatedAt                datetime2      NOT NULL,
        CONSTRAINT CK_HospitalConsultGrants_Window CHECK (ValidTo > ValidFrom),
        CONSTRAINT CK_HospitalConsultGrants_Revoke CHECK ((RevokedAt IS NULL AND RevokedByEmployeeId IS NULL) OR (RevokedAt IS NOT NULL AND RevokedByEmployeeId IS NOT NULL))
    );
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_HospitalConsultGrants_Consultant' AND object_id = OBJECT_ID(N'dbo.HospitalConsultGrants'))
    CREATE INDEX IX_HospitalConsultGrants_Consultant ON dbo.HospitalConsultGrants (CompanyId, ConsultantId, ValidTo);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_HospitalConsultGrants_Patient' AND object_id = OBJECT_ID(N'dbo.HospitalConsultGrants'))
    CREATE INDEX IX_HospitalConsultGrants_Patient ON dbo.HospitalConsultGrants (CompanyId, PatientId);

IF OBJECT_ID(N'dbo.HospitalConsultOpinions', N'U') IS NULL
    CREATE TABLE dbo.HospitalConsultOpinions (
        ID                  int IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalConsultOpinions PRIMARY KEY,
        CompanyId           int            NOT NULL CONSTRAINT CK_HospitalConsultOpinions_Company CHECK (CompanyId > 0),
        GrantId             int            NOT NULL CONSTRAINT FK_HospitalConsultOpinions_Grant REFERENCES dbo.HospitalConsultGrants(ID),
        Body                nvarchar(4000) NOT NULL,
        CreatedAt           datetime2      NOT NULL,
        Status              nvarchar(20)   NOT NULL CONSTRAINT DF_HospitalConsultOpinions_Status DEFAULT N'Pending'
                            CONSTRAINT CK_HospitalConsultOpinions_Status CHECK (Status IN (N'Pending', N'Accepted', N'Declined')),
        DecidedByEmployeeId int            NULL CONSTRAINT FK_HospitalConsultOpinions_DecidedBy REFERENCES dbo.Employee(ID),
        DecidedAt           datetime2      NULL,
        DecisionNote        nvarchar(400)  NULL,
        CONSTRAINT CK_HospitalConsultOpinions_Decision CHECK ((Status = N'Pending' AND DecidedAt IS NULL) OR (Status <> N'Pending' AND DecidedAt IS NOT NULL AND DecidedByEmployeeId IS NOT NULL))
    );
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_HospitalConsultOpinions_Grant' AND object_id = OBJECT_ID(N'dbo.HospitalConsultOpinions'))
    CREATE INDEX IX_HospitalConsultOpinions_Grant ON dbo.HospitalConsultOpinions (CompanyId, GrantId, Status);

IF OBJECT_ID(N'dbo.HospitalConsultReads', N'U') IS NULL
    CREATE TABLE dbo.HospitalConsultReads (
        ID          bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalConsultReads PRIMARY KEY,
        CompanyId   int           NOT NULL CONSTRAINT CK_HospitalConsultReads_Company CHECK (CompanyId > 0),
        GrantId     int           NOT NULL CONSTRAINT FK_HospitalConsultReads_Grant REFERENCES dbo.HospitalConsultGrants(ID),
        At          datetime2     NOT NULL,
        Ip          nvarchar(45)  NULL
    );
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_HospitalConsultReads_Grant' AND object_id = OBJECT_ID(N'dbo.HospitalConsultReads'))
    CREATE INDEX IX_HospitalConsultReads_Grant ON dbo.HospitalConsultReads (CompanyId, GrantId, At);

IF OBJECT_ID(N'dbo.HospitalConsultSettings', N'U') IS NULL
    CREATE TABLE dbo.HospitalConsultSettings (
        ID             int IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalConsultSettings PRIMARY KEY,
        CompanyId      int            NOT NULL CONSTRAINT CK_HospitalConsultSettings_Company CHECK (CompanyId > 0),
        Paid           bit            NOT NULL CONSTRAINT DF_HospitalConsultSettings_Paid DEFAULT 0,
        DefaultFee     decimal(18,3)  NOT NULL CONSTRAINT DF_HospitalConsultSettings_Fee DEFAULT 0 CONSTRAINT CK_HospitalConsultSettings_Fee CHECK (DefaultFee >= 0),
        MaxDays        int            NOT NULL CONSTRAINT DF_HospitalConsultSettings_MaxDays DEFAULT 14 CONSTRAINT CK_HospitalConsultSettings_MaxDays CHECK (MaxDays BETWEEN 1 AND 90),
        UpdatedAt      datetime2      NULL,
        UpdatedByEmployeeId int       NULL CONSTRAINT FK_HospitalConsultSettings_UpdatedBy REFERENCES dbo.Employee(ID),
        CONSTRAINT UX_HospitalConsultSettings_Company UNIQUE (CompanyId)
    );
GO

IF OBJECT_ID(N'dbo.HospitalConsultants', N'U') IS NULL OR OBJECT_ID(N'dbo.HospitalConsultGrants', N'U') IS NULL
 OR OBJECT_ID(N'dbo.HospitalConsultOpinions', N'U') IS NULL OR OBJECT_ID(N'dbo.HospitalConsultSettings', N'U') IS NULL
 OR (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.HospitalConsultants')) <> 15
 OR (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.HospitalConsultGrants')) <> 17
 OR (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.HospitalConsultOpinions')) <> 9
 OR (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.HospitalConsultSettings')) <> 7
 OR OBJECT_ID(N'dbo.HospitalConsultReads', N'U') IS NULL OR (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.HospitalConsultReads')) <> 5
 OR (SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id IN (OBJECT_ID(N'dbo.HospitalConsultants'), OBJECT_ID(N'dbo.HospitalConsultGrants'),
       OBJECT_ID(N'dbo.HospitalConsultOpinions'), OBJECT_ID(N'dbo.HospitalConsultSettings'), OBJECT_ID(N'dbo.HospitalConsultReads')) AND is_disabled = 0 AND is_not_trusted = 0) <> 10
 OR (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id IN (OBJECT_ID(N'dbo.HospitalConsultants'), OBJECT_ID(N'dbo.HospitalConsultGrants'),
       OBJECT_ID(N'dbo.HospitalConsultOpinions'), OBJECT_ID(N'dbo.HospitalConsultSettings'), OBJECT_ID(N'dbo.HospitalConsultReads')) AND is_disabled = 0 AND is_not_trusted = 0) <> 13
 OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_HospitalConsultants_User' AND is_unique = 1 AND has_filter = 1)
 THROW 52621,'The external-consult tables do not match this slice (a table, a column, a key, a check or an index). Stop and look.',1;

COMMIT TRANSACTION;
PRINT N'hospital_external_consult: OK';
