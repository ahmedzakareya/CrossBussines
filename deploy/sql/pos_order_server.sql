-- Restaurant: the server (waiter) looking after a bill (operational only; no GL/stock).
-- PosOrders.ServerEmployeeId = Employee.ID of the server; NULL = none yet. A dine-in bill takes the employee who
-- opened it; any POS waiter/cashier/manager of the branch can be assigned, and the bill transferred to another.
-- Idempotent: safe to re-run.
IF COL_LENGTH('PosOrders','ServerEmployeeId') IS NULL
    ALTER TABLE PosOrders ADD ServerEmployeeId int NULL;
GO
