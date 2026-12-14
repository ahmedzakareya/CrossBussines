using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using CrossBuy.BL;
using CrossBuy.Controllers;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests
{
	// ACCOUNTING PHASE 1, item 18: prepaid expenses and deferred revenue. Database-free (owner policy); the ledger
	// half is in SqlServer/AccountingPhase1AmortizationSqlTests.cs (written, not run). Against the OLD code none of
	// AmortizationMath, AmortizationSchedule or the screens existed, so this file does not compile on HEAD.
	public class AccountingPhase1AmortizationTests
	{
		// ---------------------------------------------------------------- the instalments

		[Theory]
		[InlineData(1200, 12, 3)]       // a year's rent: 100.000 a month
		[InlineData(1000, 12, 3)]       // KWD: 83.333 x 11 + 83.337
		[InlineData(1000, 7, 2)]
		[InlineData(10, 12, 0)]         // a whole-unit currency: rounding up would leave the last month at -1
		[InlineData(0.012, 12, 3)]      // one fils a month
		[InlineData(5000, 1, 3)]        // a single month: the whole amount
		[InlineData(98765.432, 120, 3)] // the longest schedule
		public void Instalments_add_up_to_the_total_and_none_is_negative(double totalD, int months, int dp)
		{
			var total = (decimal)totalD;
			var m = AmortizationMath.Spread(total, months, dp);
			Assert.Equal(months, m.Count);
			Assert.Equal(total, m.Sum());
			Assert.All(m, v => Assert.True(v >= 0, "no instalment may be negative"));
			Assert.All(m, v => Assert.Equal(Math.Round(v, dp), v));             // nothing beyond the currency's decimals
			Assert.All(m.Take(months - 1), v => Assert.Equal(m[0], v));        // equal, except the last
			Assert.True(m[^1] >= m[0], "the remainder only ever adds to the last month");
		}

		[Fact]
		public void Kuwaiti_dinars_spread_by_the_fils()
		{
			var m = AmortizationMath.Spread(1000m, 12, 3);
			Assert.Equal(83.333m, m[0]);
			Assert.Equal(83.337m, m[11]);
		}

		[Fact]
		public void Each_instalment_is_dated_the_last_day_of_its_month()
		{
			var start = new DateTime(2027, 1, 15);   // any day of the first month
			Assert.Equal(new DateTime(2027, 1, 31), AmortizationMath.PostingDate(start, 1));
			Assert.Equal(new DateTime(2027, 2, 28), AmortizationMath.PostingDate(start, 2));
			Assert.Equal(new DateTime(2027, 12, 31), AmortizationMath.PostingDate(start, 12));
			Assert.Equal(new DateTime(2028, 2, 29), AmortizationMath.PostingDate(start, 14));   // a leap year
		}

		[Fact]
		public void Each_kind_has_its_own_pair_of_account_types()
		{
			Assert.Equal(("ASSET", "EXP"), AmortizationMath.TypesFor(AmortizationKinds.Prepaid));
			Assert.Equal(("LIAB", "REV"), AmortizationMath.TypesFor(AmortizationKinds.Deferred));
		}

		// ---------------------------------------------------------------- the posting

		[Fact]
		public void Prepaid_debits_the_expense_and_deferred_debits_the_liability()
		{
			var s = Src("BL", "AmortizationService.cs");
			Assert.Contains("AccountId = prepaid ? s.PlAccountId : s.BalanceAccountId, Debit = amount", s);
			Assert.Contains("AccountId = prepaid ? s.BalanceAccountId : s.PlAccountId, Credit = amount", s);
		}

		[Fact]
		public void A_month_is_claimed_inside_the_transaction_before_its_entry_is_written()
		{
			var s = Src("BL", "AmortizationService.cs");
			var a = s.IndexOf("private async Task<string?> PostLineAsync", StringComparison.Ordinal);
			var body = s.Substring(a, s.IndexOf("private async Task CompleteIfDoneAsync", a, StringComparison.Ordinal) - a);
			var tx = body.IndexOf("ScopedTx.BeginOrJoinAsync", StringComparison.Ordinal);
			var claim = body.IndexOf("ExecuteUpdateAsync", StringComparison.Ordinal);
			var write = body.IndexOf("_journals.CreateAndPostAsync", StringComparison.Ordinal);
			Assert.True(tx >= 0 && tx < claim && claim < write, "transaction, then the claim, then the entry");
			Assert.Contains("await tx.CommitAsync()", body);
			// Only through the GL writer: this service never adds a journal row itself.
			Assert.DoesNotContain("_db.JournalEntries.Add", s);
			Assert.DoesNotContain("_db.JournalEntryLines.Add", s);
		}

		[Fact]
		public void Released_counts_only_months_whose_entry_is_still_posted()
		{
			// A month reversed by hand is no longer in the ledger: the schedule must not still report it as released.
			var s = Src("BL", "AmortizationService.cs");
			var a = s.IndexOf("Released = ", StringComparison.Ordinal);
			Assert.True(a > 0);
			Assert.Contains("e.Status == \"Posted\"", s.Substring(a, 300));
		}

		[Fact]
		public void No_date_bound_in_the_service_is_named_from_or_to()
		{
			// `from` is a LINQ keyword: a parameter named `from` broke the shared build (2026-12-13).
			Assert.DoesNotMatch(new Regex(@"DateTime\??\s+(from|to)\b"), Src("BL", "AmortizationService.cs"));
		}

		// ---------------------------------------------------------------- the schema and the screens

		[Fact]
		public void The_slice_posts_a_month_at_most_once_and_adds_no_trigger()
		{
			var sql = Src("deploy", "sql", "accounting_phase1_amortization.sql");
			Assert.Contains("CREATE UNIQUE INDEX UX_AmortizationLines_No ON dbo.AmortizationLines ([ScheduleId], [No])", sql);
			Assert.Contains("CREATE UNIQUE INDEX UX_AmortizationLines_Entry ON dbo.AmortizationLines ([JournalEntryId]) WHERE [JournalEntryId] IS NOT NULL", sql);
			Assert.Contains("CHECK ([Status] NOT IN (N'Posted',N'Draft') OR [JournalEntryId] IS NOT NULL)", sql);
			Assert.Contains("CHECK ([TotalAmount] > 0)", sql);
			Assert.DoesNotContain("CREATE TRIGGER", sql);   // a trigger would need HasTrigger in the model (Phase 0 lesson)
			Assert.DoesNotContain("[LineNo]", sql);         // LineNo is reserved in T-SQL
		}

		[Theory]
		[InlineData(nameof(AccountingController.CreateAmortization))]
		[InlineData(nameof(AccountingController.CancelAmortization))]
		[InlineData(nameof(AccountingController.RunAmortizationDue))]
		public void Every_schedule_change_needs_the_post_permission(string action)
		{
			var m = typeof(AccountingController).GetMethods().Single(x => x.Name == action);
			var perm = m.CustomAttributes.SingleOrDefault(a => a.AttributeType.Name == "AccPermAttribute");
			Assert.NotNull(perm);
			Assert.Equal("post", perm!.ConstructorArguments[0].Value);
		}

		[Theory]
		[InlineData("Amortizations.cshtml")]
		[InlineData("Amortization.cshtml")]
		public void Every_save_asks_first_and_dates_are_isolated(string view)
		{
			var s = Src("Views", "Accounting", view);
			var forms = Regex.Matches(s, @"<form asp-action=""[^""]+"" method=""post""[^>]*>");
			Assert.NotEmpty(forms);
			Assert.All(forms, f => Assert.Contains("data-cb-confirm", f.Value));
			Assert.DoesNotContain("confirm(", s);
			Assert.DoesNotMatch(@"ToString\(""yyyy/MM/dd""\)", s);   // culture-invariant, or the Arabic separator scrambles it
		}

		// The EF model must name exactly the columns the slice creates. By convention EF mapped the line's key to
		// "AmortizationScheduleID", which the slice never created: every screen failed with SQL 207 at run time.
		// The SQL Server tests are not run here (owner policy), so the model is checked against the slice itself.
		[Theory]
		[InlineData("accounting_phase1_amortization.sql", "AmortizationSchedules")]
		[InlineData("accounting_phase1_amortization.sql", "AmortizationLines")]
		[InlineData("accounting_phase1_gl_budgets.sql", "GlBudgets")]
		[InlineData("accounting_phase1_gl_budgets.sql", "GlBudgetLines")]
		[InlineData("accounting_phase1_petty_cash.sql", "PettyCashFunds")]
		[InlineData("accounting_phase1_petty_cash.sql", "PettyCashMovements")]
		[InlineData("accounting_phase1_petty_cash.sql", "PettyCashClaimLines")]
		[InlineData("accounting_phase1_bank_instruments.sql", "BankInstruments")]
		[InlineData("accounting_phase1_bank_instruments.sql", "BankInstrumentEvents")]
		public void The_model_maps_exactly_the_columns_the_slice_creates(string slice, string table)
		{
			var sql = Src("deploy", "sql", slice);
			var start = sql.IndexOf("CREATE TABLE dbo." + table + " (", StringComparison.Ordinal);
			Assert.True(start >= 0, table + " is not created by " + slice);
			var body = sql.Substring(start, sql.IndexOf("\n);", start, StringComparison.Ordinal) - start);
			var sliceCols = Regex.Matches(body, @"^\s+\[(\w+)\]", RegexOptions.Multiline).Select(m => m.Groups[1].Value)
				.ToHashSet(StringComparer.OrdinalIgnoreCase);

			// The SQL Server model (the real provider), built from the model alone: no connection is opened and no
			// database of any kind is created (owner policy).
			using var db = new CrossDbContext(new DbContextOptionsBuilder<CrossDbContext>().UseSqlServer("Server=none.invalid;Database=none;Integrated Security=true").Options);
			var entity = db.Model.GetEntityTypes().Single(e => e.GetTableName() == table);
			var store = Microsoft.EntityFrameworkCore.Metadata.StoreObjectIdentifier.Table(table, entity.GetSchema());
			var modelCols = entity.GetProperties().Select(p => p.GetColumnName(store)!).ToHashSet(StringComparer.OrdinalIgnoreCase);

			Assert.Empty(modelCols.Except(sliceCols));   // a column EF reads that the database does not have
			Assert.Empty(sliceCols.Except(modelCols));   // a column the database has that EF never fills

			// And the TYPE, not only the name (TARGET, 2026-12-14): a `date` column mapped as datetime2(7), a
			// decimal(18,3) as (18,2), an nvarchar(200) as nvarchar(max) all pass a name check and still make the
			// model unequal to the database.
			var sliceTypes = Regex.Matches(body, @"^\s+\[(\w+)\]\s+(\w+(?:\s*\([^)]*\))?)", RegexOptions.Multiline)
				.ToDictionary(m => m.Groups[1].Value, m => Norm(m.Groups[2].Value), StringComparer.OrdinalIgnoreCase);
			var wrong = entity.GetProperties()
				.Select(p => (Col: p.GetColumnName(store)!, Model: Norm(p.GetColumnType(store))))
				.Where(x => sliceTypes.TryGetValue(x.Col, out var t) && t != x.Model)
				.Select(x => x.Col + ": model " + x.Model + ", slice " + sliceTypes[x.Col]).ToList();
			Assert.Empty(wrong);
		}

		private static string Norm(string t) => Regex.Replace(t.ToLowerInvariant(), @"\s+", "") switch
		{
			"datetime2(7)" => "datetime2",   // the SQL default precision, written either way
			var x => x,
		};

		private static string Src(params string[] parts) => File.ReadAllText(Path.Combine(new[] { Root(), "CrossBuy" }.Concat(parts).ToArray()));
		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return d?.FullName ?? throw new InvalidOperationException("repo root not found");
		}
	}
}
