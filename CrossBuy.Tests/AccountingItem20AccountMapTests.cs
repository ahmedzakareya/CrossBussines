using System.Text.RegularExpressions;
using CrossBuy.BL;
using Xunit;

namespace CrossBuy.Tests
{
	// Item 20, the account map. DB-free: the rule is pure; the migrated services, the slice, the screen and every other
	// reader of PostingRules are read from the source.
	public class AccountingItem20AccountMapTests
	{
		private static AccountCandidate Acc(int id, string type, int co = 1, bool active = true, string code = "9999", bool postable = true)
			=> new(id, co, code, "حساب", "Account", type, active, postable);

		private static readonly AccountRoleInfo Ar = AccountRoles.Info(AccountRole.ArControl);
		private static readonly AccountRoleInfo Re = AccountRoles.Info(AccountRole.RetainedEarnings);

		[Fact]
		public void No_mapping_means_the_default_code_exactly_as_before()
		{
			var r = AccountMapRule.Resolve(Ar, 1, hasMapping: false, mapped: null, defaultAccountId: 6);
			Assert.Equal(6, r.AccountId); Assert.Null(r.Refusal); Assert.False(r.Mapped);
			Assert.Null(AccountMapRule.Resolve(Ar, 1, false, null, null).AccountId);   // neither: the caller refuses as before
		}

		[Fact]
		public void A_usable_mapping_wins()
		{
			var r = AccountMapRule.Resolve(Ar, 1, true, Acc(40, "ASSET"), defaultAccountId: 6);
			Assert.Equal(40, r.AccountId); Assert.True(r.Mapped); Assert.Null(r.Refusal);
		}

		[Theory]
		[InlineData("gone")]
		[InlineData("other-company")]
		[InlineData("inactive")]
		[InlineData("wrong-class")]
		[InlineData("heading")]
		public void A_broken_mapping_refuses_and_never_falls_back_to_the_default(string why)
		{
			AccountCandidate? a = why switch
			{
				"gone" => null,
				"other-company" => Acc(40, "ASSET", co: 2),
				"inactive" => Acc(40, "ASSET", active: false),
				"heading" => Acc(1, "ASSET", code: "1", postable: false),
				_ => Acc(40, "LIAB"),
			};
			var r = AccountMapRule.Resolve(Ar, 1, true, a, defaultAccountId: 6);
			Assert.Null(r.AccountId);                       // not 6: a guessed account behind a broken mapping is forbidden
			Assert.False(string.IsNullOrWhiteSpace(r.Refusal));
			Assert.Contains(Ar.LabelKey, r.Refusal!);       // the refusal names the role
		}

		[Theory]
		[InlineData(true, 6, 40, 125.5, true)]     // a control role, its account holds money, moving away: refused
		[InlineData(true, 6, 40, -3, true)]
		[InlineData(true, 6, 40, 0, false)]        // empty account: may move
		[InlineData(true, 6, 6, 125.5, false)]     // not moving
		[InlineData(true, null, 40, 0, false)]     // nothing in use today
		[InlineData(false, 6, 40, 999, false)]     // retained earnings moves freely
		public void A_control_role_does_not_move_while_its_account_holds_a_balance(bool control, int? current, int? next, double balance, bool blocked)
		{
			var role = control ? Ar : Re;
			Assert.Equal(blocked, AccountMapRule.BlocksRemap(role, current, next, (decimal)balance));
		}

		// A heading account never serves a role, except the role's own default code (1102/2101 are non-postable yet
		// always posted to). Found on screen: retained earnings could be mapped onto «3», the equity heading.
		[Fact]
		public void A_heading_account_serves_only_as_its_roles_own_default()
		{
			Assert.True(AccountMapRule.AcceptsEntries(Ar, Acc(6, "ASSET", code: "1102", postable: false)));
			Assert.False(AccountMapRule.AcceptsEntries(Ar, Acc(1, "ASSET", code: "1", postable: false)));
			Assert.False(AccountMapRule.AcceptsEntries(Re, Acc(18, "EQUITY", code: "3", postable: false)));
			Assert.True(AccountMapRule.AcceptsEntries(Re, Acc(19, "EQUITY", code: "3101")));
			Assert.Null(AccountMapRule.Resolve(Re, 1, true, Acc(18, "EQUITY", code: "3", postable: false), 20).AccountId);

			var save = Src("BL", "AccountMap.cs");
			Assert.Contains("if (!AccountMapRule.AcceptsEntries(info, a)) return new SaveRefusal(", save);
			Assert.Contains("a.IsActive, a.IsPostable)", save);           // the candidate read carries the flag
			Assert.Contains("(a.IsPostable || a.Code == r.Info.DefaultCode)", Src("Views", "Accounting", "AccountMap.cshtml"));
		}

