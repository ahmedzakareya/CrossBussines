using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using CrossBuy.BL;
using CrossBuy.Controllers;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests
{
	// ACCOUNTING PHASE 1 item 12: letters of guarantee and letters of credit.
	// No database of any kind is opened here (owner policy): the arithmetic is pure, the queries are compiled to SQL text
	// with the real provider and no connection, and the rest is checked against the source. The posting behaviour
	// against a real ledger was proved end to end on the local database (2026-12-14), and the slice's rules under a
	// rolled-back dry run.
	public class AccountingPhase1BankInstrumentTests
	{
		// The claim uses the whole margin; the bank pays what the margin does not cover, or hands back what it exceeds.
		[Theory]
		[InlineData(1000, 300, 300, 700, 0)]
		[InlineData(200, 300, 300, 0, 100)]
		[InlineData(500, 500, 500, 0, 0)]
		[InlineData(500, 0, 0, 500, 0)]
		public void A_claim_uses_the_margin_first_and_the_bank_for_the_rest(double claim, double margin, double fromMargin, double bankCr, double bankDr)
		{
			var s = BankInstrumentService.ClaimSplit((decimal)claim, (decimal)margin);
			Assert.Equal((decimal)fromMargin, s.FromMargin);
			Assert.Equal((decimal)bankCr, s.BankCredit);
			Assert.Equal((decimal)bankDr, s.BankDebit);
			// The entry balances: Dr claim + Dr bank-back = Cr margin + Cr bank.
			Assert.Equal((decimal)claim + s.BankDebit, s.FromMargin + s.BankCredit);
		}

		[Fact]
		public void Exposure_is_face_less_margin_while_active_and_nothing_once_closed()
		{
			var r = new BankInstrumentRow { Amount = 10000m, MarginAmount = 2500m, Status = BankInstrumentStatuses.Active };
			Assert.Equal(7500m, r.Exposure);
			r.Status = BankInstrumentStatuses.Released; Assert.Equal(0m, r.Exposure);
			r.Status = BankInstrumentStatuses.Claimed; Assert.Equal(0m, r.Exposure);
		}

		[Fact]
		public void The_face_amount_is_never_posted_only_the_margin()
		{
			var s = Src("BL", "BankInstrumentService.cs");
			var a = s.IndexOf("public async Task<(BankInstrumentRefusal? Refusal, int? Id)> CreateAsync", StringComparison.Ordinal);
			var body = s.Substring(a, s.IndexOf("// ------------------------------------------------------------------ the letter's lock", a, StringComparison.Ordinal) - a);
			Assert.Contains("Debit = margin", body);
			Assert.DoesNotContain("Debit = amount", body);
			Assert.Contains("if (margin > 0)", body);
		}

		[Theory]
		[InlineData("public async Task<BankInstrumentRefusal?> AddFeeAsync", "public async Task<BankInstrumentRefusal?> ExtendAsync")]
		[InlineData("public async Task<BankInstrumentRefusal?> ExtendAsync", "public async Task<BankInstrumentRefusal?> ReleaseAsync")]
		[InlineData("public async Task<BankInstrumentRefusal?> ReleaseAsync", "public async Task<BankInstrumentRefusal?> ClaimAsync")]
		[InlineData("public async Task<BankInstrumentRefusal?> ClaimAsync", "private Task<int> CloseAsync")]
		public void The_letter_is_locked_inside_the_transaction_before_anything_is_posted(string start, string end)
		{
			var s = Src("BL", "BankInstrumentService.cs");
			var a = s.IndexOf(start, StringComparison.Ordinal);
			var body = s.Substring(a, s.IndexOf(end, a, StringComparison.Ordinal) - a);
			var tx = body.IndexOf("ScopedTx.BeginOrJoinAsync", StringComparison.Ordinal);
			var lk = body.IndexOf("LockAsync(", StringComparison.Ordinal);
			var post = body.IndexOf("PostEventAsync(", StringComparison.Ordinal);
			Assert.True(tx >= 0 && lk > tx && post > lk, start);
			Assert.Contains("tx.CommitAsync", body);
		}

		[Fact]
		public void The_lock_is_an_update_that_rechecks_the_letter_is_active()
		{
			var s = Src("BL", "BankInstrumentService.cs");
			var a = s.IndexOf("private async Task<BankInstrument?> LockAsync", StringComparison.Ordinal);
			var body = s.Substring(a, 600);
			Assert.Contains("x.Status == BankInstrumentStatuses.Active", body);
			Assert.Contains("ExecuteUpdateAsync", body);
			// and the close re-checks it too, so a second release or claim changes nothing
			var c = s.IndexOf("private Task<int> CloseAsync", StringComparison.Ordinal);
			Assert.Contains("x.Status == BankInstrumentStatuses.Active", s.Substring(c, 300));
		}

		[Fact]
		public void Posting_goes_through_the_GL_writer_and_respects_the_approval_threshold()
		{
			var s = Src("BL", "BankInstrumentService.cs");
			Assert.Contains("AccountingApproval.DecideJournalAsync", s);
			Assert.Contains("decision.ForceDraft ? await _journals.CreateDraftAsync(input, userId) : await _journals.CreateAndPostAsync(input, userId)", s);
			Assert.DoesNotContain("_db.JournalEntries.Add", s);
			Assert.DoesNotContain("_db.JournalEntryLines.Add", s);
		}

		[Fact]
		public void A_margin_never_sits_on_a_bank_or_cash_box_account()
		{
			var s = Src("BL", "BankInstrumentService.cs");
			Assert.Contains("IsCashAccountAsync(companyId, acc.Value.Id)", s);
			Assert.Contains("_db.BankAccounts.AsNoTracking().AnyAsync(b => b.CompanyID == companyId && b.GlAccountId == accountId)", s);
			Assert.Contains("_db.CashBoxes.AsNoTracking().AnyAsync(c => c.CompanyID == companyId && c.GlAccountId == accountId)", s);
		}

		[Fact]
		public void The_letter_list_query_translates_to_sql()
		{
			using var db = new CrossBuy.Models.Context.CrossDbContext(new DbContextOptionsBuilder<CrossBuy.Models.Context.CrossDbContext>()
				.UseSqlServer("Server=none.invalid;Database=none;Integrated Security=true").Options);
			var svc = new BankInstrumentService(db, null!);
			var m = typeof(BankInstrumentService).GetMethod("Rows", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
			var q = (IQueryable<BankInstrumentRow>)m.Invoke(svc, new object[] { 1 })!;
			var sql = q.Where(x => x.BankName.Contains("x") && x.Status == BankInstrumentStatuses.Active)
				.OrderBy(x => x.Status == BankInstrumentStatuses.Active ? 0 : 1).ThenBy(x => x.ExpiryDate).Skip(20).Take(20).ToQueryString();
			Assert.Contains("BankInstruments", sql);
			Assert.Contains("BankInstrumentEvents", sql);   // the fees, summed in SQL
		}

		// Tenancy (TARGET, 2026-12-14): BankInstrumentEvents carries no CompanyID, so a letter's history is company-safe
		// only through its parent. The gate is Rows(companyId): its SQL must filter the company, GetAsync must go through
		// it and return before any event is read, and the re-read of the letter must filter the company on its own.
		// A real wrong-company call needs a database, which is not opened here (owner policy); each assertion below fails
		// if its leg of the gate is removed.
		[Fact]
		public void A_letters_history_is_read_only_after_its_company_gate()
		{
			using var db = new CrossBuy.Models.Context.CrossDbContext(new DbContextOptionsBuilder<CrossBuy.Models.Context.CrossDbContext>()
				.UseSqlServer("Server=none.invalid;Database=none;Integrated Security=true").Options);
			var svc = new BankInstrumentService(db, null!);
			var m = typeof(BankInstrumentService).GetMethod("Rows", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
			var sql = ((IQueryable<BankInstrumentRow>)m.Invoke(svc, new object[] { 7 })!).Where(x => x.Id == 1).ToQueryString();
			Assert.Matches(@"WHERE \[b\]\.\[CompanyID\] = @", sql);

			var s = Src("BL", "BankInstrumentService.cs");
			var a = s.IndexOf("public async Task<BankInstrumentDetail?> GetAsync(int companyId, int id)", StringComparison.Ordinal);
			var body = s.Substring(a, s.IndexOf("return new BankInstrumentDetail", a, StringComparison.Ordinal) - a);
			var gate = body.IndexOf("await Rows(companyId).FirstOrDefaultAsync(x => x.Id == id);", StringComparison.Ordinal);
			var stop = body.IndexOf("if (row == null) return null;", StringComparison.Ordinal);
			var events = body.IndexOf("_db.BankInstrumentEvents", StringComparison.Ordinal);
			Assert.True(gate >= 0 && stop > gate && events > stop);
			Assert.Contains("FirstAsync(x => x.ID == id && x.CompanyID == companyId)", body);
		}

		// --- expiry follow-up

		[Fact]
		public void The_follow_up_key_is_one_per_letter_and_expiry_and_fits_the_ledger()
		{
			var k = BankInstrumentExpiryFollowUp.Key(int.MaxValue, new DateTime(2026, 12, 31));
			Assert.Equal("BankInstrExpiry:2147483647:2026-12-31", k);
			Assert.True(k.Length <= 80);
			Assert.NotEqual(k, BankInstrumentExpiryFollowUp.Key(int.MaxValue, new DateTime(2027, 6, 30)));   // an extension is new work
		}

		[Fact]
		public void The_follow_up_runs_daily_in_its_own_try_and_only_for_active_letters()
		{
			var host = Src("BL", "Documents", "DocumentExpiryHostedService.cs");
			var i = host.IndexOf("BankInstrumentExpiryFollowUp", StringComparison.Ordinal);
			Assert.True(i > 0);
			var around = host.Substring(host.LastIndexOf("try", i, StringComparison.Ordinal), 900);
			Assert.Contains("catch (Exception ex) when (ex is not OperationCanceledException)", around);
			var f = Src("BL", "BankInstrumentExpiryFollowUp.cs");
			Assert.Contains("x.Status == BankInstrumentStatuses.Active", f);
			Assert.Contains("rule is { IsActive: false }", f);
			Assert.Contains("DueDate = i.ExpiryDate.Date", f);
			Assert.Equal("Accounting.InstrumentExpiry", BankInstrumentExpiryFollowUp.TaskType);
		}

		// --- screens

		[Theory]
		[InlineData(nameof(AccountingController.CreateBankInstrument), "post")]
		[InlineData(nameof(AccountingController.BankInstrumentFee), "post")]
		[InlineData(nameof(AccountingController.BankInstrumentExtend), "post")]
		[InlineData(nameof(AccountingController.BankInstrumentRelease), "post")]
		[InlineData(nameof(AccountingController.BankInstrumentClaim), "post")]
		[InlineData(nameof(AccountingController.RunBankInstrumentFollowUp), "post")]
		[InlineData(nameof(AccountingController.BankInstruments), "read")]
		[InlineData(nameof(AccountingController.BankInstrument), "read")]
		public void Each_action_carries_its_accounting_permission(string action, string perm)
		{
			var m = typeof(AccountingController).GetMethods().Single(x => x.Name == action);
			var a = m.CustomAttributes.SingleOrDefault(x => x.AttributeType.Name == "AccPermAttribute");
			Assert.NotNull(a);
			Assert.Equal(perm, a!.ConstructorArguments[0].Value);
		}

		[Theory]
		[InlineData("BankInstruments.cshtml")]
		[InlineData("BankInstrument.cshtml")]
		public void Every_save_asks_first_and_dates_are_isolated(string view)
		{
			var s = Src("Views", "Accounting", view);
			var forms = Regex.Matches(s, @"<form asp-action=""[^""]+"" method=""post""[^>]*>");
			Assert.NotEmpty(forms);
			Assert.All(forms, f => Assert.Contains("data-cb-confirm", f.Value));
			Assert.DoesNotContain("confirm(", s);
			Assert.DoesNotMatch(@"ToString\(""yyyy/MM/dd""\)", s);
		}

		[Theory]
		[InlineData("Views/Accounting/BankInstruments.cshtml", @"SR\[""((?:[^""\\]|\\.)*)""")]
		[InlineData("Views/Accounting/BankInstrument.cshtml", @"SR\[""((?:[^""\\]|\\.)*)""")]
		[InlineData("Controllers/AccountingController.BankInstruments.cs", @"L\[""((?:[^""\\]|\\.)*)""")]
		[InlineData("Controllers/AccountingController.BankInstruments.cs", @"bi\.\w+Async, ""([^""]+)""")]
		[InlineData("BL/BankInstrumentService.cs", @"new\((?:""[a-zA-Z]+""|null), ""((?:[^""\\]|\\.)*)""")]
		public void Every_string_has_its_three_translations(string file, string pattern)
		{
			var keys = Regex.Matches(Src(file.Split('/')), pattern).Select(m => m.Groups[1].Value).Distinct().ToList();
			Assert.NotEmpty(keys);
			foreach (var lang in new[] { "ar", "en", "fr" })
			{
				var have = ResxKeys(lang);
				Assert.Empty(keys.Where(k => !have.Contains(k)).Select(k => lang + ": " + k));
			}
		}

		// The entry screen labels its journal type with the VIEW's localizer (IViewLocalizer resolves per view, not from
		// SharedResources): without these keys it showed the raw codes «BankInstrument» and «PettyCash».
		[Theory]
		[InlineData("ar")]
		[InlineData("en")]
		[InlineData("fr")]
		public void The_entry_screen_names_the_letter_and_petty_cash_journal_types(string lang)
		{
			var t = Src("Resources", "Views", "Accounting", "JournalEntry." + lang + ".resx");
			Assert.Contains("<data name=\"" + BankInstrumentService.JournalType + "\"", t);
			Assert.Contains("<data name=\"" + PettyCashService.JournalType + "\"", t);
			Assert.Contains("@Localizer[Model.JournalType]", Src("Views", "Accounting", "JournalEntry.cshtml"));
		}

		[Fact]
		public void The_letter_statuses_do_not_borrow_another_modules_wording()
		{
			// "Released" already means «المُحمّل» (amortization) and "Margin" belongs to another module: the letter
			// screens use keys of their own.
			foreach (var v in new[] { "BankInstruments.cshtml", "BankInstrument.cshtml" })
			{
				var s = Src("Views", "Accounting", v);
				Assert.DoesNotContain("SR[\"Released\"]", s);
				Assert.DoesNotContain("SR[\"Margin\"]", s);
			}
		}

		[Fact]
		public void No_local_in_the_new_files_is_named_from_or_to()
		{
			foreach (var f in new[] { new[] { "BL", "BankInstrumentService.cs" }, new[] { "BL", "BankInstrumentExpiryFollowUp.cs" }, new[] { "Controllers", "AccountingController.BankInstruments.cs" } })
				Assert.DoesNotMatch(@"\bvar (from|to)\b|\b(DateTime\??|int\??) (from|to)\b", Src(f));
		}

		[Fact]
		public void The_slice_adds_no_trigger_and_one_entry_per_event()
		{
			var sql = Src("deploy", "sql", "accounting_phase1_bank_instruments.sql");
			Assert.DoesNotContain("CREATE TRIGGER", sql, StringComparison.OrdinalIgnoreCase);
			Assert.Contains("UX_BankInstrumentEvents_Entry", sql);
			Assert.Contains("WHERE [JournalEntryId] IS NOT NULL", sql);
			Assert.Contains("UX_BankInstruments_Reference", sql);
		}

		private static HashSet<string> ResxKeys(string lang)
		{
			var t = Src("Resources", "SharedResources." + lang + ".resx");
			return Regex.Matches(t, @"<data name=""([^""]*)""").Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value)).ToHashSet(StringComparer.Ordinal);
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
