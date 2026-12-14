using CrossBuy.Models.Context.Accounting;

namespace CrossBuy.BL
{
	// ACCOUNTING PHASE 1 (item 16): fixed assets done right. Everything here is pure: no database, no clock, so the tests
	// drive it with real numbers. FixedAssetService reads the rows, calls these, and posts what they return.

	/// A refusal of one field: Message is a SharedResources key (English); Args fill its {0}, {1}.
	public sealed record FaRefusal(string Field, string Message, params object[] Args);

	public static class FixedAssetMethods
	{
		public const string StraightLine = "StraightLine", DecliningBalance = "DecliningBalance", UnitsOfProduction = "UnitsOfProduction";
		public static readonly string[] All = { StraightLine, DecliningBalance, UnitsOfProduction };
	}

	public static class ProrationBases
	{
		/// Whole months: the month of acquisition counts in full. Every asset recorded before item 16 keeps it.
		public const string FullMonth = "FullMonth";
		/// The month of acquisition (and of disposal) counts only its days. Every asset recorded since item 16.
		public const string Daily = "Daily";
	}

	public static class FixedAssetAdjustmentKinds
	{
		public const string Revaluation = "Revaluation", Impairment = "Impairment", Transfer = "Transfer", Disposal = "Disposal";
	}

	/// One month of depreciation: its last day, the amount, the units it used (units of production), and the share of
	/// the month that counted (1, or less in a prorated first or last month).
	public sealed record DepreciationMonth(DateTime MonthEnd, decimal Amount, decimal Units, decimal Fraction);

	/// The journal a revaluation, an impairment or a transfer posts, with what it does to the asset.
	public sealed record RemeasurePlan(List<JournalLineInput> Lines, decimal CarryingBefore, decimal CarryingAfter, decimal ToSurplus, decimal ToProfitOrLoss);

	public static class DepreciationSchedule
	{
		public const decimal DefaultDecliningFactor = 2m;   // double-declining
		public const decimal MaxDecliningFactor = 4m;

		public static DateTime MonthEnd(DateTime d) => new(d.Year, d.Month, DateTime.DaysInMonth(d.Year, d.Month));

		/// Months from the acquisition month: 0 in the month the asset was acquired.
		public static int MonthIndex(DateTime acquired, DateTime monthEnd) => (monthEnd.Year - acquired.Year) * 12 + monthEnd.Month - acquired.Month;

		/// The share of a month that depreciates: 1 for whole months; under Daily proration, only the days from the
		/// acquisition date (first month) and up to the stop date (a disposal) count.
		public static decimal Fraction(FixedAsset a, DateTime monthEnd, DateTime? stop = null)
		{
			if (a.ProrationBasis != ProrationBases.Daily) return 1m;
			int days = DateTime.DaysInMonth(monthEnd.Year, monthEnd.Month);
			int from = a.AcquisitionDate.Year == monthEnd.Year && a.AcquisitionDate.Month == monthEnd.Month ? a.AcquisitionDate.Day : 1;
			int to = stop is DateTime s && s.Year == monthEnd.Year && s.Month == monthEnd.Month ? s.Day : days;
			if (to < from) return 0m;
			return (decimal)(to - from + 1) / days;
		}

		/// The carrying amount: cost less accumulated depreciation and accumulated impairment.
		public static decimal Carrying(FixedAsset a) => a.Cost - a.AccumulatedDepreciation - a.AccumulatedImpairment;

