using CrossBuy.BL.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg50b — the SNOMED CT map's "falls under" pairs read from a CSV file (Primary 2026-12-25). DATABASE-FREE: the file's
	// lines and outcomes are pure; the service's database steps are pinned in its text. The codes are MADE UP for the test,
	// with a valid check digit (9999999x namespace): no real concept id.
	// ==========================================================================================
	public class HospitalSnomedImportTests
	{
		private const string A = "9999991108", M = "9999992100", M2 = "9999993106", M3 = "9999994104";

		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return d!.FullName;
		}
		private static string Src(params string[] parts) => File.ReadAllText(Path.Combine(new[] { Root(), "CrossBuy" }.Concat(parts).ToArray()));

		// ---- the shared splitter: the claim sheet's headings read exactly as before (Primary's condition 2) ----

		[Theory]
		[InlineData("A,B,C", ",", new[] { "A", "B", "C" })]
		[InlineData("A;\"x;y\";C", ";", new[] { "A", "x;y", "C" })]
		[InlineData("\uFEFF\n\n  h1\th2 \t\"q\"\"t\"", "TAB", new[] { "h1", "h2", "q\"t" })]
		[InlineData("a,b;c", ";", new[] { "a,b", "c" })]   // a tie goes to the earlier of TAB, ";" and ","
		[InlineData("", "TAB", new[] { "" })]
		[InlineData("\"open,x", ",", new[] { "open,x" })]
		public void The_claim_sheet_headings_split_as_they_did(string text, string delimiter, string[] headers)
		{
			var (h, d) = HospitalClaimSheets.CsvHeaders(text);
			Assert.Equal(delimiter, d);
			Assert.Equal(headers, h);
		}

		[Fact]
		public void A_quote_left_open_is_told()
		{
			HospitalCsv.Cells("a,\"b,c", ',', out var open);
			Assert.True(open);
			Assert.Equal(new[] { "a", "b,c" }, HospitalCsv.Cells("a,\"b,c", ',', out _));
			HospitalCsv.Cells("a,\"b\",c", ',', out var closed);
			Assert.False(closed);
			Assert.Equal(new[] { "x", "y", "z" }, HospitalCsv.Lines("\uFEFFx\r\ny\rz"));
		}

		// ---- the file's lines ----

		[Fact]
		public void Every_line_is_checked_as_the_form_checks_a_pair_and_keeps_its_number()
		{
			var text = string.Join("\r\n",
				"allergen,member,term",                 // 1: headings, skipped
				A + "," + M + ",Amoxicillin",           // 2
				"",                                     // 3: blank, skipped
				A + "," + M + ",Again",                 // 4: twice
				A + "," + A,                            // 5: itself
				"12345," + M,                           // 6: not a concept's shape
				A,                                      // 7: one code
				"9999991109," + M2,                     // 8: the check digit fails
				"\"" + M2 + "," + M3,                   // 9: a quote never closed
				A + "," + M2 + ",\"Amox, long\"",       // 10: a quoted comma in the term
				A + "," + M3 + "," + new string('t', 201), // 11: term too long
				"9999995119," + M);                     // 12: a description id, not a concept
			var lines = HospitalSnomedImportRules.Parse(text, out var tooMany);
			Assert.False(tooMany);
			Assert.Equal(new[] { 2, 4, 5, 6, 7, 8, 9, 10, 11, 12 }, lines.Select(l => l.Line));
			string? Why(int n) => lines.Single(l => l.Line == n).Refusal;
			Assert.Null(Why(2));
			Assert.Equal(HospitalSnomedImportRules.Twice, Why(4));
			Assert.Equal(HospitalSnomedMapService.SamePair, Why(5));
			Assert.Equal(HospitalSnomed.BadShape, Why(6));
			Assert.Equal(HospitalSnomedImportRules.TwoCodes, Why(7));
			Assert.Equal(HospitalSnomed.BadCheck, Why(8));
			Assert.Equal(HospitalSnomedImportRules.Unclosed, Why(9));
			Assert.Null(Why(10));
			Assert.Equal("Amox, long", lines.Single(l => l.Line == 10).Term);
			Assert.Equal(HospitalSnomedMapService.TermTooLong, Why(11));
			Assert.Equal(HospitalSnomed.NotConcept, Why(12));
		}

		[Fact]
		public void A_first_line_of_numbers_is_a_pair_and_a_semicolon_file_reads_too()
		{
			var lines = HospitalSnomedImportRules.Parse(A + ";" + M + ";Amox\n" + A + ";" + M2, out _);
			Assert.Equal(2, lines.Count);
			Assert.All(lines, l => Assert.Null(l.Refusal));
			Assert.Equal("Amox", lines[0].Term);
			Assert.Null(lines[1].Term);
		}

		[Fact]
		public void More_than_the_most_lines_is_refused_whole()
		{
			var text = string.Join("\n", Enumerable.Repeat(A + "," + M, HospitalSnomedImportRules.MaxLines + 1));
			Assert.Empty(HospitalSnomedImportRules.Parse(text, out var tooMany));
			Assert.True(tooMany);
			HospitalSnomedImportRules.Parse(string.Join("\n", Enumerable.Repeat(A + "," + M, HospitalSnomedImportRules.MaxLines)), out var fits);
			Assert.False(fits);
		}

		[Fact]
		public void The_four_outcomes_add_up_and_a_blank_term_keeps_the_recorded_one()
		{
			var lines = HospitalSnomedImportRules.Parse(string.Join("\n", A + "," + M, A + "," + M2 + ",New term", A + "," + M3 + ",Same", "1," + M), out _);
			var map = new Dictionary<(string, string), string?> { [(A, M)] = "Recorded", [(A, M2)] = "Old term", [(A, M3)] = "Same" };
			var p = HospitalSnomedImportRules.Classify(lines, map);
			Assert.Equal((0, 1, 2, 1), (p.Added, p.Changed, p.Unchanged, p.Refused));
			Assert.Equal(4, p.Total);
			var fresh = HospitalSnomedImportRules.Classify(lines, new Dictionary<(string, string), string?>());
			Assert.Equal((3, 0, 0, 1), (fresh.Added, fresh.Changed, fresh.Unchanged, fresh.Refused));
		}

		[Theory]
		[InlineData("pairs.csv", true)]
		[InlineData("PAIRS.TXT", true)]
		[InlineData("pairs.xlsx", false)]
		[InlineData("pairs", false)]
		public void Only_a_csv_or_text_file_is_read(string name, bool ok) => Assert.Equal(ok, HospitalSnomedImportRules.IsCsvName(name));

		// ---- the service's database steps (Primary's conditions 3, 4, 5) ----

		[Fact]
		public void Every_read_of_the_file_checks_it_is_this_companys_and_this_imports()
		{
			var s = Src("BL", "Hospital", "HospitalSnomedImportService.cs");
			Assert.Contains("d.Id == documentId && d.CompanyID == companyId", s);
			Assert.Contains("d.EntityType == EntityRegistry.HospitalSnomedImport && d.EntityId == importId", s);
			// apply: the check, then the platform's own authorized download, in that order
			var check = s.IndexOf("IsTheImportsDocumentAsync(ctx.CompanyId, importId, docId, ct)", StringComparison.Ordinal);
			var open = s.IndexOf("_docs.OpenCurrentAsync(docId, ct)", StringComparison.Ordinal);
			Assert.True(check > 0 && open > check);
			// the list offers a file only when it is this company's import's
			Assert.Contains("d.CompanyID == ctx.CompanyId && d.EntityType == EntityRegistry.HospitalSnomedImport", s);
			Assert.Contains("theirs.Contains((d, x.ID))", s);
			Assert.DoesNotContain("FromSql", s);
			Assert.DoesNotContain("ExecuteSql", s);
		}

		[Fact]
		public void An_import_is_applied_once()
		{
			var s = Src("BL", "Hospital", "HospitalSnomedImportService.cs");
			Assert.Contains("x.ID == importId && x.AppliedAt == null && x.DocumentId == docId", s);
			Assert.Contains("if (won == 0) { await tx.RollbackAsync(ct); return (HospitalResult.FailAt(\"import\", HospitalSnomedImportRules.AlreadyApplied), null); }", s);
			var tx = s.IndexOf("BeginTransactionAsync", StringComparison.Ordinal);
			Assert.True(tx > 0 && tx < s.IndexOf("x.AppliedAt == null && x.DocumentId == docId", StringComparison.Ordinal));
			Assert.Contains("await tx.CommitAsync(ct);", s);
			Assert.Contains("EntityType = EntityRegistry.HospitalSnomedImport, EntityId = row.ID", s);   // the file is the import's, in the File Manager
		}

		[Fact]
		public void The_screen_and_its_two_posts_have_the_pharmacy_gate_and_the_confirm_names_the_file()
		{
			var c = Src("Controllers", "HospitalController.Snomed.cs");
			Assert.Contains("[HttpPost(\"Pharmacy/Snomed/Import\"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Pharmacy)]", c);
			Assert.Contains("[HttpPost(\"Pharmacy/Snomed/Import/{id:int}/Apply\"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Pharmacy)]", c);
			var v = Src("Views", "Hospital", "SnomedMap.cshtml");
			Assert.Contains("W.askApply.replace('{0}', '\\u2068' + plan.file + '\\u2069').replace('{1}', plan.added).replace('{2}', plan.changed)", v);
			Assert.Contains("refuse(root, res, at)", v);   // a refusal in red where it was asked, never a toast
			Assert.Contains("Url.Content(\"~/Documents/\" + d.ToString(inv) + \"/content\")", v);   // the File Manager's own download
		}

		[Fact]
		public void The_assistant_says_how_many_imports_wait()
		{
			var w = CrossBuy.BL.Platform.Ai.Pages.SnomedMapPage.Waiting(3);
			Assert.Contains("3", w.Ar);
			Assert.Contains("3", w.En);
			Assert.Contains("HospitalSnomedImportService>(_sp).WaitingAsync(ctx, ct)", Src("BL", "Platform", "Ai", "Pages", "SnomedMapPage.cs"));
		}

		[Fact]
		public void Every_language_has_the_confirm_with_its_three_values()
		{
			const string key = "Apply the file {0} to the map: {1} new pairs and {2} changed terms? Refused lines are left out.";
			foreach (var f in new[] { "HospitalResources.resx", "HospitalResources.en.resx", "HospitalResources.ar.resx", "HospitalResources.fr.resx" })
			{
				var x = System.Xml.Linq.XDocument.Parse(Src("Resources", f));
				var val = x.Root!.Elements("data").Single(d => (string?)d.Attribute("name") == key).Element("value")!.Value;
				Assert.Contains("{0}", val); Assert.Contains("{1}", val); Assert.Contains("{2}", val);
				foreach (var k in new[] { HospitalSnomedImportRules.Twice, HospitalSnomedImportRules.TwoCodes, HospitalSnomedImportRules.Unclosed, HospitalSnomedImportRules.AlreadyApplied, HospitalSnomedImportRules.FileGone })
					Assert.Single(x.Root!.Elements("data"), d => (string?)d.Attribute("name") == k);
			}
		}
	}
}
