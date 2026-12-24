using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Reporting;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg30 — an export carries the source's notice (no database). A data source may say something about a run - a
	// refused hospital paper says «لا يمكنك فتح هذا الملف» (sg24) - and until now only the Viewer's warning strip
	// showed it: the PDF, the print page, the workbook and the CSV of a refused paper were silent empty files. Now
	// every format carries the text once, in its place; without a notice every output is exactly what it was.
	// ==========================================================================================
	public class ReportExportNoticeTests
	{
		private static readonly CultureInfo Ar = CultureInfo.GetCultureInfo("ar-KW"), En = CultureInfo.GetCultureInfo("en-US");
		private static readonly DateTime Now = new(2026, 12, 25, 9, 0, 0);
		private const string Refused = "لا يمكنك فتح هذا الملف";

		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			Assert.NotNull(d);
			return d!.FullName;
		}
		private static string Src(string rel) => File.ReadAllText(Path.Combine(Root(), rel));

		// a refused paper: the definition's columns, no rows (sg24's RefusalAsync builds exactly this)
		private static ReportView Empty(ReportDefinition d, CultureInfo c)
		{
			var shaped = new ReportDataShaper().Shape(d, new ReportDataSetBuilder(d.Columns.ToList()).Build(totalRowCount: 0), new ReportShapeRequest(), c);
			Assert.True(shaped.IsValid);
			return shaped.View!;
		}

		private static ReportView Sales(CultureInfo c)
		{
			var d = TestReportDefinitions.Sales();
			var b = new ReportDataSetBuilder(d.Columns.ToList());
			foreach (var r in TestReportDefinitions.Rows()) b.AddRow(r);
			return new ReportDataShaper().Shape(d, b.Build(), new ReportShapeRequest(), c).View!;
		}

		private static ReportRenderContext Ctx(ReportView v, ReportOutputFormat f, CultureInfo c, string? notice, bool unset = false,
			ReportVisualLayout? visual = null, bool preview = false, ReportPageSetup? page = null)
		{
			var ctx = new ReportRenderContext
			{
				View = v, Format = f, Culture = c, Title = "ملخص الخروج", GeneratedAt = Now, Visual = visual, IsPreview = preview,
				PageSetup = page ?? ReportPageSetup.Default,
			};
			return unset ? ctx : new ReportRenderContext
			{
				View = ctx.View, Format = ctx.Format, Culture = ctx.Culture, Title = ctx.Title, GeneratedAt = ctx.GeneratedAt,
				Visual = ctx.Visual, IsPreview = ctx.IsPreview, PageSetup = ctx.PageSetup, Notice = notice,
			};
		}

		private static int Count(string s, string part) { int n = 0, i = 0; while ((i = s.IndexOf(part, i, StringComparison.Ordinal)) >= 0) { n++; i += part.Length; } return n; }

		private static ReportDefinition Chart() => new HospitalReportDefinitionProvider().GetDefinitions().Single(d => d.Code == HospitalDocumentDatasetCodes.ChartSummary);

		[Fact]
		public void Blank_is_no_notice()
		{
			Assert.Null(ReportNotice.Clean(null));
			Assert.Null(ReportNotice.Clean("   "));
			Assert.Equal(Refused, ReportNotice.Clean("  " + Refused + "\n"));
		}

		[Fact]
		public async Task The_csv_says_it_on_its_first_line_and_is_unchanged_without_it()
		{
			var v = Empty(TestReportDefinitions.Sales(), Ar);
			var text = (await new CsvReportExporter().ExportAsync(Ctx(v, ReportOutputFormat.Csv, Ar, Refused))).AsText().TrimStart('\uFEFF');
			var lines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
			Assert.Equal(Refused, lines[0].Trim('"'));
			Assert.Equal(1, Count(text, Refused));
			Assert.Contains(v.Columns[0].TitleAr, lines[1]);
			// without a notice: the same bytes as a context that never had the property, blank or not
			var full = Sales(Ar);
			var unset = (await new CsvReportExporter().ExportAsync(Ctx(full, ReportOutputFormat.Csv, Ar, null, unset: true))).Content;
			Assert.Equal(unset, (await new CsvReportExporter().ExportAsync(Ctx(full, ReportOutputFormat.Csv, Ar, null))).Content);
			Assert.Equal(unset, (await new CsvReportExporter().ExportAsync(Ctx(full, ReportOutputFormat.Csv, Ar, "  "))).Content);
		}

		[Fact]
		public async Task The_workbook_says_it_on_its_title_line()
		{
			var bytes = (await new ExcelReportExporter().ExportAsync(Ctx(Empty(TestReportDefinitions.Sales(), En), ReportOutputFormat.Xlsx, En, Refused))).Content;
			using var wb = new XLWorkbook(new MemoryStream(bytes));
			var cells = wb.Worksheets.First().CellsUsed().Select(c => c.GetString()).ToList();
			Assert.Single(cells, c => c.Contains(Refused));
			var title = cells.Single(c => c.Contains(Refused));
			Assert.StartsWith("ملخص الخروج", title);
			// without a notice the title line has no extra part
			var plain = (await new ExcelReportExporter().ExportAsync(Ctx(Sales(En), ReportOutputFormat.Xlsx, En, "  "))).Content;
			using var wb2 = new XLWorkbook(new MemoryStream(plain));
			Assert.DoesNotContain(wb2.Worksheets.First().CellsUsed(), c => c.GetString().Contains(Refused));
		}

		[Fact]
		public async Task The_table_paper_carries_one_banner_even_with_its_header_hidden()
		{
			var html = new HtmlReportRenderer();
			var v = Empty(TestReportDefinitions.Sales(), Ar);
			foreach (var page in new[] { ReportPageSetup.Default, new ReportPageSetup { ShowHeader = false } })
			{
				var doc = html.BuildPrintDocument(Ctx(v, ReportOutputFormat.PrintHtml, Ar, Refused, page: page));
				Assert.Equal(1, Count(doc, "cbrep-notice-source"));
				Assert.Equal(1, Count(doc, Refused));
			}
			var frag = (await html.RenderAsync(Ctx(v, ReportOutputFormat.Html, Ar, Refused, preview: true))).AsText();
			Assert.Equal(1, Count(frag, "cbrep-notice-source"));
			// without a notice: identical to a context that never had the property, blank or not
			var full = Sales(Ar);
			var unset = html.BuildPrintDocument(Ctx(full, ReportOutputFormat.PrintHtml, Ar, null, unset: true));
			Assert.Equal(unset, html.BuildPrintDocument(Ctx(full, ReportOutputFormat.PrintHtml, Ar, " ")));
			Assert.DoesNotContain("cbrep-notice-source", unset);
		}

		[Fact]
		public async Task The_designed_paper_says_it_in_the_preview_and_on_the_printed_sheet()
		{
			var d = Chart();
			var v = Empty(d, En);
			var html = new HtmlReportRenderer(new ReportVisualRenderer());
			var screen = (await html.RenderAsync(Ctx(v, ReportOutputFormat.Html, En, Refused, visual: d.ShippedVisual, preview: true))).AsText();
			Assert.Equal(1, Count(screen, "cbrep-notice-source"));
			// the printed sheet: the first page's margin sentence is the source's, ahead of "preview"
			var print = html.BuildPrintDocument(Ctx(v, ReportOutputFormat.PrintHtml, En, Refused, visual: d.ShippedVisual, preview: true));
			Assert.Contains(Refused, print);
			Assert.DoesNotContain("Preview — not the final document", print);
			var unset = html.BuildPrintDocument(Ctx(v, ReportOutputFormat.PrintHtml, En, null, unset: true, visual: d.ShippedVisual));
			Assert.Equal(unset, html.BuildPrintDocument(Ctx(v, ReportOutputFormat.PrintHtml, En, "", visual: d.ShippedVisual)));
			Assert.DoesNotContain(Refused, unset);
		}

		private sealed class Capture : IHtmlToPdfConverter
		{
			public string? Html;
			public string EngineName => "capture";
			public bool IsAvailable => true;
			public string? UnavailableReason => null;
			public Task<byte[]> ConvertAsync(string html, ReportPdfOptions options, CancellationToken cancellationToken = default) { Html = html; return Task.FromResult(new byte[] { 37, 80, 68, 70 }); }
		}

		[Fact]
		public async Task The_pdf_converts_the_print_page_with_the_notice_on_it()
		{
			var conv = new Capture();
			await new PlaywrightPdfReportRenderer(new HtmlReportRenderer(), conv).RenderAsync(Ctx(Empty(TestReportDefinitions.Sales(), Ar), ReportOutputFormat.Pdf, Ar, Refused));
			Assert.NotNull(conv.Html);
			Assert.Equal(1, Count(conv.Html!, "cbrep-notice-source"));
			Assert.Contains(Refused, conv.Html);
		}

		[Fact]
		public async Task A_refused_hospital_paper_says_why_in_the_readers_language()
		{
			// sg24's own text, as RefusalAsync hands it to the builder, reaches the CSV and the print page
			foreach (var c in new[] { Ar, En })
			{
				var why = HospitalDocumentGate.Notice(c);
				Assert.False(string.IsNullOrWhiteSpace(why));
				var v = Empty(TestReportDefinitions.Sales(), c);
				Assert.Contains(why, (await new CsvReportExporter().ExportAsync(Ctx(v, ReportOutputFormat.Csv, c, why))).AsText());
				Assert.Contains(System.Net.WebUtility.HtmlEncode(why), new HtmlReportRenderer().BuildPrintDocument(Ctx(v, ReportOutputFormat.PrintHtml, c, why)));
			}
		}

		[Fact]
		public void The_engine_hands_the_sources_notice_to_every_producer()
		{
			Assert.Contains("Notice = ReportNotice.Clean(data.Notice),", Src("CrossBuy/BL/Reporting/ReportEngine.cs"));
			// the PDF renderer copies its context field by field: Notice must be one of them
			Assert.Contains("Notice = context.Notice,", Src("CrossBuy/BL/Reporting/PlaywrightPdfReportRenderer.cs"));
			// only the engine and the PDF renderer build a render context in the product (a schedule runs the engine)
			var builders = Directory.GetFiles(Path.Combine(Root(), "CrossBuy"), "*.cs", SearchOption.AllDirectories)
				.Where(f => !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
				.Where(f => File.ReadAllText(f).Contains("new ReportRenderContext")).Select(Path.GetFileName).OrderBy(x => x).ToList();
			Assert.Equal(new[] { "PlaywrightPdfReportRenderer.cs", "ReportEngine.cs" }, builders);
		}
	}
}
