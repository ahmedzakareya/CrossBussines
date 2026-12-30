using System;
using System.Globalization;
using System.IO;
using System.Linq;
using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg114 - cash on a foreign-currency bill is taken in that currency's coins (the sg99 leftover). The coin is the bill
	// currency's own setting (Currencies.CashStep; none set: exact, as before). The rounding is posted at the day's rate to the
	// cash rounding account in the same receipt entry, kept on the payment in both currencies, and shown on the bill and on
	// the shift beside the drawer, never in it.
	// ==========================================================================================
	public class HospitalSg114ForeignCashRoundingTests
	{
		static string Root => TestSourceRoot.Find();
		static string Src(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root, "CrossBuy" }.Concat(p).ToArray())).Replace("\r\n", "\n");
		static string Billing => Src("BL", "Hospital", "HospitalBillingService.cs");
		static string Sql => Src("deploy", "sql", "hospital_foreign_cash_rounding.sql");
		static decimal P(string x) => decimal.Parse(x, CultureInfo.InvariantCulture);

		static string Body(string src, string signature)
		{
			int i = src.IndexOf(signature, StringComparison.Ordinal);
			Assert.True(i >= 0, "missing: " + signature);
			int open = src.IndexOf('{', i), depth = 0;
			for (int k = open; k < src.Length; k++)
			{
				if (src[k] == '{') depth++;
				else if (src[k] == '}' && --depth == 0) return src.Substring(open, k - open + 1);
			}
			throw new Xunit.Sdk.XunitException("unbalanced: " + signature);
		}

		// ---------------- the arithmetic ----------------

		[Theory]
		// USD 12.37 due, the coin 0.25: 12.25 taken, 0.12 rounded down; closed at 0.305, paid at 0.307 (KWD, 3 decimals)
		[InlineData("12.25", "0.12", "0.307", "0.305", "3.761", "0.037", "3.773")]
		// rounded up: 12.13 due, 12.25 taken (-0.12); the rate fell
		[InlineData("12.25", "-0.12", "0.300", "0.305", "3.675", "-0.036", "3.700")]
		// no rounding: as before sg114 (money at today's rate, the receivable at the closing rate)
		[InlineData("10.00", "0", "0.307", "0.305", "3.070", "0.000", "3.050")]
		// the same rate: no exchange difference at all
		[InlineData("20.00", "0.10", "0.305", "0.305", "6.100", "0.031", "6.131")]
		public void A_foreign_cash_receipt_converts_money_and_rounding_at_today_s_rate_and_the_receivable_at_the_closing_rate(
			string amount, string rounding, string today, string closing, string money, string baseRounding, string receivable)
		{
			var r = HospitalBillingService.ForeignReceipt(P(amount), P(rounding), P(today), P(closing), 3);
			Assert.Equal((P(money), P(baseRounding), P(receivable)), (r.Money, r.Rounding, r.Receivable));
		}

		[Theory]
		[InlineData("12.25", "0.12", "0.307", "0.305")]
		[InlineData("12.25", "-0.12", "0.300", "0.305")]
		[InlineData("20.00", "0.10", "0.305", "0.305")]
		[InlineData("7.50", "0.03", "0.2995", "0.3105")]
		public void The_foreign_receipt_entry_balances_with_the_rounding_on_its_own_account_and_the_rest_as_exchange_difference(
			string amount, string rounding, string today, string closing)
		{
			const int cash = 1, recv = 2, fx = 3, round = 4;
			var r = HospitalBillingService.ForeignReceipt(P(amount), P(rounding), P(today), P(closing), 3);
			var lines = HospitalBillingService.ReceiptLines(cash, recv, fx, round, r.Money, r.Receivable, r.Rounding, true, "RCPT-1");
			Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
			Assert.All(lines, l => Assert.True(l.Debit >= 0 && l.Credit >= 0 && (l.Debit == 0) != (l.Credit == 0)));
			Assert.Equal(r.Money, lines.Single(l => l.AccountId == cash).Debit);
			Assert.Equal(r.Receivable, lines.Single(l => l.AccountId == recv).Credit);
			var rl = lines.Single(l => l.AccountId == round);
			Assert.Equal(Math.Abs(r.Rounding), rl.Debit + rl.Credit);
			Assert.Equal(r.Rounding > 0, rl.Debit > 0);   // rounded down: the facility absorbs it (Dr), as sg99
			decimal diff = r.Money + r.Rounding - r.Receivable;
			Assert.Equal(diff == 0 ? 0 : 1, lines.Count(l => l.AccountId == fx));
			if (diff != 0) { var f = lines.Single(l => l.AccountId == fx); Assert.Equal(Math.Abs(diff), f.Debit + f.Credit); Assert.Equal(diff > 0, f.Credit > 0); }
		}

		[Fact]
		public void A_bill_in_the_facility_s_currency_posts_exactly_as_sg99()
		{
			// no exchange line, whatever the rounding
			var lines = HospitalBillingService.ReceiptLines(1, 2, 3, 4, 1.685m, 1.686m, 0.001m, false, "RCPT-1");
			Assert.Equal(0, lines.Count(l => l.AccountId == 3));
			Assert.Equal(1.686m, lines.Single(l => l.AccountId == 2).Credit);
			Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
		}

		[Fact]
		public void The_bill_s_currency_coin_is_the_same_rule_as_sg99_in_its_own_decimals()
		{
			Assert.Null(CashRounding.StepRefusal(0.25m, "USD", 2));
			var (rounding, key, _) = CashRounding.ForCash(12.37m, 12.25m, 0.25m, 2);
			Assert.Null(key);
			Assert.Equal(0.12m, rounding);
			var (_, key2, args2) = CashRounding.ForCash(12.37m, 12.30m, 0.25m, 2);
			Assert.Equal("Cash is taken in whole coins of {0}; to settle the bill take {1}", key2);
			Assert.Equal("12.25", args2![1]);   // in the bill currency's two decimals
		}

		// ---------------- the collect ----------------

		[Fact]
		public void Collect_takes_a_foreign_bill_s_cash_in_its_currency_s_coins_and_posts_the_rounding_at_today_s_rate()
		{
			var c = Body(Billing, "public async Task<HospitalResult> CollectAsync(");
			Assert.Contains("var cr = await CashRoundingAsync(ctx, ct, v.Foreign ? v.Bill.CurrencyId : null);", c, StringComparison.Ordinal);
			Assert.Contains("int dec = v.Foreign ? await CurrencyDecimalsAsync(v.Bill.CurrencyId, ct)", c, StringComparison.Ordinal);
			Assert.Contains("(baseAmount, baseRounding, receivable) = ForeignReceipt(amountIn, rounding, today, closing, dec);", c, StringComparison.Ordinal);
			// the exchange account is asked for whenever money and rounding together differ from the receivable
			Assert.Contains("if (baseAmount + baseRounding != receivable && s.FxDifferenceAccountId == null) return HospitalResult.Fail(\"Map the exchange-difference account in billing settings\");", c, StringComparison.Ordinal);
			Assert.Contains("BaseRounding = v.Foreign && rounding != 0m ? baseRounding : null,", c, StringComparison.Ordinal);
			Assert.Contains("roundingAccount, baseAmount, receivable, baseRounding, v.Foreign, pay.ReceiptNo);", c, StringComparison.Ordinal);
			// the cash limit still weighs only the coins taken
			Assert.Contains("HospitalCashLimitRules.Refusal(s.CashLimit, cashAlready, baseAmount, deposit: false)", c, StringComparison.Ordinal);
			// a foreign bill is still collected only after it is closed, at its closing rate
			Assert.Contains("return HospitalResult.Fail(\"A foreign-currency bill is collected after it is closed\");", c, StringComparison.Ordinal);
		}

		[Fact]
		public void A_foreign_currency_with_no_coin_is_taken_exact_and_the_account_rule_holds_for_every_currency()
		{
			var r = Body(Billing, "public async Task<(decimal? Step, int? AccountId, HospitalResult? Refusal)> CashRoundingAsync(");
			Assert.Contains("if (!s.RoundCash) return (null, null, null);", r, StringComparison.Ordinal);
			Assert.Contains("foreignStep = await _db.Currencies.AsNoTracking().Where(c => c.ID == fc).Select(c => c.CashStep).FirstOrDefaultAsync(ct);", r, StringComparison.Ordinal);
			Assert.Contains("if (foreignStep == null) return (null, null, null);", r, StringComparison.Ordinal);
			// the account is checked before either coin is used: a foreign coin never skips it
			int acc = r.IndexOf("HospitalResult.Fail(\"The cash rounding account is not mapped or no longer active; map it in billing settings\")", StringComparison.Ordinal);
			int foreignReturn = r.IndexOf("if (foreignStep is decimal f) return (f, acc, null);", StringComparison.Ordinal);
			Assert.True(acc > 0 && foreignReturn > acc);
			Assert.DoesNotContain("??", r, StringComparison.Ordinal);
			Assert.DoesNotContain("OverShort", r, StringComparison.Ordinal);
		}

		// ---------------- the screens ----------------

		[Fact]
		public void The_bill_offers_a_foreign_bill_s_cash_in_its_coins_and_shows_the_rounding_in_both_currencies()
		{
			Assert.Contains("ViewBag.CashStep = await _billing.CashStepAsync(ctx, ct, v.Foreign ? v.Bill.CurrencyId : null);", Src("Controllers", "HospitalController.Billing.cs"), StringComparison.Ordinal);
			var v = Src("Views", "Hospital", "Bill.cshtml");
			Assert.Contains("@if (pay.BaseRounding is decimal brd) {<span data-pay-base-rounding> · <span class=\"hp-num\" dir=\"ltr\">@(brd > 0 ? \"+\" : \"−\")@MF(Math.Abs(brd))</span>&nbsp;@facCur</span>}", v, StringComparison.Ordinal);
		}

		[Fact]
		public void The_shift_shows_the_rounding_in_the_facility_s_currency_beside_the_drawer_never_in_it()
		{
			var shift = Body(Billing, "public async Task<HospitalShiftSummary?> ShiftSummaryAsync(");
			Assert.Contains("var rounding = pays.Sum(p => p.BaseRounding ?? (p.BaseAmount == null ? p.Rounding ?? 0m : 0m));", shift, StringComparison.Ordinal);
			Assert.Contains("s.OpeningFloat + cash, pays.Count(p => p.Method != HospitalPaymentMethods.Deposit) + deposits, rounding);", shift, StringComparison.Ordinal);
			var v = Src("Views", "Hospital", "CashierReview.cshtml");   // SQL-205: the supervisor's screen; the cashier sees no amount
			Assert.Contains("@if (r.Money.Rounding != 0m)", v, StringComparison.Ordinal);
			Assert.Contains("<span data-shift-rounding>", v, StringComparison.Ordinal);
			Assert.Contains("@T[\"Cash rounding (settled besides the coins; not in the drawer)\"]", v, StringComparison.Ordinal);
			// the variance is still counted against the float and the coins only
			Assert.Contains("HospitalShiftRules.Difference(s.CountedCash!.Value, money.Expected, s.FloatVariance)", Src("BL", "Hospital", "HospitalCashierShiftService.cs"), StringComparison.Ordinal);
		}

		[Fact]
		public void The_shift_line_is_said_in_every_language()
		{
			foreach (var lang in new[] { ".en", ".ar", ".fr" })
			{
				var x = Src("Resources", "HospitalResources" + lang + ".resx");
				var m = System.Text.RegularExpressions.Regex.Match(x, "<data name=\"Cash rounding \\(settled besides the coins; not in the drawer\\)\" xml:space=\"preserve\">\\s*<value>([^<]+)</value>");
				Assert.True(m.Success, lang);
				if (lang == ".ar") Assert.Matches("[\\u0600-\\u06FF]", m.Groups[1].Value);
			}
		}

		// ---------------- the slice ----------------

		[Fact]
		public void The_payment_keeps_its_foreign_rounding_in_the_type_its_slice_creates()
		{
			var model = HospitalSliceParity.Model(HospitalBillingModel.Configure);
			var p = model.FindEntityType(typeof(HospitalPayment))!.FindProperty(nameof(HospitalPayment.BaseRounding))!;
			Assert.Equal((typeof(decimal?), 18, 4), (p.ClrType, p.GetPrecision(), p.GetScale()));
			Assert.Contains("ALTER TABLE dbo.HospitalPayments ADD BaseRounding decimal(18,4) NULL;", Sql, StringComparison.Ordinal);
			Assert.Contains("CHECK (BaseRounding IS NULL OR (Rounding IS NOT NULL AND BaseAmount IS NOT NULL))", Sql, StringComparison.Ordinal);
			Assert.Contains("THROW 53960,", Sql, StringComparison.Ordinal);
			Assert.Contains("THROW 53961,", Sql, StringComparison.Ordinal);
			Assert.Contains("is_not_trusted = 0 AND is_disabled = 0", Sql, StringComparison.Ordinal);
			Assert.Contains("BEGIN TRANSACTION;", Sql, StringComparison.Ordinal);
			Assert.Contains("COMMIT TRANSACTION;", Sql, StringComparison.Ordinal);
			var reg = File.ReadAllText(Path.Combine(Root, "governance", "registry", "sql-slices.json"));
			Assert.Contains("\"slice\": \"hospital_foreign_cash_rounding.sql\"", reg, StringComparison.Ordinal);
		}
	}
}
