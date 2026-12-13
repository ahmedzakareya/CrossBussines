using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Platform.Orchestration
{
	// =============================================================================================
	// AN OPEN DEAL PAST ITS CLOSE DATE IS A FORECAST NOBODY HAS REVIEWED  (Tasks hub §9.36)
	//
	// The pipeline forecast reads ExpectedCloseDate. A deal still open after that date is either late or wrong, and only
	// its owner knows which. So each such deal is one task for its owner:
	//
	//   open deal, ExpectedCloseDate < today  -> «مراجعة صفقة تجاوزت موعد إغلاقها: <deal>» for the owner, due in 2 days
	//   the owner moves the date forward      -> the task closes CREDITED to the owner: revising the forecast is the work
	//   the deal is won / lost / gone         -> the task closes as not-work: the won deal carries its own credit
	//
	// The ledger key carries the close date it was opened for, so a deal re-forecast and late again gets a NEW task rather
	// than silently re-using a finished one. A reconcile pass like §9.32: the CRM writers are not touched.
	// =============================================================================================
	public static class CrmDealPastCloseKeys
	{
		public const string Rule = "CrmDealPastClose";
		public static string Base => $"{TaskApprovalProjectionKeys.Prefix}{Rule}:";
		public static string KeyFor(int dealId, DateTime closeDate) => $"{Base}{dealId}:{closeDate:yyyyMMdd}:";
	}

	public static class CrmDealPastCloseFacts
	{
		public const string PastClose = EntityRegistry.Opportunity + ".PastExpectedClose";
		public const string Reforecast = EntityRegistry.Opportunity + ".Reforecast";
		public const string Ended = EntityRegistry.Opportunity + ".EndedOrGone";
	}

	public sealed record CrmDealPastClosePayload(string? Title, string? TitleEn, DateTime CloseDate, int? OwnerEmployeeId);

	public sealed class CrmDealPastCloseRule : ITaskOrchestrationRule
	{
		public const string Rule = CrmDealPastCloseKeys.Rule;
		public const int ReviewDays = 2;
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.FromSource;

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			int id = envelope.Entity.Id;
			if (id <= 0) return TaskProjectionDecision.Ignore;
			var p = envelope.Payload;
			if (HospitalWorkEvents.DateOf(p, "closeDate") is not DateTime close) return TaskProjectionDecision.Ignore;
			string key = CrmDealPastCloseKeys.KeyFor(id, close);
			switch (envelope.EventType)
			{
				case CrmDealPastCloseFacts.Reforecast:
					return envelope.Actor.EmployeeId is int owner && owner > 0
						? TaskProjectionDecision.Complete(key, owner, envelope.OccurredAt)
						: TaskProjectionDecision.Complete(key, null, envelope.OccurredAt, notWork: true);
				case CrmDealPastCloseFacts.Ended:
					return TaskProjectionDecision.Complete(key, null, envelope.OccurredAt, notWork: true);
				case CrmDealPastCloseFacts.PastClose:
					break;
				default:
					return TaskProjectionDecision.Ignore;
			}

			string deal = HospitalWorkEvents.StringOf(p, "title") is { Length: > 0 } t ? t : "#" + id;
			if (deal.Length > 120) deal = deal[..120];
			string dealEn = DisplayName.Or(HospitalWorkEvents.StringOf(p, "titleEn"), deal);
			if (dealEn.Length > 120) dealEn = dealEn[..120];
			var spec = TaskTypeCatalogue.Find(TaskTypeCatalogue.CrmDealPastClose)!;
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = key,
				TitleAr = $"{spec.NameAr}: {deal}",
				TitleEn = $"{spec.NameEn}: {dealEn}",
				AssigneeEmployeeId = HospitalWorkEvents.IntOf(p, "ownerEmployeeId") is int o && o > 0 ? o : 0,
				NotifyAssignee = true,   // nothing else tells the owner the forecast went stale
				SourceDueDate = envelope.OccurredAt.Date.AddDays(ReviewDays),
				EntityType = EntityRegistry.Opportunity,
				EntityId = id,
				TaskTypeCode = spec.Code,
				Origin = TaskOrigins.Rule,
			});
		}
	}

	public sealed record CrmDealPastCloseResult(int Opened, int Closed);

	public static class CrmDealPastCloseReconcile
	{
		public const int MaxPerPass = 300;
		private const string Won = "Won", Lost = "Lost";

		public static async Task<CrmDealPastCloseResult> RunAsync(CrossDbContext db, ITaskOrchestrationService orchestration, int companyId,
			Func<DateTime>? clock = null, CancellationToken ct = default)
		{
			if (companyId <= 0) return new(0, 0);
			DateTime now = (clock ?? (() => DateTime.UtcNow))();
			DateTime today = now.Date;
			string b = CrmDealPastCloseKeys.Base;
			var ledger = await StateReconcileKit.LedgerAsync(db, companyId, b, ct);

			// open = neither the legacy Stage text nor the pipeline stage says won or lost
			var open = from o in db.Opportunities.AsNoTracking()
					   where o.CompanyID == companyId && o.Stage != Won && o.Stage != Lost
						   && !db.CrmPipelineStages.Any(s => s.ID == o.StageId && (s.IsWon || s.IsLost))
					   select o;
			var late = await open.Where(o => o.ExpectedCloseDate != null && o.ExpectedCloseDate < today)
				.OrderBy(o => o.ID).Take(MaxPerPass)
				.Select(o => new { o.ID, o.Title, o.TitleEn, Close = o.ExpectedCloseDate!.Value, o.OwnerEmployeeId }).ToListAsync(ct);

			int opened = 0, closed = 0;
			foreach (var d in late)
			{
				if (ledger.ContainsKey(CrmDealPastCloseKeys.KeyFor(d.ID, d.Close))) continue;
				var r = await orchestration.ProjectAsync(StateReconcileKit.Envelope(companyId, EntityRegistry.Opportunity, d.ID, CrmDealPastCloseFacts.PastClose, null, now,
					new CrmDealPastClosePayload(d.Title, d.TitleEn, d.Close, d.OwnerEmployeeId)), ct);
				if (StateReconcileKit.Opened(r)) opened++;
			}

			// an open task whose deal is no longer late for THAT date: re-forecast, ended, or gone
			var stillLate = late.Select(d => CrmDealPastCloseKeys.KeyFor(d.ID, d.Close)).ToHashSet(StringComparer.Ordinal);
			foreach (var (key, row) in ledger)
			{
				if (row.Status == TaskStatuses.Done || stillLate.Contains(key)) continue;
				var parts = key[b.Length..].Split(':');
				if (parts.Length < 2 || !int.TryParse(parts[0], out int id)
					|| !DateTime.TryParseExact(parts[1], "yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var close)) continue;
				var now0 = await open.Where(o => o.ID == id).Select(o => new { o.ExpectedCloseDate, o.OwnerEmployeeId }).FirstOrDefaultAsync(ct);
				if (now0 != null && now0.ExpectedCloseDate is DateTime cd && cd.Date == close.Date) continue;   // beyond the cap: still late
				bool reforecast = now0 != null;   // still open, with another date (or none): the owner revised it
				await orchestration.ProjectAsync(StateReconcileKit.Envelope(companyId, EntityRegistry.Opportunity, id,
					reforecast ? CrmDealPastCloseFacts.Reforecast : CrmDealPastCloseFacts.Ended, reforecast ? now0!.OwnerEmployeeId : null, now,
					new CrmDealPastClosePayload(null, null, close, null)), ct);
				closed++;
			}
			return new(opened, closed);
		}
	}
}
