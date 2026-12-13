using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Platform.Orchestration
{
	// =============================================================================================
	// AN OPEN TICKET WITH NO TASK IS A CUSTOMER NOBODY IS WORKING FOR  (Tasks hub §9.42)
	//
	// CrmTicketOpenRule opens a ticket's task from CrmTicket.Created / Assigned / Reopened. Tickets raised before that rule
	// existed never had the event, so they never had a task: on the live data seven New/Pending tickets from June and
	// October had none, while the two raised this week did. This pass feeds the SAME rule: an open ticket (New / Open /
	// Pending) older than MinAge with no OPEN task under its ledger prefix gets one, via an in-memory "Created" envelope
	// carrying the ticket's current owner and subject. No second rule, no second key shape: the ticket's own Resolved /
	// Assigned events close it exactly as they close every other ticket task.
	// The SLA deadline long past would escalate the moment the task appears, so a backfilled task is due GraceDays from now
	// at the earliest; the breach itself stays on the ticket. The service desk writers are untouched.
	// =============================================================================================
	public static class CrmTicketBackfill
	{
		public const int MaxPerPass = 300;
		public const int GraceDays = 2;
		/// A ticket younger than this is left to its own Created event, which may still be in the dispatch queue.
		public static readonly TimeSpan MinAge = TimeSpan.FromHours(1);
		private static readonly string[] OpenStatuses = { "New", "Open", "Pending" };

		public static async Task<int> RunAsync(CrossDbContext db, ITaskOrchestrationService orchestration, int companyId,
			Func<DateTime>? clock = null, CancellationToken ct = default)
		{
			if (companyId <= 0) return 0;
			DateTime now = (clock ?? (() => DateTime.UtcNow))();
			DateTime cutoff = now - MinAge;
			string b = CrmTicketKeys.Prefix(0)[..^2];   // "TaskProjection:CrmTicket:" (the per-ticket prefix minus "0:")
			var openTasks = (await StateReconcileKit.LedgerAsync(db, companyId, b, ct))
				.Where(kv => kv.Value.Status != TaskStatuses.Done)
				.Select(kv => int.TryParse(kv.Key[b.Length..].Split(':')[0], out int id) ? id : 0).ToHashSet();

			var tickets = await db.CrmTickets.AsNoTracking()
				.Where(t => t.CompanyID == companyId && OpenStatuses.Contains(t.Status) && t.CreatedAt != null && t.CreatedAt < cutoff)
				.OrderBy(t => t.ID).Take(MaxPerPass)
				.Select(t => new { t.ID, t.Subject, t.SubjectEn, t.Priority, t.Status, t.OwnerEmployeeId, t.ResolutionDueAt, t.FirstRespondedAt })
				.ToListAsync(ct);

			int opened = 0;
			foreach (var t in tickets)
			{
				if (openTasks.Contains(t.ID)) continue;
				DateTime floor = now.AddDays(GraceDays);
				var r = await orchestration.ProjectAsync(StateReconcileKit.Envelope(companyId, EntityRegistry.CrmTicket, t.ID, CrmTicketEvents.Created, null, now,
					new CrmTicketEventPayload
					{
						Subject = t.Subject, SubjectEn = t.SubjectEn, Priority = t.Priority, Status = t.Status, OwnerEmployeeId = t.OwnerEmployeeId,
						ResolutionDueAt = t.ResolutionDueAt is DateTime d && d > floor ? d : floor,
						// No first-response clock: CrmTicketReplyOpenRule ignores the envelope, so a backfilled ticket is ONE task
						// (resolve it), not a second «first reply» already months overdue beside it.
						FirstResponseDueAt = null, FirstRespondedAt = t.FirstRespondedAt,
					}), ct);
				if (StateReconcileKit.Opened(r)) opened++;
			}
			return opened;
		}
	}
}
