using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg99 - cash is taken in the coins a drawer holds. A bill computed to the fils (0.071, 1.686, 0.214) was taken in cash to
	// the fils, the smallest coin being 0.005, so shift 5 could only close 0.001 short. Each currency now names its smallest
	// coin (Currencies.CashStep); where the hospital turns cash rounding on, cash that settles a bill pays the due rounded to
	// the coin (PricingService.PriceRound, away from zero), and the difference posts to its own account in the receipt entry,
	// through IHospitalLedger. Card and transfer stay exact; the shift counts the coins only.
	// ==========================================================================================
	public class HospitalSg99CashRoundingTests
	{
		static string Root => TestSourceRoot.Find();
		static string Src(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root, "CrossBuy" }.Concat(p).ToArray()));
		static string Billing => Src("BL", "Hospital", "HospitalBillingService.cs");
		static string Sql => Src("deploy", "sql", "hospital_cash_rounding.sql");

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

		// ---------------- the rule ----------------

		[Theory]
		[InlineData("1.686", "1.685")]   // the shift-5 amounts
		[InlineData("0.214", "0.215")]
		[InlineData("0.071", "0.070")]
		[InlineData("17.750", "17.750")]   // already on a coin
		[InlineData("1.6875", "1.690")]   // the midpoint goes away from zero
		public void What_is_due_is_rounded_to_the_coin(string due, string toCoin)
			=> Assert.Equal(decimal.Parse(toCoin, System.Globalization.CultureInfo.InvariantCulture),
				CashRounding.ToCoin(decimal.Parse(due, System.Globalization.CultureInfo.InvariantCulture), 0.005m));

		[Fact]
		public void Cash_that_settles_pays_the_due_rounded_and_the_rest_is_rounding()
		{
			Assert.Equal((0.001m, (string?)null), Pick(CashRounding.ForCash(1.686m, 1.685m, 0.005m)));   // rounded down: the facility absorbs 0.001
			Assert.Equal((-0.001m, (string?)null), Pick(CashRounding.ForCash(0.214m, 0.215m, 0.005m)));   // rounded up: the patient paid 0.001 more
			Assert.Equal((0m, (string?)null), Pick(CashRounding.ForCash(17.75m, 17.75m, 0.005m)));   // on a coin already: nothing to round
			Assert.Equal((0m, (string?)null), Pick(CashRounding.ForCash(1.686m, 1m, 0.005m)));   // a part, in whole coins
		}

		static (decimal, string?) Pick((decimal Rounding, string? Key, object[]? Args) r) => (r.Rounding, r.Key);

		[Fact]
		public void Cash_off_the_coin_more_than_due_or_below_half_a_coin_is_refused()
		{
			var exact = CashRounding.ForCash(1.686m, 1.686m, 0.005m);
			Assert.Equal("Cash is taken in whole coins of {0}; to settle the bill take {1}", exact.Key);
			Assert.Equal(new object[] { "0.005", "1.685" }, exact.Args);
			Assert.Equal("Cash is taken in whole coins of {0}; to settle the bill take {1}", CashRounding.ForCash(1.686m, 1.001m, 0.005m).Key);
			Assert.Equal("The amount is more than the patient owes ({0})", CashRounding.ForCash(1.686m, 2m, 0.005m).Key);
			var tiny = CashRounding.ForCash(0.002m, 0.005m, 0.005m);
			Assert.Equal("What is due ({0}) is less than half the smallest coin; take it by card or transfer", tiny.Key);
		}

		[Fact]
		public void A_currency_s_smallest_coin_is_one_of_its_counted_coins_and_a_whole_number_of_units()
		{
			Assert.Null(CashRounding.StepRefusal(null, "KWD", 3));   // empty: exact cash
			Assert.Null(CashRounding.StepRefusal(0.005m, "KWD", 3));
			Assert.Null(CashRounding.StepRefusal(0.25m, "EGP", 2));
			Assert.Equal("The smallest coin is above zero", CashRounding.StepRefusal(0m, "KWD", 3)!.Value.Key);
			Assert.Equal("The smallest coin is a whole number of the currency's units ({0})", CashRounding.StepRefusal(0.005m, "EGP", 2)!.Value.Key);
			var notACoin = CashRounding.StepRefusal(0.03m, "KWD", 3)!.Value;
			Assert.Equal("The smallest coin is one of the coins the till is counted in: {0}", notACoin.Key);
			Assert.StartsWith("0.005, 0.01, 0.02", (string)notACoin.Args[0], StringComparison.Ordinal);   // smallest first
		}

		[Fact]
		public void The_shift_count_and_the_coin_read_one_list()
		{
			foreach (var code in new[] { "KWD", "SAR", "AED", "EGP", "JOD", "USD" })
				Assert.Equal(CashRounding.Coins(code), HospitalBillingService.Denominations(code));
			Assert.Contains("public static IReadOnlyList<decimal> Denominations(string? currencyCode) => CashRounding.Coins(currencyCode);", Billing, StringComparison.Ordinal);
			// the rounding reuses the retail price step, never a second formula and never ICurrencyRounding
			var rule = Src("BL", "CashRounding.cs");
			Assert.Contains("PricingService.PriceRound(due, step)", rule, StringComparison.Ordinal);
			Assert.DoesNotContain("ICurrencyRounding _", rule, StringComparison.Ordinal);
		}

		// ---------------- the collect and its posting ----------------

		[Fact]
		public void Collect_rounds_only_cash_and_posts_the_rounding_in_the_receipt_entry()
		{
			var c = Body(Billing, "public async Task<HospitalResult> CollectAsync(");
			Assert.Contains("if (method == HospitalPaymentMethods.Cash)", c, StringComparison.Ordinal);
			// sg114: a foreign-currency bill in its own currency's coins
			Assert.Contains("var cr = await CashRoundingAsync(ctx, ct, v.Foreign ? v.Bill.CurrencyId : null);", c, StringComparison.Ordinal);
			Assert.Contains("if (cr.Refusal != null) return cr.Refusal;", c, StringComparison.Ordinal);
			Assert.Contains("CashRounding.ForCash(v.Totals.Due, amount, coin, dec)", c, StringComparison.Ordinal);   // sg100: in the currency's decimals
			Assert.Contains("else if (amount > v.Totals.Due) return HospitalResult.Fail(\"The amount is more than the patient owes ({0})\"", c, StringComparison.Ordinal);   // card and transfer: exact, as before
			Assert.Contains("receivable = amountIn + rounding, baseRounding = rounding;", c, StringComparison.Ordinal);
			Assert.Contains("Rounding = rounding == 0m ? null : rounding,", c, StringComparison.Ordinal);
			// the entry: the receipt lines, with the rounding account CashRoundingAsync vouched for - never the setting read raw,
			// never the drawer's over/short
			Assert.Contains("var postLines = ReceiptLines(debit.Value, s.ReceivableAccountId.Value, s.FxDifferenceAccountId, roundingAccount, baseAmount, receivable, baseRounding, v.Foreign, pay.ReceiptNo);", c, StringComparison.Ordinal);
			Assert.DoesNotContain("CashRoundingAccountId", c, StringComparison.Ordinal);
			Assert.DoesNotContain("CashOverShortAccountId", c, StringComparison.Ordinal);
			// one posting, through the hospital's only door into the ledger (JournalEntryService)
			Assert.Single(Regex.Matches(c, @"_ledger\.PostAsync\("));
			Assert.DoesNotContain("JournalEntries.Add", c, StringComparison.Ordinal);
			// and that door is the accounting journal engine, the one writer of the ledger
			Assert.Contains("await _journals.CreateAndPostNoTxAsync(new JournalEntryInput", Src("BL", "Hospital", "HospitalLedger.cs"), StringComparison.Ordinal);
		}

		[Theory]
		[InlineData("1.685", "1.686", "0.001", false)]   // rounded down: Dr cash 1.685 + Dr rounding 0.001 = Cr receivable 1.686
		[InlineData("0.215", "0.214", "-0.001", false)]   // rounded up: Dr cash 0.215 = Cr receivable 0.214 + Cr rounding 0.001
		[InlineData("17.750", "17.750", "0", false)]   // card, or cash on a coin: two lines, as before
		[InlineData("10.500", "10.000", "0", true)]   // a foreign bill: the rate difference, no rounding
		[InlineData("9.800", "10.000", "0", true)]
		public void A_receipt_entry_balances_and_the_rounding_has_its_own_account(string money, string receivable, string rounding, bool foreign)
		{
			decimal P(string x) => decimal.Parse(x, System.Globalization.CultureInfo.InvariantCulture);
			const int cash = 1, recv = 2, fx = 3, round = 4;
			var lines = HospitalBillingService.ReceiptLines(cash, recv, fx, round, P(money), P(receivable), P(rounding), foreign, "RCPT-1");
			Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
			Assert.All(lines, l => Assert.True(l.Debit >= 0 && l.Credit >= 0 && (l.Debit == 0) != (l.Credit == 0)));
			Assert.Equal(P(rounding) == 0 ? 0 : 1, lines.Count(l => l.AccountId == round));
			Assert.Equal(foreign && P(money) != P(receivable) ? 1 : 0, lines.Count(l => l.AccountId == fx));
			if (!foreign) Assert.Equal(P(receivable), lines.Single(l => l.AccountId == recv).Credit);
		}

		[Fact]
		public void Rounding_that_cannot_run_is_refused_aloud_and_never_falls_back()
		{
			var r = Body(Billing, "public async Task<(decimal? Step, int? AccountId, HospitalResult? Refusal)> CashRoundingAsync(");
			Assert.Contains("if (!s.RoundCash) return (null, null, null);", r, StringComparison.Ordinal);
			Assert.Contains("a.ID == acc && a.CompanyID == ctx.CompanyId && a.IsActive && a.IsPostable", r, StringComparison.Ordinal);
			Assert.Contains("HospitalResult.Fail(\"The cash rounding account is not mapped or no longer active; map it in billing settings\")", r, StringComparison.Ordinal);
			Assert.Contains("HospitalResult.Fail(\"The facility's currency has no smallest coin yet; set it on the Currencies screen in Accounting\")", r, StringComparison.Ordinal);
			Assert.Contains("return (step, acc, null);", r, StringComparison.Ordinal);
			Assert.DoesNotContain("??", r, StringComparison.Ordinal);   // no other account stands in
			Assert.DoesNotContain("OverShort", r, StringComparison.Ordinal);
			Assert.DoesNotContain("CashAccountId", r.Replace("CashRoundingAccountId", ""), StringComparison.Ordinal);
			Assert.DoesNotContain("RevenueAccountId", r, StringComparison.Ordinal);
			// the deposit desk says it too, rather than taking cash unchecked
			Assert.Contains("if (cr.Refusal != null) return cr.Refusal;", Src("BL", "Hospital", "HospitalDepositService.cs"), StringComparison.Ordinal);
		}

		[Fact]
		public void The_rounding_settles_the_bill_but_is_not_money_in_the_drawer()
		{
			Assert.Contains("payments.Sum(p => p.Settled)", Billing, StringComparison.Ordinal);
			var shift = Body(Billing, "public async Task<HospitalShiftSummary?> ShiftSummaryAsync(");
			Assert.Contains("p.BaseAmount ?? p.Amount", shift, StringComparison.Ordinal);
			Assert.DoesNotContain("Settled", shift, StringComparison.Ordinal);
			// sg114: the shift shows the rounding beside the drawer, never in it: what is expected is the float and the coins
			Assert.Contains("s.OpeningFloat + cash, pays.Count(", shift, StringComparison.Ordinal);
			Assert.DoesNotContain("cash + rounding", shift, StringComparison.Ordinal);
			Assert.DoesNotContain("+ rounding", shift, StringComparison.Ordinal);
			Assert.Equal(1.686m, new HospitalPayment { Amount = 1.685m, Rounding = 0.001m }.Settled);
			Assert.Equal(0.214m, new HospitalPayment { Amount = 0.215m, Rounding = -0.001m }.Settled);
			Assert.Equal(5m, new HospitalPayment { Amount = 5m }.Settled);
			// the patient's statement agrees with the bill
			Assert.Contains("pay.Settled));", Src("BL", "Reporting", "HospitalPatientStatementSource.cs"), StringComparison.Ordinal);
		}

		[Fact]
		public void Rounding_is_on_only_with_its_own_account_and_a_coin_and_cash_deposits_are_whole_coins()
		{
			var save = Body(Billing, "public async Task<HospitalResult> SaveSettingsAsync(");
			Assert.Contains("return HospitalResult.Fail(\"Choose the cash rounding account to round cash\");", save, StringComparison.Ordinal);
			Assert.Contains("if (input.CashRoundingAccountId == input.CashOverShortAccountId) return HospitalResult.Fail(\"Cash rounding has its own account, not the cash over/short account\");", save, StringComparison.Ordinal);
			Assert.Contains("input.DentalLabExpenseAccountId, input.CashRoundingAccountId }", save, StringComparison.Ordinal);   // an active posting account of this company
			Assert.Contains("row.RoundCash = input.RoundCash; row.CashRoundingAccountId = input.CashRoundingAccountId;", save, StringComparison.Ordinal);
			Assert.Contains("public async Task<decimal?> CashStepAsync(BusinessContext ctx, CancellationToken ct = default, int? foreignCurrencyId = null) => (await CashRoundingAsync(ctx, ct, foreignCurrencyId)).Step;", Billing, StringComparison.Ordinal);
			var dep = Src("BL", "Hospital", "HospitalDepositService.cs");
			Assert.Equal(2, Regex.Matches(dep, Regex.Escape("if (await CoinRefusalAsync(ctx, amount, method, ct) is HospitalResult coin) return coin;")).Count);   // take and refund
		}

		// ---------------- the screens ----------------

		[Fact]
		public void The_bill_shows_the_cash_due_rounded_and_each_payment_s_rounding()
		{
			var v = Src("Views", "Hospital", "Bill.cshtml");
			Assert.Contains("CashRounding.ToCoin(t.Due, cs)", v, StringComparison.Ordinal);
			Assert.Contains("data-due-cash=", v, StringComparison.Ordinal);
			Assert.Contains("data-cash-hint>", v, StringComparison.Ordinal);
			Assert.Contains("T[\"Cash due, rounded to the coin {0}: {1}\", Plain(cashStep!.Value), Plain(cd)]", v, StringComparison.Ordinal);
			Assert.Contains("@if (pay.Rounding is decimal rd) {<div class=\"text-muted fs-8 fw-semibold\" data-pay-rounding>", v, StringComparison.Ordinal);
			Assert.Contains("e.target.value === 'Cash'", v, StringComparison.Ordinal);
			Assert.Contains("ViewBag.CashStep = await _billing.CashStepAsync(ctx, ct, v.Foreign ? v.Bill.CurrencyId : null);", Src("Controllers", "HospitalController.Billing.cs"), StringComparison.Ordinal);
		}

		[Fact]
		public void The_settings_screen_saves_the_switch_and_its_account_and_says_a_refusal_under_its_field()
		{
			var v = Src("Views", "Hospital", "BillingSettings.cshtml");
			Assert.Contains("name=\"roundCash\"", v, StringComparison.Ordinal);
			Assert.Contains("<select name=\"cashRoundingAccountId\"", v, StringComparison.Ordinal);
			Assert.Contains("roundCash: form.elements.roundCash.checked, cashRoundingAccountId: n('cashRoundingAccountId')", v, StringComparison.Ordinal);
			Assert.Contains("'Choose the cash rounding account to round cash': 'cashRoundingAccountId'", v, StringComparison.Ordinal);
			Assert.Contains("'Cash rounding has its own account, not the cash over/short account': 'cashRoundingAccountId'", v, StringComparison.Ordinal);
			Assert.Contains("'The facility\\'s currency has no smallest coin yet; set it on the Currencies screen in Accounting': 'roundCash'", v, StringComparison.Ordinal);
		}

		[Fact]
		public void The_currency_screen_takes_the_smallest_coin_with_a_confirm_and_a_refusal_under_it()
		{
			var v = Src("Views", "Currency", "Currencies.cshtml");
			Assert.Contains("data-cb-confirm", v, StringComparison.Ordinal);
			Assert.Contains("<input name=\"cashStep\" id=\"f_cs\" type=\"number\"", v, StringComparison.Ordinal);
			Assert.Contains("@if (rf.For(\"currency\", \"cashStep\") is string e_cs) { <div class=\"text-danger fs-7 mt-1\">@e_cs</div> }", v, StringComparison.Ordinal);
			Assert.Contains("v('f_cs',b.getAttribute('data-cs'));", v, StringComparison.Ordinal);
			var c = Src("Controllers", "CurrencyController.cs");
			Assert.Contains("CrossBuy.BL.CashRounding.StepRefusal(cashStep, code, decimalPlaces) is (string stepKey, object[] stepArgs)", c, StringComparison.Ordinal);
			Assert.Contains("FormRefusal.Write(TempData, \"currency\", \"cashStep\", L[stepKey, stepArgs].Value, typed);", c, StringComparison.Ordinal);
			Assert.Contains("c.CashStep = cashStep;", c, StringComparison.Ordinal);
		}

		[Fact]
		public void The_smallest_coin_is_written_only_through_the_existing_currency_door()
		{
			var c = Src("Controllers", "CurrencyController.cs");
			// the same action, under its existing guard: manage, anti-forgery, and a platform administrator only
			Assert.Contains("[HttpPost][ValidateAntiForgeryToken][AccPerm(\"manage\")]\n\t\tpublic async Task<IActionResult> SaveCurrency(int id, string code, string? symbol, string name, string? nameEn, byte decimalPlaces, decimal? cashStep = null)", c.Replace("\r\n", "\n"), StringComparison.Ordinal);
			var save = Body(c, "public async Task<IActionResult> SaveCurrency(");
			int admin = save.IndexOf("if (!IsPlatformAdministrator())", StringComparison.Ordinal), step = save.IndexOf("StepRefusal(cashStep", StringComparison.Ordinal);
			Assert.True(admin >= 0 && step > admin, "the coin is checked after the platform-administrator guard");
			// no other controller writes it, and no new action takes it
			Assert.Single(Regex.Matches(c, @"decimal\? cashStep"));
			foreach (var file in Directory.GetFiles(Path.Combine(Root, "CrossBuy", "Controllers"), "*.cs", SearchOption.AllDirectories))
				if (!file.EndsWith("CurrencyController.cs", StringComparison.Ordinal))
					Assert.DoesNotMatch(@"(?<!ViewBag)\.CashStep\s*=[^=]", File.ReadAllText(file));   // a screen's ViewBag.CashStep is read-only data
		}

		[Fact]
		public void The_bill_paper_can_print_what_was_taken_and_the_rounding()
		{
			var ds = Src("BL", "Reporting", "HospitalDocumentDatasets.cs");
			Assert.Contains("F(\"AmountTaken\",", ds, StringComparison.Ordinal);
			Assert.Contains("F(\"CashRounding\",", ds, StringComparison.Ordinal);
			var src = Src("BL", "Reporting", "HospitalDocumentSources.cs");
			Assert.Contains("header[\"AmountTaken\"] = v.Payments.Sum(p => p.Amount);", src, StringComparison.Ordinal);
			Assert.Contains("header[\"CashRounding\"] = v.Payments.Sum(p => p.Rounding ?? 0m);", src, StringComparison.Ordinal);
		}

		[Theory]
		[InlineData("HospitalResources", "", "Cash rounding")]
		[InlineData("HospitalResources", "", "Cash is taken in whole coins of {0}; to settle the bill take {1}")]
		[InlineData("HospitalResources", "", "Cash due, rounded to the coin {0}: {1}")]
		[InlineData("HospitalResources", "", "The facility's currency has no smallest coin yet; set it on the Currencies screen in Accounting")]
		[InlineData("SharedResources", "", "The smallest coin is one of the coins the till is counted in: {0}")]
		[InlineData("SharedResources", "", "The smallest coin is a whole number of the currency's units ({0})")]
		public void Every_new_text_is_in_every_language(string file, string _, string key)
		{
			foreach (var lang in new[] { "", ".en", ".ar", ".fr" })
			{
				var resx = Src("Resources", file + lang + ".resx");
				var m = Regex.Match(resx, "<data name=\"" + Regex.Escape(System.Security.SecurityElement.Escape(key)!.Replace("&apos;", "'")) + "\" xml:space=\"preserve\">\\s*<value>([^<]*)</value>");
				Assert.True(m.Success, file + lang + ": " + key);
				Assert.False(string.IsNullOrWhiteSpace(m.Groups[1].Value));
				if (lang == ".ar") Assert.Matches("[\\u0600-\\u06FF]", m.Groups[1].Value);
			}
			foreach (var lang in new[] { ".en", ".ar", ".fr" })
				Assert.Contains("<data name=\"Smallest coin\" xml:space=\"preserve\">", Src("Resources", "Views", "Currency", "Currencies" + lang + ".resx"), StringComparison.Ordinal);
		}

		// ---------------- the slice ----------------

		[Fact]
		public void Payments_and_currencies_are_read_in_the_types_their_slices_create()
		{
			// HospitalPayments: created by h6, BaseAmount by h7, Rounding by sg99, BaseRounding by sg114
			HospitalSliceParity.ColumnsMatch(HospitalSliceParity.Model(HospitalBillingModel.Configure),
				HospitalSliceParity.Slice("hospital_h6_billing.sql") + Environment.NewLine + HospitalSliceParity.Slice("hospital_h7_pricelists.sql") + Environment.NewLine + Sql
					+ Environment.NewLine + HospitalSliceParity.Slice("hospital_foreign_cash_rounding.sql"),
				typeof(HospitalPayment), "HospitalPayments");
			// Currencies predates the slices: its columns as they stand (local sys.columns, 2026-12-26), then sg99's CashStep
			const string currencies = "CREATE TABLE dbo.Currencies (\n    ID int NOT NULL,\n    Code nvarchar(10) NOT NULL,\n    Symbol nvarchar(10) NULL,\n    Name nvarchar(100) NOT NULL,\n    NameEn nvarchar(100) NOT NULL,\n    DecimalPlaces tinyint NOT NULL\n);\n";
			var model = HospitalSliceParity.Model(b => b.Entity<CrossBuy.Models.Context.Accounting.Currency>());
			HospitalSliceParity.ColumnsMatch(model, currencies + Sql, typeof(CrossBuy.Models.Context.Accounting.Currency), "Currencies");
			var cs = model.FindEntityType(typeof(CrossBuy.Models.Context.Accounting.Currency))!.FindProperty("CashStep")!;
			Assert.Equal((19, 4), (cs.GetPrecision(), cs.GetScale()));
		}

		[Fact]
		public void The_model_reads_the_columns_the_slice_adds()
		{
			var model = HospitalSliceParity.Model(HospitalBillingModel.Configure);
			var set = model.FindEntityType(typeof(HospitalBillingSettings))!;
			Assert.Equal(typeof(bool), set.FindProperty(nameof(HospitalBillingSettings.RoundCash))!.ClrType);
			Assert.Equal(typeof(int?), set.FindProperty(nameof(HospitalBillingSettings.CashRoundingAccountId))!.ClrType);
			var pay = model.FindEntityType(typeof(HospitalPayment))!;
			var r = pay.FindProperty(nameof(HospitalPayment.Rounding))!;
			Assert.Equal((typeof(decimal?), 18, 4), (r.ClrType, r.GetPrecision(), r.GetScale()));
			Assert.Null(pay.FindProperty(nameof(HospitalPayment.Settled)));   // read-only: not a column
			Assert.Contains("ALTER TABLE dbo.Currencies ADD CashStep decimal(19,4) NULL;", Sql, StringComparison.Ordinal);   // the model's decimal default
			Assert.Contains("ALTER TABLE dbo.HospitalBillingSettings ADD RoundCash bit NOT NULL CONSTRAINT DF_HospitalBillingSettings_RoundCash DEFAULT (0);", Sql, StringComparison.Ordinal);
			Assert.Contains("ALTER TABLE dbo.HospitalBillingSettings ADD CashRoundingAccountId int NULL;", Sql, StringComparison.Ordinal);
			Assert.Contains("ALTER TABLE dbo.HospitalPayments ADD Rounding decimal(18,4) NULL;", Sql, StringComparison.Ordinal);
			Assert.Equal(typeof(decimal?), typeof(CrossBuy.Models.Context.Accounting.Currency).GetProperty("CashStep")!.PropertyType);
		}

		[Fact]
		public void The_slice_seeds_the_smallest_counted_coin_checks_what_it_writes_and_is_registered()
		{
			var seed = Regex.Match(Sql, @"SET CashStep = CASE Code WHEN N''KWD'' THEN ([\d.]+) WHEN N''JOD'' THEN ([\d.]+) ELSE ([\d.]+) END");
			Assert.True(seed.Success);
			decimal D(int g) => decimal.Parse(seed.Groups[g].Value, System.Globalization.CultureInfo.InvariantCulture);
			Assert.Equal(CashRounding.Coins("KWD").Min(), D(1));
			Assert.Equal(CashRounding.Coins("JOD").Min(), D(2));
			foreach (var code in new[] { "SAR", "AED", "EGP" }) Assert.Equal(CashRounding.Coins(code).Min(), D(3));
			Assert.Contains("WHERE CashStep IS NULL AND Code IN (N''KWD'', N''JOD'', N''SAR'', N''AED'', N''EGP'')", Sql, StringComparison.Ordinal);
			Assert.Contains("CHECK (CashStep IS NULL OR CashStep > 0)", Sql, StringComparison.Ordinal);
			Assert.Contains("CHECK (RoundCash = 0 OR CashRoundingAccountId IS NOT NULL)", Sql, StringComparison.Ordinal);
			Assert.Contains("CHECK (Rounding IS NULL OR Rounding <> 0)", Sql, StringComparison.Ordinal);
			Assert.Contains("THROW 53703,", Sql, StringComparison.Ordinal);
			Assert.Contains("THROW 53704, 'hospital_cash_rounding.sql did not read back as written.'", Sql, StringComparison.Ordinal);
			Assert.DoesNotContain("REFERENCES", Sql, StringComparison.Ordinal);
			Assert.DoesNotContain("CREATE TRIGGER", Sql, StringComparison.OrdinalIgnoreCase);
			Assert.True(Sql.All(ch => ch < 128) && !Sql.Contains('\r'), "the slice is ASCII and LF");
			var id = Regex.Match(Sql, @"^-- Hospital (SQL-\d+) - sg99", RegexOptions.Multiline);
			Assert.True(id.Success, "the slice names its id");
			var reg = File.ReadAllText(Path.Combine(Root, "governance", "registry", "sql-slices.json")).Replace("\r\n", "\n");
			Assert.Contains("\"sliceId\": \"" + id.Groups[1].Value + "\",\n      \"slice\": \"hospital_cash_rounding.sql\"", reg, StringComparison.Ordinal);
		}
	}
}
