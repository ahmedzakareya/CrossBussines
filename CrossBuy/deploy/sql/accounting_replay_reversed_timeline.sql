-- SQL-64 — clear the stale JournalEntry.Reversed timeline-validation failures (no data repair; see WHAT IT IS NOT).
--
-- WHY: in August-September 2026 the TimelineProjection consumer refused every JournalEntry.Reversed event (first
-- "entity code 'JournalEntry' is no longer registered", "SupportsTimeline is false", "no timeline presentation
-- registered"). After five attempts each row went to Failed, and the dispatcher never looks at a Failed row again
-- (77 on live, TARGET 2026-12-14; 77 on local CrossBuyDB2).
-- WHAT IT IS NOT: a data repair. That consumer writes nothing - it only VALIDATES that an event can be shown; the
-- timeline screen projects BusinessEvents at read time (TimelineProjectionService) and never reads dispatch rows,
-- so these reversals were on the timeline all along. What stays wrong is the operator's view: 77 permanent
-- failures that hide any real new failure behind them. The code has carried the registration, SupportsTimeline
-- and the presenter arm since, and newer reversals validate (Done).
--
-- WHAT: puts exactly those rows back to Pending with Attempts 0, so the running dispatcher validates them once.
-- Touches no other consumer, no other event type, no row that failed for any other reason, and no event row.
-- Proved on local CrossBuyDB2 2026-12-14: 77 replayed, all 77 Done within one dispatcher pass.
--
-- GUARDS:
--   * 51771 — refuses unless at least one JournalEntry.Reversed row for TimelineProjection is Done with an event
--     NEWER than the newest failed one: proof the build serving this database presents the event. Without it a
--     replay would just fail five more times.
-- IDEMPOTENT: a second run finds no matching Failed rows and changes nothing.
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @lastFailed DATETIME2 = (
	SELECT MAX(e.CreatedAt)
	FROM dbo.BusinessEventDispatch d
	JOIN dbo.BusinessEvents e ON e.EventId = d.EventId
	WHERE d.Consumer = N'TimelineProjection' AND d.Status = N'Failed' AND e.EventType = N'JournalEntry.Reversed'
	  AND (d.Error LIKE N'%no timeline presentation registered%' OR d.Error LIKE N'%entity code ''JournalEntry'', which is no longer registered%' OR d.Error LIKE N'%targets ''JournalEntry'', whose SupportsTimeline is false%'));

IF @lastFailed IS NULL
BEGIN
	PRINT 'SQL-64: nothing to replay.';
	RETURN;
END;

IF NOT EXISTS (
	SELECT 1
	FROM dbo.BusinessEventDispatch d
	JOIN dbo.BusinessEvents e ON e.EventId = d.EventId
	WHERE d.Consumer = N'TimelineProjection' AND d.Status = N'Done' AND e.EventType = N'JournalEntry.Reversed'
	  AND e.CreatedAt > @lastFailed)
	THROW 51771, 'SQL-64: no JournalEntry.Reversed event newer than the failures has reached the timeline - the build serving this database may not present it. Deploy first.', 1;

BEGIN TRAN;
UPDATE d
SET d.Status = N'Pending', d.Attempts = 0, d.Error = NULL, d.UpdatedAt = SYSUTCDATETIME()
FROM dbo.BusinessEventDispatch d
JOIN dbo.BusinessEvents e ON e.EventId = d.EventId
WHERE d.Consumer = N'TimelineProjection' AND d.Status = N'Failed' AND e.EventType = N'JournalEntry.Reversed'
  AND (d.Error LIKE N'%no timeline presentation registered%' OR d.Error LIKE N'%entity code ''JournalEntry'', which is no longer registered%' OR d.Error LIKE N'%targets ''JournalEntry'', whose SupportsTimeline is false%');
PRINT CONCAT('SQL-64: ', @@ROWCOUNT, ' row(s) put back to Pending.');
COMMIT;
