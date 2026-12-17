using ClosedXML.Excel;
using CrossBuy.BL.CrmImport;
using Xunit;

namespace CrossBuy.Tests
{
	// CRM gaps §7 PHASE 1 item 6 — the lead import's checks and the export's visibility rule, pure (no database).
	// The SQL side of the export is proven on local DB2 in SqlServer/CrmExportVisibilityLocalDbTests.
	public class CrmImportRulesTests
	{
		private const int Rep = 31, Colleague = 32;

		// ---------------------------------------------------------------- visibility

		[Fact]
		public void The_one_row_rule_matches_the_lists()
		{
			var rep = new HashSet<int> { Rep };
			Assert.True(CrmOwnerScope.Sees(rep, Rep));
			Assert.False(CrmOwnerScope.Sees(rep, Colleague));
			Assert.True(CrmOwnerScope.Sees(rep, null));                     // unowned: visible to a permitted reader
			Assert.False(CrmOwnerScope.Sees(new HashSet<int>(), null));     // an empty scope is no access, even unowned
			Assert.True(CrmOwnerScope.Sees(null, Colleague));               // null scope: unrestricted
		}

		private sealed record Row(int Id, int? Owner);

		[Fact]
		public void An_export_drops_the_row_a_rep_cannot_see()
		{
			var rows = new[] { new Row(1, Rep), new Row(2, Colleague), new Row(3, null) };
			Assert.Equal(new[] { 1, 3 }, CrmOwnerScope.Visible(rows, r => r.Owner, new HashSet<int> { Rep }).Select(r => r.Id));
			Assert.Empty(CrmOwnerScope.Visible(rows, r => r.Owner, new HashSet<int>()));
			Assert.Equal(3, CrmOwnerScope.Visible(rows, r => r.Owner, null).Count);
		}

		// ---------------------------------------------------------------- rows

		private static ImportCells Cells(int row, string? name, string? phone = null, string? email = null, string? value = null, string? company = null)
		{
			var c = new string?[CrmLeadImport.Columns.Count];
			c[CrmLeadImport.ColName] = name; c[CrmLeadImport.ColPhone] = phone; c[CrmLeadImport.ColEmail] = email;
			c[CrmLeadImport.ColValue] = value; c[CrmLeadImport.ColCompany] = company;
			return new ImportCells(row, c);
		}

		private static readonly ImportExisting[] None = Array.Empty<ImportExisting>();

		[Fact]
		public void A_clean_row_passes_and_becomes_a_new_lead_owned_by_the_importer()
		{
			var rows = CrmLeadImport.Check(new[] { Cells(2, "سارة أحمد", "+965 6000 1234", "sara@example.com", "1,500.250", "Nova") }, None);
			var r = Assert.Single(rows);
			Assert.True(r.Ok, string.Join(" | ", r.Issues.Select(i => i.En)));
			var lead = CrmLeadImport.ToLead(r, 7);
			Assert.Equal(("سارة أحمد", "New", 7, 1500.25m, "Nova"), (lead.Name, lead.Status, lead.OwnerEmployeeId!.Value, lead.EstimatedValue, lead.Company));
			Assert.Equal(0, lead.CompanyID);   // the service's writer stamps the request's company, never the row
		}

		[Fact]
		public void Each_field_rule_refuses_its_own_row_with_a_reason()
		{
			var rows = CrmLeadImport.Check(new[]
			{
				Cells(2, null, "99001122"),                       // no name
				Cells(3, "Ali"),                                   // no phone and no email
				Cells(4, "Ali", "12"),                             // phone too short
				Cells(5, "Ali", null, "ali@@x"),                   // bad email
				Cells(6, "Ali", "99001133", null, "-5"),           // negative value
				Cells(7, new string('x', 201), "99001144"),        // too long
			}, None);
			Assert.All(rows, r => Assert.False(r.Ok));
			Assert.Contains(rows[0].Issues, i => i.En == "Name is required");
			Assert.Contains(rows[1].Issues, i => i.En.StartsWith("A phone or an email is needed"));
			Assert.Contains(rows[2].Issues, i => i.En.StartsWith("The phone number is not valid"));
			Assert.Contains(rows[3].Issues, i => i.En == "The email address is not valid");
			Assert.Contains(rows[4].Issues, i => i.En.StartsWith("The expected value"));
			Assert.Contains(rows[5].Issues, i => i.En == "Name is longer than 200 characters");
			Assert.All(rows.SelectMany(r => r.Issues), i => Assert.False(string.IsNullOrWhiteSpace(i.Ar)));   // both languages
		}

		// ---------------------------------------------------------------- duplicates (through Check, the path the service calls)

		[Fact]
		public void A_row_whose_phone_is_on_file_is_refused_naming_the_record()
		{
			var onFile = new[] { new ImportExisting("Contact", 40, "Huda Saleh", true, "+965 9900 1122", null) };
			var r = Assert.Single(CrmLeadImport.Check(new[] { Cells(2, "Someone else", "99001122") }, onFile));
			var issue = Assert.Single(r.Issues);
			Assert.Equal("Already on file: Contact \"Huda Saleh\" (No. 40)", issue.En);
			Assert.Contains("جهة اتصال", issue.Ar);
		}

