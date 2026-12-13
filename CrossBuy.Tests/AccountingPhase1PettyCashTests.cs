using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using CrossBuy.BL;
using CrossBuy.Controllers;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests
{
	// ACCOUNTING PHASE 1, item 11: petty cash and custody, and the accounting view of employee advances.
	// Database-free (owner policy); the ledger half is in SqlServer/AccountingPhase1PettyCashSqlTests.cs (written, not
	// run). Against the OLD code none of PettyCashMath, PettyCashService or the screens existed: this file does not
	// compile on HEAD. The model-vs-slice column check for the three tables is in AccountingPhase1AmortizationTests.
	public class AccountingPhase1PettyCashTests
	{
		// ---------------------------------------------------------------- the arithmetic

		[Theory]
		[InlineData(500, 0, 0, 500)]       // an empty fund can take its whole float
		[InlineData(500, 320, 0, 180)]     // topped back up to the float, not beyond
		[InlineData(500, 320, 100, 80)]    // a top-up drafted for approval already counts
		[InlineData(500, 500, 0, 0)]
		[InlineData(500, 520, 0, 0)]       // over the float (a later limit cut): no room, never negative
		public void A_top_up_may_not_take_the_fund_past_its_float(double limit, double balance, double pending, double room)
			=> Assert.Equal((decimal)room, PettyCashMath.TopUpRoom((decimal)limit, (decimal)balance, (decimal)pending));

		[Theory]
		[InlineData(300, 0, 300)]
		[InlineData(300, 120, 180)]        // a waiting claim has spoken for 120
		[InlineData(300, 300, 0)]
		[InlineData(100, 250, 0)]          // never negative
		public void Available_cash_is_the_balance_less_what_waiting_claims_need(double balance, double waiting, double avail)
			=> Assert.Equal((decimal)avail, PettyCashMath.Available((decimal)balance, (decimal)waiting));

		[Fact]
		public void Only_a_top_up_raises_the_fund()
		{
			Assert.Equal(50m, PettyCashMath.Effect("TopUp", 50m));
			Assert.Equal(-50m, PettyCashMath.Effect("Claim", 50m));
			Assert.Equal(-50m, PettyCashMath.Effect("Return", 50m));
		}

		// ---------------------------------------------------------------- the posting

		[Fact]
		public void A_top_up_debits_the_fund_and_a_return_credits_it()
		{
			var s = Src("BL", "PettyCashService.cs");
			Assert.Contains("new() { AccountId = topUp ? fund.AccountId : f.CashAccountId.Value, Debit = amount", s);
			Assert.Contains("new() { AccountId = topUp ? f.CashAccountId.Value : fund.AccountId, Credit = amount", s);
		}

		[Fact]
		public void An_approved_claim_debits_each_expense_and_credits_the_fund_once()
		{
			var s = Src("BL", "PettyCashService.cs");
			var a = s.IndexOf("public async Task<PettyCashRefusal?> ApproveClaimAsync", StringComparison.Ordinal);
			var body = s.Substring(a, s.IndexOf("public async Task<PettyCashRefusal?> RejectClaimAsync", a, StringComparison.Ordinal) - a);
			Assert.Contains("AccountId = l.AccountId, Debit = l.Amount, CostCenterId = l.CostCenterId", body);
			Assert.Contains("new JournalLineInput { AccountId = fund.AccountId, Credit = m.Amount, EmployeeId = fund.CustodianEmployeeId }", body);
		}

		[Theory]
		[InlineData("private async Task<PettyCashRefusal?> CashMoveAsync", "private async Task<string?> PostAsync")]
		[InlineData("public async Task<PettyCashRefusal?> ApproveClaimAsync", "public async Task<PettyCashRefusal?> RejectClaimAsync")]
		[InlineData("public async Task<(PettyCashRefusal? Refusal, int? Id)> SubmitClaimAsync", "public async Task<PettyCashRefusal?> ApproveClaimAsync")]
		public void The_fund_is_locked_inside_the_transaction_before_its_balance_is_read(string start, string end)
		{
			// Two top-ups (or two approvals) at once must not both pass the same balance check.
			var s = Src("BL", "PettyCashService.cs");
			var a = s.IndexOf(start, StringComparison.Ordinal);
			var body = s.Substring(a, s.IndexOf(end, a, StringComparison.Ordinal) - a);
			var tx = body.IndexOf("ScopedTx.BeginOrJoinAsync", StringComparison.Ordinal);
			var lk = body.IndexOf("LockOpenFundAsync", StringComparison.Ordinal);
			var bal = body.IndexOf("LedgerBalanceAsync", StringComparison.Ordinal);
			Assert.True(tx >= 0 && tx < lk && lk < bal, "transaction, then the fund's lock, then the balance");
			Assert.Contains("await tx.CommitAsync()", body);
		}

		// Approving a claim asks what OTHER movements are waiting (exceptId set). Written as `m.ID != (exceptId ?? 0)`,
		// EF could not even build the query ("NotEqual is not defined for Int32 and Nullable<Int32>"): every approval
		// failed with a 500 on the screen. Here EF compiles the real query to SQL text; no connection is opened and no
		// database of any kind exists (owner policy), so only the translation is exercised.
		[Theory]
		[InlineData(null)]
		[InlineData(5)]
		public void The_waiting_movements_query_translates_with_and_without_an_exception(int? exceptId)
		{
			using var db = new CrossBuy.Models.Context.CrossDbContext(new DbContextOptionsBuilder<CrossBuy.Models.Context.CrossDbContext>()
				.UseSqlServer("Server=none.invalid;Database=none;Integrated Security=true").Options);
			var svc = new PettyCashService(db, null!);
			var m = typeof(PettyCashService).GetMethod("PendingRows", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
			var q = (IQueryable)m.Invoke(svc, new object?[] { 1, exceptId })!;
			var sql = q.ToQueryString();
			Assert.Contains("PettyCashMovements", sql);
		}

		[Fact]
		public void The_lock_is_an_update_that_rechecks_the_fund_is_open()
		{
			var s = Src("BL", "PettyCashService.cs");
			var a = s.IndexOf("private async Task<PettyCashFund?> LockOpenFundAsync", StringComparison.Ordinal);
			var body = s.Substring(a, 500);
			Assert.Contains("x.Status == PettyCashFundStatuses.Open", body);
			Assert.Contains("ExecuteUpdateAsync", body);
		}

		[Fact]
		public void The_balance_is_the_ledger_never_a_stored_figure()
		{
			var s = Src("BL", "PettyCashService.cs");
			Assert.Contains("(e.Status == \"Posted\" || e.Status == \"Reversed\")", s);
			Assert.DoesNotContain("Balance { get; set; }", Src("Models", "Context", "Accounting", "PettyCash.cs"));
			// Only through the GL writer: this service never adds a journal row itself.
			Assert.DoesNotContain("_db.JournalEntries.Add", s);
			Assert.DoesNotContain("_db.JournalEntryLines.Add", s);
		}

		[Fact]
		public void The_fund_list_query_translates_to_sql()
		{
			using var db = new CrossBuy.Models.Context.CrossDbContext(new DbContextOptionsBuilder<CrossBuy.Models.Context.CrossDbContext>()
				.UseSqlServer("Server=none.invalid;Database=none;Integrated Security=true").Options);
			var svc = new PettyCashService(db, null!);
			var m = typeof(PettyCashService).GetMethod("Rows", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
			var sql = ((IQueryable)m.Invoke(svc, new object[] { 1 })!).ToQueryString();
			Assert.Contains("CASE", sql);   // the closed-fund balance is decided in SQL
		}

		[Fact]
		public void A_closed_fund_shows_no_balance_of_the_account_a_later_fund_reuses()
		{
			// Found on screen: fund 1 closed at zero, fund 2 reopened its account with 300, and the list showed 300 on BOTH.
			var s = Src("BL", "PettyCashService.cs");
			var a = s.IndexOf("Balance = ", s.IndexOf("private IQueryable<PettyCashFundRow> Rows", StringComparison.Ordinal), StringComparison.Ordinal);
			Assert.StartsWith("Balance = fd.Status != PettyCashFundStatuses.Open ? 0m :", s.Substring(a));
		}

		[Fact]
		public void Employee_advances_are_read_from_HR_never_written_or_copied()
		{
			var s = Src("BL", "PettyCashService.cs");
			Assert.Contains("new Hr.HrLoanService(_db)", s);
			Assert.DoesNotContain("EmployeeLoans.Add", s);
			Assert.DoesNotContain("EmployeeLoanDeductions.Add", s);
			Assert.DoesNotContain("class EmployeeAdvance ", s + Src("Models", "Context", "Accounting", "PettyCash.cs"));   // no second table
		}

		[Fact]
		public void A_fund_never_shares_a_bank_cash_box_or_loans_account()
		{
			var s = Src("BL", "PettyCashService.cs");
			var a = s.IndexOf("public async Task<(PettyCashRefusal? Refusal, int? Id)> CreateFundAsync", StringComparison.Ordinal);
			var body = s.Substring(a, s.IndexOf("private async Task<PettyCashFund?> LockOpenFundAsync", a, StringComparison.Ordinal) - a);
			Assert.Contains("_db.BankAccounts", body);
			Assert.Contains("_db.CashBoxes", body);
			Assert.Contains("ComponentCode == \"EmployeeLoans\"", body);
			Assert.Contains("opening != 0m", body);   // and it starts empty
		}

		[Fact]
		public void No_date_bound_in_the_service_is_named_from_or_to()
			=> Assert.DoesNotMatch(new Regex(@"DateTime\??\s+(from|to)\b"), Src("BL", "PettyCashService.cs"));

		// ---------------------------------------------------------------- the schema and the screens

		[Fact]
		public void The_slice_keeps_one_open_fund_per_account_and_adds_no_trigger()
		{
			var sql = Src("deploy", "sql", "accounting_phase1_petty_cash.sql");
			Assert.Contains("CREATE UNIQUE INDEX UX_PettyCashFunds_OpenAccount ON dbo.PettyCashFunds ([AccountId]) WHERE [Status] = N'Open'", sql);
			Assert.Contains("CREATE UNIQUE INDEX UX_PettyCashMovements_Entry ON dbo.PettyCashMovements ([JournalEntryId]) WHERE [JournalEntryId] IS NOT NULL", sql);
			Assert.Contains("CHECK ([Status] NOT IN (N'Posted',N'Draft') OR [JournalEntryId] IS NOT NULL)", sql);
			Assert.Contains("CHECK ([Status] <> N'Rejected' OR [RejectReason] IS NOT NULL)", sql);
			Assert.Contains("CHECK (([Kind] = N'Claim' AND [CashAccountId] IS NULL) OR ([Kind] <> N'Claim' AND [CashAccountId] IS NOT NULL))", sql);
			Assert.Contains("THROW 51750", sql);
			Assert.DoesNotContain("CREATE TRIGGER", sql);   // a trigger would need HasTrigger in the model (Phase 0 lesson)
			Assert.DoesNotContain("[LineNo]", sql);         // LineNo is reserved in T-SQL
		}

		[Theory]
		[InlineData(nameof(AccountingController.CreatePettyCashFund), "post")]
		[InlineData(nameof(AccountingController.PettyCashTopUp), "post")]
		[InlineData(nameof(AccountingController.PettyCashReturn), "post")]
		[InlineData(nameof(AccountingController.SubmitPettyCashClaim), "post")]
		[InlineData(nameof(AccountingController.ApprovePettyCashClaim), "post")]
		[InlineData(nameof(AccountingController.RejectPettyCashClaim), "post")]
		[InlineData(nameof(AccountingController.ClosePettyCashFund), "post")]
		[InlineData(nameof(AccountingController.PettyCash), "read")]
		[InlineData(nameof(AccountingController.PettyCashFund), "read")]
		[InlineData(nameof(AccountingController.EmployeeAdvances), "read")]
		public void Each_action_carries_its_accounting_permission(string action, string perm)
		{
			var m = typeof(AccountingController).GetMethods().Single(x => x.Name == action);
			var a = m.CustomAttributes.SingleOrDefault(x => x.AttributeType.Name == "AccPermAttribute");
			Assert.NotNull(a);
			Assert.Equal(perm, a!.ConstructorArguments[0].Value);
		}

		[Theory]
		[InlineData("PettyCash.cshtml")]
		[InlineData("PettyCashFund.cshtml")]
		[InlineData("EmployeeAdvances.cshtml")]
		public void Every_save_asks_first_and_dates_are_isolated(string view)
		{
			var s = Src("Views", "Accounting", view);
			var forms = Regex.Matches(s, @"<form asp-action=""[^""]+"" method=""post""[^>]*>");
			Assert.All(forms, f => Assert.Contains("data-cb-confirm", f.Value));
			Assert.DoesNotContain("confirm(", s);
			Assert.DoesNotMatch(@"ToString\(""yyyy/MM/dd""\)", s);   // culture-invariant, or the Arabic separator scrambles it
		}

		[Theory]
		[InlineData("PettyCash.cshtml")]
		[InlineData("PettyCashFund.cshtml")]
		[InlineData("EmployeeAdvances.cshtml")]
		public void Every_string_on_the_screens_has_an_Arabic_translation(string view)
		{
			var ar = ResxKeys("ar");
			var missing = Regex.Matches(Src("Views", "Accounting", view), @"SR\[""((?:[^""\\]|\\.)*)""").Select(m => m.Groups[1].Value)
				.Where(k => !ar.Contains(k)).Distinct().ToList();
			Assert.Empty(missing);
		}

		[Fact]
		public void Every_refusal_of_the_service_has_an_Arabic_translation()
		{
			var ar = ResxKeys("ar");
			var keys = Regex.Matches(Src("BL", "PettyCashService.cs"), @"new\((?:""[a-zA-Z]+""|null), ""((?:[^""\\]|\\.)*)""").Select(m => m.Groups[1].Value).Distinct().ToList();
			Assert.NotEmpty(keys);
			Assert.Empty(keys.Where(k => !ar.Contains(k)));
		}

		private static HashSet<string> ResxKeys(string lang)
		{
			var t = Src("Resources", "SharedResources." + lang + ".resx");
			var keys = Regex.Matches(t, @"<data name=""([^""]*)""").Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value)).ToList();
			// Keys that differ only by case collapse in a resx (the resource reader is case-insensitive).
			var mine = new[] { "from account", "to account" };
			Assert.All(mine, k => Assert.Single(keys, x => string.Equals(x, k, StringComparison.OrdinalIgnoreCase)));
			return keys.ToHashSet(StringComparer.Ordinal);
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
