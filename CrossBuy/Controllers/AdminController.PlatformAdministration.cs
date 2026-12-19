using CrossBuy.BL.Platform;
using CrossBuy.Models;
using CrossBuy.Models.Context;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.Controllers;

public partial class AdminController
{
    private static List<CrossBuy.Models.Menu.MenuCategory> PlatformAdministrationNavigation()=>new() {
        new() {LabelAr="إدارة المنصة",LabelEn="Platform administration",Items=new() {
            new() {LabelAr="الصلاحيات",LabelEn="Security Console",Controller="Admin",Action="SecurityConsole"},
            new() {LabelAr="سجل الأمان",LabelEn="Security log",Controller="Admin",Action="SecurityLog"},
            new() {LabelAr="البيانات الأساسية",LabelEn="Master data",Controller="Admin",Action="MasterDataConsole"},
            new() {LabelAr="الدعم",LabelEn="Support workspace",Controller="Crm",Action="SupportWorkspace"}
        }} };
    [SessionValidation][HttpGet("/SecurityConsole")]
    public async Task<IActionResult> SecurityConsole(CancellationToken ct=default)
    {
        var services=HttpContext.RequestServices;
        var context=await services.GetRequiredService<IBusinessContextAccessor>().TryGetCurrentAsync(ct);
        var identity=services.GetRequiredService<IPlatformAdminIdentity>();
        if(!await PlatformAdministrationReader.CanReadAsync(context,identity,ct)) return Forbid();
        ViewBag.SidebarMenu=PlatformAdministrationNavigation();
        var environment=services.GetRequiredService<IWebHostEnvironment>();
        var model=await PlatformAdministrationReader.ReadAsync(context,services.GetRequiredService<CrossDbContext>(),identity,
            services.GetRequiredService<IPlatformGrantWriter>(),services.GetRequiredService<IBootstrapAccessPolicyReader>(),
            services.GetRequiredService<IPlatformPermissionVocabularyRegistry>(),environment.ContentRootPath,ct);
        if(model is null) return Forbid();
        var enforcement=services.GetRequiredService<IModuleRoleEnforcement>();
        ViewBag.ModuleRoles=await enforcement.ReadAsync(context!,ct);
        ViewBag.ModuleRoleHistory=await enforcement.HistoryAsync(context!,20,ct);
        return View("~/Views/PlatformAdministration/SecurityConsole.cshtml",model);
    }

    // Q8: switch one module between "open until roles are configured" and "roles required" for the
    // current company. Platform security only - asked again in the body, and again by the writer.
    [SessionValidation][HttpPost("/SecurityConsole/ModuleRoles")][ValidateAntiForgeryToken][PlatformOps(requireElevated: true)]
    public async Task<IActionResult> SaveModuleRoleMode(string? scope,string? mode,string? reason,CancellationToken ct=default)
    {
        var services=HttpContext.RequestServices;
        var context=await services.GetRequiredService<IBusinessContextAccessor>().TryGetCurrentAsync(ct);
        if(context is null || !await PlatformAdministrationReader.CanReadAsync(context,services.GetRequiredService<IPlatformAdminIdentity>(),ct)) return Forbid();
        var (field,error)=await services.GetRequiredService<IModuleRoleEnforcement>().SetAsync(context,scope,mode,reason,ct);
        if(field!=null)
        {
            TempData["MrScope"]=scope;TempData["MrField"]=field;TempData["MrMode"]=mode;TempData["MrReason"]=reason;
            TempData["MrError"]=error!.ForCulture(System.Globalization.CultureInfo.CurrentUICulture);
        }
        else TempData["MrSaved"]=scope;
        return Redirect("/SecurityConsole#module-roles");
    }
    // GAPS §21: the security log, read-only, for the signed-in company. The same gate as the Security Console: platform
    // security reads it, nobody else - not even a module administrator, whose own changes are in it.
    [SessionValidation][HttpGet("/SecurityLog")]
    public async Task<IActionResult> SecurityLog(string? q, string? kind, DateTime? from, DateTime? to, int page = 1, CancellationToken ct = default)
    {
        var services=HttpContext.RequestServices;
        var context=await services.GetRequiredService<IBusinessContextAccessor>().TryGetCurrentAsync(ct);
        if(context is null || !await PlatformAdministrationReader.CanReadAsync(context,services.GetRequiredService<IPlatformAdminIdentity>(),ct)) return Forbid();
        ViewBag.SidebarMenu=PlatformAdministrationNavigation();
        var reader=new SecurityAuditReader(services.GetRequiredService<CrossDbContext>());
        var (p,size)=SecurityAuditReader.Clamp(page,25);
        var (rows,total)=await reader.ListAsync(context.CompanyId,q,kind,from,to,p,size,ct);
        ViewBag.Q=q;ViewBag.Kind=kind;ViewBag.From=from;ViewBag.To=to;ViewBag.Page=p;ViewBag.PageSize=size;ViewBag.Total=total;
        ViewBag.KindsPresent=await reader.KindsPresentAsync(context.CompanyId,ct);
        return View("~/Views/PlatformAdministration/SecurityLog.cshtml",rows);
    }
    [SessionValidation][HttpGet("/MasterData")]
    public async Task<IActionResult> MasterDataConsole(CancellationToken ct=default)
    {
        var services=HttpContext.RequestServices;
        var context=await services.GetRequiredService<IBusinessContextAccessor>().TryGetCurrentAsync(ct);
        if(!await PlatformAdministrationReader.CanReadAsync(context,services.GetRequiredService<IPlatformAdminIdentity>(),ct)) return Forbid();
        ViewBag.SidebarMenu=PlatformAdministrationNavigation();
        var codes=new[]{EntityRegistry.Employee,EntityRegistry.Customer,EntityRegistry.Item,EntityRegistry.Supplier};
        var registry=services.GetRequiredService<IEntityRegistry>();
        return View("~/Views/PlatformAdministration/MasterData.cshtml",codes.Select(registry.GetDefinition).ToArray());
    }
}
