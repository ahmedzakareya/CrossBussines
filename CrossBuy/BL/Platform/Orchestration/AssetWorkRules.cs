using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;

namespace CrossBuy.BL.Platform.Orchestration
{
	// =============================================================================================
	// FIXED ASSETS AND MAINTENANCE -> TASKS  (Tasks hub: "every module works through tasks")
	//
	// WORK DONE (credited to the actor):
	//   FixedAsset.Acquired   an asset registered by hand. Not one a goods receipt capitalised by itself
	//                         (Source "GoodsReceipt") — the receipt is already that person's task.
	//   FixedAsset.Disposed   an asset sold or written off.
	//   FixedAsset.Maintained maintenance done OUTSIDE a schedule. Scheduled maintenance is credited by
	//                         closing its due task instead, so it is never counted twice.
	//   JournalEntry.DepreciationPosted  the monthly depreciation run (BusinessDocumentWorkRule).
	//
	// WORK TO DO: every active maintenance schedule has ONE open "maintenance due" task, due on its
	// NextDueDate, in the type's team queue. Two rules, because one event may close one and open the next:
	//   MaintenanceDueCloseRule  the previous due task: done by whoever logged the maintenance, or
	//                            closed as not-work when the schedule moved, stopped or was deleted.
	//   MaintenanceDueOpenRule   the task for the schedule's (new) next due date.
	// Keys carry the due date, so saving a schedule without changing its date changes nothing.
	// =============================================================================================
	public static class FixedAssetEvents
	{
		public const string Acquired = "FixedAsset.Acquired";
		public const string Disposed = "FixedAsset.Disposed";
		public const string Maintained = "FixedAsset.Maintained";
		public const string MaintenanceScheduled = "FixedAsset.MaintenanceScheduled";
		public const string SourceGoodsReceipt = "GoodsReceipt";

		/// The writers have no transaction of their own: the fact gets one, or joins the caller's.
		public static async Task RecordAsync(IBusinessEventService? events, CrossDbContext db, int assetId, string type, FixedAssetEventPayload payload, string dedup)
		{
			if (events == null) return;
			await using var tx = await CrossBuy.BL.ScopedTx.BeginOrJoinAsync(db);
			await events.RecordAsync(new BusinessEventRecord
			{
				EntityCode = EntityRegistry.FixedAsset, EntityId = assetId, EventType = type,
				PayloadVersion = FixedAssetEventPayload.Version, Visibility = BusinessEventVisibility.Internal,
				DedupKey = dedup, Payload = payload,
			});
			await tx.CommitAsync();
		}
	}

	public sealed class FixedAssetEventPayload
	{
		public const int Version = 1;
		public string? AssetNo { get; init; }
		public string? AssetName { get; init; }
		public string? AssetNameEn { get; init; }        // English twin; the English title falls back to the Arabic name
		public decimal? Amount { get; init; }            // cost (Acquired), proceeds (Disposed), cost (Maintained)
		public string? Source { get; init; }             // Acquired: "GoodsReceipt" when a receipt capitalised it
		public int? ScheduleId { get; init; }
		public string? ScheduleTitle { get; init; }
		public string? ScheduleTitleEn { get; init; }
		public DateTime? PreviousDue { get; init; }      // the due date the schedule had before this fact
		public DateTime? NextDue { get; init; }          // the due date it has after it
		public bool ScheduleActive { get; init; }        // false: stopped or deleted
	}

	internal static class AssetText
	{
		public static string No(BusinessEventEnvelope e) => HospitalWorkEvents.StringOf(e.Payload, "assetNo") ?? ("#" + e.Entity.Id);
		public static string DueKey(string rule, int scheduleId, DateTime due) => $"{TaskApprovalProjectionKeys.Prefix}{rule}:{scheduleId}:{due:yyyyMMdd}";
	}

