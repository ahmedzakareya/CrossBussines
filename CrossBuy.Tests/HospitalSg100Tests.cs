using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using CrossBuy.BL;
using Xunit;

namespace CrossBuy.Tests
{
	// sg100 (2026-12-26): three things the sg99 live proof found.
	//  1. The coin refusal wrote the amount that settles the bill as 1.28 while the screen showed 1.280: amounts in a cash
	//     refusal are written in the currency's decimals; the coin keeps its own form.
	//  2. The Arabic hint said "rounded to the currency 0.005": it names the smallest coin, as the settings card does.
	//  3. The chart of accounts offered New account and Edit to a user whose POST AccPerm("manage") then refused: a screen
	//     must match its POST guard, so both buttons and both dialogs are drawn only with the manage right.
	public class HospitalSg100Tests
	{
		static string Root => TestSourceRoot.Find();
		static string Src(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root, "CrossBuy" }.Concat(p).ToArray()));

		[Fact]
		public void A_cash_refusal_writes_amounts_in_the_currency_s_decimals_and_the_coin_in_its_own_form()
		{
			var kwd = CashRounding.ForCash(1.282m, 1.282m, 0.005m, 3);
			Assert.Equal("Cash is taken in whole coins of {0}; to settle the bill take {1}", kwd.Key);
			Assert.Equal(new object[] { "0.005", "1.280" }, kwd.Args);
			var sar = CashRounding.ForCash(10.1m, 10.05m, 0.25m, 2);
			Assert.Equal(new object[] { "0.25", "10.00" }, sar.Args);
			Assert.Equal(new object[] { "1.686" }, CashRounding.ForCash(1.686m, 2m, 0.005m, 3).Args);   // more than owed
			Assert.Equal(new object[] { "0.002" }, CashRounding.ForCash(0.002m, 0.005m, 0.005m, 3).Args);   // below half a coin
			Assert.Equal(new object[] { "0.005", "1.280" }, CashRounding.ForCash(1.282m, 1.282m, 0.005m).Args);   // default: 3
		}

		[Fact]
		public void Collect_passes_the_facility_currency_s_decimals_to_the_cash_rule()
		{
			var b = Src("BL", "Hospital", "HospitalBillingService.cs");
			var i = b.IndexOf("CashRounding.ForCash(v.Totals.Due, amount, coin, dec)", StringComparison.Ordinal);
			Assert.True(i > 0);
			var before = b.Substring(Math.Max(0, i - 300), 300);
			// sg114: a foreign-currency bill's cash is ruled in its own currency's decimals, a facility bill's in the facility's
			Assert.Contains("int dec = v.Foreign ? await CurrencyDecimalsAsync(v.Bill.CurrencyId, ct)", before, StringComparison.Ordinal);
			Assert.Contains(": _pricing == null ? 3 : (await _pricing.FacilityCurrencyAsync(ctx, ct)).Decimals;", before, StringComparison.Ordinal);
			Assert.DoesNotContain("Fmt(toCoin)", Src("BL", "CashRounding.cs"), StringComparison.Ordinal);
		}

		[Fact]
		public void The_arabic_cash_hint_names_the_smallest_coin()
		{
			var ar = Src("Resources", "HospitalResources.ar.resx");
			var m = Regex.Match(ar, @"<data name=""Cash due, rounded to the coin \{0\}: \{1\}""[^>]*>\s*<value>([^<]*)</value>");
			Assert.True(m.Success);
			Assert.Contains("\u0623\u0635\u063a\u0631 \u0639\u0645\u0644\u0629 \u0645\u0639\u062f\u0646\u064a\u0629", m.Groups[1].Value, StringComparison.Ordinal);
			Assert.DoesNotContain("\u0625\u0644\u0649 \u0627\u0644\u0639\u0645\u0644\u0629", m.Groups[1].Value, StringComparison.Ordinal);
		}

		[Fact]
		public void The_chart_offers_new_account_and_edit_only_with_the_manage_right_its_posts_require()
		{
			var c = Src("Controllers", "AccountingController.cs");
			foreach (var action in new[] { "CreateAccount", "EditAccount" })
				Assert.Matches(new Regex(@"\[CrossBuy\.Models\.AccPerm\(""manage""\)\]\s*public async Task<IActionResult> " + action + @"\("), c);
			var get = c.Substring(c.IndexOf("public async Task<IActionResult> ChartOfAccounts()", StringComparison.Ordinal), 900);
			Assert.Contains("ViewBag.CanManage = await _access.CanAsync(\"manage\");", get, StringComparison.Ordinal);

			var v = Src("Views", "Accounting", "ChartOfAccounts.cshtml");
			Assert.Contains("bool canManage = ViewBag.CanManage is true;", v, StringComparison.Ordinal);
			// each of the four pieces sits inside an @if (canManage) block: the New account button, the Edit button, both dialogs
			foreach (var piece in new[] { "data-bs-target=\"#mNewAcc\"", "id=\"coaEdit\"", "<form asp-action=\"CreateAccount\"", "<form asp-action=\"EditAccount\"" })
			{
				int at = v.IndexOf(piece, StringComparison.Ordinal);
				Assert.True(at > 0, piece);
				int open = v.LastIndexOf("@if (canManage)", at, StringComparison.Ordinal);
				Assert.True(open > 0, piece);
				// no block closes between the guard and the piece: count braces from the guard's own brace
				int brace = v.IndexOf('{', open), depth = 0;
				for (int k = brace; k < at; k++) { if (v[k] == '{') depth++; else if (v[k] == '}') depth--; }
				Assert.True(depth > 0, piece);
			}
			// the edit wiring tolerates the button's absence
			Assert.Contains("if (coaEdit) coaEdit.addEventListener('click'", v, StringComparison.Ordinal);
			Assert.DoesNotContain("document.getElementById('coaEdit').addEventListener", v, StringComparison.Ordinal);
		}
	}
}
