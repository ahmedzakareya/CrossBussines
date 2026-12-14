using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using CrossBuy.BL;
using CrossBuy.Controllers;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests
{
	// ACCOUNTING PHASE 1 item 5: Excel import of the chart of accounts, opening balances and journals.
	// No database of any kind is opened here (owner policy). Every rule is a pure check over plain dictionaries; the
	// company's reads are compiled to SQL with the real provider and no connection; the workbook is built in memory.
	// The writes themselves go through the existing writers and were proved end to end on the local database.
	public class AccountingPhase1LedgerImportTests
	{
		// ------------------------------------------------------------ helpers

		private static LedgerImportRow Row(int no, params string?[] cells) => LedgerImportService.NewRow(new LedgerImportCells(no, cells), cells.Length);
		private static LedgerAccount Acc(int id, string code, bool postable = true, bool active = true, bool cc = false, bool project = false, string type = "ASSET")
			=> new(id, code, postable, active, cc, project, type);
		private static Dictionary<string, LedgerAccount> Chart(params LedgerAccount[] a) => a.ToDictionary(x => x.Code, StringComparer.OrdinalIgnoreCase);
		private static readonly Dictionary<string, int> NoCcs = new(StringComparer.OrdinalIgnoreCase);
		private static bool Has(LedgerImportRow r, string msg) => r.Issues.Any(i => i.Message == msg);

		// ------------------------------------------------------------ cells

		[Theory]
		[InlineData("1,250.500", true, "1250.500")]
		[InlineData("١٢٣٫٤٥", true, "123.45")]      // Arabic-Indic digits and the Arabic decimal mark
		[InlineData("", true, "0")]
		[InlineData(null, true, "0")]
		[InlineData("(50)", true, "-50")]           // accounting brackets read as negative, then refused as negative
		[InlineData("12a", false, "0")]
		[InlineData("1.2.3", false, "0")]
		public void Amounts_are_read_whatever_digits_were_typed(string? cell, bool ok, string value)
		{
			var (o, v) = LedgerImportService.ParseAmount(cell);
			Assert.Equal(ok, o);
			Assert.Equal(decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture), v);
		}

		[Theory]
		[InlineData("1.5", 1)]
		[InlineData("1.500", 1)]
		[InlineData("2", 0)]
		[InlineData("2.0", 0)]
		[InlineData("0.125", 3)]
		[InlineData("0.1255", 4)]
		public void Decimal_places_count_what_the_value_uses_not_trailing_zeros(string v, int dp)
			=> Assert.Equal(dp, LedgerImportService.DecimalPlaces(decimal.Parse(v, System.Globalization.CultureInfo.InvariantCulture)));

		[Theory]
		[InlineData("2026-01-31", "2026-01-31")]
		[InlineData("31/01/2026", "2026-01-31")]
		[InlineData("٢٠٢٦-٠١-٣١", "2026-01-31")]
		[InlineData("2026-01-31 00:00:00", "2026-01-31")]
		[InlineData("2026-13-01", null)]
		[InlineData("yesterday", null)]
		public void Dates_are_read_in_the_common_forms_only(string cell, string? iso)
			=> Assert.Equal(iso, LedgerImportService.ParseDate(cell)?.ToString("yyyy-MM-dd"));

		[Theory]
		[InlineData("yes", true)] [InlineData("نعم", true)] [InlineData("1", true)] [InlineData("Oui", true)]
		[InlineData("no", false)] [InlineData("لا", false)] [InlineData("0", false)]
		[InlineData("maybe", null)] [InlineData("", null)]
		public void Yes_and_no_in_three_languages(string cell, bool? v) => Assert.Equal(v, LedgerImportService.ParseYesNo(cell));

		[Fact]
		public void The_workbook_is_read_by_value_not_by_what_Excel_shows()
		{
			using var wb = new XLWorkbook();
			var ws = wb.AddWorksheet("x");
			ws.Cell(1, 1).Value = "head";
			ws.Cell(2, 1).Value = "J1"; ws.Cell(2, 2).Value = new DateTime(2026, 3, 31); ws.Cell(2, 4).Value = "1101";
			ws.Cell(2, 5).Value = 1234.567; ws.Cell(2, 5).Style.NumberFormat.Format = "#,##0";   // shown rounded, read exact
			ws.Cell(4, 1).Value = "J1"; ws.Cell(4, 4).Value = "2101"; ws.Cell(4, 6).Value = 1234.567;   // row 3 is empty
			using var ms = new MemoryStream(); wb.SaveAs(ms); ms.Position = 0;
			var rows = LedgerImportService.Parse(ms, LedgerImportKinds.Journals)!;
			Assert.Equal(2, rows.Count);
			Assert.Equal(new[] { 2, 4 }, rows.Select(r => r.RowNo));
			Assert.Equal("2026-03-31", rows[0].Cells[1]);
			Assert.Equal("1234.567", rows[0].Cells[4]);
			Assert.Equal(8, rows[0].Cells.Length);
		}

		[Fact]
		public void A_file_that_is_not_a_workbook_is_refused_not_thrown()
			=> Assert.Null(LedgerImportService.Parse(new MemoryStream(new byte[] { 1, 2, 3 }), LedgerImportKinds.Accounts));

		// ------------------------------------------------------------ chart of accounts

		[Fact]
		public void Accounts_a_clean_tree_passes_and_parents_are_created_first()
		{
			var existing = Chart(Acc(1, "1", postable: false));
			var rows = new List<LedgerImportRow>
			{
				Row(2, "1101001", "صندوق الفرع", "Branch cash", "ASSET", "11010", "yes", "no", "Operating"),
				Row(3, "11010", "النقدية", "Cash", "asset", "1", "", "", ""),
				Row(4, "1102", "البنوك", null, "ASSET", "1", "", "no", null),
			};
			LedgerImportService.CheckAccounts(rows, existing);
			Assert.All(rows, r => Assert.Empty(r.Issues));
			var order = LedgerImportService.ParentsFirst(rows).Select(r => r.Cells[0]).ToList();
			Assert.True(order.IndexOf("11010") < order.IndexOf("1101001"));
		}

		[Fact]
		public void Accounts_each_wrong_row_says_why()
		{
			var existing = Chart(Acc(1, "1101", postable: true), Acc(2, "2", postable: false, type: "LIAB"));
			var rows = new List<LedgerImportRow>
			{
				Row(2, "1101", "مكرر", null, "ASSET", null, null, null, null),            // exists
				Row(3, "9", "x", null, "ASSETS", null, null, null, null),                 // bad type
				Row(4, "8", null, null, "ASSET", null, "perhaps", null, "Cash"),          // no name, bad yes/no, bad cash flow
				Row(5, "7", "x", null, "ASSET", "1101", null, null, null),                // parent takes postings
				Row(6, "6", "x", null, "ASSET", "2", null, null, null),                   // parent of another type
				Row(7, "5", "x", null, "ASSET", "404", null, null, null),                 // parent nowhere
				Row(8, "4", "x", null, "ASSET", "4", null, null, null),                   // its own parent
				Row(9, "3a", "x", null, "ASSET", "3b", null, null, null),                 // loop 3a -> 3b -> 3a
				Row(10, "3b", "x", null, "ASSET", "3a", null, null, null),
				Row(11, "P", "x", null, "ASSET", null, "yes", null, null),                // has a child in the file, yet postable
				Row(12, "C", "x", null, "ASSET", "P", null, null, null),
				Row(13, "D", "x", null, "ASSET", null, null, null, null),                 // twice in the file
				Row(14, "d", "x", null, "ASSET", null, null, null, null),
				Row(15, null, "x", null, "ASSET", null, null, null, null),                // no code
			};
			LedgerImportService.CheckAccounts(rows, existing);
			Assert.True(Has(rows[0], LedgerImportService.MsgCodeExists));
			Assert.True(Has(rows[1], LedgerImportService.MsgUnknownType));
			Assert.True(Has(rows[2], LedgerImportService.MsgNameMissing));
			Assert.True(Has(rows[2], LedgerImportService.MsgYesNo));
			Assert.True(Has(rows[2], LedgerImportService.MsgUnknownCashFlow));
			Assert.True(Has(rows[3], LedgerImportService.MsgParentPostable));
			Assert.True(Has(rows[4], LedgerImportService.MsgParentType));
			Assert.True(Has(rows[5], LedgerImportService.MsgParentMissing));
			Assert.True(Has(rows[6], LedgerImportService.MsgOwnParent));
			Assert.True(Has(rows[7], LedgerImportService.MsgParentLoop));
			Assert.True(Has(rows[8], LedgerImportService.MsgParentLoop));
			Assert.True(Has(rows[9], LedgerImportService.MsgHasChildren));
			Assert.True(Has(rows[10], LedgerImportService.MsgParentPostable));
			Assert.True(Has(rows[11], LedgerImportService.MsgDuplicateInFile));
			Assert.True(Has(rows[12], LedgerImportService.MsgDuplicateInFile));   // codes compare without case, as SQL does
			Assert.True(Has(rows[13], LedgerImportService.MsgCodeMissing));
		}

		// ------------------------------------------------------------ opening balances

		private static LedgerImportReview Opening(params LedgerImportRow[] rows)
		{
			var r = new LedgerImportReview { Kind = LedgerImportKinds.Opening, Decimals = 3 };
			r.Rows.AddRange(rows);
			return r;
		}

		private static readonly Dictionary<string, LedgerAccount> OpeningChart = Chart(
			Acc(10, "1101"), Acc(11, "1102"), Acc(12, "1103"), Acc(13, "3301", type: "EQUITY"), Acc(14, "11", postable: false),
			Acc(15, "5101", cc: true, type: "EXP"), Acc(16, "1109", active: false), Acc(17, "2201", type: "LIAB"), Acc(18, "1105"));

		private static readonly Dictionary<int, string> OpeningBlocked = new()
		{
			[11] = LedgerImportService.MsgControlAccount, [12] = LedgerImportService.MsgInventoryAccount, [13] = LedgerImportService.MsgEquityAccount,
		};

		[Fact]
		public void Opening_sums_the_ready_rows_and_skips_the_empty_ones()
		{
			var rv = Opening(
				Row(2, "1101", "cash", "1000.250", null, null),
				Row(3, "2201", "loan", null, "400", null),
				Row(4, "1105", "deposits", null, null, null),        // left empty: listed by the template, not imported
				Row(5, "5101", "rent", "0", "", null));              // a written zero: nothing to post (and no cost centre needed)
			LedgerImportService.CheckOpening(rv, new DateTime(2026, 1, 1), null, false, true, null, OpeningChart, NoCcs, OpeningBlocked, new HashSet<string>());
			Assert.Empty(rv.Blockers);
			Assert.Equal(2, rv.OkRows);
			Assert.Equal(0, rv.ErrorRows);
			Assert.Equal(1000.250m, rv.Debit);
			Assert.Equal(400m, rv.Credit);
			Assert.True(rv.CanApply);
		}

		[Fact]
		public void Opening_refuses_the_accounts_that_have_their_own_opening_screen()
		{
			var rv = Opening(
				Row(2, "1102", null, "5", null, null),     // customer control
				Row(3, "1103", null, "5", null, null),     // inventory
				Row(4, "3301", null, "5", null, null),     // the opening-balance account itself
				Row(5, "11", null, "5", null, null),       // heading
				Row(6, "1109", null, "5", null, null),     // inactive
				Row(7, "9999", null, "5", null, null),     // unknown
				Row(8, "5101", null, "5", null, null),     // requires a cost centre
				Row(9, "1105", null, "5", null, "CC-X"),   // unknown cost centre
				Row(10, "1101", null, "5", null, null),    // already opened
				Row(11, "2201", null, "5", "5", null),     // both sides
				Row(12, "2201", null, "-5", null, null),   // negative, and 2201 twice
				Row(13, "1105", null, "1.2345", null, null));   // four decimals for a three-decimal currency
			LedgerImportService.CheckOpening(rv, new DateTime(2026, 1, 1), null, false, true, null, OpeningChart, NoCcs, OpeningBlocked, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "1101" });
			var r = rv.Rows;
			Assert.True(Has(r[0], LedgerImportService.MsgControlAccount));
			Assert.True(Has(r[1], LedgerImportService.MsgInventoryAccount));
			Assert.True(Has(r[2], LedgerImportService.MsgEquityAccount));
			Assert.True(Has(r[3], LedgerImportService.MsgAccountHeading));
			Assert.True(Has(r[4], LedgerImportService.MsgAccountInactive));
			Assert.True(Has(r[5], LedgerImportService.MsgAccountUnknown));
			Assert.True(Has(r[6], LedgerImportService.MsgCostCentreRequired));
			Assert.True(Has(r[7], LedgerImportService.MsgCostCentreUnknown));
			Assert.True(Has(r[8], LedgerImportService.MsgAlreadyOpened));
			Assert.True(Has(r[9], LedgerImportService.MsgBothSides));
			Assert.True(Has(r[10], LedgerImportService.MsgNegative));
			Assert.True(Has(r[10], LedgerImportService.MsgDuplicateInFile));
			Assert.True(Has(r[11], LedgerImportService.MsgTooManyDecimals));
			Assert.Equal(0, rv.OkRows);
			Assert.False(rv.CanApply);
			Assert.Equal(0m, rv.Debit);   // an error row never counts in the totals
		}

		[Theory]
		[InlineData(true, false, false, LedgerImportService.MsgOpeningLocked)]
		[InlineData(false, true, false, LedgerImportService.MsgNoEquityAccount)]
		[InlineData(false, false, true, LedgerImportService.MsgCutoffMissing)]
		public void Opening_whole_file_conditions_stop_the_import(bool locked, bool noEquity, bool noCutoff, string msg)
		{
			var rv = Opening(Row(2, "1105", null, "5", null, null));
			LedgerImportService.CheckOpening(rv, noCutoff ? null : new DateTime(2026, 1, 1), null, locked, !noEquity, null, OpeningChart, NoCcs, OpeningBlocked, new HashSet<string>());
			Assert.Contains(rv.Blockers, b => b.Message == msg);
			Assert.Equal(1, rv.OkRows);
			Assert.False(rv.CanApply);   // a ready row is not enough
		}

		[Fact]
		public void Opening_keeps_the_cut_off_already_fixed_and_refuses_a_closed_period()
		{
			var rv = Opening(Row(2, "1105", null, "5", null, null));
			var closed = LedgerImportService.PeriodIssue(new DateTime(2026, 2, 1), new FiscalPeriod { Status = AccountingPeriodStatuses.Closed });
			LedgerImportService.CheckOpening(rv, new DateTime(2026, 2, 1), new DateTime(2026, 1, 1), false, true, closed, OpeningChart, NoCcs, OpeningBlocked, new HashSet<string>());
			Assert.Contains(rv.Blockers, b => b.Message == LedgerImportService.MsgCutoffFixed && (string)b.Args[0] == "2026-01-01");
			Assert.Contains(rv.Blockers, b => b.Message == LedgerImportService.MsgPeriodClosed);
			Assert.Null(LedgerImportService.PeriodIssue(new DateTime(2026, 2, 1), new FiscalPeriod { Status = AccountingPeriodStatuses.Open }));
			Assert.Equal(LedgerImportService.MsgNoPeriod, LedgerImportService.PeriodIssue(new DateTime(2026, 2, 1), null)!.Message);
		}

		// ------------------------------------------------------------ journals

		private static LedgerImportReview Journals(params LedgerImportRow[] rows)
		{
			var r = new LedgerImportReview { Kind = LedgerImportKinds.Journals, Decimals = 3 };
			r.Rows.AddRange(rows);
			return r;
		}

		private static readonly Dictionary<string, LedgerAccount> JChart = Chart(Acc(1, "1101"), Acc(2, "4101", type: "REV"), Acc(3, "5101", cc: true, type: "EXP"),
			Acc(4, "5201", project: true, type: "EXP"), Acc(5, "11", postable: false));
		private static readonly Dictionary<string, int> JCcs = new(StringComparer.OrdinalIgnoreCase) { ["CC1"] = 7 };
		private static Dictionary<DateTime, LedgerImportIssue?> Open(params string[] days) => days.ToDictionary(d => DateTime.Parse(d), d => (LedgerImportIssue?)null);

		[Fact]
		public void Journals_group_rows_into_balanced_entries()
		{
			var rv = Journals(
				Row(2, "J1", "2026-03-01", "Sales", "1101", "150.500", null, null, null),
				Row(3, "J2", "2026-03-02", "Rent", "5101", "80", null, "CC1", "March"),
				Row(4, "J1", "2026-03-01", null, "4101", null, "150.500", null, null),   // J1's second line, after J2 started
				Row(5, "j2", "2026-03-02", null, "1101", null, "80", null, null));       // entry numbers compare without case
			LedgerImportService.CheckJournals(rv, JChart, JCcs, Open("2026-03-01", "2026-03-02"));
			Assert.All(rv.Rows, r => Assert.Empty(r.Issues));
			Assert.Equal(2, rv.Entries);
			Assert.Equal(230.500m, rv.Debit);
			Assert.Equal(rv.Debit, rv.Credit);
			Assert.Equal(new[] { "J1", "J2" }, LedgerImportService.Entries(rv.Rows).Select(g => g.Key));
		}

		[Fact]
		public void Journals_an_unbalanced_entry_marks_every_one_of_its_lines()
		{
			var rv = Journals(
				Row(2, "J1", "2026-03-01", null, "1101", "100", null, null, null),
				Row(3, "J1", "2026-03-01", null, "4101", null, "99.999", null, null),
				Row(4, "J9", "2026-03-01", null, "1101", "5", null, null, null),     // alone: needs two lines, and unbalanced
				Row(5, "J3", "2026-03-01", null, "1101", "5", null, null, null),
				Row(6, "J3", "2026-03-02", null, "4101", null, "5", null, null));    // another date inside one entry
			LedgerImportService.CheckJournals(rv, JChart, JCcs, Open("2026-03-01", "2026-03-02"));
			Assert.True(Has(rv.Rows[0], LedgerImportService.MsgEntryUnbalanced));
			Assert.True(Has(rv.Rows[1], LedgerImportService.MsgEntryUnbalanced));
			Assert.True(Has(rv.Rows[2], LedgerImportService.MsgEntryOneLine));
			Assert.True(Has(rv.Rows[4], LedgerImportService.MsgEntryDates));
			Assert.False(Has(rv.Rows[3], LedgerImportService.MsgEntryDates));
			var u = rv.Rows[0].Issues.First(i => i.Message == LedgerImportService.MsgEntryUnbalanced);
			Assert.Equal(new object[] { "J1", 100m, 99.999m }, u.Args);
			Assert.False(rv.CanApply);
		}

		[Fact]
		public void Journals_each_wrong_line_says_why()
		{
			var rv = Journals(
				Row(2, null, "2026-03-01", null, "1101", "1", null, null, null),          // no entry number
				Row(3, "A", null, null, "1101", "1", null, null, null),                  // no date
				Row(4, "B", "03/31/2026", null, "1101", "1", null, null, null),          // month-first is not read
				Row(5, "C", "2026-03-01", null, "11", "1", null, null, null),            // heading account
				Row(6, "C", "2026-03-01", null, "5201", null, "1", null, null),          // requires a project
				Row(7, "D", "2026-03-01", null, "5101", "1", null, null, null),          // requires a cost centre
				Row(8, "D", "2026-03-01", null, "1101", null, null, null, null),         // no amount
				Row(9, "E", "2026-04-01", null, "1101", "1", null, null, null),          // closed period
				Row(10, "E", "2026-04-01", null, "4101", null, "1", null, null),
				Row(11, "F", "2026-05-01", null, "1101", "1", null, null, null),         // a date with no period at all
				Row(12, "F", "2026-05-01", null, "4101", null, "1", null, null));
			var periods = Open("2026-03-01");
			periods[new DateTime(2026, 4, 1)] = LedgerImportService.PeriodIssue(new DateTime(2026, 4, 1), new FiscalPeriod { Status = AccountingPeriodStatuses.SoftClosed });
			periods[new DateTime(2026, 5, 1)] = LedgerImportService.PeriodIssue(new DateTime(2026, 5, 1), null);
			LedgerImportService.CheckJournals(rv, JChart, JCcs, periods);
			var r = rv.Rows;
			Assert.True(Has(r[0], LedgerImportService.MsgEntryMissing));
			Assert.True(Has(r[1], LedgerImportService.MsgDateMissing));
			Assert.True(Has(r[2], LedgerImportService.MsgBadDate));
			Assert.True(Has(r[3], LedgerImportService.MsgAccountHeading));
			Assert.True(Has(r[4], LedgerImportService.MsgProjectRequired));
			Assert.True(Has(r[5], LedgerImportService.MsgCostCentreRequired));
			Assert.True(Has(r[6], LedgerImportService.MsgNoAmount));
			Assert.True(Has(r[7], LedgerImportService.MsgPeriodClosed) && Has(r[8], LedgerImportService.MsgPeriodClosed));
			Assert.True(Has(r[9], LedgerImportService.MsgNoPeriod) && Has(r[10], LedgerImportService.MsgNoPeriod));
		}

		// ------------------------------------------------------------ all or nothing

		[Fact]
		public void One_error_anywhere_and_nothing_can_be_applied()
		{
			var rv = Journals(
				Row(2, "J1", "2026-03-01", null, "1101", "1", null, null, null),
				Row(3, "J1", "2026-03-01", null, "4101", null, "1", null, null),
				Row(4, "J2", "2026-03-01", null, "9999", "1", null, null, null),
				Row(5, "J2", "2026-03-01", null, "4101", null, "1", null, null));
			LedgerImportService.CheckJournals(rv, JChart, JCcs, Open("2026-03-01"));
			Assert.Equal(3, rv.OkRows);
			Assert.False(rv.CanApply);
			var s = Src("BL", "LedgerImportService.cs");
			var apply = s[s.IndexOf("public async Task<(LedgerImportReview Review, LedgerImportResult Result)> ApplyAsync", StringComparison.Ordinal)..];
			// the confirm re-checks from the rows and stops on CanApply before opening the transaction
			Assert.True(apply.IndexOf("await ReviewAsync(", StringComparison.Ordinal) < apply.IndexOf("if (!review.CanApply)", StringComparison.Ordinal));
			Assert.True(apply.IndexOf("if (!review.CanApply)", StringComparison.Ordinal) < apply.IndexOf("ScopedTx.BeginOrJoinAsync", StringComparison.Ordinal));
			Assert.Contains("if (result.Refusal != null) { await tx.RollbackAsync();", apply);
		}

		// ------------------------------------------------------------ tenancy: the reads compile with the company predicate

		[Theory]
		[InlineData("AccountsQuery", "[Accounts]")]
		[InlineData("CostCentresQuery", "[CostCenters]")]
		[InlineData("OpenedQuery", "[OpeningBalances]")]
		[InlineData("CustomerControlsQuery", "[Customers]")]
		[InlineData("VendorControlsQuery", "[Vendors]")]
		[InlineData("InventoryAccountsQuery", "[ItemCategories]")]
		[InlineData("EquityQuery", "[Accounts]")]
		public void Every_read_filters_the_company_by_itself(string method, string table)
		{
			using var db = new CrossBuy.Models.Context.CrossDbContext(new DbContextOptionsBuilder<CrossBuy.Models.Context.CrossDbContext>()
				.UseSqlServer("Server=none.invalid;Database=none;Integrated Security=true").Options);
			var svc = new LedgerImportService(db, null!, null!, null!, null!, null!);
			var m = typeof(LedgerImportService).GetMethod(method, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
			var q = (IQueryable)m.Invoke(svc, new object[] { 42 })!;
			var sql = q.ToQueryString();
			Assert.Contains(table, sql);
			Assert.Matches(@"\[CompanyID\] = @\w+", sql);
			Assert.Contains("42", sql);   // the parameter's value is the company asked for
		}

		// The end-to-end run found that a filter over the PROJECTED record does not translate: every company read is
		// compiled to the end with the predicate a caller adds, so an untranslatable shape fails here, not on a screen.
		[Fact]
		public void The_opening_blocklist_reads_translate_to_the_end()
		{
			using var db = new CrossBuy.Models.Context.CrossDbContext(new DbContextOptionsBuilder<CrossBuy.Models.Context.CrossDbContext>()
				.UseSqlServer("Server=none.invalid;Database=none;Integrated Security=true").Options);
			var svc = new LedgerImportService(db, null!, null!, null!, null!, null!);
			var src = Src("BL", "LedgerImportService.cs");
			var blocked = src[src.IndexOf("private async Task<Dictionary<int, string>> BlockedOpeningAccountsAsync", StringComparison.Ordinal)..];
			blocked = blocked[..blocked.IndexOf("\n\t\t}", StringComparison.Ordinal)];
			Assert.DoesNotMatch(@"AccountsQuery\([^)]*\)\s*\.Where", blocked);   // never a Where after the record is built
			var q = (IQueryable<int?>)typeof(LedgerImportService).GetMethod("EquityQuery", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(svc, new object[] { 1 })!;
			Assert.Contains("[Code] = N'3301'", q.ToQueryString());
		}

		// Account.CreatedBy is int? in the model and nvarchar(450) in the database: a written value breaks every read of
		// the chart. The import creates accounts the way the screen does, with no creator.
		[Fact]
		public void Imported_accounts_are_created_without_a_creator_value()
		{
			var s = Src("BL", "LedgerImportService.cs");
			var apply = s[s.IndexOf("private async Task<LedgerImportResult> ApplyAccountsAsync", StringComparison.Ordinal)..];
			apply = apply[..apply.IndexOf("private async Task<LedgerImportResult> ApplyOpeningAsync", StringComparison.Ordinal)];
			Assert.Matches(@"_coa\.CreateAsync\([^;]*, cf, null\);", apply);
		}

		// ------------------------------------------------------------ template (no database for these two kinds)

		[Theory]
		[InlineData(LedgerImportKinds.Accounts)]
		[InlineData(LedgerImportKinds.Journals)]
		public async System.Threading.Tasks.Task The_template_has_the_columns_the_parser_reads_and_a_help_sheet(string kind)
		{
			var svc = new LedgerImportService(null!, null!, null!, null!, null!, null!);
			var bytes = await svc.TemplateAsync(1, kind, k => "T:" + k, rtl: true);
			using var wb = new XLWorkbook(new MemoryStream(bytes));
			var ws = wb.Worksheets.First();
			Assert.True(ws.RightToLeft);
			var cols = LedgerImportKinds.Columns(kind);
			for (int c = 0; c < cols.Count; c++) Assert.Equal("T:" + cols[c], ws.Cell(1, c + 1).GetString());
			Assert.Equal("@", ws.Column(1).Style.NumberFormat.Format);   // a code stays text: 0110 keeps its zero
			Assert.Equal(2, wb.Worksheets.Count);
			Assert.Empty(LedgerImportService.Parse(new MemoryStream(bytes), kind)!);   // an empty template has nothing to import
		}

		[Theory]
		[InlineData("T:Chart of accounts", "TChart of accounts")]
		[InlineData("Comptes [2026] / plan?", "Comptes 2026  plan")]
		[InlineData("المصروفات المقدمة والإيرادات المؤجلة للفروع", "المصروفات المقدمة والإيرادات ال")]
		[InlineData("::", "Sheet")]
		public void A_translated_sheet_name_is_made_safe_for_Excel(string name, string safe)
		{
			Assert.Equal(safe, LedgerImportService.SheetName(name));
			using var wb = new XLWorkbook();
			wb.AddWorksheet(LedgerImportService.SheetName(name));   // Excel would refuse the raw name
		}

		// ------------------------------------------------------------ screen

		[Theory]
		[InlineData(nameof(AccountingController.LedgerImport))]
		[InlineData(nameof(AccountingController.LedgerImportTemplate))]
		[InlineData(nameof(AccountingController.LedgerImportUpload))]
		[InlineData(nameof(AccountingController.LedgerImportApply))]
		public void Each_action_is_gated(string action)
		{
			var m = typeof(AccountingController).GetMethods().Single(x => x.Name == action);
			Assert.Contains(m.CustomAttributes, x => x.AttributeType.Name == "AccPermAttribute");
		}

		[Fact]
		public void Uploading_and_importing_need_the_permission_of_the_screen_they_replace()
		{
			var c = Src("Controllers", "AccountingController.LedgerImport.cs");
			Assert.Contains("_access.CanAsync(kind == LedgerImportKinds.Journals ? \"post\" : \"manage\")", c);
			foreach (var a in new[] { "LedgerImportUpload", "LedgerImportApply" })
			{
				var body = c[c.IndexOf("public async Task<IActionResult> " + a, StringComparison.Ordinal)..];
				body = body[..body.IndexOf("\n\t\t}", StringComparison.Ordinal)];
				Assert.Contains("if (!await CanImportAsync(kind))", body);
			}
		}

		[Fact]
		public void The_save_asks_first_naming_what_is_saved_and_errors_sit_under_their_row()
		{
			var s = Src("Views", "Accounting", "LedgerImport.cshtml");
			var apply = Regex.Match(s, @"<form asp-action=""LedgerImportApply""[^>]*>").Value;
			Assert.Contains("data-cb-confirm", apply);
			Assert.Contains("data-cb-text=\"@confirmText\"", apply);
			Assert.DoesNotContain("confirm(", s);
			Assert.Contains("foreach (var i in r.Issues) { <div class=\"text-danger fs-7 mt-1\">", s);
			Assert.Contains("type=\"date\" name=\"cutoff\"", s);
			Assert.Contains("data-control=\"select2\"", s);
		}

		[Fact]
		public void Every_string_has_its_three_translations()
		{
			var keys = new List<string>(LedgerImportService.AllMessages);
			foreach (var k in LedgerImportKinds.All) keys.AddRange(LedgerImportKinds.Columns(k));
			keys.AddRange(Regex.Matches(Src("Views", "Accounting", "LedgerImport.cshtml"), @"S[RL]\[""((?:[^""\\]|\\.)*)""").Select(m => m.Groups[1].Value));
			keys.AddRange(Regex.Matches(Src("Controllers", "AccountingController.LedgerImport.cs"), @"L\[""((?:[^""\\]|\\.)*)""").Select(m => m.Groups[1].Value));
			keys.AddRange(Regex.Matches(Src("Controllers", "AccountingController.LedgerImport.cs"), @"null, ""([A-Z][^""]+)"", null\)").Select(m => m.Groups[1].Value));
			var s = Src("BL", "LedgerImportService.cs");
			var tpl = s[s.IndexOf("public async Task<byte[]> TemplateAsync", StringComparison.Ordinal)..s.IndexOf("// ================================================================ review", StringComparison.Ordinal)];
			keys.AddRange(Regex.Matches(tpl, @"^\s*""([^""]+)"",?$", RegexOptions.Multiline).Select(m => m.Groups[1].Value));
			keys.AddRange(new[] { "Postable", "Cost centre required", "Opening balances", "Journal entries", "Chart of accounts", "How to fill", "Import from Excel" });
			keys = keys.Distinct().ToList();
			Assert.True(keys.Count > 100);
			foreach (var lang in new[] { "ar", "en", "fr" })
			{
				var have = ResxKeys(lang);
				Assert.Empty(keys.Where(k => !have.Contains(k)).Select(k => lang + ": " + k));
			}
		}

		[Fact]
		public void The_journal_column_reuses_the_existing_entry_number_key_not_a_case_twin()
		{
			// "Entry No." exists; a second key "Entry no." would collapse with it in the resource reader.
			Assert.Contains("Entry No.", LedgerImportKinds.Columns(LedgerImportKinds.Journals));
			var keys = Regex.Matches(Src("Resources", "SharedResources.ar.resx"), @"<data name=""([^""]*)""").Select(m => m.Groups[1].Value).ToList();
			Assert.Empty(keys.GroupBy(k => k, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1 && LedgerImportService.AllMessages.Concat(LedgerImportKinds.Columns(LedgerImportKinds.Journals)).Contains(g.Key, StringComparer.OrdinalIgnoreCase)).Select(g => g.Key));
		}

		[Fact]
		public void No_local_in_the_new_files_is_named_from_or_to()
		{
			foreach (var f in new[] { new[] { "BL", "LedgerImportService.cs" }, new[] { "Controllers", "AccountingController.LedgerImport.cs" } })
				Assert.DoesNotMatch(@"\bvar (from|to)\b|\b(DateTime\??|int\??|string\??|decimal) (from|to)\b", Src(f));
		}

		[Fact]
		public void The_assistant_knows_the_import()
		{
			var skill = Src("AiSkills", "import-accounts-opening-balances-and-journals", "SKILL.md");
			Assert.StartsWith("---\nname: import-accounts-opening-balances-and-journals\n", skill.Replace("\r\n", "\n"));
			Assert.Contains("Accounting › General › Import from Excel", skill);
			Assert.Contains("Action = \"LedgerImport\", Controller = \"Accounting\"", Src("Models", "Menu", "MainMenu.cs"));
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
