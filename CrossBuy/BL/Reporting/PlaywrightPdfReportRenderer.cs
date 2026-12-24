using System.Globalization;
using System.Net;
using System.Text;

namespace CrossBuy.BL.Reporting
{
    // ============================================================================================
    // Reporting Platform (ADR-037) — THE PDF RENDERER (Playwright profile).
    //
    // The renderer owns everything that is a REPORTING decision: page geometry, margins, RTL, the running
    // header/footer with page numbers, print CSS, and reusing the exact PrintHtml the print path uses. The
    // headless-browser call itself — the only part that needs a browser binary — sits behind
    // IHtmlToPdfConverter.
    //
    // WHY THE SEAM EXISTS. The browser binary is a DEPLOYMENT fact, not a reporting one: it needs a NuGet
    // package plus a `playwright install` download in every environment that renders a PDF. Keeping that
    // behind IHtmlToPdfConverter means the reporting decisions above can be read, reviewed and tested
    // without a browser anywhere in sight.
    //
    // THE SEAM IS BOUND. `Microsoft.Playwright` is referenced by CrossBuy.csproj and
    // PlaywrightHtmlToPdfConverter is registered in ReportingRegistration, so Pdf is a working format.
    //
    // (This paragraph used to say the opposite — that Playwright was not referenced and the PDF path was
    // "FUNCTIONALLY UNBOUND" — and it stayed wrong for long enough that a reader could have spent an
    // afternoon binding something already bound, or told a customer PDF was unavailable. The seam's own
    // design is what makes the stale reading plausible, so the current state is now stated outright rather
    // than left to be inferred from the DI file.)
    //
    // An UNAVAILABLE converter is still handled the same way, because a deployment can still be missing the
    // browser: IsAvailable is delegated, the registry checks it before calling, and the caller gets a clean
    // ReportRendererUnavailableException naming what is missing — never a corrupt file, never a silent
    // fallback to HTML.
    // ============================================================================================
    public class PlaywrightPdfReportRenderer : IReportRenderer
    {
        private readonly HtmlReportRenderer _html;
        private readonly IHtmlToPdfConverter _converter;

        public PlaywrightPdfReportRenderer(HtmlReportRenderer html, IHtmlToPdfConverter converter)
        {
            _html = html;
            _converter = converter;
        }

        public string EngineName => $"CrossBusiness.Pdf({_converter.EngineName})";

        public IReadOnlyList<ReportOutputFormat> Formats { get; } = new[] { ReportOutputFormat.Pdf };

        // Delegated, not assumed. The registry checks this BEFORE calling RenderAsync, so an unbound converter
        // is reported as "unavailable" rather than throwing from inside a conversion.
        public bool IsAvailable => _converter.IsAvailable;

        // Propagated verbatim from the converter, so the registry's exception names the actual missing piece
        // rather than "PDF is unavailable".
        public string? UnavailableReason => _converter.UnavailableReason;

        public async Task<ReportArtifact> RenderAsync(ReportRenderContext context,
            CancellationToken cancellationToken = default)
        {
            if (!_converter.IsAvailable)
                throw new ReportRendererUnavailableException(ReportOutputFormat.Pdf, _converter.UnavailableReason
                    ?? "no HTML-to-PDF converter is bound in this deployment.");

            // The PDF converts the PrintHtml document — not a second layout built for PDF. One layout means the
            // preview, the printout and the PDF cannot disagree, which is the defect this design exists to avoid.
            var printContext = new ReportRenderContext
            {
                View = context.View,
                Format = ReportOutputFormat.PrintHtml,
                PageSetup = context.PageSetup,
                Culture = context.Culture,
                Branding = context.Branding,
                Title = context.Title,
                Subtitle = context.Subtitle,
                Parameters = context.Parameters,
                GeneratedAt = context.GeneratedAt,
                GeneratedBy = context.GeneratedBy,
                IsPreview = context.IsPreview,
                Notice = context.Notice,   // sg30: or a refused paper's PDF would be a silent blank page

                // Forwarded, or the PDF would silently fall back to the column table for a designed report — the
                // exact "preview and PDF disagree" defect the one-layout rule exists to prevent.
                Visual = context.Visual,
                Assets = context.Assets,
                RoleImages = context.RoleImages,
                SubReports = context.SubReports,
                // sg31: forwarded like SubReports, or a designed report's comparison card printed "no comparison" in the PDF
                // while the preview and the print page showed the change against the previous period.
                Comparison = context.Comparison,
            };

            var html = _html.BuildPrintDocument(printContext);
            var options = BuildOptions(context);

            var bytes = await _converter.ConvertAsync(html, options, cancellationToken);

            var fileName = ReportFileName.For(context.View.Definition, ReportOutputFormat.Pdf, context.GeneratedAt);
            return ReportArtifact.FromBytes(fileName, ReportOutputFormat.Pdf, bytes);
        }

