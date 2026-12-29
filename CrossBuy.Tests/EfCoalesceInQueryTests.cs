using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// EF Core 9.0.0's funcletizer folds "(id ?? 0)" inside a query to the nullable itself when it holds a value, and then
	// cannot build "x.ID != int?" - InvalidOperationException, a 500 on every EDIT of a record whose save checks a code is
	// not used by another row (order sets, CSSD sets, drug pairs, supply units, consent forms ... ; creating one worked,
	// so it went unseen). Inside a query the number is taken with GetValueOrDefault(), which becomes a plain int
	// parameter. No database: the source is read.
	// ==========================================================================================
	public class EfCoalesceInQueryTests
	{
		private static readonly Regex Coalesce = new(@"(=>|&&)[^;]*[!=]= \([A-Za-z_][A-Za-z_.]* \?\? -?[0-9]+\)", RegexOptions.Compiled);
		private static readonly Regex QueryCall = new(@"\.(Where|Any|AnyAsync|All|Count|CountAsync|First|FirstOrDefault|FirstOrDefaultAsync|Single|SingleOrDefault|SingleOrDefaultAsync|SumAsync|ExecuteUpdateAsync|ExecuteDeleteAsync)\(", RegexOptions.Compiled);

		[Fact]
		public void No_query_compares_a_column_with_a_coalesced_number()
		{
			var root = Root();
			var bad = new List<string>();
			foreach (var dir in new[] { "BL", "Controllers" })
				foreach (var f in Directory.EnumerateFiles(Path.Combine(root, "CrossBuy", dir), "*.cs", SearchOption.AllDirectories))
				{
					var lines = File.ReadAllLines(f);
					for (int i = 0; i < lines.Length; i++)
						if (Coalesce.IsMatch(lines[i]) && QueryCall.IsMatch(lines[i]))
							bad.Add(Path.GetRelativePath(root, f) + ":" + (i + 1));
				}
			Assert.True(bad.Count == 0, "a coalesce inside a query fails on EF Core 9.0.0 - use GetValueOrDefault(): " + string.Join(", ", bad));
			// the order-set save, the one the suggestions proof met, is one of the fixed sites
			var os = File.ReadAllText(Path.Combine(root, "CrossBuy", "BL", "Hospital", "HospitalOrderSetService.cs"));
			Assert.Contains("x.ID != input.Id.GetValueOrDefault()", os);
		}

		private static string Root()
		{
			for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
				if (File.Exists(Path.Combine(dir.FullName, "CrossBuy", "BL", "Hospital", "HospitalOrderSetService.cs"))) return dir.FullName;
			throw new DirectoryNotFoundException("CrossBuy/BL");
		}
	}
}
