-- Restaurant coursing (operational only; no GL/stock).
-- Which course an order line belongs to: NULL = no course (the line goes with the first send, exactly as before),
-- 1 = starters, 2 = mains, 3 = dessert. Lines of course 2 and up wait at the till until their course is fired.
-- Idempotent: safe to re-run.
IF COL_LENGTH('PosOrderLines','Course') IS NULL
    ALTER TABLE PosOrderLines ADD Course int NULL;
GO