        // Page geometry is passed to the converter AS WELL AS being in the document's @page rule. Belt and
        // braces on purpose: @page is authoritative in a real browser, but a converter that ignores it (or a
        // future non-browser engine) must still receive the size and margins explicitly.
        private ReportPdfOptions BuildOptions(ReportRenderContext context)
        {
            var setup = context.PageSetup;
            return new ReportPdfOptions
            {
                PageSize = setup.PageSize,
                Landscape = setup.Orientation == ReportOrientation.Landscape,
                MarginTopMm = setup.MarginTopMm,
                MarginBottomMm = setup.MarginBottomMm,
                MarginLeftMm = setup.MarginLeftMm,
                MarginRightMm = setup.MarginRightMm,

                // Without this the brand-green table header prints as white-on-white: headless browsers omit
                // background graphics by default.
                PrintBackground = true,

                HeaderTemplate = null,
                // A designed layout numbers its own pages inside a reserved strip (ReportVisualRenderer); this
                // running footer, which cannot see the layout, sat over its rows when the margin was narrow.
                FooterTemplate = setup.ShowPageNumbers && context.Visual is null ? BuildFooterTemplate(context) : null,
                Rtl = context.Rtl,
                DocumentTitle = context.Title,
            };
        }

        // The running footer. Kept as an HTML template rather than drawn into the body because a body element
        // cannot know the page number — only the paginating engine can.
        //
        // `.pageNumber` / `.totalPages` are the placeholder classes the Chromium print pipeline substitutes
        // (Playwright, Puppeteer and Chrome's own print-to-PDF all honour them), so this template is portable
        // across every Chromium-based binding rather than specific to Playwright.
        //
        // ------------------------------------------------------------------------------------------------
        // A <style> BLOCK, NOT A style ATTRIBUTE, and this is not a matter of taste.
        //
        // The font stack contains a quoted family — "Segoe UI" — and the attribute was delimited with the
        // same character, so the emitted markup read:
        //
        //     style="…;font-family:Dubai, "Segoe UI", Tahoma, Arial, sans-serif;padding:0 12mm;display:flex…"
        //                                 ^ the attribute ends here
        //
        // Chromium therefore received `font-family:Dubai,` — a trailing comma, which is invalid, so the whole
        // declaration was DROPPED and the footer fell back to the browser's default sans (Arial on Windows).
        // That is where the stray ArialMT in every PDF came from: not the document, whose body measured as
        // one family, but the running footer. The padding, the flex and the justification were lost with it,
        // which is why the code and the page number sat together instead of at opposite margins.
        //
        // A font name will always need quotes eventually, so the fix is to stop putting CSS in an attribute
        // rather than to pick a stack that happens to survive one.
        private static string BuildFooterTemplate(ReportRenderContext context)
        {
            var pageWord = context.IsArabic ? "صفحة" : "Page";
            var ofWord = context.IsArabic ? "من" : "of";
            var dir = context.Rtl ? "rtl" : "ltr";
            var code = WebUtility.HtmlEncode(context.View.Definition.Code);

            // THE DOCUMENT'S OWN FACE, resolved by the same function the body uses, so the page numbers
            // are set in the typeface the template chose. Chromium renders this template as a SEPARATE
            // document that inherits nothing from the body, so a footer left on the platform stack printed
            // in a different family from the page above it — and on an Arabic report it set the Arabic word
            // "صفحة" through a Latin stack.
            var family = ReportTypography.DocumentFamily(context.PageSetup.FontFamily, context.IsArabic);

            // AND THE FACE ITSELF, not only its name. Naming the family was not enough: this template is a
            // SEPARATE document, so it does not see the body's @font-face either — measured on the PDF's
            // /BaseFont list, which showed Cairo-Regular and Cairo-Bold for the page and a stray
            // SegoeUI-Bold that was only ever this footer, setting the Arabic word "صفحة".
            var face = new StringBuilder();
            ReportFontLibrary.AppendFaceFor(face, context.PageSetup.FontFamily);

            return "<style>" + face + ".cbrep-foot{width:100%;font-size:7pt;color:#7e8299;font-family:" + family + ";" +
                   "padding:0 12mm;display:flex;justify-content:space-between;}</style>" +
                   $"<div dir=\"{dir}\" class=\"cbrep-foot\">" +
                   $"<span>{code}</span>" +
                   $"<span>{pageWord} <span class=\"pageNumber\"></span> {ofWord} " +
                   "<span class=\"totalPages\"></span></span></div>";
        }
    }

    // Options handed to the conversion engine. Millimetres, because that is what the page model uses and what
    // print shops speak; the converter converts to whatever its own API wants.
    public sealed class ReportPdfOptions
    {
        public ReportPageSize PageSize { get; init; } = ReportPageSize.A4;
        public bool Landscape { get; init; }
        public double MarginTopMm { get; init; } = 18;
        public double MarginBottomMm { get; init; } = 16;
        public double MarginLeftMm { get; init; } = 12;
        public double MarginRightMm { get; init; } = 12;
        public bool PrintBackground { get; init; } = true;
        public string? HeaderTemplate { get; init; }
        public string? FooterTemplate { get; init; }
        public bool Rtl { get; init; } = true;
        public string? DocumentTitle { get; init; }