	public sealed class AssetWorkRule : ITaskOrchestrationRule
	{
		public const string Rule = "AssetWork";
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.None;
		public static string KeyFor(string type, int assetId, string? extra = null) => $"{TaskApprovalProjectionKeys.Prefix}{Rule}:{type}:{assetId}{(extra == null ? "" : ":" + extra)}";

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (envelope.Entity.Code != EntityRegistry.FixedAsset || envelope.Entity.Id <= 0) return TaskProjectionDecision.Ignore;
			var p = envelope.Payload;
			int who = envelope.Actor.EmployeeId ?? 0;
			if (who <= 0) return TaskProjectionDecision.Ignore;
			string no = AssetText.No(envelope), name = HospitalWorkEvents.StringOf(p, "assetName") ?? "";
			string label = no + (name.Length > 0 ? " — " + name : "");
			string nameEn = HospitalWorkEvents.StringOf(p, "assetNameEn") is { Length: > 0 } ne ? ne : name;
			string labelEn = no + (nameEn.Length > 0 ? " — " + nameEn : "");
			(string type, string ar, string en, string? extra) spec;
			switch (envelope.EventType)
			{
				case FixedAssetEvents.Acquired:
					if (HospitalWorkEvents.StringOf(p, "source") == FixedAssetEvents.SourceGoodsReceipt) return TaskProjectionDecision.Ignore;
					spec = (TaskTypeCatalogue.AssetAcquired, "تسجيل أصل ثابت: ", "Fixed asset registered: ", null); break;
				case FixedAssetEvents.Disposed:
					spec = (TaskTypeCatalogue.AssetDisposed, "استبعاد أصل ثابت: ", "Fixed asset disposed: ", null); break;
				case FixedAssetEvents.Maintained:
					if (HospitalWorkEvents.IntOf(p, "scheduleId") is > 0) return TaskProjectionDecision.Ignore;   // credited by its due task
					spec = (TaskTypeCatalogue.AssetMaintained, "صيانة أصل: ", "Asset maintenance: ", envelope.EventUid.ToString("N")[..16]); break;   // TaskAutoLogs.RuleKey is nvarchar(80): the full uid made it 82
				default: return TaskProjectionDecision.Ignore;
			}
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = KeyFor(envelope.EventType, envelope.Entity.Id, spec.extra),
				TitleAr = spec.ar + label, TitleEn = spec.en + labelEn,
				AssigneeEmployeeId = who,
				EntityType = EntityRegistry.FixedAsset, EntityId = envelope.Entity.Id,
				TaskTypeCode = spec.type, Origin = TaskOrigins.WorkDone, CompletedAt = envelope.OccurredAt,
			});
		}
	}

	public sealed class MaintenanceDueCloseRule : ITaskOrchestrationRule
	{
		public const string Rule = "MaintenanceDueClose";
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.None;

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (envelope.Entity.Code != EntityRegistry.FixedAsset) return TaskProjectionDecision.Ignore;
			var p = envelope.Payload;
			int? sid = HospitalWorkEvents.IntOf(p, "scheduleId");
			var prev = HospitalWorkEvents.DateOf(p, "previousDue");
			if (sid is not > 0 || prev == null) return TaskProjectionDecision.Ignore;
			string key = AssetText.DueKey(MaintenanceDueOpenRule.Rule, sid.Value, prev.Value);
			if (envelope.EventType == FixedAssetEvents.Maintained)
				return TaskProjectionDecision.Complete(key, envelope.Actor.EmployeeId, envelope.OccurredAt);
			if (envelope.EventType == FixedAssetEvents.MaintenanceScheduled)
			{
				var next = HospitalWorkEvents.DateOf(p, "nextDue");
				bool active = p?["scheduleActive"]?.GetValue<bool>() ?? false;
				if (active && next?.Date == prev.Value.Date) return TaskProjectionDecision.Ignore;   // same date: same task
				return TaskProjectionDecision.Complete(key, null, envelope.OccurredAt, notWork: true);
			}
			return TaskProjectionDecision.Ignore;
		}
	}

	public sealed class MaintenanceDueOpenRule : ITaskOrchestrationRule
	{
		public const string Rule = "MaintenanceDue";
		public string RuleType => Rule;
		/// The TaskAutoLogs key of a schedule's due task for one due date (§9.28 checks it before re-raising).
		public static string KeyFor(int scheduleId, DateTime due) => AssetText.DueKey(Rule, scheduleId, due);
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.FromSource;

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (envelope.Entity.Code != EntityRegistry.FixedAsset || envelope.Entity.Id <= 0) return TaskProjectionDecision.Ignore;
			if (envelope.EventType != FixedAssetEvents.MaintenanceScheduled && envelope.EventType != FixedAssetEvents.Maintained) return TaskProjectionDecision.Ignore;
			var p = envelope.Payload;
			int? sid = HospitalWorkEvents.IntOf(p, "scheduleId");
			var next = HospitalWorkEvents.DateOf(p, "nextDue");
			bool active = p?["scheduleActive"]?.GetValue<bool>() ?? false;
			if (sid is not > 0 || next == null || !active) return TaskProjectionDecision.Ignore;
			string what = HospitalWorkEvents.StringOf(p, "scheduleTitle") ?? "";
			string whatEn = HospitalWorkEvents.StringOf(p, "scheduleTitleEn") ?? what;
			string no = AssetText.No(envelope);
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = AssetText.DueKey(Rule, sid.Value, next.Value),
				TitleAr = "صيانة مستحقة: " + no + (what.Length > 0 ? " — " + what : ""),
				TitleEn = "Maintenance due: " + no + (whatEn.Length > 0 ? " — " + whatEn : ""),
				AssigneeEmployeeId = 0,   // the type's team queue
				SourceDueDate = next.Value.Date,
				EntityType = EntityRegistry.FixedAsset, EntityId = envelope.Entity.Id,
				TaskTypeCode = TaskTypeCatalogue.MaintenanceDue, Origin = TaskOrigins.Rule,
			});
		}
	}
}
