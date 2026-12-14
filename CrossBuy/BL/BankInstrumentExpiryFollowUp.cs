using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using CrossBuy.Models.Context.Tasks;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// ACCOUNTING PHASE 1 (item 12): AN EXPIRING LETTER OF GUARANTEE OR CREDIT BECOMES WORK.
	//
	// The same design as HrExpiryFollowUp (and the document platform's DocumentExpiryProjection):
	//   * ONE TaskItem per (letter, expiry date), DUE ON THE EXPIRY DATE, created LeadDays ahead. On that date the task
	//     becomes DueToday, then an overdue task in Workspace Attention: escalation needs nothing else.
	//   * Idempotent through TaskAutoLog ("BankInstrExpiry:<id>:<yyyy-MM-dd>"): a second run creates nothing; an
	//     extension (a new expiry date) correctly produces new work.
	//   * Switched by TaskAutoRules (RuleType "BankInstrumentExpiry"): absent = ON, inactive = OFF, and
	//     DefaultAssigneeEmployeeId routes the tasks (0 = unassigned, for a manager to route).
	// Only ACTIVE letters: a released or claimed letter needs no follow-up. A lookback bounds the first run.
	public sealed record BankInstrumentExpirySummary(int Examined, int TasksCreated, int AlreadyTracked);

	public sealed class BankInstrumentExpiryFollowUp
	{
		public const string RuleType = "BankInstrumentExpiry";
		public const int LeadDays = BankInstrumentService.SoonDays;
		public const int LookbackDays = 90;
		public const int MaxPerRun = 200;
		/// TaskTypeCatalogue.AccountingInstrumentExpiry once the Tasks tab adds it; the code is the contract.
		public const string TaskType = "Accounting.InstrumentExpiry";

		private readonly CrossDbContext _db;
		public BankInstrumentExpiryFollowUp(CrossDbContext db) { _db = db; }

		public static string Key(int id, DateTime expiry) => $"BankInstrExpiry:{id}:{expiry:yyyy-MM-dd}";

		public async Task<BankInstrumentExpirySummary> RunAsync(int companyId, CancellationToken ct = default)
		{
			if (companyId <= 0) return new(0, 0, 0);
			var rule = await _db.TaskAutoRules.AsNoTracking().FirstOrDefaultAsync(r => r.CompanyId == companyId && r.RuleType == RuleType, ct);
			if (rule is { IsActive: false }) return new(0, 0, 0);
			// Seeded on first use; an unknown code (catalogue line not there yet) leaves the task untyped, never invented.
			var type = await TaskTypeCatalogue.EnsureAsync(_db, companyId, TaskType, DateTime.UtcNow, ct);

			var today = DateTime.Today;
			var lo = today.AddDays(-LookbackDays); var hi = today.AddDays(LeadDays);
			var items = await (from x in _db.BankInstruments.AsNoTracking()
							   join b in _db.BankAccounts.AsNoTracking() on x.BankAccountId equals b.ID
							   where x.CompanyID == companyId && x.Status == BankInstrumentStatuses.Active && x.ExpiryDate >= lo && x.ExpiryDate <= hi
							   orderby x.ExpiryDate
							   select new { x.ID, x.Kind, x.Reference, x.Beneficiary, x.Amount, x.ExpiryDate, b.BankName, b.BankNameEn })
				.Take(MaxPerRun).ToListAsync(ct);
			var keys = items.Select(i => Key(i.ID, i.ExpiryDate)).ToList();
			var already = (await _db.TaskAutoLogs.AsNoTracking().Where(l => l.CompanyId == companyId && keys.Contains(l.RuleKey))
				.Select(l => l.RuleKey).ToListAsync(ct)).ToHashSet();

			int created = 0;
			foreach (var i in items)
			{
				var key = Key(i.ID, i.ExpiryDate);
				if (already.Contains(key)) continue;
				var credit = i.Kind == BankInstrumentKinds.Credit;
				var day = i.ExpiryDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
				var task = new TaskItem
				{
					CompanyId = companyId,
					Title = $"{(credit ? "اعتماد مستندي" : "خطاب ضمان")} {i.Reference} ينتهي في {day} — {i.Beneficiary}",
					TitleEn = $"{(credit ? "Letter of credit" : "Letter of guarantee")} {i.Reference} expires on {day} — {i.Beneficiary}",
					Description = $"{i.BankName} — {i.Amount:0.###} — /Accounting/BankInstrument/{i.ID}",
					AssigneeEmployeeId = rule?.DefaultAssigneeEmployeeId ?? 0,
					CreatedByEmployeeId = 0,
					Priority = i.ExpiryDate < today ? "High" : "Normal",
					DueDate = i.ExpiryDate.Date,
					Status = "New",
					ActualHours = 0m,
					CreatedAt = DateTime.UtcNow,
					TaskTypeCode = type?.Code,
					Origin = TaskOrigins.Rule,
				};
				await using var tx = await _db.Database.BeginTransactionAsync(ct);
				_db.TaskItems.Add(task);
				await _db.SaveChangesAsync(ct);
				_db.TaskAutoLogs.Add(new TaskAutoLog { CompanyId = companyId, RuleKey = key, TaskId = task.ID, CreatedAt = DateTime.UtcNow });
				await _db.SaveChangesAsync(ct);
				await tx.CommitAsync(ct);
				already.Add(key);
				created++;
			}
			return new(items.Count, created, items.Count - created);
		}
	}
}
