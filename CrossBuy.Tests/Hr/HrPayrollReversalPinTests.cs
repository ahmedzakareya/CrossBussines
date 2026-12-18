using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests.Hr
{
	// ============================================================================================
	// §8 PHASE 0 item 3 (2026-12-19): a reversed payroll run's payslips and loan deductions are KEPT, marked ReversedAt.
	// So every read of either table must skip them, or a reversed month would still show payslips, still count in the
	// bank and insurance files and still reduce a loan. Pinned on the source: a new reader without the filter fails here.
	// ============================================================================================
	public class HrPayrollReversalPinTests
	{
		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !Directory.Exists(Path.Combine(d.FullName, "CrossBuy", "Controllers"))) d = d.Parent;
			Assert.NotNull(d);
			return Path.Combine(d!.FullName, "CrossBuy");
		}

		[Theory]
		[InlineData("Payslips")]
		[InlineData("EmployeeLoanDeductions")]
		public void Every_reader_skips_a_reversed_row(string table)
		{
			var root = Root();
			var skip = new[] { "Controllers/Api/DevSeedController.cs", "Models/Context/CrossDbContext.cs" };
			var readers = new List<string>();
			foreach (var f in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
				.Where(f => !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)))
			{
				var rel = Path.GetRelativePath(root, f).Replace('\\', '/');
				if (skip.Contains(rel)) continue;
				var src = File.ReadAllText(f);
				foreach (Match m in Regex.Matches(src, @"\." + table + @"\b(?!\.Add\()"))
				{
					var stmt = src.Substring(m.Index, Math.Min(600, src.Length - m.Index));
					stmt = stmt[..(stmt.IndexOf(';') is var e && e > 0 ? e : stmt.Length)];
					readers.Add(rel);
					Assert.True(stmt.Contains("ReversedAt == null"), $"{rel} reads {table} without skipping reversed rows: {stmt[..Math.Min(160, stmt.Length)]}");
				}
			}
			Assert.True(readers.Count >= (table == "Payslips" ? 20 : 4), $"only {readers.Count} readers of {table} found: the scan is broken");
		}

		[Fact]
		public void The_payroll_page_never_nests_a_form_in_a_form()
		{
			var v = File.ReadAllText(Path.Combine(Root(), "Views", "Accounting", "Payroll.cshtml"));
			var depth = 0;
			foreach (Match m in Regex.Matches(v, @"<form\b|</form>"))
			{
				depth += m.Value == "</form>" ? -1 : 1;
				Assert.InRange(depth, 0, 1);   // a browser drops a nested <form>, and its button submits the outer one
			}
			Assert.Equal(0, depth);
			Assert.Contains("form=\"prPostForm\"", v);
			Assert.Contains("<form id=\"prPostForm\" asp-action=\"PostPayroll\"", v);
		}
	}
}
