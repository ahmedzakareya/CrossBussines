using System.Text.Json;
using CrossBuy.Models.Context;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Platform.Orchestration
{
	/// <summary>
	/// The two pieces every STATE reconcile pass shares (§9.32 onwards): the ledger of tasks a rule already opened, read
	/// with each task's state now, and the in-memory envelope that hands a rule a CURRENT fact. The envelope is never
	/// stored, so no event pretends to be history; the ledger key, not the uid, makes each step idempotent.
	/// </summary>
	public static class StateReconcileKit
	{
		private static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web);

		public sealed record LedgerRow(string Status, int ProgressPct);

		/// Every task this rule ever opened under the key prefix, keyed by its ledger key.
		public static async Task<Dictionary<string, LedgerRow>> LedgerAsync(CrossDbContext db, int companyId, string keyPrefix, CancellationToken ct)
		{
			var rows = await (from l in db.TaskAutoLogs.AsNoTracking()
							  join t in db.TaskItems.AsNoTracking() on l.TaskId equals t.ID
							  where l.CompanyId == companyId && l.RuleKey.StartsWith(keyPrefix)
							  select new { l.RuleKey, t.Status, t.ProgressPct }).ToListAsync(ct);
			return rows.GroupBy(x => x.RuleKey).ToDictionary(g => g.Key, g => new LedgerRow(g.First().Status, g.First().ProgressPct), StringComparer.Ordinal);
		}

		public static BusinessEventEnvelope Envelope<T>(int companyId, string entity, int id, string type, int? actor, DateTime at, T payload) => new()
		{
			EventUid = Guid.NewGuid(),
			EventType = type,
			Entity = new BusinessEventEntity { Code = entity, Id = id },
			Actor = new BusinessEventActor { EmployeeId = actor },
			Context = new BusinessEventContext { CompanyId = companyId },
			PayloadVersion = 1, Visibility = BusinessEventVisibility.Internal, OccurredAt = at,
			Payload = JsonSerializer.SerializeToNode(payload, PayloadJson),
		};

		/// True when the projection opened a new task (not a redelivery of one that exists).
		public static bool Opened(TaskProjectionResult r) => r.Action == TaskProjectionAction.Create && !r.AlreadyProjected && r.TaskId > 0;
	}
}
