using System.Globalization;
using System.Text.RegularExpressions;
using CrossBuy.BL.Reporting;
using CrossBuy.Models.Context.Reporting;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// Reporting platform (no database) — two things the chart summary's re-print showed after c4a0a3f8:
	//
	// 1. A SHIPPED DESIGN CORRECTED AFTER ITS FIRST START never reached the template the product had already stored
	//    (the seed writes a platform template once), so the flag stayed red. RefreshPlatformTemplatesAsync publishes
	//    the corrected design as a new version — only of a version the product itself wrote and nobody touched, every
	//    old version kept, a company's own template never read. Pinned here by its rules and its source.
	// 2. A GROUP'S HEADING printed at the foot of a page with its first row on the next. It now keeps with its row.
	// ==========================================================================================
	public class ReportingTemplateRefreshTests
	{
		private static ReportDefinition ChartSummary() => new HospitalReportDefinitionProvider().GetDefinitions()
			.Single(d => d.Code == HospitalDocumentDatasetCodes.ChartSummary);

		private static string Src(string rel)
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			Assert.NotNull(d);
			return File.ReadAllText(Path.Combine(d!.FullName, rel));
		}

		private static string Hash(string s) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(s))).ToLowerInvariant();

		[Fact]
		public void The_same_shipped_design_built_twice_is_the_same_whatever_its_element_ids()
		{
			string a = ReportLibraryService.ShippedLayoutJson(ChartSummary()), b = ReportLibraryService.ShippedLayoutJson(ChartSummary());
			Assert.True(ReportLibraryService.SameShippedLayout(a, b));   // ids come from a counter; the design is the same, so no new version
		}

		[Fact]
		public void A_changed_style_or_a_new_element_is_a_changed_design()
		{
			var shipped = ReportLibraryService.ShippedLayoutJson(ChartSummary());
			var restyled = shipped.Replace("\"FieldKey\":\"FlagText\"", "\"FieldKey\":\"AlertText\"");
			Assert.NotEqual(shipped, restyled);
			Assert.False(ReportLibraryService.SameShippedLayout(restyled, shipped));
			Assert.False(ReportLibraryService.SameShippedLayout(shipped.Replace("\"ShowGrandTotals\":true", "\"ShowGrandTotals\":false"), shipped));
			Assert.True(ReportLibraryService.SameShippedLayout("not json", shipped));   // an unreadable stored layout is left alone
		}

		[Fact]
		public void A_version_written_by_an_older_model_is_the_same_design()
		{
			// 7bb4e8f7's first start: 83 of 108 untouched platform templates got a v2 because their v1 was written
			// before the layout model gained these element properties — now written at their defaults.
			var shipped = ReportLibraryService.ShippedLayoutJson(ChartSummary());
			var node = System.Text.Json.Nodes.JsonNode.Parse(shipped)!;
			var added = new[] { "Bilingual", "CanGrow", "Striped", "ShareOfTotal", "ShowGrandTotals", "ShowValues", "MaxCategories", "ChartKind", "Compare", "CompareHigherIsBetter", "Icon" };
			int removed = 0;
			void Strip(System.Text.Json.Nodes.JsonNode? n)
			{
				if (n is System.Text.Json.Nodes.JsonObject o)
				{
					if (o.ContainsKey("Kind") && o.ContainsKey("FieldKey") || o.ContainsKey("Kind") && o.ContainsKey("XMm"))
						foreach (var k in added)
						{
							// an older model wrote nothing for these, and reads them back at their defaults: a cell that
							// really grows (the summary's item and value) is a design the older model could not express
							if (k == "CanGrow" && o[k] is System.Text.Json.Nodes.JsonValue g && g.GetValue<bool>()) continue;
							if (o.Remove(k)) removed++;
						}
					foreach (var kv in o.ToList()) Strip(kv.Value);
				}
				else if (n is System.Text.Json.Nodes.JsonArray arr) foreach (var x in arr) Strip(x);
			}
			Strip(node);
			var older = node.ToJsonString();
			Assert.True(removed > 20, $"only {removed} properties stripped");
			Assert.NotEqual(shipped.Length, older.Length);
			Assert.True(ReportLibraryService.SameShippedLayout(older, shipped));   // no new version for an older serializer
			Assert.False(ReportLibraryService.SameShippedLayout(older.Replace("\"FieldKey\":\"AlertText\"", "\"FieldKey\":\"FlagText\""), shipped));   // a real change still is one
		}

		[Fact]
		public void Only_a_version_the_product_wrote_and_nobody_touched_is_refreshed()
		{
			var json = ReportLibraryService.ShippedLayoutJson(ChartSummary()); var h = Hash(json);
			Assert.True(ReportLibraryService.IsUntouchedShipped(ReportLibraryService.ShippedNote, null, null, null, json, h));
			Assert.True(ReportLibraryService.IsUntouchedShipped(ReportLibraryService.ShippedUpdateNote, null, null, null, json, h));
			Assert.False(ReportLibraryService.IsUntouchedShipped("My own design", null, null, null, json, h));        // an author's note
			Assert.False(ReportLibraryService.IsUntouchedShipped(ReportLibraryService.ShippedNote, 7, null, null, json, h));   // an author
			Assert.False(ReportLibraryService.IsUntouchedShipped(ReportLibraryService.ShippedNote, null, 7, null, json, h));   // an editor
			Assert.False(ReportLibraryService.IsUntouchedShipped(ReportLibraryService.ShippedNote, null, null, DateTime.Now, json, h));
			Assert.False(ReportLibraryService.IsUntouchedShipped(ReportLibraryService.ShippedNote, null, null, null, json + " ", h));   // bytes changed, hash not
			Assert.False(ReportLibraryService.IsUntouchedShipped(ReportLibraryService.ShippedNote, null, null, null, "", Hash("")));
		}

		[Fact]
		public void The_refresh_reads_only_platform_templates_keeps_every_version_and_runs_after_the_seed()
		{
			var s = Src("CrossBuy/BL/Reporting/ReportLibraryService.cs");
			int at = s.IndexOf("public async Task<IReadOnlyList<ReportTemplateRefresh>> RefreshPlatformTemplatesAsync(", StringComparison.Ordinal);
			Assert.True(at > 0);
			var body = s.Substring(at, s.IndexOf("public static bool IsUntouchedShipped(", at, StringComparison.Ordinal) - at);
			Assert.Contains("t.CompanyID == 0 && t.Scope == ReportTemplateScope.Platform", body);   // never a company's own
			Assert.Contains("IsUntouchedShipped(", body);
			Assert.Contains("SameShippedLayout(", body);
			Assert.Contains("ReportTemplateVersions.Add(", body);
			Assert.DoesNotContain("Remove(", body);            // every old version kept
			Assert.DoesNotContain(".LayoutJson = ", body);     // a version is added, never rewritten
			Assert.Contains("ChangeNote = ShippedNote,", s);   // the seed writes the note the refresh recognises
			Assert.Contains("var json = ShippedLayoutJson(definition);", s);   // one builder for the seed and the refresh

			var p = Src("CrossBuy/Program.cs");
			int seed = p.IndexOf("library.SyncPlatformTemplatesAsync()", StringComparison.Ordinal), refresh = p.IndexOf("library.RefreshPlatformTemplatesAsync()", StringComparison.Ordinal);
			Assert.True(seed > 0 && refresh > seed, "the refresh runs after the seed");
			Assert.Contains("given its corrected shipped design", p);   // one log line per refreshed template
		}

		// the stored state the chart summary was in: a v1 the product wrote, from an earlier design
		private static (ReportTemplate T, ReportTemplateVersion V) StaleShipped()
		{
			var old = ReportLibraryService.ShippedLayoutJson(ChartSummary()).Replace("\"FieldKey\":\"AlertText\"", "\"FieldKey\":\"FlagText\"");
			var tpl = new ReportTemplate { Id = 1145, CompanyID = 0, Scope = ReportTemplateScope.Platform, ReportCode = HospitalDocumentDatasetCodes.ChartSummary, Name = "x", CurrentVersionNo = 1, IsDefault = true };
			var v1 = new ReportTemplateVersion { Id = 1, CompanyID = 0, TemplateId = 1145, VersionNo = 1, LayoutJson = old, ContentHash = Hash(old), ChangeNote = ReportLibraryService.ShippedNote, IsPublished = true };
			return (tpl, v1);
		}

		private static readonly DateTime Now = new(2026, 12, 24, 20, 0, 0);

		[Fact]
		public void Two_runs_in_a_row_the_second_publishes_nothing()
		{
			var (tpl, v1) = StaleShipped();
			var v2 = ReportLibraryService.PlanShippedRefresh(ChartSummary(), tpl, v1, Now);
			Assert.NotNull(v2);
			Assert.Equal(2, v2!.VersionNo);
			Assert.Equal(1145, v2.TemplateId);
			Assert.Equal(0, v2.CompanyID);
			Assert.True(v2.IsPublished);
			Assert.Equal(ReportLibraryService.ShippedUpdateNote, v2.ChangeNote);
			Assert.Equal(Hash(v2.LayoutJson!), v2.ContentHash);
			Assert.Equal(Hash(v1.LayoutJson!), v1.ContentHash);   // the old version is not rewritten

			tpl.CurrentVersionNo = v2.VersionNo;   // what the first run stores
			Assert.Null(ReportLibraryService.PlanShippedRefresh(ChartSummary(), tpl, v2, Now));   // the second run: nothing
		}

		[Fact]
		public void A_template_rolled_back_or_changed_by_anyone_keeps_its_version()
		{
			var (tpl, v1) = StaleShipped();
			tpl.UpdatedAt = Now; tpl.updatedBy = 5;   // a rollback stamps the template: that is how an install keeps a version
			Assert.Null(ReportLibraryService.PlanShippedRefresh(ChartSummary(), tpl, v1, Now));
			(tpl, v1) = StaleShipped(); tpl.UpdatedAt = Now;   // stamped with no employee
			Assert.Null(ReportLibraryService.PlanShippedRefresh(ChartSummary(), tpl, v1, Now));
		}

		[Fact]
		public void A_company_template_or_a_fork_is_never_refreshed()
		{
			var (tpl, v1) = StaleShipped(); tpl.CompanyID = 1; tpl.Scope = ReportTemplateScope.Company; v1.CompanyID = 1;
			Assert.Null(ReportLibraryService.PlanShippedRefresh(ChartSummary(), tpl, v1, Now));
			(tpl, v1) = StaleShipped(); v1.ChangeNote = "Forked from template 1145 v1";   // a fork's version is not the product's
			Assert.Null(ReportLibraryService.PlanShippedRefresh(ChartSummary(), tpl, v1, Now));
			(tpl, v1) = StaleShipped(); v1.VersionNo = 2;   // not the current version
			Assert.Null(ReportLibraryService.PlanShippedRefresh(ChartSummary(), tpl, v1, Now));
		}

		[Fact]
		public void An_install_can_turn_the_refresh_off_without_a_deploy()
		{
			var p = Src("CrossBuy/Program.cs");
			int sw = p.IndexOf("app.Configuration.GetValue(\"Reporting:RefreshShippedTemplates\", true)", StringComparison.Ordinal);
			int call = p.IndexOf("library.RefreshPlatformTemplatesAsync()", StringComparison.Ordinal);
			Assert.True(sw > 0 && call > sw && call - sw < 200, "the switch guards the refresh, default on");
		}

		// ---- 2: a group's heading keeps with its first row ------------------------------------------------------

		private static string Render(ReportDefinition d, IReadOnlyList<int> sizes, Func<int, string>? item = null)
		{
			var builder = new ReportDataSetBuilder(d.Columns.ToList());
			int line = 0;
			for (int s = 0; s < sizes.Count; s++)
				for (int r = 0; r < sizes[s]; r++)
				{
					++line;
					builder.AddRow(new Dictionary<string, object?> { ["LineNo"] = line, ["SectionTitle"] = "Section " + (s + 1), ["Item"] = item?.Invoke(line) ?? $"item {s + 1}.{r + 1}" });
				}
			var shaped = new ReportDataShaper().Shape(d, builder.Build(), new ReportShapeRequest { Sorts = d.DefaultSorts }, CultureInfo.InvariantCulture);
			Assert.True(shaped.IsValid);
			return new ReportVisualRenderer().Render(new ReportVisualRenderContext
			{
				Layout = d.ShippedVisual!, Definition = d, Data = shaped.View!, ReportTitle = "Chart summary", Arabic = false,
				Now = new DateTime(2026, 12, 24, 19, 0, 0),
			});
		}

		[Fact]
		public void No_page_ends_on_a_group_heading()
		{
			var d = ChartSummary();
			int multiPage = 0;
			// slide every heading across the page foot: the first section grows a row at a time
			for (int first = 1; first <= 45; first++)
			{
				var html = Render(d, new[] { first, 1, 4, 1, 6, 2, 1, 3, 1, 2 });
				var pages = html.Split("<section class=\"cbv-page\">").Skip(1).ToList();
				if (pages.Count > 1) multiPage++;
				for (int p = 0; p < pages.Count; p++)
				{
					var bands = Regex.Matches(pages[p], "cbv-band cbv-band-(\\w+)").Select(m => m.Groups[1].Value)
						.Where(k => k is "groupheader" or "detail" or "groupfooter").ToList();
					if (bands.Count == 0) continue;
					Assert.True(bands[^1] != "groupheader", $"first section of {first} rows: page {p + 1} of {pages.Count} ends on a heading");
				}
			}
			Assert.True(multiPage >= 20, "the sizes must run over pages for the check to mean anything");
		}

		[Fact]
		public void The_heading_asks_for_room_for_its_first_row()
		{
			var r = Src("CrossBuy/BL/Reporting/ReportVisualRenderer.cs");
			Assert.Contains("if (unit.Kind == \"gh\" && ui + 1 < units.Count && units[ui + 1].Kind == \"d\")", r);
			Assert.Contains("if (used + fit > contentH - repeatH && current.Count > 0)", r);
		}

		// ---- 3: a long line grows its row ------------------------------------------------------------------------
		// The stay's diagnosis wrapped to a second line and lost it at the row's fixed edge. Item and Value grow now.

		private static List<(double Top, double Height)> DetailBands(string page) =>
			Regex.Matches(page, "cbv-band cbv-band-detail\" style=\"top:([0-9.]+)mm;height:([0-9.]+)mm")
				.Select(m => (double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture))).ToList();

		[Fact]
		public void A_long_item_grows_its_row_and_a_short_one_keeps_the_designed_height()
		{
			var d = ChartSummary();
			Assert.All(d.ShippedVisual!.Bands.Single(b => b.Kind == ReportBandKind.Detail).Elements.Where(e => e.FieldKey is "Item" or "Value"), e => Assert.True(e.CanGrow));
			double designed = d.ShippedVisual!.Bands.Single(b => b.Kind == ReportBandKind.Detail).HeightMm;
			const string Long = "احتشاء عضلة القلب الحاد مع ارتفاع ضغط الدم - قادم من الطوارئ بعد ألم في الصدر استمر ساعتين";
			var html = Render(d, new[] { 3 }, n => n == 2 ? Long : "short");
			var rows = DetailBands(html);
			Assert.Equal(3, rows.Count);
			Assert.Equal(designed, rows[0].Height, 3);
			Assert.True(rows[1].Height > designed + 3, $"the long row is {rows[1].Height}mm, designed {designed}mm");
			Assert.Equal(designed, rows[2].Height, 3);
			// and the row after it starts below it, not under it
			Assert.True(rows[2].Top >= rows[1].Top + rows[1].Height - 0.01);
			Assert.Contains("قادم من الطوارئ بعد ألم", html);
		}

		[Fact]
		public void Grown_rows_are_charged_by_the_page_break_so_no_row_runs_past_the_page()
		{
			var d = ChartSummary();
			const string Long = "احتشاء عضلة القلب الحاد مع ارتفاع ضغط الدم - قادم من الطوارئ بعد ألم في الصدر استمر ساعتين";
			var html = Render(d, new[] { 30, 4, 12 }, n => n % 2 == 0 ? Long : "short");
			var pages = html.Split("<section class=\"cbv-page\">").Skip(1).ToList();
			Assert.True(pages.Count >= 3, "the rows must run over pages for the check to mean anything");
			double contentH = ReportPaper.ContentHeightMm(d.ShippedVisual!.Page);
			foreach (var page in pages)
			{
				var rows = DetailBands(page);
				for (int i = 1; i < rows.Count; i++) Assert.True(rows[i].Top >= rows[i - 1].Top + rows[i - 1].Height - 0.01, "rows stack without overlap");
				Assert.All(rows, r => Assert.True(r.Top + r.Height <= contentH + 0.01, $"a row ends at {r.Top + r.Height}mm, the page holds {contentH}mm"));
			}
		}
	}
}
