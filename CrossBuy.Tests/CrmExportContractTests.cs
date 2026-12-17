using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests
{
	// CRM gaps §7 PHASE 1 item 6 — an export holds exactly what its list would show. A file leaves the system for good,
	// so every <X>Export action must read through the SAME scoped search as its <X>Data list (which carries the owner /
	// unit visibility), never the context directly. Pinned over every CRM controller partial, so a future export joins
	// the rule without being named here.
	public class CrmExportContractTests
	{
		private static string RepoRoot()
		{
			var env = Environment.GetEnvironmentVariable("CROSSBUY_REPO_ROOT");
			if (!string.IsNullOrWhiteSpace(env) && File.Exists(Path.Combine(env, "CrossBuy.sln"))) return env;
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CrossBuy.sln"))) dir = dir.Parent;
			Assert.NotNull(dir);
			return dir!.FullName;
		}

		/// action name → its body (up to the next action attribute or the end of the class).
		private static Dictionary<string, string> Actions()
		{
			var map = new Dictionary<string, string>();
			foreach (var f in Directory.GetFiles(Path.Combine(RepoRoot(), "CrossBuy", "Controllers"), "CrmController*.cs"))
			{
				var src = File.ReadAllText(f);
				var heads = Regex.Matches(src, @"Task<IActionResult>\s+(\w+)\s*\(");
				for (int i = 0; i < heads.Count; i++)
				{
					var start = heads[i].Index;
					var end = i + 1 < heads.Count ? heads[i + 1].Index : src.Length;
					map[heads[i].Groups[1].Value] = src[start..end];
				}
			}
			return map;
		}

		private static readonly Regex SearchCall = new(@"(?:_crm|Identity)\.(Search\w+Async)\(");

		[Fact]
		public void Every_export_reads_through_its_lists_scoped_search()
		{
			var actions = Actions();
			var exports = actions.Keys.Where(k => k.EndsWith("Export", StringComparison.Ordinal)).ToList();
			// the three this item added, and the four that were there
			foreach (var must in new[] { "AccountsExport", "ContactsExport", "TicketsExport", "LeadsExport", "OpportunitiesExport", "CampaignsExport", "ActivitiesExport" })
				Assert.Contains(must, exports);
			foreach (var x in exports)
			{
				var body = actions[x];
				Assert.DoesNotContain("_context.", body);
				Assert.Contains("await AuditExportAsync(\"", body);   // who exported which list, how many rows
				Assert.Contains("ResolveCompanyAsync()", body);
				var listName = x[..^"Export".Length] + "Data";
				Assert.True(actions.ContainsKey(listName), $"{x} has no {listName} list to agree with");
				var exportSearch = SearchCall.Match(body); var listSearch = SearchCall.Match(actions[listName]);
				Assert.True(exportSearch.Success, $"{x} does not read through a Search…Async");
				Assert.Equal(listSearch.Groups[1].Value, exportSearch.Groups[1].Value);
			}
		}

		[Fact]
		public void The_new_exports_carry_their_visibility()
		{
			var a = Actions();
			Assert.Contains("CrmOwnerScope.Visible(", a["AccountsExport"]);
			Assert.Contains("VisibleOwnerIdsAsync()", a["AccountsExport"]);
			Assert.Contains("await _access.VisibleOwnerIdsAsync()", a["ContactsExport"]);
			Assert.DoesNotContain("SearchContactsAsync(cid, null", a["ContactsExport"]);
		}

		[Fact]
		public void The_export_log_belongs_to_one_company()
		{
			// the CRM helper hands the history writer the REQUEST's context, never a company of its own
			var src = File.ReadAllText(Path.Combine(RepoRoot(), "CrossBuy", "Controllers", "CrmController.Import.cs"));
			var start = src.IndexOf("private async Task AuditExportAsync(", StringComparison.Ordinal);
			Assert.True(start >= 0, "the export audit helper is gone");
			var helper = src[start..src.IndexOf("[HttpGet]", start, StringComparison.Ordinal)];
			Assert.Contains("IBusinessContextAccessor>().TryGetCurrentAsync()", helper);
			Assert.Contains("if (bc == null) return;", helper);
			Assert.Matches(new Regex(@"RecordAsync\(new [\w.]*ReportRunRecord[\s\S]*?\}, bc\)"), helper);
			Assert.DoesNotMatch(new Regex(@"CompanyI[dD]\s*="), helper);

			// the writer stamps that company and refuses an unresolved one; every reader filters on it
			var hist = File.ReadAllText(Path.Combine(RepoRoot(), "CrossBuy", "BL", "Reporting", "ReportHistoryService.cs"));
			Assert.Contains("CompanyID = context.CompanyId,", hist);
			Assert.True(Regex.Matches(hist, @"if \(context\.CompanyId <= 0\) return").Count >= 4, "a read or the write lost its unresolved-company refusal");
			Assert.Contains("_db.ReportRuns.AsNoTracking().Where(r => r.CompanyID == context.CompanyId)", hist);
			Assert.Contains("r.Id == runId && r.CompanyID == context.CompanyId", hist);
			Assert.Equal(2, Regex.Matches(hist, @"_db\.ReportRuns\b(?!\.Add)").Count);   // the two filtered reads above are the only ones
		}

		[Fact]
		public void The_import_writes_only_with_the_edit_right()
		{
			var src = File.ReadAllText(Path.Combine(RepoRoot(), "CrossBuy", "Controllers", "CrmController.Import.cs"));
			foreach (var action in new[] { "LeadsImportUpload", "LeadsImportApply" })
				Assert.Matches(new Regex(@"\[HttpPost\]\[ValidateAntiForgeryToken\]\[CrmPerm\(""edit""\)\][^{]*?" + action), src);
		}
	}
}
