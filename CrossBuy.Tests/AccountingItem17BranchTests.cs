using System.Text.RegularExpressions;
using CrossBuy.BL;
using Xunit;

namespace CrossBuy.Tests
{
	// Item 17, the branch dimension and the control/heading distinction. DB-free: the rule is pure; the writer, the model
	// and the slice are read from the source.
	public class AccountingItem17BranchTests
	{
		[Theory]
		//          postable control system  accepts
		[InlineData(true,    false,  false,  true)]    // an ordinary account takes a manual line
		[InlineData(true,    false,  true,   true)]    // and a system line
		[InlineData(false,   true,   true,   true)]    // a control account takes a SYSTEM line (its sub-ledger)
		[InlineData(false,   true,   false,  false)]   // but never a manual one
		[InlineData(false,   false,  true,   false)]   // a heading takes nothing, not even a system line: the writer gap
		[InlineData(false,   false,  false,  false)]
		public void A_heading_takes_no_line_and_a_control_account_takes_only_system_lines(bool postable, bool control, bool system, bool accepts)
			=> Assert.Equal(accepts, JournalPostingRule.AcceptsLine(postable, control, system));

		[Fact]
		public void A_line_carries_its_own_branch_or_else_the_entrys()
		{
			Assert.Equal(7, JournalPostingRule.LineBranch(null, 7));
			Assert.Equal(3, JournalPostingRule.LineBranch(3, 7));
			Assert.Null(JournalPostingRule.LineBranch(null, null));
		}

		[Fact]
		public void The_writer_asks_the_rule_and_no_longer_lets_every_system_entry_through()
		{
			var post = Method(Src("BL", "JournalEntryService.cs"), "private async Task<(bool ok, string? error)> PostInternalAsync(JournalEntry entry");
			Assert.Contains("JournalPostingRule.AcceptsLine(a.IsPostable, a.IsControl, isSystem)", post);
			Assert.DoesNotContain("!a.IsPostable && !isSystem", post);
		}

		[Fact]
		public void The_writer_refuses_a_branch_of_another_company_before_the_database_does()
		{
			var post = Method(Src("BL", "JournalEntryService.cs"), "private async Task<(bool ok, string? error)> PostInternalAsync(JournalEntry entry");
			Assert.Matches(@"_context\.Branches\.AsNoTracking\(\)\s*\.Where\(b => b\.CompanyID == entry\.CompanyID && branchIds\.Contains\(b\.ID\)\)", post);
			Assert.Contains("if (entry.BranchId != null) branchIds.Add(entry.BranchId.Value);", post);
			Assert.Contains("lines.Where(l => l.BranchId != null)", post);
		}

		[Fact]
		public void Building_and_editing_an_entry_carry_the_branch_to_the_header_and_every_line()
		{
			var src = Src("BL", "JournalEntryService.cs");
			var build = Method(src, "static JournalEntry BuildEntry(");
			Assert.Contains("BranchId = input.BranchId,", build);
			Assert.Contains("BranchId = JournalPostingRule.LineBranch(l.BranchId, input.BranchId),", build);
			Assert.Contains("entry.BranchId = rebuilt.BranchId;", Method(src, "public async Task<(bool ok, string? error)> UpdateDraftAsync(int entryId"));
		}

		// The one ReverseAsync change the owner approved: a reversal stays in the original's branch, or a branch report
		// shows the original without what cancels it.
		[Fact]
		public void A_reversal_sits_in_the_branch_of_what_it_reverses_header_and_lines()
		{
			var rev = Method(Src("BL", "JournalEntryService.cs"), "public async Task<(bool ok, string? error, int? reversalId)> ReverseAsync(int entryId, int? userId, string? reason, DateTime? reversalDate, int? companyId)");
			Assert.Contains("BranchId = entry.BranchId,", rev);
			Assert.Contains("BranchId = l.BranchId,", rev);
			Assert.Contains("Debit = l.Credit, Credit = l.Debit,", rev);   // the swap is untouched
		}

