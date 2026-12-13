using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using CrossBuy.BL;
using CrossBuy.Models.Context.Accounting;
using Xunit;

namespace CrossBuy.Tests
{
	// ACCOUNTING PHASE 1, batch 1 (ACCOUNTING-GAPS-BRIEF.md items 1, 6, 19): database-free proofs.
	// No database is opened (owner policy). Each test is written against behaviour the OLD code had:
	//   * FiscalCalendar / FiscalPeriodService.Choose / MoneyFormat did not exist (the tests do not compile on HEAD);
	//   * the source pins name a line the old code carried (1101 as "cash", January-only years, N2 money).
	public class AccountingPhase1Tests
	{
		// ---------------------------------------------------------------- fiscal year (item 6)

		[Fact]
		public void A_July_year_runs_to_the_end_of_June_and_is_named_for_both_years()
		{
			Assert.Equal(new DateTime(2026, 7, 1), FiscalCalendar.Start(2026, 7));
			Assert.Equal(new DateTime(2027, 6, 30), FiscalCalendar.End(2026, 7));
			Assert.Equal("2026/2027", FiscalCalendar.Name(2026, 7));
			Assert.Equal("2026", FiscalCalendar.Name(2026, 1));
		}

		[Fact]
		public void A_year_has_twelve_months_then_an_adjustment_period_on_its_last_day()
		{
			var fy = FiscalCalendar.NewYear(1, 2026, 4);
			var ps = FiscalCalendar.Periods(fy);
			Assert.Equal(13, ps.Count);
			Assert.Equal(new DateTime(2026, 4, 1), ps[0].StartDate);
			Assert.Equal(new DateTime(2026, 4, 30), ps[0].EndDate);
			Assert.Equal(new DateTime(2027, 2, 28), ps[10].EndDate);   // February of the second calendar year
			Assert.Equal(new DateTime(2027, 3, 31), ps[11].EndDate);
			var adj = ps[12];
			Assert.Equal(FiscalCalendar.AdjustmentPeriodNo, adj.PeriodNo);
			Assert.Equal(fy.EndDate.Date, adj.StartDate);
			Assert.Equal(fy.EndDate.Date, adj.EndDate);
			// The months tile the year: no gap, no overlap.
			for (int i = 1; i < 12; i++) Assert.Equal(ps[i - 1].EndDate.AddDays(1), ps[i].StartDate);
		}

		private static FiscalPeriod P(byte no, string status) => new() { PeriodNo = no, Status = status };

		[Fact]
		public void An_open_month_takes_the_entry_before_the_adjustment_period()
		{
			var chosen = FiscalPeriodService.Choose(new[] { P(13, AccountingPeriodStatuses.Open), P(12, AccountingPeriodStatuses.Open) });
			Assert.Equal(12, chosen!.PeriodNo);
		}

		[Fact]
		public void Once_the_last_month_is_closed_the_year_end_entry_goes_to_period_13()
		{
			var chosen = FiscalPeriodService.Choose(new[] { P(12, AccountingPeriodStatuses.Closed), P(13, AccountingPeriodStatuses.Open) });
			Assert.Equal(13, chosen!.PeriodNo);
		}

		[Fact]
		public void When_both_are_closed_the_month_is_returned_so_the_caller_says_closed()
		{
			var chosen = FiscalPeriodService.Choose(new[] { P(12, AccountingPeriodStatuses.Closed), P(13, AccountingPeriodStatuses.Closed) });
			Assert.Equal(12, chosen!.PeriodNo);
			Assert.Null(FiscalPeriodService.Choose(Array.Empty<FiscalPeriod>()));
		}

		// ---------------------------------------------------------------- three decimals (item 1)

		[Fact]
		public void Kuwaiti_dinar_formats_and_steps_by_the_fils()
		{
			var f = new MoneyFormat(null!, null!);
			f.Use(3);
			Assert.Equal("N3", f.N);
			Assert.Equal("#,##0.000", f.Pattern);
			Assert.Equal("0.001", f.Step);
			Assert.Equal("1,234.568", 1234.5678m.ToString(f.N, System.Globalization.CultureInfo.InvariantCulture));
			f.Use(2);
			Assert.Equal("0.01", f.Step);
			f.Use(0);
			Assert.Equal("1", f.Step);
			Assert.Equal("#,##0", f.Pattern);
		}

