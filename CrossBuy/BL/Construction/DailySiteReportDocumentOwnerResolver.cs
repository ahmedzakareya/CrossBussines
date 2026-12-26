using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Construction;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Construction;

/// <summary>
/// D2 (SQL-180, Primary 2026-12-26): the owner of a daily site report's attachment on the document platform. The bytes used
/// to sit under wwwroot/uploads/library/{company}/, where any signed-in employee of the company could open them by URL; now
/// the platform keeps them and this resolver puts them under the report's PROJECT: reading needs sitereport-read on that
/// project, adding needs sitereport-create, exactly as the report screen's own gates. A report that does not exist (or is
/// another company's) has no owner, so the refusal is the platform's one bare answer.
/// </summary>
public sealed class DailySiteReportDocumentOwnerResolver(CrossDbContext db) : IDocumentOwnerResolver
{
    public string EntityType => EntityRegistry.DailySiteReport;

    public Task<int?> OwningCompanyIdAsync(int entityId, CancellationToken cancellationToken = default)
        => db.Set<ConstructionDailySiteReport>().AsNoTracking().Where(x => x.ID == entityId && entityId > 0)
            .Select(x => (int?)x.CompanyID).FirstOrDefaultAsync(cancellationToken);

    public PermissionTarget TargetFor(int entityId, int companyId)
    {
        // The interface is synchronous; the report's project is one indexed key lookup.
        var project = db.Set<ConstructionDailySiteReport>().AsNoTracking()
            .Where(x => x.ID == entityId && x.CompanyID == companyId).Select(x => (int?)x.ProjectId).FirstOrDefault();
        return project is int p ? PermissionTarget.ForProject(p, companyId) : PermissionTarget.ForEntity(EntityRegistry.DailySiteReport, entityId);
    }

    public string ModuleActionFor(DocumentAction action) => action switch
    {
        DocumentAction.View or DocumentAction.Download => ProjectsActions.SiteReportRead,
        DocumentAction.Upload or DocumentAction.Replace or DocumentAction.Delete => ProjectsActions.SiteReportCreate,
        _ => "projects-document-unsupported",   // submit, verify, manage: a site photo is evidence, not a submission
    };
}
