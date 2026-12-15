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