		/// Every month an asset owes from the month after its last depreciated month (or from its acquisition month)
		/// through <paramref name="through"/>, each worked out on the carrying amount the month before left.
		/// Straight-line on an asset never revalued or impaired is exactly the old rule (cost less salvage over the
		/// life, rounded once, capped at what is left), so every asset recorded before item 16 depreciates as it did.
		/// After a revaluation or impairment, straight-line spreads what is left over the months left. Declining
		/// balance takes factor / life of the carrying amount each month, and switches to straight-line on what is
		/// left once that is larger, so the asset reaches its salvage value at the end of its life. Units of
		/// production takes what is left in the share of the units still to be produced.
		public static List<DepreciationMonth> Compute(FixedAsset a, DateTime through, IReadOnlyDictionary<DateTime, decimal>? units, int dp, DateTime? stop = null)
		{
			decimal R(decimal v) => Math.Round(v, dp, MidpointRounding.AwayFromZero);
			var list = new List<DepreciationMonth>();
			if (a.UsefulLifeMonths <= 0) return list;
			var start = a.LastDepreciationDate.HasValue
				? MonthEnd(a.LastDepreciationDate.Value).AddDays(1)
				: new DateTime(a.AcquisitionDate.Year, a.AcquisitionDate.Month, 1);
			var last = MonthEnd(through);
			decimal accum = a.AccumulatedDepreciation, used = a.UnitsUsed;
			for (var m = start; m <= last; m = m.AddMonths(1))
			{
				var me = MonthEnd(m);
				decimal carrying = a.Cost - accum - a.AccumulatedImpairment;
				decimal floor = Math.Max(0m, Math.Min(a.SalvageValue, carrying));
				decimal left = R(carrying - floor);
				if (left <= 0) break;
				decimal f = Fraction(a, me, stop), u = 0m, amount;
				int i = MonthIndex(a.AcquisitionDate, me);
				int monthsLeft = Math.Max(1, a.UsefulLifeMonths - i);
				switch (a.DepreciationMethod)
				{
					case FixedAssetMethods.DecliningBalance:
						var factor = a.DecliningFactor is > 0 ? a.DecliningFactor.Value : DefaultDecliningFactor;
						amount = R(Math.Max(carrying * factor / a.UsefulLifeMonths * f, left / monthsLeft * f));
						break;
					case FixedAssetMethods.UnitsOfProduction:
						u = units != null && units.TryGetValue(me, out var x) ? x : 0m;
						var unitsLeft = (a.TotalUnits ?? 0m) - used;
						amount = unitsLeft <= 0 || u <= 0 ? 0m : u >= unitsLeft ? left : R(left * u / unitsLeft);
						break;
					default:
						amount = a.RemeasuredAt == null
							? R(R((a.Cost - a.SalvageValue) / a.UsefulLifeMonths) * f)
							: R(left / monthsLeft * f);
						break;
				}
				amount = Math.Max(0m, Math.Min(amount, left));
				accum += amount; used += u;
				list.Add(new DepreciationMonth(me, amount, u, f));
			}
			return list;
		}

		/// What the asset depreciates in a whole month from where it stands now (the detail screen's figure, and what
		/// the equipment allocation plans with). Units of production has no monthly figure: it is 0.
		public static decimal NextMonth(FixedAsset a, int dp)
		{
			if (a.UsefulLifeMonths <= 0 || a.DepreciationMethod == FixedAssetMethods.UnitsOfProduction) return 0m;
			if (a.DepreciationMethod == FixedAssetMethods.StraightLine && a.RemeasuredAt == null)
				return Math.Round((a.Cost - a.SalvageValue) / a.UsefulLifeMonths, dp, MidpointRounding.AwayFromZero);
			var probe = new FixedAsset
			{
				AcquisitionDate = a.AcquisitionDate, Cost = a.Cost, SalvageValue = a.SalvageValue, UsefulLifeMonths = a.UsefulLifeMonths,
				DepreciationMethod = a.DepreciationMethod, DecliningFactor = a.DecliningFactor, AccumulatedDepreciation = a.AccumulatedDepreciation,
				AccumulatedImpairment = a.AccumulatedImpairment, RemeasuredAt = a.RemeasuredAt, ProrationBasis = ProrationBases.FullMonth,
				LastDepreciationDate = a.LastDepreciationDate ?? new DateTime(a.AcquisitionDate.Year, a.AcquisitionDate.Month, 1).AddDays(-1),
			};
			var next = MonthEnd(probe.LastDepreciationDate!.Value).AddDays(1);
			var months = Compute(probe, MonthEnd(next), null, dp);
			return months.Count == 0 ? 0m : months[0].Amount;
		}

		// ---------------------------------------------------------------- the journals

