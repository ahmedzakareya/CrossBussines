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
			Assert.Contains("&& d.EntityType == type && d.EntityId == importId", s);   // sg53: the kind's own owner
			// apply: the check, then the platform's own authorized download, in that order
			var check = s.IndexOf("IsTheImportsDocumentAsync(ctx.CompanyId, kind, importId, docId, ct)", StringComparison.Ordinal);
			var open = s.IndexOf("_docs.OpenCurrentAsync(docId, ct)", StringComparison.Ordinal);
			Assert.True(check > 0 && open > check);
			// the list offers a file only when it is this company's import's
			Assert.Contains("d.CompanyID == ctx.CompanyId && d.EntityType == type", s);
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
			Assert.Contains("EntityType = EntityTypeOf(kind), EntityId = row.ID", s);   // the file is the import's, in the File Manager, under its kind's owner
		}

		[Fact]
		public void The_screen_and_its_two_posts_have_the_pharmacy_gate_and_the_confirm_names_the_file()
		{
			var c = Src("Controllers", "HospitalController.Snomed.cs");
			Assert.Contains("[HttpPost(\"Pharmacy/Snomed/Import\"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Pharmacy)]", c);
			Assert.Contains("[HttpPost(\"Pharmacy/Snomed/Import/{id:int}/Apply\"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Pharmacy)]", c);
			// sg53: the import's markup and behaviour are shared by its two screens (one partial, one script)
			var js = Src("wwwroot", "js", "hospital", "snomed-import.js");
			Assert.Contains("ask.replace('{0}', function () { return '\\u2068' + plan.file + '\\u2069'; }).replace('{1}', function () { return String(plan.added); }).replace('{2}', function () { return String(plan.changed); })", js);
			Assert.Contains("refuse(root, res, at)", js);   // a refusal in red where it was asked, never a toast
			Assert.DoesNotMatch(@"toastr\.(error|warning)|toast\('(error|warning)'", js);
			Assert.Contains("Url.Content(\"~/Documents/\" + d.ToString(inv) + \"/content\")", Src("Views", "Hospital", "_SnomedImport.cshtml"));   // the File Manager's own download
			var map = Src("Views", "Hospital", "SnomedMap.cshtml");
			Assert.Contains("<partial name=\"_SnomedImport\" model=\"@(new HospitalSnomedImportScreen(CrossBuy.Models.Context.Hospital.HospitalSnomedImportKind.Pairs, imports, Url.Action(\"SnomedImportPreview\")!, Url.Content(\"~/Hospital/Pharmacy/Snomed/Import/\")))\" />", map);
			Assert.Contains("<script src=\"~/js/hospital/snomed-import.js\" asp-append-version=\"true\"></script>", map);
			Assert.DoesNotContain("id=\"importModal\"", map);   // never a second copy of the modal
		}

		[Fact]
		public void The_assistant_says_how_many_imports_wait()
		{
			var w = CrossBuy.BL.Platform.Ai.Pages.SnomedMapPage.Waiting(3);
			Assert.Contains("3", w.Ar);
			Assert.Contains("3", w.En);
			Assert.Contains("HospitalSnomedImportService>(_sp).WaitingAsync(ctx, HospitalSnomedImportKind.Pairs, ct)", Src("BL", "Platform", "Ai", "Pages", "SnomedMapPage.cs"));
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

		// ---- sg53 (SQL-164): the diagnosis catalogue's file, through the same reading and the same flow ----

		private static readonly Dictionary<string, string?> Catalogue = new(StringComparer.OrdinalIgnoreCase)
		{
			["A00.9"] = null, ["A01.00"] = M2, ["A02.0"] = M3,
		};

		[Fact]
		public void A_diagnosis_file_skips_its_headings_by_the_second_cell_and_reads_codes_in_capitals()
		{
			var lines = HospitalSnomedImportRules.ParseDx("icd10,snomed\nA00.9," + A + "\na01.00," + M + "\n", out var tooMany);
			Assert.False(tooMany);
			Assert.Equal(new[] { 2, 3 }, lines.Select(l => l.Line));
			Assert.Equal(new[] { "A00.9", "A01.00" }, lines.Select(l => l.Icd10));
			Assert.All(lines, l => Assert.Null(l.Refusal));
			// an ICD-10 code has letters: a first line of data is never taken for headings
			Assert.Single(HospitalSnomedImportRules.ParseDx("A00.9;" + A, out _));
		}

		[Fact]
		public void A_diagnosis_line_is_refused_with_its_number_and_reason()
		{
			var lines = HospitalSnomedImportRules.ParseDx(string.Join("\n", "A00.9," + A, "A01.00", "A02.0,12345", "a00.9," + M, "\"A03.9," + A), out _);
			Assert.Equal(new string?[] { null, HospitalSnomedImportRules.DxTwoCells, HospitalSnomed.BadShape, HospitalSnomedImportRules.DxTwice, HospitalSnomedImportRules.Unclosed },
				lines.Select(l => l.Refusal));
			Assert.Equal(new[] { 1, 2, 3, 4, 5 }, lines.Select(l => l.Line));
		}

		[Fact]
		public void Against_the_catalogue_a_code_is_new_the_same_different_or_unknown()
		{
			var lines = HospitalSnomedImportRules.ParseDx(string.Join("\n", "A00.9," + A, "A01.00," + M2, "A02.0," + M, "Z99.9," + A), out _);
			var p = HospitalSnomedImportRules.ClassifyDx(lines, Catalogue);
			Assert.Equal((1, 1, 1, 1, 4), (p.Added, p.Changed, p.Unchanged, p.Refused, p.Total));
			Assert.Equal(HospitalSnomedImportRules.DxUnknown, p.Lines.Single(l => l.Icd10 == "Z99.9").Refusal);
			var c = Assert.Single(p.Changes);
			Assert.Equal(new HospitalSnomedDxChange(3, "A02.0", M3, M), c);   // what is recorded, and what the file would put
		}

		[Fact]
		public void Each_kind_has_its_own_file_owner_and_its_screens_gate()
		{
			Assert.Equal(new[] { "pairs", "dx" }, CrossBuy.Models.Context.Hospital.HospitalSnomedImportKind.All);
			Assert.Equal(CrossBuy.BL.Platform.EntityRegistry.HospitalSnomedImport, HospitalSnomedImportService.EntityTypeOf("pairs"));
			Assert.Equal(CrossBuy.BL.Platform.EntityRegistry.HospitalSnomedDxImport, HospitalSnomedImportService.EntityTypeOf("dx"));
			Assert.Equal(CrossBuy.BL.HospitalActions.Pharmacy, HospitalSnomedImportService.ActionOf("pairs"));
			Assert.Equal(CrossBuy.BL.HospitalActions.Manage, HospitalSnomedImportService.ActionOf("dx"));
			var s = Src("BL", "Hospital", "HospitalSnomedImportService.cs");
			Assert.Contains("_db.Set<HospitalSnomedImport>().Where(x => x.CompanyId == companyId && x.Kind == kind)", s);   // every read is of one kind
			Assert.Contains("CompanyId = ctx.CompanyId, Kind = kind, FileName = name", s);
		}

		[Fact]
		public void A_diagnosis_import_adds_replaces_only_when_asked_and_never_removes()
		{
			var s = Src("BL", "Hospital", "HospitalSnomedImportService.cs");
			Assert.Contains("if (row.SnomedCode == null || (replace && row.SnomedCode != l.Snomed)) row.SnomedCode = l.Snomed;", s);
			Assert.DoesNotContain("SnomedCode = null", s);
			Assert.Contains("int changed = replace ? plan.Changed : 0, unchanged = plan.Unchanged + (replace ? 0 : plan.Changed);", s);
			// the diagnoses already recorded keep the concept they were recorded with (3b)
			foreach (var held in new[] { "HospitalEncounterDiagnos", "HospitalDischargeDiagnos", "HospitalProblem" })
				Assert.DoesNotContain(held, s);
			// both applies claim the import once, inside their transaction
			Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(s, @"var won = await ClaimAsync\(ctx, kind, importId, docId, employeeId, nowUtc, ct\);").Count);
		}

		[Fact]
		public void The_diagnosis_screens_import_has_the_manage_gate_and_its_own_texts()
		{
			foreach (var n in new[] { "DiagnosisCodeImportPreview", "DiagnosisCodeImportApply" })
			{
				var m = typeof(CrossBuy.Controllers.HospitalController).GetMethod(n)!;
				var perm = (CrossBuy.Models.HospitalPermAttribute?)Attribute.GetCustomAttribute(m, typeof(CrossBuy.Models.HospitalPermAttribute));
				Assert.Equal(CrossBuy.BL.HospitalActions.Manage, perm!.PermissionAction);
			}
			var c = Src("Controllers", "HospitalController.DiagnosisCodes.cs");
			Assert.Contains("[HttpPost(\"Settings/DiagnosisCodes/Import\"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]", c);
			Assert.Contains("[HttpPost(\"Settings/DiagnosisCodes/Import/{id:int}/Apply\"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]", c);
			var v = Src("Views", "Hospital", "DiagnosisCodes.cshtml");
			Assert.Contains("<partial name=\"_SnomedImport\" model=\"@(new HospitalSnomedImportScreen(CrossBuy.Models.Context.Hospital.HospitalSnomedImportKind.Dx, imports, Url.Action(\"DiagnosisCodeImportPreview\")!, Url.Content(\"~/Hospital/Settings/DiagnosisCodes/Import/\")))\" />", v);
			Assert.Contains("data-import-open", v);
			var partial = Src("Views", "Hospital", "_SnomedImport.cshtml");
			Assert.Contains("data-option=\"@(dx ? \"replace\" : \"isTest\")\"", partial);
			Assert.Contains("@T[\"Replace the concepts already recorded\"]", partial);
			Assert.Contains("@T[\"Mark the new pairs as test rows\"]", partial);   // the pairs' screen keeps its test toggle
			Assert.Contains("dir=\"ltr\" style=\"text-align:start\">icd10,snomed<br />A00.9,9999991108", partial);
			var w = CrossBuy.BL.Platform.Ai.Pages.DiagnosisCodesPage.Waiting(2);
			Assert.Contains("2", w.Ar); Assert.Contains("2", w.En);
			Assert.Contains("WaitingAsync(ctx, HospitalSnomedImportKind.Dx, ct)", Src("BL", "Platform", "Ai", "Pages", "DiagnosisCodesPage.cs"));
		}

		[Fact]
		public void Every_language_has_the_diagnosis_import_texts()
		{
			foreach (var f in new[] { "HospitalResources.resx", "HospitalResources.en.resx", "HospitalResources.ar.resx", "HospitalResources.fr.resx" })
			{
				var x = System.Xml.Linq.XDocument.Parse(Src("Resources", f));
				string V(string k) => x.Root!.Elements("data").Single(d => (string?)d.Attribute("name") == k).Element("value")!.Value;
				var one = V("Apply the file {0} to the diagnosis codes: {1} new concepts? Concepts already recorded and refused lines are left out.");
				Assert.Contains("{0}", one); Assert.Contains("{1}", one);
				var two = V("Apply the file {0} to the diagnosis codes: {1} new concepts and {2} replaced? Refused lines are left out.");
				Assert.Contains("{0}", two); Assert.Contains("{1}", two); Assert.Contains("{2}", two);
				foreach (var k in new[] { HospitalSnomedImportRules.ChooseDxFile, HospitalSnomedImportRules.NoDxLines, HospitalSnomedImportRules.DxTwoCells,
					HospitalSnomedImportRules.DxTwice, HospitalSnomedImportRules.DxUnknown, "Recorded concept", "In the file", "Replace the concepts already recorded" })
					Assert.NotEmpty(V(k));
			}
		}
	}
}
