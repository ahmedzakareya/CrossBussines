using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	public class FixedAssetInput
	{
		public string Name { get; set; } = "";
		public string? NameEn { get; set; }
		public int? CategoryId { get; set; }
		public DateTime AcquisitionDate { get; set; }
		public decimal Cost { get; set; }
		public decimal SalvageValue { get; set; }
		public int UsefulLifeMonths { get; set; } = 60;
		public int? CostCenterId { get; set; }
		public int FundingAccountId { get; set; }   // cash/bank/payable the asset was bought against
		public int? CostAccountId { get; set; }
		public int? AccumDepAccountId { get; set; }
		public int? DepExpenseAccountId { get; set; }
		public string? Notes { get; set; }
		// Tasks hub: who raised it. "GoodsReceipt" = a receipt capitalised it by itself (not a task of its own).
		public string? Source { get; set; }
		// Item 16. Method null: the category's method (or straight-line). Branch: where the asset stands.
		public string? Method { get; set; }
		public decimal? DecliningFactor { get; set; }
		public decimal? TotalUnits { get; set; }
		public int? BranchId { get; set; }
	}

	public interface IFixedAssetService
	{
		Task<List<AssetCategory>> GetCategoriesAsync(int companyId);
		Task<(bool ok, string? error, AssetCategory? cat)> CreateCategoryAsync(int companyId, string name, string? nameEn, int life, int costAcc, int accumAcc, int expAcc);
		Task<List<FixedAsset>> GetAssetsAsync(int companyId);
		Task<FixedAsset?> GetAssetAsync(int companyId, int id);
		Task<List<DepreciationLine>> GetAssetHistoryAsync(int assetId);
		Task<(bool ok, string? error, FixedAsset? asset)> CreateAssetAsync(int companyId, FixedAssetInput input, int? userId);
		Task<(bool ok, string? error, FixedAsset? asset)> CreateOpeningAssetAsync(int companyId, FixedAssetInput input, decimal openingAccumDep, DateTime cutoff, int? userId);
		Task<List<DepreciationRun>> GetRunsAsync(int companyId);
		Task<DepreciationRun?> GetRunAsync(int companyId, int id);
		Task<(FieldRefusal? refusal, DepreciationRun? run)> RunDepreciationAsync(int companyId, DateTime periodDate, int? userId);
		Task<(bool ok, string? error)> DisposeAssetAsync(int companyId, int assetId, DateTime date, decimal proceeds, int cashAccountId, int? userId, string? reason = null);
		decimal MonthlyDepreciation(FixedAsset a);
		// Item 16: categories with their remeasurement accounts, units of production, revaluation, impairment, transfer.
		Task<FieldRefusal?> SaveCategoryAsync(int companyId, AssetCategoryForm form);
		Task<List<FixedAssetAdjustment>> GetAdjustmentsAsync(int companyId, int assetId);
		Task<List<FixedAssetUsage>> GetUsagesAsync(int companyId, int assetId);
		Task<FieldRefusal?> SaveUsageAsync(int companyId, int assetId, DateTime month, decimal units, string? note, int? actorId);
		Task<(FieldRefusal? refusal, FixedAssetAdjustment? adjustment)> RevalueAsync(int companyId, int assetId, DateTime date, decimal fairValue, string? reason, int? actorId);
		Task<(FieldRefusal? refusal, FixedAssetAdjustment? adjustment)> ImpairAsync(int companyId, int assetId, DateTime date, decimal recoverable, string? reason, int? actorId);
		Task<(FieldRefusal? refusal, FixedAssetAdjustment? adjustment)> TransferAsync(int companyId, int assetId, DateTime date, int? toCostCenterId, int? toBranchId, string? reason, int? actorId);
		Task<List<(int id, string name)>> BranchesAsync(int companyId);
	}

	public class FixedAssetService : IFixedAssetService
	{
		private readonly CrossDbContext _context;
		private readonly IJournalEntryService _journals;
		private readonly CrossBuy.BL.Platform.IBusinessEventService? _events;   // Tasks hub (optional: hand-built instances pass none)
		public FixedAssetService(CrossDbContext context, IJournalEntryService journals, CrossBuy.BL.Platform.IBusinessEventService? events = null, ICurrencyRounding? rounding = null) { _context = context; _journals = journals; _events = events; _rounding = rounding; }
		private readonly ICurrencyRounding? _rounding;

		// The company's FUNCTIONAL currency decimals (KWD 3), set by UseCompanyAsync at the top of every
		// public method that rounds. It was a fixed 2, which cut the fils off cost, depreciation and proceeds.
		private int _dp = 2;
		private async Task UseCompanyAsync(int companyId) { if (_rounding != null) _dp = await _rounding.DecimalsAsync(companyId, null); }
		private decimal R(decimal v) => Math.Round(v, _dp, MidpointRounding.AwayFromZero);
		private static DateTime MonthEnd(DateTime d) => new DateTime(d.Year, d.Month, DateTime.DaysInMonth(d.Year, d.Month));

		// GRNI and the inventory account are CLEARING accounts: the purchase cycle and the stock writer
		// own every movement on them, and two integrity checks reconcile their balances against the
		// documents behind them. Anything posted there from outside can never be cleared and never
		// matched, so the reconciliation stays broken for good. The refusal names the account rather
		// than saying "invalid", because the person picked it on purpose and needs to know why not.
		private async Task<string?> SystemClearingRefusal(int companyId, int accountId)
		{
			var grni = await _context.ItemCategories.AsNoTracking()
				.Where(c => c.CompanyID == companyId && c.GrniAccountId != null)
				.Select(c => c.GrniAccountId!.Value).Distinct().ToListAsync();
			var inv = await _context.ItemCategories.AsNoTracking()
				.Where(c => c.CompanyID == companyId)
				.Select(c => c.InventoryAccountId).Distinct().ToListAsync();

			string? code = await _context.Accounts.AsNoTracking()
				.Where(a => a.ID == accountId && a.CompanyID == companyId).Select(a => a.Code).FirstOrDefaultAsync();

			if (grni.Contains(accountId))
				return $"Account {code} is the goods-received-not-invoiced clearing account. Only a goods receipt may credit it and only a purchase invoice may clear it, so an asset funded from it could never be matched. Choose the cash, bank or supplier account the asset was actually bought against.";
			if (inv.Contains(accountId))
				return $"Account {code} is the inventory control account, moved only by stock movements. Choose the cash, bank or supplier account the asset was actually bought against.";
			return null;
		}

		private async Task<int?> AccIdAsync(int companyId, string code) =>
			await _context.Accounts.Where(a => a.CompanyID == companyId && a.Code == code).Select(a => (int?)a.ID).FirstOrDefaultAsync();

		// create the account if missing (used for gain/loss-on-disposal accounts)
		private async Task<int> EnsureAccAsync(int companyId, string code, string ar, string en, string typeCode, string parentCode, string? cashFlow)
		{
			var existing = await AccIdAsync(companyId, code);
			if (existing != null) return existing.Value;
			var typeId = await _context.AccountTypes.Where(t => t.Code == typeCode).Select(t => t.ID).FirstOrDefaultAsync();
			var parentId = await AccIdAsync(companyId, parentCode);
			var acc = new Account
			{
				CompanyID = companyId, Code = code, Name = ar, NameEn = en,
				AccountTypeId = typeId, ParentId = parentId, IsPostable = true, IsActive = true,
				CashFlowCategory = cashFlow, CreatedAt = DateTime.UtcNow,
			};
			_context.Accounts.Add(acc);
			await _context.SaveChangesAsync();
			return acc.ID;
		}

		/// What the asset depreciates in a whole month from where it stands (see DepreciationSchedule.NextMonth): for a
		/// straight-line asset never revalued or impaired, exactly the old (cost - salvage) / life.
		public decimal MonthlyDepreciation(FixedAsset a) => DepreciationSchedule.NextMonth(a, _dp);

		public async Task<List<AssetCategory>> GetCategoriesAsync(int companyId) =>
			await _context.AssetCategories.AsNoTracking().Where(c => c.CompanyID == companyId).OrderBy(c => c.Name).ToListAsync();

		public async Task<(bool ok, string? error, AssetCategory? cat)> CreateCategoryAsync(int companyId, string name, string? nameEn, int life, int costAcc, int accumAcc, int expAcc)
		{
			if (string.IsNullOrWhiteSpace(name)) return (false, DepreciationSchedule.MsgCategoryName, null);
			var c = new AssetCategory
			{
				CompanyID = companyId, Name = name.Trim(), NameEn = nameEn, DefaultUsefulLifeMonths = life <= 0 ? 60 : life,
				CostAccountId = costAcc, AccumDepAccountId = accumAcc, DepExpenseAccountId = expAcc, IsActive = true, CreatedAt = DateTime.UtcNow,
			};
			_context.AssetCategories.Add(c);
			await _context.SaveChangesAsync();
			return (true, null, c);
		}

		public async Task<List<FixedAsset>> GetAssetsAsync(int companyId) =>
			await _context.FixedAssets.AsNoTracking().Where(a => a.CompanyID == companyId).OrderByDescending(a => a.ID).ToListAsync();

		public async Task<FixedAsset?> GetAssetAsync(int companyId, int id)
		{
			await UseCompanyAsync(companyId);   // MonthlyDepreciation(asset) is read right after, at these decimals
			return await _context.FixedAssets.AsNoTracking().FirstOrDefaultAsync(a => a.ID == id && a.CompanyID == companyId);
		}

		public async Task<List<DepreciationLine>> GetAssetHistoryAsync(int assetId) =>
			// with its run, so the history shows the month each line depreciated (it showed a row number)
			await _context.DepreciationLines.AsNoTracking().Include(l => l.Run)
				.Where(l => l.FixedAssetId == assetId)
				.OrderBy(l => l.Run!.PeriodDate).ThenBy(l => l.ID)
				.ToListAsync();

		public async Task<(bool ok, string? error, FixedAsset? asset)> CreateAssetAsync(int companyId, FixedAssetInput input, int? userId)
		{
			await UseCompanyAsync(companyId);
			AssetCategory? cat = input.CategoryId.HasValue
				? await _context.AssetCategories.FirstOrDefaultAsync(c => c.ID == input.CategoryId && c.CompanyID == companyId) : null;
			// no method named: the category's (and its factor), else straight-line
			DepreciationSchedule.ResolveMethod(input, cat);
			var refusal = DepreciationSchedule.CheckAsset(input);
			if (refusal != null) return (false, refusal.Message, null);
			if (input.BranchId.HasValue && !await _context.Branches.AnyAsync(b => b.ID == input.BranchId && b.CompanyID == companyId))
				return (false, MsgBranch, null);

			var costAcc = input.CostAccountId ?? cat?.CostAccountId ?? await AccIdAsync(companyId, "1201") ?? 0;
			var accumAcc = input.AccumDepAccountId ?? cat?.AccumDepAccountId ?? await AccIdAsync(companyId, "1202") ?? 0;
			var expAcc = input.DepExpenseAccountId ?? cat?.DepExpenseAccountId ?? await AccIdAsync(companyId, "520103") ?? 0;
			if (costAcc == 0 || accumAcc == 0 || expAcc == 0) return (false, "The fixed-asset accounts are not configured in the chart of accounts", null);
			if (input.FundingAccountId <= 0) return (false, "Choose the funding account (cash/bank/supplier)", null);
			{
				var __clearingErr = await SystemClearingRefusal(companyId, input.FundingAccountId);
				if (__clearingErr != null) return (false, __clearingErr, null);
			}

			var asset = new FixedAsset
			{
				CompanyID = companyId, Name = input.Name.Trim(), NameEn = input.NameEn, CategoryId = input.CategoryId,
				AcquisitionDate = input.AcquisitionDate.Date, Cost = R(input.Cost), SalvageValue = R(input.SalvageValue),
				UsefulLifeMonths = input.UsefulLifeMonths, DepreciationMethod = input.Method,
				DecliningFactor = input.Method == FixedAssetMethods.DecliningBalance ? input.DecliningFactor : null,
				TotalUnits = input.Method == FixedAssetMethods.UnitsOfProduction ? input.TotalUnits : null,
				// an asset recorded from now on depreciates its first month only from the day it was acquired
				ProrationBasis = ProrationBases.Daily, BranchId = input.BranchId,
				CostCenterId = input.CostCenterId, AccumulatedDepreciation = 0, Status = "Active",
				Notes = input.Notes, CreatedAt = DateTime.UtcNow,
			};
			_context.FixedAssets.Add(asset);
			await _context.SaveChangesAsync();
			asset.AssetNo = $"FA-{asset.AcquisitionDate:yyyy}-{asset.ID:D4}";
			await _context.SaveChangesAsync();

			// acquisition journal: Dr asset cost / Cr funding (cash/bank/payable)
			var (ok, err, entry) = await _journals.CreateAndPostAsync(new JournalEntryInput
			{
				CompanyID = companyId, EntryDate = asset.AcquisitionDate, JournalType = "Auto", SourceType = "FixedAsset", SourceId = asset.ID, BranchId = asset.BranchId,
				Description = $"اقتناء أصل ثابت {asset.AssetNo} - {asset.Name}", DescriptionEn = $"Acquisition {asset.AssetNo}",
				Lines = new List<JournalLineInput>
				{
					new() { AccountId = costAcc, Debit = asset.Cost, Credit = 0, CostCenterId = asset.CostCenterId, Description = "تكلفة الأصل" },
					new() { AccountId = input.FundingAccountId, Debit = 0, Credit = asset.Cost, Description = "Payment for the asset" },
				},
			}, userId);
			if (!ok)
			{
				_context.FixedAssets.Remove(asset);
				await _context.SaveChangesAsync();
				return (false, err, null);
			}
			asset.AcquisitionJournalEntryId = entry!.ID;
			await _context.SaveChangesAsync();
			await CrossBuy.BL.Platform.Orchestration.FixedAssetEvents.RecordAsync(_events, _context, asset.ID, CrossBuy.BL.Platform.Orchestration.FixedAssetEvents.Acquired,
				new CrossBuy.BL.Platform.Orchestration.FixedAssetEventPayload { AssetNo = asset.AssetNo, AssetName = asset.Name, AssetNameEn = asset.NameEn, Amount = asset.Cost, Source = input.Source },
				$"FixedAsset.Acquired:{asset.ID}");
			return (true, null, asset);
		}

		// Opening fixed asset (Go-Live): records the asset with its pre-existing accumulated depreciation
		// up to the cutoff, so future RunDepreciation continues on the REMAINING life (not from zero).
		// Entry: Dr Asset Cost (1201) / Cr Accumulated Depreciation (1202) [= accum] / Cr Opening Balance Equity (3301) [= NBV].
		public async Task<(bool ok, string? error, FixedAsset? asset)> CreateOpeningAssetAsync(int companyId, FixedAssetInput input, decimal openingAccumDep, DateTime cutoff, int? userId)
		{
			await UseCompanyAsync(companyId);
			if (string.IsNullOrWhiteSpace(input.Name)) return (false, "Asset name is required", null);
			if (input.Cost <= 0) return (false, "The cost must be greater than zero", null);
			if (input.SalvageValue < 0 || input.SalvageValue >= input.Cost) return (false, "The salvage value must be between zero and less than the cost", null);
			if (input.UsefulLifeMonths <= 0) return (false, "The useful life must be greater than zero", null);
			if (openingAccumDep < 0 || openingAccumDep > R(input.Cost - input.SalvageValue)) return (false, "The opening accumulated depreciation must be between zero and (cost - salvage)", null);

			AssetCategory? cat = input.CategoryId.HasValue
				? await _context.AssetCategories.FirstOrDefaultAsync(c => c.ID == input.CategoryId && c.CompanyID == companyId) : null;
			var costAcc = input.CostAccountId ?? cat?.CostAccountId ?? await AccIdAsync(companyId, "1201") ?? 0;
			var accumAcc = input.AccumDepAccountId ?? cat?.AccumDepAccountId ?? await AccIdAsync(companyId, "1202") ?? 0;
			var expAcc = input.DepExpenseAccountId ?? cat?.DepExpenseAccountId ?? await AccIdAsync(companyId, "520103") ?? 0;
			if (costAcc == 0 || accumAcc == 0 || expAcc == 0) return (false, "The fixed-asset accounts are not configured", null);
			var obe = await AccIdAsync(companyId, "3301");
			if (obe == null) return (false, "The opening-balance account (3301) does not exist", null);
			// The cost centre is the one the user chose. It used to fall back to the company's first cost centre,
			// which charged an asset's depreciation to a department picked by row order.
			var cc = input.CostCenterId;

			decimal cost = R(input.Cost), accum = R(openingAccumDep), nbv = R(cost - accum);
			var asset = new FixedAsset
			{
				CompanyID = companyId, Name = input.Name.Trim(), NameEn = input.NameEn, CategoryId = input.CategoryId,
				AcquisitionDate = input.AcquisitionDate.Date, Cost = cost, SalvageValue = R(input.SalvageValue),
				UsefulLifeMonths = input.UsefulLifeMonths, DepreciationMethod = "StraightLine",
				CostAccountId = costAcc, AccumDepAccountId = accumAcc, DepExpenseAccountId = expAcc,
				CostCenterId = cc, AccumulatedDepreciation = accum, LastDepreciationDate = MonthEnd(cutoff),
				Status = nbv <= R(input.SalvageValue) ? "FullyDepreciated" : "Active",
				Notes = input.Notes, CreatedAt = DateTime.UtcNow,
			};
			_context.FixedAssets.Add(asset);
			await _context.SaveChangesAsync();
			asset.AssetNo = $"FA-{asset.AcquisitionDate:yyyy}-{asset.ID:D4}";
			await _context.SaveChangesAsync();

			var lines = new List<JournalLineInput> { new() { AccountId = costAcc, Debit = cost, Credit = 0, CostCenterId = cc, Description = "Opening asset cost" } };
			if (accum > 0) lines.Add(new() { AccountId = accumAcc, Debit = 0, Credit = accum, CostCenterId = cc, Description = "Opening accumulated depreciation" });
			if (nbv > 0) lines.Add(new() { AccountId = obe.Value, Debit = 0, Credit = nbv, Description = "رصيد افتتاحي - أصل" });

			var (ok, err, entry) = await _journals.CreateAndPostAsync(new JournalEntryInput
			{ CompanyID = companyId, EntryDate = cutoff, JournalType = "Opening", SourceType = "OpeningAsset", SourceId = asset.ID, BranchId = asset.BranchId, Description = $"أصل ثابت افتتاحي {asset.AssetNo}", DescriptionEn = $"Opening asset {asset.AssetNo}", Lines = lines }, userId);
			if (!ok) { _context.FixedAssets.Remove(asset); await _context.SaveChangesAsync(); return (false, err, null); }
			asset.AcquisitionJournalEntryId = entry!.ID;
			await _context.SaveChangesAsync();
			return (true, null, asset);
		}

		public async Task<List<DepreciationRun>> GetRunsAsync(int companyId) =>
			await _context.DepreciationRuns.AsNoTracking().Where(r => r.CompanyID == companyId).OrderByDescending(r => r.PeriodDate).ToListAsync();

		public async Task<DepreciationRun?> GetRunAsync(int companyId, int id) =>
			await _context.DepreciationRuns.AsNoTracking().Include(r => r.Lines).FirstOrDefaultAsync(r => r.ID == id && r.CompanyID == companyId);

		// =====================================================================================
		// THE DEPRECIATION RUN — one transaction, and no month is ever skipped.
		//
		// It used to raise each asset's AccumulatedDepreciation and LastDepreciationDate and SAVE them
		// before posting the journal. When the journal then failed (a closed period, a missing cost
		// centre), only the run rows were removed: the register kept depreciation the ledger never got,
		// and because LastDepreciationDate already said "done", that month was skipped forever.
		//
		// Now the asset updates, the run, its lines, the journal and the business event share ONE
		// transaction. And each asset is depreciated for EVERY month due since its last depreciated
		// month (or its acquisition month), so a month nobody ran is caught up on the next run, in the
		// open, with the month count on the line — instead of vanishing.
		// =====================================================================================
		public async Task<(FieldRefusal? refusal, DepreciationRun? run)> RunDepreciationAsync(int companyId, DateTime periodDate, int? userId)
		{
			await UseCompanyAsync(companyId);
			var period = MonthEnd(periodDate);
			await using var tx = await ScopedTx.BeginOrJoinAsync(_context);
			// item 21: every change this run saves (the assets' accumulated depreciation, their journal) is logged as the
			// run's, not as a person's edit — the change log keeps them, tagged, so a reader can filter them out.
			using var auditSource = AccountingAuditSource.Use(_context, "depreciation-run");

			var exists = await _context.DepreciationRuns.AnyAsync(r => r.CompanyID == companyId && r.PeriodDate == period && r.Status == "Posted");
			if (exists) return (new("periodDate", MsgRunExists, period.ToString("yyyy/MM", System.Globalization.CultureInfo.InvariantCulture)), null);

			var assets = await _context.FixedAssets
				.Where(a => a.CompanyID == companyId && a.Status == "Active" && a.AcquisitionDate <= period)
				.ToListAsync();
			if (assets.Count == 0) return (new("periodDate", MsgRunNoAssets), null);

			// No cost centre is ever guessed. An asset without one posts its expense without one; if the
			// expense account demands a cost centre the run refuses and names the asset to fix.
			var expAccIds = assets.Select(a => a.DepExpenseAccountId).Distinct().ToList();
			var needsCc = await _context.Accounts.AsNoTracking()
				.Where(x => x.CompanyID == companyId && expAccIds.Contains(x.ID) && x.RequireCostCenter)
				.Select(x => x.ID).ToListAsync();

			var run = new DepreciationRun { CompanyID = companyId, PeriodDate = period, RunDate = DateTime.UtcNow.Date, Status = "Posted", CreatedAt = DateTime.UtcNow };
			var jlines = new List<JournalLineInput>();
			decimal total = 0; int count = 0;
			// units of production depreciates on the units recorded for each month
			var unitAssets = assets.Where(a => a.DepreciationMethod == FixedAssetMethods.UnitsOfProduction).Select(a => a.ID).ToList();
			var usages = unitAssets.Count == 0 ? new List<FixedAssetUsage>() : await _context.FixedAssetUsages.AsNoTracking()
				.Where(u => u.CompanyID == companyId && unitAssets.Contains(u.FixedAssetId) && u.PeriodDate <= period).ToListAsync();

			foreach (var a in assets)
			{
				int months = MonthsDue(a, period);
				if (months <= 0) continue;   // already depreciated through this month
				if (R(DepreciationSchedule.Carrying(a) - Math.Min(a.SalvageValue, DepreciationSchedule.Carrying(a))) <= 0) { a.Status = "FullyDepreciated"; continue; }
				var units = usages.Where(u => u.FixedAssetId == a.ID).ToDictionary(u => u.PeriodDate.Date, u => u.Units);
				var schedule = DepreciationSchedule.Compute(a, period, units, _dp);
				var amount = R(schedule.Sum(m => m.Amount));
				if (amount <= 0) continue;   // nothing owed yet (units of production: no units recorded): the months stay open

				if (a.CostCenterId == null && needsCc.Contains(a.DepExpenseAccountId))
					return (new("", MsgRunNoCostCentre, a.AssetNo), null);

				a.AccumulatedDepreciation = R(a.AccumulatedDepreciation + amount);
				a.UnitsUsed += schedule.Sum(m => m.Units);
				// units of production closes only the months that had units, so a month recorded late is still taken next run
				a.LastDepreciationDate = a.DepreciationMethod == FixedAssetMethods.UnitsOfProduction
					? schedule.Where(m => m.Units > 0).Max(m => m.MonthEnd) : period;
				var carrying = DepreciationSchedule.Carrying(a);
				if (R(carrying - Math.Min(a.SalvageValue, carrying)) <= 0) a.Status = "FullyDepreciated";

				var what = months == 1 ? "" : $" ({months} months, catching up missed months)";
				run.Lines.Add(new DepreciationLine { FixedAssetId = a.ID, Amount = amount, AccumulatedAfter = a.AccumulatedDepreciation, NetBookValueAfter = R(carrying) });
				jlines.Add(new JournalLineInput { AccountId = a.DepExpenseAccountId, Debit = amount, Credit = 0, CostCenterId = a.CostCenterId, BranchId = a.BranchId, Description = $"Depreciation of {a.AssetNo}{what}" });
				jlines.Add(new JournalLineInput { AccountId = a.AccumDepAccountId, Debit = 0, Credit = amount, BranchId = a.BranchId, Description = $"Accumulated depreciation of {a.AssetNo}{what}" });
				total += amount; count++;
			}

			if (count == 0)
			{
				await _context.SaveChangesAsync();  // persist any FullyDepreciated status changes
				await tx.CommitAsync();
				return (new("periodDate", MsgRunNoAmounts), null);
			}

			run.TotalAmount = R(total); run.AssetCount = count;
			_context.DepreciationRuns.Add(run);
			await _context.SaveChangesAsync();

			var (ok, err, entry) = await _journals.CreateAndPostAsync(new JournalEntryInput
			{
				CompanyID = companyId, EntryDate = period, JournalType = "Auto", SourceType = "Depreciation", SourceId = run.ID,
				Description = $"إهلاك شهر {period.ToString("yyyy/MM", System.Globalization.CultureInfo.InvariantCulture)}", DescriptionEn = $"Depreciation {period.ToString("yyyy/MM", System.Globalization.CultureInfo.InvariantCulture)}", Lines = jlines,
			}, userId);
			if (!ok)
			{
				// Undoes the asset updates, the run and its lines together, and clears the tracker so no
				// half-applied asset is written by a later save in this request.
				await tx.RollbackAsync();
				return (new("", err ?? ""), null);   // the journal's own refusal: a resource key where it is one, shown through the same localizer
			}
			run.JournalEntryId = entry!.ID;
			await _context.SaveChangesAsync();
			if (_events != null)
			{
				// Inside the same transaction, immediately before the commit (ADR-001).
				await _events.RecordAsync(new CrossBuy.Models.Platform.BusinessEventRecord
				{
					EntityCode = CrossBuy.BL.Platform.EntityRegistry.JournalEntry, EntityId = entry.ID,
					EventType = CrossBuy.BL.Platform.JournalEntryEvents.DepreciationPosted,
					PayloadVersion = CrossBuy.Models.Platform.DepreciationRunPayload.Version,
					Visibility = CrossBuy.Models.Platform.BusinessEventVisibility.Confidential,
					DedupKey = $"JournalEntry.DepreciationPosted:{entry.ID}",
					Payload = new CrossBuy.Models.Platform.DepreciationRunPayload { Period = period.ToString("yyyy-MM"), Assets = count, Total = run.TotalAmount, JournalNumber = entry.EntryNo },
				});
			}
			await tx.CommitAsync();
			return (null, run);
		}

		/// How many months of depreciation an asset owes through <paramref name="period"/>: every month
		/// after the last one it was depreciated for, or — never depreciated — from its acquisition month.
		/// Zero when it is already depreciated through that month.
		public static int MonthsDue(FixedAsset a, DateTime period)
		{
			var first = a.LastDepreciationDate.HasValue
				? MonthEnd(a.LastDepreciationDate.Value).AddDays(1)
				: new DateTime(a.AcquisitionDate.Year, a.AcquisitionDate.Month, 1);
			return (period.Year - first.Year) * 12 + period.Month - first.Month + 1;
		}

		public async Task<(bool ok, string? error)> DisposeAssetAsync(int companyId, int assetId, DateTime date, decimal proceeds, int cashAccountId, int? userId, string? reason = null)
		{
			await UseCompanyAsync(companyId);
			// One transaction: the journal, the asset, its adjustment row and its events stand or fall together.
			await using var tx = await ScopedTx.BeginOrJoinAsync(_context);
			var a = await _context.FixedAssets.FirstOrDefaultAsync(x => x.ID == assetId && x.CompanyID == companyId);
			if (a == null) return (false, "Asset not found");
			if (a.Status == "Disposed") return (false, "The asset has already been disposed of");
			if (proceeds < 0) return (false, "The sale value cannot be negative");
			if (date.Date < a.AcquisitionDate) return (false, MsgBeforeAcquired);
			AssetCategory? cat = a.CategoryId.HasValue ? await _context.AssetCategories.AsNoTracking().FirstOrDefaultAsync(c => c.ID == a.CategoryId && c.CompanyID == companyId) : null;
			if (a.AccumulatedImpairment > 0 && cat?.AccumImpairmentAccountId == null) return (false, MsgNoAccumImpairment);

			var jlines = new List<JournalLineInput>();
			// Daily proration: the asset depreciates up to the disposal date (the last month only for its days) before it
			// leaves the books. An asset on whole months keeps the old rule and is derecognised where it stands.
			decimal lastDep = 0;
			if (a.ProrationBasis == ProrationBases.Daily && (a.LastDepreciationDate == null || a.LastDepreciationDate < date.Date))
			{
				var units = a.DepreciationMethod == FixedAssetMethods.UnitsOfProduction
					? await _context.FixedAssetUsages.AsNoTracking().Where(u => u.FixedAssetId == a.ID && u.CompanyID == companyId && u.PeriodDate <= DepreciationSchedule.MonthEnd(date))
						.ToDictionaryAsync(u => u.PeriodDate.Date, u => u.Units)
					: null;
				var schedule = DepreciationSchedule.Compute(a, date, units, _dp, date.Date);
				lastDep = R(schedule.Sum(m => m.Amount));
				if (lastDep > 0)
				{
					jlines.Add(new JournalLineInput { AccountId = a.DepExpenseAccountId, Debit = lastDep, Credit = 0, CostCenterId = a.CostCenterId, Description = $"Depreciation of {a.AssetNo} up to its disposal" });
					jlines.Add(new JournalLineInput { AccountId = a.AccumDepAccountId, Debit = 0, Credit = lastDep, Description = $"Accumulated depreciation of {a.AssetNo} up to its disposal" });
					a.AccumulatedDepreciation = R(a.AccumulatedDepreciation + lastDep);
					a.UnitsUsed += schedule.Sum(m => m.Units);
				}
				a.LastDepreciationDate = date.Date;
			}

			var nbv = R(a.Cost - a.AccumulatedDepreciation - a.AccumulatedImpairment);
			// remove accumulated impairment
			if (a.AccumulatedImpairment > 0)
				jlines.Add(new JournalLineInput { AccountId = cat!.AccumImpairmentAccountId!.Value, Debit = a.AccumulatedImpairment, Credit = 0, Description = "Reversal of accumulated impairment" });
			// remove accumulated depreciation
			if (a.AccumulatedDepreciation > 0)
				jlines.Add(new JournalLineInput { AccountId = a.AccumDepAccountId, Debit = a.AccumulatedDepreciation, Credit = 0, Description = "Reversal of accumulated depreciation" });
			// proceeds received
			if (proceeds > 0)
				jlines.Add(new JournalLineInput { AccountId = cashAccountId, Debit = R(proceeds), Credit = 0, Description = "Proceeds from the sale of an asset" });
			// remove asset cost
			jlines.Add(new JournalLineInput { AccountId = a.CostAccountId, Debit = 0, Credit = a.Cost, Description = "Derecognition of the asset cost" });

			var diff = R(nbv - proceeds);   // >0 loss, <0 gain
			if (diff > 0)
			{
				var lossAcc = await EnsureAccAsync(companyId, "5901", "خسائر بيع أصول ثابتة", "Loss on Asset Disposal", "EXP", "5", "Investing");
				jlines.Add(new JournalLineInput { AccountId = lossAcc, Debit = diff, Credit = 0, Description = "Loss on the sale of an asset" });
			}
			else if (diff < 0)
			{
				var gainAcc = await EnsureAccAsync(companyId, "4901", "أرباح بيع أصول ثابتة", "Gain on Asset Disposal", "REV", "4", "Investing");
				jlines.Add(new JournalLineInput { AccountId = gainAcc, Debit = 0, Credit = -diff, Description = "Gain on the sale of an asset" });
			}

			var (ok, err, entry) = await _journals.CreateAndPostAsync(new JournalEntryInput
			{
				CompanyID = companyId, EntryDate = date.Date, JournalType = "Auto", SourceType = "FixedAssetDisposal", SourceId = a.ID, BranchId = a.BranchId,
				Description = $"استبعاد أصل {a.AssetNo} - {a.Name}", DescriptionEn = $"Disposal {a.AssetNo}", Lines = jlines,
			}, userId);
			if (!ok) { await tx.RollbackAsync(); return (false, err); }

			a.Status = "Disposed"; a.DisposalDate = date.Date; a.DisposalProceeds = R(proceeds); a.DisposalJournalEntryId = entry!.ID;
			if (userId is > 0)
				_context.FixedAssetAdjustments.Add(new FixedAssetAdjustment
				{
					CompanyID = companyId, FixedAssetId = a.ID, Kind = FixedAssetAdjustmentKinds.Disposal, EffectiveDate = date.Date,
					CarryingBefore = Math.Max(0, nbv), CarryingAfter = 0, Amount = R(proceeds), ToProfitOrLoss = R(proceeds - nbv), Depreciation = lastDep,
					FromCostCenterId = a.CostCenterId, FromBranchId = a.BranchId, JournalEntryId = entry.ID,
					Reason = string.IsNullOrWhiteSpace(reason) ? "Disposal" : reason.Trim()[..Math.Min(400, reason.Trim().Length)],
					CreatedBy = userId.Value, CreatedAt = DateTime.UtcNow,
				});
			await _context.SaveChangesAsync();
			await CrossBuy.BL.Platform.Orchestration.FixedAssetEvents.RecordAsync(_events, _context, a.ID, CrossBuy.BL.Platform.Orchestration.FixedAssetEvents.Disposed,
				new CrossBuy.BL.Platform.Orchestration.FixedAssetEventPayload { AssetNo = a.AssetNo, AssetName = a.Name, AssetNameEn = a.NameEn, Amount = R(proceeds) },
				$"FixedAsset.Disposed:{a.ID}");
			// its maintenance schedules end with it: their due tasks close as not-work
			var live = await _context.MaintenanceSchedules.Where(s => s.CompanyID == companyId && s.AssetId == a.ID && s.IsActive).ToListAsync();
			foreach (var s in live)
			{
				s.IsActive = false;
				await _context.SaveChangesAsync();
				await CrossBuy.BL.Platform.Orchestration.FixedAssetEvents.RecordAsync(_events, _context, a.ID, CrossBuy.BL.Platform.Orchestration.FixedAssetEvents.MaintenanceScheduled,
					new CrossBuy.BL.Platform.Orchestration.FixedAssetEventPayload { AssetNo = a.AssetNo, AssetName = a.Name, AssetNameEn = a.NameEn, ScheduleId = s.ID, ScheduleTitle = s.Title, PreviousDue = s.NextDueDate, NextDue = s.NextDueDate, ScheduleActive = false },
					$"FixedAsset.MaintenanceScheduled:{s.ID}:stop:{a.ID}");
			}
			await tx.CommitAsync();
			return (true, null);
		}

		// =====================================================================================
		// ITEM 16: categories, units of production, revaluation, impairment, transfer.
		// Each refusal names its field (FieldRefusal.Field) and is a SharedResources key; the controller shows it in red under
		// that field. Revaluation, impairment and transfer run in ONE transaction with their journal and their adjustment
		// row, and only on an asset whose depreciation is up to date, so the remeasurement starts from the right figure.
		// =====================================================================================

		public const string MsgNoActor = "The person saving this could not be identified. Sign in again.";
		public const string MsgNotFound = "Asset not found";
		public const string MsgDisposed = "The asset has been disposed of";
		public const string MsgBranch = "The branch was not found";
		public const string MsgCostCenter = "The cost centre was not found";
		public const string MsgBeforeAcquired = "The date is before the asset was acquired";
		public const string MsgFuture = "The date cannot be in the future";
		public const string MsgDepreciationBehind = "Run depreciation through {0} first";
		public const string MsgDepreciationAhead = "Depreciation has already been run through {0}. Date it in that month or later.";
		public const string MsgLaterAdjustment = "This asset already has a later adjustment, on {0}";
		public const string MsgReason = "Enter the reason";
		public const string MsgNoCategory = "Put the asset in a category that names its remeasurement accounts first";
		public const string MsgNoCategoryAccounts = "The category {0} does not name its remeasurement accounts. Set them under asset categories.";
		public const string MsgNoAccumImpairment = "The asset carries an impairment but its category names no accumulated impairment account";
		public const string MsgFairValue = "Enter the fair value: zero or more";
		public const string MsgFairSame = "The fair value equals the carrying amount ({0}): there is nothing to post";
		public const string MsgRecoverable = "The recoverable amount must be zero or more and less than the carrying amount ({0})";
		public const string MsgTransferNothing = "Choose another cost centre or another branch";
		public const string MsgUnitsMethod = "Only a units-of-production asset records units";
		public const string MsgUsageUnits = "Enter the units: zero or more";
		public const string MsgUsageMonth = "This month has already been depreciated: its units can no longer change";
		public const string MsgUsageFuture = "Units can be recorded only for this month or an earlier one";
		public const string MsgUsageBeforeAcquired = "The month is before the asset was acquired";
		public const string MsgAccount = "The account was not found";
		// sg57: the monthly run's refusals, as resource keys with their values apart (shown red under the month field)
		public const string MsgRunExists = "Depreciation for this period ({0}) has already been calculated";
		public const string MsgRunNoAssets = "There are no depreciable assets in this period";
		public const string MsgRunNoAmounts = "There are no depreciation amounts to calculate in this period";
		public const string MsgRunNoCostCentre = "Asset {0} has no cost centre, and its depreciation expense account requires one. Set the asset's cost centre and run again.";

		public async Task<List<(int id, string name)>> BranchesAsync(int companyId) =>
			(await _context.Branches.AsNoTracking().Where(b => b.CompanyID == companyId).OrderBy(b => b.Name).Select(b => new { b.ID, b.Name, b.NameAr }).ToListAsync())
			// Branches is the inverted table: Name holds the English name and NameAr the Arabic one
			.Select(b => (b.ID, DisplayName.Of(b.NameAr, b.Name))).ToList();

		public async Task<List<FixedAssetAdjustment>> GetAdjustmentsAsync(int companyId, int assetId) =>
			await _context.FixedAssetAdjustments.AsNoTracking().Where(x => x.CompanyID == companyId && x.FixedAssetId == assetId)
				.OrderByDescending(x => x.EffectiveDate).ThenByDescending(x => x.ID).ToListAsync();

		public async Task<List<FixedAssetUsage>> GetUsagesAsync(int companyId, int assetId) =>
			await _context.FixedAssetUsages.AsNoTracking().Where(x => x.CompanyID == companyId && x.FixedAssetId == assetId)
				.OrderByDescending(x => x.PeriodDate).ToListAsync();

		public async Task<FieldRefusal?> SaveCategoryAsync(int companyId, AssetCategoryForm f)
		{
			var refusal = DepreciationSchedule.CheckCategory(f);
			if (refusal != null) return refusal;
			// every account named must be one of this company's
			foreach (var (field, id) in new (string, int?)[] { ("costAccountId", f.CostAccountId), ("accumDepAccountId", f.AccumDepAccountId), ("depExpenseAccountId", f.DepExpenseAccountId),
				("revaluationSurplusAccountId", f.RevaluationSurplusAccountId), ("impairmentLossAccountId", f.ImpairmentLossAccountId), ("accumImpairmentAccountId", f.AccumImpairmentAccountId) })
				if (id is > 0 && !await _context.Accounts.AnyAsync(a => a.ID == id && a.CompanyID == companyId)) return new(field, MsgAccount);
			AssetCategory c;
			if (f.Id > 0)
			{
				var found = await _context.AssetCategories.FirstOrDefaultAsync(x => x.ID == f.Id && x.CompanyID == companyId);
				if (found == null) return new("name", MsgNotFound);
				c = found;
			}
			else { c = new AssetCategory { CompanyID = companyId, CreatedAt = DateTime.UtcNow }; _context.AssetCategories.Add(c); }
			c.Name = f.Name!.Trim(); c.NameEn = string.IsNullOrWhiteSpace(f.NameEn) ? null : f.NameEn.Trim();
			c.DefaultUsefulLifeMonths = f.DefaultUsefulLifeMonths; c.DepreciationMethod = f.DepreciationMethod!;
			c.DecliningFactor = f.DepreciationMethod == FixedAssetMethods.DecliningBalance ? (f.DecliningFactor ?? DepreciationSchedule.DefaultDecliningFactor) : f.DecliningFactor;
			c.CostAccountId = f.CostAccountId; c.AccumDepAccountId = f.AccumDepAccountId; c.DepExpenseAccountId = f.DepExpenseAccountId;
			c.RevaluationSurplusAccountId = f.RevaluationSurplusAccountId is > 0 ? f.RevaluationSurplusAccountId : null;
			c.ImpairmentLossAccountId = f.ImpairmentLossAccountId is > 0 ? f.ImpairmentLossAccountId : null;
			c.AccumImpairmentAccountId = f.AccumImpairmentAccountId is > 0 ? f.AccumImpairmentAccountId : null;
			c.IsActive = f.IsActive;
			await _context.SaveChangesAsync();
			return null;
		}

		public async Task<FieldRefusal?> SaveUsageAsync(int companyId, int assetId, DateTime month, decimal units, string? note, int? actorId)
		{
			if (actorId is not > 0) return new("", MsgNoActor);
			if (units < 0) return new("units", MsgUsageUnits);
			var a = await _context.FixedAssets.AsNoTracking().FirstOrDefaultAsync(x => x.ID == assetId && x.CompanyID == companyId);
			if (a == null) return new("", MsgNotFound);
			if (a.Status == "Disposed") return new("", MsgDisposed);
			if (a.DepreciationMethod != FixedAssetMethods.UnitsOfProduction) return new("", MsgUnitsMethod);
			var me = DepreciationSchedule.MonthEnd(month);
			if (me < DepreciationSchedule.MonthEnd(a.AcquisitionDate)) return new("month", MsgUsageBeforeAcquired);
			if (me > DepreciationSchedule.MonthEnd(DateTime.Today)) return new("month", MsgUsageFuture);
			if (a.LastDepreciationDate.HasValue && me <= a.LastDepreciationDate.Value.Date) return new("month", MsgUsageMonth);
			var row = await _context.FixedAssetUsages.FirstOrDefaultAsync(u => u.FixedAssetId == assetId && u.CompanyID == companyId && u.PeriodDate == me);
			if (row == null) { row = new FixedAssetUsage { CompanyID = companyId, FixedAssetId = assetId, PeriodDate = me }; _context.FixedAssetUsages.Add(row); }
			row.Units = Math.Round(units, 4, MidpointRounding.AwayFromZero);
			row.Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim()[..Math.Min(200, note.Trim().Length)];
			row.UpdatedBy = actorId.Value; row.UpdatedAt = DateTime.UtcNow;
			await _context.SaveChangesAsync();
			return null;
		}

		/// Revaluation, impairment and transfer start from an asset that is up to date: depreciated through the month
		/// before the date (units of production: no recorded month left waiting), not depreciated past the date's month,
		/// and with no later adjustment, so adjustments stay in date order.
		private async Task<FieldRefusal?> RemeasureGateAsync(FixedAsset a, DateTime date)
		{
			if (a.Status == "Disposed") return new("", MsgDisposed);
			if (date.Date < a.AcquisitionDate) return new("date", MsgBeforeAcquired);
			if (date.Date > DateTime.Today) return new("date", MsgFuture);
			var monthEnd = DepreciationSchedule.MonthEnd(date);
			if (a.LastDepreciationDate.HasValue && a.LastDepreciationDate.Value.Date > monthEnd)
				return new("date", MsgDepreciationAhead, a.LastDepreciationDate.Value.ToString("yyyy/MM", System.Globalization.CultureInfo.InvariantCulture));
			var prev = new DateTime(date.Year, date.Month, 1).AddDays(-1);
			if (a.AcquisitionDate <= prev && a.Status == "Active")
			{
				if (a.DepreciationMethod == FixedAssetMethods.UnitsOfProduction)
				{
					var since = a.LastDepreciationDate ?? DateTime.MinValue;
					if (await _context.FixedAssetUsages.AnyAsync(u => u.FixedAssetId == a.ID && u.PeriodDate > since && u.PeriodDate <= prev && u.Units > 0))
						return new("date", MsgDepreciationBehind, prev.ToString("yyyy/MM", System.Globalization.CultureInfo.InvariantCulture));
				}
				else if (a.LastDepreciationDate == null || a.LastDepreciationDate.Value.Date < prev)
					return new("date", MsgDepreciationBehind, prev.ToString("yyyy/MM", System.Globalization.CultureInfo.InvariantCulture));
			}
			var later = await _context.FixedAssetAdjustments.Where(x => x.FixedAssetId == a.ID && x.EffectiveDate > date.Date)
				.OrderByDescending(x => x.EffectiveDate).Select(x => (DateTime?)x.EffectiveDate).FirstOrDefaultAsync();
			if (later.HasValue) return new("date", MsgLaterAdjustment, later.Value.ToString("yyyy/MM/dd", System.Globalization.CultureInfo.InvariantCulture));
			return null;
		}

		private async Task<(FieldRefusal? refusal, AssetCategory? cat)> RemeasureCategoryAsync(FixedAsset a)
		{
			if (a.CategoryId == null) return (new("", MsgNoCategory), null);
			var cat = await _context.AssetCategories.AsNoTracking().FirstOrDefaultAsync(c => c.ID == a.CategoryId && c.CompanyID == a.CompanyID);
			if (cat == null) return (new("", MsgNoCategory), null);
			if (cat.RevaluationSurplusAccountId == null || cat.ImpairmentLossAccountId == null || cat.AccumImpairmentAccountId == null)
				return (new("", MsgNoCategoryAccounts, DisplayName.Of(cat.Name, cat.NameEn)), null);
			return (null, cat);
		}

		private static string? Reason(string? r) => string.IsNullOrWhiteSpace(r) ? null : r.Trim()[..Math.Min(400, r.Trim().Length)];

		public async Task<(FieldRefusal? refusal, FixedAssetAdjustment? adjustment)> RevalueAsync(int companyId, int assetId, DateTime date, decimal fairValue, string? reason, int? actorId)
		{
			await UseCompanyAsync(companyId);
			if (actorId is not > 0) return (new("", MsgNoActor), null);
			if (fairValue < 0) return (new("fairValue", MsgFairValue), null);
			var why = Reason(reason);
			if (why == null) return (new("reason", MsgReason), null);
			await using var tx = await ScopedTx.BeginOrJoinAsync(_context);
			var a = await _context.FixedAssets.FirstOrDefaultAsync(x => x.ID == assetId && x.CompanyID == companyId);
			if (a == null) return (new("", MsgNotFound), null);
			var gate = await RemeasureGateAsync(a, date);
			if (gate != null) return (gate, null);
			var (catRefusal, cat) = await RemeasureCategoryAsync(a);
			if (catRefusal != null) return (catRefusal, null);
			var plan = DepreciationSchedule.Revaluation(a, cat!, fairValue, _dp);
			if (plan.CarryingAfter == plan.CarryingBefore) return (new("fairValue", MsgFairSame, plan.CarryingBefore), null);
			var (ok, err, entry) = await _journals.CreateAndPostAsync(new JournalEntryInput
			{
				CompanyID = companyId, EntryDate = date.Date, JournalType = "Auto", SourceType = "FixedAssetRevaluation", SourceId = a.ID, BranchId = a.BranchId,
				Description = $"إعادة تقييم أصل {a.AssetNo} - {a.Name}", DescriptionEn = $"Revaluation {a.AssetNo}", Lines = plan.Lines,
			}, actorId);
			if (!ok) { await tx.RollbackAsync(); return (new("", err ?? MsgNotFound), null); }
			a.Cost = plan.CarryingAfter; a.AccumulatedDepreciation = 0; a.AccumulatedImpairment = 0;
			a.RevaluationSurplus = R(a.RevaluationSurplus + plan.ToSurplus);
			a.ChargedLosses = R(Math.Max(0, a.ChargedLosses - plan.ToProfitOrLoss));
			a.RemeasuredAt = date.Date;
			a.Status = R(a.Cost - Math.Min(a.SalvageValue, a.Cost)) <= 0 ? "FullyDepreciated" : "Active";
			var adj = new FixedAssetAdjustment
			{
				CompanyID = companyId, FixedAssetId = a.ID, Kind = FixedAssetAdjustmentKinds.Revaluation, EffectiveDate = date.Date,
				CarryingBefore = plan.CarryingBefore, CarryingAfter = plan.CarryingAfter, Amount = plan.CarryingAfter,
				ToSurplus = plan.ToSurplus, ToProfitOrLoss = plan.ToProfitOrLoss, JournalEntryId = entry!.ID,
				FromCostCenterId = a.CostCenterId, ToCostCenterId = a.CostCenterId, FromBranchId = a.BranchId, ToBranchId = a.BranchId,
				Reason = why, CreatedBy = actorId.Value, CreatedAt = DateTime.UtcNow,
			};
			_context.FixedAssetAdjustments.Add(adj);
			await _context.SaveChangesAsync();
			await tx.CommitAsync();
			return (null, adj);
		}

		public async Task<(FieldRefusal? refusal, FixedAssetAdjustment? adjustment)> ImpairAsync(int companyId, int assetId, DateTime date, decimal recoverable, string? reason, int? actorId)
		{
			await UseCompanyAsync(companyId);
			if (actorId is not > 0) return (new("", MsgNoActor), null);
			var why = Reason(reason);
			await using var tx = await ScopedTx.BeginOrJoinAsync(_context);
			var a = await _context.FixedAssets.FirstOrDefaultAsync(x => x.ID == assetId && x.CompanyID == companyId);
			if (a == null) return (new("", MsgNotFound), null);
			var carrying = R(DepreciationSchedule.Carrying(a));
			if (recoverable < 0 || R(recoverable) >= carrying) return (new("recoverable", MsgRecoverable, carrying), null);
			if (why == null) return (new("reason", MsgReason), null);
			var gate = await RemeasureGateAsync(a, date);
			if (gate != null) return (gate, null);
			var (catRefusal, cat) = await RemeasureCategoryAsync(a);
			if (catRefusal != null) return (catRefusal, null);
			var plan = DepreciationSchedule.Impairment(a, cat!, recoverable, _dp);
			var (ok, err, entry) = await _journals.CreateAndPostAsync(new JournalEntryInput
			{
				CompanyID = companyId, EntryDate = date.Date, JournalType = "Auto", SourceType = "FixedAssetImpairment", SourceId = a.ID, BranchId = a.BranchId,
				Description = $"هبوط في قيمة أصل {a.AssetNo} - {a.Name}", DescriptionEn = $"Impairment {a.AssetNo}", Lines = plan.Lines,
			}, actorId);
			if (!ok) { await tx.RollbackAsync(); return (new("", err ?? MsgNotFound), null); }
			a.AccumulatedImpairment = R(a.AccumulatedImpairment + plan.CarryingBefore - plan.CarryingAfter);
			a.RevaluationSurplus = R(Math.Max(0, a.RevaluationSurplus + plan.ToSurplus));
			a.ChargedLosses = R(a.ChargedLosses - plan.ToProfitOrLoss);
			a.RemeasuredAt = date.Date;
			var after = DepreciationSchedule.Carrying(a);
			if (R(after - Math.Min(a.SalvageValue, after)) <= 0) a.Status = "FullyDepreciated";
			var adj = new FixedAssetAdjustment
			{
				CompanyID = companyId, FixedAssetId = a.ID, Kind = FixedAssetAdjustmentKinds.Impairment, EffectiveDate = date.Date,
				CarryingBefore = plan.CarryingBefore, CarryingAfter = plan.CarryingAfter, Amount = plan.CarryingAfter,
				ToSurplus = plan.ToSurplus, ToProfitOrLoss = plan.ToProfitOrLoss, JournalEntryId = entry!.ID,
				FromCostCenterId = a.CostCenterId, ToCostCenterId = a.CostCenterId, FromBranchId = a.BranchId, ToBranchId = a.BranchId,
				Reason = why, CreatedBy = actorId.Value, CreatedAt = DateTime.UtcNow,
			};
			_context.FixedAssetAdjustments.Add(adj);
			await _context.SaveChangesAsync();
			await tx.CommitAsync();
			return (null, adj);
		}

		public async Task<(FieldRefusal? refusal, FixedAssetAdjustment? adjustment)> TransferAsync(int companyId, int assetId, DateTime date, int? toCostCenterId, int? toBranchId, string? reason, int? actorId)
		{
			await UseCompanyAsync(companyId);
			if (actorId is not > 0) return (new("", MsgNoActor), null);
			toCostCenterId = toCostCenterId is > 0 ? toCostCenterId : null;
			toBranchId = toBranchId is > 0 ? toBranchId : null;
			var why = Reason(reason);
			await using var tx = await ScopedTx.BeginOrJoinAsync(_context);
			var a = await _context.FixedAssets.FirstOrDefaultAsync(x => x.ID == assetId && x.CompanyID == companyId);
			if (a == null) return (new("", MsgNotFound), null);
			if (toCostCenterId == a.CostCenterId && toBranchId == a.BranchId) return (new("toCostCenterId", MsgTransferNothing), null);
			if (toCostCenterId.HasValue && !await _context.CostCenters.AnyAsync(c => c.ID == toCostCenterId && c.CompanyID == companyId)) return (new("toCostCenterId", MsgCostCenter), null);
			if (toBranchId.HasValue && !await _context.Branches.AnyAsync(b => b.ID == toBranchId && b.CompanyID == companyId)) return (new("toBranchId", MsgBranch), null);
			if (why == null) return (new("reason", MsgReason), null);
			var gate = await RemeasureGateAsync(a, date);
			if (gate != null) return (gate, null);
			var plan = DepreciationSchedule.Transfer(a, toCostCenterId, _dp);
			int? journal = null;
			if (plan.Lines.Count > 0)
			{
				var (ok, err, entry) = await _journals.CreateAndPostAsync(new JournalEntryInput
				{
					CompanyID = companyId, EntryDate = date.Date, JournalType = "Auto", SourceType = "FixedAssetTransfer", SourceId = a.ID,
					Description = $"نقل أصل {a.AssetNo} - {a.Name}", DescriptionEn = $"Transfer {a.AssetNo}", Lines = plan.Lines,
				}, actorId);
				if (!ok) { await tx.RollbackAsync(); return (new("", err ?? MsgNotFound), null); }
				journal = entry!.ID;
			}
			var adj = new FixedAssetAdjustment
			{
				CompanyID = companyId, FixedAssetId = a.ID, Kind = FixedAssetAdjustmentKinds.Transfer, EffectiveDate = date.Date,
				CarryingBefore = Math.Max(0, plan.CarryingBefore), CarryingAfter = Math.Max(0, plan.CarryingAfter),
				FromCostCenterId = a.CostCenterId, ToCostCenterId = toCostCenterId, FromBranchId = a.BranchId, ToBranchId = toBranchId,
				JournalEntryId = journal, Reason = why, CreatedBy = actorId.Value, CreatedAt = DateTime.UtcNow,
			};
			a.CostCenterId = toCostCenterId; a.BranchId = toBranchId;
			_context.FixedAssetAdjustments.Add(adj);
			await _context.SaveChangesAsync();
			await tx.CommitAsync();
			return (null, adj);
		}
	}
}