		// Primary, 2026-12-15: the balance read «18,742.179-». The Arabic culture's minus is U+061C + "-", and a bare "-"
		// before digits in Arabic text also lands on the wrong side; MoneyFormat.Signed puts it in front inside an LTR isolate.
		[Fact]
		public void A_signed_amount_keeps_its_minus_in_front_on_an_Arabic_page()
		{
			Assert.Contains("@Fmt.Money(r.Balance)", Src("Views", "Accounting", "AccountMap.cshtml"));
			Assert.DoesNotContain("r.Balance.ToString(", Src("Views", "Accounting", "AccountMap.cshtml"));
			Assert.Contains("a is decimal d ? CrossBuy.BL.MoneyFormat.Signed(d, \"#,##0.###\")", Src("Controllers", "AccountingController.AccountMap.cs"));
			Assert.Contains("(numeric ? \"ltr\" : \"auto\")", Src("Views", "Accounting", "_ChangeLogRows.cshtml"));
			Assert.Equal("\u2066-18,742.179\u2069", CrossBuy.BL.MoneyFormat.Signed(-18742.179m, "#,##0.###"));
		}

		// Primary, 2026-12-15: a role's FIRST mapping never reached the change log, because the audit records changes and
		// deletes, not inserts (and SQL-93's CHECK allows only 'U' and 'D'). So the row is never deleted, a first mapping is
		// an empty row then an audited change, and an empty account means "no mapping".
		[Fact]
		public void Every_remap_is_an_audited_change_never_a_bare_insert_or_a_delete()
		{
			var src = Src("BL", "AccountMap.cs");
			Assert.DoesNotContain("PostingRules.Remove(", src);
			Assert.Contains("ComponentCode = key, DebitAccountId = null, CreatedAt = DateTime.UtcNow }", src);
			Assert.Contains("if (row != null) row.DebitAccountId = accountId;", src);
			Assert.Contains("bool hasMapping = rule?.DebitAccountId != null;", src);
			// an emptied row resolves to the default, exactly like no row
			Assert.Equal(6, AccountMapRule.Resolve(Ar, 1, false, null, 6).AccountId);
		}

		[Fact]
		public void The_catalogue_is_the_narrowed_20a_scope()
		{
			Assert.Equal(new[] { "ArControl:1102:ASSET:True", "ApControl:2101:LIAB:True", "VatSettlementPayable:210205:LIAB:True", "VatCarryForward:110402:ASSET:True", "RetainedEarnings:3201:EQUITY:False",
				// item 22: the new-lease defaults, with no default code (unmapped = the field starts empty)
				"RightOfUseAsset::ASSET:False", "LeaseAccumDepreciation::ASSET:False", "LeaseLiability::LIAB:False", "LeaseInterestExpense::EXP:False", "LeaseDepreciationExpense::EXP:False",
				// gap 12 0.8: the project accounts, each defaulting to the code the project services used before
				"ProjectRevenue:4102:REV:False", "ProjectRetentionReceivable:1104:ASSET:True", "ProjectCustomerAdvances:2104:LIAB:True",
				"ProjectSubcontractRetention:2105:LIAB:True", "ProjectExecutionCost:510104:EXP:True", "ProjectLaborSalaryCredit:520101:EXP:False" },
				AccountRoles.All.Select(r => $"{r.Role}:{r.DefaultCode}:{r.TypeCode}:{r.IsControl}"));
			// roles a writer matches by code are NOT mappable until the writer changes (20b)
			foreach (var code in new[] { "210201", "110401", "4902", "5902", "3301" })
				Assert.DoesNotContain(AccountRoles.All, r => r.DefaultCode == code);
			Assert.Equal(AccountRole.ApControl, AccountRoles.Parse("ApControl"));
			foreach (var bad in new[] { "4", "apcontrol", "ArControl, ApControl", "", null })
				Assert.Null(AccountRoles.Parse(bad));
		}

		[Fact]
		public void Migrated_services_hold_no_literal_for_a_mapped_role()
		{
			Assert.DoesNotMatch("\"1102\"", Src("BL", "ReceivableService.cs"));
			Assert.DoesNotMatch("\"2101\"", Src("BL", "PayableService.cs"));
			var tax = Src("BL", "TaxService.cs");
			Assert.DoesNotMatch("\"210205\"|\"110402\"", tax);
			Assert.Contains("RoleAccAsync(companyId, AccountRole.VatSettlementPayable", tax);
			Assert.Equal(2, Regex.Matches(tax, @"RoleAccAsync\(companyId, AccountRole\.VatCarryForward").Count);
			Assert.DoesNotMatch("\"3201\"", Src("BL", "ClosingService.cs"));
			var ai = Src("BL", "Platform", "Ai", "Pages", "AccountingPartyActs.cs");
			Assert.DoesNotMatch("\"1102\"|\"2101\"|ControlCode", ai);
			Assert.Contains("new AccountMap(db)", ai);
		}

