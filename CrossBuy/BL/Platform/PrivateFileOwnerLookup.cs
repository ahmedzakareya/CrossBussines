using CrossBuy.Models.Context;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Platform
{
    // SYSTEM-GAPS §4 PHASE 0 item 1 (2026-12-16): WHOSE is this private file, and which companies is the caller in.
    //
    // PrivateFileGate used to stop at "signed in", so any employee of any company opened any other company's private
    // file by URL. This answers the two questions the gate now asks. It runs BEFORE UseSession, so it reads the
    // database, never the session, and only for a path the gate already classified private (never for css/js).
    //
    // The owner comes from the ROW that stores the exact path, never from a name pattern: a file no row names has no
    // owner and is refused. The one exemption is a LOGO, and only when the exact stored path is a logo column's value
    // (Companies.CompanyImage, Branches.ImageUrl): the org chart draws logos across companies.
    public readonly record struct PrivateFileOwner(int CompanyId, bool IsLogo);

    public interface IPrivateFileOwnerLookup
    {
        // The companies the signed-in user belongs to: their ACTIVE employee rows, the same rule BusinessContextFactory uses.
        Task<IReadOnlyCollection<int>> MyCompaniesAsync(string userId, CancellationToken ct = default);

        // The owner of a file in a folder whose names carry no company, by the row that stores this exact path.
        Task<PrivateFileOwner?> OwnerAsync(string prefix, string path, CancellationToken ct = default);
    }

    public sealed class PrivateFileOwnerLookup : IPrivateFileOwnerLookup
    {
        private readonly CrossDbContext _db;
        public PrivateFileOwnerLookup(CrossDbContext db) { _db = db; }

        public async Task<IReadOnlyCollection<int>> MyCompaniesAsync(string userId, CancellationToken ct = default)
        {
            if (string.IsNullOrEmpty(userId)) return Array.Empty<int>();
            return await _db.Employee.AsNoTracking()
                .Where(e => e.UserId == userId && e.IsActive && e.EmpCompanyID > 0)
                .Select(e => e.EmpCompanyID).Distinct().ToListAsync(ct);
        }

        // The spellings a stored path takes for one request path: "/Files/1/x.png" was saved as "Files\1\x.png" by
        // CompanyService (Path.Combine on Windows), and some rows hold the web form. Exact match on each, nothing looser.
        public static string[] Spellings(string path)
        {
            var web = "/" + path.TrimStart('/');
            var rel = web.TrimStart('/');
            return new[] { web, rel, rel.Replace('/', '\\') };
        }

        public async Task<PrivateFileOwner?> OwnerAsync(string prefix, string path, CancellationToken ct = default)
        {
            var s = Spellings(path);
            switch (prefix)
            {
                case "/files":
                {
                    // logos first: the only files another company's employee may open
                    var co = await _db.Companies.AsNoTracking().Where(c => c.CompanyImage != null && s.Contains(c.CompanyImage))
                        .Select(c => (int?)c.CompanyID).FirstOrDefaultAsync(ct);
                    if (co is > 0) return new PrivateFileOwner(co.Value, true);
                    var br = await _db.Branches.AsNoTracking().Where(b => b.ImageUrl != null && s.Contains(b.ImageUrl))
                        .Select(b => (int?)b.CompanyID).FirstOrDefaultAsync(ct);
                    if (br is > 0) return new PrivateFileOwner(br.Value, true);
                    // company (FormID 1, RequestID = company) and branch (FormID 2, RequestID = branch) attachments
                    var at = await _db.Attachments.AsNoTracking().Where(a => a.attachPath != null && s.Contains(a.attachPath) && (a.FormID == 1 || a.FormID == 2))
                        .Select(a => new { a.FormID, a.RequestID }).FirstOrDefaultAsync(ct);
                    if (at == null) return null;
                    if (at.FormID == 1) return at.RequestID > 0 ? new PrivateFileOwner(at.RequestID, false) : null;
                    var bc = await _db.Branches.AsNoTracking().Where(b => b.ID == at.RequestID).Select(b => (int?)b.CompanyID).FirstOrDefaultAsync(ct);
                    return bc is > 0 ? new PrivateFileOwner(bc.Value, false) : null;
                }
                case "/uploads/comm":
                {
                    var m = await (from a in _db.CommAttachments.AsNoTracking()
                                   join msg in _db.CommMessages.AsNoTracking() on a.CommMessageId equals msg.Id
                                   where s.Contains(a.FilePath)
                                   select (int?)msg.CompanyID).FirstOrDefaultAsync(ct);
                    if (m is > 0) return new PrivateFileOwner(m.Value, false);
                    var c = await _db.Set<CrossBuy.Models.Context.Communication.CommCommentAttachment>().AsNoTracking()
                        .Where(a => s.Contains(a.StorageKey)).Select(a => (int?)a.CompanyID).FirstOrDefaultAsync(ct);
                    if (c is > 0) return new PrivateFileOwner(c.Value, false);
                    // An inline image of an inbound mail (cid:) gets NO attachment row: MailInbound writes its path into the
                    // message body instead. Its owner is the message that shows it. Last, because it reads bodies.
                    // Exact path only: it ends at the closing quote of the src attribute MailInbound wrote. Only this folder
                    // ever searches a body. More than one company showing the same path is ambiguous: no owner, 404.
                    var dq = s[0] + "\"";
                    var sq = s[0] + "'";
                    var owners = await _db.CommMessages.AsNoTracking()
                        .Where(m => m.Body != null && (m.Body.Contains(dq) || m.Body.Contains(sq)))
                        .Select(m => m.CompanyID).Distinct().Take(2).ToListAsync(ct);
                    return owners.Count == 1 && owners[0] > 0 ? new PrivateFileOwner(owners[0], false) : null;
                }
                case "/uploads/hr-docs":
                {
                    var c = await (from d in _db.ApplicationDocuments.AsNoTracking()
                                   join app in _db.JobApplications.AsNoTracking() on d.ApplicationID equals app.ID
                                   where d.FilePath != null && s.Contains(d.FilePath)
                                   select (int?)app.CompanyID).FirstOrDefaultAsync(ct);
                    return c is > 0 ? new PrivateFileOwner(c.Value, false) : null;
                }
                default:
                    // /uploads/employees, /uploads/applicants, /uploads/chat, /uploads/portal: no row stores a path there
                    // any more (HR, chat and the portal moved to their own stores), so a file there has no owner: 404.
                    return null;
            }
        }
    }
}
