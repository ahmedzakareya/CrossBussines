-- Approval steps decided on someone's behalf (GAPS section 20 PHASE 0 item 0.1).
-- Until now a delegation only replaced the approver when a chain was built: requests already waiting stayed with the
-- absent approver, and a step the delegate decided looked as if the delegate had always been its approver.
-- Each step now remembers whose step it is when a delegate holds it:
--   dbo.LeaveApprovalSteps.OnBehalfOfEmployeeID    int NULL  FK -> Employee(ID)
--   dbo.EmployeeRequestSteps.OnBehalfOfEmployeeID  int NULL  FK -> Employee(ID)
-- NULL = the approver decides for themself (every existing row). Set when a delegation routes the step to a delegate;
-- cleared when the delegation ends and the step goes back. CHECK: a step is never held on behalf of its own approver.
-- Additive and idempotent: a re-run adds nothing that exists. No data is written.
-- RUN with sqlcmd -I -b on ONE connection (XACT_ABORT rolls everything back on any failure). A read-back THROWs
-- 52611 if a column, key or check differs from this file.
-- DEPLOY ORDER: this slice BEFORE the code that maps OnBehalfOfEmployeeID.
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

IF COL_LENGTH(N'dbo.LeaveApprovalSteps', N'OnBehalfOfEmployeeID') IS NULL
    ALTER TABLE dbo.LeaveApprovalSteps ADD OnBehalfOfEmployeeID int NULL;
IF COL_LENGTH(N'dbo.EmployeeRequestSteps', N'OnBehalfOfEmployeeID') IS NULL
    ALTER TABLE dbo.EmployeeRequestSteps ADD OnBehalfOfEmployeeID int NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_LeaveApprovalSteps_OnBehalfOf')
    ALTER TABLE dbo.LeaveApprovalSteps WITH CHECK ADD CONSTRAINT FK_LeaveApprovalSteps_OnBehalfOf
        FOREIGN KEY (OnBehalfOfEmployeeID) REFERENCES dbo.Employee(ID);
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_EmployeeRequestSteps_OnBehalfOf')
    ALTER TABLE dbo.EmployeeRequestSteps WITH CHECK ADD CONSTRAINT FK_EmployeeRequestSteps_OnBehalfOf
        FOREIGN KEY (OnBehalfOfEmployeeID) REFERENCES dbo.Employee(ID);
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_LeaveApprovalSteps_OnBehalfOf')
    ALTER TABLE dbo.LeaveApprovalSteps WITH CHECK ADD CONSTRAINT CK_LeaveApprovalSteps_OnBehalfOf
        CHECK (OnBehalfOfEmployeeID IS NULL OR OnBehalfOfEmployeeID <> ApproverEmployeeID);
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_EmployeeRequestSteps_OnBehalfOf')
    ALTER TABLE dbo.EmployeeRequestSteps WITH CHECK ADD CONSTRAINT CK_EmployeeRequestSteps_OnBehalfOf
        CHECK (OnBehalfOfEmployeeID IS NULL OR OnBehalfOfEmployeeID <> ApproverEmployeeID);
GO

IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.LeaveApprovalSteps') AND name = N'OnBehalfOfEmployeeID'
                AND TYPE_NAME(system_type_id) = N'int' AND is_nullable = 1)
 OR NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.EmployeeRequestSteps') AND name = N'OnBehalfOfEmployeeID'
                AND TYPE_NAME(system_type_id) = N'int' AND is_nullable = 1)
 OR (SELECT COUNT(*) FROM sys.foreign_keys WHERE name IN (N'FK_LeaveApprovalSteps_OnBehalfOf', N'FK_EmployeeRequestSteps_OnBehalfOf')
       AND referenced_object_id = OBJECT_ID(N'dbo.Employee') AND is_disabled = 0 AND is_not_trusted = 0) <> 2
 OR (SELECT COUNT(*) FROM sys.check_constraints WHERE name IN (N'CK_LeaveApprovalSteps_OnBehalfOf', N'CK_EmployeeRequestSteps_OnBehalfOf')
       AND is_disabled = 0 AND is_not_trusted = 0) <> 2
 THROW 52611,'OnBehalfOfEmployeeID does not match this slice (a column, a key or a check). Stop and look.',1;

COMMIT TRANSACTION;
PRINT N'approval_steps_on_behalf_of: OK';
