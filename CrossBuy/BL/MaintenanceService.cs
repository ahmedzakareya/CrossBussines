using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	public class MaintenanceDueRow
	{
		public int ScheduleId { get; set; }
		public int AssetId { get; set; }
		public string AssetName { get; set; } = "";
		public string Title { get; set; } = "";
		public string Type { get; set; } = "";
		public DateTime NextDueDate { get; set; }
		public int DaysLeft { get; set; }        // negative = overdue
		public decimal? EstimatedCost { get; set; }
	}

	public interface IMaintenanceService
	{
		Task<List<MaintenanceSchedule>> GetSchedulesAsync(int companyId, int assetId);
		Task<List<MaintenanceRecord>> GetRecordsAsync(int companyId, int assetId);
		Task<(bool ok, string? error, int id)> SaveScheduleAsync(MaintenanceSchedule dto);
		Task DeleteScheduleAsync(int companyId, int id);
		/// Log a performed maintenance. Optional GL (Dr 520110 / Cr payFromGlAccountId) when a pay account is given.
		/// Advances the linked schedule (NextDueDate += IntervalMonths, LastDoneDate = date).
		Task<(bool ok, string? error)> LogMaintenanceAsync(int companyId, int assetId, int? scheduleId, DateTime date, string? description, decimal cost, string? vendor, int? payFromGlAccountId, int? projectId, int? userId);
		Task<List<MaintenanceDueRow>> DueSoonAsync(int companyId, int daysAhead);
		/// Tasks hub §9.28: every active schedule whose "maintenance due" task was never made (it predates the
		/// rule, or its event was lost) gets the same fact a save raises. Idempotent per schedule + due date.
		Task<int> EnsureDueTasksAsync(int companyId, CancellationToken ct = default);
	}

	public class MaintenanceService : IMaintenanceService
	{
		private readonly CrossDbContext _db;
		private readonly IJournalEntryService _journals;
		private readonly CrossBuy.BL.Platform.IBusinessEventService? _events;   // Tasks hub (optional)
		public MaintenanceService(CrossDbContext db, IJournalEntryService journals, CrossBuy.BL.Platform.IBusinessEventService? events = null) { _db = db; _journals = journals; _events = events; }

		private async Task ScheduleFactAsync(MaintenanceSchedule s, DateTime? previousDue, string dedup)
		{
			var a = await _db.FixedAssets.AsNoTracking().Where(x => x.ID == s.AssetId && x.CompanyID == s.CompanyID).Select(x => new { x.AssetNo, x.Name, x.NameEn }).FirstOrDefaultAsync();
			await CrossBuy.BL.Platform.Orchestration.FixedAssetEvents.RecordAsync(_events, _db, s.AssetId, CrossBuy.BL.Platform.Orchestration.FixedAssetEvents.MaintenanceScheduled,
				new CrossBuy.BL.Platform.Orchestration.FixedAssetEventPayload { AssetNo = a?.AssetNo, AssetName = a?.Name, AssetNameEn = a?.NameEn, ScheduleId = s.ID, ScheduleTitle = s.Title, ScheduleTitleEn = s.TitleEn,
					PreviousDue = previousDue, NextDue = s.NextDueDate, ScheduleActive = s.IsActive }, dedup);
		}
		private static decimal R(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);

		public async Task<int> EnsureDueTasksAsync(int companyId, CancellationToken ct = default)
		{
			if (companyId <= 0 || _events == null) return 0;
			var schedules = await _db.MaintenanceSchedules.AsNoTracking()
				.Where(s => s.CompanyID == companyId && s.IsActive)
				.Join(_db.FixedAssets.AsNoTracking().Where(a => a.CompanyID == companyId), s => s.AssetId, a => a.ID, (s, a) => s)
				.ToListAsync(ct);
			if (schedules.Count == 0) return 0;
			var keys = schedules.Select(s => CrossBuy.BL.Platform.Orchestration.MaintenanceDueOpenRule.KeyFor(s.ID, s.NextDueDate)).ToList();
			var have = (await _db.TaskAutoLogs.AsNoTracking().Where(l => l.CompanyId == companyId && keys.Contains(l.RuleKey))
				.Select(l => l.RuleKey).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
			int raised = 0;
			foreach (var s in schedules)
			{
				string key = CrossBuy.BL.Platform.Orchestration.MaintenanceDueOpenRule.KeyFor(s.ID, s.NextDueDate);
				if (have.Contains(key)) continue;
				// The dedup carries the due date, so a second pass before the dispatcher runs raises nothing new.
				await ScheduleFactAsync(s, null, $"FixedAsset.MaintenanceScheduled:{s.ID}:ensure:{s.NextDueDate:yyyyMMdd}");
				raised++;
			}
			return raised;
		}

		public Task<List<MaintenanceSchedule>> GetSchedulesAsync(int companyId, int assetId) =>
			_db.MaintenanceSchedules.AsNoTracking().Where(s => s.CompanyID == companyId && s.AssetId == assetId).OrderBy(s => s.NextDueDate).ToListAsync();

		public Task<List<MaintenanceRecord>> GetRecordsAsync(int companyId, int assetId) =>
			_db.MaintenanceRecords.AsNoTracking().Where(r => r.CompanyID == companyId && r.AssetId == assetId).OrderByDescending(r => r.Date).ToListAsync();

		public async Task<(bool ok, string? error, int id)> SaveScheduleAsync(MaintenanceSchedule dto)
		{
			if (dto.AssetId <= 0) return (false, "Asset is required", 0);
			if (string.IsNullOrWhiteSpace(dto.Title)) return (false, "Schedule title is required", 0);
			if (dto.IntervalMonths <= 0) return (false, "The interval in months must be greater than zero", 0);
			MaintenanceSchedule e;
			if (dto.ID > 0) e = await _db.MaintenanceSchedules.FirstOrDefaultAsync(s => s.ID == dto.ID && s.CompanyID == dto.CompanyID) ?? throw new InvalidOperationException("Schedule not found");
			else { e = new MaintenanceSchedule { CompanyID = dto.CompanyID, AssetId = dto.AssetId, CreatedAt = DateTime.UtcNow }; _db.MaintenanceSchedules.Add(e); }
			e.Title = dto.Title.Trim(); e.TitleEn = string.IsNullOrWhiteSpace(dto.TitleEn) ? null : dto.TitleEn.Trim(); e.Type = dto.Type; e.IntervalMonths = dto.IntervalMonths;
			e.NextDueDate = dto.NextDueDate.Date; e.EstimatedCost = dto.EstimatedCost; e.IsActive = dto.IsActive;
			DateTime? before = dto.ID > 0 && _db.Entry(e).Property(x => x.NextDueDate).OriginalValue is DateTime d0 ? d0 : null;
			bool wasActive = dto.ID <= 0 || (bool)_db.Entry(e).Property(x => x.IsActive).OriginalValue!;
			if (dto.ID <= 0) e.LastDoneDate = null;
			await _db.SaveChangesAsync();
			// Tasks hub: the schedule's open "maintenance due" task follows its date and its on/off switch.
			await ScheduleFactAsync(e, wasActive ? before : null, $"FixedAsset.MaintenanceScheduled:{e.ID}:{Guid.NewGuid():N}");
			return (true, null, e.ID);
		}

		public async Task DeleteScheduleAsync(int companyId, int id)
		{
			var e = await _db.MaintenanceSchedules.FirstOrDefaultAsync(s => s.ID == id && s.CompanyID == companyId);
			if (e != null)
			{
				_db.MaintenanceSchedules.Remove(e); await _db.SaveChangesAsync();
				if (e.IsActive) { e.IsActive = false; await ScheduleFactAsync(e, e.NextDueDate, $"FixedAsset.MaintenanceScheduled:{e.ID}:deleted"); }
			}
		}

		public async Task<(bool ok, string? error)> LogMaintenanceAsync(int companyId, int assetId, int? scheduleId, DateTime date, string? description, decimal cost, string? vendor, int? payFromGlAccountId, int? projectId, int? userId)
		{
			var asset = await _db.FixedAssets.AsNoTracking().FirstOrDefaultAsync(a => a.ID == assetId && a.CompanyID == companyId);
			if (asset == null) return (false, "Asset not found");
			if (cost < 0) cost = 0;

			var rec = new MaintenanceRecord { CompanyID = companyId, AssetId = assetId, ScheduleId = scheduleId, Date = date.Date, Description = description, Cost = R(cost), Vendor = vendor, Status = "Done", ProjectId = projectId, CreatedAt = DateTime.UtcNow };

			// optional GL: Dr 520110 maintenance expense / Cr cash-or-payable — inherits the asset's cost center (+ project)
			if (payFromGlAccountId.HasValue && payFromGlAccountId.Value > 0 && cost > 0)
			{
				var maintAcc = await _db.Accounts.AsNoTracking().Where(a => a.CompanyID == companyId && a.Code == "520110").Select(a => (int?)a.ID).FirstOrDefaultAsync();
				if (maintAcc == null) return (false, "The maintenance expense account 520110 does not exist — run asset_maintenance.sql");
				if (payFromGlAccountId.Value == maintAcc.Value) return (false, "Invalid payment account");
				var lines = new List<JournalLineInput>
				{
					new() { AccountId = maintAcc.Value, Debit = R(cost), Credit = 0, CostCenterId = asset.CostCenterId, ProjectId = projectId, Description = $"Maintenance of asset {asset.AssetNo ?? asset.Name}" },
					new() { AccountId = payFromGlAccountId.Value, Debit = 0, Credit = R(cost), CostCenterId = asset.CostCenterId, ProjectId = projectId, Description = "Maintenance payment" },
				};
				var (ok, err, entry) = await _journals.CreateAndPostAsync(new JournalEntryInput
				{ CompanyID = companyId, EntryDate = date.Date, JournalType = "Auto", SourceType = "AssetMaintenance", Description = $"Maintenance of asset {asset.AssetNo ?? asset.Name}", Lines = lines }, userId);
				if (!ok) return (false, "Could not post the maintenance entry: " + err);
				rec.JournalEntryId = entry!.ID;
			}
			_db.MaintenanceRecords.Add(rec);

			// advance the schedule
			MaintenanceSchedule? sch = null; DateTime? dueBefore = null;
			if (scheduleId.HasValue)
			{
				sch = await _db.MaintenanceSchedules.FirstOrDefaultAsync(s => s.ID == scheduleId.Value && s.CompanyID == companyId);
				if (sch != null) { dueBefore = sch.NextDueDate; sch.LastDoneDate = date.Date; sch.NextDueDate = date.Date.AddMonths(sch.IntervalMonths <= 0 ? 1 : sch.IntervalMonths); }
			}
			await _db.SaveChangesAsync();
			// Tasks hub: the work done. On a schedule it closes that schedule's due task (credited to whoever
			// logged it) and opens the next one; outside a schedule it is a piece of work of its own.
			await CrossBuy.BL.Platform.Orchestration.FixedAssetEvents.RecordAsync(_events, _db, assetId, CrossBuy.BL.Platform.Orchestration.FixedAssetEvents.Maintained,
				new CrossBuy.BL.Platform.Orchestration.FixedAssetEventPayload { AssetNo = asset.AssetNo, AssetName = asset.Name, AssetNameEn = asset.NameEn, Amount = rec.Cost,
					ScheduleId = sch?.ID, ScheduleTitle = sch?.Title, ScheduleTitleEn = sch?.TitleEn, PreviousDue = dueBefore, NextDue = sch?.NextDueDate, ScheduleActive = sch?.IsActive ?? false },
				$"FixedAsset.Maintained:{rec.ID}");
			return (true, null);
		}

		public async Task<List<MaintenanceDueRow>> DueSoonAsync(int companyId, int daysAhead)
		{
			var cutoff = DateTime.Today.AddDays(daysAhead <= 0 ? 30 : daysAhead);
			var rows = await (from s in _db.MaintenanceSchedules.AsNoTracking()
							  join a in _db.FixedAssets.AsNoTracking() on s.AssetId equals a.ID
							  where s.CompanyID == companyId && s.IsActive && s.NextDueDate <= cutoff
							  select new { s.ID, s.AssetId, AssetName = a.Name, s.Title, s.Type, s.NextDueDate, s.EstimatedCost }).ToListAsync();
			return rows.Select(r => new MaintenanceDueRow { ScheduleId = r.ID, AssetId = r.AssetId, AssetName = r.AssetName, Title = r.Title, Type = r.Type, NextDueDate = r.NextDueDate, EstimatedCost = r.EstimatedCost, DaysLeft = (int)(r.NextDueDate.Date - DateTime.Today).TotalDays })
				.OrderBy(r => r.DaysLeft).ToList();
		}
	}
}