		// GAPS §12 0.8: no project service looks its account up by code any more; each resolves the role.
		[Fact]
		public void Project_services_resolve_their_accounts_through_the_map()
		{
			var files = new (string file, string[] roles)[]
			{
				("ContractService.cs", new[] { "ProjectCustomerAdvances", "ProjectRetentionReceivable", "ProjectSubcontractRetention" }),
				("ProgressBillingService.cs", new[] { "ProjectRevenue", "ProjectRetentionReceivable", "ProjectCustomerAdvances" }),
				("ProjectLaborService.cs", new[] { "ProjectExecutionCost", "ProjectLaborSalaryCredit" }),
				("ProjectMaterialIssueService.cs", new[] { "ProjectExecutionCost" }),
				("EquipmentDepreciationService.cs", new[] { "ProjectExecutionCost" }),
				("SubcontractBillingService.cs", new[] { "ProjectExecutionCost", "ProjectSubcontractRetention" }),
				("ProjectBudgetService.cs", new[] { "ProjectExecutionCost" }),
			};
			foreach (var (file, roles) in files)
			{
				var src = Src("BL", file);
				Assert.DoesNotMatch("\"(4102|1104|2104|2105|510104|520101)\"", src);
				Assert.DoesNotMatch(@"a\.Code == \w*AccountCode", src);
				foreach (var r in roles) Assert.Contains("AccountRole." + r, src);
			}
			var ctl = Src("Controllers", "ProjectController.cs");
			Assert.DoesNotMatch(@"a\.Code == ContractService\.\w*AccountCode", ctl);
			foreach (var r in new[] { "ProjectCustomerAdvances", "ProjectRetentionReceivable", "ProjectSubcontractRetention" }) Assert.Contains("AccountRole." + r, ctl);
		}

		// Every reader of PostingRules other than the account map filters on its own SourceType, so AccountMap rows can
		// never reach payroll (Primary's condition for reusing the table).
		[Fact]
		public void Every_other_reader_of_PostingRules_filters_its_source_type()
		{
			var root = Path.Combine(Root(), "CrossBuy");
			var skip = new[] { "BL/AccountMap.cs", "Controllers/Api/DevSeedController.cs", "Models/Context/CrossDbContext.cs" };
			var readers = new List<string>();
			foreach (var f in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
				.Where(f => !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)))
			{
				var rel = Path.GetRelativePath(root, f).Replace('\\', '/');
				if (skip.Contains(rel)) continue;
				var src = File.ReadAllText(f);
				foreach (Match m in Regex.Matches(src, @"\.PostingRules\b"))
				{
					var stmt = src.Substring(m.Index, Math.Min(400, src.Length - m.Index));
					stmt = stmt[..(stmt.IndexOf(';') is var e && e > 0 ? e : stmt.Length)];
					readers.Add(rel);
					Assert.True(Regex.IsMatch(stmt, @"SourceType == ""Payroll"""), rel + " reads PostingRules without filtering SourceType");
				}
			}
			Assert.Equal(new[] { "BL/AccountingPostingService.cs", "BL/AccountingPostingService.cs", "BL/Hr/HrLoans.cs", "BL/PettyCashService.cs" }, readers.OrderBy(x => x));
		}

		[Fact]
		public void The_map_is_never_a_singleton()
		{
			// the class itself is never registered (a page assistant such as AccAccountMapPage may be): one per service instance
			var program = Src("Program.cs");
			Assert.DoesNotMatch(@"[<,]\s*(?:[\w.]+\.)?AccountMap\s*>", program);   // AddX<AccountMap> or AddX<IFoo, AccountMap>
			Assert.DoesNotContain("new AccountMap(", program);
			Assert.DoesNotContain("new CrossBuy.BL.AccountMap(", program);
			Assert.Contains("private readonly Dictionary<(int, AccountRole), AccountResolution> _cache", Src("BL", "AccountMap.cs"));
		}

