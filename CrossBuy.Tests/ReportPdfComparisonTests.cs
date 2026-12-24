using System.Globalization;
using CrossBuy.BL.Reporting;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg31 — the PDF carries the comparison (no database). A designed report's summary card can compare with the
	// previous period; the engine fetches that window once and hands it over on the render context. The PDF
	// renderer copies its context field by field for the print page, and Comparison was the one field it left
	// out: the preview and the print page said "▲ 60.7% vs previous period", the PDF of the same run said
	// "no comparison". Now the PDF converts exactly the print page.
	// ==========================================================================================
	public class ReportPdfComparisonTests
	{
		private static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-US"), Ar = CultureInfo.GetCultureInfo("ar-KW");
		private static readonly DateTime Now = new(2026, 12, 25, 9, 0, 0);

		private sealed class Capture : IHtmlToPdfConverter
		{
			public string? Html;
			public string EngineName => "capture";
			public bool IsAvailable => true;
			public string? UnavailableReason => null;
			public Task<byte[]> ConvertAsync(string html, ReportPdfOptions options, CancellationToken cancellationToken = default) { Html = html; return Task.FromResult(new byte[] { 37, 80, 68, 70 }); }
		}

		// the Sales rows; `take` keeps the first n (the previous period's smaller window)
		private static ReportView Sales(CultureInfo c, int take = int.MaxValue)
		{
			var d = TestReportDefinitions.Sales();
			var b = new ReportDataSetBuilder(d.Columns.ToList());
			foreach (var r in TestReportDefinitions.Rows().Take(take)) b.AddRow(r);
			return new ReportDataShaper().Shape(d, b.Build(), new ReportShapeRequest(), c).View!;
		}

		private static ReportVisualLayout Card()
		{
			var layout = ReportVisualLayout.Blank();
			layout.Band(ReportBandKind.ReportHeader)!.Elements.Add(new ReportElement
			{
				Id = "revenue", Kind = ReportElementKind.Summary, FieldKey = "Amount", Aggregate = ReportAggregate.Sum,
				Compare = ReportComparison.PreviousPeriod, CompareHigherIsBetter = true,
				XMm = 2, YMm = 1, WidthMm = 150, HeightMm = 15,
			});
			return layout;
		}

		private static ReportRenderContext Ctx(ReportOutputFormat f, CultureInfo c, ReportComparisonData? cmp) => new()
		{
			View = Sales(c), Format = f, Culture = c, Title = "Sales", GeneratedAt = Now, Visual = Card(),
			PageSetup = ReportPageSetup.Default, Comparison = cmp,
		};

		// 130.55 now against 81.25 then (the first three rows): +60.7%
		private static ReportComparisonData Previous(CultureInfo c) => new()
		{
			From = new DateTime(2026, 4, 1), To = new DateTime(2026, 4, 30), Rows = Sales(c, take: 3).Rows,
		};

		private static async Task<string> PdfInput(ReportRenderContext ctx)
		{
			var conv = new Capture();
			await new PlaywrightPdfReportRenderer(new HtmlReportRenderer(new ReportVisualRenderer()), conv).RenderAsync(ctx);
			Assert.NotNull(conv.Html);
			return conv.Html!;
		}

		[Fact]
		public async Task The_pdf_shows_the_change_against_the_previous_period()
		{
			var html = await PdfInput(Ctx(ReportOutputFormat.Pdf, En, Previous(En)));
			Assert.Contains("60.7%", html);
			Assert.Contains("vs previous period", html);
			Assert.Contains("cbv-delta-good", html);
			Assert.DoesNotContain("no comparison", html);
		}

		[Fact]
		public async Task The_pdf_converts_exactly_the_print_page_of_the_same_run()
		{
			foreach (var c in new[] { En, Ar })
			{
				var print = new HtmlReportRenderer(new ReportVisualRenderer()).BuildPrintDocument(Ctx(ReportOutputFormat.PrintHtml, c, Previous(c)));
				Assert.Equal(print, await PdfInput(Ctx(ReportOutputFormat.Pdf, c, Previous(c))));
			}
		}

		[Fact]
		public async Task An_unavailable_comparison_says_its_reason_in_the_pdf()
		{
			const string why = "The previous period could not be read.";
			var html = await PdfInput(Ctx(ReportOutputFormat.Pdf, En, new ReportComparisonData { Unavailable = true, Reason = why }));
			Assert.Contains(why, html);
			Assert.DoesNotContain("vs previous period", html);
		}
	}
}
