using System;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using CrossBuy.BL.Platform;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace CrossBuy.Tests
{
    // SYSTEM-GAPS §4 PHASE 0 item 2: the report archive under wwwroot/uploads/reports was served to anyone with the URL.
    // DB-free: the rule table, the middleware on a bare HttpContext, and source pins over the archive's doors.
    public class ReportArchiveStaticGateTests
    {
        [Theory]
        [InlineData("/uploads/reports/1/ab/ab12cd.pdf")]
        [InlineData("/UPLOADS/Reports/11/00/x.pdf")]
        [InlineData("/uploads/reports")]
        [InlineData("/uploads/reports/")]
        public void The_archive_folder_is_never_served_statically(string path)
            => Assert.Equal(PrivateFilePolicy.NeverServedStatically, PrivateFileGate.PolicyFor(path));

        [Fact]
        public void A_neighbouring_folder_is_not_caught_by_the_rule()
            => Assert.Equal(PrivateFilePolicy.Public, PrivateFileGate.PolicyFor("/uploads/reports-public/x.png"));

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task The_gate_answers_404_signed_in_or_not_and_never_reaches_the_file(bool signedIn)
        {
            bool reached = false;
            var gate = new PrivateFileGateMiddleware(_ => { reached = true; return Task.CompletedTask; });
            var ctx = new DefaultHttpContext();
            ctx.Request.Path = "/uploads/reports/1/ab/ab12cd.pdf";
            if (signedIn) ctx.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "u") }, "Cookies"));
            await gate.InvokeAsync(ctx);
            Assert.False(reached);
            Assert.Equal(StatusCodes.Status404NotFound, ctx.Response.StatusCode);
        }

        [Fact]
        public async Task A_signed_in_private_folder_still_opens()   // the new branch must not swallow the old ones
        {
            bool reached = false;
            var gate = new PrivateFileGateMiddleware(_ => { reached = true; return Task.CompletedTask; });
            var ctx = new DefaultHttpContext();
            ctx.Request.Path = "/uploads/library/7/contract.pdf";
            ctx.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "u") }, "Cookies"));
            await gate.InvokeAsync(ctx);
            Assert.True(reached);
        }

        // THE LINK ISSUERS. Nothing may hand out a URL into the archive folder: the only places that name it are the
        // root it is written to (Program.cs), the store itself, and the gate. A new hit is a new door - send it
        // through ReportArchiveService.RetrieveAsync instead.
        [Fact]
        public void No_code_hands_out_a_link_into_the_archive_folder()
        {
            var app = Path.Combine(Root(), "CrossBuy");
            var allowed = new[] { "Program.cs", Path.Combine("BL", "Reporting", "ReportArchiveService.cs"), Path.Combine("BL", "Platform", "PrivateFileGate.cs") };
            var rx = new Regex(@"uploads[""'\s,/\\]+reports", RegexOptions.IgnoreCase);
            var dirs = new[] { "Controllers", "BL", "Views", "Areas", "Models", "Services", Path.Combine("wwwroot", "js") };
            var files = dirs.Select(d => Path.Combine(app, d)).Where(Directory.Exists)
                .SelectMany(d => Directory.EnumerateFiles(d, "*.*", SearchOption.AllDirectories))
                .Where(f => f.EndsWith(".cs") || f.EndsWith(".cshtml") || f.EndsWith(".js"))
                .Append(Path.Combine(app, "Program.cs"));
            var hits = files.Where(f => rx.IsMatch(File.ReadAllText(f)))
                .Select(f => Path.GetRelativePath(app, f)).Distinct().ToList();
            Assert.Empty(hits.Except(allowed));
        }

        // THE DOORS. Every reader of an archived artifact goes through RetrieveAsync, which goes through LoadPermittedAsync:
        // the caller's company AND the report's own permission. Pinned so a new reader is classified, not assumed.
        [Fact]
        public void Every_archive_reader_goes_through_the_permitted_load()
        {
            var app = Path.Combine(Root(), "CrossBuy");
            var svc = File.ReadAllText(Path.Combine(app, "BL", "Reporting", "ReportArchiveService.cs"));
            var load = svc.Substring(svc.IndexOf("Task<ReportArchiveEntry?> LoadPermittedAsync(", StringComparison.Ordinal));
            load = load.Substring(0, load.IndexOf("private static ReportArchiveInfo Project", StringComparison.Ordinal));
            Assert.Contains("a.CompanyID == context.CompanyId", load);
            Assert.Contains("MayReachAsync(entry", load);
            var retrieve = svc.Substring(svc.IndexOf("public async Task<ReportArtifact?> RetrieveAsync(", StringComparison.Ordinal), 400);
            Assert.Contains("LoadPermittedAsync(", retrieve);

            var readers = Directory.EnumerateFiles(Path.Combine(app, "Controllers"), "*.cs", SearchOption.AllDirectories)
                .Concat(Directory.EnumerateFiles(Path.Combine(app, "BL"), "*.cs", SearchOption.AllDirectories))
                .Where(f => Regex.IsMatch(File.ReadAllText(f), @"\.RetrieveAsync\(\s*\w+\s*,\s*\w+\s*,"))
                .Select(f => Path.GetFileName(f)).OrderBy(f => f).ToArray();
            Assert.Equal(new[] { "HospitalController.Downtime.cs", "ReportsCenterApiController.cs", "ReportsController.cs" }, readers);

            // mail delivers the bytes, not a link
            var delivery = File.ReadAllText(Path.Combine(app, "BL", "Reporting", "ReportDelivery.cs"));
            Assert.Contains("Attachment = envelope.Inline ? null : envelope.Artifact.Content", delivery);
        }

        static string Root()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
            return d?.FullName ?? throw new InvalidOperationException("repo root not found");
        }
    }
}
