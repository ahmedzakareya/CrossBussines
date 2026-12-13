-- ============================================================================
-- FoodSafetyLogs: the restaurant/kitchen HACCP log — one row per recorded check
-- (a fridge/freezer/hot-hold temperature, a goods-in check, a cleaning/handwash task).
-- Pure operations: NO value, NO GL, NO stock movement. Checkpoints themselves are a
-- static catalogue in code (FoodSafetyService.Catalog); this table is only the readings.
-- Idempotent. SQL BEFORE CODE.
-- ============================================================================
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name = N'FoodSafetyLogs')
BEGIN
    CREATE TABLE dbo.FoodSafetyLogs (
        ID           INT IDENTITY(1,1) PRIMARY KEY,
        CompanyID    INT           NOT NULL,
        BranchId     INT           NULL,
        [Checkpoint] NVARCHAR(40)  NOT NULL,          -- catalogue key: fridge/freezer/hothold/colddisplay/delivery/cleaning/handwash (bracketed — CHECKPOINT is a T-SQL keyword)
        Area         NVARCHAR(160) NULL,              -- which unit/station, e.g. "ثلاجة المطبخ 1"
        Reading      DECIMAL(9,2)  NULL,              -- the temperature, when the checkpoint is a temperature
        Unit         NVARCHAR(16)  NULL,              -- "°C"
        Pass         BIT           NOT NULL CONSTRAINT DF_FoodSafetyLogs_Pass DEFAULT (1),
        Notes        NVARCHAR(400) NULL,
        RecordedBy   NVARCHAR(160) NULL,
        RecordedAt   DATETIME2     NOT NULL CONSTRAINT DF_FoodSafetyLogs_At DEFAULT (SYSUTCDATETIME())
    );
    CREATE INDEX IX_FoodSafetyLogs_company_at   ON dbo.FoodSafetyLogs (CompanyID, RecordedAt);
    CREATE INDEX IX_FoodSafetyLogs_checkpoint   ON dbo.FoodSafetyLogs (CompanyID, [Checkpoint], RecordedAt);
END
GO