		[Fact]
		public void The_model_maps_the_three_new_columns()
		{
			Assert.Equal(typeof(int?), typeof(CrossBuy.Models.Context.Accounting.JournalEntry).GetProperty("BranchId")!.PropertyType);
			Assert.Equal(typeof(int?), typeof(CrossBuy.Models.Context.Accounting.JournalEntryLine).GetProperty("BranchId")!.PropertyType);
			Assert.Equal(typeof(bool), typeof(CrossBuy.Models.Context.Accounting.Account).GetProperty("IsControl")!.PropertyType);
			Assert.Equal(typeof(int?), typeof(JournalEntryInput).GetProperty("BranchId")!.PropertyType);
			Assert.Equal(typeof(int?), typeof(JournalLineInput).GetProperty("BranchId")!.PropertyType);
			Assert.Contains("t.HasTrigger(\"TR_JournalEntryLines_BranchCompany\")", Src("Models", "Context", "CrossDbContext.cs"));
		}

		[Fact]
		public void The_slice_is_additive_keys_the_branch_by_company_and_seeds_only_the_two_control_codes()
		{
			var sql = Src("deploy", "sql", "accounting_item17_branch_dimension.sql");
			var code = string.Join("\n", sql.Split('\n').Where(l => !l.TrimStart().StartsWith("--")));
			Assert.DoesNotMatch(@"(?i)\bDROP\b", code);
			Assert.DoesNotMatch(@"(?i)\b(UPDATE|DELETE\s+FROM|INSERT\s+INTO)\s+dbo\.JournalEntr", code);
			Assert.Contains("FOREIGN KEY (CompanyID, BranchId) REFERENCES dbo.Branches (CompanyID, ID)", code);
			Assert.Contains("UNIQUE (CompanyID, ID)", code);
			Assert.Contains("THROW 52176", code);
			Assert.Contains("THROW 52174", code);
			var seeds = Regex.Matches(code, @"UPDATE dbo\.Accounts SET IsControl = 1 WHERE Code IN \(N''1102'', N''2101''\) AND IsPostable = 0;");
			Assert.Single(seeds);
			Assert.Single(Regex.Matches(code, @"(?i)UPDATE dbo\.Accounts"));
		}

		// The hardcoded company default is gone: an entry that names no company is refused before anything is read.
		[Fact]
		public void An_entry_that_names_no_company_is_refused_and_no_company_is_assumed()
		{
			Assert.Equal(0, new JournalEntryInput().CompanyID);
			var src = Src("BL", "JournalEntryService.cs");
			Assert.DoesNotMatch(@"public int CompanyID \{ get; set; \} = \d", src);
			var draft = Method(src, "public async Task<(bool ok, string? error, JournalEntry? entry)> CreateDraftAsync(JournalEntryInput input");
			var refusal = draft.IndexOf("if (input.CompanyID <= 0)", StringComparison.Ordinal);
			Assert.True(refusal > 0, "CreateDraftAsync does not refuse a missing company");
			Assert.True(refusal < draft.IndexOf("ResolveCurrencyAsync", StringComparison.Ordinal), "the refusal must come before the first read");
		}

		// ---- 17a: the documents that know their branch pass it ----

		// The owner's «نعم» (StockService, minimal): a movement carries its document's branch into its entry, and a
		// FEFO split keeps it on every batch share.
		[Fact]
		public void A_stock_movement_carries_its_branch_into_its_entry_and_through_a_FEFO_split()
		{
			var share = StockService.FefoShare(new MovementRequest { WarehouseId = 1, Direction = -1, SourceType = "SalesInvoice", BranchId = 5 }, 9, 1, 2m, "B1");
			Assert.Equal(5, share.BranchId);
			var gl = Method(Src("BL", "StockService.cs"), "private async Task<(bool ok, string? error, int? jeId)> PostGlAsync(");
			Assert.Contains("BranchId = req.BranchId,", gl);
		}

