using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using CrossBuy.Models.Context.Tasks;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// ACCOUNTING PHASE 1 (item 10): A CHEQUE'S DUE DATE BECOMES WORK — the cheques we wrote (the bank will pay them: is
	// the money there?) and the customers' cheques we hold (deposit them on the day).
	//
	// The same design as BankInstrumentExpiryFollowUp, which runs beside it in DocumentExpiryHostedService:
	//   * ONE TaskItem per (cheque, due date), DUE ON THE CHEQUE'S DATE, created ReminderDays ahead (ChequeSettings,
	//     default 3). On that date the task becomes DueToday, then an overdue task in Workspace Attention.
	//   * Idempotent through TaskAutoLog ("ChequeDue:I:<id>:<yyyy-MM-dd>" for ours, "ChequeDue:R:..." for received).
	//   * Switched by TaskAutoRules (RuleType "ChequeDue"): absent = ON, inactive = OFF; DefaultAssigneeEmployeeId routes.
	// Only OPEN cheques (outstanding / in hand). A lookback bounds the first run.
	public sealed record ChequeDueSummary(int Examined, int TasksCreated, int AlreadyTracked);

	public sealed class ChequeDueFollowUp
	{
		public const string RuleType = "ChequeDue";
		public const int LookbackDays = 30;
		public const int MaxPerRun = 300;
		/// TaskTypeCatalogue code; the catalogue line is the Tasks tab's, the code is the contract.
		public const string TaskType = "Accounting.ChequeDue";

		private readonly CrossDbContext _db;
		public ChequeDueFollowUp(CrossDbContext db) { _db = db; }

		public static string Key(string side, int id, DateTime due) => $"ChequeDue:{(side == "Issued" ? "I" : "R")}:{id}:{due:yyyy-MM-dd}";

		public async Task<ChequeDueSummary> RunAsync(int companyId, CancellationToken ct = default)
		{
			if (companyId <= 0) return new(0, 0, 0);
			var rule = await _db.TaskAutoRules.AsNoTracking().FirstOrDefaultAsync(r => r.CompanyId == companyId && r.RuleType == RuleType, ct);
			if (rule is { IsActive: false }) return new(0, 0, 0);
			var lead = await _db.ChequeSettings.AsNoTracking().Where(s => s.CompanyID == companyId).Select(s => (int?)s.ReminderDays).FirstOrDefaultAsync(ct) ?? 3;
			var type = await TaskTypeCatalogue.EnsureAsync(_db, companyId, TaskType, DateTime.UtcNow, ct);

			var today = DateTime.Today;
			var lo = today.AddDays(-LookbackDays); var hi = today.AddDays(lead);
			var issued = await (from c in _db.IssuedCheques.AsNoTracking()
								where c.CompanyID == companyId && c.Status == IssuedChequeStatuses.Outstanding && c.DueDate >= lo && c.DueDate <= hi
								join b in _db.BankAccounts.AsNoTracking() on c.BankAccountId equals b.ID
								orderby c.DueDate
								select new { c.ID, c.ChequeNo, Party = c.PayeeName, Bank = b.BankName, c.Amount, c.DueDate }).Take(MaxPerRun).ToListAsync(ct);
			var received = await (from c in _db.ReceiptCheques.AsNoTracking()
								  where c.CompanyID == companyId && c.Status == ReceiptCheque.InHand && c.DueDate >= lo && c.DueDate <= hi
								  join r in _db.Receipts.AsNoTracking() on c.ReceiptID equals r.ID
								  join cu in _db.Customers.AsNoTracking() on r.CustomerId equals cu.ID
								  orderby c.DueDate
								  select new { c.ID, c.ChequeNo, Party = cu.Name, c.Bank, Amount = r.AmountBase ?? r.Amount, c.DueDate }).Take(MaxPerRun).ToListAsync(ct);
			var items = issued.Select(i => (Side: "Issued", i.ID, i.ChequeNo, i.Party, Bank: (string?)i.Bank, i.Amount, i.DueDate))
				.Concat(received.Select(r => (Side: "Received", r.ID, r.ChequeNo, r.Party, r.Bank, r.Amount, r.DueDate))).ToList();

			var keys = items.Select(i => Key(i.Side, i.ID, i.DueDate)).ToList();
			var already = (await _db.TaskAutoLogs.AsNoTracking().Where(l => l.CompanyId == companyId && keys.Contains(l.RuleKey))
				.Select(l => l.RuleKey).ToListAsync(ct)).ToHashSet();

			int created = 0;
			foreach (var i in items)
			{
				var key = Key(i.Side, i.ID, i.DueDate);
				if (already.Contains(key)) continue;
				var ours = i.Side == "Issued";
				var day = i.DueDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
				var task = new TaskItem
				{
					CompanyId = companyId,
					Title = ours ? $"شيك صادر {i.ChequeNo} يستحق في {day} — {i.Party}: تأكد من الرصيد في البنك"
								 : $"شيك عميل {i.ChequeNo} يستحق في {day} — {i.Party}: أودعه في البنك",
					TitleEn = ours ? $"Cheque {i.ChequeNo} we wrote is due on {day} — {i.Party}: make sure the bank balance covers it"
								   : $"Customer cheque {i.ChequeNo} is due on {day} — {i.Party}: deposit it",
					Description = $"{i.Bank} — {i.Amount:0.###} — {(ours ? "/Accounting/IssuedCheques" : "/Cheques")}",
					AssigneeEmployeeId = rule?.DefaultAssigneeEmployeeId ?? 0,
					CreatedByEmployeeId = 0,
					Priority = i.DueDate < today ? "High" : "Normal",
					DueDate = i.DueDate.Date,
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
