using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL;
using CrossBuy.Controllers;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace CrossBuy.Tests
{
	// ACCOUNTING PHASE 1 item 16: fixed assets done right — declining balance and units of production beside straight
	// line, part-month (daily) proration, revaluation, impairment, and moving an asset between cost centres or branches.
	// No database of any kind is opened here (owner policy). The schedule and the journals are pure functions; the
	// service's guards run against the real SQL Server provider whose connection, if ever reached, throws.
	public class AccountingPhase1FixedAssetTests
	{
		private static decimal R(decimal v, int dp) => Math.Round(v, dp, MidpointRounding.AwayFromZero);
		private static DateTime ME(int y, int m) => DepreciationSchedule.MonthEnd(new DateTime(y, m, 1));

		private static FixedAsset Asset(string method = FixedAssetMethods.StraightLine, decimal cost = 12000m, decimal salvage = 0m, int life = 60,
			DateTime? acquired = null, string basis = ProrationBases.FullMonth, decimal? factor = null, decimal? units = null) => new()
		{
			ID = 7, CompanyID = 1, AssetNo = "FA-7", Name = "مكبس", AcquisitionDate = acquired ?? new DateTime(2025, 1, 1), Cost = cost, SalvageValue = salvage,
			UsefulLifeMonths = life, DepreciationMethod = method, DecliningFactor = factor, TotalUnits = units, ProrationBasis = basis,
			CostAccountId = 101, AccumDepAccountId = 102, DepExpenseAccountId = 501, CostCenterId = 3, Status = "Active",
		};

		private static AssetCategory Ready() => new() { ID = 2, CompanyID = 1, Name = "آلات", CostAccountId = 101, AccumDepAccountId = 102, DepExpenseAccountId = 501,
			RevaluationSurplusAccountId = 301, ImpairmentLossAccountId = 502, AccumImpairmentAccountId = 103 };

		/// Applies a schedule to the asset, as the depreciation run does.
		private static void Apply(FixedAsset a, List<DepreciationMonth> months)
		{
			foreach (var m in months) { a.AccumulatedDepreciation += m.Amount; a.UnitsUsed += m.Units; a.LastDepreciationDate = m.MonthEnd; }
		}

		// ------------------------------------------------------------ every asset recorded before item 16 depreciates as it did

		// HEAD's rule before item 16, VERBATIM in substance: MonthsDue months at the rounded monthly amount, rounded once,
		// capped at what is left of cost less salvage. Returned as the one amount the old run posted.
		private static decimal OldRun(FixedAsset a, DateTime period, int dp)
		{
			var first = a.LastDepreciationDate.HasValue ? DepreciationSchedule.MonthEnd(a.LastDepreciationDate.Value).AddDays(1) : new DateTime(a.AcquisitionDate.Year, a.AcquisitionDate.Month, 1);
			int months = (period.Year - first.Year) * 12 + period.Month - first.Month + 1;
			if (months <= 0) return 0m;
			var remaining = R(a.Cost - a.SalvageValue - a.AccumulatedDepreciation, dp);
			if (remaining <= 0) return 0m;
			var monthly = a.UsefulLifeMonths <= 0 ? 0 : R((a.Cost - a.SalvageValue) / a.UsefulLifeMonths, dp);
			return Math.Max(0m, Math.Min(R(monthly * months, dp), remaining));
		}

		[Theory]
		[InlineData(2)]
		[InlineData(3)]
		public void A_straight_line_asset_from_before_depreciates_exactly_as_the_old_run_did_on_thousands_of_generated_assets(int dp)
		{
			var rnd = new Random(16 * dp);
			for (int n = 0; n < 4000; n++)
			{
				var cost = R((decimal)rnd.Next(1, 5_000_000) / 7m, dp);
				var a = Asset(cost: cost, salvage: rnd.Next(4) == 0 ? 0 : R(cost * rnd.Next(0, 30) / 100m, dp), life: rnd.Next(1, 130),
					acquired: new DateTime(2020, 1, 1).AddDays(rnd.Next(0, 2000)));
				// some already part depreciated by the old run, as the live assets are
				var period = DepreciationSchedule.MonthEnd(a.AcquisitionDate.AddMonths(rnd.Next(0, 140)));
				if (rnd.Next(2) == 0)
				{
					var mid = DepreciationSchedule.MonthEnd(a.AcquisitionDate.AddMonths(rnd.Next(0, 20)));
					a.AccumulatedDepreciation = OldRun(a, mid, dp); a.LastDepreciationDate = mid;
				}
				var expected = OldRun(a, period, dp);
				var months = DepreciationSchedule.Compute(a, period, null, dp);
				Assert.True(expected == months.Sum(m => m.Amount), $"asset {n}: old {expected}, new {months.Sum(m => m.Amount)} (cost {a.Cost}, salvage {a.SalvageValue}, life {a.UsefulLifeMonths})");
				Assert.All(months, m => Assert.Equal(1m, m.Fraction));
				// and the asset card's monthly figure is the old one
				Assert.Equal(a.UsefulLifeMonths <= 0 ? 0 : R((a.Cost - a.SalvageValue) / a.UsefulLifeMonths, dp), DepreciationSchedule.NextMonth(a, dp));
			}
		}

		// ------------------------------------------------------------ the three methods

		[Fact]
		public void Double_declining_starts_at_twice_the_straight_rate_slows_down_and_lands_on_the_salvage_value_at_the_end_of_life()
		{
			var a = Asset(FixedAssetMethods.DecliningBalance, cost: 12000m, salvage: 1200m, life: 60, factor: 2m);
			var months = DepreciationSchedule.Compute(a, ME(2035, 12), null, 2);
			Assert.InRange(months.Count, 50, 60);
			Assert.Equal(400m, months[0].Amount);   // 12000 × 2 ÷ 60
			Assert.True(months[1].Amount < months[0].Amount);
			for (int i = 1; i < months.Count; i++) Assert.True(months[i].Amount <= months[i - 1].Amount + 0.01m, $"month {i} rose");
			Assert.Equal(10800m, months.Sum(m => m.Amount));   // exactly cost less salvage, no more
			Assert.True(months[^1].MonthEnd <= ME(2029, 12), "it ran past the end of its life");
		}

		[Fact]
		public void Units_of_production_charges_by_the_units_recorded_and_a_month_without_units_charges_nothing()
		{
			var a = Asset(FixedAssetMethods.UnitsOfProduction, cost: 10000m, salvage: 1000m, life: 60, units: 9000m);
			var units = new Dictionary<DateTime, decimal> { [ME(2025, 1)] = 900m, [ME(2025, 3)] = 450m };
			var months = DepreciationSchedule.Compute(a, ME(2025, 3), units, 3);
			Assert.Equal(new[] { 900m, 0m, 450m }, months.Select(m => m.Amount));   // 9000 × 900/9000, nothing, 8100 × 450/8100
			Assert.Equal(new[] { 900m, 0m, 450m }, months.Select(m => m.Units));
			Assert.Equal(0m, DepreciationSchedule.NextMonth(a, 3));   // no monthly figure without units
		}

		[Fact]
		public void Units_of_production_stops_at_the_salvage_value_however_many_units_are_recorded()
		{
			var a = Asset(FixedAssetMethods.UnitsOfProduction, cost: 10000m, salvage: 1000m, units: 100m);
			var units = Enumerable.Range(1, 6).ToDictionary(m => ME(2025, m), m => 40m);   // 240 units against a life of 100
			var months = DepreciationSchedule.Compute(a, ME(2025, 6), units, 2);
			Assert.Equal(9000m, months.Sum(m => m.Amount));
			Assert.Equal(new[] { 3600m, 3600m, 1800m }, months.Select(m => m.Amount));
		}

		[Fact]
		public void No_method_takes_an_asset_below_its_salvage_value_on_thousands_of_generated_assets()
		{
			var rnd = new Random(1616);
			for (int n = 0; n < 3000; n++)
			{
				var method = FixedAssetMethods.All[rnd.Next(3)];
				var cost = R((decimal)rnd.Next(100, 900_000) / 3m, 3);
				var a = Asset(method, cost: cost, salvage: R(cost * rnd.Next(0, 40) / 100m, 3), life: rnd.Next(1, 100),
					acquired: new DateTime(2023, 1, 1).AddDays(rnd.Next(0, 700)), basis: rnd.Next(2) == 0 ? ProrationBases.Daily : ProrationBases.FullMonth,
					factor: 0.5m + rnd.Next(0, 35) / 10m, units: rnd.Next(1, 5000));
				var units = Enumerable.Range(0, 140).ToDictionary(i => DepreciationSchedule.MonthEnd(a.AcquisitionDate.AddMonths(i)), _ => (decimal)rnd.Next(0, 200));
				var months = DepreciationSchedule.Compute(a, ME(2035, 1), units, 3);
				Assert.All(months, m => Assert.True(m.Amount >= 0, "a negative month"));
				Assert.True(months.Sum(m => m.Amount) <= a.Cost - a.SalvageValue, $"asset {n} ({method}) went below its salvage value");
				if (method != FixedAssetMethods.UnitsOfProduction) Assert.Equal(a.Cost - a.SalvageValue, months.Sum(m => m.Amount));   // and reaches it
			}
		}

		// ------------------------------------------------------------ part months

		[Fact]
		public void A_new_asset_bought_mid_month_depreciates_only_the_days_it_was_held()
		{
			var a = Asset(cost: 3000m, life: 30, acquired: new DateTime(2025, 4, 21), basis: ProrationBases.Daily);   // 100 a month
			var months = DepreciationSchedule.Compute(a, ME(2025, 5), null, 3);
			Assert.Equal(10m / 30m, months[0].Fraction);   // 21-30 April: 10 of 30 days
			Assert.Equal(33.333m, months[0].Amount);
			Assert.Equal(100m, months[1].Amount);
			// the old basis counts the first month in full
			a.ProrationBasis = ProrationBases.FullMonth;
			Assert.Equal(100m, DepreciationSchedule.Compute(a, ME(2025, 4), null, 3)[0].Amount);
		}

		[Fact]
		public void A_disposal_stops_depreciation_on_its_own_day()
		{
			var a = Asset(cost: 3100m, life: 31, acquired: new DateTime(2025, 1, 1), basis: ProrationBases.Daily);
			var months = DepreciationSchedule.Compute(a, ME(2025, 3), null, 2, stop: new DateTime(2025, 3, 10));
			Assert.Equal(new[] { 1m, 1m, 10m / 31m }, months.Select(m => m.Fraction));
			Assert.Equal(R(100m * 10m / 31m, 2), months[2].Amount);
		}

		// ------------------------------------------------------------ revaluation, impairment, move: the journals

		private static void Balanced(RemeasurePlan p)
		{
			Assert.Equal(p.Lines.Sum(l => l.Debit), p.Lines.Sum(l => l.Credit));
			Assert.All(p.Lines, l => Assert.True(l.Debit >= 0 && l.Credit >= 0 && (l.Debit == 0) != (l.Credit == 0), "a line is both, neither or negative"));
		}

		private static decimal Net(RemeasurePlan p, int account) => p.Lines.Where(l => l.AccountId == account).Sum(l => l.Debit - l.Credit);

		[Fact]
		public void An_upward_revaluation_restates_the_asset_to_fair_value_and_puts_the_gain_in_the_surplus()
		{
			var a = Asset(cost: 12000m); a.AccumulatedDepreciation = 2400m;   // carrying 9600
			var p = DepreciationSchedule.Revaluation(a, Ready(), 11000m, 3);
			Balanced(p);
			Assert.Equal(9600m, p.CarryingBefore); Assert.Equal(11000m, p.CarryingAfter);
			Assert.Equal(1400m, p.ToSurplus); Assert.Equal(0m, p.ToProfitOrLoss);
			Assert.Equal(2400m, Net(p, 102));      // accumulated depreciation eliminated
			Assert.Equal(-1000m, Net(p, 101));     // cost from 12000 to 11000
			Assert.Equal(-1400m, Net(p, 301));     // surplus credited
			// the ledger after: cost − accumulated depreciation = fair value
			Assert.Equal(11000m, (12000m + Net(p, 101)) - (2400m - Net(p, 102)));
		}

		[Fact]
		public void An_increase_first_reverses_a_loss_charged_before_and_a_decrease_first_uses_the_surplus()
		{
			var a = Asset(cost: 10000m); a.ChargedLosses = 500m;
			var up = DepreciationSchedule.Revaluation(a, Ready(), 10800m, 2);
			Balanced(up);
			Assert.Equal(500m, up.ToProfitOrLoss); Assert.Equal(300m, up.ToSurplus);
			Assert.Equal(-500m, Net(up, 502));

			var b = Asset(cost: 10000m); b.RevaluationSurplus = 300m;
			var down = DepreciationSchedule.Revaluation(b, Ready(), 9200m, 2);
			Balanced(down);
			Assert.Equal(-300m, down.ToSurplus); Assert.Equal(-500m, down.ToProfitOrLoss);
			Assert.Equal(300m, Net(down, 301)); Assert.Equal(500m, Net(down, 502));
		}

		[Fact]
		public void An_impairment_uses_the_surplus_first_charges_the_rest_and_holds_it_in_accumulated_impairment()
		{
			var a = Asset(cost: 10000m); a.AccumulatedDepreciation = 2000m; a.RevaluationSurplus = 700m;   // carrying 8000
			var p = DepreciationSchedule.Impairment(a, Ready(), 6000m, 3);
			Balanced(p);
			Assert.Equal(8000m, p.CarryingBefore); Assert.Equal(6000m, p.CarryingAfter);
			Assert.Equal(-700m, p.ToSurplus); Assert.Equal(-1300m, p.ToProfitOrLoss);
			Assert.Equal(-2000m, Net(p, 103));
			Assert.Equal(0m, Net(p, 101) + Net(p, 102));   // cost and depreciation untouched
		}

		[Fact]
		public void After_a_remeasurement_straight_line_spreads_what_is_left_over_the_months_left()
		{
			var a = Asset(cost: 12000m, life: 60);
			Apply(a, DepreciationSchedule.Compute(a, ME(2025, 12), null, 2));   // 12 months × 200
			var p = DepreciationSchedule.Impairment(a, Ready(), 4800m, 2);       // carrying 9600 → 4800
			a.AccumulatedImpairment = -Net(p, 103); a.RemeasuredAt = new DateTime(2025, 12, 31);
			var rest = DepreciationSchedule.Compute(a, ME(2029, 12), null, 2);
			Assert.Equal(48, rest.Count);
			Assert.All(rest, m => Assert.Equal(100m, m.Amount));   // 4800 over the 48 months left
			Assert.Equal(100m, DepreciationSchedule.NextMonth(a, 2));
		}

		[Fact]
		public void A_move_to_another_cost_centre_carries_the_cost_there_and_a_branch_move_posts_nothing()
		{
			var a = Asset(cost: 5000m); a.AccumulatedDepreciation = 1000m;
			var p = DepreciationSchedule.Transfer(a, 9, 3);
			Balanced(p);
			Assert.Equal(5000m, p.Lines.Single(l => l.CostCenterId == 9).Debit);
			Assert.Equal(5000m, p.Lines.Single(l => l.CostCenterId == 3).Credit);
			Assert.Equal(4000m, p.CarryingBefore); Assert.Equal(4000m, p.CarryingAfter);
			Assert.Empty(DepreciationSchedule.Transfer(a, a.CostCenterId, 3).Lines);
		}

		// ------------------------------------------------------------ the checks, one field each

		[Fact]
		public void Each_wrong_field_is_refused_under_its_own_name()
		{
			FixedAssetInput Good() => new() { Name = "مكبس", AcquisitionDate = new DateTime(2025, 1, 1), Cost = 1000, SalvageValue = 0, UsefulLifeMonths = 60, FundingAccountId = 11, Method = FixedAssetMethods.StraightLine };
			Assert.Null(DepreciationSchedule.CheckAsset(Good()));
			var cases = new (Action<FixedAssetInput> Break, string Field)[]
			{
				(i => i.Name = " ", "name"), (i => i.AcquisitionDate = default, "acquisitionDate"), (i => i.Cost = 0, "cost"),
				(i => i.SalvageValue = 1000, "salvageValue"), (i => i.SalvageValue = -1, "salvageValue"), (i => i.UsefulLifeMonths = 0, "usefulLifeMonths"),
				(i => i.UsefulLifeMonths = 1201, "usefulLifeMonths"), (i => i.Method = "Sum-of-years", "method"),
				(i => { i.Method = FixedAssetMethods.DecliningBalance; i.DecliningFactor = 0; }, "decliningFactor"),
				(i => { i.Method = FixedAssetMethods.DecliningBalance; i.DecliningFactor = 4.01m; }, "decliningFactor"),
				(i => { i.Method = FixedAssetMethods.UnitsOfProduction; i.TotalUnits = null; }, "totalUnits"), (i => i.FundingAccountId = 0, "fundingAccountId"),
			};
			foreach (var (brk, field) in cases) { var i = Good(); brk(i); Assert.Equal(field, DepreciationSchedule.CheckAsset(i)?.Field); }
			var f = Good(); f.Method = FixedAssetMethods.DecliningBalance; f.DecliningFactor = 4m;
			Assert.Null(DepreciationSchedule.CheckAsset(f));
		}

		[Fact]
		public void An_asset_with_no_method_takes_its_category_s_and_a_declining_one_gets_a_factor()
		{
			var cat = new AssetCategory { DepreciationMethod = FixedAssetMethods.DecliningBalance, DecliningFactor = 1.5m };
			var i = new FixedAssetInput(); DepreciationSchedule.ResolveMethod(i, cat);
			Assert.Equal(FixedAssetMethods.DecliningBalance, i.Method); Assert.Equal(1.5m, i.DecliningFactor);
			var j = new FixedAssetInput(); DepreciationSchedule.ResolveMethod(j, null);
			Assert.Equal(FixedAssetMethods.StraightLine, j.Method); Assert.Null(j.DecliningFactor);
			var k = new FixedAssetInput { Method = FixedAssetMethods.DecliningBalance }; DepreciationSchedule.ResolveMethod(k, null);
			Assert.Equal(DepreciationSchedule.DefaultDecliningFactor, k.DecliningFactor);
			var chosen = new FixedAssetInput { Method = FixedAssetMethods.UnitsOfProduction }; DepreciationSchedule.ResolveMethod(chosen, cat);
			Assert.Equal(FixedAssetMethods.UnitsOfProduction, chosen.Method);   // a method chosen on the asset wins
		}

		[Fact]
		public void A_category_names_all_three_remeasurement_accounts_or_none()
		{
			AssetCategoryForm Good() => new() { Name = "آلات", DefaultUsefulLifeMonths = 60, DepreciationMethod = FixedAssetMethods.StraightLine, CostAccountId = 1, AccumDepAccountId = 2, DepExpenseAccountId = 3 };
			Assert.Null(DepreciationSchedule.CheckCategory(Good()));
			var all = Good(); all.RevaluationSurplusAccountId = 4; all.ImpairmentLossAccountId = 5; all.AccumImpairmentAccountId = 6;
			Assert.Null(DepreciationSchedule.CheckCategory(all));
			foreach (var half in new Action<AssetCategoryForm>[] { f => f.RevaluationSurplusAccountId = 4, f => { f.ImpairmentLossAccountId = 5; f.AccumImpairmentAccountId = 6; } })
			{ var f = Good(); half(f); Assert.Equal("revaluationSurplusAccountId", DepreciationSchedule.CheckCategory(f)?.Field); }
			var noCost = Good(); noCost.CostAccountId = 0;
			Assert.Equal("costAccountId", DepreciationSchedule.CheckCategory(noCost)?.Field);
		}

		// ------------------------------------------------------------ the service refuses before it reads or writes

		private sealed class NoOpenInterceptor : DbConnectionInterceptor
		{
			public int Opens;
			public override InterceptionResult ConnectionOpening(DbConnection c, ConnectionEventData e, InterceptionResult r)
			{ Opens++; throw new InvalidOperationException("the database was reached"); }
			public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection c, ConnectionEventData e, InterceptionResult r, CancellationToken ct = default)
			{ Opens++; throw new InvalidOperationException("the database was reached"); }
		}

		public static IEnumerable<object?[]> NoActorCases()
		{
			foreach (var m in new[] { "Usage", "Revalue", "Impair", "Transfer" })
				foreach (var a in new int?[] { null, 0, -3 }) yield return new object?[] { m, a };
		}

		[Theory]
		[MemberData(nameof(NoActorCases))]
		public void An_unidentified_actor_is_refused_before_anything_is_read_or_written(string method, int? actorId)
		{
			var spy = new NoOpenInterceptor();
			using var db = new CrossBuy.Models.Context.CrossDbContext(new DbContextOptionsBuilder<CrossBuy.Models.Context.CrossDbContext>()
				.UseSqlServer("Server=none.invalid;Database=none;Integrated Security=true").AddInterceptors(spy).Options);
			var svc = new FixedAssetService(db, null!);
			var day = new DateTime(2025, 6, 30);
			FieldRefusal? r = method switch
			{
				"Usage" => svc.SaveUsageAsync(1, 7, day, 10m, null, actorId).GetAwaiter().GetResult(),
				"Revalue" => svc.RevalueAsync(1, 7, day, 900m, "the valuer's report", actorId).GetAwaiter().GetResult().refusal,
				"Impair" => svc.ImpairAsync(1, 7, day, 500m, "a flood", actorId).GetAwaiter().GetResult().refusal,
				"Transfer" => svc.TransferAsync(1, 7, day, 9, null, "moved to the new site", actorId).GetAwaiter().GetResult().refusal,
				_ => throw new ArgumentOutOfRangeException(nameof(method)),
			};
			Assert.NotNull(r);
			Assert.Equal(FixedAssetService.MsgNoActor, r!.Message);
			Assert.Equal(0, spy.Opens);
			Assert.Empty(db.ChangeTracker.Entries());
		}

		// ------------------------------------------------------------ the model and the slice

		private static readonly Type[] NewEntities = { typeof(FixedAssetAdjustment), typeof(FixedAssetUsage) };
		private static readonly string[] NewAssetColumns = { "DecliningFactor", "TotalUnits", "UnitsUsed", "ProrationBasis", "AccumulatedImpairment", "RevaluationSurplus", "ChargedLosses", "RemeasuredAt", "BranchId" };
		private static readonly string[] NewCategoryColumns = { "DecliningFactor", "RevaluationSurplusAccountId", "ImpairmentLossAccountId", "AccumImpairmentAccountId" };

		[Fact]
		public void The_model_matches_the_slice_column_by_column()
		{
			var slice = Src("deploy", "sql", "accounting_phase1_fixed_assets.sql");
			foreach (var t in NewEntities)
				foreach (var p in t.GetProperties()) Assert.Contains("(N'" + t.Name + "s',N'" + p.Name + "')", slice);
			foreach (var c in NewAssetColumns) { Assert.Contains("(N'FixedAssets',N'" + c + "')", slice); Assert.NotNull(typeof(FixedAsset).GetProperty(c)); }
			foreach (var c in NewCategoryColumns) { Assert.Contains("(N'AssetCategories',N'" + c + "')", slice); Assert.NotNull(typeof(AssetCategory).GetProperty(c)); }
			foreach (var m in FixedAssetMethods.All) Assert.Contains("N''" + m + "''", slice);
			foreach (var k in new[] { FixedAssetAdjustmentKinds.Revaluation, FixedAssetAdjustmentKinds.Impairment, FixedAssetAdjustmentKinds.Transfer, FixedAssetAdjustmentKinds.Disposal })
				Assert.Contains("N'" + k + "'", slice);
			// every asset recorded before keeps whole months: the column's default, which the read-back insists on
			Assert.Contains("CONSTRAINT DF_FixedAssets_ProrationBasis DEFAULT (N'" + ProrationBases.FullMonth + "')", slice);
			Assert.Equal(ProrationBases.FullMonth, new FixedAsset().ProrationBasis);
			Assert.Contains("N'DF_FixedAssets_ProrationBasis=FullMonth'", slice);
			Assert.Contains("([DecliningFactor] IS NOT NULL AND [DecliningFactor] > 0 AND [DecliningFactor] <= " + (int)DepreciationSchedule.MaxDecliningFactor + ")", slice);
			// a NULL method is refused by name, not passed as UNKNOWN
			Assert.Equal(2, Regex.Matches(slice, @"CHECK \(\[DepreciationMethod\] IS NOT NULL AND \[DepreciationMethod\] IN").Count);
			Assert.True(slice.IndexOf("SET LOCK_TIMEOUT 60000;", StringComparison.Ordinal) < slice.IndexOf("BEGIN TRANSACTION;", StringComparison.Ordinal));
			Assert.Contains("THROW 51765", slice); Assert.Contains("THROW 51766", slice);
			Assert.DoesNotMatch(@"\bDROP\s", slice);
			Assert.DoesNotMatch(@"(?m)^\s*CREATE (UNIQUE )?INDEX", slice);
			Assert.DoesNotContain("CREATE TRIGGER", slice);
			using var db = new CrossBuy.Models.Context.CrossDbContext(new DbContextOptionsBuilder<CrossBuy.Models.Context.CrossDbContext>()
				.UseSqlServer("Server=none.invalid;Database=none;Integrated Security=true").Options);
			foreach (var t in NewEntities)
			{
				var e = db.Model.FindEntityType(t)!;
				Assert.Equal(t.Name + "s", e.GetTableName());
				Assert.Empty(e.GetProperties().Where(p => p.IsShadowProperty()).Select(p => t.Name + "." + p.Name));
			}
			Assert.Empty(db.Model.FindEntityType(typeof(FixedAsset))!.GetProperties().Where(p => p.IsShadowProperty()).Select(p => p.Name));
			Assert.Equal("date", db.Model.FindEntityType(typeof(FixedAssetUsage))!.FindProperty(nameof(FixedAssetUsage.PeriodDate))!.GetColumnType());
			Assert.Equal("date", db.Model.FindEntityType(typeof(FixedAssetAdjustment))!.FindProperty(nameof(FixedAssetAdjustment.EffectiveDate))!.GetColumnType());
		}

		// ------------------------------------------------------------ screens

		private static readonly Dictionary<string, string> ActionPerm = new()
		{
			["SaveAssetCategory"] = "manage", ["RevalueAsset"] = "manage", ["ImpairAsset"] = "manage", ["TransferAsset"] = "manage",
			["DisposeAsset"] = "manage", ["SaveAssetUsage"] = "post", ["CreateFixedAsset"] = "post",
		};

		public static IEnumerable<object[]> Actions() => ActionPerm.Keys.Select(k => new object[] { k });

		[Theory]
		[MemberData(nameof(Actions))]
		public void Each_action_is_gated_with_the_right_permission(string action)
		{
			var m = typeof(AccountingController).GetMethods().Single(x => x.Name == action && x.DeclaringType == typeof(AccountingController));
			Assert.Equal(ActionPerm[action], m.CustomAttributes.Single(x => x.AttributeType.Name == "AccPermAttribute").ConstructorArguments[0].Value);
			Assert.Contains(m.CustomAttributes, x => x.AttributeType.Name == "HttpPostAttribute");
			Assert.Contains(m.CustomAttributes, x => x.AttributeType.Name == "ValidateAntiForgeryTokenAttribute");
		}

		private static readonly string[] Views = { "FixedAssets.cshtml", "FixedAssetDetail.cshtml", "AssetCategories.cshtml" };

		[Fact]
		public void Every_save_asks_first_shows_its_refusal_under_the_field_and_the_lists_search_and_page()
		{
			foreach (var v in Views)
			{
				var s = Src("Views", "Accounting", v);
				foreach (Match f in Regex.Matches(s, @"<form asp-action=""(\w+)"" method=""post""[^>]*>"))
					Assert.True(f.Value.Contains("data-cb-confirm"), v + ": " + f.Groups[1].Value + " saves without asking");
				Assert.DoesNotContain("confirm(", s);
				Assert.DoesNotContain("ki-plus", s);
				Assert.DoesNotMatch("#fef3e2|#b96a00|#13433a|#50cd89|#ffc700", s);   // no amber, no green
				Assert.Contains("invalid-feedback d-block", s);
			}
			Assert.DoesNotContain("2026-06-01", Src("Views", "Accounting", "FixedAssetDetail.cshtml"));   // the dispose date was fixed
			Assert.DoesNotContain("history.IndexOf", Src("Views", "Accounting", "FixedAssetDetail.cshtml"));   // the period, not a row number
			foreach (var v in new[] { "FixedAssets.cshtml", "AssetCategories.cshtml" }) Assert.Contains("class=\"pagination\"", Src("Views", "Accounting", v));
		}

		[Fact]
		public void Every_string_has_its_three_translations()
		{
			var keys = typeof(FixedAssetService).GetFields().Concat(typeof(DepreciationSchedule).GetFields())
				.Where(f => f.IsLiteral && f.Name.StartsWith("Msg", StringComparison.Ordinal)).Select(f => (string)f.GetRawConstantValue()!).ToList();
			foreach (var v in Views)
			{
				var s = Src("Views", "Accounting", v);
				keys.AddRange(Regex.Matches(s, @"SR\[""((?:[^""\\]|\\.)*)""").Select(m => m.Groups[1].Value));
				keys.AddRange(Regex.Matches(s, @"SR\.GetString\(""((?:[^""\\]|\\.)*)""").Select(m => m.Groups[1].Value));
			}
			keys.AddRange(Regex.Matches(Src("Controllers", "AccountingController.FixedAssets.cs"), @"L\[""((?:[^""\\]|\\.)*)""").Select(m => m.Groups[1].Value));
			keys = keys.Distinct().ToList();
			Assert.True(keys.Count > 100, keys.Count.ToString());
			foreach (var lang in new[] { "ar", "en", "fr" })
			{
				var have = Regex.Matches(Src("Resources", "SharedResources." + lang + ".resx"), @"<data name=""([^""]*)""").Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value)).ToHashSet(StringComparer.Ordinal);
				Assert.Empty(keys.Where(k => !have.Contains(k)).Select(k => lang + ": " + k));
			}
			var ar = System.Xml.Linq.XDocument.Parse(Src("Resources", "SharedResources.ar.resx")).Root!.Elements("data")
				.GroupBy(d => (string)d.Attribute("name")!).ToDictionary(g => g.Key, g => (string?)g.First().Element("value") ?? "");
			Assert.Empty(keys.Where(k => ar.TryGetValue(k, out var v) && v.Contains('ـ')));
			Assert.DoesNotContain("return (false, \"اسم", Src("BL", "FixedAssetService.cs"));   // a refusal is English text the screen translates
		}

		[Fact]
		public void The_assistant_and_the_container_know_the_feature()
		{
			var skill = Src("AiSkills", "manage-fixed-assets", "SKILL.md").Replace("\r\n", "\n");
			Assert.StartsWith("---\nname: manage-fixed-assets\n", skill);
			Assert.Contains("never records, revalues, impairs, moves or disposes", skill);
			var ctx = Src("Models", "Context", "CrossDbContext.cs");
			foreach (var t in NewEntities) Assert.Contains("DbSet<Accounting." + t.Name + "> " + t.Name + "s", ctx);
		}

		private static string Src(params string[] parts) => File.ReadAllText(Path.Combine(new[] { Root(), "CrossBuy" }.Concat(parts).ToArray()));
		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return d?.FullName ?? throw new InvalidOperationException("repo root not found");
		}
	}
}
