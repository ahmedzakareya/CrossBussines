using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using CrossBuy.Models.Context.Hospital;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg104 - one practitioner row per employee. Linking a second practitioner row to an employee was accepted silently,
	// and every lookup from the signed-in employee to "my" practitioner took whichever row SQL returned first: a signer,
	// a printed requester or an EWS department could name the wrong doctor. The screen refuses the second link under the
	// employee field, every lookup goes through HospitalPractitionerOf.OfEmployee, and SQL-187 holds the rule for any writer.
	// ==========================================================================================
	public class HospitalSg104Tests
	{
		static string Root => TestSourceRoot.Find();
		static string Src(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root, "CrossBuy" }.Concat(p).ToArray()));

		static HospitalPractitioner P(int id, int company, int? employee, bool active = true) => new() { ID = id, CompanyId = company, EmployeeId = employee, IsActive = active };

		[Fact]
		public void An_employee_resolves_to_one_row_in_a_fixed_order()
		{
			var rows = new[] { P(9, 1, 20), P(4, 1, 20, active: false), P(7, 1, 20), P(3, 2, 20), P(5, 1, 19), P(6, 1, null) }.AsQueryable();
			Assert.Equal(new[] { 7, 9, 4 }, rows.OfEmployee(1, 20).Select(p => p.ID).ToArray());   // active first, then the oldest
			Assert.Equal(new[] { 7, 9 }, rows.OfEmployee(1, 20, activeOnly: true).Select(p => p.ID).ToArray());
			Assert.Equal(new[] { 3 }, rows.OfEmployee(2, 20).Select(p => p.ID).ToArray());   // another company's row is never mine
			Assert.Empty(rows.OfEmployee(1, null));   // no employee: no row, not the visiting doctors with no employee
			Assert.Empty(rows.OfEmployee(1, 21));
		}

		[Fact]
		public void Every_lookup_from_an_employee_to_a_practitioner_goes_through_the_helper()
		{
			// a statement that reads the practitioners table and compares its EmployeeId: only the helper may do it.
			// The restricted-file joins ask "is any row of mine on this visit", which no second row changes: named here.
			var allowed = new[] { Path.Combine("Models", "Context", "Hospital", "HospitalOutpatient.cs"), Path.Combine("BL", "Hospital", "HospitalRestrictedAccessService.cs") };
			var found = new System.Collections.Generic.List<string>();
			foreach (var dir in new[] { "BL", "Controllers", "Models", "Views" })
				foreach (var f in Directory.EnumerateFiles(Path.Combine(Root, "CrossBuy", dir), "*.*", SearchOption.AllDirectories).Where(f => f.EndsWith(".cs") || f.EndsWith(".cshtml")))
				{
					var rel = Path.GetRelativePath(Path.Combine(Root, "CrossBuy"), f);
					if (allowed.Contains(rel)) continue;
					var s = File.ReadAllText(f);
					foreach (Match m in Regex.Matches(s, @"\.(HospitalPractitioners|Set<HospitalPractitioner>\(\))"))
					{
						var end = s.IndexOf(';', m.Index); var stmt = end < 0 ? s[m.Index..] : s[m.Index..end];
						if (Regex.IsMatch(stmt, @"\bEmployeeId\s*==")) found.Add(rel + " @" + s[..m.Index].Count(c => c == '\n'));
					}
				}
			Assert.Empty(found);
			var h = Src("Models", "Context", "Hospital", "HospitalOutpatient.cs");
			Assert.Contains("OrderByDescending(p => p.IsActive).ThenBy(p => p.ID)", h);
			Assert.True(Regex.Matches(string.Join("\n", Directory.EnumerateFiles(Path.Combine(Root, "CrossBuy", "BL"), "*.cs", SearchOption.AllDirectories).Select(File.ReadAllText)), @"\.OfEmployee\(").Count >= 16);
		}

		[Fact]
		public void The_screen_refuses_a_second_link_under_the_employee_field()
		{
			var s = Src("BL", "Hospital", "HospitalOutpatientService.cs");
			var save = s[s.IndexOf("public async Task<HospitalResult> SavePractitionerAsync(", StringComparison.Ordinal)..];
			int check = save.IndexOf("LinkedElsewhereAsync(", StringComparison.Ordinal), write = save.IndexOf("SaveChangesAsync(", StringComparison.Ordinal);
			Assert.True(check > 0 && check < write, "the second link is refused before anything is written");
			Assert.Contains("HospitalResult.Fail(HospitalPractitionerRules.Linked, other)", save);
			Assert.Contains("catch (DbUpdateException) when (input.EmployeeId is not null)", save);   // two saves at once: the index decides, the screen says it
			Assert.Contains("if (await LinkedElsewhereAsync(ctx, input.EmployeeId, input.Id, ct) is not string raced) throw;", save);   // anything else is not swallowed
			Assert.Equal("This employee is already linked to practitioner {0}", HospitalPractitionerRules.Linked);
			var v = Src("Views", "Hospital", "PractitionerEdit.cshtml");
			Assert.Contains("'This employee is already linked to practitioner {0}': 'employeeId'", v);
			foreach (var l in new[] { "ar", "en", "fr" })
				Assert.Contains("<data name=\"This employee is already linked to practitioner {0}\"", Src("Resources", "HospitalResources." + l + ".resx"));
		}

		[Fact]
		public void The_index_is_declared_as_the_slice_creates_it_and_the_slice_refuses_an_existing_duplicate()
		{
			var model = HospitalSliceParity.Model(HospitalOutpatientModel.Configure);
			var ix = model.FindEntityType(typeof(HospitalPractitioner))!.GetIndexes().Single(i => i.GetDatabaseName() == "UX_HospitalPractitioners_Employee");
			Assert.True(ix.IsUnique);
			Assert.Equal(new[] { "CompanyId", "EmployeeId" }, ix.Properties.Select(p => p.Name).ToArray());
			Assert.Equal("[EmployeeId] IS NOT NULL", ix.GetFilter());
			var q = HospitalSliceParity.Slice("hospital_practitioner_employee.sql");
			Assert.Contains("CREATE UNIQUE INDEX UX_HospitalPractitioners_Employee ON dbo.HospitalPractitioners (CompanyId, EmployeeId) WHERE EmployeeId IS NOT NULL", q);
			Assert.Contains("HAVING COUNT(*) > 1", q);   // a duplicate stops the slice and is named; no row is chosen for a person
			Assert.Contains("THROW 53709", q); Assert.Contains("THROW 53710", q);
			Assert.DoesNotMatch(@"(?i)\b(UPDATE|INSERT\s+INTO|DELETE\s+FROM)\b", q);
		}

		[Fact]
		public void The_cardiology_card_fits_its_narrow_column()
		{
			// sg103 follow-up: in the settings' narrow column three side-by-side selects read "PRO..." and the header's
			// hint pushed the icon under the title. Each select takes the full width; the hint sits in the body.
			var v = Src("Views", "Hospital", "BillingSettings.cshtml");
			var card = v[v.IndexOf("data-cardio-charge", StringComparison.Ordinal)..];
			card = card[..card.IndexOf("SQL-178 (sg94b)", StringComparison.Ordinal)];
			Assert.DoesNotContain("col-md-4", card);
			Assert.Contains("<div class=\"col-12 fv-row\"><label class=\"fs-6 fw-semibold mb-2\">@label</label>", card);
			var header = card[..card.IndexOf("card-body", StringComparison.Ordinal)];
			Assert.DoesNotContain("Reporting a study adds this service", header);
		}
	}
}
