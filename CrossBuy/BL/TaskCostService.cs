using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// TM-4: task costing. Two faces:
	//  (1) informational cost = Σ (hours × employee hourly cost) — DISPLAY ONLY, writes NO GL.
	//  (2) posting a WO-linked task's labor → routed through the EXISTING ManufService.AddLaborAsync (the labor writer);
	//      no new accounting writer.
	// Gap 14 0.6: posting is by REMAINDER, not once. Every labour line a task posts is recorded in TaskLaborPosts, so a later
	// post sends only the hours not yet on the work order, per employee. When a task's hours went DOWN, the employee's lines
	// are taken back through the existing RemoveWorkOrderLaborAsync (a counter-entry - reverse, never delete in the ledger)
	// and the smaller remainder is posted again. One ScopedTx; an optimistic claim on TaskItems.LaborPostedAt makes two
	// posts of the same task at once impossible (the second is refused, nothing written).
	public class TaskCostLineDto { public int EmployeeId { get; set; } public string EmployeeName { get; set; } = ""; public decimal Hours { get; set; } public decimal Rate { get; set; } public decimal Cost { get; set; } }
	public class TaskCostDto
	{
		public decimal Total { get; set; }
		public bool LinkedToWorkOrder { get; set; }
		public bool LaborPosted { get; set; }
		public decimal PostedHours { get; set; }      // hours on the work order now (lines not taken back)
		public decimal UnpostedHours { get; set; }    // logged minus posted: > 0 to post, < 0 to take back, 0 nothing to do
		public bool PostedBeforeRemainder { get; set; }   // posted once under the old rule, with no record of what: cannot post by remainder
		public List<TaskCostLineDto> Lines { get; set; } = new();
	}

	public interface ITaskCostService
	{
		Task<TaskCostDto> GetTaskCostAsync(int companyId, int taskId);
		Task<(bool ok, string? error)> PostToWorkOrderAsync(int companyId, int taskId, string? userId);
	}

	public class TaskCostService : ITaskCostService
	{
		private readonly CrossDbContext _db;
		private readonly IEmployeeCostService _cost;
		private readonly IManufService _manuf;
		public TaskCostService(CrossDbContext db, IEmployeeCostService cost, IManufService manuf) { _db = db; _cost = cost; _manuf = manuf; }

		// The refusals reach the Tasks screen as a toast, so they come in the screen's language.
		private static string Say(string ar, string en) => System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar" ? ar : en;

		// hours grouped by employee for a task (only entries with hours > 0)
		private async Task<List<(int emp, decimal hours)>> HoursByEmployeeAsync(int companyId, int taskId)
		{
			var g = await _db.TimesheetEntries.AsNoTracking()
				.Where(e => e.CompanyId == companyId && e.TaskId == taskId && e.Hours > 0)
				.GroupBy(e => e.EmployeeId)
				.Select(x => new { emp = x.Key, hours = x.Sum(e => e.Hours) })
				.ToListAsync();
			return g.Select(x => (x.emp, x.hours)).ToList();
		}

		private Task<List<TaskLaborPost>> ActivePostsAsync(int companyId, int taskId) =>
			_db.TaskLaborPosts.AsNoTracking().Where(p => p.CompanyId == companyId && p.TaskId == taskId && p.RemovedAt == null).OrderBy(p => p.ID).ToListAsync();

		public async Task<TaskCostDto> GetTaskCostAsync(int companyId, int taskId)
		{
			var task = await _db.TaskItems.AsNoTracking().FirstOrDefaultAsync(t => t.ID == taskId && t.CompanyId == companyId);
			var dto = new TaskCostDto { LinkedToWorkOrder = task?.EntityType == "ManufWorkOrder" && task.EntityId > 0, LaborPosted = task?.LaborPostedAt != null };
			var byEmp = await HoursByEmployeeAsync(companyId, taskId);
			var empIds = byEmp.Select(x => x.emp).ToList();
			var names = await _db.Employee.AsNoTracking().Where(e => empIds.Contains(e.ID))
                .Select(e => new { e.ID, e.FullName, e.FullNameEn })
                .ToDictionaryAsync(e => e.ID, e => EmployeeNames.Of(e.FullName, e.FullNameEn));
			foreach (var (emp, hours) in byEmp)
			{
				var rate = await _cost.HourlyCostAsync(companyId, emp);   // read-only; no GL
				var cost = Math.Round(hours * rate, 2);
				dto.Lines.Add(new TaskCostLineDto { EmployeeId = emp, EmployeeName = names.TryGetValue(emp, out var n) ? n : "", Hours = hours, Rate = rate, Cost = cost });
				dto.Total += cost;
			}
			if (task != null && dto.LinkedToWorkOrder)
			{
				dto.PostedHours = (await ActivePostsAsync(companyId, taskId)).Sum(p => p.Hours);
				dto.PostedBeforeRemainder = task.LaborPostedAt != null && !await _db.TaskLaborPosts.AsNoTracking().AnyAsync(p => p.CompanyId == companyId && p.TaskId == taskId);
				dto.UnpostedHours = dto.PostedBeforeRemainder ? 0m : byEmp.Sum(x => x.hours) - dto.PostedHours;
			}
			return dto;
		}

		public async Task<(bool ok, string? error)> PostToWorkOrderAsync(int companyId, int taskId, string? userId)
		{
			var task = await _db.TaskItems.AsNoTracking().FirstOrDefaultAsync(t => t.ID == taskId && t.CompanyId == companyId);
			if (task == null) return (false, Say("المهمة غير موجودة", "Task not found"));
			if (task.EntityType != "ManufWorkOrder" || !(task.EntityId > 0)) return (false, Say("المهمة غير مرتبطة بأمر تشغيل", "The task is not linked to a work order"));
			int woId = task.EntityId!.Value;
			var wo = await _db.ManufWorkOrders.AsNoTracking().FirstOrDefaultAsync(w => w.ID == woId && w.CompanyID == companyId);
			if (wo == null) return (false, Say("أمر التشغيل غير موجود", "Work order not found"));
			if (wo.Status != "Released" && wo.Status != "InProgress")
				return (false, Say("تُرحَّل العمالة إلى أمر التشغيل بعد إطلاقه وقبل إكماله فقط", "Labour can be posted to the work order only after its release and before its completion"));
			// posted once under the old rule: what went to the work order was never recorded, so a remainder cannot be known
			if (task.LaborPostedAt != null && !await _db.TaskLaborPosts.AsNoTracking().AnyAsync(p => p.CompanyId == companyId && p.TaskId == taskId))
				return (false, Say("رُحِّلت عمالة هذه المهمة قبل الترحيل بالمتبقي، ولا سجل لما رُحِّل: أضف الساعات الجديدة على أمر التشغيل مباشرة",
					"This task's labour was posted before posting by remainder, with no record of what was posted: add the new hours on the work order directly"));

			var logged = (await HoursByEmployeeAsync(companyId, taskId)).ToDictionary(x => x.emp, x => x.hours);
			var posts = await ActivePostsAsync(companyId, taskId);
			var posted = posts.GroupBy(p => p.EmployeeId).ToDictionary(g => g.Key, g => g.Sum(p => p.Hours));
			var employees = logged.Keys.Union(posted.Keys).OrderBy(e => e).ToList();
			var delta = employees.ToDictionary(e => e, e => logged.GetValueOrDefault(e) - posted.GetValueOrDefault(e));
			if (delta.Values.All(d => d == 0m))
				return (false, logged.Count == 0 && posts.Count == 0
					? Say("لا ساعات مسجلة على المهمة لترحيلها", "There are no hours recorded on the task to post")
					: Say("لا جديد للترحيل: كل ساعات المهمة على أمر التشغيل", "Nothing new to post: every hour on the task is already on the work order"));

			// every employee who will get a new line has a derivable hourly cost (avoid a partial post)
			foreach (var e in employees.Where(e => logged.GetValueOrDefault(e) > 0m && delta[e] != 0m))
				if (await _cost.HourlyCostAsync(companyId, e) <= 0)
					return (false, Say($"لا يمكن اشتقاق أجر الساعة للموظف رقم {e}: حدِّده أولًا", $"Employee #{e} has no derivable hourly rate — set one first"));

			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			// the claim: only the post that still sees the LaborPostedAt it read moves it on; a second post of the same task
			// at the same time waits on the row, then finds it changed and is refused before writing anything
			var observed = task.LaborPostedAt;
			var now = DateTime.UtcNow;
			var claimed = await _db.TaskItems.Where(t => t.ID == taskId && t.CompanyId == companyId && t.LaborPostedAt == observed)
				.ExecuteUpdateAsync(u => u.SetProperty(t => t.LaborPostedAt, now));
			if (claimed == 0) return (false, Say("رُحِّلت عمالة هذه المهمة للتو من جلسة أخرى: افتحها من جديد", "This task's labour was just posted from another session: open it again"));

			foreach (var e in employees)
			{
				if (delta[e] == 0m) continue;
				var target = logged.GetValueOrDefault(e);
				var onWo = posted.GetValueOrDefault(e);
				if (onWo > target)
				{
					// hours went down: take this employee's lines back, newest first, until what stays is not more than logged
					foreach (var p in posts.Where(x => x.EmployeeId == e).OrderByDescending(x => x.ID))
					{
						if (onWo <= target) break;
						var (rok, rerr) = await _manuf.RemoveLaborAsync(companyId, p.LaborId, DateTime.Today, userId);
						if (!rok) return (false, Say($"تعذّر سحب عمالة الموظف رقم {e}: {rerr}", $"Could not take back labour for employee #{e}: {rerr}"));
						// scoped here as well, not only through ActivePostsAsync: this read must stand on its own if that filter ever changes
						var row = await _db.TaskLaborPosts.FirstAsync(x => x.ID == p.ID && x.CompanyId == companyId && x.TaskId == taskId);
						row.RemovedAt = DateTime.UtcNow; row.RemovedBy = userId;
						onWo -= p.Hours;
					}
				}
				var add = target - onWo;
				if (add <= 0m) continue;
				var (ok, err, laborId) = await _manuf.AddLaborAsync(companyId, woId, "Employee", e, null, add, null, null, null, null, null, DateTime.Today, userId);
				if (!ok) return (false, Say($"تعذّر ترحيل عمالة الموظف رقم {e}: {err}", $"Could not post labour for employee #{e}: {err}"));
				var amount = await _db.ManufWorkOrderLabor.AsNoTracking().Where(l => l.ID == laborId && l.CompanyID == companyId).Select(l => l.Amount).FirstAsync();
				_db.TaskLaborPosts.Add(new TaskLaborPost { CompanyId = companyId, TaskId = taskId, WorkOrderId = woId, LaborId = laborId, EmployeeId = e, Hours = add, Amount = amount, CreatedBy = userId, CreatedAt = DateTime.UtcNow });
			}

			await _db.SaveChangesAsync();
			await tx.CommitAsync();
			return (true, null);
		}
	}
}