		[Fact]
		public void A_record_the_importer_cannot_see_refuses_the_row_without_its_name()
		{
			var onFile = new[] { new ImportExisting("Lead", 9, "Secret Client", false, null, "VIP@Client.com") };
			var r = Assert.Single(CrmLeadImport.Check(new[] { Cells(2, "X", null, "vip@client.com") }, onFile));
			var issue = Assert.Single(r.Issues);
			Assert.Equal("Already on file in a lead you cannot see", issue.En);
			Assert.DoesNotContain("Secret", issue.En + issue.Ar);
		}

		[Fact]
		public void A_row_repeating_an_earlier_row_of_the_file_is_refused_and_the_first_kept()
		{
			var rows = CrmLeadImport.Check(new[]
			{
				Cells(2, "A", "+965 5000 7000", "a@x.com"),
				Cells(3, "B", "50007000"),
				Cells(4, "C", null, "A@X.COM"),
			}, None);
			Assert.True(rows[0].Ok);
			Assert.Equal("The same phone is on row 2 of the file", Assert.Single(rows[1].Issues).En);
			Assert.Equal("The same email is on row 2 of the file", Assert.Single(rows[2].Issues).En);
		}

		[Fact]
		public void A_shared_name_alone_never_refuses_a_row()
		{
			var onFile = new[] { new ImportExisting("Lead", 3, "Mohammad Ali", true, "99990000", "m@a.com") };
			var r = Assert.Single(CrmLeadImport.Check(new[] { Cells(2, "Mohammad Ali", "66665555") }, onFile));
			Assert.True(r.Ok);
		}

		[Fact]
		public void A_shared_company_domain_alone_is_not_a_duplicate()
		{
			var onFile = new[] { new ImportExisting("Account", 5, "Nova", true, null, "info@nova.com") };
			var r = Assert.Single(CrmLeadImport.Check(new[] { Cells(2, "Sales person", null, "sales@nova.com") }, onFile));
			Assert.True(r.Ok);
		}

		// ---------------------------------------------------------------- the file

		private static MemoryStream Book(IEnumerable<string?[]> body, bool english = true, string? firstHeading = null)
		{
			using var wb = new XLWorkbook();
			var ws = wb.AddWorksheet("Leads");
			for (int c = 0; c < CrmLeadImport.Columns.Count; c++) ws.Cell(1, c + 1).Value = english ? CrmLeadImport.Columns[c].En : CrmLeadImport.Columns[c].Ar;
			if (firstHeading != null) ws.Cell(1, 1).Value = firstHeading;
			int r = 2;
			foreach (var row in body) { for (int c = 0; c < row.Length; c++) ws.Cell(r, c + 1).Value = row[c]; r++; }
			var ms = new MemoryStream(); wb.SaveAs(ms); ms.Position = 0; return ms;
		}

		[Fact]
		public void The_template_reads_back_and_rows_parse_in_either_language()
		{
			using (var t = new MemoryStream(CrmLeadImport.Template(true))) Assert.Equal(CrmLeadImport.NoRows, CrmLeadImport.Parse(t).Refusal);
			using (var t = new MemoryStream(CrmLeadImport.Template(false))) Assert.Equal(CrmLeadImport.NoRows, CrmLeadImport.Parse(t).Refusal);
			using var ar = Book(new[] { new string?[] { "ليلى", null, null, "99887766" } }, english: false);
			var (rows, refusal) = CrmLeadImport.Parse(ar);
			Assert.Null(refusal);
			Assert.Equal((2, "ليلى", "99887766"), (rows![0].RowNo, rows[0].Cells[0], rows[0].Cells[CrmLeadImport.ColPhone]));
		}

		[Fact]
		public void A_file_that_is_not_the_template_or_over_the_row_cap_is_refused_whole()
		{
			using (var wrong = Book(new[] { new string?[] { "x" } }, firstHeading: "Customer")) Assert.Equal(CrmLeadImport.WrongHeaders, CrmLeadImport.Parse(wrong).Refusal);
			using (var junk = new MemoryStream(new byte[] { 1, 2, 3 })) Assert.Equal(CrmLeadImport.NotAWorkbook, CrmLeadImport.Parse(junk).Refusal);
			using var big = Book(Enumerable.Range(0, CrmLeadImport.MaxRows + 5).Select(i => new string?[] { "n" + i, null, null, (10000000 + i).ToString() }));
			var (rows, refusal) = CrmLeadImport.Parse(big);
			Assert.Null(rows);
			Assert.Equal($"The file has {CrmLeadImport.MaxRows + 5} rows; the limit is {CrmLeadImport.MaxRows} rows per import: split it into several files", refusal!.En);
			Assert.Equal("The file is 2.5 MB; the limit is 2 MB", CrmLeadImport.TooBig(2_500_000).En);
		}
	}
}
