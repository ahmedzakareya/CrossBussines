using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Crm;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Platform.Orchestration
{
	// =============================================================================================
	// A CUSTOMER WHO WROTE AND GOT NO ANSWER IS WAITING ON US  (Tasks hub §9.41)
	//
	// The unified inbox (CrmInboxService) stores web-chat / WhatsApp messages per conversation. Nothing turned an unanswered
	// message into work: on the live data three open conversations ended with the customer's message and no reply since
	// November. An OPEN conversation whose customer wrote after our last reply → «الرد على محادثة عميل: <name>» for the
	// conversation's owner (told once), or the type's queue. One task per ROUND: the key is the FIRST unanswered inbound
	// message, so three messages in a row are one task, and a new message after our reply is a new one.
	// Due a day after the customer wrote, or GraceDays from now when that was already past.
	// Our reply (an "Out" message after that inbound) completes it credited to whoever sent it, at the time it was sent.
	// The conversation set to Pending / Closed, or gone, closes it as not-work. A reconcile pass: the inbox is untouched.
	// =============================================================================================
	public static class CrmConversationReplyKeys
	{
		public const string Rule = "CrmConvReply";
		public const int GraceDays = 1;
		public static string Base => $"{TaskApprovalProjectionKeys.Prefix}{Rule}:";
		public static string KeyFor(int conversationId, long firstInboundId) => $"{Base}{conversationId}:{firstInboundId}:";
	}

	public static class CrmConversationReplyFacts
	{
		public const string Unanswered = EntityRegistry.CrmConversation + ".AwaitingReply";
		public const string Answered = EntityRegistry.CrmConversation + ".Answered";
		public const string NoLongerWaiting = EntityRegistry.CrmConversation + ".NoLongerWaiting";
	}

	public sealed record CrmConversationReplyPayload(long FirstInboundId, string? Name, DateTime WroteAt, int OwnerEmployeeId);

	public sealed class CrmConversationReplyRule : ITaskOrchestrationRule
	{
		public const string Rule = CrmConversationReplyKeys.Rule;
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.FromSource;

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			int id = envelope.Entity.Id;
			if (id <= 0) return TaskProjectionDecision.Ignore;
			var p = envelope.Payload;
			long inbound = (long)(KitchenWasteReviewRule.DecimalOf(p, "firstInboundId") ?? 0);
			if (inbound <= 0) return TaskProjectionDecision.Ignore;
			string key = CrmConversationReplyKeys.KeyFor(id, inbound);
			if (envelope.EventType == CrmConversationReplyFacts.Answered)
				return TaskProjectionDecision.Complete(key, envelope.Actor?.EmployeeId, envelope.OccurredAt);
			if (envelope.EventType == CrmConversationReplyFacts.NoLongerWaiting)
				return TaskProjectionDecision.Complete(key, null, envelope.OccurredAt, notWork: true);
			if (envelope.EventType != CrmConversationReplyFacts.Unanswered) return TaskProjectionDecision.Ignore;

			string name = HospitalWorkEvents.StringOf(p, "name") is { Length: > 0 } n ? n : "#" + id;
			int owner = HospitalWorkEvents.IntOf(p, "ownerEmployeeId") is int o && o > 0 ? o : 0;
			var wrote = HospitalWorkEvents.DateOf(p, "wroteAt") ?? envelope.OccurredAt;
			var due = wrote.AddDays(1) > envelope.OccurredAt ? wrote.AddDays(1) : envelope.OccurredAt.AddDays(CrmConversationReplyKeys.GraceDays);
			var spec = TaskTypeCatalogue.Find(TaskTypeCatalogue.CrmConversationReply)!;
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = key,
				TitleAr = $"{spec.NameAr}: {name}",
				TitleEn = $"{spec.NameEn}: {name}",
				AssigneeEmployeeId = owner,
				NotifyAssignee = owner > 0,   // the inbox badge is not a task; the owner is told once
				SourceDueDate = due,
				EntityType = EntityRegistry.CrmConversation,
				EntityId = id,
				TaskTypeCode = spec.Code,
				Origin = TaskOrigins.Rule,
			});
		}
	}

	public sealed record CrmConversationReplyResult(int Opened, int Closed);

	public static class CrmConversationReplyReconcile
	{
		public const int MaxPerPass = 300;
		private const string Open = "Open", In = "In", Out = "Out";

		public static async Task<CrmConversationReplyResult> RunAsync(CrossDbContext db, ITaskOrchestrationService orchestration, int companyId,
			Func<DateTime>? clock = null, CancellationToken ct = default)
		{
			if (companyId <= 0) return new(0, 0);
			DateTime now = (clock ?? (() => DateTime.UtcNow))();
			string b = CrmConversationReplyKeys.Base;
			var ledger = await StateReconcileKit.LedgerAsync(db, companyId, b, ct);
			var msgs = db.Set<CrmConversationMessage>().AsNoTracking().Where(m => m.CompanyId == companyId);

			// Per open conversation: the first customer message after our last reply (none → answered, or never written).
			// Two plain reads joined here rather than one nested query: the shape has to translate on SQL Server AND SQLite.
			var open = await db.Set<CrmConversation>().AsNoTracking()
				.Where(c => c.CompanyId == companyId && c.Status == Open).OrderBy(c => c.ID).Take(MaxPerPass)
				.Select(c => new { c.ID, c.DisplayName, c.OwnerEmployeeId }).ToListAsync(ct);
			var ids = open.Select(c => c.ID).ToList();
			var talk = (await msgs.Where(m => ids.Contains(m.ConversationId) && (m.Direction == In || m.Direction == Out))
					.Select(m => new { m.ConversationId, m.ID, m.Direction, m.At }).ToListAsync(ct))
				.GroupBy(m => m.ConversationId).ToDictionary(g => g.Key, g => g.OrderBy(m => m.ID).ToList());
			var waiting = open.Select(c =>
				{
					if (!talk.TryGetValue(c.ID, out var list)) return null;
					long lastOut = list.Where(m => m.Direction == Out).Select(m => m.ID).DefaultIfEmpty(0).Max();
					var first = list.FirstOrDefault(m => m.Direction == In && m.ID > lastOut);
					return first == null ? null : new { c.ID, c.DisplayName, c.OwnerEmployeeId, InId = first.ID, first.At };
				})
				.Where(w => w != null).Select(w => w!).ToList();

			int opened = 0, closed = 0;
			foreach (var w in waiting)
			{
				if (ledger.ContainsKey(CrmConversationReplyKeys.KeyFor(w.ID, w.InId))) continue;
				var r = await orchestration.ProjectAsync(StateReconcileKit.Envelope(companyId, EntityRegistry.CrmConversation, w.ID, CrmConversationReplyFacts.Unanswered, null, now,
					new CrmConversationReplyPayload(w.InId, w.DisplayName, w.At, w.OwnerEmployeeId ?? 0)), ct);
				if (StateReconcileKit.Opened(r)) opened++;
			}

			var still = waiting.Select(w => CrmConversationReplyKeys.KeyFor(w.ID, w.InId)).ToHashSet(StringComparer.Ordinal);
			foreach (var (key, row) in ledger)
			{
				if (row.Status == TaskStatuses.Done || still.Contains(key)) continue;
				var parts = key[b.Length..].TrimEnd(':').Split(':');
				if (parts.Length != 2 || !int.TryParse(parts[0], out int conv) || !long.TryParse(parts[1], out long inId)) continue;
				var reply = await msgs.Where(m => m.ConversationId == conv && m.Direction == Out && m.ID > inId).OrderBy(m => m.ID)
					.Select(m => new { m.SentByEmployeeId, m.At }).FirstOrDefaultAsync(ct);
				if (reply == null && await db.Set<CrmConversation>().AsNoTracking().AnyAsync(c => c.ID == conv && c.CompanyId == companyId && c.Status == Open, ct))
					continue;   // still open and unanswered but beyond the cap: not proof of anything
				await orchestration.ProjectAsync(StateReconcileKit.Envelope(companyId, EntityRegistry.CrmConversation, conv,
					reply != null ? CrmConversationReplyFacts.Answered : CrmConversationReplyFacts.NoLongerWaiting, reply?.SentByEmployeeId, reply?.At ?? now,
					new CrmConversationReplyPayload(inId, null, now, 0)), ct);
				closed++;
			}
			return new(opened, closed);
		}
	}
}
