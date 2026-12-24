using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// SQL-122: the cash limit follows the company's country and is a setting (owner 2026-12-20). No limit (the default)
	// changes nothing; a limit holds a bill's cash in all, and a patient's cash deposits in one day. Pure: no database.
	public class HospitalCashLimitTests
	{
		public static IEnumerable<object?[]> Cases() => new[]
		{
			new object?[] { null, 0m, 500m, false, null },                    // no limit: as before
			new object?[] { 10m, 0m, 10m, false, null },                      // up to the limit
			new object?[] { 10m, 0m, 10.001m, false, "10|10" },               // one fils over
			new object?[] { 10m, 6m, 4m, false, null },                       // a second cash payment that fits
			new object?[] { 10m, 6m, 5m, false, "10|4" },                     // splitting does not get round it: 4 more allowed
			new object?[] { 10m, 12m, 1m, false, "10|0" },                    // already over (taken before the limit was set): none more
			new object?[] { 0m, 0m, 1m, false, "0|0" },                       // zero: no cash at all
			new object?[] { 10m, 8m, 3m, true, "10|2" },                      // deposits: the day's cash counts
		};

		[Theory, MemberData(nameof(Cases))]
		public void Cash_within_the_limit_is_taken_and_above_it_is_refused_with_what_is_left(decimal? limit, decimal already, decimal now, bool deposit, string? said)
		{
			var r = HospitalCashLimitRules.Refusal(limit, already, now, deposit);
			if (said == null) { Assert.Null(r); return; }
			Assert.NotNull(r);
			Assert.Equal(deposit ? HospitalCashLimitRules.OnDeposit : HospitalCashLimitRules.OnBill, r!.Value.Key);
			Assert.Equal(said, string.Join("|", r.Value.Args));
		}

		[Fact]
		public void The_setting_is_checked_and_the_country_names_its_law()
		{
			Assert.Null(HospitalCashLimitRules.LimitRefusal(null));
			Assert.Null(HospitalCashLimitRules.LimitRefusal(0m));
			Assert.Null(HospitalCashLimitRules.LimitRefusal(10m));
			Assert.NotNull(HospitalCashLimitRules.LimitRefusal(-0.001m));
			Assert.Equal(10m, HospitalCashLimitRules.Known("Kuwait")!.Value.Amount);
			Assert.Equal(10m, HospitalCashLimitRules.Known(" kuwait ")!.Value.Amount);
			Assert.Null(HospitalCashLimitRules.Known("Egypt"));   // no law known: the screen suggests nothing
			Assert.Null(HospitalCashLimitRules.Known(null));
		}

		[Fact]
		public void Both_cash_doors_ask_the_limit_and_the_slice_adds_the_column()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			string root = d?.FullName ?? throw new InvalidOperationException("repo root not found");
			string Src(string p) => File.ReadAllText(Path.Combine(root, p));
			Assert.Contains("HospitalCashLimitRules.Refusal(s.CashLimit, cashAlready, baseAmount, deposit: false)", Src("CrossBuy/BL/Hospital/HospitalBillingService.cs"));
			Assert.Contains("HospitalCashLimitRules.Refusal(s.CashLimit, cashToday, amount, deposit: true)", Src("CrossBuy/BL/Hospital/HospitalDepositService.cs"));
			var sql = Src("CrossBuy/deploy/sql/hospital_cash_limit.sql");
			Assert.Contains("ADD CashLimit decimal(18,3) NULL", sql);
			Assert.Contains("CHECK (CashLimit IS NULL OR CashLimit >= 0)", sql);
			var p = HospitalSliceParity.Model(HospitalBillingModel.Configure).FindEntityType(typeof(HospitalBillingSettings))!.FindProperty(nameof(HospitalBillingSettings.CashLimit))!;
			Assert.Equal((18, 3, true), (p.GetPrecision(), p.GetScale(), p.IsNullable));
			Assert.Contains("\"sliceId\": \"SQL-122\"", Src("governance/registry/sql-slices.json"));
			foreach (var r in new[] { "", ".en", ".ar", ".fr" })
			{
				var resx = Src("CrossBuy/Resources/HospitalResources" + r + ".resx");
				foreach (var k in new[] { HospitalCashLimitRules.OnBill, HospitalCashLimitRules.OnDeposit, "The cash limit is zero or more", "Ministerial Decision 110/2026 (in force since 13 July 2026)" })
					Assert.Contains("name=\"" + k + "\"", resx);
			}
		}

		// SQL-143 (owner's second review): «no cash at all above the limit». Off, nothing changes; on, a bill above the
		// limit takes no cash, one at or under it is unchanged; a card payment is never refused by it.
		public static IEnumerable<object?[]> WholeBill() => new[]
		{
			new object?[] { 10m, false, 25m, 5m, null },          // off (the default): the SQL-122 rule alone
			new object?[] { 10m, true, 25m, 5m, "25|10" },        // on: no cash at all, even under the limit
			new object?[] { 10m, true, 10m, 10m, null },          // a bill at the limit: as before
			new object?[] { 10m, true, 9.5m, 2m, null },          // under: as before
			new object?[] { 10m, true, 25m, 0m, null },           // nothing in cash: nothing to refuse
			new object?[] { null, true, 25m, 5m, null },          // no limit: no rule
			new object?[] { 0m, true, 0.001m, 0.001m, "0.001|0" }, // a zero limit with the switch: no cash on any bill
		};

		[Theory, MemberData(nameof(WholeBill))]
		public void Above_the_limit_with_the_switch_on_a_bill_takes_no_cash_at_all(decimal? limit, bool on, decimal total, decimal cash, string? said)
		{
			var r = HospitalCashLimitRules.WholeBillRefusal(limit, on, total, cash);
			if (said == null) { Assert.Null(r); return; }
			Assert.Equal(HospitalCashLimitRules.WholeBill, r!.Value.Key);
			Assert.Equal(said, string.Join("|", r.Value.Args));
		}

		[Fact]
		public void The_switch_needs_a_limit_and_is_off_by_default()
		{
			Assert.Equal(HospitalCashLimitRules.NeedsLimit, HospitalCashLimitRules.SwitchRefusal(null, true));
			Assert.Null(HospitalCashLimitRules.SwitchRefusal(null, false));
			Assert.Null(HospitalCashLimitRules.SwitchRefusal(10m, true));
			Assert.False(new HospitalBillingSettings().NoCashAboveLimit);
			Assert.False(new HospitalBillingSettingsInput().NoCashAboveLimit);
			var p = HospitalSliceParity.Model(HospitalBillingModel.Configure).FindEntityType(typeof(HospitalBillingSettings))!.FindProperty(nameof(HospitalBillingSettings.NoCashAboveLimit))!;
			Assert.False(p.IsNullable);
		}

		[Fact]
		public void The_bill_door_asks_the_switch_before_the_limit_and_the_slice_defaults_it_off()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			string root = d?.FullName ?? throw new InvalidOperationException("repo root not found");
			string Src(string p) => File.ReadAllText(Path.Combine(root, p));
			var svc = Src("CrossBuy/BL/Hospital/HospitalBillingService.cs");
			int whole = svc.IndexOf("HospitalCashLimitRules.WholeBillRefusal(s.CashLimit, s.NoCashAboveLimit, billTotal, baseAmount)"), part = svc.IndexOf("HospitalCashLimitRules.Refusal(s.CashLimit, cashAlready, baseAmount, deposit: false)");
			Assert.True(whole > 0 && whole < part);
			Assert.Contains("row.NoCashAboveLimit = input.NoCashAboveLimit;", svc);
			var sql = Src("CrossBuy/deploy/sql/hospital_cash_ban_and_interaction_approval.sql");
			Assert.Contains("ADD NoCashAboveLimit bit NOT NULL", sql);
			Assert.Contains("DEFAULT (0)", sql);
			foreach (var r in new[] { "", ".en", ".ar", ".fr" })
			{
				var resx = Src("CrossBuy/Resources/HospitalResources" + r + ".resx");
				foreach (var k in new[] { HospitalCashLimitRules.WholeBill, HospitalCashLimitRules.NeedsLimit, "No cash at all when the bill is above the limit" })
					Assert.Contains("name=\"" + k + "\"", resx);
			}
		}
	}
}
