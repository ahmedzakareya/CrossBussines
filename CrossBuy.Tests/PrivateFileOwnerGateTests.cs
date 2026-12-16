using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CrossBuy.Tests
{
    // SYSTEM-GAPS §4 PHASE 0 item 1: a private file opens only for a member of the company that owns it.
    // DB-free: the gate on a bare HttpContext with a fake owner lookup, plus pure checks and source pins.
    public class PrivateFileOwnerGateTests
    {
        // A caller in company 1. Owners by path, as the real lookup would find them from rows.
        internal sealed class FakeLookup : IPrivateFileOwnerLookup
        {
            public int MembershipCalls, OwnerCalls;
            public bool Throw;
            public HashSet<int> Mine = new() { 1 };
            public Dictionary<string, PrivateFileOwner> Owners = new(StringComparer.OrdinalIgnoreCase);
            public Task<IReadOnlyCollection<int>> MyCompaniesAsync(string userId, CancellationToken ct = default)
            { MembershipCalls++; if (Throw) throw new InvalidOperationException("db down"); return Task.FromResult<IReadOnlyCollection<int>>(Mine); }
            public Task<PrivateFileOwner?> OwnerAsync(string prefix, string path, CancellationToken ct = default)
            { OwnerCalls++; if (Throw) throw new InvalidOperationException("db down"); return Task.FromResult(Owners.TryGetValue(path, out var o) ? o : (PrivateFileOwner?)null); }
        }

        internal static async Task<(int Status, bool Reached)> Get(FakeLookup fake, string path, bool signedIn = true, string? raw = null)
        {
            bool reached = false;
            var gate = new PrivateFileGateMiddleware(_ => { reached = true; return Task.CompletedTask; });
            var ctx = new DefaultHttpContext();
            ctx.Request.Path = path;
            if (raw != null) ctx.Features.Get<IHttpRequestFeature>()!.RawTarget = raw;
            ctx.RequestServices = new ServiceCollection().AddSingleton<IPrivateFileOwnerLookup>(fake).BuildServiceProvider();
            if (signedIn) ctx.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "u1") }, "Cookies"));
            await gate.InvokeAsync(ctx);
            return (ctx.Response.StatusCode, reached);
        }

        [Fact]
        public async Task Own_company_folder_opens_and_a_foreign_one_is_404()
        {
            var f = new FakeLookup();
            Assert.True((await Get(f, "/uploads/library/1/contract.pdf")).Reached);
            var foreign = await Get(f, "/uploads/library/2/contract.pdf");
            Assert.False(foreign.Reached);
            Assert.Equal(404, foreign.Status);
            Assert.True((await Get(f, "/uploads/hospital/patients/1/p.jpg")).Reached);
            Assert.False((await Get(f, "/uploads/hospital/patients/2/p.jpg")).Reached);
        }

        // Primary's condition 1: a logo is exempt only by its exact stored path; a document NEXT to it is not.
        [Fact]
        public async Task A_foreign_logo_opens_but_the_file_beside_it_is_404()
        {
            var f = new FakeLookup();
            f.Owners["/Files/2/logo.png"] = new PrivateFileOwner(2, IsLogo: true);
            f.Owners["/Files/2/contract.pdf"] = new PrivateFileOwner(2, IsLogo: false);
            Assert.True((await Get(f, "/Files/2/logo.png")).Reached);
            var beside = await Get(f, "/Files/2/contract.pdf");
            Assert.False(beside.Reached);
            Assert.Equal(404, beside.Status);
            Assert.False((await Get(f, "/Files/2/unlisted.png")).Reached);   // no row names it: no owner
        }

        [Fact]
        public async Task A_row_owned_file_opens_for_its_company()
        {
            var f = new FakeLookup();
            f.Owners["/uploads/comm/a.ics"] = new PrivateFileOwner(1, false);
            f.Owners["/uploads/hr-docs/b.pdf"] = new PrivateFileOwner(3, false);
            Assert.True((await Get(f, "/uploads/comm/a.ics")).Reached);
            Assert.False((await Get(f, "/uploads/hr-docs/b.pdf")).Reached);
        }

        [Fact]
        public async Task Folders_no_row_points_into_answer_404()
        {
            var f = new FakeLookup();
            foreach (var p in new[] { "/uploads/employees/x.png", "/uploads/applicants/x.avif", "/uploads/chat/x.jpg", "/uploads/portal/1/x.jpg", "/uploads/hospital/other/x.jpg" })
                Assert.False((await Get(f, p)).Reached, p);
        }

        // Primary's condition 2: fail closed, and one membership query per request at most.
        [Fact]
        public async Task A_lookup_that_throws_answers_404()
        {
            var f = new FakeLookup { Throw = true };
            var r = await Get(f, "/uploads/library/1/contract.pdf");
            Assert.False(r.Reached);
            Assert.Equal(404, r.Status);
        }

        [Fact]
        public async Task One_membership_query_per_request_and_none_for_public_files()
        {
            var f = new FakeLookup();
            f.Owners["/Files/1/doc.pdf"] = new PrivateFileOwner(1, false);
            await Get(f, "/Files/1/doc.pdf");
            Assert.Equal(1, f.MembershipCalls);
            f.MembershipCalls = 0; f.OwnerCalls = 0;
            foreach (var p in new[] { "/Backend-assets/css/crossbuy-brand.css", "/js/site.js", "/uploads/items/widget.png" })
                Assert.True((await Get(f, p)).Reached, p);
            Assert.Equal(0, f.MembershipCalls + f.OwnerCalls);
        }

        [Fact]
        public async Task Anonymous_never_reaches_a_lookup()
        {
            var f = new FakeLookup();
            Assert.Equal(404, (await Get(f, "/uploads/library/1/contract.pdf", signedIn: false)).Status);
            Assert.Equal(0, f.MembershipCalls + f.OwnerCalls);
        }

        // Primary's condition 4: traversal in any spelling is 404 before any lookup.
        [Theory]
        [InlineData("/uploads/library/1/../2/x.pdf", null)]
        [InlineData("/uploads/library/1/x.pdf", "/uploads/library/1/%2e%2e/2/x.pdf")]
        [InlineData("/uploads/library/1/x.pdf", "/uploads/library/1/%2E%2E/2/x.pdf")]
        [InlineData("/uploads/library/1/x.pdf", "/uploads/library/1/..%5c2/x.pdf")]
        [InlineData("/uploads/library/1/x.pdf", "/uploads/library/1%2f..%2f2/x.pdf")]
        [InlineData("/uploads/library/1\\..\\2/x.pdf", null)]
        public async Task Traversal_is_refused_before_any_lookup(string path, string? raw)
        {
            var f = new FakeLookup();
            var r = await Get(f, path, raw: raw);
            Assert.False(r.Reached);
            Assert.Equal(404, r.Status);
            Assert.Equal(0, f.MembershipCalls + f.OwnerCalls);
        }

        [Theory]
        [InlineData("/uploads/library/1/x.pdf", true, 1)]
        [InlineData("/uploads/library/42/chat/x.png", true, 42)]
        [InlineData("/uploads/library/+1/x.pdf", false, 0)]
        [InlineData("/uploads/library/-1/x.pdf", false, 0)]
        [InlineData("/uploads/library/0x1/x.pdf", false, 0)]
        [InlineData("/uploads/library/ 1/x.pdf", false, 0)]
        [InlineData("/uploads/library/0/x.pdf", false, 0)]
        [InlineData("/uploads/library/1", false, 0)]
        [InlineData("/uploads/library/1/", false, 0)]
        [InlineData("/uploads/library/9999999999/x.pdf", false, 0)]
        public void The_path_company_is_plain_digits_only(string path, bool ok, int company)
        {
            Assert.Equal(ok, PrivateFileGate.TryPathCompany(path, "/uploads/library", out var c));
            Assert.Equal(company, c);
        }

        // Every private folder names how its owner is found (the archive folder is never served at all).
        [Fact]
        public void Every_private_folder_has_an_owner_rule()
        {
            foreach (var p in PrivateFileGate.PrivatePrefixes)
            {
                if (p == "/uploads/reports") continue;
                var probe = p == "/uploads/hospital" ? "/uploads/hospital/patients/1/x" : p + "/1/x";
                Assert.NotEqual(PrivateFileGate.OwnerRule.None, PrivateFileGate.OwnerRuleFor(probe).Rule);
            }
        }

        [Fact]
        public void Stored_path_spellings_are_exact_forms_of_the_request_path()
            => Assert.Equal(new[] { "/Files/1/a.png", "Files/1/a.png", "Files\\1\\a.png" }, PrivateFileOwnerLookup.Spellings("/Files/1/a.png"));

        // The real lookup: the logo exemption is EXACT equality on the two logo columns, and the owner of every other
        // file is the row that stores the path. Pinned by source because a test may not open a database.
        [Fact]
        public void The_lookup_decides_logos_by_exact_column_value()
        {
            var src = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "BL", "Platform", "PrivateFileOwnerLookup.cs"));
            Assert.Contains("s.Contains(c.CompanyImage)", src);
            Assert.Contains("s.Contains(b.ImageUrl)", src);
            Assert.Contains("e.UserId == userId && e.IsActive && e.EmpCompanyID > 0", src);
            Assert.DoesNotContain("StartsWith(", src);
            Assert.DoesNotContain("EndsWith(", src);
            Assert.DoesNotContain("Contains(\"logo", src);
        }

        // The mail inline-image fallback reads message bodies: only in the comm branch, exact path to its closing quote,
        // and an answer naming more than one company is no answer.
        [Fact]
        public void Only_the_comm_branch_searches_a_body_and_ambiguity_is_refused()
        {
            var src = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "BL", "Platform", "PrivateFileOwnerLookup.cs"));
            int comm = src.IndexOf("case \"/uploads/comm\":", StringComparison.Ordinal);
            int next = src.IndexOf("case \"/uploads/hr-docs\":", StringComparison.Ordinal);
            int first = src.IndexOf(".Body", StringComparison.Ordinal), last = src.LastIndexOf(".Body", StringComparison.Ordinal);
            Assert.True(comm > 0 && next > comm && first > comm && last < next, "a body search outside the comm branch");
            var branch = src.Substring(comm, next - comm);
            Assert.Contains("s[0] + \"\\\"\"", branch);
            Assert.Contains(".Distinct().Take(2)", branch);
            Assert.Contains("owners.Count == 1", branch);
        }

        static string Root()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
            return d?.FullName ?? throw new InvalidOperationException("repo root not found");
        }
    }
}
