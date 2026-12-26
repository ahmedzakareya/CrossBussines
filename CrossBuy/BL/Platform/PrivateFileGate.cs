using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CrossBuy.BL.Platform
{
    // Platform Foundation — authorization for company-sensitive UPLOADED files.
    //
    // THE DEFECT THIS CLOSES, measured rather than assumed. `app.UseStaticFiles()` serves the whole of
    // wwwroot with no authorization, and the product stores private business documents inside it. An
    // ANONYMOUS request — no cookie, no auth header — returned:
    //
    //     GET /uploads/hr-docs/189bee67-….pdf          200  168,345 bytes  application/pdf
    //     GET /uploads/chat/23921eab-….jpg             200   12,432 bytes  image/jpeg
    //     GET /Files/11/2a098cef-….pdf                 200  817,209 bytes  application/pdf
    //     GET /Files/10/91167a3c-….pdf                 200  130,866 bytes  application/pdf
    //
    // while /Workspace/Index correctly 302'd to sign-in. The PAGE surface was authorized; the FILE surface
    // was not. Two different companies' documents came back to the same unauthenticated caller.
    //
    // WHY GUID FILENAMES ARE NOT THE CONTROL. Every stored name is a GUID and directory browsing is off, so
    // the store cannot be ENUMERATED. That is obscurity, and it is worth having, but it is not authorization:
    // a URL that leaks (a forwarded mail, a proxy log, a browser history on a shared machine, a referrer)
    // grants permanent unauthenticated access to that document with no way to revoke it.
    //
    // WHAT THIS DELIBERATELY DOES NOT DO
    //
    //   * It does not route CSS/JS/fonts/images through authorization. The policy is an explicit
    //     ALLOW-LIST OF PRIVATE PREFIXES; everything else is untouched and still served by the same static
    //     pipeline at the same cost.
    //   * It does not enforce a COMPANY match yet — see PrivateFilePolicy.RequireCompanyMatch below for the
    //     reason and the follow-up owner. Closing the anonymous hole is the part that is provably safe to do
    //     without a file-classification model.
    //   * It does not change any stored path, any view, or any screen. The URLs the product already emits
    //     keep working for signed-in users, which is why this needs no UI change.
    public enum PrivateFilePolicy
    {
        // Served as before. Product chrome, and the two upload folders the ANONYMOUS storefront renders
        // (/uploads/items, /uploads/brands) — StoreController is [AllowAnonymous] and shows the catalogue.
        Public = 0,

        // A signed-in user is required. This is what closes the exploit above.
        RequireAuthenticated,

        // Reserved, and NOT yet applied to any prefix. Company-scoping these files needs a decision this
        // increment is not authorized to take alone: /Files/{companyId}/ holds BOTH company/branch logos and
        // business documents, and AdministrativeStructureService renders logos ACROSS the org hierarchy
        // (Hierarchical carries no CompanyID — it is the org-resolution substrate). Enforcing a company match
        // today would blank the org chart, i.e. break a certified screen to fix a lower-severity residual.
        // Splitting logos from documents is the file-platform redesign, and it has its own owner.
        RequireCompanyMatch,

        // Never served by the static pipeline, to anyone, signed in or not: 404. For a store whose every legitimate
        // reader goes through an authorizing service that reads the bytes itself, so a URL to the file is never a
        // product door. A company match here would be WEAKER than that service, not equal to it: it would let a
        // colleague in the same company open a document the report's own permission refuses them.
        NeverServedStatically,
    }

    public static class PrivateFileGate
    {
        // The policy table. Data, not branching logic — tightening a prefix later is a one-line change here,
        // and a test asserts the classification of every prefix rather than the behaviour of a middleware.
        //
        // Ordered longest-prefix-first is unnecessary because no prefix below is a prefix of another; the
        // lookup asserts that invariant instead of relying on ordering.
        private static readonly (string Prefix, PrivateFilePolicy Policy)[] Rules =
        {
            // ---- proven exploitable, closed here ----
            ("/uploads/hr-docs",    PrivateFilePolicy.RequireAuthenticated),  // HR documents + recruitment vault
            ("/uploads/chat",       PrivateFilePolicy.RequireAuthenticated),  // private chat attachments
            ("/uploads/comm",       PrivateFilePolicy.RequireAuthenticated),  // mail/calendar-invite attachments
            ("/files",              PrivateFilePolicy.RequireAuthenticated),  // /Files/{companyId}/ business files

            // ---- unambiguously private, closed here for the same reason ----
            ("/uploads/applicants", PrivateFilePolicy.RequireAuthenticated),  // applicant photos / CVs
            ("/uploads/library",    PrivateFilePolicy.RequireAuthenticated),  // FileManager library documents
            ("/uploads/employees",  PrivateFilePolicy.RequireAuthenticated),  // employee photographs (PII)
            // Hospital patient photographs (health PII) were served to ANONYMOUS callers: the prefix had no rule and fell
            // through to Public (found 2026-11-05: a patient photo returned 200 with no session). Staff screens read the
            // path while signed in; the patient portal serves its photos through PatientPortalController's own action.
            ("/uploads/hospital",   PrivateFilePolicy.RequireAuthenticated),

            // PORTAL CONTACT PHOTOGRAPHS — A BACKSTOP, NOT THE AUTHORITY, and the distinction matters
            // enough to state here. The Client Portal convergence moved these files OUT of wwwroot
            // entirely: IPortalPhotoService stores them under the content root, where they have no
            // URL, and serves them through two authorizing endpoints that check the portal identity
            // or the staff company and CRM right. Nothing in the portal depends on this line.
            //
            // It stays because an unlisted prefix classifies as Public, so if anything ever writes a
            // portal photograph under wwwroot again — an older deployment's files, a future upload
            // path that forgets — the failure should be "signed-in only" rather than "anonymous".
            //
            // WHAT IT DELIBERATELY IS NOT: an audience-aware check. This gate reads the DEFAULT
            // scheme's principal and knows nothing about CrossBuy.Portal; teaching it two schemes
            // was rejected, because one boolean answering for two audiences is how the original
            // defect happened.
            ("/uploads/portal",     PrivateFilePolicy.RequireAuthenticated),  // legacy/portal photos (PII)

            // REPORT ARCHIVE (SYSTEM-GAPS §4 PHASE 0 item 2, 2026-12-16). Report Studio keeps every archived artifact
            // (payslips, invoices, hospital documents) at wwwroot/uploads/reports/{company}/{xx}/{hash}.{ext}, and the
            // prefix had no rule, so it classified as Public: an anonymous GET returned another company's PDF.
            // Nothing in the product links to this folder. Every reader takes the bytes from IReportArchiveStore
            // through ReportArchiveService.RetrieveAsync -> LoadPermittedAsync (company + the report's own permission):
            // /Reports archive download, the Reports Center API, hospital downtime packs; mail carries the bytes as an
            // attachment. So the URL answers 404 for everyone and that service stays the only door.
            ("/uploads/reports",    PrivateFilePolicy.NeverServedStatically),
        };

        // Classification is a pure function of the path so it can be tested without a host, a request or a
        // browser. Comparison is ordinal-ignore-case: the filesystem is case-insensitive on Windows, so
        // "/UPLOADS/HR-Docs/x.pdf" reaches the same bytes and must reach the same decision.
        public static PrivateFilePolicy PolicyFor(string? path)
        {
            if (string.IsNullOrEmpty(path)) return PrivateFilePolicy.Public;

            // A dot-segment that survived normalisation is refused outright rather than classified. Kestrel
            // removes "../" before middleware sees it, so this is belt-and-braces — but the failure mode it
            // guards (a traversal that lands inside a private folder while matching no private prefix) is
            // exactly the one that must not be possible.
            if (path.Contains("..", StringComparison.Ordinal)) return PrivateFilePolicy.RequireAuthenticated;

            // §28b (2026-12-26): a conversation's files are read only through their doors (Chat/Attachment, the app's
            // /api/chat/file, the transcriber), which check the conversation's membership first. Served statically, the
            // company-folder rule let any employee open a private conversation's photo by URL (proved live: 200).
            if (IsChatLibraryPath(path)) return PrivateFilePolicy.NeverServedStatically;

            foreach (var (prefix, policy) in Rules)
            {
                if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;

                // Require a real segment boundary so "/uploads/chatter-public" does not match "/uploads/chat".
                if (path.Length == prefix.Length || path[prefix.Length] == '/') return policy;
            }
            return PrivateFilePolicy.Public;
        }

        /// /uploads/library/{company}/chat/... and /uploads/library/{company}/chat-groups/... in any case, with any run of
        /// slashes: segments are compared, not prefixes, so "//", "Chat" or "chat-groups" cannot slip past. A folder that
        /// merely starts with "chat" ("chatter") is not matched.
        public static bool IsChatLibraryPath(string? path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length >= 4
                && parts[0].Equals("uploads", StringComparison.OrdinalIgnoreCase)
                && parts[1].Equals("library", StringComparison.OrdinalIgnoreCase)
                && (parts[3].Equals("chat", StringComparison.OrdinalIgnoreCase) || parts[3].Equals("chat-groups", StringComparison.OrdinalIgnoreCase));
        }

        // Exposed for the test that asserts the table itself is well-formed.
        public static IReadOnlyList<string> PrivatePrefixes
            => Array.ConvertAll(Rules, r => r.Prefix);

        // ---- WHOSE FILE (SYSTEM-GAPS §4 PHASE 0 item 1, 2026-12-16) ----
        //
        // Signed in was the whole check, so an employee of one company opened another company's private file by URL.
        // Every private folder now names how its owner is found, and a file whose owner is not one of the caller's
        // companies answers 404 (the same answer as anonymous). PathCompany: the folder right under the prefix IS the
        // company id. Row: the owner is the row that stores the exact path (PrivateFileOwnerLookup); no row, no owner.
        // Chat and task attachments live under /uploads/library/{company}/: company match only, participant-level
        // checks are §4 item 4.
        public enum OwnerRule { None = 0, PathCompany, Row }

        private static readonly (string Prefix, OwnerRule Rule)[] Owners =
        {
            ("/uploads/library",           OwnerRule.PathCompany),   // /uploads/library/{company}/...
            ("/uploads/hospital/patients", OwnerRule.PathCompany),   // /uploads/hospital/patients/{company}/...
            ("/files",                     OwnerRule.Row),           // /Files/{company or BRANCH id}/...: the id is not always a company
            ("/uploads/comm",              OwnerRule.Row),
            ("/uploads/hr-docs",           OwnerRule.Row),
            ("/uploads/employees",         OwnerRule.Row),
            ("/uploads/applicants",        OwnerRule.Row),
            ("/uploads/chat",              OwnerRule.Row),
            ("/uploads/portal",            OwnerRule.Row),
        };

        public static IReadOnlyList<string> OwnerPrefixes => Array.ConvertAll(Owners, o => o.Prefix);

        public static (string? Prefix, OwnerRule Rule) OwnerRuleFor(string? path)
        {
            if (string.IsNullOrEmpty(path)) return (null, OwnerRule.None);
            foreach (var (prefix, rule) in Owners)
                if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    && (path.Length == prefix.Length || path[prefix.Length] == '/'))
                    return (prefix, rule);
            return (null, OwnerRule.None);
        }

        // A traversal in any spelling is refused before any lookup: "..", a backslash, or an encoded dot or slash in
        // the raw request line (Kestrel decodes and normalises the path, so the raw target is checked as well).
        public static bool IsUnsafe(string? path, string? rawTarget)
        {
            static bool Bad(string? v) => v != null && (v.Contains("..", StringComparison.Ordinal) || v.Contains('\\')
                || v.Contains("%2e", StringComparison.OrdinalIgnoreCase) || v.Contains("%5c", StringComparison.OrdinalIgnoreCase)
                || v.Contains("%2f", StringComparison.OrdinalIgnoreCase));
            return Bad(path) || Bad(rawTarget);
        }

        // The company folder right under the prefix: plain digits only (no sign, no spaces, no hex), and a file inside it.
        public static bool TryPathCompany(string path, string prefix, out int companyId)
        {
            companyId = 0;
            if (path.Length <= prefix.Length + 1 || path[prefix.Length] != '/') return false;
            var rest = path.AsSpan(prefix.Length + 1);
            int slash = rest.IndexOf('/');
            if (slash <= 0 || slash == rest.Length - 1 || slash > 9) return false;
            foreach (var ch in rest[..slash]) if (ch < '0' || ch > '9') return false;
            return int.TryParse(rest[..slash], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out companyId) && companyId > 0;
        }
    }

    // Runs IMMEDIATELY BEFORE app.UseStaticFiles(). Ordering is the whole mechanism: StaticFileMiddleware
    // short-circuits and writes the file itself, so a gate placed after it never runs.
    //
    // app.UseAuthentication() already ran (Program.cs), so HttpContext.User is populated here. UseSession has
    // NOT run at this point in this application's pipeline — which is why the check is deliberately
    // AUTHENTICATION, not a BusinessContext resolution: reaching for the session here would either throw
    // ("Session has not been configured") or silently deny every request.
    public sealed partial class PrivateFileGateMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly ILogger<PrivateFileGateMiddleware>? _log;

        public PrivateFileGateMiddleware(RequestDelegate next, ILogger<PrivateFileGateMiddleware>? log = null)
        { _next = next; _log = log; }

        public async Task InvokeAsync(HttpContext context)
        {
            // §4 item 5: every uploaded-file response, public folder or private, old file or new, gets the serving
            // headers (nosniff; a download in a sandbox unless the type is safe to render in place). Registered
            // first, applied only when a file is actually sent.
            var p0 = context.Request.Path.Value;
            if (p0 != null && (p0.StartsWith("/uploads/", StringComparison.OrdinalIgnoreCase) || p0.StartsWith("/files/", StringComparison.OrdinalIgnoreCase)))
            {
                var resp = context.Response;
                resp.OnStarting(() =>
                {
                    if (resp.StatusCode is >= 200 and < 300)
                        UploadTypePolicy.ApplyServingHeaders(resp.Headers, p0, resp.ContentType);
                    return Task.CompletedTask;
                });
            }

            var policy = PrivateFileGate.PolicyFor(context.Request.Path.Value);
            if (policy == PrivateFilePolicy.Public)
            {
                await _next(context);
                return;
            }

            if (policy == PrivateFilePolicy.NeverServedStatically)
            {
                // Same answer for a signed-in caller as for an anonymous one, and for a real file as for a missing one.
                _log?.LogWarning("Static request for {Path} refused: this store is read only through its service.",
                    context.Request.Path.Value);
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            var raw = context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpRequestFeature>()?.RawTarget;
            if (PrivateFileGate.IsUnsafe(context.Request.Path.Value, raw))
            {
                _log?.LogWarning("Private file request with a traversal refused: {Path}", context.Request.Path.Value);
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            if (context.User?.Identity?.IsAuthenticated != true)
            {
                // 404, not 401/403, and no redirect. A redirect would turn every private <img> into a silent
                // login page, and a 403 would confirm that this exact GUID names a real document to a caller
                // who is not allowed to know that. "Not found" is the only answer that discloses nothing.
                _log?.LogWarning(
                    "Anonymous request for private file {Path} refused.", context.Request.Path.Value);
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            // Whose file. Any failure here (a lookup that throws, a path that does not parse) answers 404: fail closed.
            if (!await OwnerAllowsAsync(context))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            // Authorised. Private documents must not be retained by a shared cache: the URL is a bearer
            // token in practice, and a proxy that caches it re-creates the hole this class closes.
            context.Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate, private";
            await _next(context);
        }
    }

    public sealed partial class PrivateFileGateMiddleware
    {
        // One membership query per request, and only for a private path (css/js never get here). The logo exemption is
        // by exact stored path in a logo column, decided by the lookup, never by name or folder.
        private async Task<bool> OwnerAllowsAsync(HttpContext context)
        {
            var path = context.Request.Path.Value ?? "";
            var (prefix, rule) = PrivateFileGate.OwnerRuleFor(path);
            if (prefix == null || rule == PrivateFileGate.OwnerRule.None) return false;   // a private folder with no owner rule: refuse
            try
            {
                var sp = context.RequestServices;
                var lookup = sp?.GetService<IPrivateFileOwnerLookup>()
                    ?? new PrivateFileOwnerLookup(sp!.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>());
                int ownerCompany;
                if (rule == PrivateFileGate.OwnerRule.PathCompany)
                {
                    if (!PrivateFileGate.TryPathCompany(path, prefix, out ownerCompany)) return false;
                }
                else
                {
                    var owner = await lookup.OwnerAsync(prefix, path, context.RequestAborted);
                    if (owner == null) return false;
                    if (owner.Value.IsLogo) return true;   // drawn across companies by the org chart
                    ownerCompany = owner.Value.CompanyId;
                }
                var userId = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? "";
                var mine = await lookup.MyCompaniesAsync(userId, context.RequestAborted);
                if (mine.Contains(ownerCompany)) return true;
                _log?.LogWarning("Private file {Path} belongs to company {Owner}; the caller is not in it.", path, ownerCompany);
                return false;
            }
            catch (Exception ex)
            {
                _log?.LogError(ex, "Private file owner check failed for {Path}; refused.", path);
                return false;
            }
        }
    }

    public static class PrivateFileGateExtensions
    {
        public static IApplicationBuilder UsePrivateFileGate(this IApplicationBuilder app)
            => app.UseMiddleware<PrivateFileGateMiddleware>();
    }
}
