using CrossBuy.BL.Reporting;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// REPORT STUDIO — a data source's notice (no database). A source may hand the reader a word with its rows (a hospital
	// paper for a file the reader may not open comes back empty with «لا يمكنك فتح هذا الملف»). The engine turns that
	// notice into exactly one Warning on a run that still succeeds, and the Viewer shows warnings in its strip. An export
	// carries no warnings: a refused paper downloads empty (an open item, «export carries no source notice»).
	// ==========================================================================================
	public class ReportSourceNoticeTests
	{
		private static ReportDataSet Set(string? notice) => new()
		{
			Columns = Array.Empty<ReportColumn>(), Rows = Array.Empty<ReportRow>(), TotalRowCount = 0, Notice = notice,
		};

		private static string Src(string rel)
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			Assert.NotNull(d);
			return File.ReadAllText(Path.Combine(d!.FullName, rel));
		}

		[Fact]
		public void A_data_set_with_a_notice_yields_exactly_one_source_notice_warning()
		{
			var d = Assert.Single(ReportEngine.SourceNotices(Set("You may not open this file")));
			Assert.Equal(ReportEngine.CodeSourceNotice, d.Code);
			Assert.Equal("source_notice", d.Code);
			Assert.Equal(ReportDiagnosticSeverity.Warning, d.Severity);
			Assert.Equal("You may not open this file", d.Message);
		}

		[Theory]
		[InlineData(null)]
		[InlineData("")]
		[InlineData("   ")]
		public void A_data_set_without_a_notice_yields_none(string? notice) =>
			Assert.Empty(ReportEngine.SourceNotices(Set(notice)));

		[Fact]
		public void The_builder_carries_the_notice_and_every_existing_call_says_nothing()
		{
			Assert.Equal("x", new ReportDataSetBuilder(Array.Empty<ReportColumn>()).Build(totalRowCount: 0, notice: "x").Notice);
			Assert.Null(new ReportDataSetBuilder(Array.Empty<ReportColumn>()).Build().Notice);
			Assert.Null(ReportDataSet.Empty(Array.Empty<ReportColumn>()).Notice);
		}

		[Fact]
		public void The_engine_adds_the_notice_after_the_fetch_and_before_shaping_and_the_viewer_shows_warnings()
		{
			var e = Src("CrossBuy/BL/Reporting/ReportEngine.cs");
			int fetch = e.IndexOf("data = await dataSource.FetchAsync(new ReportDataQuery", StringComparison.Ordinal),
				notice = e.IndexOf("diagnostics.AddRange(SourceNotices(data));", StringComparison.Ordinal),
				shape = e.IndexOf("var shaped = _shaper.Shape(definition, data, new ReportShapeRequest", StringComparison.Ordinal);
			Assert.True(fetch > 0 && notice > fetch && shape > notice, "fetch, then the source's notice, then shaping");
			Assert.Single(System.Text.RegularExpressions.Regex.Matches(e, @"SourceNotices\(data\)"));
			Assert.Contains(".Where(d => d.Severity == ReportDiagnosticSeverity.Warning)", Src("CrossBuy/BL/Reporting/ReportsCenterPresenter.cs"));
		}
	}
}
