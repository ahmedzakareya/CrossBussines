-- tasks_hub_slice_010.sql  (Tasks Hub §10.15 request forms, follow-up)
-- A request must name a task type that exists in its own company.
-- Composite FK TaskRequests(CompanyId, TaskTypeCode) -> TaskTypes(CompanyId, Code),
-- backed by the existing unique index UX_TaskTypes_Company_Code (same column order).
-- NO ACTION: a task type that has requests cannot be deleted (nothing deletes types today).
-- Idempotent: the guard pins the constraint name AND its parent table.
-- Pre-check: refuses to run (no change) when an orphan request exists, instead of
-- creating the key WITH NOCHECK.

SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
GO

IF NOT EXISTS (
        SELECT 1 FROM sys.foreign_keys
        WHERE name = N'FK_TaskRequests_TaskTypes'
          AND parent_object_id = OBJECT_ID(N'dbo.TaskRequests'))
BEGIN
    IF OBJECT_ID(N'dbo.TaskRequests', N'U') IS NULL
        THROW 51010, N'slice 010: dbo.TaskRequests is missing - apply tasks_hub_slice_009.sql first.', 1;

    IF NOT EXISTS (
            SELECT 1 FROM sys.indexes
            WHERE name = N'UX_TaskTypes_Company_Code'
              AND object_id = OBJECT_ID(N'dbo.TaskTypes')
              AND is_unique = 1)
        THROW 51011, N'slice 010: unique index UX_TaskTypes_Company_Code is missing on dbo.TaskTypes.', 1;

    IF EXISTS (
            SELECT 1 FROM dbo.TaskRequests r
            WHERE NOT EXISTS (
                SELECT 1 FROM dbo.TaskTypes t
                WHERE t.CompanyId = r.CompanyId AND t.Code = r.TaskTypeCode))
        THROW 51012, N'slice 010: TaskRequests holds rows whose task type does not exist - resolve them first.', 1;

    ALTER TABLE dbo.TaskRequests WITH CHECK
        ADD CONSTRAINT FK_TaskRequests_TaskTypes
        FOREIGN KEY (CompanyId, TaskTypeCode)
        REFERENCES dbo.TaskTypes (CompanyId, Code)
        ON DELETE NO ACTION ON UPDATE NO ACTION;
END
GO
