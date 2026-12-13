-- ============================================================================
-- AutoReplenishConfigs: one row per company — the on/off switch, cadence and last-run
-- stamp for scheduled auto-replenishment (the background worker that drafts suggested
-- purchase orders without a human clicking). PERSISTED, not a runtime flag, so it survives
-- a restart. No value, no GL. Idempotent. SQL BEFORE CODE.
-- ============================================================================
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name = N'AutoReplenishConfigs')
BEGIN
    CREATE TABLE dbo.AutoReplenishConfigs (
        CompanyID     INT           NOT NULL PRIMARY KEY,
        Enabled       BIT           NOT NULL CONSTRAINT DF_AutoRepl_Enabled  DEFAULT (0),
        IntervalHours INT           NOT NULL CONSTRAINT DF_AutoRepl_Interval DEFAULT (24),
        WarehouseId   INT           NULL,
        LastRunAt     DATETIME2     NULL,
        LastCreated   INT           NOT NULL CONSTRAINT DF_AutoRepl_LastCreated DEFAULT (0),
        LastNote      NVARCHAR(400) NULL
    );
END
GO
