using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CrossBuy.BL;
using CrossBuy.BL.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CrossBuy.Tests
{
    // SYSTEM-GAPS §4 PHASE 0 item 5 (stored XSS). DB-free: the one upload policy, the serving headers, the gate that
    // applies them to every uploaded-file response, and the classification of every IFormFile door.
    public class UploadTypePolicyTests
    {
        // ---- the moved policy keeps its behaviour, and the old name forwards to it
        [Theory]
        [InlineData(".pdf", "application/pdf", true)]
        [InlineData(".png", "image/png", true)]
        [InlineData(".docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", true)]
        [InlineData(".html", "text/html", false)]
        [InlineData(".htm", "text/html", false)]
        [InlineData(".svg", "image/svg+xml", false)]
        [InlineData(".js", "text/javascript", false)]
        [InlineData(".pdf", "text/html", false)]          // a declared active type refuses whatever the name says
        [InlineData(".png", "application/pdf", false)]    // an image name with a non-image type is a mismatch
        [InlineData("", "application/pdf", false)]
        public void Accepted_types_are_the_allow_list(string ext, string type, bool ok)
        {
            Assert.Equal(ok, UploadTypePolicy.IsAcceptedType(ext, type));
            Assert.Equal(ok, ChatAttachments.IsAcceptedType(ext, type));
        }

        [Theory]
        [InlineData("a.svg", "image/svg+xml", true)]
        [InlineData("a.svg", "", true)]
        [InlineData("a.svg", "text/html", false)]
        [InlineData("a.png", "image/png", true)]
        [InlineData("a.html", "text/html", false)]
        [InlineData("a.pdf", "application/pdf", false)]
        public void A_logo_is_an_image_or_an_svg(string name, string type, bool ok)
            => Assert.Equal(ok, UploadTypePolicy.IsAcceptedLogo(Path.GetExtension(name), type));

        [Theory]
        [InlineData(".png", "image/png", true)]
        [InlineData(".svg", "image/svg+xml", false)]
        [InlineData(".pdf", "application/pdf", false)]
        [InlineData(".html", "image/png", false)]
        public void A_picture_door_takes_raster_images_only(string ext, string type, bool ok)
            => Assert.Equal(ok, UploadTypePolicy.IsAcceptedImage(ext, type));

        // ---- the serving headers
        [Theory]
        [InlineData("/uploads/library/1/a.pdf", "application/pdf", true)]
        [InlineData("/uploads/library/1/a.png", "image/png", true)]
        [InlineData("/uploads/library/1/chat/v.mp4", "video/mp4", true)]
        [InlineData("/uploads/library/1/chat/v.mp4.jpg", "image/jpeg", true)]
        [InlineData("/uploads/library/1/voice.webm", "audio/webm", true)]
        [InlineData("/Files/1/logo.svg", "image/svg+xml", false)]
        [InlineData("/uploads/items/x.html", "text/html", false)]
        [InlineData("/uploads/comm/invite.ics", "text/calendar", false)]
        [InlineData("/uploads/library/1/a.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", false)]
        [InlineData("/uploads/library/1/a.pdf", "text/html", false)]
        public void Only_safe_types_render_in_place(string path, string type, bool inline)
        {
            var h = new HeaderDictionary();
            UploadTypePolicy.ApplyServingHeaders(h, path, type);
            Assert.Equal("nosniff", h["X-Content-Type-Options"].ToString());
            if (inline)
            {
                Assert.False(h.ContainsKey("Content-Disposition"));
                Assert.False(h.ContainsKey("Content-Security-Policy"));
            }
            else
            {
                Assert.Equal("attachment", h["Content-Disposition"].ToString());
                Assert.Equal("sandbox; default-src 'none'", h["Content-Security-Policy"].ToString());
            }
        }

        // ---- the gate applies them to every uploaded-file response, public folders included, and to nothing else
        sealed class StartingFeature : HttpResponseFeature
        {
            public readonly List<(Func<object, Task> Cb, object State)> Callbacks = new();
            public override void OnStarting(Func<object, Task> callback, object state) => Callbacks.Add((callback, state));
        }

        static async Task<IHeaderDictionary> Serve(string path, string contentType, bool signedIn = false)
        {
            var features = new FeatureCollection();
            var resp = new StartingFeature();
            features.Set<IHttpRequestFeature>(new HttpRequestFeature());
            features.Set<IHttpResponseFeature>(resp);
            features.Set<IHttpResponseBodyFeature>(new StreamResponseBodyFeature(Stream.Null));
            var ctx = new DefaultHttpContext(features);
            ctx.Request.Path = path;
            ctx.RequestServices = new Microsoft.Extensions.DependencyInjection.ServiceCollection()
                .AddSingleton<IPrivateFileOwnerLookup>(new PrivateFileOwnerGateTests.FakeLookup()).BuildServiceProvider();
            if (signedIn) ctx.User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
                new[] { new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, "u1") }, "Cookies"));
            var gate = new PrivateFileGateMiddleware(c => { c.Response.StatusCode = 200; c.Response.ContentType = contentType; return Task.CompletedTask; });
            await gate.InvokeAsync(ctx);
            foreach (var (cb, st) in resp.Callbacks) await cb(st);
            return ctx.Response.Headers;
        }

        [Fact]
        public async Task A_public_folder_html_downloads_in_a_sandbox()
        {
            var h = await Serve("/uploads/items/x.html", "text/html");
            Assert.Equal("attachment", h["Content-Disposition"].ToString());
            Assert.Equal("sandbox; default-src 'none'", h["Content-Security-Policy"].ToString());
            Assert.Equal("nosniff", h["X-Content-Type-Options"].ToString());
        }

        [Fact]
        public async Task A_private_pdf_still_previews_and_an_svg_does_not()
        {
            var pdf = await Serve("/uploads/library/1/a.pdf", "application/pdf", signedIn: true);
            Assert.False(pdf.ContainsKey("Content-Disposition"));
            Assert.Equal("nosniff", pdf["X-Content-Type-Options"].ToString());
            var svg = await Serve("/uploads/library/1/a.svg", "image/svg+xml", signedIn: true);
            Assert.Equal("attachment", svg["Content-Disposition"].ToString());
        }

        [Fact]
        public async Task Pages_and_theme_files_get_no_file_headers()
        {
            var css = await Serve("/Backend-assets/css/crossbuy-brand.css", "text/css");
            Assert.False(css.ContainsKey("Content-Disposition"));
            Assert.False(css.ContainsKey("Content-Security-Policy"));
        }

        // ---- File Manager: the plain open no longer serves any type inline
        [Fact]
        public void File_manager_download_inlines_only_safe_types()
        {
            var src = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Controllers", "FileManagerController.cs"));
            var i = src.IndexOf("public async Task<IActionResult> Download(", StringComparison.Ordinal);
            var body = src.Substring(i, src.IndexOf("\n        }", i, StringComparison.Ordinal) - i);
            Assert.Contains("UploadTypePolicy.ApplyServingHeaders(Response.Headers, file.Name, contentType)", body);
            Assert.Contains("return download || !CrossBuy.BL.Platform.UploadTypePolicy.ServeInline(file.Name, contentType)", body);
        }

        // ---- THE DOORS. Every controller file that takes an IFormFile is classified here, with the text that proves
        // how its file is checked. A new door fails this test until it is classified.
        static readonly Dictionary<string, string> Doors = new()
        {
            // stored and served: the shared policy
            ["FileManagerController.cs"] = "UploadTypePolicy.IsAcceptedType",
            ["TasksController.cs"] = "UploadTypePolicy.IsAcceptedType",
            ["Api/MailApiController.cs"] = "UploadTypePolicy.IsAcceptedType",
            ["CommController.cs"] = "UploadTypePolicy.IsAcceptedType",
            ["DocumentsController.cs"] = "UploadTypePolicy.IsAcceptedType",
            ["ChatController.cs"] = "ChatAttachments.IsAcceptedType",
            ["Api/ChatApiController.cs"] = "ChatAttachments.IsAcceptedType",
            ["ChatController.Plus.cs"] = "ChatAttachments.IsAcceptedType",          // group picture; video checked by type below it
            ["Api/ChatApiController.Plus.cs"] = "StartsWith(\"video/\"",           // video message: .webm/.mp4 + video/* only
            ["InventoryController.cs"] = "UploadTypePolicy.IsAcceptedImage",        // item and category pictures (+ conversations via StageAsync)
            ["BrandController.cs"] = "_brands.SaveBrandAsync",                      // BrandService: UploadTypePolicy.IsAcceptedImage
            // stored through a service with its own, stricter check
            ["AccountingController.cs"] = "StageAsync",                             // record conversation: CommPanel uses the policy
            ["HospitalController.cs"] = "StageAsync",
            ["BusinessEventMonitorController.cs"] = "StageAsync",
            ["HospitalController.Conversations.cs"] = "ConversationAddAsync",
            ["HospitalController.Patients.cs"] = "ConversationAddAsync",
            ["AdminController.cs"] = "DocSvc.AddFilesAsync",                        // HR: HrFileStore (HrFileRules), photo StorePhotoAsync
            ["AdminController.Recruitment.cs"] = "RecruitSvc.AddApplicationDocAsync",
            ["PeopleController.cs"] = "HrFileRules.CheckScan",
            ["CrmController.PortalUsers.cs"] = "Photos.SaveAsync",
            ["HospitalController.Admissions.cs"] = "PhotoSvc.StoreAsync",
            ["HospitalController.Canvas.cs"] = "CanvasSvc.PhotoAsync",
            ["HospitalController.Contact.cs"] = "ContactSvc.UploadScanAsync",
            ["HospitalController.OrthoPhotos.cs"] = "OrthoPhotoSvc.UploadAsync",
            ["HospitalController.RadImages.cs"] = "RadImageSvc.UploadAsync",
            ["HospitalController.Cardiology.cs"] = "EcgSvc.FileAsync(",              // ECG must parse as DICOM (NotDicom); the Holter report must start %PDF- (IsPdf)
            ["HospitalController.ConsultExam.cs"] = "Snaps.TakeAsync(",              // remote exam still: image sniffed from its bytes, size capped
            ["HospitalController.DiagnosisCodes.cs"] = "SnomedImportService.PreviewDxAsync(",   // a .csv by name, size capped, then parsed
            ["HospitalController.Snomed.cs"] = "SnomedImportService.PreviewAsync(",
            ["HospitalController.Downtime.cs"] = "RestoreDrills.RecordAsync(",   // sg108: a restore drill's evidence, by extension and declared type (IsAcceptedType), 10 MB cap
            ["ConstructionDailySiteReportsController.cs"] = "HasExpectedSignature(",
            ["Api/ReportStudioApiController.cs"] = "_assets.UploadAsync",          // ReportAssetService sniffs the bytes
            // parsed and never stored
            ["HospitalController.DrugSafety.cs"] = "ReferenceListSvc.LoadPairsAsync(",   // the DDInter csv: its own header or refused, 20 MB together
            ["AccountingController.BankStatements.cs"] = "BankStatementService.Extensions",
            ["AccountingController.LedgerImport.cs"] = "ms.Position = 0",
            ["AdminController.AttendanceImport.cs"] = "ImportAsync",
            ["AdminController.BankDetailsImport.cs"] = "Parse",
            ["AiInvoiceReaderController.cs"] = "image.CopyToAsync(ms",
            ["AiVoiceController.cs"] = "audio.CopyToAsync(ms",
            ["HospitalController.Scribe.cs"] = "audio.CopyToAsync(ms",
            ["HospitalController.EClaims.cs"] = "XlsxHeaders",
            ["CrmController.Import.cs"] = "EndsWith(\".xlsx\"",                  // CRM leads import: an .xlsx read in memory, never stored
            // development seeding only
            ["Api/DevSeedController.cs"] = "IFormFile MakeFile()",
        };

        [Fact]
        public void Every_upload_door_is_classified_and_checks_its_file()
        {
            var ctl = Path.Combine(Root(), "CrossBuy", "Controllers");
            var found = Directory.EnumerateFiles(ctl, "*.cs", SearchOption.AllDirectories)
                .Where(f => File.ReadAllText(f).Contains("IFormFile"))
                .Select(f => Path.GetRelativePath(ctl, f).Replace('\\', '/')).ToHashSet();
            Assert.Empty(found.Except(Doors.Keys));   // a new door: classify it
            Assert.Empty(Doors.Keys.Except(found));   // a door that is gone: take it off
            foreach (var (file, marker) in Doors)
                Assert.True(File.ReadAllText(Path.Combine(ctl, file)).Contains(marker), file + " no longer shows: " + marker);

            var bl = Path.Combine(Root(), "CrossBuy", "BL");
            Assert.Contains("UploadTypePolicy.IsAcceptedImage", File.ReadAllText(Path.Combine(bl, "BrandService.cs")));
            var co = File.ReadAllText(Path.Combine(bl, "CompanyService.cs"));
            Assert.Equal(2, CountOf(co, "UploadTypePolicy.IsAcceptedLogo("));
            Assert.Equal(2, CountOf(co, "UploadTypePolicy.IsAcceptedType(fileExtensionF, file.ContentType)) continue;"));
        }

        static int CountOf(string s, string what)
        {
            int n = 0, i = 0;
            while ((i = s.IndexOf(what, i, StringComparison.Ordinal)) >= 0) { n++; i += what.Length; }
            return n;
        }

        static string Root()
        {
            var d = new DirectoryInfo(TestSourceRoot.Find());   // CROSSBUY_REPO_ROOT, then up from bin, then from cwd
            return d?.FullName ?? throw new InvalidOperationException("repo root not found");
        }
    }
}