		// ---------------------------------------------------------------- source pins

		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy.sln"))) d = d.Parent;
			return d?.FullName ?? throw new InvalidOperationException("repository root not found");
		}

		private static string Src(string rel) => File.ReadAllText(Path.Combine(Root(), "CrossBuy", rel));

		[Theory]
		[InlineData("BL/FinancialStatementService.cs")]
		[InlineData("BL/AccountingDashboardService.cs")]
		[InlineData("BL/AiInsightsService.cs")]
		[InlineData("BL/ChequeService.cs")]
		[InlineData("Controllers/ChequesController.cs")]
		public void Cash_is_the_account_flag_not_the_1101_code(string file)
		{
			var s = Src(file);
			Assert.DoesNotMatch(new Regex(@"StartsWith\(\s*""1101"""), s);
		}

		[Fact]
		public void Opening_a_year_is_not_pinned_to_January()
		{
			var s = Src("BL/ClosingService.cs");
			Assert.DoesNotContain("new DateTime(year, 1, 1)", s);
			Assert.Contains("FiscalCalendar.Periods(", s);
			Assert.Contains("FiscalCalendar.Periods(", Src("BL/CompanyService.cs"));
		}

		[Fact]
		public void Accounting_screens_carry_no_two_decimal_money_format()
		{
			var dir = Path.Combine(Root(), "CrossBuy", "Views", "Accounting");
			var offenders = Directory.GetFiles(dir, "*.cshtml")
				.SelectMany(f => File.ReadAllLines(f).Select((l, i) => (f: Path.GetFileName(f), i, l)))
				.Where(x => Regex.IsMatch(x.l, @"ToString\(""(N2|F2|#,##0\.00)""\)") && !x.l.Contains("Qty") && !x.l.Contains("Quantity"))
				.Select(x => $"{x.f}:{x.i + 1}")
				.ToList();
			Assert.True(offenders.Count == 0, "two-decimal money format at: " + string.Join(", ", offenders));
		}

		// Phase 0 shipped TR_JournalEntryLines_PostedImmutable without telling EF: EF then inserts lines with
		// INSERT ... OUTPUT, which SQL Server refuses on a table with a trigger, and every posting failed.
		// Every trigger the accounting slices create on the ledger tables must be declared with HasTrigger.
		[Fact]
		public void Every_ledger_trigger_in_the_sql_is_declared_to_EF()
		{
			var sqlDir = Path.Combine(Root(), "CrossBuy", "deploy", "sql");
			var names = Directory.GetFiles(sqlDir, "accounting_*.sql")
				.SelectMany(f => Regex.Matches(File.ReadAllText(f), @"CREATE\s+(?:OR\s+ALTER\s+)?TRIGGER\s+(?:dbo\.)?\[?(\w+)\]?\s+ON\s+(?:dbo\.)?\[?(JournalEntries|JournalEntryLines)\]?", RegexOptions.IgnoreCase))
				.Select(m => m.Groups[1].Value).Distinct().ToList();
			Assert.NotEmpty(names);
			var ctx = Src("Models/Context/CrossDbContext.cs");
			var missing = names.Where(n => !ctx.Contains($"HasTrigger(\"{n}\")")).ToList();
			Assert.True(missing.Count == 0, "not declared with HasTrigger: " + string.Join(", ", missing));
		}

		[Fact]
		public void The_accounting_services_round_to_the_company_currency()
		{
			foreach (var f in new[] { "BL/FixedAssetService.cs", "BL/BankService.cs", "BL/FxRevaluationService.cs", "BL/OpeningBalanceService.cs", "BL/AccountingDashboardService.cs" })
				Assert.DoesNotMatch(new Regex(@"Math\.Round\([^;]*,\s*2\s*[,)]"), Src(f));
		}
	}
}
