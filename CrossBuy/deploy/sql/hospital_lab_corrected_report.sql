-- ==========================================================================================
-- Hospital SQL-195 - the corrected lab report (sg111). A verified result was locked for good: a value entered in the
-- wrong unit stayed on the record, the patient file and the portal, and the only way to say so was a comment that
-- contradicted it. A lab verifier now corrects a verified value with a written reason; the old value, its flag and
-- who verified it stay beside the new one, the record and the portal show it as corrected, and the ordering doctor
-- is told again. The doctor's acknowledgement of an alert also takes a note of what was done.
--
--   HospitalLabCorrections      NEW - one row per value corrected: the analyte as it was named, the old value and flag,
--                                 the new value and flag, the reason, who had verified the old value and when, and who
--                                 corrected it and when. Rows are only added.
--   HospitalLabOrders           + CorrectedAt datetime2 NULL, CorrectedByEmployeeId int NULL - the last correction.
--   HospitalLabCriticalAlerts   + AckNote nvarchar(400) NULL - the doctor's note on acknowledging (optional);
--                                 CK_HospitalLabCriticalAlerts_Reason gains 'Corrected' (the alert a correction sends).
--
-- No data written. Idempotent.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalLabOrders','U') IS NULL OR OBJECT_ID('dbo.HospitalLabCriticalAlerts','U') IS NULL
    THROW 54000, 'Run the laboratory slice first (hospital_h8_lab.sql).', 1;

IF OBJECT_ID('dbo.HospitalLabCorrections','U') IS NULL
BEGIN
    CREATE TABLE dbo.HospitalLabCorrections (
        ID                      int IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalLabCorrections PRIMARY KEY,
        CompanyId               int            NOT NULL,
        LabOrderId              int            NOT NULL CONSTRAINT FK_HospitalLabCorrections_Order REFERENCES dbo.HospitalLabOrders(ID),
        AnalyteId               int            NOT NULL,
        Name                    nvarchar(150)  NOT NULL,
        NameEn                  nvarchar(150)  NOT NULL,
        Unit                    nvarchar(30)   NULL,
        Decimals                int            NOT NULL,
        OldValue                decimal(18,4)  NULL,
        OldTextValue            nvarchar(200)  NULL,
        OldFlag                 nvarchar(2)    NOT NULL,
        NewValue                decimal(18,4)  NULL,
        NewTextValue            nvarchar(200)  NULL,
        NewFlag                 nvarchar(2)    NOT NULL,
        Reason                  nvarchar(400)  NOT NULL,
        OldVerifiedAt           datetime2      NULL,
        OldVerifiedByEmployeeId int            NULL,
        CorrectedAt             datetime2      NOT NULL,
        CorrectedByEmployeeId   int            NULL,
        CONSTRAINT CK_HospitalLabCorrections_OldFlag CHECK (OldFlag IN ('N','L','H','LL','HH')),
        CONSTRAINT CK_HospitalLabCorrections_NewFlag CHECK (NewFlag IN ('N','L','H','LL','HH')),
        CONSTRAINT CK_HospitalLabCorrections_Reason CHECK (LEN(LTRIM(Reason)) > 0)
    );
    CREATE INDEX IX_HospitalLabCorrections_Order ON dbo.HospitalLabCorrections (CompanyId, LabOrderId);
END

IF COL_LENGTH('dbo.HospitalLabOrders', 'CorrectedAt') IS NULL
    ALTER TABLE dbo.HospitalLabOrders ADD CorrectedAt datetime2 NULL;
IF COL_LENGTH('dbo.HospitalLabOrders', 'CorrectedByEmployeeId') IS NULL
    ALTER TABLE dbo.HospitalLabOrders ADD CorrectedByEmployeeId int NULL;
IF COL_LENGTH('dbo.HospitalLabCriticalAlerts', 'AckNote') IS NULL
    ALTER TABLE dbo.HospitalLabCriticalAlerts ADD AckNote nvarchar(400) NULL;

-- the alert a correction sends: the reason list gains 'Corrected' (nvarchar(12) holds it); every existing row still passes
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalLabCriticalAlerts')
               AND name = 'CK_HospitalLabCriticalAlerts_Reason' AND definition LIKE '%Corrected%')
BEGIN
    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalLabCriticalAlerts') AND name = 'CK_HospitalLabCriticalAlerts_Reason')
        ALTER TABLE dbo.HospitalLabCriticalAlerts DROP CONSTRAINT CK_HospitalLabCriticalAlerts_Reason;
    ALTER TABLE dbo.HospitalLabCriticalAlerts WITH CHECK ADD CONSTRAINT CK_HospitalLabCriticalAlerts_Reason
        CHECK (Reason IN ('Ordering','Chosen','Escalation','Corrected'));
END

-- read back: the table, the three columns as written, and the checks trusted
IF NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID('dbo.HospitalLabCorrections') AND c.name = 'Reason' AND t.name = 'nvarchar' AND c.max_length = 800 AND c.is_nullable = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID('dbo.HospitalLabCorrections') AND name = 'FK_HospitalLabCorrections_Order' AND is_not_trusted = 0)
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalLabCorrections') AND is_not_trusted = 0) <> 3
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
                  WHERE c.object_id = OBJECT_ID('dbo.HospitalLabOrders') AND c.name = 'CorrectedAt' AND t.name = 'datetime2' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
                  WHERE c.object_id = OBJECT_ID('dbo.HospitalLabOrders') AND c.name = 'CorrectedByEmployeeId' AND t.name = 'int' AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
                  WHERE c.object_id = OBJECT_ID('dbo.HospitalLabCriticalAlerts') AND c.name = 'AckNote' AND t.name = 'nvarchar' AND c.max_length = 800 AND c.is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.HospitalLabCriticalAlerts')
                  AND name = 'CK_HospitalLabCriticalAlerts_Reason' AND definition LIKE '%Corrected%' AND is_not_trusted = 0)
    THROW 54001, 'hospital_lab_corrected_report.sql did not read back as written.', 1;

COMMIT TRANSACTION;
GO
