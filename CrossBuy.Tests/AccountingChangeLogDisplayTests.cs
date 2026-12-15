using System.Text.RegularExpressions;
using CrossBuy.BL;
using CrossBuy.Models.Context.Accounting;
using Xunit;
using static CrossBuy.BL.AccountingChangeLog;

namespace CrossBuy.Tests
{
	// Item 21 display fixes: a deleted record is one row, an id is shown as its name, the date filters are labelled and the
	// list always says how many rows it shows. DB-free: the rules are pure; the screens are read from the source.
	public class AccountingChangeLogDisplayTests
	{
		private static readonly Guid SaveA = Guid.NewGuid(), SaveB = Guid.NewGuid();

		private static AccountingFieldAudit Row(string op, string type, string id, string prop, string? oldV = null, string? newV = null, Guid? save = null)
			=> new() { Operation = op, EntityType = type, EntityId = id, Property = prop, OldValue = oldV, NewValue = newV, CorrelationId = save ?? SaveA, Source = "web" };

		[Theory]
		[InlineData("JournalEntryLine", "AccountId", RefKind.Account)]
		[InlineData("FixedAsset", "DepExpenseAccountId", RefKind.Account)]
		[InlineData("BankAccount", "GlAccountId", RefKind.Account)]
		[InlineData("Account", "ParentId", RefKind.Account)]
		[InlineData("CostCenter", "ParentId", RefKind.CostCenter)]
		[InlineData("FixedAsset", "BranchId", RefKind.Branch)]
		[InlineData("JournalEntry", "CurrencyId", RefKind.Currency)]
		[InlineData("AccountingSettings", "FunctionalCurrencyId", RefKind.Currency)]
		[InlineData("JournalEntryLine", "CostCenterId", RefKind.CostCenter)]
		[InlineData("JournalEntryLine", "ProjectId", RefKind.Project)]
		[InlineData("FixedAsset", "CustodianEmployeeId", RefKind.Employee)]
		public void A_reference_field_names_its_kind(string type, string prop, RefKind kind) => Assert.Equal(kind, RefOf(type, prop));

		[Theory]
		[InlineData("FiscalPeriod", "ParentId")]       // a parent of another kind is not guessed
		[InlineData("JournalEntry", "SourceId")]
		[InlineData("JournalEntry", "ReversedByEntryId")]
		[InlineData("FixedAsset", "AcquisitionJournalEntryId")]
		[InlineData("Account", "AccountTypeId")]
		[InlineData("JournalEntryLine", "Debit")]
		public void Any_other_field_stays_a_value(string type, string prop) => Assert.Null(RefOf(type, prop));

		[Fact]
		public void A_value_shows_its_name_in_the_screen_language_and_falls_back_to_arabic()
		{
			var row = Row("U", "FixedAsset", "1021", "BranchId", "3", "16");
			var page = new Page(new() { row }, 1, 1, new(), new() { ["Branch:16"] = ("الفرع الرئيسي", "Main branch"), ["Branch:3"] = ("فرع الجهراء", "") });
			Assert.Equal("الفرع الرئيسي", ValueName(page, row, "16", isAr: true));
			Assert.Equal("Main branch", ValueName(page, row, "16", isAr: false));
			Assert.Equal("فرع الجهراء", ValueName(page, row, "3", isAr: false));
			Assert.Null(ValueName(page, row, "99", isAr: true));                                   // unknown id: shown as recorded
			Assert.Null(ValueName(page, Row("U", "FixedAsset", "1021", "Name", "a", "b"), "a", true));
			Assert.Null(ValueName(page with { Values = null }, row, "16", true));
		}

