using CrossBuy.BL.Platform.Orchestration;
using CrossBuy.BL.Portal;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.TasksHub
{
	// =============================================================================================
	// REQUEST FORMS  (Tasks hub §10.15, slice 009)
	//
	// WHAT. A manager opens a task type for requests (Tasks → Request types): «internal» lets any employee who uses Tasks
	// ask for it from Tasks → Request a service; «portal» lets a customer ask for it from the client portal too. A request
	// is stored in TaskRequests and raises ONE task through orchestration (TaskRequestRule), so it lands in the type's team
	// queue with the deadline policy, escalation and productivity of every other task.
	//
	// WHO SEES WHAT.
	//   * Internal: the requester becomes the task's CREATOR (they did press the button), so the task's own row rule lets
	//     them read it and the completion notice reaches them. Their «my requests» list reads TaskRequests by employee.
	//   * Portal: the customer never reads the task. «My requests» reads TaskRequests by the portal context's customer
	//     and shows only the subject, the type, the date, the status and the due date. The company and the customer come
	//     from the PortalContext, never from the request.
	//   * The custom fields (§10.11) are asked on the INTERNAL form only and validated by the same check as the task's own
	//     field card. A company's fields may be internal («مركز التكلفة»), so the portal asks for subject and details only.
	//
	// LIMITS. 30 requests a day per employee and 10 per portal login: enough for real use, a wall against a script.
	// =============================================================================================
	public sealed record RequestableType(string Code, string NameAr, string NameEn, string? HintAr, string? HintEn, int FieldCount);

	public sealed class TaskRequestInput
	{
		public string? TypeCode { get; set; }
		public string? Subject { get; set; }
		public string? Details { get; set; }
		public Dictionary<int, string?> Fields { get; set; } = new();
	}

	public sealed class TaskRequestResult
	{
		public Dictionary<string, (string Ar, string En)> Errors { get; } = new();
		public bool Ok => Errors.Count == 0;
		public int RequestId { get; set; }
		public int TaskId { get; set; }
		public static TaskRequestResult Fail(string key, string ar, string en) { var r = new TaskRequestResult(); r.Errors[key] = (ar, en); return r; }
	}

	public sealed record TaskRequestRow(int Id, string Subject, string TypeCode, string TypeAr, string TypeEn, DateTime CreatedAt,
		int? TaskId, string? Status, DateTime? DueDate, DateTime? CompletedAt, string Channel);

	public sealed record RequestTypeSetting(string Code, string NameAr, string NameEn, string Module, bool IsActive,
		bool IsRequestable, bool IsPortalRequestable, string? HintAr, string? HintEn, string? TeamAr, string? TeamEn, int Requests,
		int? StandardMinutes = null);

	public interface ITaskRequestService
	{
		/// The types a person may ask for. portal = only those opened to customers too.
		Task<List<RequestableType>> TypesAsync(int companyId, bool portal, CancellationToken ct = default);
		Task<TaskRequestResult> SubmitInternalAsync(int companyId, int employeeId, TaskRequestInput input, CancellationToken ct = default);
		Task<TaskRequestResult> SubmitPortalAsync(PortalContext me, TaskRequestInput input, CancellationToken ct = default);
		/// One person's requests, newest first: an employee's (employeeId) or a customer's (customerId), never both.
		Task<(List<TaskRequestRow> Rows, int Total)> MineAsync(int companyId, int? employeeId, int? customerId, string? q, int page, int pageSize, CancellationToken ct = default);
		Task<(List<RequestTypeSetting> Rows, int Total)> SettingsAsync(int companyId, string? q, int page, int pageSize, CancellationToken ct = default);
		/// standardMinutes (§10.16): the type's standard time (TaskTypes.ManualTargetMinutes), null = none. It is the duration
		/// baseline while history is thin, and the daily log's ESTIMATE for work recorded with no start.
		Task<TaskRequestResult> SaveSettingAsync(int companyId, string code, bool isRequestable, bool isPortalRequestable, string? hintAr, string? hintEn, CancellationToken ct = default, int? standardMinutes = null, bool setStandard = false);
	}

	public sealed class TaskRequestService : ITaskRequestService
	{
		public const int MaxPerDayEmployee = 30, MaxPerDayPortal = 10, MaxPageSize = 50;
		public const int SubjectMax = 200, DetailsMax = 4000, HintMax = 400;

		private readonly CrossDbContext _db;
		private readonly ITaskOrchestrationService _orchestration;
		private readonly ITaskFieldService _fields;
		private readonly ICrmCustomFieldService _crm;
		private readonly TimeProvider _clock;

		public TaskRequestService(CrossDbContext db, ITaskOrchestrationService orchestration, ITaskFieldService fields, ICrmCustomFieldService crm, TimeProvider? clock = null)
		{
			_db = db; _orchestration = orchestration; _fields = fields; _crm = crm; _clock = clock ?? TimeProvider.System;
		}

		public async Task<List<RequestableType>> TypesAsync(int companyId, bool portal, CancellationToken ct = default)
		{
			if (companyId <= 0) return new();
			var types = await _db.TaskTypes.AsNoTracking()
				.Where(t => t.CompanyId == companyId && t.IsActive && (portal ? t.IsPortalRequestable : t.IsRequestable))
				.OrderBy(t => t.NameAr).ToListAsync(ct);
			if (types.Count == 0) return new();
			var codes = types.Select(t => t.Code).ToList();
			var scoped = await _db.CrmCustomFields.AsNoTracking()
				.Where(f => f.CompanyID == companyId && f.EntityType == TaskFieldService.Entity && f.IsActive && (f.Scope == null || codes.Contains(f.Scope)))
				.Select(f => f.Scope).ToListAsync(ct);
			int general = scoped.Count(s => s == null);
			return types.Select(t => new RequestableType(t.Code, t.NameAr, DisplayName.Or(t.NameEn, t.NameAr), t.RequestHintAr,
				DisplayName.Or(t.RequestHintEn, t.RequestHintAr), portal ? 0 : general + scoped.Count(s => s == t.Code))).ToList();
		}

		public async Task<TaskRequestResult> SubmitInternalAsync(int companyId, int employeeId, TaskRequestInput input, CancellationToken ct = default)
		{
			if (companyId <= 0 || employeeId <= 0) return TaskRequestResult.Fail("form", "لم تُحدَّد الشركة أو الموظف.", "The company or the employee is not resolved.");
			var who = await _db.Employee.AsNoTracking().Where(e => e.ID == employeeId && e.EmpCompanyID == companyId)
				.Select(e => new { e.FullName, e.FullNameEn }).FirstOrDefaultAsync(ct);
			if (who == null) return TaskRequestResult.Fail("form", "الموظف لا ينتمي إلى هذه الشركة.", "The employee does not belong to this company.");
			var since = _clock.GetUtcNow().UtcDateTime.AddDays(-1);
			if (await _db.TaskRequests.AsNoTracking().CountAsync(r => r.CompanyId == companyId && r.RequesterEmployeeId == employeeId && r.CreatedAt >= since, ct) >= MaxPerDayEmployee)
				return TaskRequestResult.Fail("form", $"بلغتَ الحدّ: {MaxPerDayEmployee} طلبًا في اليوم.", $"You reached the limit of {MaxPerDayEmployee} requests a day.");
			string by = $"طلبه: {EmployeeNames.Of(who.FullName, who.FullNameEn)}";
			return await SubmitAsync(companyId, TaskRequestChannels.Internal, input, employeeId, null, null, by, ct);
		}

		public async Task<TaskRequestResult> SubmitPortalAsync(PortalContext me, TaskRequestInput input, CancellationToken ct = default)
		{
			ArgumentNullException.ThrowIfNull(me);
			if (me.CompanyId <= 0 || me.CustomerId <= 0) return TaskRequestResult.Fail("form", "تعذّر التحقق من حسابك.", "Your account could not be verified.");
			var since = _clock.GetUtcNow().UtcDateTime.AddDays(-1);
			if (await _db.TaskRequests.AsNoTracking().CountAsync(r => r.CompanyId == me.CompanyId && r.PortalUserId == me.PortalUserId && r.CreatedAt >= since, ct) >= MaxPerDayPortal)
				return TaskRequestResult.Fail("form", $"بلغتَ الحدّ: {MaxPerDayPortal} طلبات في اليوم. حاول غدًا.", $"You reached the limit of {MaxPerDayPortal} requests a day. Try again tomorrow.");
			var cust = await _db.Customers.AsNoTracking().Where(c => c.ID == me.CustomerId && c.CompanyID == me.CompanyId)
				.Select(c => new { c.Name, c.NameEn }).FirstOrDefaultAsync(ct);
			if (cust == null) return TaskRequestResult.Fail("form", "تعذّر التحقق من حسابك.", "Your account could not be verified.");
			string by = $"عبر بوابة العملاء — العميل: {cust.Name}" + (string.IsNullOrWhiteSpace(me.ContactName) ? "" : $" ({me.ContactName})");
			input.Fields = new();   // the portal form asks for subject and details only (see the header)
			return await SubmitAsync(me.CompanyId, TaskRequestChannels.Portal, input, null, me.CustomerId, me.PortalUserId, by, ct);
		}

		private async Task<TaskRequestResult> SubmitAsync(int companyId, string channel, TaskRequestInput input, int? employeeId, int? customerId, int? portalUserId, string by, CancellationToken ct)
		{
			var r = new TaskRequestResult();
			bool portal = channel == TaskRequestChannels.Portal;
			string code = (input.TypeCode ?? "").Trim();
			var type = code.Length == 0 ? null : await _db.TaskTypes.AsNoTracking()
				.FirstOrDefaultAsync(t => t.CompanyId == companyId && t.Code == code && t.IsActive && (portal ? t.IsPortalRequestable : t.IsRequestable), ct);
			if (type == null) r.Errors["type"] = ("اختر نوع الطلب.", "Choose what you are asking for.");
			string subject = (input.Subject ?? "").Trim();
			if (subject.Length == 0) r.Errors["subject"] = ("اكتب عنوان الطلب.", "Enter the request's subject.");
			else if (subject.Length > SubjectMax) r.Errors["subject"] = ($"العنوان أطول من {SubjectMax} حرف.", $"The subject is longer than {SubjectMax} characters.");
			string? details = string.IsNullOrWhiteSpace(input.Details) ? null : input.Details.Trim();
			if (details?.Length > DetailsMax) r.Errors["details"] = ($"التفاصيل أطول من {DetailsMax} حرف.", $"The details are longer than {DetailsMax} characters.");

			Dictionary<int, string?> clean = new();
			if (type != null && !portal)
			{
				var fields = await _fields.ForTypeAsync(companyId, type.Code, ct);
				var check = TaskFieldService.Check(fields, input.Fields ?? new(), out clean);
				foreach (var e in check.Errors) r.Errors[e.Key] = e.Value;
			}
			if (!r.Ok) return r;

			var now = _clock.GetUtcNow().UtcDateTime;
			// ONE TRANSACTION for the request, its task and the task's field values: a request without its task would sit
			// in «my requests» forever with nobody working on it.
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var row = new TaskRequest
			{
				CompanyId = companyId, TaskTypeCode = type!.Code, Channel = channel, Subject = subject, Details = details,
				RequesterEmployeeId = employeeId, CustomerId = customerId, PortalUserId = portalUserId, CreatedAt = now,
			};
			_db.TaskRequests.Add(row);
			await _db.SaveChangesAsync(ct);

			var res = await _orchestration.ProjectAsync(StateReconcileKit.Envelope(companyId, Platform.EntityRegistry.TaskRequest, row.ID,
				TaskRequestFacts.Submitted, employeeId, now, new TaskRequestPayload(subject, details, type.Code, channel, by)), ct);
			if (!StateReconcileKit.Opened(res))
				return TaskRequestResult.Fail("form", "تعذّر إنشاء المهمة لهذا الطلب، ولم يُحفظ شيء.", "The task for this request could not be created; nothing was saved.");

			row.TaskId = res.TaskId;
			await _db.SaveChangesAsync(ct);
			if (employeeId is int emp)
				await _db.TaskItems.Where(t => t.ID == res.TaskId && t.CompanyId == companyId)
					.ExecuteUpdateAsync(u => u.SetProperty(t => t.CreatedByEmployeeId, emp), ct);
			if (clean.Count > 0) await _crm.SaveValuesAsync(companyId, TaskFieldService.Entity, res.TaskId, clean);
			await tx.CommitAsync();
			r.RequestId = row.ID; r.TaskId = res.TaskId;
			return r;
		}

		public async Task<(List<TaskRequestRow> Rows, int Total)> MineAsync(int companyId, int? employeeId, int? customerId, string? q, int page, int pageSize, CancellationToken ct = default)
		{
			// Exactly one owner: an employee's list or a customer's list. Neither (or both) reads nothing.
			if (companyId <= 0 || (employeeId is > 0) == (customerId is > 0)) return (new(), 0);
			pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
			var query = _db.TaskRequests.AsNoTracking().Where(r => r.CompanyId == companyId);
			query = employeeId is int e ? query.Where(r => r.RequesterEmployeeId == e) : query.Where(r => r.CustomerId == customerId);
			if (!string.IsNullOrWhiteSpace(q))
			{
				string term = q.Trim();
				query = int.TryParse(term.TrimStart('#'), out var id) ? query.Where(r => r.ID == id || r.Subject.Contains(term)) : query.Where(r => r.Subject.Contains(term));
			}
			int total = await query.CountAsync(ct);
			page = Math.Clamp(page, 1, Math.Max(1, (int)Math.Ceiling(total / (double)pageSize)));
			var rows = await query.OrderByDescending(r => r.ID).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
			var taskIds = rows.Where(r => r.TaskId != null).Select(r => r.TaskId!.Value).ToList();
			var tasks = await _db.TaskItems.AsNoTracking().Where(t => t.CompanyId == companyId && taskIds.Contains(t.ID))
				.Select(t => new { t.ID, t.Status, t.DueDate, t.CompletedAt }).ToDictionaryAsync(t => t.ID, ct);
			var codes = rows.Select(r => r.TaskTypeCode).Distinct().ToList();
			var types = await _db.TaskTypes.AsNoTracking().Where(t => t.CompanyId == companyId && codes.Contains(t.Code))
				.ToDictionaryAsync(t => t.Code, t => new { t.NameAr, t.NameEn }, ct);
			return (rows.Select(r =>
			{
				var t = r.TaskId is int tid && tasks.TryGetValue(tid, out var x) ? x : null;
				var ty = types.GetValueOrDefault(r.TaskTypeCode);
				return new TaskRequestRow(r.ID, r.Subject, r.TaskTypeCode, ty?.NameAr ?? r.TaskTypeCode, DisplayName.Or(ty?.NameEn, ty?.NameAr ?? r.TaskTypeCode),
					r.CreatedAt, r.TaskId, t?.Status, t?.DueDate, t?.CompletedAt, r.Channel);
			}).ToList(), total);
		}

		public async Task<(List<RequestTypeSetting> Rows, int Total)> SettingsAsync(int companyId, string? q, int page, int pageSize, CancellationToken ct = default)
		{
			if (companyId <= 0) return (new(), 0);
			pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
			var query = _db.TaskTypes.AsNoTracking().Where(t => t.CompanyId == companyId);
			if (!string.IsNullOrWhiteSpace(q))
			{
				string term = q.Trim();
				query = query.Where(t => t.NameAr.Contains(term) || (t.NameEn != null && t.NameEn.Contains(term)) || t.Code.Contains(term) || t.Module.Contains(term));
			}
			int total = await query.CountAsync(ct);
			page = Math.Clamp(page, 1, Math.Max(1, (int)Math.Ceiling(total / (double)pageSize)));
			// Open types first, so a manager sees what customers and staff can ask for without paging.
			var types = await query.OrderByDescending(t => t.IsRequestable || t.IsPortalRequestable).ThenBy(t => t.Module).ThenBy(t => t.NameAr)
				.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
			var teamIds = types.Where(t => t.DefaultTeamId != null).Select(t => t.DefaultTeamId!.Value).Distinct().ToList();
			var teams = await _db.TaskTeams.AsNoTracking().Where(t => t.CompanyId == companyId && teamIds.Contains(t.ID))
				.ToDictionaryAsync(t => t.ID, t => new { t.NameAr, t.NameEn }, ct);
			var codes = types.Select(t => t.Code).ToList();
			var counts = await _db.TaskRequests.AsNoTracking().Where(r => r.CompanyId == companyId && codes.Contains(r.TaskTypeCode))
				.GroupBy(r => r.TaskTypeCode).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
			return (types.Select(t =>
			{
				var tm = t.DefaultTeamId is int id ? teams.GetValueOrDefault(id) : null;
				return new RequestTypeSetting(t.Code, t.NameAr, DisplayName.Or(t.NameEn, t.NameAr), t.Module, t.IsActive, t.IsRequestable, t.IsPortalRequestable,
					t.RequestHintAr, t.RequestHintEn, tm?.NameAr, tm == null ? null : DisplayName.Or(tm.NameEn, tm.NameAr), counts.GetValueOrDefault(t.Code), t.ManualTargetMinutes);
			}).ToList(), total);
		}

		public const int StandardMax = 1440;

		public async Task<TaskRequestResult> SaveSettingAsync(int companyId, string code, bool isRequestable, bool isPortalRequestable, string? hintAr, string? hintEn, CancellationToken ct = default, int? standardMinutes = null, bool setStandard = false)
		{
			if (companyId <= 0) return TaskRequestResult.Fail("form", "لم تُحدَّد الشركة.", "The company is not resolved.");
			var type = string.IsNullOrWhiteSpace(code) ? null : await _db.TaskTypes.FirstOrDefaultAsync(t => t.CompanyId == companyId && t.Code == code, ct);
			if (type == null) return TaskRequestResult.Fail("form", "نوع المهمة غير موجود.", "The task type does not exist.");
			var r = new TaskRequestResult();
			string? ar = string.IsNullOrWhiteSpace(hintAr) ? null : hintAr.Trim();
			string? en = string.IsNullOrWhiteSpace(hintEn) ? null : hintEn.Trim();
			if (ar?.Length > HintMax) r.Errors["hintAr"] = ($"الإرشاد أطول من {HintMax} حرف.", $"The hint is longer than {HintMax} characters.");
			if (en?.Length > HintMax) r.Errors["hintEn"] = ($"الإرشاد الإنجليزي أطول من {HintMax} حرف.", $"The English hint is longer than {HintMax} characters.");
			// Open to customers = open to staff too: a customer may never ask for what an employee cannot.
			if (isPortalRequestable && !isRequestable) r.Errors["isRequestable"] = ("فعّل الطلب الداخلي أولًا؛ ما يطلبه العميل يطلبه الموظف كذلك.", "Turn on internal requests first; what a customer may ask for, staff may too.");
			if (isRequestable && !type.IsActive) r.Errors["isRequestable"] = ("هذا النوع موقوف؛ لا يمكن فتحه للطلب.", "This type is switched off; it cannot be opened for requests.");
			if (setStandard && standardMinutes is int sm && (sm < 1 || sm > StandardMax))
				r.Errors["standardMinutes"] = ($"المدة المعيارية من 1 إلى {StandardMax} دقيقة، أو اتركها فارغة.", $"The standard time is 1 to {StandardMax} minutes, or leave it empty.");
			if (!r.Ok) return r;
			if (setStandard) type.ManualTargetMinutes = standardMinutes;
			type.IsRequestable = isRequestable; type.IsPortalRequestable = isPortalRequestable;
			type.RequestHintAr = ar; type.RequestHintEn = en;
			await _db.SaveChangesAsync(ct);
			return r;
		}
	}
}