        // Chromium's paper-size vocabulary. Thermal80 has no named paper, so it is expressed as an explicit
        // width with an auto height — see WidthMm/HeightMm below.
        public string? PaperName => PageSize switch
        {
            ReportPageSize.A4 => "A4",
            ReportPageSize.A5 => "A5",
            ReportPageSize.Letter => "Letter",
            ReportPageSize.Legal => "Legal",
            _ => null,
        };

        public double? WidthMm => PageSize == ReportPageSize.Thermal80 ? 80 : null;

        // null = let the engine grow the page to fit the content (continuous roll).
        public double? HeightMm => null;

        public string MarginCss(CultureInfo? culture = null)
        {
            var c = culture ?? CultureInfo.InvariantCulture;
            return $"{MarginTopMm.ToString(c)}mm {MarginRightMm.ToString(c)}mm " +
                   $"{MarginBottomMm.ToString(c)}mm {MarginLeftMm.ToString(c)}mm";
        }
    }

    // ============================================================================================
    // THE BROWSER SEAM.
    //
    // Implementing this against Playwright is the whole of the remaining work, and it is deliberately small:
    //
    //     public sealed class PlaywrightHtmlToPdfConverter : IHtmlToPdfConverter, IAsyncDisposable
    //     {
    //         public string EngineName => "Playwright.Chromium";
    //         public bool IsAvailable => true;                 // after `playwright install chromium`
    //         public string? UnavailableReason => null;
    //
    //         public async Task<byte[]> ConvertAsync(string html, ReportPdfOptions o, CancellationToken ct)
    //         {
    //             var pw      = await Playwright.CreateAsync();
    //             await using var browser = await pw.Chromium.LaunchAsync();
    //             var page    = await browser.NewPageAsync();
    //             await page.SetContentAsync(html, new() { WaitUntil = WaitUntilState.Load });
    //             return await page.PdfAsync(new PagePdfOptions {
    //                 Format          = o.PaperName,                    // null for Thermal80
    //                 Width           = o.WidthMm is { } w ? $"{w}mm" : null,
    //                 Landscape       = o.Landscape,
    //                 PrintBackground = o.PrintBackground,
    //                 DisplayHeaderFooter = o.FooterTemplate != null,
    //                 FooterTemplate  = o.FooterTemplate,
    //                 HeaderTemplate  = o.HeaderTemplate ?? "<span></span>",
    //                 Margin = new() { Top = $"{o.MarginTopMm}mm", Bottom = $"{o.MarginBottomMm}mm",
    //                                  Left = $"{o.MarginLeftMm}mm", Right = $"{o.MarginRightMm}mm" },
    //             });
    //         }
    //     }
    //
    // Two operational notes for whoever binds it, both learned the hard way by everyone who has shipped this:
    //   * a browser launch per PDF is ~300–800 ms. A real deployment keeps ONE browser and opens a page per
    //     conversion, which makes the converter a singleton holding an IAsyncDisposable — a lifetime decision
    //     that belongs to whoever adds the package, not to this slice.
    //   * `playwright install` must run in the container image. A missing browser must surface through
    //     IsAvailable/UnavailableReason, not as an exception on a user's click.
    // ============================================================================================
    public interface IHtmlToPdfConverter
    {
        string EngineName { get; }

        // false = this deployment cannot produce a PDF. The registry turns that into a clear exception before
        // any work is done.
        bool IsAvailable { get; }

        // Operator-facing explanation shown when IsAvailable is false. Required to be specific: "no converter
        // bound" is actionable, "PDF failed" is not.
        string? UnavailableReason { get; }

        Task<byte[]> ConvertAsync(string html, ReportPdfOptions options,
            CancellationToken cancellationToken = default);
    }

    // The registered default: honest unavailability.
    //
    // This is NOT a null-object that quietly returns an empty file. A zero-byte or HTML-masquerading-as-PDF
    // artifact is worse than an error — it reaches a user's inbox and looks like a delivered report. So it
    // refuses, and it says exactly why and what to do.
    public sealed class UnconfiguredHtmlToPdfConverter : IHtmlToPdfConverter
    {
        public string EngineName => "none";
        public bool IsAvailable => false;

        public string? UnavailableReason =>
            "No HTML-to-PDF converter is bound. PDF rendering needs a headless-browser binding: add a " +
            "Microsoft.Playwright package reference, implement IHtmlToPdfConverter over it (see the worked " +
            "example in PlaywrightPdfReportRenderer.cs), register it in place of UnconfiguredHtmlToPdfConverter, " +
            "and run `playwright install chromium` in the deployment image. Until then, use PrintHtml — the " +
            "browser's own print dialog produces the same document from the same HTML.";

        public Task<byte[]> ConvertAsync(string html, ReportPdfOptions options,
            CancellationToken cancellationToken = default) =>
            throw new ReportRendererUnavailableException(ReportOutputFormat.Pdf, UnavailableReason!);
    }
}