		[Fact]
		public void A_POS_sale_tags_its_invoice_entry_and_its_cost_of_goods_with_the_order_branch()
		{
			var ar = Src("BL", "ReceivableService.cs");
			var create = Method(ar, "public async Task<(bool ok, string? error, SalesInvoice? inv)> CreateSalesInvoiceAsync(");
			Assert.Contains("BranchId = branchId,   // item 17", create);
			Assert.Contains("PostToGl = true, ProjectId = inv.ProjectId, BranchId = branchId,", create);
			// the old signature still exists and means «no branch»
			Assert.Contains("=> CreateSalesInvoiceAsync(companyId, customerId, date, lines, notes, userId, currencyId, exchangeRate, projectId, channel, null);", ar);
			var pos = Src("BL", "PosOrderService.cs");
			Assert.Equal(3, Regex.Matches(pos, @"_receivables\.CreateSalesInvoiceAsync\([^;]*ChannelPos, o\.BranchId\);").Count);
			Assert.Equal(0, Regex.Matches(pos, @"_receivables\.CreateSalesInvoiceAsync\((?![^;]*o\.BranchId)[^;]*;").Count);
			foreach (var src in new[] { "\"PosTip\", SourceId = o.ID, BranchId = o.BranchId", "\"PosLoyaltyDeferral\", SourceId = o.InvoiceId ?? o.ID, BranchId = o.BranchId", "\"PosRefund\", SourceId = ret.ID, BranchId = o.BranchId" })
				Assert.Contains(src, pos);
			Assert.Contains("\"PosWaste\", SourceId = orderId, BranchId = order.BranchId", Src("BL", "PosPreparationService.cs"));
			var setup = Src("BL", "PosSetupService.cs");
			Assert.Contains("SourceType = \"PosShiftCashMovement\", SourceId = shiftId, BranchId = shiftBranchId,", setup);
			Assert.Contains("SourceType = \"PosShiftClose\", SourceId = s.ID, BranchId = shiftBranchId,", setup);
		}

		[Fact]
		public void Fixed_asset_entries_carry_the_assets_branch_and_depreciation_carries_it_per_line()
		{
			var fa = Src("BL", "FixedAssetService.cs");
			foreach (var t in new[] { "\"FixedAsset\", SourceId = asset.ID, BranchId = asset.BranchId", "\"OpeningAsset\", SourceId = asset.ID, BranchId = asset.BranchId",
				"\"FixedAssetDisposal\", SourceId = a.ID, BranchId = a.BranchId", "\"FixedAssetRevaluation\", SourceId = a.ID, BranchId = a.BranchId",
				"\"FixedAssetImpairment\", SourceId = a.ID, BranchId = a.BranchId" })
				Assert.Contains(t, fa);
			Assert.Equal(2, Regex.Matches(fa, @"AccountId = a\.(DepExpenseAccountId|AccumDepAccountId), [^}]*BranchId = a\.BranchId").Count);
		}

		[Fact]
		public void Payroll_splits_its_expense_lines_by_the_employees_branch()
		{
			var pay = Method(Src("BL", "AccountingPostingService.cs"), "public async Task<(bool ok, string? error, int? entryId)> PostPayrollRunAsync(");
			// each of the two expense groupings (salaries, social insurance) keys on the cost centre AND the branch, whatever
			// else the key carries (093656a3 added the per-employee policy key; a later key must not break this pin)
			var keys = Regex.Matches(pay, @"GroupBy\(x => new \{([^}]*)\}\)").Select(m => m.Groups[1].Value).ToList();
			Assert.Equal(2, keys.Count);
			Assert.All(keys, k => { Assert.Contains("x.CostCenterId", k); Assert.Contains("x.BranchId", k); });
			Assert.Equal(2, Regex.Matches(pay, @"CostCenterId = g\.Key\.CostCenterId, BranchId = g\.Key\.BranchId").Count);
			Assert.DoesNotContain("GroupBy(x => x.CostCenterId)", pay);
			Assert.Contains("BranchId = e.BranchID", Src("BL", "AccountingPostingService.cs"));
		}

		// ---- the income statement by branch ----

		private static readonly Dictionary<int, BranchPnlAccount> Accs = new()
		{
			[1] = new(1, "4101", "مبيعات", "Sales", "REV"),
			[2] = new(2, "5101", "رواتب", "Salaries", "EXP"),
			[3] = new(3, "1101", "صندوق", "Cash", "ASSET"),
		};
		private static readonly Dictionary<int, BranchPnlBranch> Brs = new() { [7] = new(7, "الفرع ب", "Branch B"), [5] = new(5, "الفرع أ", "Branch A") };