		[Fact]
		public void A_deleted_record_from_one_save_is_one_row()
		{
			var rows = new List<AccountingFieldAudit>
			{
				Row("U", "JournalEntry", "16721", "Description", "a", "b"),
				Row("D", "JournalEntryLine", "501", "AccountId", "12"), Row("D", "JournalEntryLine", "501", "Debit", "10"),
				Row("D", "JournalEntryLine", "502", "AccountId", "13"), Row("D", "JournalEntryLine", "502", "Credit", "10"),
				Row("D", "JournalEntryLine", "502", "LineNo", "2", save: SaveB),                    // another save: its own row
				Row("D", "Account", "77", "Name", "x"),                                               // a one-field deletion stays plain
			};
			var g = Group(rows);
			Assert.Equal(new[] { 1, 2, 2, 1, 1 }, g.Select(x => x.Fields.Count));
			Assert.Equal(new[] { false, true, true, false, false }, g.Select(x => x.IsDeletion));
			Assert.Equal(rows.Count, g.Sum(x => x.Fields.Count));                                    // display only: nothing lost
			Assert.Same(rows[1], g[1].Head);
		}

		[Fact]
		public void Each_name_lookup_names_the_company_except_shared_currencies()
		{
			var src = Src("BL", "AccountingChangeLog.cs");
			var body = src[src.IndexOf("private static async Task<Dictionary<string, (string Ar, string En)>> ValuesAsync", StringComparison.Ordinal)..];
			body = body[..body.IndexOf("// ---- a deleted record", StringComparison.Ordinal)];
			foreach (var set in new[] { "Accounts", "CostCenters", "Projects", "Branches" })
				Assert.Matches(@"db\." + set + @"\.AsNoTracking\(\)\.Where\(\w => \w\.CompanyID == companyId && ids\.Contains", body);
			Assert.Matches(@"db\.Employee\.AsNoTracking\(\)\.Where\(e => e\.EmpCompanyID == companyId && ids\.Contains", body);
			Assert.Contains("db.Currencies.AsNoTracking().Where(c => ids.Contains(c.ID))", body);
			Assert.Equal(2, Regex.Matches(src, @"await ValuesAsync\(db, companyId, rows\)").Count);    // the list and the panel
		}

		[Fact]
		public void Rows_view_groups_and_names()
		{
			var v = Src("Views", "Accounting", "_ChangeLogRows.cshtml");
			Assert.Contains("AccountingChangeLog.Group(Model.Rows)", v);
			Assert.Contains("AccountingChangeLog.ValueName(Model, r, v, isAr)", v);
			Assert.Contains("data-bs-toggle=\"collapse\"", v);
			Assert.Contains("<tr class=\"collapse\" id=\"@gid\">", v);
		}

		[Fact]
		public void List_always_shows_its_count_and_labels_the_dates()
		{
			var v = Src("Views", "Accounting", "ChangeLog.cshtml").Replace("\r\n", "\n");
			var count = v.IndexOf("SR.GetString(\"Showing {0}–{1} of {2}\"", StringComparison.Ordinal);
			var buttons = v.IndexOf("@if (pages > 1)", StringComparison.Ordinal);
			Assert.True(count > 0 && buttons > count, "the count must sit outside the page-buttons condition");
			Assert.Contains("@if (Model.Total > 0)", v);
			Assert.Matches(@"<label for=""clFrom""[^>]*>@SR\[""From date""\]</label>\s*<input id=""clFrom"" type=""date"" name=""from""", v);
			Assert.Matches(@"<label for=""clTo""[^>]*>@SR\[""To date""\]</label>\s*<input id=""clTo"" type=""date"" name=""to""", v);
		}

		[Fact]
		public void New_labels_exist_in_three_languages_without_tatweel()
		{
			foreach (var lang in new[] { "ar", "en", "fr" })
			{
				var resx = Src("Resources", $"SharedResources.{lang}.resx");
				foreach (var key in new[] { "From date", "To date", "Showing {0}–{1} of {2}", "{0} fields" })
				{
					var m = Regex.Matches(resx, "<data name=\"([^\"]*)\"[^>]*>\\s*<value>([^<]*)</value>")
						.FirstOrDefault(x => System.Net.WebUtility.HtmlDecode(x.Groups[1].Value) == key);
					Assert.True(m != null, $"{lang}: {key} missing");
					Assert.False(m!.Groups[2].Value.Contains((char)0x0640), $"{lang}: tatweel in {key}");
					if (key.Contains("{0}")) Assert.Contains("{0}", m.Groups[2].Value);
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
