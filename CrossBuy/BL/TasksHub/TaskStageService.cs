using CrossBuy.BL.Platform;
using CrossBuy.BL.TasksCalendar;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.TasksHub
{
	// ==========================================================================================
	// STAGES PER TASK TYPE (docs/CrossBuy_Tasks_Hub_Design.md §10.12, slice 006; owner 2026-12-13
	// «اشتغل علي نقاط الضعف» — "fixed workflow stages" was a weakness of the evaluation).
	//
	// A company may give a task type its OWN stages («استلام الطلب» → «فحص» → «إصلاح» → «تسليم»), like Zoho
	// Blueprint or a Jira workflow. Three rules keep the rest of the product working unchanged:
	//   1. every stage belongs to one of the three load-bearing statuses (Category New | InProgress | Done);
	//      moving a task to a stage moves its STATUS through TaskService.ChangeStatusAsync — the one status
	//      path — so Done-based rules, reports, durations, notifications and events all still fire;
	//   2. NextCodes lists the stages a task may move to from this one (empty = any active stage of the type):
	//      the screen offers only those, and the server refuses anything else;
	//   3. a stage move is recorded as Task.StageChanged (who, from, to) so who-did-what sees it.
	// A type with no stages keeps the three plain statuses. A task whose status was changed some other way
	// (the list's status dropdown, a rule) and no longer matches its stage's category shows no current stage,
	// and may move to any stage — the stage never contradicts the status the rest of the product reads.
	// ==========================================================================================

	public sealed record TaskStageDef(int Id, string TypeCode, string Code, string NameAr, string? NameEn, string Category,
		int SortOrder, IReadOnlyList<string> NextCodes, bool IsActive)
	{
		/// Open tasks sitting in this stage now (read on the definitions screen; 0 elsewhere).
		public int OpenTasks { get; init; }
	}

	public sealed class TaskStageInput
	{
		public int Id { get; set; }
		public string? TypeCode { get; set; }
		public string? Code { get; set; }
		public string? NameAr { get; set; }
		public string? NameEn { get; set; }
		public string? Category { get; set; }
		public int SortOrder { get; set; }
		public List<string>? NextCodes { get; set; }
		public bool IsActive { get; set; } = true;
	}

	/// A task's stage picture: where it is, and where it may go.
	public sealed record TaskStageState(string TypeCode, TaskStageDef? Current, IReadOnlyList<TaskStageDef> Next, IReadOnlyList<TaskStageDef> All);

	public interface ITaskStageService
	{
		/// The stages of one type (all of them, active and not), in order, with how many open tasks sit in each.
		Task<List<TaskStageDef>> StagesAsync(int companyId, string typeCode, CancellationToken ct = default);
		/// Every type that has at least one stage → its count of active stages.
		Task<Dictionary<string, int>> CountsAsync(int companyId, CancellationToken ct = default);
		Task<TaskSkillWriteResult> SaveStageAsync(int companyId, TaskStageInput input, int actorEmployeeId, CancellationToken ct = default);
		/// null when the task has no type, or its type has no active stage.
		Task<TaskStageState?> ForTaskAsync(int companyId, int taskId, CancellationToken ct = default);
		Task<TaskSkillWriteResult> MoveAsync(int companyId, int taskId, string stageCode, int actorEmployeeId, CancellationToken ct = default);
	}

	public sealed class TaskStageService : ITaskStageService
	{
		public const int CodeMax = 40, NameMax = 100, NextMax = 400, MaxStagesPerType = 30;
		private readonly CrossDbContext _db;
		private readonly ITaskService _tasks;
		private readonly IBusinessEventService _events;

		public TaskStageService(CrossDbContext db, ITaskService tasks, IBusinessEventService events)
		{
			_db = db; _tasks = tasks; _events = events;
		}

		public static IReadOnlyList<string> SplitCodes(string? csv) =>
			string.IsNullOrWhiteSpace(csv) ? Array.Empty<string>()
				: csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).ToList();

		private static TaskStageDef Map(TaskTypeStage s, int open = 0) =>
			new(s.ID, s.TaskTypeCode, s.Code, s.NameAr, s.NameEn, s.Category, s.SortOrder, SplitCodes(s.NextCodes), s.IsActive) { OpenTasks = open };

		private static bool IsCode(string c) => c.Length is > 0 and <= CodeMax && c.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-');

		public async Task<List<TaskStageDef>> StagesAsync(int companyId, string typeCode, CancellationToken ct = default)
		{
			if (companyId <= 0 || string.IsNullOrWhiteSpace(typeCode)) return new();
			var rows = await _db.TaskTypeStages.AsNoTracking().Where(s => s.CompanyId == companyId && s.TaskTypeCode == typeCode)
				.OrderBy(s => s.SortOrder).ThenBy(s => s.ID).ToListAsync(ct);
			var open = await _db.TaskItems.AsNoTracking()
				.Where(t => t.CompanyId == companyId && t.TaskTypeCode == typeCode && t.StageCode != null && t.Status != TaskStatuses.Done)
				.GroupBy(t => t.StageCode!).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, StringComparer.Ordinal, ct);
			return rows.Select(s => Map(s, open.TryGetValue(s.Code, out var n) ? n : 0)).ToList();
		}

		public async Task<Dictionary<string, int>> CountsAsync(int companyId, CancellationToken ct = default)
		{
			if (companyId <= 0) return new();
			return await _db.TaskTypeStages.AsNoTracking().Where(s => s.CompanyId == companyId && s.IsActive)
				.GroupBy(s => s.TaskTypeCode).Select(g => new { g.Key, N = g.Count() })
				.ToDictionaryAsync(x => x.Key, x => x.N, StringComparer.Ordinal, ct);
		}

		public async Task<TaskSkillWriteResult> SaveStageAsync(int companyId, TaskStageInput input, int actorEmployeeId, CancellationToken ct = default)
		{
			var r = new TaskSkillWriteResult();
			if (companyId <= 0) return TaskSkillWriteResult.Fail("form", "لم تُحدَّد الشركة.", "The company is not resolved.");
			string type = (input.TypeCode ?? "").Trim();
			if (type.Length == 0 || !await _db.TaskTypes.AsNoTracking().AnyAsync(t => t.CompanyId == companyId && t.Code == type, ct))
				return TaskSkillWriteResult.Fail("typeCode", "نوع المهمة غير موجود.", "The task type does not exist.");

			TaskTypeStage? row = null;
			if (input.Id > 0)
			{
				row = await _db.TaskTypeStages.FirstOrDefaultAsync(s => s.ID == input.Id && s.CompanyId == companyId && s.TaskTypeCode == type, ct);
				if (row == null) return TaskSkillWriteResult.Fail("form", "المرحلة غير موجودة.", "The stage does not exist.");
			}

			var siblings = await _db.TaskTypeStages.AsNoTracking().Where(s => s.CompanyId == companyId && s.TaskTypeCode == type && s.ID != input.Id)
				.Select(s => s.Code).ToListAsync(ct);
			// The code is the stage's identity (tasks carry it): fixed once the stage exists.
			string code = row?.Code ?? (input.Code ?? "").Trim();
			if (row == null)
			{
				if (code.Length == 0) r.Errors["code"] = ("رمز المرحلة مطلوب.", "The stage code is required.");
				else if (!IsCode(code)) r.Errors["code"] = ($"الرمز حروف إنجليزية وأرقام و _ أو - فقط، حتى {CodeMax} حرفًا.", $"The code is English letters, digits, _ or - only, up to {CodeMax} characters.");
				else if (siblings.Contains(code, StringComparer.OrdinalIgnoreCase)) r.Errors["code"] = ("يوجد مرحلة بهذا الرمز في هذا النوع.", "This type already has a stage with this code.");
				else if (siblings.Count >= MaxStagesPerType) r.Errors["code"] = ($"الحد الأقصى {MaxStagesPerType} مرحلة للنوع الواحد.", $"A type has at most {MaxStagesPerType} stages.");
			}

			string nameAr = (input.NameAr ?? "").Trim();
			string? nameEn = string.IsNullOrWhiteSpace(input.NameEn) ? null : input.NameEn.Trim();
			if (nameAr.Length == 0) r.Errors["nameAr"] = ("اسم المرحلة بالعربية مطلوب.", "The Arabic stage name is required.");
			else if (nameAr.Length > NameMax) r.Errors["nameAr"] = ($"الاسم أطول من {NameMax} حرف.", $"The name is longer than {NameMax} characters.");
			if (nameEn is { Length: > NameMax }) r.Errors["nameEn"] = ($"الاسم أطول من {NameMax} حرف.", $"The name is longer than {NameMax} characters.");

			string category = (input.Category ?? "").Trim();
			if (category is not (TaskStatuses.New or TaskStatuses.InProgress or TaskStatuses.Done))
				r.Errors["category"] = ("اختر ما تعنيه المرحلة: جديدة أو قيد التنفيذ أو منجزة.", "Choose what the stage means: new, in progress or done.");

			var next = (input.NextCodes ?? new()).Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).Distinct(StringComparer.Ordinal).ToList();
			if (next.Contains(code, StringComparer.Ordinal)) r.Errors["nextCodes"] = ("لا تنتقل المرحلة إلى نفسها.", "A stage does not move to itself.");
			else if (next.Any(c => !siblings.Contains(c, StringComparer.Ordinal))) r.Errors["nextCodes"] = ("إحدى المراحل التالية غير موجودة في هذا النوع.", "One of the next stages is not in this type.");
			string? nextCsv = next.Count == 0 ? null : string.Join(",", next);
			if (nextCsv is { Length: > NextMax }) r.Errors["nextCodes"] = ("المراحل التالية كثيرة جدًا.", "Too many next stages.");

			if (row != null && row.IsActive && !input.IsActive)
			{
				int sitting = await _db.TaskItems.AsNoTracking().CountAsync(t => t.CompanyId == companyId && t.TaskTypeCode == type
					&& t.StageCode == row.Code && t.Status != TaskStatuses.Done, ct);
				if (sitting > 0)
					r.Errors["isActive"] = ($"في هذه المرحلة {sitting} مهمة مفتوحة؛ انقلها قبل إيقاف المرحلة.", $"{sitting} open task(s) sit in this stage; move them before switching it off.");
			}
			if (!r.Ok) return r;

			if (row == null)
			{
				row = new TaskTypeStage { CompanyId = companyId, TaskTypeCode = type, Code = code, CreatedByEmployeeId = actorEmployeeId, CreatedAt = DateTime.UtcNow };
				_db.TaskTypeStages.Add(row);
			}
			row.NameAr = nameAr;
			row.NameEn = nameEn;
			row.Category = category;
			row.SortOrder = input.SortOrder;
			row.NextCodes = nextCsv;
			row.IsActive = input.IsActive;
			await _db.SaveChangesAsync(ct);
			return r;
		}

		public async Task<TaskStageState?> ForTaskAsync(int companyId, int taskId, CancellationToken ct = default)
		{
			if (companyId <= 0) return null;
			var task = await _db.TaskItems.AsNoTracking().Where(t => t.ID == taskId && t.CompanyId == companyId)
				.Select(t => new { t.TaskTypeCode, t.StageCode, t.Status }).FirstOrDefaultAsync(ct);
			if (task?.TaskTypeCode == null) return null;
			var stages = await _db.TaskTypeStages.AsNoTracking()
				.Where(s => s.CompanyId == companyId && s.TaskTypeCode == task.TaskTypeCode && s.IsActive)
				.OrderBy(s => s.SortOrder).ThenBy(s => s.ID).ToListAsync(ct);
			if (stages.Count == 0) return null;
			var all = stages.Select(s => Map(s)).ToList();
			// The stage counts only while its meaning agrees with the status (rule 3 in the header).
			var current = all.FirstOrDefault(s => s.Code == task.StageCode && s.Category == task.Status);
			var next = current == null ? all
				: current.NextCodes.Count == 0 ? all.Where(s => s.Code != current.Code).ToList()
				: all.Where(s => current.NextCodes.Contains(s.Code, StringComparer.Ordinal)).ToList();
			return new TaskStageState(task.TaskTypeCode, current, next, all);
		}

		public async Task<TaskSkillWriteResult> MoveAsync(int companyId, int taskId, string stageCode, int actorEmployeeId, CancellationToken ct = default)
		{
			var state = await ForTaskAsync(companyId, taskId, ct);
			if (state == null) return TaskSkillWriteResult.Fail("stage", "لا مراحل لنوع هذه المهمة.", "This task's type has no stages.");
			string code = (stageCode ?? "").Trim();
			var target = state.All.FirstOrDefault(s => s.Code == code);
			if (target == null) return TaskSkillWriteResult.Fail("stage", "المرحلة غير موجودة.", "The stage does not exist.");
			if (state.Current?.Code == code) return new TaskSkillWriteResult();
			if (!state.Next.Any(s => s.Code == code))
				return TaskSkillWriteResult.Fail("stage", $"لا تنتقل المهمة من «{state.Current!.NameAr}» إلى «{target.NameAr}».",
					$"The task cannot move from \"{state.Current!.NameEn ?? state.Current.NameAr}\" to \"{target.NameEn ?? target.NameAr}\".");

			var task = await _db.TaskItems.FirstOrDefaultAsync(t => t.ID == taskId && t.CompanyId == companyId, ct);
			if (task == null) return TaskSkillWriteResult.Fail("stage", "المهمة غير موجودة.", "The task does not exist.");
			string previousStatus = task.Status, previousStage = state.Current?.Code ?? "";
			// The one status rule: a Done task reopens to «قيد التنفيذ» only, so a Done → New stage is refused up front.
			if (task.Status == TaskStatuses.Done && target.Category == TaskStatuses.New)
				return TaskSkillWriteResult.Fail("stage", "المهمة منجزة؛ تعاد إلى مرحلة «قيد التنفيذ» أولًا.", "The task is done; move it back to an in-progress stage first.");

			var correlation = Guid.NewGuid();
			await using (var tx = await ScopedTx.BeginOrJoinAsync(_db))
			{
				if (task.Status != target.Category)
				{
					var (ok, err) = await _tasks.ChangeStatusAsync(companyId, taskId, target.Category, actorEmployeeId);
					if (!ok) return TaskSkillWriteResult.Fail("stage", "تعذّر تغيير حالة المهمة لهذه المرحلة.", err ?? "The task status could not change for this stage.");
				}
				// ChangeStatusAsync may have saved through its own tracked copy: update the stage by key, not by the entity.
				await _db.TaskItems.Where(t => t.ID == taskId && t.CompanyId == companyId)
					.ExecuteUpdateAsync(u => u.SetProperty(t => t.StageCode, code), ct);
				await _events.RecordAsync(new BusinessEventRecord
				{
					EntityCode = TaskCalendarEntityCodes.Task,
					EntityId = taskId,
					EventType = TaskEvents.StageChanged,
					Payload = new
					{
						title = task.Title,
						previousStage = previousStage.Length == 0 ? null : previousStage,
						newStage = code,
						previousStageName = state.Current?.NameAr,
						newStageName = target.NameAr,
						previousStatus,
						newStatus = target.Category,
						sourceModule = "Tasks"
					},
					PayloadVersion = 1,
					Visibility = BusinessEventVisibility.Internal,
					CorrelationId = correlation,
					CompanyIdOverride = companyId,
					ActorEmployeeIdOverride = actorEmployeeId > 0 ? actorEmployeeId : null,
					OccurredAt = TaskCalendarTime.UtcNow(),
					DedupKey = $"{TaskEvents.StageChanged}:{companyId}:{taskId}:{previousStage}>{code}:{TaskCalendarTime.UtcNow():yyyyMMddHHmmssfff}"
				}, ct);
				await tx.CommitAsync();
			}
			return new TaskSkillWriteResult();
		}
	}
}