		[Fact]
		public void Each_account_is_split_by_branch_and_the_branches_add_up_to_the_account_and_the_net()
		{
			var lines = new[]
			{
				new BranchPnlLine(1, 5, 0, 100.125m), new BranchPnlLine(1, 7, 0, 40m), new BranchPnlLine(1, null, 0, 9.5m),
				new BranchPnlLine(1, 5, 10m, 0),                                   // a refund in branch A
				new BranchPnlLine(2, 7, 30m, 0), new BranchPnlLine(2, null, 5m, 0),
				new BranchPnlLine(3, 5, 999m, 0),                                  // balance sheet: not on the statement
			};
			var st = BranchPnl.Build(lines, Accs, Brs, new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), 3);

			var sales = Assert.Single(st.Revenue);
			Assert.Equal(90.125m, sales.Of(5)); Assert.Equal(40m, sales.Of(7)); Assert.Equal(9.5m, sales.Of(null));
			Assert.Equal(139.625m, sales.Total);   // = credits − debits over every line of the account
			var sal = Assert.Single(st.Expenses);
			Assert.Equal(30m, sal.Of(7)); Assert.Equal(5m, sal.Of(null)); Assert.Equal(0m, sal.Of(5));
			Assert.Equal(104.625m, st.NetTotal);
			Assert.Equal(st.NetTotal, st.Columns.Sum(c => st.NetOf(c.BranchId)));
			// branch columns by name, «بدون فرع» last
			Assert.Equal(new int?[] { 5, 7, null }, st.Columns.Select(c => c.BranchId));
			Assert.Equal("بدون فرع", st.Columns[^1].NameAr);
		}

		[Fact]
		public void Without_any_unbranched_line_there_is_no_No_branch_column()
		{
			var st = BranchPnl.Build(new[] { new BranchPnlLine(1, 5, 0, 10m) }, Accs, Brs, DateTime.Today, DateTime.Today, 2);
			Assert.Equal(new int?[] { 5 }, st.Columns.Select(c => c.BranchId));
		}

		[Fact]
		public void The_branch_statement_reads_the_same_lines_as_the_income_statement_and_prints_only_through_Report_Studio()
		{
			var load = Method(Src("BL", "BranchIncomeStatement.cs"), "public static async Task<BranchIncomeStatement> LoadAsync(");
			Assert.Contains("e.CompanyID == companyId && (e.Status == \"Posted\" || e.Status == \"Reversed\")", load);
			Assert.Contains("e.EntryDate >= f && e.EntryDate <= t", load);
			var view = Src("Views", "Accounting", "IncomeStatementByBranch.cshtml");
			Assert.DoesNotContain("window.print", view);
			Assert.DoesNotContain("@media print", view);
			Assert.Contains("/Reports/Viewer?id={CrossBuy.BL.Reporting.BranchIncomeStatementDatasets.Code}", view);
			Assert.Contains("services.AddScoped<IReportDataSource, BranchIncomeStatementDataSource>();", Src("BL", "Reporting", "ReportingRegistration.cs"));
			Assert.Contains("[AccPerm(\"read\")]", Src("Controllers", "AccountingController.BranchPnl.cs"));
		}

		private static string Method(string src, string signature)
		{
			var at = src.IndexOf(signature, StringComparison.Ordinal);
			Assert.True(at >= 0, "not found: " + signature);
			Assert.True(src.IndexOf(signature, at + 1, StringComparison.Ordinal) < 0, "signature not unique: " + signature);
			var open = src.IndexOf('{', at);
			// a declaration without a body (an interface member) would let the scan run on into the next method
			Assert.DoesNotContain(";", src.Substring(at, open - at));
			int depth = 0;
			for (var i = open; i < src.Length; i++)
			{
				if (src[i] == '{') depth++;
				else if (src[i] == '}' && --depth == 0) return src.Substring(at, i - at + 1);
			}
			throw new InvalidOperationException("unbalanced: " + signature);
		}

		private static string Src(params string[] parts) => File.ReadAllText(Path.Combine(new[] { Root(), "CrossBuy" }.Concat(parts).ToArray()));

		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !Directory.Exists(Path.Combine(d.FullName, "CrossBuy", "deploy"))) d = d.Parent;
			return d!.FullName;
		}
	}
}
