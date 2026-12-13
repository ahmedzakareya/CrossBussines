-- =============================================================================================
-- TASKS HUB, slice 005: custom fields on tasks, per task type.
-- Purely additive and idempotent: ONE nullable column on an existing table. Nothing is dropped or re-created.
-- SQL BEFORE CODE. Design: docs/CrossBuy_Tasks_Hub_Design.md §10.11.
--
-- NO SECOND COPY. CRM already has user-defined fields (dbo.CrmCustomFields + dbo.CrmCustomFieldValues, with
-- types Text | Number | Date | Select | Checkbox, Arabic and English labels and options, required, sort order).
-- Tasks reuse those two tables with EntityType = 'Task' (nvarchar(40), fits). The only thing missing is that a
-- task field usually belongs to ONE task type (a lab sample number means nothing on a stock count), so:
--
-- 1. dbo.CrmCustomFields.Scope NVARCHAR(80) NULL: for EntityType 'Task', the TaskTypes.Code the field belongs to;
--    NULL = every task. CRM rows keep NULL and nothing on the CRM side reads the column.
--
-- Values go to dbo.CrmCustomFieldValues as they do for CRM (EntityType 'Task', EntityId = TaskItems.ID).
-- CompanyID NOT NULL on both tables already; no company default anywhere; no data written.
-- =============================================================================================

IF COL_LENGTH(N'dbo.CrmCustomFields', N'Scope') IS NULL
    ALTER TABLE dbo.CrmCustomFields ADD Scope NVARCHAR(80) NULL;
GO