		/// A revaluation to fair value, by eliminating accumulated depreciation and impairment against cost (IAS 16.35b):
		/// cost becomes the fair value. An increase first reverses decreases charged to profit or loss before (IAS
		/// 16.39), the rest goes to the revaluation surplus in equity. A decrease first uses this asset's surplus
		/// (IAS 16.40), the rest is a loss.
		public static RemeasurePlan Revaluation(FixedAsset a, AssetCategory c, decimal fairValue, int dp)
		{
			decimal R(decimal v) => Math.Round(v, dp, MidpointRounding.AwayFromZero);
			fairValue = R(fairValue);
			decimal before = R(Carrying(a)), diff = R(fairValue - before), costChange = R(fairValue - a.Cost);
			var lines = new List<JournalLineInput>();
			if (a.AccumulatedDepreciation > 0) lines.Add(Line(a.AccumDepAccountId, a.AccumulatedDepreciation, 0, null, "Accumulated depreciation eliminated on revaluation"));
			if (a.AccumulatedImpairment > 0) lines.Add(Line(c.AccumImpairmentAccountId!.Value, a.AccumulatedImpairment, 0, null, "Accumulated impairment eliminated on revaluation"));
			if (costChange > 0) lines.Add(Line(a.CostAccountId, costChange, 0, a.CostCenterId, "Asset restated to fair value"));
			else if (costChange < 0) lines.Add(Line(a.CostAccountId, 0, -costChange, a.CostCenterId, "Asset restated to fair value"));
			decimal toSurplus = 0, toPl = 0;
			if (diff > 0)
			{
				var reversal = Math.Min(diff, a.ChargedLosses);
				if (reversal > 0) lines.Add(Line(c.ImpairmentLossAccountId!.Value, 0, reversal, a.CostCenterId, "Reversal of a loss charged before"));
				if (diff - reversal > 0) lines.Add(Line(c.RevaluationSurplusAccountId!.Value, 0, diff - reversal, null, "Revaluation surplus"));
				toPl = reversal; toSurplus = diff - reversal;
			}
			else if (diff < 0)
			{
				var down = -diff;
				var fromSurplus = Math.Min(down, a.RevaluationSurplus);
				if (fromSurplus > 0) lines.Add(Line(c.RevaluationSurplusAccountId!.Value, fromSurplus, 0, null, "Revaluation surplus used by a decrease"));
				if (down - fromSurplus > 0) lines.Add(Line(c.ImpairmentLossAccountId!.Value, down - fromSurplus, 0, a.CostCenterId, "Revaluation decrease"));
				toSurplus = -fromSurplus; toPl = -(down - fromSurplus);
			}
			return new RemeasurePlan(lines, before, fairValue, toSurplus, toPl);
		}

		/// An impairment to the recoverable amount (IAS 36.60-61): it first uses this asset's revaluation surplus, the rest
		/// is a loss, and accumulated impairment carries it.
		public static RemeasurePlan Impairment(FixedAsset a, AssetCategory c, decimal recoverable, int dp)
		{
			decimal R(decimal v) => Math.Round(v, dp, MidpointRounding.AwayFromZero);
			recoverable = R(recoverable);
			decimal before = R(Carrying(a)), loss = R(before - recoverable);
			var fromSurplus = Math.Min(loss, a.RevaluationSurplus);
			var lines = new List<JournalLineInput>();
			if (fromSurplus > 0) lines.Add(Line(c.RevaluationSurplusAccountId!.Value, fromSurplus, 0, null, "Revaluation surplus used by an impairment"));
			if (loss - fromSurplus > 0) lines.Add(Line(c.ImpairmentLossAccountId!.Value, loss - fromSurplus, 0, a.CostCenterId, "Impairment loss"));
			lines.Add(Line(c.AccumImpairmentAccountId!.Value, 0, loss, null, "Accumulated impairment"));
			return new RemeasurePlan(lines, before, recoverable, -fromSurplus, -(loss - fromSurplus));
		}

		/// A move to another cost centre carries the asset's cost with it: out of the old cost centre, into the new. Its
		/// depreciation from the next run is charged to the new one. A move between branches alone posts nothing.
		public static RemeasurePlan Transfer(FixedAsset a, int? toCostCenterId, int dp)
		{
			decimal carrying = Math.Round(Carrying(a), dp, MidpointRounding.AwayFromZero);
			var lines = new List<JournalLineInput>();
			if (toCostCenterId != a.CostCenterId)
			{
				lines.Add(Line(a.CostAccountId, a.Cost, 0, toCostCenterId, "Asset moved into this cost centre"));
				lines.Add(Line(a.CostAccountId, 0, a.Cost, a.CostCenterId, "Asset moved out of this cost centre"));
			}
			return new RemeasurePlan(lines, carrying, carrying, 0, 0);
		}

		private static JournalLineInput Line(int account, decimal debit, decimal credit, int? costCenter, string description) =>
			new() { AccountId = account, Debit = debit, Credit = credit, CostCenterId = costCenter, Description = description };

		// ---------------------------------------------------------------- the checks (one field each)

