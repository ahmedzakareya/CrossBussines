using System.Text.Json;
using Xunit;

namespace CrossBuy.Tests
{
	// governance/registry/sql-slices.json: one number names one slice, and one slice has one number. Two tabs once
	// registered different slices under the same number (SQL-96). A compare-and-swap commit stops two writers racing;
	// it does not stop a merge bringing both entries in together. This test does.
	public class SqlSliceRegistryUniquenessTests
	{
		[Fact]
		public void Every_slice_id_and_every_slice_file_appears_once()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "governance", "registry", "sql-slices.json"))) d = d.Parent;
			Assert.NotNull(d);
			using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(d!.FullName, "governance", "registry", "sql-slices.json")));
			var slices = doc.RootElement.GetProperty("slices").EnumerateArray().ToList();
			Assert.NotEmpty(slices);

			var dupIds = slices.GroupBy(s => s.GetProperty("sliceId").GetString()).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
			Assert.True(dupIds.Count == 0, "sliceId used more than once: " + string.Join(", ", dupIds));

			var dupFiles = slices.GroupBy(s => s.GetProperty("slice").GetString()).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
			Assert.True(dupFiles.Count == 0, "slice file registered more than once: " + string.Join(", ", dupFiles));
		}
	}
}