		// TARGET's review: without an order, two rows would make the posting account whatever the engine returns first;
		// with the index, the losing side of a concurrent save must get a plain refusal, not a 500.
		[Fact]
		public void Reads_are_ordered_and_a_concurrent_save_is_refused_plainly()
		{
			var src = Src("BL", "AccountMap.cs");
			Assert.Equal(3, Regex.Matches(src, @"\.OrderBy\(r => r\.ID\)").Count);
			Assert.Equal(3, Regex.Matches(src, @"_db\.PostingRules\.(?!Add\(|Remove\()").Count);   // three reads of the map, each one ordered
			Assert.Matches(@"catch \(DbUpdateException ex\) when \(ex\.InnerException is Microsoft\.Data\.SqlClient\.SqlException \{ Number: 2601 or 2627 \}\)", src);
			Assert.Contains("\"Someone else changed this mapping at the same moment. Reload the page and check it again.\"", src);
		}

		[Fact]
		public void Slice_agrees_with_the_code_and_refuses_loudly()
		{
			var sql = Src("deploy", "sql", "accounting_item20_account_map_unique.sql");
			Assert.Contains("WHERE SourceType = N'" + AccountRoles.SourceType + "'", sql);
			Assert.Contains("ON dbo.PostingRules (CompanyID, SourceType, ComponentCode)", sql);
			var precount = sql.IndexOf("THROW 51786", StringComparison.Ordinal);
			Assert.True(precount > 0 && precount < sql.IndexOf("CREATE UNIQUE NONCLUSTERED INDEX", StringComparison.Ordinal), "the pre-count must refuse before the index is attempted");
			Assert.DoesNotMatch(@"(?im)^\s*(DELETE|UPDATE|DROP|MERGE|TRUNCATE)\b", sql);   // never dedups, never drops
			Assert.DoesNotContain("STRING_AGG(", sql);
			Assert.DoesNotContain("\r", sql);
		}

		[Fact]
		public void Screen_saves_with_confirmation_and_shows_the_refusal_under_the_picker()
		{
			var c = Src("Controllers", "AccountingController.AccountMap.cs");
			Assert.Matches(@"\[SessionValidation\]\[HttpPost\]\[ValidateAntiForgeryToken\]\s*\[AccPerm\(""manage""\)\]\s*public async Task<IActionResult> SaveAccountMap", c);
			var v = Src("Views", "Accounting", "AccountMap.cshtml").Replace("\r\n", "\n");
			Assert.Contains("data-cb-confirm", v);
			Assert.Contains("data-control=\"select2\"", v);
			Assert.Contains("accounts.Where(a => a.IsActive && a.TypeCode == r.Info.TypeCode && (a.IsPostable || a.Code == r.Info.DefaultCode) && !(r.Info.NoCash && cashIds.Contains(a.Id)))", v);   // no cash or bank account offered to a NoCash role
			var select = v.IndexOf("<select name=\"accountId\"", StringComparison.Ordinal);
			var error = v.IndexOf("data-am-error", StringComparison.Ordinal);
			Assert.True(select > 0 && error > select && error < v.IndexOf("</form>", select, StringComparison.Ordinal), "the refusal sits under the picker, inside its form");
			Assert.Contains("text-danger", v.Substring(error - 80, 80));
			Assert.DoesNotContain("confirm(", v);
			Assert.Contains("Action = \"AccountMap\", Controller = \"Accounting\"", Src("Models", "Menu", "MainMenu.cs"));
		}

		[Fact]
		public void Labels_exist_in_three_languages_without_tatweel()
		{
			var keys = AccountRoles.All.SelectMany(r => new[] { r.LabelKey, r.HintKey }).Concat(new[]
			{
				"Account mapping", "Control role", "Mapped", "Use the default account", "Save this account mapping?", "The account mapping was saved",
				"Choose an account from this company's chart", "Account {0} is not active", "Account {0} is not of the class this role needs",
				"This control role cannot move while account {0} carries a balance of {1}. Clear the balance first, or the subledger stops matching the ledger.",
				"No account: default code {0} is missing",
				"Someone else changed this mapping at the same moment. Reload the page and check it again.",
			}).ToList();
			foreach (var lang in new[] { "ar", "en", "fr" })
			{
				var resx = Src("Resources", $"SharedResources.{lang}.resx");
				var values = Regex.Matches(resx, "<data name=\"([^\"]*)\"[^>]*>\\s*<value>([^<]*)</value>")
					.GroupBy(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value)).ToDictionary(g => g.Key, g => System.Net.WebUtility.HtmlDecode(g.First().Groups[2].Value));
				foreach (var k in keys)
				{
					Assert.True(values.ContainsKey(k), $"{lang}: {k}");
					Assert.False(values[k].Contains((char)0x0640), $"{lang}: tatweel in {k}");
					foreach (Match ph in Regex.Matches(k, @"\{\d\}")) Assert.Contains(ph.Value, values[k]);
				}
			}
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