		public const string MsgName = "Enter the asset's name";
		public const string MsgCost = "The cost must be greater than zero";
		public const string MsgSalvage = "The salvage value must be zero or more, and less than the cost";
		public const string MsgLife = "The useful life must be between 1 and 1200 months";
		public const string MsgMethod = "Choose a depreciation method";
		public const string MsgFactor = "The declining factor must be more than 0 and at most {0}";
		public const string MsgUnits = "Enter the units the asset will produce over its life";
		public const string MsgFunding = "Choose the account the asset was bought against";
		public const string MsgDate = "Enter the acquisition date";

		/// No method named: the category's (with its factor), else straight-line. A declining asset with no factor takes the
		/// category's, else double-declining. The screen and the service both call this before CheckAsset, so a refusal the
		/// screen shows under a field is the one the service would give.
		public static void ResolveMethod(FixedAssetInput i, AssetCategory? cat)
		{
			if (string.IsNullOrWhiteSpace(i.Method)) i.Method = cat?.DepreciationMethod ?? FixedAssetMethods.StraightLine;
			if (i.Method == FixedAssetMethods.DecliningBalance) i.DecliningFactor ??= cat?.DecliningFactor ?? DefaultDecliningFactor;
		}

		public static FaRefusal? CheckAsset(FixedAssetInput i)
		{
			if (string.IsNullOrWhiteSpace(i.Name)) return new("name", MsgName);
			if (i.AcquisitionDate == default) return new("acquisitionDate", MsgDate);
			if (i.Cost <= 0) return new("cost", MsgCost);
			if (i.SalvageValue < 0 || i.SalvageValue >= i.Cost) return new("salvageValue", MsgSalvage);
			if (i.UsefulLifeMonths is < 1 or > 1200) return new("usefulLifeMonths", MsgLife);
			var method = i.Method ?? FixedAssetMethods.StraightLine;
			if (!FixedAssetMethods.All.Contains(method)) return new("method", MsgMethod);
			if (method == FixedAssetMethods.DecliningBalance && (i.DecliningFactor is not > 0 || i.DecliningFactor > MaxDecliningFactor))
				return new("decliningFactor", MsgFactor, MaxDecliningFactor);
			if (method == FixedAssetMethods.UnitsOfProduction && i.TotalUnits is not > 0) return new("totalUnits", MsgUnits);
			if (i.FundingAccountId <= 0) return new("fundingAccountId", MsgFunding);
			return null;
		}

		public const string MsgCategoryName = "Enter the category's name";
		public const string MsgCategoryAccounts = "Choose the cost, accumulated depreciation and depreciation expense accounts";
		public const string MsgCategoryRemeasure = "Choose all three remeasurement accounts, or none";

		public static FaRefusal? CheckCategory(AssetCategoryForm f)
		{
			if (string.IsNullOrWhiteSpace(f.Name)) return new("name", MsgCategoryName);
			if (f.DefaultUsefulLifeMonths is < 1 or > 1200) return new("defaultUsefulLifeMonths", MsgLife);
			if (!FixedAssetMethods.All.Contains(f.DepreciationMethod ?? "")) return new("depreciationMethod", MsgMethod);
			if (f.DecliningFactor.HasValue && (f.DecliningFactor <= 0 || f.DecliningFactor > MaxDecliningFactor)) return new("decliningFactor", MsgFactor, MaxDecliningFactor);
			if (f.CostAccountId <= 0 || f.AccumDepAccountId <= 0 || f.DepExpenseAccountId <= 0) return new("costAccountId", MsgCategoryAccounts);
			// a revaluation needs the surplus and the loss account, an impairment the loss and the accumulated one; a
			// category is either ready for both or for neither, so a half-set one is not mistaken for ready
			int set = new[] { f.RevaluationSurplusAccountId, f.ImpairmentLossAccountId, f.AccumImpairmentAccountId }.Count(x => x is > 0);
			if (set is 1 or 2) return new("revaluationSurplusAccountId", MsgCategoryRemeasure);
			return null;
		}
	}

	/// What the category form posts.
	public sealed class AssetCategoryForm
	{
		public int Id { get; set; }
		public string? Name { get; set; }
		public string? NameEn { get; set; }
		public int DefaultUsefulLifeMonths { get; set; } = 60;
		public string? DepreciationMethod { get; set; } = FixedAssetMethods.StraightLine;
		public decimal? DecliningFactor { get; set; }
		public int CostAccountId { get; set; }
		public int AccumDepAccountId { get; set; }
		public int DepExpenseAccountId { get; set; }
		public int? RevaluationSurplusAccountId { get; set; }
		public int? ImpairmentLossAccountId { get; set; }
		public int? AccumImpairmentAccountId { get; set; }
		public bool IsActive { get; set; } = true;
	}
}
