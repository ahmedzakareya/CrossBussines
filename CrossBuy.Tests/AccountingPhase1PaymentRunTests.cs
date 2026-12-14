using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CrossBuy.BL;
using CrossBuy.BL.Hr;
using CrossBuy.BL.Reporting;
using CrossBuy.Controllers;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests
{
	// ACCOUNTING PHASE 1 item 13: the supplier payment run.
	// No database of any kind is opened here (owner policy). The rules are pure functions; the model is checked against
	// the slice with the real provider and no connection; the payment itself goes through the existing writer
	// (PayableService.CreatePaymentAsync) and was proved end to end on the local database.
	public class AccountingPhase1PaymentRunTests
	{
		private static readonly DateTime Today = new(2026, 12, 14);
		private const string GoodIban = "KW81CBKU0000000000001234560101";

		private static PaymentRunInvoice Inv(int id, int dueInDays, decimal left = 100m) => new(id, "PI-" + id, null, Today.AddDays(dueInDays - 30), Today.AddDays(dueInDays), left);

		// ------------------------------------------------------------ what a run takes from each supplier

		[Fact]
		public void A_supplier_s_invoices_are_taken_oldest_first_while_they_are_due()
		{
			var fifo = new[] { (Inv(1, -10), false), (Inv(2, -1), false), (Inv(3, 0), false), (Inv(4, 5), false) };
			var (take, stopped) = PaymentRunService.Prefix(fifo, Today);
			Assert.Equal(new[] { 1, 2, 3 }, take.Select(i => i.InvoiceId));   // due today is due
			Assert.False(stopped);
		}

		[Fact]
		public void The_list_stops_at_the_first_invoice_not_due_even_if_a_later_one_is_due()
		{
			// CreatePaymentAsync settles the OLDEST open invoices first: skipping invoice 2 to take invoice 3 would make the
			// voucher pay invoice 2 instead of the invoice the run shows
			var fifo = new[] { (Inv(1, -3), false), (Inv(2, 9), false), (Inv(3, -1), false) };
			var (take, _) = PaymentRunService.Prefix(fifo, Today);
			Assert.Equal(new[] { 1 }, take.Select(i => i.InvoiceId));
		}

		[Fact]
		public void The_list_stops_at_an_invoice_another_open_run_holds_and_says_so()
		{
			var fifo = new[] { (Inv(1, -3), false), (Inv(2, -2), true), (Inv(3, -1), false) };
			var (take, stopped) = PaymentRunService.Prefix(fifo, Today);
			Assert.Equal(new[] { 1 }, take.Select(i => i.InvoiceId));
			Assert.True(stopped);
			var (none, held) = PaymentRunService.Prefix(new[] { (Inv(9, -5), true) }, Today);
			Assert.Empty(none);
			Assert.True(held);
		}

		// ------------------------------------------------------------ refusals, each under its field

		private static PaymentRunForm Good() => new() { BankAccountId = 3, PayDate = Today, DueBy = Today, VendorIds = new[] { 7, 8 } };

		[Fact]
		public void A_complete_run_form_passes()
		{
			Assert.Null(PaymentRunService.CheckForm(Good()));
		}

		[Theory]
		[InlineData("bankAccountId")]
		[InlineData("payDate")]
		[InlineData("dueBy")]
		[InlineData("vendorIds")]
		[InlineData("tooMany")]
		public void Each_missing_entry_of_a_run_is_refused_under_its_own_field(string what)
		{
			var f = Good();
			switch (what)
			{
				case "bankAccountId": f.BankAccountId = null; break;
				case "payDate": f.PayDate = null; break;
				case "dueBy": f.DueBy = null; break;
				case "vendorIds": f.VendorIds = Array.Empty<int>(); break;
				case "tooMany": f.VendorIds = Enumerable.Range(1, PaymentRunService.MaxSuppliers + 1).ToArray(); break;
			}
			var r = PaymentRunService.CheckForm(f);
			Assert.NotNull(r);
			Assert.Equal(what == "tooMany" ? "vendorIds" : what, r!.Field);
			// the same supplier ticked twice is one supplier, not two
			f = Good(); f.VendorIds = Enumerable.Repeat(5, PaymentRunService.MaxSuppliers + 3).ToArray();
			Assert.Null(PaymentRunService.CheckForm(f));
		}

		[Fact]
		public void A_supplier_s_iban_is_checked_by_its_check_digits()
		{
			Assert.Null(PaymentRunService.BankProblem(GoodIban));
			Assert.Null(PaymentRunService.BankProblem("kw81 cbku 0000 0000 0000 1234 5601 01"));
			Assert.Equal(PaymentRunService.ProblemNoIban, PaymentRunService.BankProblem(null));
			Assert.Equal(PaymentRunService.ProblemNoIban, PaymentRunService.BankProblem("  "));
			Assert.Equal(PaymentRunService.ProblemBadIban, PaymentRunService.BankProblem("KW82CBKU0000000000001234560101"));   // one check digit off
			Assert.Equal(GoodIban, PaymentRunService.NormIban(" kw81 CBKU0000000000001234560101 "));
		}

		[Theory]
		[InlineData("vendorId")]
		[InlineData("beneficiaryName")]
		[InlineData("iban")]
		[InlineData("swiftCode")]
		public void Each_wrong_entry_of_a_bank_account_is_refused_under_its_own_field(string what)
		{
			VendorBankForm F() => new() { VendorId = 7, BeneficiaryName = "Example Trading", Iban = GoodIban, SwiftCode = "NBOKKWKW" };
			Assert.Null(PaymentRunService.CheckVendorBank(F()));
			var g = F(); g.SwiftCode = "NBOKKWKWXXX"; Assert.Null(PaymentRunService.CheckVendorBank(g));
			g = F(); g.SwiftCode = null; Assert.Null(PaymentRunService.CheckVendorBank(g));
			var f = F();
			switch (what)
			{
				case "vendorId": f.VendorId = null; break;
				case "beneficiaryName": f.BeneficiaryName = " "; break;
				case "iban": f.Iban = "KW00CBKU0000000000001234560101"; break;
				case "swiftCode": f.SwiftCode = "NBOKKW"; break;
			}
			Assert.Equal(what, PaymentRunService.CheckVendorBank(f)!.Field);
		}

		// ------------------------------------------------------------ the writes

		private static string Body(string src, string signature)
		{
			var at = src.IndexOf(signature, StringComparison.Ordinal);
			Assert.True(at >= 0, signature);
			var b = src[at..];
			return b[..b.IndexOf("\n\t\t}", StringComparison.Ordinal)];
		}

		[Fact]
		public void Paying_rechecks_each_supplier_and_reads_the_voucher_back_inside_one_transaction()
		{
			var s = Body(Src("BL", "PaymentRunService.cs"), "public async Task<PaymentRunRefusal?> PayAsync(");
			Assert.Equal(1, Regex.Matches(s, @"ScopedTx\.BeginOrJoinAsync").Count);
			Assert.Equal(1, Regex.Matches(s, @"tx\.CommitAsync\(\)").Count);
			// the supplier's open invoices NOW must be exactly the head of the list, amount for amount, before the voucher
			var recheck = s.IndexOf("OpenInvoicesAsync(companyId, new[] { g.Key }, runId, ct)", StringComparison.Ordinal);
			var voucher = s.IndexOf("_ap.CreatePaymentAsync(companyId, g.Key, run.PayDate, amount, Method, gl,", StringComparison.Ordinal);
			var readBack = s.IndexOf("_db.PaymentAllocations.AsNoTracking().Where(a => a.PaymentId == pay.ID)", StringComparison.Ordinal);
			Assert.True(recheck > 0 && recheck < voucher && voucher < readBack);
			Assert.Contains("open[k].Inv.InvoiceId == l.PurchaseInvoiceId && open[k].Inv.Remaining == l.Amount && !open[k].Held", s);
			Assert.Contains("alloc.Count == mine.Count && mine.All(l => alloc.Any(a => a.PurchaseInvoiceId == l.PurchaseInvoiceId && a.ForeignAmount == l.Amount))", s);
			// every refusal after the transaction opened rolls it back: nothing half-paid
			var refusals = Regex.Matches(s[s.IndexOf("ScopedTx", StringComparison.Ordinal)..], @"return new\(");
			var rollbacks = Regex.Matches(s[s.IndexOf("ScopedTx", StringComparison.Ordinal)..], @"await tx\.RollbackAsync\(\); return new\(");
			Assert.Equal(refusals.Count, rollbacks.Count);
			// the run moves to Paid once, rechecking it is still Approved
			Assert.Contains("r.Status == PaymentRunStatuses.Approved)\n\t\t\t\t.ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, PaymentRunStatuses.Paid)", s.Replace("\r\n", "\n"));
		}

		[Fact]
		public void Approval_is_by_another_person_by_a_chief_at_the_threshold_and_only_with_every_bank_account()
		{
			var s = Body(Src("BL", "PaymentRunService.cs"), "public async Task<PaymentRunRefusal?> ApproveAsync(");
			Assert.Contains("if (actorId is not > 0) return new(null, MsgNoActor);", s);
			Assert.Contains("if (actorId == run.CreatedBy) return new(null, MsgMaker);", s);
			Assert.Contains("AccountingApproval.NeedsChief(threshold, run.Total) && !await AccountingApproval.IsChiefAsync(_db, companyId, actorId, ct)", s);
			Assert.Contains("if (missing.Count > 0) return new(null, MsgBankDetails,", s);
			Assert.Contains("r.Status == PaymentRunStatuses.Draft)", s);
			Assert.Contains("return moved == 1 ? null : new(null, MsgAlreadyChanged);", s);
			// and the database refuses the same thing whatever the code does
			Assert.Contains("CONSTRAINT CK_PaymentRuns_Maker CHECK ([ApprovedBy] IS NULL OR [ApprovedBy] <> [CreatedBy])", Src("deploy", "sql", "accounting_phase1_payment_runs.sql"));
		}

		// TARGET review of SQL-90: creation turned an unidentified actor into CreatedBy = 0 while approval refused the same
		// case, and pay/cancel would have met CK_PaymentRuns_Paid / _Cancelled as a raw 547. Each of the four writes is CALLED
		// here with no identifiable actor: it must answer MsgNoActor without ever opening the database, so no PaymentRuns row,
		// no status change and no PaymentRunLines can have been written. A guard missing from any one method fails that
		// method's case alone (the interceptor throws on the first open).
		private sealed class NoOpenInterceptor : Microsoft.EntityFrameworkCore.Diagnostics.DbConnectionInterceptor
		{
			public int Opens;
			public override Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult ConnectionOpening(System.Data.Common.DbConnection c,
				Microsoft.EntityFrameworkCore.Diagnostics.ConnectionEventData e, Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult r)
			{ Opens++; throw new InvalidOperationException("the database was reached"); }
			public override System.Threading.Tasks.ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult> ConnectionOpeningAsync(System.Data.Common.DbConnection c,
				Microsoft.EntityFrameworkCore.Diagnostics.ConnectionEventData e, Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult r, System.Threading.CancellationToken ct = default)
			{ Opens++; throw new InvalidOperationException("the database was reached"); }
		}

		public static IEnumerable<object?[]> NoActorCases()
		{
			foreach (var m in new[] { "Create", "Approve", "Pay", "Cancel" })
				foreach (var a in new int?[] { null, 0, -3 }) yield return new object?[] { m, a };
		}

		[Theory]
		[MemberData(nameof(NoActorCases))]
		public void An_unidentified_actor_is_refused_before_anything_is_read_or_written(string method, int? actorId)
		{
			var spy = new NoOpenInterceptor();
			using var db = new CrossBuy.Models.Context.CrossDbContext(new DbContextOptionsBuilder<CrossBuy.Models.Context.CrossDbContext>()
				.UseSqlServer("Server=none.invalid;Database=none;Integrated Security=true").AddInterceptors(spy).Options);
			var svc = new PaymentRunService(db, null!, null!);
			// a form that passes CheckForm, so a missing guard on creation goes on to the database rather than a form refusal
			var form = new PaymentRunForm { BankAccountId = 3, PayDate = new DateTime(2026, 12, 20), DueBy = new DateTime(2026, 12, 31), VendorIds = new[] { 3014 } };
			PaymentRunRefusal? refusal = method switch
			{
				"Create" => svc.CreateAsync(1, form, actorId).GetAwaiter().GetResult().Refusal,
				"Approve" => svc.ApproveAsync(1, 42, actorId).GetAwaiter().GetResult(),
				"Pay" => svc.PayAsync(1, 42, actorId).GetAwaiter().GetResult(),
				"Cancel" => svc.CancelAsync(1, 42, "duplicate run", actorId).GetAwaiter().GetResult(),
				_ => throw new ArgumentOutOfRangeException(nameof(method)),
			};
			Assert.NotNull(refusal);
			Assert.Equal(PaymentRunService.MsgNoActor, refusal!.Message);
			Assert.Null(refusal.Field);
			Assert.Equal(0, spy.Opens);
			Assert.Empty(db.ChangeTracker.Entries());
		}

		[Theory]
		[InlineData(5)]
		[InlineData(1042)]
		public void An_identified_actor_is_the_one_recorded_as_making_the_run(int actorId)
		{
			// the other half of "names the real person": the refusals above prove nobody is recorded as employee 0; this proves
			// the person who made the run is the one recorded. CreateAsync reads the bank account and the proposal before it
			// builds the run, so the draft is built by NewRun, which it calls; the run is never built anywhere else.
			var form = new PaymentRunForm { BankAccountId = 3, PayDate = new DateTime(2026, 12, 20, 15, 30, 0), DueBy = new DateTime(2026, 12, 31), Notes = "December run", VendorIds = new[] { 3014 } };
			var run = PaymentRunService.NewRun(1, form, 5, 110.5m, actorId);
			Assert.Equal(actorId, run.CreatedBy);
			Assert.Null(run.ApprovedBy);
			Assert.Equal(PaymentRunStatuses.Draft, run.Status);
			Assert.Equal(new DateTime(2026, 12, 20), run.PayDate);
			Assert.Equal(110.5m, run.Total);
			var src = Src("BL", "PaymentRunService.cs");
			Assert.Empty(Regex.Matches(src, @"\bnew PaymentRun\b"));   // only NewRun builds one (PaymentRunLine does not match)
			// whatever the spelling (new PaymentRun { }, PaymentRun r = new() { }, r.CreatedBy = ...), recording a maker is one
			// assignment in one place: a second means a run is built somewhere else (TARGET review of 3bdc72db)
			Assert.Single(Regex.Matches(src, @"\bCreatedBy\s*=(?!=)"));
			Assert.Contains("var run = NewRun(companyId, f, functional, proposal.Sum(v => v.Total), actorId.Value);", Body(src, "public async Task<(PaymentRunRefusal? Refusal, int? Id)> CreateAsync("));
		}

		[Theory]
		[InlineData(null)]
		[InlineData(0)]
		[InlineData(42)]
		public void The_held_lines_query_parameterises_for_the_run_being_paid(int? exceptRunId)
		{
			// The browser test's Pay step (run 2 on :7183) failed with HTTP 500: "The binary operator NotEqual is not defined for
			// the types 'System.Int32' and 'System.Nullable`1[System.Int32]'", thrown by EF while parameterising this query. Only
			// Pay passes a run id (create and the proposal pass null), so the null case alone never showed it. ToQueryString runs
			// that same parameterisation and translation without opening a connection.
			using var db = NoDb();
			var sql = PaymentRunService.HeldLines(db, 1, new List<int> { 6080, 6081 }, exceptRunId).ToQueryString();
			Assert.Contains("[PaymentRunId] <> @", sql);   // the run being paid is excluded through a parameter
			Assert.Contains("[IsOpen] = CAST(1 AS bit)", sql);
		}

		[Fact]
		public void No_write_records_employee_zero()
		{
			// a tripwire only; the behaviour is pinned by the theory above
			Assert.DoesNotContain("actorId ?? 0", Src("BL", "PaymentRunService.cs"));
		}

		[Fact]
		public void The_bank_file_pays_the_whole_run_or_is_refused()
		{
			// the engine drops a line with a problem; a run whose supplier lost a valid IBAN after approval must not
			// produce a file that silently leaves that supplier out
			var s = Body(Src("BL", "PaymentRunService.cs"), "public async Task<(PaymentRunRefusal? Refusal, HrBankFileResult? File)> BankFileAsync(");
			Assert.Contains("if (broken.Count > 0) return (new(null, MsgBankDetails,", s);
			Assert.True(s.IndexOf("broken.Count > 0", StringComparison.Ordinal) < s.IndexOf("HrBankFileService.Build(", StringComparison.Ordinal));
			Assert.Contains("PaymentDay = d.Run.PayDate.Day", s);
			Assert.Contains("HrBankFileFields.Supplier", s);
		}

		[Fact]
		public void A_run_never_names_an_account_code_and_pays_only_in_the_company_currency()
		{
			var s = Src("BL", "PaymentRunService.cs");
			Assert.DoesNotMatch(@"Code == ""\d+""", s);
			Assert.Contains("if (b.CurrencyId != null && b.CurrencyId != functional) return (new(\"bankAccountId\", MsgBankForeign), 0);", s);
			Assert.Contains("(i.CurrencyId ?? functional) == functional", s);
			Assert.Contains("a.IsActive && a.IsPostable", s);
			Assert.Contains("Number: 2601 or 2627", s);   // another run took an invoice between the proposal and the save
			Assert.Contains("CancelReason, why", s);
		}

		// ------------------------------------------------------------ the transfer file

		private static CrossBuy.Models.Context.Admin.HrBankFileFormat SupplierFormat(int payDay) => new()
		{
			CompanyID = 1, Kind = HrBankFileFields.Supplier, Delimiter = ",", HeaderRow = true, WithBom = false, DateFormat = "dd/MM/yyyy", DecimalPlaces = 3, TrailerRow = "CountTotal",
			FileNamePattern = "SUPPLIERS_PR-2026-00042.csv", PaymentDay = payDay,
			ColumnsJson = JsonSerializer.Serialize(HrBankFileService.DefaultColumns(HrBankFileFields.Supplier)),
		};

		[Fact]
		public void The_supplier_file_carries_the_iban_the_amount_the_run_s_date_and_the_reference()
		{
			var lines = new[]
			{
				new HrBankFileLine(1, 7, "Example Trading", "Example Trading", null, GoodIban, "NBK", 0, 0, 1250.5m, 0, 1250.5m, null, Reference: "PR-2026-00042 INV-77"),
				new HrBankFileLine(2, 8, "Second, Co", "Second, Co", null, GoodIban, null, 0, 0, 99m, 0, 99m, null, Reference: "PR-2026-00042 A-9"),
			};
			var file = HrBankFileService.Build(SupplierFormat(17), lines, 2026, 12, "KWD");
			var text = Encoding.UTF8.GetString(file.Content).Split("\r\n");
			Assert.Equal("SEQ,BENEFICIARY,IBAN,BANK,AMOUNT,CURRENCY,VALUE_DATE,REFERENCE", text[0]);
			Assert.Equal("1,Example Trading," + GoodIban + ",NBK,1250.500,KWD,17/12/2026,PR-2026-00042 INV-77", text[1]);
			Assert.Equal("2,\"Second, Co\"," + GoodIban + ",,99.000,KWD,17/12/2026,PR-2026-00042 A-9", text[2]);
			Assert.Equal("TOTAL,2,1349.500", text[3]);
			Assert.Equal(1349.5m, file.Total);
			Assert.Equal("SUPPLIERS_PR-2026-00042.csv", file.FileName);
		}

		[Fact]
		public void The_supplier_kind_has_its_own_catalogue_default_and_save_rule()
		{
			Assert.Equal(HrBankFileFields.Supplier, HrBankFileFields.Norm("supplier"));
			Assert.Equal(HrBankFileFields.Bank, HrBankFileFields.Norm(null));
			Assert.Equal(HrBankFileFields.Insurance, HrBankFileFields.Norm("Insurance"));
			var cat = HrBankFileFields.For(HrBankFileFields.Supplier).Select(f => f.Key).ToList();
			foreach (var k in new[] { "Iban", "Net", "Reference", "PaymentDate", "Constant" }) Assert.Contains(k, cat);
			Assert.DoesNotContain("CivilId", cat);   // a supplier has no civil ID
			Assert.DoesNotContain("Reference", HrBankFileFields.For(HrBankFileFields.Bank).Select(f => f.Key));
			Assert.Contains(HrBankFileService.DefaultColumns(HrBankFileFields.Supplier), c => c.Field == "Reference");
			using var db = NoDb();
			var svc = new HrBankFileService(db);
			var noIban = HrBankFileService.DefaultColumns(HrBankFileFields.Supplier).Where(c => c.Field != "Iban").ToList();
			var (ok, _, en) = svc.SaveAsync(1, SupplierFormat(0), noIban, null).GetAwaiter().GetResult();   // refused before any read
			Assert.False(ok);
			Assert.Equal("The supplier file needs the amount and IBAN columns", en);
			Assert.Contains("\"SUPPLIERS_{run}.csv\"", Src("BL", "Hr", "HrBankFile.cs"));
			// the HR screens keep to the salary and insurance files: a crafted ?kind=supplier there is the salary file, so the
			// HR payroll gate never reads or saves the accounting supplier format
			var hr = Src("Controllers", "AdminController.BankFile.cs");
			Assert.Single(Regex.Matches(hr, @"var k = CrossBuy\.BL\.Hr\.HrBankFileFields\.Norm\(kind\);"));   // only inside the helper
			Assert.Equal(4, Regex.Matches(hr, @"var k = HrScreenKind\(kind\);").Count);
			Assert.Contains("return k == CrossBuy.BL.Hr.HrBankFileFields.Supplier ? CrossBuy.BL.Hr.HrBankFileFields.Bank : k;", hr);
		}

		// ------------------------------------------------------------ the slice and the model

		private static CrossBuy.Models.Context.CrossDbContext NoDb() => new(new DbContextOptionsBuilder<CrossBuy.Models.Context.CrossDbContext>()
			.UseSqlServer("Server=none.invalid;Database=none;Integrated Security=true").Options);

		[Fact]
		public void The_model_matches_the_slice_column_by_column()
		{
			var slice = Src("deploy", "sql", "accounting_phase1_payment_runs.sql");
			foreach (var t in new[] { typeof(PaymentRun), typeof(PaymentRunLine), typeof(VendorBankAccount) })
				foreach (var p in t.GetProperties())
					Assert.Contains("(N'" + t.Name + "s',N'" + p.Name + "')", slice);   // in the read-back
			foreach (var s in new[] { PaymentRunStatuses.Draft, PaymentRunStatuses.Approved, PaymentRunStatuses.Paid, PaymentRunStatuses.Cancelled }) Assert.Contains("N'" + s + "'", slice);
			Assert.Contains("SET LOCK_TIMEOUT 60000;", slice);
			Assert.True(slice.IndexOf("SET LOCK_TIMEOUT 60000;", StringComparison.Ordinal) < slice.IndexOf("BEGIN TRANSACTION;", StringComparison.Ordinal));
			Assert.Contains("THROW 51763", slice);
			Assert.Contains("CREATE UNIQUE INDEX UX_PaymentRunLines_OpenInvoice ON dbo.PaymentRunLines ([PurchaseInvoiceId]) WHERE [IsOpen] = 1;", slice);
			Assert.Contains("(N'dbo.PaymentRunLines',N'UX_PaymentRunLines_OpenInvoice',1,1)", slice);   // unique AND filtered, pinned
			Assert.DoesNotMatch(@"\bDROP\s", slice);
			// an index is created only through EXEC and only when its columns exist, so a table of another shape reaches the
			// read-back and is refused there by name (51763) instead of failing the whole batch at compile time
			Assert.DoesNotMatch(@"(?m)^\s*CREATE (UNIQUE )?INDEX", slice);
			Assert.Equal(5, Regex.Matches(slice, @"EXEC\(N'CREATE (UNIQUE )?INDEX").Count);
			Assert.Equal(5, Regex.Matches(slice, @"(?m)^   AND COL_LENGTH\(").Count);
			Assert.DoesNotContain("TRIGGER", slice);
			using var db = NoDb();
			Assert.Equal("PaymentRuns", db.Model.FindEntityType(typeof(PaymentRun))!.GetTableName());
			Assert.Equal("PaymentRunLines", db.Model.FindEntityType(typeof(PaymentRunLine))!.GetTableName());
			Assert.Equal("VendorBankAccounts", db.Model.FindEntityType(typeof(VendorBankAccount))!.GetTableName());
			var run = db.Model.FindEntityType(typeof(PaymentRun))!;
			Assert.Equal("date", run.FindProperty(nameof(PaymentRun.PayDate))!.GetColumnType());
			Assert.Equal("date", run.FindProperty(nameof(PaymentRun.DueBy))!.GetColumnType());
			// no navigation, so EF invents no shadow key column the slice does not have
			foreach (var t in new[] { typeof(PaymentRun), typeof(PaymentRunLine), typeof(VendorBankAccount) })
				Assert.Empty(db.Model.FindEntityType(t)!.GetProperties().Where(p => p.IsShadowProperty()).Select(p => t.Name + "." + p.Name));
		}

		[Fact]
		public void The_runs_list_is_read_for_one_company_and_its_search_reaches_the_database()
		{
			using var db = NoDb();
			var sql = db.PaymentRuns.AsNoTracking().Where(r => r.CompanyID == 42 && r.Status == PaymentRunStatuses.Draft).ToQueryString();
			Assert.Matches(@"\[CompanyID\] = 42", sql);
			var src = Body(Src("BL", "PaymentRunService.cs"), "public async Task<(List<PaymentRunRow> Rows, int Total)> ListAsync(");
			Assert.Contains("_db.PaymentRuns.AsNoTracking().Where(r => r.CompanyID == companyId)", src);
			Assert.Contains(".Skip((page - 1) * pageSize).Take(pageSize)", src);
			foreach (var m in new[] { "private async Task<Dictionary<int, List<(PaymentRunInvoice Inv, bool Held, int? HeldBy)>>> OpenInvoicesAsync(",
				"public async Task<(List<VendorBankRow> Rows, int Total)> VendorBanksAsync(", "public async Task<PaymentRunDetail?> DetailAsync(" })
				Assert.Contains("CompanyID == companyId", Body(Src("BL", "PaymentRunService.cs"), m));
		}

		// ------------------------------------------------------------ screens

		private static readonly string[] ActionNames = { "PaymentRuns", "PaymentRunNew", "CreatePaymentRun", "PaymentRun", "ApprovePaymentRun", "PayPaymentRun",
			"CancelPaymentRun", "PaymentRunBankFile", "VendorBankAccounts", "SaveVendorBank", "SupplierFileFormat", "SaveSupplierFileFormat" };

		public static IEnumerable<object[]> Actions() => typeof(AccountingController).GetMethods()
			.Where(m => m.DeclaringType == typeof(AccountingController) && ActionNames.Contains(m.Name)).Select(m => new object[] { m.Name });

		[Theory]
		[MemberData(nameof(Actions))]
		public void Each_action_is_gated_with_the_right_permission(string action)
		{
			var m = typeof(AccountingController).GetMethods().Single(x => x.Name == action);
			var attr = m.CustomAttributes.Single(x => x.AttributeType.Name == "AccPermAttribute");
			var expected = action switch { "PaymentRuns" or "PaymentRun" or "VendorBankAccounts" or "SupplierFileFormat" => "read", "SaveSupplierFileFormat" => "manage", _ => "pay" };
			Assert.Equal(expected, attr.ConstructorArguments[0].Value);
			bool post = m.CustomAttributes.Any(x => x.AttributeType.Name == "HttpPostAttribute");
			Assert.Equal(post, m.CustomAttributes.Any(x => x.AttributeType.Name == "ValidateAntiForgeryTokenAttribute"));
		}

		[Fact]
		public void There_are_twelve_actions()
		{
			Assert.Equal(12, Actions().Count());
		}

		[Fact]
		public void Every_save_asks_first_and_never_through_the_browser()
		{
			var pages = new Dictionary<string, string[]>
			{
				["PaymentRunNew.cshtml"] = new[] { "CreatePaymentRun" },
				["PaymentRun.cshtml"] = new[] { "ApprovePaymentRun", "PayPaymentRun", "CancelPaymentRun" },
				["VendorBankAccounts.cshtml"] = new[] { "SaveVendorBank" },
				["SupplierFileFormat.cshtml"] = new[] { "SaveSupplierFileFormat" },
			};
			foreach (var (v, forms) in pages)
			{
				var page = Src("Views", "Accounting", v);
				foreach (var a in forms)
					Assert.Matches(@"<form asp-action=""" + a + @"""[^>]*method=""post""[^>]*data-cb-confirm data-cb-action=""generic"" data-cb-text=""@SR\[""[^""]+""\]""", page);
				Assert.Equal(forms.Length, Regex.Matches(page, @"method=""post""").Count);
			}
			foreach (var v in new[] { "PaymentRuns.cshtml", "PaymentRunNew.cshtml", "PaymentRun.cshtml", "VendorBankAccounts.cshtml", "SupplierFileFormat.cshtml" })
			{
				var s = Src("Views", "Accounting", v);
				Assert.DoesNotContain("confirm(", s);
				Assert.DoesNotContain("alert(", s);
				Assert.DoesNotContain("innerHTML", s);
				Assert.DoesNotContain("ki-plus", s);
				Assert.DoesNotContain("badge-success", s);
				Assert.DoesNotContain("badge-warning", s);
			}
		}

		[Fact]
		public void A_refusal_is_shown_under_its_field_or_once_on_the_page_and_the_lists_search_and_page()
		{
			var create = Src("Views", "Accounting", "PaymentRunNew.cshtml");
			foreach (var f in new[] { "bankAccountId", "payDate", "dueBy", "vendorIds" }) Assert.Contains("ErrFor(\"" + f + "\")", create);
			var bank = Src("Views", "Accounting", "VendorBankAccounts.cshtml");
			foreach (var f in new[] { "vendorId", "beneficiaryName", "iban", "swiftCode" }) Assert.Contains("ErrFor(\"" + f + "\")", bank);
			var run = Src("Views", "Accounting", "PaymentRun.cshtml");
			Assert.Contains("err[0] == \"cancel\" && err[1] == \"reason\"", run);
			Assert.Equal(1, Regex.Matches(run, "@ePage").Count);
			foreach (var v in new[] { create, bank, run }) Assert.Contains("class=\"invalid-feedback d-block\"", v);
			foreach (var v in new[] { "PaymentRuns.cshtml", "VendorBankAccounts.cshtml" })
			{
				var s = Src("Views", "Accounting", v);
				Assert.Contains("name=\"q\"", s);
				Assert.Contains("class=\"pagination\"", s);
			}
			// a hidden false comes AFTER its checkbox, or the first value bound is always false
			Assert.True(bank.IndexOf("type=\"checkbox\" name=\"missing\"", StringComparison.Ordinal) < bank.IndexOf("type=\"hidden\" name=\"missing\" value=\"false\"", StringComparison.Ordinal));
			var fmt = Src("Views", "Accounting", "SupplierFileFormat.cshtml");
			foreach (var n in new[] { "headerRow", "withBom" })
				Assert.True(fmt.IndexOf("type=\"checkbox\" name=\"" + n + "\"", StringComparison.Ordinal) < fmt.IndexOf("type=\"hidden\" name=\"" + n + "\" value=\"false\"", StringComparison.Ordinal), n);
		}

		[Fact]
		public void Buttons_that_write_show_only_to_who_may_press_them_and_the_maker_is_not_offered_approval()
		{
			var run = Src("Views", "Accounting", "PaymentRun.cshtml");
			Assert.Contains("@if (canPay && isDraft && !iMadeIt)", run);
			Assert.Contains("@if (canPay && isApproved)", run);
			Assert.Contains("@if (canPay && (isDraft || isApproved))", run);
			Assert.Contains("@if (canPay) { <button type=\"button\" class=\"btn btn-sm btn-primary\" data-bs-toggle=\"modal\" data-bs-target=\"#mNewRun\"", Src("Views", "Accounting", "PaymentRuns.cshtml"));
			Assert.Contains("<fieldset @(canManage ? \"\" : \"disabled\")>", Src("Views", "Accounting", "SupplierFileFormat.cshtml"));
			var c = Src("Controllers", "AccountingController.PaymentRuns.cs");
			Assert.Contains("ViewBag.CanPay = await _access.CanAsync(\"pay\");", c);
			Assert.Contains("ViewBag.CanManage = await _access.CanAsync(\"manage\");", c);
			Assert.Contains("ViewBag.Me = _access.CurrentEmployeeId();", c);
		}

		[Fact]
		public void A_value_inside_a_refusal_keeps_its_own_direction_in_an_Arabic_sentence()
		{
			var c = Src("Controllers", "AccountingController.PaymentRuns.cs");
			Assert.Contains("\"\\u2066\" + (a is decimal d ? d.ToString(fmt.N) : Convert.ToString(a, System.Globalization.CultureInfo.InvariantCulture)) + \"\\u2069\"", c);
		}

		[Fact]
		public void Every_string_has_its_three_translations()
		{
			var keys = typeof(PaymentRunService).GetFields().Where(f => f.IsLiteral && f.Name.StartsWith("Msg", StringComparison.Ordinal))
				.Select(f => (string)f.GetRawConstantValue()!).ToList();
			foreach (var v in new[] { "PaymentRuns.cshtml", "PaymentRunNew.cshtml", "PaymentRun.cshtml", "VendorBankAccounts.cshtml", "SupplierFileFormat.cshtml", "_PaymentRunStatus.cshtml" })
				keys.AddRange(Regex.Matches(Src("Views", "Accounting", v), @"SR\[""((?:[^""\\]|\\.)*)""").Select(m => m.Groups[1].Value));
			keys.AddRange(Regex.Matches(Src("Controllers", "AccountingController.PaymentRuns.cs"), @"L\[""((?:[^""\\]|\\.)*)""").Select(m => m.Groups[1].Value));
			keys = keys.Distinct().ToList();
			Assert.True(keys.Count > 130, keys.Count.ToString());
			foreach (var lang in new[] { "ar", "en", "fr" })
			{
				var t = Src("Resources", "SharedResources." + lang + ".resx");
				var have = Regex.Matches(t, @"<data name=""([^""]*)""").Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value)).ToList();
				var set = have.ToHashSet(StringComparer.Ordinal);
				Assert.Empty(keys.Where(k => !set.Contains(k)).Select(k => lang + ": " + k));
				Assert.Empty(have.GroupBy(k => k, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1 && keys.Contains(g.Key, StringComparer.OrdinalIgnoreCase)).Select(g => lang + ": " + string.Join(" / ", g)));
			}
			// Fusha, and no decorative kashida in the Arabic values
			var ar = System.Xml.Linq.XDocument.Parse(Src("Resources", "SharedResources.ar.resx")).Root!.Elements("data")
				.GroupBy(d => (string)d.Attribute("name")!).ToDictionary(g => g.Key, g => (string?)g.First().Element("value") ?? "");
			Assert.Empty(keys.Where(k => ar.TryGetValue(k, out var v) && v.Contains('\u0640')));
		}

		[Fact]
		public void No_local_or_parameter_in_the_new_files_is_named_from_or_to()
		{
			foreach (var f in new[] { new[] { "BL", "PaymentRunService.cs" }, new[] { "Controllers", "AccountingController.PaymentRuns.cs" }, new[] { "BL", "Reporting", "PaymentRunDatasets.cs" } })
				Assert.DoesNotMatch(@"\bvar (from|to)\b|\b(DateTime\??|int\??|string\??|decimal\??) (from|to)\b", Src(f));
		}

		[Fact]
		public void The_run_prints_through_report_studio_and_reads_one_company()
		{
			var def = PaymentRunDatasets.Register();
			Assert.Equal(AccountingReportPermissions.View, def.RequiredPermissionKey);
			Assert.Contains(def.Parameters, p => p.SystemSupplied);
			Assert.Contains(def.Parameters, p => p.Key == "RunId");
			// Report Studio's automatic layout takes at most 9 columns and scales them into 182 mm (A4, 14 mm margins)
			var shown = def.Fields.Where(f => f.VisibleByDefault).ToList();
			Assert.InRange(shown.Count, 1, 9);
			Assert.InRange(shown.Sum(f => f.WidthMm), 150, 182);
			Assert.All(shown.Where(f => f.Type == ReportFieldType.Date), f => Assert.True(f.WidthMm >= 21, f.Key));
			Assert.Equal("1,300.501", 1300.501m.ToString(def.Fields.Single(f => f.Key == "Amount").Format, System.Globalization.CultureInfo.InvariantCulture));
			var src = Src("BL", "Reporting", "PaymentRunDatasets.cs");
			Assert.Contains("if (context.CompanyId <= 0) return builder.Build(totalRowCount: 0);", src);
			Assert.Contains("l.CompanyID == co", src);
			Assert.Contains("[\"Amount\"] = r.Status == PaymentRunStatuses.Cancelled ? 0m : r.Amount", src);
			var reg = Src("BL", "Reporting", "ReportingRegistration.cs");
			Assert.Contains("AddSingleton<IReportDefinitionProvider, PaymentRunReportDefinitionProvider>()", reg);
			Assert.Contains("AddScoped<IReportDataSource, PaymentRunDataSource>()", reg);
			Assert.Contains("PaymentRunDatasets.Register()", reg);
			var run = Src("Views", "Accounting", "PaymentRun.cshtml");
			Assert.Contains("/Reports/Viewer?id=@(CrossBuy.BL.Reporting.PaymentRunDatasets.Code)&run=true&RunId=@run.ID", run);
			Assert.DoesNotContain("window.print", run);
		}

		[Fact]
		public void The_assistant_the_menu_and_the_container_know_the_screens()
		{
			var skill = Src("AiSkills", "pay-suppliers-in-a-run", "SKILL.md").Replace("\r\n", "\n");
			Assert.StartsWith("---\nname: pay-suppliers-in-a-run\n", skill);
			Assert.Contains("Accounting › Payables › Supplier payment runs", skill);
			Assert.Contains("never makes, approves, pays or cancels a run itself", skill);
			// the cheque skill follows item 10 v2: a cheque may be paid before its date, with a reason
			Assert.DoesNotContain("cannot be before the date written on the cheque", Src("AiSkills", "issue-and-track-cheques", "SKILL.md"));
			Assert.DoesNotContain("which cannot be before the date written on it", Src("Views", "Accounting", "IssuedCheques.cshtml"));
			Assert.Contains("A cheque is payable when it is presented, so the bank may pay it before the date written on it; the reason is then recorded with the entry.", Src("Views", "Accounting", "IssuedCheques.cshtml"));
			var menu = Src("Models", "Menu", "MainMenu.cs");
			Assert.Contains("Action = \"PaymentRuns\", Controller = \"Accounting\"", menu);
			Assert.Contains("Action = \"VendorBankAccounts\", Controller = \"Accounting\"", menu);
			Assert.Contains("AddScoped<CrossBuy.BL.IPaymentRunService, CrossBuy.BL.PaymentRunService>", Src("Program.cs"));
			var ctx = Src("Models", "Context", "CrossDbContext.cs");
			Assert.Contains("DbSet<Accounting.PaymentRun> PaymentRuns", ctx);
			Assert.Contains("DbSet<Accounting.PaymentRunLine> PaymentRunLines", ctx);
			Assert.Contains("DbSet<Accounting.VendorBankAccount> VendorBankAccounts", ctx);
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
