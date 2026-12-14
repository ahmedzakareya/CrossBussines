using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using CrossBuy.BL;
using CrossBuy.BL.Reporting;
using CrossBuy.Controllers;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests
{
	// ACCOUNTING PHASE 1 item 10: cheques we write, post-dated cheques on both sides, and the due-date follow-up.
	// No database of any kind is opened here (owner policy). The rules are pure functions; the company's reads are
	// compiled to SQL with the real provider and no connection. The writes go through the existing writers
	// (PayableService, JournalEntryService) and were proved end to end on the local database.
	public class AccountingPhase1ChequeTests
	{
		private static readonly DateTime Today = new(2026, 12, 14);

		private static IssuedChequeForm Good(string kind = IssuedChequePayees.Vendor) => new()
		{
			ChequeNo = "100234", BankAccountId = 3, PayeeKind = kind, VendorId = kind == IssuedChequePayees.Vendor ? 7 : null,
			PayeeName = kind == IssuedChequePayees.Other ? "Landlord" : null, DebitAccountId = kind == IssuedChequePayees.Other ? 55 : null,
			Amount = 1250.500m, IssueDate = Today, DueDate = Today.AddDays(30),
		};

		// ------------------------------------------------------------ the stage follows the calendar

		[Fact]
		public void An_open_cheque_is_waiting_before_its_date_and_due_from_its_date()
		{
			Assert.Equal(ChequeStages.Waiting, IssuedChequeService.Stage(IssuedChequeStatuses.Outstanding, Today.AddDays(1), Today));
			Assert.Equal(ChequeStages.Due, IssuedChequeService.Stage(IssuedChequeStatuses.Outstanding, Today, Today));
			Assert.Equal(ChequeStages.Due, IssuedChequeService.Stage(IssuedChequeStatuses.Outstanding, Today.AddDays(-5), Today));
			// a customer's cheque in hand follows the same rule
			Assert.Equal(ChequeStages.Waiting, IssuedChequeService.Stage(ReceiptCheque.InHand, Today.AddDays(9), Today));
			Assert.Equal(ChequeStages.Due, IssuedChequeService.Stage(ReceiptCheque.InHand, Today, Today));
		}

		[Fact]
		public void A_settled_cheque_is_done_whatever_its_date()
		{
			foreach (var s in new[] { IssuedChequeStatuses.Cleared, IssuedChequeStatuses.Voided, ReceiptCheque.Cleared, ReceiptCheque.Bounced })
			{
				Assert.Equal(ChequeStages.Done, IssuedChequeService.Stage(s, Today.AddDays(10), Today));
				Assert.Equal(ChequeStages.Done, IssuedChequeService.Stage(s, Today.AddDays(-10), Today));
			}
		}

		[Fact]
		public void A_cheque_dated_after_the_day_it_was_written_is_post_dated()
		{
			IssuedChequeRow Row(DateTime due) => new(1, "1", "B", null, "P", true, 1m, Today, due, IssuedChequeStatuses.Outstanding, null, null, null, null, null, null, null);
			Assert.True(Row(Today.AddDays(1)).IsPostDated);
			Assert.False(Row(Today).IsPostDated);
			Assert.Equal(ChequeStages.Waiting, Row(Today.AddDays(1)).Stage(Today));
			Assert.Equal(ChequeStages.Due, Row(Today.AddDays(1)).Stage(Today.AddDays(1)));
		}

		// ------------------------------------------------------------ refusals, each under its field

		[Fact]
		public void A_complete_form_passes_for_a_supplier_and_for_anyone_else()
		{
			Assert.Null(IssuedChequeService.CheckForm(Good()));
			Assert.Null(IssuedChequeService.CheckForm(Good(IssuedChequePayees.Other)));
		}

		[Theory]
		[InlineData("chequeNo")]
		[InlineData("chequeNoLong")]
		[InlineData("bankAccountId")]
		[InlineData("payeeKind")]
		[InlineData("vendorId")]
		[InlineData("payeeName")]
		[InlineData("debitAccountId")]
		[InlineData("amount")]
		[InlineData("amountNegative")]
		[InlineData("issueDate")]
		[InlineData("dueDate")]
		[InlineData("dueBeforeIssue")]
		public void Each_missing_or_wrong_entry_is_refused_under_its_own_field(string what)
		{
			var f = what is "payeeName" or "debitAccountId" ? Good(IssuedChequePayees.Other) : Good();
			string field = what;
			switch (what)
			{
				case "chequeNo": f.ChequeNo = "  "; break;
				case "chequeNoLong": f.ChequeNo = new string('9', 41); field = "chequeNo"; break;
				case "bankAccountId": f.BankAccountId = null; break;
				case "payeeKind": f.PayeeKind = "Friend"; break;
				case "vendorId": f.VendorId = null; break;
				case "payeeName": f.PayeeName = ""; break;
				case "debitAccountId": f.DebitAccountId = 0; break;
				case "amount": f.Amount = 0; break;
				case "amountNegative": f.Amount = -1; field = "amount"; break;
				case "issueDate": f.IssueDate = null; break;
				case "dueDate": f.DueDate = null; break;
				case "dueBeforeIssue": f.DueDate = Today.AddDays(-1); field = "dueDate"; break;
			}
			var r = IssuedChequeService.CheckForm(f);
			Assert.NotNull(r);
			Assert.Equal(field, r!.Field);
		}

		[Fact]
		public void A_supplier_cheque_does_not_need_a_payee_or_an_account_typed()
		{
			var f = Good(); f.PayeeName = null; f.DebitAccountId = null;
			Assert.Null(IssuedChequeService.CheckForm(f));
		}

		[Fact]
		public void A_cheque_paid_before_its_date_is_recorded_with_its_reason_never_refused()
		{
			// a cheque is payable when presented: an early payment is what the bank did, so the register must accept it
			var due = Today.AddDays(10);
			Assert.Equal("date", IssuedChequeService.CheckClear(null, due)!.Field);
			var early = IssuedChequeService.CheckClear(due.AddDays(-1), due)!;
			Assert.Equal("reason", early.Field);
			Assert.Equal(IssuedChequeService.MsgEarlyReason, early.Message);
			Assert.Equal("2026-12-24", early.Args.Single());
			Assert.Null(IssuedChequeService.CheckClear(due.AddDays(-1), due, "presented early by the payee"));
			Assert.Null(IssuedChequeService.CheckClear(due, due));
			Assert.Null(IssuedChequeService.CheckClear(due.AddDays(3), due));
			// the reason reaches the clearing entry, and nothing in the schema refuses the early date
			var svc = Src("BL", "IssuedChequeService.cs");
			Assert.Contains("CheckClear(f.Date, c.DueDate, f.Reason)", svc);
			Assert.Contains("{c.PayeeName}{early}", svc);
			Assert.DoesNotContain("CONSTRAINT CK_IssuedCheques_ClearAfterDue CHECK", Src("deploy", "sql", "accounting_phase1_issued_cheques.sql"));
		}

		[Theory]
		[InlineData(null, false)]
		[InlineData(-1, false)]
		[InlineData(0, true)]
		[InlineData(3, true)]
		[InlineData(60, true)]
		[InlineData(61, false)]
		public void The_reminder_is_zero_to_sixty_days(int? days, bool ok)
		{
			var r = IssuedChequeService.CheckSettings(days);
			Assert.Equal(ok, r == null);
			if (!ok) Assert.Equal("reminderDays", r!.Field);
		}

		// ------------------------------------------------------------ the follow-up

		[Fact]
		public void One_task_per_cheque_and_date_on_each_side_and_the_key_fits_the_log()
		{
			var d = new DateTime(2027, 1, 31);
			Assert.Equal("ChequeDue:I:123456789:2027-01-31", ChequeDueFollowUp.Key("Issued", 123456789, d));
			Assert.Equal("ChequeDue:R:123456789:2027-01-31", ChequeDueFollowUp.Key("Received", 123456789, d));
			Assert.NotEqual(ChequeDueFollowUp.Key("Issued", 5, d), ChequeDueFollowUp.Key("Received", 5, d));
			Assert.NotEqual(ChequeDueFollowUp.Key("Issued", 5, d), ChequeDueFollowUp.Key("Issued", 5, d.AddDays(1)));
			Assert.True(ChequeDueFollowUp.Key("Received", int.MaxValue, d).Length <= 80);   // TaskAutoLogs.RuleKey is nvarchar(80)
		}

		[Fact]
		public void The_follow_up_runs_every_day_beside_the_letter_expiry_in_its_own_try()
		{
			var w = Src("BL", "Documents", "DocumentExpiryHostedService.cs");
			var at = w.IndexOf("ActivatorUtilities.CreateInstance<CrossBuy.BL.ChequeDueFollowUp>(scope.ServiceProvider)", StringComparison.Ordinal);
			Assert.True(at > 0);
			Assert.True(w.IndexOf("BankInstrumentExpiryFollowUp", StringComparison.Ordinal) < at);
			var block = w[w.LastIndexOf("try", at, StringComparison.Ordinal)..];
			Assert.Contains("catch (Exception ex) when (ex is not OperationCanceledException)", block[..block.IndexOf("},", StringComparison.Ordinal)]);
			var f = Src("BL", "ChequeDueFollowUp.cs");
			Assert.Contains("c.Status == IssuedChequeStatuses.Outstanding", f);
			Assert.Contains("c.Status == ReceiptCheque.InHand", f);
			Assert.Contains("if (rule is { IsActive: false }) return new(0, 0, 0);", f);   // the Tasks rule can switch it off
		}

		// ------------------------------------------------------------ reads, one company

		private static CrossBuy.Models.Context.CrossDbContext NoDb() => new(new DbContextOptionsBuilder<CrossBuy.Models.Context.CrossDbContext>()
			.UseSqlServer("Server=none.invalid;Database=none;Integrated Security=true").Options);

		private static string RegisterSql(string? q, string? stage)
		{
			using var db = NoDb();
			var svc = new IssuedChequeService(db, null!, null!, null!, null!);
			var m = typeof(IssuedChequeService).GetMethod("RowsQuery", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
			// paging is applied after the projection, as ListAsync does; everything else must already be inside
			var rows = (IQueryable<IssuedChequeRow>)m.Invoke(svc, new object?[] { 42, q, stage, Today })!;
			return rows.Skip(20).Take(20).ToQueryString();
		}

		[Fact]
		public void The_register_is_read_for_one_company_and_its_search_stage_and_order_reach_the_database()
		{
			// a filter or order composed over the constructor-built row cannot be translated: this throws if one creeps back
			var all = RegisterSql(null, null);
			Assert.Matches(@"\[CompanyID\] = @\w+", all);
			Assert.Contains("[BankAccounts]", all);
			Assert.Matches(@"LEFT JOIN (\(\s*SELECT[\s\S]*?FROM )?\[JournalEntries\]", all);   // EF wraps the company-filtered table in a subquery
			Assert.Contains("ORDER BY", all);
			Assert.Contains("OFFSET", all);
			var due = RegisterSql("1002 rent", ChequeStages.Due);
			Assert.Contains("N'Outstanding'", due);
			Assert.Matches(@"\[DueDate\] <= @\w+", due);
			Assert.Contains("LIKE", due);
			Assert.Matches(@"\[DueDate\] > @\w+", RegisterSql(null, ChequeStages.Waiting));
			Assert.Contains("N'Voided'", RegisterSql(null, IssuedChequeStatuses.Voided));
		}

		[Fact]
		public void A_value_inside_a_refusal_keeps_its_own_direction_in_an_Arabic_sentence()
		{
			// «(2026-12-24)» rendered «(24-12-2026)» under the reason field: each argument is wrapped in an isolate
			var c = Src("Controllers", "AccountingController.IssuedCheques.cs");
			Assert.Contains("\"\\u2066\" + (a is decimal d ? d.ToString(fmt.N) : Convert.ToString(a, System.Globalization.CultureInfo.InvariantCulture)) + \"\\u2069\"", c);
		}

		[Fact]
		public void The_model_matches_the_slice_column_by_column()
		{
			var slice = Src("deploy", "sql", "accounting_phase1_issued_cheques.sql");
			foreach (var t in new[] { typeof(IssuedCheque), typeof(ChequeSetting) })
				foreach (var p in t.GetProperties().Where(p => p.PropertyType.IsValueType || p.PropertyType == typeof(string)))
					Assert.Contains("[" + p.Name + "]", slice);
			foreach (var s in new[] { IssuedChequeStatuses.Outstanding, IssuedChequeStatuses.Cleared, IssuedChequeStatuses.Voided }) Assert.Contains("N'" + s + "'", slice);
			Assert.Contains("SET LOCK_TIMEOUT 60000;", slice);
			Assert.Contains("THROW 51763", slice);
			Assert.Contains("WHERE [Status] <> N'Voided'", slice);           // a voided cheque frees its number
			// a cheque is payable when presented: v1's early-clearing refusal is never created, is dropped where v1 left it,
			// and its absence is asserted by the read-back (an additive CREATE cannot remove what an earlier version added)
			Assert.DoesNotContain("CONSTRAINT CK_IssuedCheques_ClearAfterDue CHECK", slice);
			Assert.Contains("ALTER TABLE dbo.IssuedCheques DROP CONSTRAINT CK_IssuedCheques_ClearAfterDue;", slice);
			Assert.Contains("N'CK_IssuedCheques_ClearAfterDue(must be absent)'", slice);
			// nothing else is ever dropped: that one constraint is the only DROP in the slice (no table, column or index)
			Assert.Equal(1, Regex.Matches(slice, @"\bDROP\s").Count);
			using var db = NoDb();
			Assert.Equal("IssuedCheques", db.Model.FindEntityType(typeof(IssuedCheque))!.GetTableName());
			Assert.Equal("ChequeSettings", db.Model.FindEntityType(typeof(ChequeSetting))!.GetTableName());
			Assert.Equal("date", db.Model.FindEntityType(typeof(IssuedCheque))!.FindProperty(nameof(IssuedCheque.DueDate))!.GetColumnType());
		}

		[Fact]
		public void A_clear_or_a_void_moves_the_cheque_in_one_statement_that_rechecks_it_is_outstanding()
		{
			var s = Src("BL", "IssuedChequeService.cs");
			foreach (var method in new[] { "ClearAsync", "VoidAsync" })
			{
				var body = s[s.IndexOf("public async Task<IssuedChequeRefusal?> " + method + "(", StringComparison.Ordinal)..];
				body = body[..body.IndexOf("\n\t\t}", StringComparison.Ordinal)];
				Assert.Contains("x.Status == IssuedChequeStatuses.Outstanding)", body);
				Assert.Contains("if (moved != 1) { await tx.RollbackAsync(); return new(null, MsgAlreadyChanged); }", body);
				// the entry is posted (or reversed) BEFORE the status moves, so the status and its proof land together
				Assert.True(body.IndexOf("_journals.", StringComparison.Ordinal) < body.IndexOf("ExecuteUpdateAsync", StringComparison.Ordinal), method);
			}
			var v = s[s.IndexOf("public async Task<IssuedChequeRefusal?> VoidAsync(", StringComparison.Ordinal)..];
			Assert.Contains("AccountingApproval.DecideForEntryAsync(_db, companyId, c.IssueEntryId.Value, AccountingApproval.JournalAct.Reverse, actorId, ct)", v);
			Assert.Contains("ForeignAmount = -net", v);   // the supplier's invoices are open again
		}

		[Fact]
		public void Writing_a_cheque_never_names_an_account_code_and_respects_the_threshold()
		{
			var s = Src("BL", "IssuedChequeService.cs");
			Assert.DoesNotMatch(@"Code == ""\d+""", s);
			Assert.Contains("is not (true, \"LIAB\")) return (new(null, MsgNoSetting), null);", s);
			Assert.Contains("AccountingApproval.NeedsChief(", s);
			Assert.Contains("_ap.CreatePaymentAsync(companyId, f.VendorId!.Value, issueDate, amount, PaymentMethod, payableId,", s);
			Assert.Contains("Number: 2601 or 2627", s);
		}

		// ------------------------------------------------------------ screens

		public static IEnumerable<object[]> Actions() => typeof(AccountingController).GetMethods()
			.Where(m => m.DeclaringType == typeof(AccountingController) && new[] { "IssuedCheques", "ChequesDue", "IssueCheque", "ClearIssuedCheque", "VoidIssuedCheque", "ChequeSettingsSave", "RunChequeFollowUp" }.Contains(m.Name))
			.Select(m => new object[] { m.Name });

		[Theory]
		[MemberData(nameof(Actions))]
		public void Each_action_is_gated_with_the_right_permission(string action)
		{
			var m = typeof(AccountingController).GetMethods().Single(x => x.Name == action);
			var attr = m.CustomAttributes.Single(x => x.AttributeType.Name == "AccPermAttribute");
			var expected = action switch { "IssuedCheques" or "ChequesDue" => "read", "ChequeSettingsSave" => "manage", _ => "pay" };
			Assert.Equal(expected, attr.ConstructorArguments[0].Value);
		}

		[Fact]
		public void There_are_seven_actions()
		{
			Assert.Equal(7, Actions().Count());
		}

		[Fact]
		public void Every_save_asks_first_and_never_through_the_browser()
		{
			var page = Src("Views", "Accounting", "IssuedCheques.cshtml");
			foreach (var a in new[] { "IssueCheque", "ClearIssuedCheque", "VoidIssuedCheque", "ChequeSettingsSave" })
				Assert.Matches(@"<form asp-action=""" + a + @""" method=""post"" novalidate data-cb-confirm data-cb-action=""generic"" data-cb-text=""@SR\[""[^""]+""\]""", page);
			var due = Src("Views", "Accounting", "ChequesDue.cshtml");
			Assert.Matches(@"<form asp-action=""RunChequeFollowUp"" method=""post"" data-cb-confirm", due);
			foreach (var s in new[] { page, due })
			{
				Assert.DoesNotContain("confirm(", s);
				Assert.DoesNotContain("alert(", s);
				Assert.DoesNotContain("innerHTML", s);
			}
		}

		[Fact]
		public void A_refusal_is_shown_under_its_field_and_both_lists_search_and_page()
		{
			var page = Src("Views", "Accounting", "IssuedCheques.cshtml");
			foreach (var f in new[] { "chequeNo", "bankAccountId", "payeeKind", "vendorId", "payeeName", "debitAccountId", "amount", "issueDate", "dueDate" })
				Assert.Contains("ErrFor(\"issue\", \"" + f + "\")", page);
			Assert.Contains("ErrFor(\"settings\", \"issuedPayableAccountId\")", page);
			Assert.Contains("ErrFor(\"settings\", \"reminderDays\")", page);
			Assert.Contains("class=\"invalid-feedback d-block\"", page);
			Assert.Contains("id=\"icNoSetting\"", page);
			var due = Src("Views", "Accounting", "ChequesDue.cshtml");
			foreach (var s in new[] { page, due })
			{
				Assert.Contains("name=\"q\"", s);
				Assert.Contains("class=\"pagination\"", s);
			}
			Assert.Contains("name=\"stage\"", page);
			Assert.Contains("name=\"days\"", due);
			Assert.Contains("name=\"side\"", due);
		}

		[Fact]
		public void Buttons_that_write_show_only_to_who_may_press_them()
		{
			var page = Src("Views", "Accounting", "IssuedCheques.cshtml");
			Assert.Contains("@if (canPay) { <button type=\"button\" class=\"btn btn-sm btn-primary\" data-bs-toggle=\"modal\" data-bs-target=\"#mIssue\"", page);
			Assert.Contains("@if (canManage) { <button type=\"button\" class=\"btn btn-sm btn-light-primary\" data-bs-toggle=\"modal\" data-bs-target=\"#mChequeSettings\"", page);
			Assert.Contains("@if (canPay && r.Status == IssuedChequeStatuses.Outstanding)", page);
			var c = Src("Controllers", "AccountingController.IssuedCheques.cs");
			Assert.Contains("ViewBag.CanPay = await _access.CanAsync(\"pay\");", c);
			Assert.Contains("ViewBag.CanManage = await _access.CanAsync(\"manage\");", c);
		}

		[Fact]
		public void Every_string_has_its_three_translations()
		{
			var keys = typeof(IssuedChequeService).GetFields().Where(f => f.IsLiteral && f.Name.StartsWith("Msg", StringComparison.Ordinal) && f.Name != nameof(IssuedChequeService.MsgVoidReasonEntry))
				.Select(f => (string)f.GetRawConstantValue()!).ToList();
			foreach (var v in new[] { "IssuedCheques.cshtml", "ChequesDue.cshtml" })
				keys.AddRange(Regex.Matches(Src("Views", "Accounting", v), @"S[RL]\[""((?:[^""\\]|\\.)*)""").Select(m => m.Groups[1].Value));
			keys.AddRange(Regex.Matches(Src("Controllers", "AccountingController.IssuedCheques.cs"), @"L\[""((?:[^""\\]|\\.)*)""").Select(m => m.Groups[1].Value));
			keys = keys.Distinct().ToList();
			Assert.True(keys.Count > 90, keys.Count.ToString());
			foreach (var lang in new[] { "ar", "en", "fr" })
			{
				var t = Src("Resources", "SharedResources." + lang + ".resx");
				var have = Regex.Matches(t, @"<data name=""([^""]*)""").Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value)).ToHashSet(StringComparer.Ordinal);
				Assert.Empty(keys.Where(k => !have.Contains(k)).Select(k => lang + ": " + k));
				Assert.Empty(have.GroupBy(k => k, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1 && keys.Contains(g.Key, StringComparer.OrdinalIgnoreCase)).Select(g => lang + ": " + string.Join(" / ", g)));
			}
		}

		[Fact]
		public void No_local_or_parameter_in_the_new_files_is_named_from_or_to()
		{
			foreach (var f in new[] { new[] { "BL", "IssuedChequeService.cs" }, new[] { "BL", "ChequeDueFollowUp.cs" }, new[] { "Controllers", "AccountingController.IssuedCheques.cs" }, new[] { "BL", "Reporting", "IssuedChequeDatasets.cs" } })
				Assert.DoesNotMatch(@"\bvar (from|to)\b|\b(DateTime\??|int\??|string\??|decimal\??) (from|to)\b", Src(f));
		}

		[Fact]
		public void The_cheque_prints_through_report_studio_and_reads_one_company()
		{
			var def = IssuedChequeDatasets.Register();
			Assert.Equal(AccountingReportPermissions.View, def.RequiredPermissionKey);
			Assert.Contains(def.Parameters, p => p.SystemSupplied);
			Assert.Contains(def.Parameters, p => p.Key == "ChequeId");
			foreach (var k in new[] { "Payee", "Amount", "AmountText", "AmountWords", "DueDate", "ChequeNo" }) Assert.Contains(def.Fields, f => f.Key == k);
			// one fixed format can't follow the currency, so it must never drop a digit: 1,300.5 and 1,300.501 both print whole
			var money = def.Fields.Single(f => f.Key == "Amount");
			Assert.Equal("1,300.50", 1300.5m.ToString(money.Format, System.Globalization.CultureInfo.InvariantCulture));
			Assert.Equal("1,300.501", 1300.501m.ToString(money.Format, System.Globalization.CultureInfo.InvariantCulture));
			// A4 portrait leaves about 186 mm. Wider, and the renderer shrinks every column until dates, statuses and entry
			// numbers print cut off ("2027-04...", "Revers..."), which is what the first printed report showed.
			// Report Studio's automatic layout takes at most 9 columns and scales them into 182 mm (A4, 14 mm margins):
			// wider than that and every column shrinks, so a date or a status loses its end to an ellipsis
			var shown = IssuedChequeDatasets.Register().Fields.Where(f => f.VisibleByDefault).ToList();
			Assert.InRange(shown.Count, 1, 9);
			Assert.InRange(shown.Sum(f => f.WidthMm), 150, 182);
			Assert.All(shown.Where(f => f.Type == ReportFieldType.Date), f => Assert.True(f.WidthMm >= 21, f.Key));
			var src = Src("BL", "Reporting", "IssuedChequeDatasets.cs");
			Assert.Contains("if (context.CompanyId <= 0) return builder.Build(totalRowCount: 0);", src);
			Assert.Contains("c.CompanyID == co", src);
			Assert.Contains("ReportAmountWords.Of(r.Amount, currency, arabic)", src);
			var reg = Src("BL", "Reporting", "ReportingRegistration.cs");
			Assert.Contains("AddSingleton<IReportDefinitionProvider, IssuedChequeReportDefinitionProvider>()", reg);
			Assert.Contains("AddScoped<IReportDataSource, IssuedChequeDataSource>()", reg);
			Assert.Contains("IssuedChequeDatasets.Register()", reg);
			var page = Src("Views", "Accounting", "IssuedCheques.cshtml");
			Assert.Contains("/Reports/Viewer?id=@(CrossBuy.BL.Reporting.IssuedChequeDatasets.Code)&run=true&ChequeId=@r.Id", page);
			Assert.Contains("/Reports/Viewer?id=@(CrossBuy.BL.Reporting.IssuedChequeDatasets.Code)&run=true\"", page);
			Assert.DoesNotContain("window.print", page);
		}

		[Fact]
		public void The_assistant_the_menu_and_the_container_know_the_screens()
		{
			var skill = Src("AiSkills", "issue-and-track-cheques", "SKILL.md");
			Assert.StartsWith("---\nname: issue-and-track-cheques\n", skill.Replace("\r\n", "\n"));
			Assert.Contains("Accounting › Banks & cash › Cheques issued", skill);
			Assert.Contains("never writes, clears or voids a cheque itself", skill);
			var menu = Src("Models", "Menu", "MainMenu.cs");
			Assert.Contains("Action = \"IssuedCheques\", Controller = \"Accounting\"", menu);
			Assert.Contains("Action = \"ChequesDue\", Controller = \"Accounting\"", menu);
			Assert.Contains("AddScoped<CrossBuy.BL.IIssuedChequeService, CrossBuy.BL.IssuedChequeService>", Src("Program.cs"));
			var ctx = Src("Models", "Context", "CrossDbContext.cs");
			Assert.Contains("DbSet<Accounting.IssuedCheque> IssuedCheques", ctx);
			Assert.Contains("DbSet<Accounting.ChequeSetting> ChequeSettings", ctx);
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
