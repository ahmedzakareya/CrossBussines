using CrossBuy.Models.Context;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// Projects & Contracting — P5-ب: project labor. Timesheet hours on project-linked tasks (TM-2 EntityType="Project")
	// × hourly cost (IEmployeeCostService) → posted via the EXISTING JournalEntryService as a reclassification:
	// Dr 510104 project cost [ProjectId] / Cr 520101 salary [UNtagged] — so ProfitabilityAsync counts only the debit.
	// Manual review. No new accounting writer.
	// GAP 12/0.6 (2026-12-17): a post is ONE transaction with a claim on the task, so two clicks cannot both
	// post; it posts only what is NOT yet posted (hours logged after an earlier post used to be never costed);
	// and it is dated the last day worked, not the day someone pressed the button. TaskItem.LaborPostedAt is
	// now "last posted at" and doubles as the claim token.
	public class ProjectLaborRow
	{
		public int TaskId { get; set; }
		public string Title { get; set; } = "";
		public decimal Hours { get; set; }
		public decimal Cost { get; set; }
		public decimal PostedCost { get; set; }                       // what the ledger already carries for this task
		public decimal Unposted => Math.Max(0m, Cost - PostedCost);   // what a post would add
		public bool Posted => PostedCost > 0m && Unposted == 0m;     // fully posted
	}

	public interface IProjectLaborService
	{
		Task<List<ProjectLaborRow>> GetProjectLaborAsync(int companyId, int projectId);
		Task<(bool ok, string? error)> PostTaskLaborAsync(int companyId, int taskId, int? userId);
	}

	public class ProjectLaborService : IProjectLaborService
	{
		public static readonly string ProjectCostAccountCode = AccountRoles.Info(AccountRole.ProjectExecutionCost).DefaultCode;   // Dr — project execution cost
		public static readonly string SalaryAccountCode = AccountRoles.Info(AccountRole.ProjectLaborSalaryCredit).DefaultCode;        // Cr — salaries (reclass; RequireCostCenter)
		private readonly CrossDbContext _db;
		private readonly IEmployeeCostService _cost;
		private readonly IJournalEntryService _je;
		public ProjectLaborService(CrossDbContext db, IEmployeeCostService cost, IJournalEntryService je) { _db = db; _cost = cost; _je = je; }

		private static decimal R(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);
		private AccountMap? _map;
		private AccountMap Map => _map ??= new AccountMap(_db);

		// hours + labor cost for a task = Σ (employee hours × hourly cost)
		private async Task<(decimal hours, decimal cost, string? err)> TaskCostAsync(int companyId, int taskId, bool validateRate)
		{
			var byEmp = await _db.TimesheetEntries.AsNoTracking()
				.Where(e => e.CompanyId == companyId && e.TaskId == taskId && e.Hours > 0)
				.GroupBy(e => e.EmployeeId).Select(g => new { emp = g.Key, hours = g.Sum(x => x.Hours) }).ToListAsync();
			decimal hours = 0, cost = 0;
			foreach (var b in byEmp)
			{
				var rate = await _cost.HourlyCostAsync(companyId, b.emp);
				if (validateRate && rate <= 0) return (0, 0, $"Employee #{b.emp} has no derivable hourly rate — set one first");
				hours += b.hours; cost += R(b.hours * rate);
			}
			return (R(hours), R(cost), null);
		}

		public async Task<List<ProjectLaborRow>> GetProjectLaborAsync(int companyId, int projectId)
		{
			var tasks = await _db.TaskItems.AsNoTracking()
				.Where(t => t.CompanyId == companyId && t.EntityType == "Project" && t.EntityId == projectId)
				.OrderBy(t => t.ID).ToListAsync();
			var isAr = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			var rows = new List<ProjectLaborRow>();
			var costAcc = await Map.IdAsync(companyId, AccountRole.ProjectExecutionCost);
			foreach (var t in tasks)
			{
				var (h, c, _) = await TaskCostAsync(companyId, t.ID, false);
				var title = isAr ? t.Title : (string.IsNullOrWhiteSpace(t.TitleEn) ? t.Title : t.TitleEn);
				var posted = costAcc == null ? 0m : await PostedCostAsync(companyId, t.ID, costAcc.Value);
				rows.Add(new ProjectLaborRow { TaskId = t.ID, Title = title, Hours = h, Cost = c, PostedCost = posted });
			}
			return rows;
		}

		// What the ledger already carries for this task: the cost-account debits of its posted, unreversed
		// labour entries. Read from the journal itself, so no second running total can drift from it.
		// The amounts are summed in memory: a provider-neutral decimal sum (SQLite has no decimal aggregate).
		private async Task<decimal> PostedCostAsync(int companyId, int taskId, int costAccountId) =>
			(await (from l in _db.JournalEntryLines.AsNoTracking()
					join e in _db.JournalEntries.AsNoTracking() on l.JournalEntryId equals e.ID
					where e.CompanyID == companyId && e.SourceType == LaborSourceType && e.SourceId == taskId
						  && e.Status == "Posted" && e.ReversedByEntryId == null && l.AccountId == costAccountId
					select new { l.Debit, l.Credit }).ToListAsync())
			.Sum(x => x.Debit - x.Credit);

		private const string LaborSourceType = "ProjectLabor";

		public async Task<(bool ok, string? error)> PostTaskLaborAsync(int companyId, int taskId, int? userId)
		{
			// ONE transaction: the claim on the task, the journal entry (JournalEntryService joins this
			// transaction) and nothing else. Any refusal below returns before the commit, so the claim and the
			// entry go together or not at all.
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var task = await _db.TaskItems.AsNoTracking().FirstOrDefaultAsync(t => t.ID == taskId && t.CompanyId == companyId);
			if (task == null) return (false, "Task not found");
			if (task.EntityType != "Project" || !(task.EntityId > 0)) return (false, "The task is not linked to a project");
			var stamp = task.LaborPostedAt;   // the claim token: whoever moves it first owns this post
			int projectId = task.EntityId!.Value;

			var (hours, cost, err) = await TaskCostAsync(companyId, taskId, true);
			if (err != null) return (false, err);
			if (hours <= 0) return (false, "There are no hours recorded on the task to post");
			if (cost <= 0) return (false, "The labour cost is zero");

			var (costAcc, costBad) = await Map.TryIdAsync(companyId, AccountRole.ProjectExecutionCost);
			if (costBad != null) return (false, costBad);
			if (costAcc == null) return (false, $"The execution cost account ({ProjectCostAccountCode}) is not configured");
			var (salAcc, salBad) = await Map.TryIdAsync(companyId, AccountRole.ProjectLaborSalaryCredit);
			if (salBad != null) return (false, salBad);
			if (salAcc == null) return (false, $"The salary account ({SalaryAccountCode}) is not configured");
			// 520101 requires a cost center — use the project's (P0) or the first company cost center (does NOT affect project profitability, which filters by ProjectId)
			var prjCc = await _db.Projects.AsNoTracking().Where(p => p.ID == projectId).Select(p => p.CostCenterId).FirstOrDefaultAsync();
			int? cc = prjCc ?? await _db.CostCenters.AsNoTracking().Where(x => x.CompanyID == companyId).OrderBy(x => x.ID).Select(x => (int?)x.ID).FirstOrDefaultAsync();
			if (cc == null) return (false, "The salary account requires a cost centre and no cost centre is defined");

			// Only what is not yet in the ledger. Less than what was posted is a correction, and a correction is
			// a reversal of the earlier entry, never a silent negative post.
			var already = await PostedCostAsync(companyId, taskId, costAcc.Value);
			var delta = R(cost - already);
			if (delta == 0m) return (false, "All recorded labour for this task is already posted");
			if (delta < 0m) return (false, $"The task's labour cost ({cost:N2}) is now below what was already posted ({already:N2}); reverse the earlier posting to correct it");

			// The claim. Compared against the token read above, so a second post that read the same token finds
			// it moved and refuses; on SQL Server it waits on the row until the first commits or rolls back.
			if (await _db.TaskItems.Where(t => t.ID == taskId && t.CompanyId == companyId && t.LaborPostedAt == stamp)
					.ExecuteUpdateAsync(s => s.SetProperty(t => t.LaborPostedAt, DateTime.UtcNow)) != 1)
				return (false, "This task's labour was just posted by someone else; reload the page");

			// Dated the last day worked (never in the future), not the day the button was pressed.
			var lastWorked = await _db.TimesheetEntries.AsNoTracking()
				.Where(e => e.CompanyId == companyId && e.TaskId == taskId && e.Hours > 0)
				.MaxAsync(e => (DateTime?)e.WorkDate);
			var entryDate = (lastWorked.HasValue && lastWorked.Value.Date < DateTime.Today ? lastWorked.Value : DateTime.Today).Date;
			cost = delta;

			var curId = await CurrencyService.FunctionalCurrencyIdAsync(_db, companyId);   // gap 12/0.5
			var input = new JournalEntryInput
			{
				CompanyID = companyId, EntryDate = entryDate, JournalType = "Manual", CurrencyId = curId,
				SourceType = LaborSourceType, SourceId = taskId,
				Description = "عمالة مشروع — مهمة " + task.Title, DescriptionEn = "Project labor — task " + task.Title,
				Lines = new List<JournalLineInput>
				{
					new() { AccountId = costAcc.Value, Debit = cost, Credit = 0, ProjectId = projectId, Description = "تكلفة عمالة المشروع" },
					new() { AccountId = salAcc.Value, Debit = 0, Credit = cost, ProjectId = null, CostCenterId = cc, Description = "Reclassification of salaries to the project" },
				}
			};
			var (ok, jerr, _) = await _je.CreateAndPostAsync(input, userId);
			if (!ok) return (false, jerr);   // no commit: the claim rolls back with the entry
			await tx.CommitAsync();
			return (true, null);
		}
	}
}
