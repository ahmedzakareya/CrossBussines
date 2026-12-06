-- Kitchen display: the expo pass and prep-time targets (operational only; no GL/stock).
-- PosOrderLines.ServedAt: the runner took the ready plate out at the pass ("bump"). A served line leaves the kitchen
--   display; its KdsStatus stays 'Ready', so everything that reads the kitchen status is unchanged.
-- KitchenStations.TargetMinutes: how long a line at this station may take before the board calls it late.
--   NULL = the default (15 minutes).
-- Idempotent: safe to re-run.
IF COL_LENGTH('PosOrderLines','ServedAt') IS NULL
    ALTER TABLE PosOrderLines ADD ServedAt datetime2 NULL;
GO
IF COL_LENGTH('KitchenStations','TargetMinutes') IS NULL
    ALTER TABLE KitchenStations ADD TargetMinutes int NULL;
GO
