using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using CrossBuy.BL;
using CrossBuy.Controllers;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests
{
	// ACCOUNTING PHASE 1 item 9: bank statement import and matching.
	// No database of any kind is opened here (owner policy). Reading files, checking rows and the matching rules are
	// pure functions; the company's reads are compiled to SQL with the real provider and no connection. The writes go
	// through the existing writers and were proved end to end on the local database.
	public class AccountingPhase1BankStatementTests
	{
		private static readonly DateTime D1 = new(2026, 12, 1);
		private static LedgerMatchLine L(int id, int day, decimal amount, string? text = null) => new(id, id, "JV-" + id, D1.AddDays(day - 1), amount, text, null);
		private static MatchStatementLine S(int id, int day, decimal amount, string? reference = null) => new(id, D1.AddDays(day - 1), amount, reference);

		// ------------------------------------------------------------ reading files

		[Theory]
		[InlineData(',')]
		[InlineData(';')]
		[InlineData('\t')]
		public void A_csv_is_read_by_its_own_delimiter_with_the_header_skipped(char d)
		{
			var text = $"Date{d}Description{d}Reference{d}Withdrawal{d}Deposit\r\n2026-12-02{d}\"Fee, monthly \"\"A\"\"\"{d}R1{d}2.500{d}\r\n\r\n2026-12-03{d}Transfer{d}{d}{d}١٥٠٫٥\r\n";
			var rows = BankStatementService.ParseCsv(text)!;
			Assert.Equal(2, rows.Count);
			Assert.Equal(new string?[] { "2026-12-02", "Fee, monthly \"A\"", "R1", "2.500", null }, rows[0].Cells);
			Assert.Equal("١٥٠٫٥", rows[1].Cells[4]);
			Assert.Equal(150.5m, LedgerImportService.ParseAmount(rows[1].Cells[4]).Value);
		}

		[Fact]
		public void A_text_without_a_delimiter_is_not_a_csv()
			=> Assert.Null(BankStatementService.ParseCsv("just some words\nmore words"));

		private const string Mt940 =
			"{1:F01NBOKKWKWAXXX0000000000}{2:O9401200261215NBOKKWKWAXXX00000000002612151200N}{4:\r\n" +
			":20:STMT2612\r\n" +
			":25:NBOK/0123456789\r\n" +
			":28C:00012/001\r\n" +
			":60F:C261130KWD1000,000\r\n" +
			":61:2612011201D2,500NCHGNONREF//BK778\r\n" +
			":86:?20SERVICE CHARGE?21DEC 2026\r\n" +
			":61:261202C150,5NTRFCHQ 00123\r\n" +
			":86:DEPOSIT OF\r\nCHEQUE 123\r\n" +
			":61:261203RC40,NTRF8812\r\n" +
			":62F:C261203KWD1108,000\r\n" +
			"-}";

		[Fact]
		public void An_mt940_statement_gives_its_lines_signs_references_and_balances()
		{
			var f = BankStatementService.ParseMt940(Mt940)!;
			Assert.Equal(BankStatementFormats.Mt940, f.Format);
			Assert.Equal(1000m, f.Opening);
			Assert.Equal(1108m, f.Closing);
			Assert.Equal("NBOK/0123456789", f.Account);
			Assert.Equal(3, f.Rows.Count);
			// D = money out; NONREF falls back to the bank's reference; ?20/?21 marks become spaces
			Assert.Equal(new string?[] { "2026-12-01", "SERVICE CHARGE DEC 2026", "BK778", "2.5", null }, f.Rows[0].Cells);
			// C = money in; the customer's reference; a multi-line :86: is one description
			Assert.Equal(new string?[] { "2026-12-02", "DEPOSIT OF CHEQUE 123", "CHQ 00123", null, "150.5" }, f.Rows[1].Cells);
			// RC (a reversed credit) takes money out
			Assert.Equal("40", f.Rows[2].Cells[3]);
			Assert.Null(f.Rows[2].Cells[4]);
		}

		[Fact]
		public void The_mt940_lines_add_up_to_its_own_balances()
		{
			var f = BankStatementService.ParseMt940(Mt940)!;
			var rows = BankStatementService.CheckRows(f.Rows, 3);
			Assert.All(rows, r => Assert.True(r.Ok));
			// 1000 − 2.5 + 150.5 − 40 = 1108
			Assert.Equal(f.Closing, f.Opening + rows.Sum(BankStatementService.Signed));
		}

		[Fact]
		public void A_file_is_read_by_its_extension_and_a_txt_by_its_content()
		{
			Assert.Equal(BankStatementFormats.Mt940, BankStatementService.ReadFile(Encoding.UTF8.GetBytes(Mt940), "dec.sta")!.Format);
			Assert.Equal(BankStatementFormats.Mt940, BankStatementService.ReadFile(Encoding.UTF8.GetBytes(Mt940), "dec.txt")!.Format);
			Assert.Equal(BankStatementFormats.Csv, BankStatementService.ReadFile(Encoding.UTF8.GetBytes("a,b,c,d,e\n2026-12-01,x,,1,"), "dec.txt")!.Format);
			Assert.Null(BankStatementService.ReadFile(Encoding.UTF8.GetBytes("a,b"), "dec.pdf"));
			Assert.Null(BankStatementService.ReadFile(new byte[] { 1, 2, 3 }, "dec.xlsx"));
		}

		[Fact]
		public void A_csv_saved_on_an_Arabic_machine_is_read_in_its_code_page()
		{
			Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
			var bytes = Encoding.GetEncoding(1256).GetBytes("التاريخ,الوصف,المرجع,سحب,إيداع\n2026-12-01,عمولة,,1,");
			var f = BankStatementService.ReadFile(bytes, "dec.csv")!;
			Assert.Equal("عمولة", f.Rows[0].Cells[1]);
		}

		[Fact]
		public void The_template_has_the_columns_the_reader_reads_and_reads_back_empty()
		{
			var svc = new BankStatementService(null!, null!, null!, null!, null!);
			var bytes = svc.Template(k => "T:" + k, rtl: true);
			using var wb = new XLWorkbook(new MemoryStream(bytes));
			var ws = wb.Worksheets.First();
			Assert.True(ws.RightToLeft);
			for (int c = 0; c < BankStatementColumns.All.Count; c++) Assert.Equal("T:" + BankStatementColumns.All[c], ws.Cell(1, c + 1).GetString());
			Assert.Equal(2, wb.Worksheets.Count);
			Assert.Empty(BankStatementService.ReadFile(bytes, "t.xlsx")!.Rows);

			// a filled workbook: a number cell is read by value, a date cell as yyyy-mm-dd
			ws.Cell(2, 1).Value = new DateTime(2026, 12, 5); ws.Cell(2, 2).Value = "Fee"; ws.Cell(2, 4).Value = 1.25;
			using var ms = new MemoryStream(); wb.SaveAs(ms);
			var row = BankStatementService.ReadFile(ms.ToArray(), "t.xlsx")!.Rows.Single();
			Assert.Equal(new string?[] { "2026-12-05", "Fee", null, "1.25", null }, row.Cells);
		}

		// ------------------------------------------------------------ checking rows

		private static LedgerImportRow Check(params string?[] cells) => BankStatementService.CheckRows(new[] { new LedgerImportCells(2, cells) }, 3)[0];

		[Fact]
		public void Each_row_is_checked_with_its_own_reasons()
		{
			Assert.Contains(Check(null, "x", null, "1", null).Issues, i => i.Message == LedgerImportService.MsgDateMissing);
			Assert.Contains(Check("31/13/2026", "x", null, "1", null).Issues, i => i.Message == LedgerImportService.MsgBadDate);
			Assert.Contains(Check("2026-12-01", "x", null, "1", "2").Issues, i => i.Message == BankStatementService.MsgBothSides);
			Assert.Contains(Check("2026-12-01", "x", null, null, "0").Issues, i => i.Message == BankStatementService.MsgNoAmount);
			Assert.Contains(Check("2026-12-01", "x", null, "-5", null).Issues, i => i.Message == LedgerImportService.MsgNegative);
			Assert.Contains(Check("2026-12-01", "x", null, "1.2345", null).Issues, i => i.Message == LedgerImportService.MsgTooManyDecimals);
			Assert.Contains(Check("2026-12-01", "x", new string('R', 101), "1", null).Issues, i => i.Message == LedgerImportService.MsgTooLong);
			var ok = Check("2026-12-01", "Fee", "R1", "1,250.500", null);
			Assert.True(ok.Ok);
			Assert.Equal(-1250.5m, BankStatementService.Signed(ok));   // a withdrawal is money out
			Assert.Equal(7m, BankStatementService.Signed(Check("2026-12-01", "x", null, null, "٧")));
		}

		[Fact]
		public void The_statement_is_recognised_by_its_lines_not_its_bytes()
		{
			var a = BankStatementService.CheckRows(new[] { new LedgerImportCells(2, new string?[] { "2026-12-01", "Fee", "R1", "2.5", null }) }, 3);
			var b = BankStatementService.CheckRows(new[] { new LedgerImportCells(9, new string?[] { "01/12/2026", "Fee", "r-1", "2.500", "" }) }, 3);
			var c = BankStatementService.CheckRows(new[] { new LedgerImportCells(2, new string?[] { "2026-12-01", "Fee", "R1", "2.6", null }) }, 3);
			Assert.Equal(BankStatementService.Hash(a), BankStatementService.Hash(b));   // the same line, written differently
			Assert.NotEqual(BankStatementService.Hash(a), BankStatementService.Hash(c));
			Assert.Equal(64, BankStatementService.Hash(a).Length);
			Assert.Equal(BankStatementService.DuplicateKey(D1, -2.5m, "CHQ ١٢٣"), BankStatementService.DuplicateKey(D1, -2.500m, "chq-123"));
		}

		[Theory]
		[InlineData("NBOK/0123456789", "0123456789", null, true)]
		[InlineData("KW81CBKU0000000000001234560101", null, "KW81 CBKU 0000 0000 0000 1234 5601 01", true)]
		[InlineData("NBOK/9999999999", "0123456789", null, false)]
		[InlineData("NBOK/9999999999", null, null, true)]      // the bank card has nothing to compare
		[InlineData(null, "0123456789", null, true)]            // the file names no account
		public void An_mt940_must_be_for_the_chosen_bank(string? stmt, string? number, string? iban, bool ok)
			=> Assert.Equal(ok, BankStatementService.AccountMatches(stmt, number, iban));

		// ------------------------------------------------------------ matching rules

		[Fact]
		public void One_ledger_line_of_the_same_amount_within_the_window_is_matched()
		{
			var m = BankStatementService.AutoMatch(new[] { S(1, 5, -20m) }, new[] { L(10, 3, -20m) }, 3);
			Assert.Equal(10, m[1]);
			Assert.Empty(BankStatementService.AutoMatch(new[] { S(1, 5, -20m) }, new[] { L(10, 1, -20m) }, 3));   // four days away
			Assert.Empty(BankStatementService.AutoMatch(new[] { S(1, 5, -20m) }, new[] { L(10, 5, -20.001m) }, 3));
		}

		[Fact]
		public void A_deposit_never_matches_money_that_left()
			=> Assert.Empty(BankStatementService.AutoMatch(new[] { S(1, 5, 20m) }, new[] { L(10, 5, -20m) }, 3));

		[Fact]
		public void The_reference_settles_a_choice_between_lines_of_the_same_amount()
		{
			var ledger = new[] { L(10, 4, -500m, "Supplier A cheque 00117"), L(11, 5, -500m, "Supplier B cheque 00123") };
			Assert.Equal(11, BankStatementService.AutoMatch(new[] { S(1, 5, -500m, "CHQ-00123") }, ledger, 3)[1]);
			Assert.Empty(BankStatementService.AutoMatch(new[] { S(1, 5, -500m) }, ledger, 3));   // no reference: a person decides
		}

		[Fact]
		public void Twin_lines_on_both_sides_are_paired_in_date_order()
		{
			var m = BankStatementService.AutoMatch(new[] { S(1, 2, -10m), S(2, 4, -10m) }, new[] { L(20, 4, -10m), L(10, 2, -10m) }, 3);
			Assert.Equal(10, m[1]);
			Assert.Equal(20, m[2]);
		}

		[Fact]
		public void A_line_with_one_option_takes_it_and_frees_the_other_for_its_neighbour()
		{
			// line 1 can only be ledger 10; line 2 could be 10 or 11: the only complete answer is 1→10, 2→11
			var m = BankStatementService.AutoMatch(new[] { S(1, 1, -10m), S(2, 3, -10m) }, new[] { L(10, 1, -10m), L(11, 6, -10m) }, 3);
			Assert.Equal(10, m[1]);
			Assert.Equal(11, m[2]);
		}

		[Fact]
		public void A_pairing_that_would_starve_another_line_is_not_made()
		{
			// lines 1 and 2 could take ledger 10 or 11; line 3 can only take 10. Pairing 1→10, 2→11 would leave line 3
			// with nothing, so line 3 takes 10 and lines 1 and 2, both left with only 11, wait for a person.
			var m = BankStatementService.AutoMatch(new[] { S(1, 5, -10m), S(2, 6, -10m), S(3, 2, -10m) }, new[] { L(10, 5, -10m), L(11, 6, -10m) }, 3);
			Assert.Equal(10, m[3]);
			Assert.False(m.ContainsKey(1));
			Assert.False(m.ContainsKey(2));
		}

		[Fact]
		public void Two_lines_wanting_one_ledger_line_are_both_left_for_a_person()
			=> Assert.Empty(BankStatementService.AutoMatch(new[] { S(1, 4, -10m), S(2, 6, -10m) }, new[] { L(10, 5, -10m) }, 3));

		[Theory]
		[InlineData("SERVICE CHARGE 12/2026 REF 5543", "Service charge 01/2027 ref 9", true)]
		[InlineData("عمولة خدمة ١٢/٢٠٢٦", "عمولة خدمة 01/2027", true)]
		[InlineData("SERVICE CHARGE", "INTEREST CREDIT", false)]
		public void A_recurring_line_is_recognised_by_its_words(string a, string b, bool same)
			=> Assert.Equal(same, BankStatementService.SuggestKey(a) == BankStatementService.SuggestKey(b));

		[Fact]
		public void Too_few_letters_suggest_nothing() => Assert.Null(BankStatementService.SuggestKey("12/2026 #55"));

		// ------------------------------------------------------------ company reads

		private static CrossBuy.Models.Context.CrossDbContext NoDb() => new(new DbContextOptionsBuilder<CrossBuy.Models.Context.CrossDbContext>()
			.UseSqlServer("Server=none.invalid;Database=none;Integrated Security=true").Options);

		private static string Sql(string method, params object?[] args)
		{
			using var db = NoDb();
			var svc = new BankStatementService(db, null!, null!, null!, null!);
			var m = typeof(BankStatementService).GetMethod(method, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
			return ((IQueryable)m.Invoke(svc, args)!).ToQueryString();
		}

		[Theory]
		[InlineData("BanksQuery", "[BankAccounts]")]
		[InlineData("StatementsQuery", "[BankStatements]")]
		[InlineData("LinesQuery", "[BankStatementLines]")]
		public void Every_simple_read_filters_the_company_by_itself(string method, string table)
		{
			var sql = Sql(method, 42);
			Assert.Contains(table, sql);
			Assert.Matches(@"\[CompanyID\] = @\w+", sql);
			Assert.Contains("42", sql);
		}

		[Fact]
		public void The_ledger_offered_for_matching_is_posted_free_and_never_a_reversed_pair()
		{
			var sql = Sql("AvailableLedgerQuery", 42, 7, 1101, D1, D1.AddDays(30), null);
			Assert.Contains("[Status] = N'Posted'", sql);
			Assert.Contains("[ReversedByEntryId]", sql);          // a reversed entry's reversal is left out
			Assert.Contains("[BankStatementLines]", sql);         // a line another statement holds is left out
			Assert.Contains("[BankReconciliationLines]", sql);    // a line an earlier reconciliation cleared is left out
			Assert.True(Regex.Matches(sql, @"\[CompanyID\] = @\w+").Count >= 3);
			// one line by id, and no date bound, both translate to the end
			Assert.Contains("[ID] = @", Sql("AvailableLedgerQuery", 42, 7, 1101, null, null, 99));
		}

		[Fact]
		public void The_duplicate_and_suggestion_reads_name_the_company_and_the_bank()
		{
			var stored = Sql("StoredLinesQuery", 42, 7, D1, D1.AddDays(30));
			Assert.Contains("[BankAccountId] = @", stored);
			Assert.True(Regex.Matches(stored, @"\[CompanyID\] = @\w+").Count >= 2);
			var hist = Sql("JournalHistoryQuery", 42, 7);
			Assert.Contains("N'Journal'", hist);
			Assert.Contains("[BankAccountId] = @", hist);
			Assert.True(Regex.Matches(hist, @"\[CompanyID\] = @\w+").Count >= 2);
		}

		[Fact]
		public void The_model_matches_the_slice_column_by_column()
		{
			var slice = Src("deploy", "sql", "accounting_phase1_bank_statements.sql");
			foreach (var t in new[] { typeof(BankStatement), typeof(BankStatementLine) })
				foreach (var p in t.GetProperties().Where(p => p.PropertyType.IsValueType || p.PropertyType == typeof(string)))
					Assert.Contains("[" + p.Name + "]", slice);
			Assert.Contains("CREATE UNIQUE INDEX UX_BankStatementLines_Ledger ON dbo.BankStatementLines ([JournalEntryLineId]) WHERE [JournalEntryLineId] IS NOT NULL", slice);
			Assert.Contains("CREATE UNIQUE INDEX UX_BankStatements_File ON dbo.BankStatements ([CompanyID], [BankAccountId], [FileHash])", slice);
			using var db = NoDb();
			Assert.Equal("BankStatementLines", db.Model.FindEntityType(typeof(BankStatementLine))!.GetTableName());
			Assert.Equal("char(64)", db.Model.FindEntityType(typeof(BankStatement))!.FindProperty(nameof(BankStatement.FileHash))!.GetColumnType());
		}

		// ------------------------------------------------------------ screens

		public static IEnumerable<object[]> Actions() => typeof(AccountingController).GetMethods()
			.Where(m => m.Name.StartsWith("BankStatement", StringComparison.Ordinal) && m.ReturnType.Name.StartsWith("Task", StringComparison.Ordinal)).Select(m => new object[] { m.Name });

		[Theory]
		[MemberData(nameof(Actions))]
		public void Each_action_is_gated(string action)
		{
			var m = typeof(AccountingController).GetMethods().Single(x => x.Name == action);
			Assert.Contains(m.CustomAttributes, x => x.AttributeType.Name == "AccPermAttribute");
		}

		[Fact]
		public void Each_change_needs_the_permission_of_the_screen_it_replaces()
		{
			var c = Src("Controllers", "AccountingController.BankStatements.cs");
			var need = new Dictionary<string, string>
			{
				["BankStatementUpload"] = "manage", ["BankStatementApply"] = "manage", ["BankStatementAutoMatch"] = "manage", ["BankStatementMatch"] = "manage",
				["BankStatementUnmatch"] = "manage", ["BankStatementClose"] = "manage", ["BankStatementRemove"] = "manage", ["BankStatementJournal"] = "post",
			};
			foreach (var (action, perm) in need)
			{
				var body = c[c.IndexOf("public async Task<IActionResult> " + action + "(", StringComparison.Ordinal)..];
				body = body[..body.IndexOf("\n\t\t}", StringComparison.Ordinal)];
				Assert.Contains("if (!await _access.CanAsync(\"" + perm + "\"))", body);
			}
		}

		[Theory]
		[InlineData("BankStatementImport.cshtml")]
		[InlineData("BankStatement.cshtml")]
		public void Every_save_asks_first_and_never_through_the_browser(string view)
		{
			var s = Src("Views", "Accounting", view);
			// the upload only reviews and saves nothing; every other post saves
			var forms = Regex.Matches(s, @"<form asp-action=""(\w+)""[^>]*method=""post""[^>]*>").Where(m => !m.Groups[1].Value.EndsWith("Upload")).ToList();
			Assert.NotEmpty(forms);
			Assert.All(forms, f => Assert.Contains("data-cb-confirm", f.Value));
			Assert.DoesNotContain("confirm(", s);
			Assert.DoesNotContain("alert(", s);
			Assert.DoesNotContain("innerHTML", s);   // the ledger's text is put on the page as text
		}

		[Fact]
		public void A_refusal_is_shown_under_its_field()
		{
			var s = Src("Views", "Accounting", "BankStatement.cshtml");
			foreach (var f in new[] { "ErrAt(\"journal\", \"accountId\")", "ErrAt(\"journal\", \"costCentreId\")", "ErrAt(\"match\", \"ledgerLineId\")", "ErrAt(\"close\", \"closingBalance\")" })
				Assert.Contains(f, s);
			Assert.Contains("invalid-feedback d-block", s);
			var imp = Src("Views", "Accounting", "BankStatementImport.cshtml");
			Assert.Contains("@foreach (var b in bankIssues) { <div class=\"text-danger fs-7 mt-1\">", imp);
			Assert.Contains("@foreach (var b in balanceIssues) { <div class=\"text-danger fs-7 mt-1\">", imp);
			Assert.Contains("foreach (var i in r.Issues) { <div class=\"text-danger fs-7 mt-1\">", imp);
		}

		[Fact]
		public void Lists_search_and_page()
		{
			var list = Src("Views", "Accounting", "BankStatements.cshtml");
			Assert.Contains("name=\"q\"", list);
			Assert.Contains("class=\"pagination\"", list);
			Assert.Contains("id=\"bsSearch\"", Src("Views", "Accounting", "BankStatement.cshtml"));
		}

		[Fact]
		public void Every_string_has_its_three_translations()
		{
			var keys = new List<string>(BankStatementService.AllMessages);
			keys.AddRange(BankStatementColumns.All);
			foreach (var v in new[] { "BankStatementImport.cshtml", "BankStatements.cshtml", "BankStatement.cshtml" })
				keys.AddRange(Regex.Matches(Src("Views", "Accounting", v), @"S[RL]\[""((?:[^""\\]|\\.)*)""").Select(m => m.Groups[1].Value));
			var c = Src("Controllers", "AccountingController.BankStatements.cs");
			keys.AddRange(Regex.Matches(c, @"L\[""((?:[^""\\]|\\.)*)""").Select(m => m.Groups[1].Value));
			keys.AddRange(Regex.Matches(c, @"new\(null, ""([^""]+)""\)").Select(m => m.Groups[1].Value));
			keys.AddRange(Regex.Matches(Src("BL", "BankStatementService.cs"), @"\bt\(""([^""]+)""\)").Select(m => m.Groups[1].Value));
			keys = keys.Distinct().ToList();
			Assert.True(keys.Count > 120);
			foreach (var lang in new[] { "ar", "en", "fr" })
			{
				var t = Src("Resources", "SharedResources." + lang + ".resx");
				var have = Regex.Matches(t, @"<data name=""([^""]*)""").Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value)).ToHashSet(StringComparer.Ordinal);
				Assert.Empty(keys.Where(k => !have.Contains(k)).Select(k => lang + ": " + k));
				// "lines" exists in Arabic and French: a "Lines" beside it would collapse with it in the resource reader
				Assert.Empty(have.GroupBy(k => k, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1 && keys.Contains(g.Key, StringComparer.OrdinalIgnoreCase)).Select(g => lang + ": " + string.Join(" / ", g)));
			}
		}

		// The first build of this screen failed on a parameter named `from` inside a query: `from` starts a LINQ clause.
		[Fact]
		public void No_local_or_parameter_in_the_new_files_is_named_from_or_to()
		{
			foreach (var f in new[] { new[] { "BL", "BankStatementService.cs" }, new[] { "Controllers", "AccountingController.BankStatements.cs" } })
				Assert.DoesNotMatch(@"\bvar (from|to)\b|\b(DateTime\??|int\??|string\??|decimal\??) (from|to)\b", Src(f));
		}

		[Fact]
		public void The_assistant_and_the_menu_know_the_screen()
		{
			var skill = Src("AiSkills", "import-and-match-bank-statements", "SKILL.md");
			Assert.StartsWith("---\nname: import-and-match-bank-statements\n", skill.Replace("\r\n", "\n"));
			Assert.Contains("Accounting › Banks & cash › Bank statements and matching", skill);
			Assert.Contains("Action = \"BankStatements\", Controller = \"Accounting\"", Src("Models", "Menu", "MainMenu.cs"));
			Assert.Contains("AddScoped<CrossBuy.BL.IBankStatementService, CrossBuy.BL.BankStatementService>", Src("Program.cs"));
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
