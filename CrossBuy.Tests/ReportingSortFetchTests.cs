using System.Globalization;
using CrossBuy.BL.Reporting;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// Reporting platform — a report sorted or banded on a HIDDEN field prints in order (no database).
	// The hospital chart summary printed its sections scrambled and under one heading: every document sorts on LineNo,
	// LineNo was hidden, so it was never fetched — every row's key was null and List.Sort is unstable. The engine now
	// fetches every sort key and every designed group band with the visible set, and the shaper's sort keeps the
	// source's order for rows its keys cannot tell apart.
	// ==========================================================================================
	public class ReportingSortFetchTests
	{
		private static ReportDefinition Definition() => new()
		{
			Code = "Test.SortFetch",
			Module = "Test",
			TitleAr = "اختبار",
			TitleEn = "Test",
			DataSourceKey = "Test.SortFetch",
			PermissionKey = "test.read",
			CategoryKey = "test",
			Tags = new[] { "test" },
			Columns = new[]
			{
				new ReportColumn { Key = "LineNo", TitleAr = "م", TitleEn = "#", Type = ReportFieldType.Integer, VisibleByDefault = false },
				new ReportColumn { Key = "Section", TitleAr = "القسم", TitleEn = "Section", VisibleByDefault = false, Groupable = true },
				new ReportColumn { Key = "Item", TitleAr = "البند", TitleEn = "Item" },
			},
			DefaultSorts = new[] { ReportSort.By("LineNo") },
		};

		[Fact]
		public void A_hidden_sort_key_and_a_designed_group_band_are_fetched_with_the_visible_set()
		{
			var d = Definition();
			var keys = ReportRequestedColumns.Resolve(d, Array.Empty<string>(), Array.Empty<ReportGrouping>(), d.DefaultSorts, new[] { "Section" })
				.Select(c => c.Key).ToList();
			Assert.Equal(new[] { "Item", "LineNo", "Section" }, keys);
		}

		[Fact]
		public void A_key_the_definition_does_not_declare_is_not_fetched()
		{
			var d = Definition();
			var keys = ReportRequestedColumns.Resolve(d, new[] { "Item" }, Array.Empty<ReportGrouping>(), new[] { ReportSort.By("NoSuchField") }, new[] { "", "Nope" })
				.Select(c => c.Key).ToList();
			Assert.Equal(new[] { "Item" }, keys);
		}

		[Fact]
		public void The_engine_resolves_its_fetch_through_the_one_resolver_with_sorts_and_band_keys()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			var engine = File.ReadAllText(Path.Combine(d!.FullName, "CrossBuy", "BL", "Reporting", "ReportEngine.cs"));
			Assert.Contains("ReportRequestedColumns.Resolve(definition, visibleColumns, groupings, sorts, bandKeys)", engine);
			Assert.DoesNotContain("private static IReadOnlyList<ReportColumn> ResolveRequestedColumns(", engine);   // one resolver, not two
		}

		[Fact]
		public void Rows_the_sort_keys_cannot_tell_apart_keep_the_order_the_source_wrote()
		{
			var d = Definition();
			// the fetch the bug produced: LineNo absent, so every key is null
			var builder = new ReportDataSetBuilder(d.Columns.Where(c => c.Key != "LineNo").ToList());
			var names = Enumerable.Range(1, 40).Select(i => "row " + i).ToList();
			foreach (var n in names) builder.AddRow(new Dictionary<string, object?> { ["Section"] = "S", ["Item"] = n });
			var result = new ReportDataShaper().Shape(d, builder.Build(), new ReportShapeRequest { Sorts = d.DefaultSorts }, CultureInfo.InvariantCulture);
			Assert.True(result.IsValid);
			Assert.Equal(names, result.View!.Rows.Select(r => (string?)r["Item"]).ToList());
		}

		[Fact]
		public void A_real_sort_key_still_sorts_and_ties_keep_the_written_order()
		{
			var d = Definition();
			var builder = new ReportDataSetBuilder(d.Columns);
			var input = new[] { (3, "c1"), (1, "a1"), (3, "c2"), (2, "b1"), (1, "a2") };
			foreach (var (n, item) in input) builder.AddRow(new Dictionary<string, object?> { ["LineNo"] = n, ["Section"] = "S", ["Item"] = item });
			var result = new ReportDataShaper().Shape(d, builder.Build(), new ReportShapeRequest { Sorts = d.DefaultSorts }, CultureInfo.InvariantCulture);
			Assert.Equal(new[] { "a1", "a2", "b1", "c1", "c2" }, result.View!.Rows.Select(r => (string?)r["Item"]).ToList());
		}
	}
}
