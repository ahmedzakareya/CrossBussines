using CrossBuy.BL;
using CrossBuy.BL.Platform;    // Client Portal: AddCrossBuyPortalAuthentication()
using CrossBuy.BL.Reporting;   // ADR-037: AddCrossBusinessReporting()
using CrossBuy.BL.Workspace;   // CrossBusiness Workspace: AddCrossBusinessWorkspace()
using CrossBuy.Hubs;
using CrossBuy.Models;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Admin;
using Microsoft.AspNetCore.Authentication.Certificate;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Configuration;
using System.Globalization;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using System.Text;



var builder = WebApplication.CreateBuilder(args);

builder.Services.AddLocalization(options => options.ResourcesPath = "Resources");

var mvcBuilder = builder.Services.AddControllersWithViews()
    .AddViewLocalization(LanguageViewLocationExpanderFormat.Suffix)
    .AddDataAnnotationsLocalization()
    // HM-1 (B-2): parse all posted decimal/double/float invariantly regardless of request culture.
    .AddMvcOptions(o => o.ModelBinderProviders.Insert(0, new CrossBuy.Models.Binders.InvariantNumberModelBinderProvider()));

// Render Arabic (and all Unicode) literally instead of &#xNNNN; entities. The HtmlEncoder still escapes the
// syntactically dangerous characters (< > & " '), so XSS protection is unchanged — but Arabic in @T(...) used
// inside inline <script>/textContent no longer leaks raw entity codes. Project-wide fix.
builder.Services.Configure<Microsoft.Extensions.WebEncoders.WebEncoderOptions>(o =>
    o.TextEncoderSettings = new System.Text.Encodings.Web.TextEncoderSettings(System.Text.Unicode.UnicodeRanges.All));

// Local dev: edit .cshtml and just refresh the browser — no rebuild needed.
// (Production keeps precompiled views for speed.)
if (builder.Environment.IsDevelopment())
{
    mvcBuilder.AddRazorRuntimeCompilation();
}

// HM-1: number-only culture normalization for Arabic. The Arabic UI, DATE formats, calendar and
// collation are left 100% UNTOUCHED — we only force Latin digits + "." decimal / "," group so that
// decimal round-trips (display via CurrentCulture AND POST model binding) are consistent.
static CultureInfo FixNumbers(CultureInfo c)
{
    var nf = c.NumberFormat;
    nf.NumberDecimalSeparator   = "."; nf.NumberGroupSeparator   = ",";
    nf.CurrencyDecimalSeparator = "."; nf.CurrencyGroupSeparator = ",";
    nf.PercentDecimalSeparator  = "."; nf.PercentGroupSeparator  = ",";
    nf.NativeDigits = new[] { "0", "1", "2", "3", "4", "5", "6", "7", "8", "9" };
    nf.DigitSubstitution = DigitShapes.None;
    return c; // DateTimeFormat + Calendar intentionally NOT touched
}
var enCulture = new CultureInfo("en");                 // unchanged (already Latin/"." )
var arCulture = FixNumbers(new CultureInfo("ar"));     // mutable instance — numbers normalized, dates/RTL kept
var frCulture = new CultureInfo("fr");                 // unchanged
var appCultures = new[] { enCulture, arCulture, frCulture };

builder.Services.Configure<RequestLocalizationOptions>(options =>
{
    // register the SAME normalized instances the middleware returns by name on each request
    // EN-DEFAULT: English is the product's presentation language. Arabic and French stay fully
    // supported and one click away (Account/SetLanguage writes the culture cookie), but a request
    // that expresses NO explicit choice renders English — not Arabic as it did before.
    options.DefaultRequestCulture = new RequestCulture(enCulture);
    options.SupportedCultures     = appCultures;
    options.SupportedUICultures   = appCultures;   // UI language unchanged

    // Drop Accept-Language negotiation. It is the only provider the user cannot see or override
    // from inside the app: a browser advertising `ar` would silently pull the whole UI back to
    // Arabic and make the English default unobservable. Explicit choice only — ?culture= for a
    // one-off, and the cookie the language switcher writes for a sticky choice.
    for (var i = options.RequestCultureProviders.Count - 1; i >= 0; i--)
    {
        if (options.RequestCultureProviders[i] is AcceptLanguageHeaderRequestCultureProvider)
            options.RequestCultureProviders.RemoveAt(i);
    }
});

// Threads OUTSIDE the request pipeline (hosted services / scheduled / background / logging):
// English NUMBER+DATE formatting (no injected RTL marks in date strings / collation) AND English UI
// text. EN-DEFAULT: the UI culture used to be Arabic here, which is what made a background-generated
// notification body, a scheduled report and a log line come out Arabic even for an English operator.
CultureInfo.DefaultThreadCurrentCulture   = enCulture;
CultureInfo.DefaultThreadCurrentUICulture = enCulture;


// Stage 1 B4: the company WRITE guard. It refuses a save that inserts into, modifies or deletes a row of another
// company than the scope's (every entity with a company query filter). Until 2026-12-15 it was wired only in the
// test hosts, so the running app enforced company isolation on READS alone. It goes FIRST in AddInterceptors:
// a refused write must throw before any other interceptor stages a signal or an audit row for it.
builder.Services.AddSingleton<CrossBuy.BL.Platform.CompanyWriteGuardInterceptor>();
// H83: the waiting-room display is pushed over SignalR when an appointment's status is saved (see the interceptor).
builder.Services.AddSingleton<CrossBuy.BL.Hospital.HospitalQueueSignalInterceptor>();
// Accounting item 21: the field-level change log (BL/AccountingAuditInterceptor.cs). LAST in AddInterceptors: a write the
// guard refuses throws before an audit row is staged. Needs deploy/sql/accounting_phase1_field_audit.sql (SQL-93) first.
builder.Services.AddSingleton<CrossBuy.BL.AccountingAuditInterceptor>();
builder.Services.AddDbContext<CrossDbContext>((sp, options) =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection"))
           .AddInterceptors(
               sp.GetRequiredService<CrossBuy.BL.Platform.CompanyWriteGuardInterceptor>(),     // 1: company write guard
               sp.GetRequiredService<CrossBuy.BL.Hospital.HospitalQueueSignalInterceptor>(),  // 2: H83 queue signal
               sp.GetRequiredService<CrossBuy.BL.AccountingAuditInterceptor>()),              // 3: accounting change log (last)
	ServiceLifetime.Scoped
);




builder.Services.AddIdentity<Users, IdentityRole>()
    .AddEntityFrameworkStores<CrossDbContext>()
    .AddDefaultTokenProviders()
    // GAPS §21 0.10: one password rule (CrossBuy.BL.Platform.PasswordPolicy): length and a blocklist, no composition.
    .AddPasswordValidator<CrossBuy.BL.Platform.CrossBuyPasswordValidator>();
builder.Services.Configure<IdentityOptions>(o =>
{
    // Identity's own composition rules are switched off: they are what produced "Admin@123". The length floor lives
    // in the validator above (Security:Passwords:MinimumLength, default 15), so there is one message, not two.
    o.Password.RequireDigit = false;
    o.Password.RequireLowercase = false;
    o.Password.RequireUppercase = false;
    o.Password.RequireNonAlphanumeric = false;
    o.Password.RequiredUniqueChars = 1;
    o.Password.RequiredLength = 1;
});

builder.Services.ConfigureApplicationCookie(options =>
{
    options.AccessDeniedPath = "/Account/AccessDenied";
});

builder.Services.AddScoped<IUserService, UserService>();
builder.Services.AddScoped<IEmployeeService, EmployeeService>();
builder.Services.AddScoped<IFileManagerService, FileManagerService>();  // Company document library (Metronic file-manager)
builder.Services.AddScoped<ICommService, CommService>();          // Comm Hub — email (Metronic inbox)
builder.Services.AddScoped<CrossBuy.BL.Comm.ICommInboundService, CrossBuy.BL.Comm.CommInboundService>();   // Email phase 2 (owner 2026-11-23): mail from outside, read from the company account
builder.Services.AddScoped<IAnnouncementService, AnnouncementService>(); // Comm Hub P5 — announcements
builder.Services.AddScoped<IDocCommentService, DocCommentService>();     // Comm Hub P5 — document comments/timeline
// ---- Reporting Platform (ADR-037) ----
//
// ONE line by design: the whole platform's registration and lifetime story lives in
// ReportingServiceCollectionExtensions, so this shared file does not grow a 40-line block that collides on every
// merge. No hosted service is registered (see ReportScheduleService.cs), and no existing registration changes —
// this is purely additive.
builder.Services.AddCrossBusinessReporting(reporting => reporting
    // The archive keeps its bytes beside the product's other uploads. WebRootPath is null when wwwroot is absent
    // (some test hosts), so ContentRootPath is the fallback rather than letting the archive land in the binary dir.
    .UseArchiveRoot(Path.Combine(
        builder.Environment.WebRootPath ?? builder.Environment.ContentRootPath, "uploads", "reports"))
    .BindScheduleWorker(builder.Configuration)   // H227 (owner-approved 2026-11-22): Reporting:ScheduleWorker:Enabled now decides; it was never read
    // Report permissions are FAIL-CLOSED: a permission key with no role mapping is denied. Module report keys are
    // mapped when those modules add their data sources. See IReportPermissionEvaluator — replacing the role-map
    // evaluator with one backed by the platform permission provider stays deferred until the first tab completes
    // B6, by owner decision.
    .MapPermission(CrossBuy.BL.Reporting.ReportPermissions.Administer, "Admin", "SuperAdmin")

    // Authoring derived datasets. Admin-tier because an author shapes what the whole company is offered
    // in the Studio — and deliberately a SEPARATE key from Administer, so a company can grant one
    // without the other. It reveals nothing on its own: a derived dataset inherits its parent's
    // permission, so an author who cannot run the parent still cannot run the derivation.
    .MapPermission(CrossBuy.BL.Reporting.ReportPermissions.AuthorDatasets, "Admin", "SuperAdmin")

    // ---- R1 ACTIVATION: the Business Event log ----
    //
    // THREE TIERS, MAPPED SEPARATELY AND DELIBERATELY NARROWLY.
    //
    // Holding `view` lets a caller see WHICH records changed and WHEN across the whole company, WITHOUT the
    // per-record permission check the kernel's own timeline applies per row (a cross-entity report cannot do
    // 25 000 per-row permission evaluations — the reasoning is in BusinessEventsDataset's header). It is
    // therefore an AUDIT right, and it is mapped to administrators only, never to an ordinary module role.
    //
    // `confidential` additionally reveals Confidential rows and the Payload column — a payload is a summary, but
    // a summary of a sales invoice still carries its total.
    // `restricted` additionally reveals Restricted and System rows.
    //
    // Narrow these further, or widen them, by editing THIS line — nothing in the platform changes.
    .MapPermission(CrossBuy.BL.Reporting.BusinessEventsReportPermissions.View, "Admin", "SuperAdmin", "Auditor")
    .MapPermission(CrossBuy.BL.Reporting.BusinessEventsReportPermissions.Confidential, "Admin", "SuperAdmin")
    .MapPermission(CrossBuy.BL.Reporting.BusinessEventsReportPermissions.Restricted, "SuperAdmin")

    // ---- R2 ACTIVATION: the MODULE datasets ----
    //
    // One key per module for the datasets themselves, and a SEPARATE narrower key for the money-sensitive
    // columns inside them. The split is the point: reading that a customer was billed 10 000 is a different
    // grant from reading that the company earned 800 on it, and reading how many units are on a shelf is a
    // different grant from reading what they cost.
    //
    //   accounting.reports.view          the six Accounting datasets (registers + aging + profitability rows
    //                                    + the journal voucher, which is one entry as a printable document)
    //   accounting.reports.profitability additionally reveals Revenue / COGS / Margin / Margin %
    //   inventory.reports.view           stock on hand and the movement register, QUANTITIES only
    //   inventory.reports.cost           additionally reveals AvgCost / TotalValue / UnitCost / movement value
    //   crm.reports.view                 leads and opportunities
    //
    // Accountant and Storekeeper are mapped here as the ordinary operational roles for their own module's
    // registers. The COST and PROFITABILITY tiers are deliberately NOT given to them — those stay with
    // administration until an owner decides otherwise. Narrow these further, or widen them, by editing THESE
    // lines; nothing in the platform changes.
    // The two accounting.* keys are NOT mapped here: AccountingReportModuleAuthority claims "accounting." and the
    // adapter never falls back to this map inside a claimed namespace, so a role list here is dead policy
    // (ReportingDiWiringTests.No_mapped_permission_sits_inside_a_namespace_an_authority_already_claims).
    // Who reads them is AccountingAccessService, from the company's accounting roles (AccountingUserRoles):
    //   accounting.reports.view          -> AccountingActions.ReportRead: ChiefAccountant, Accountant, Auditor
    //   accounting.reports.profitability -> AccountingActions.ProfitabilityReportRead: ChiefAccountant only
    // That keeps the intent of the old lists (Auditor and Accountant read the registers, profitability stays
    // narrower) as accounting roles. A company with no accounting role configured is decided by its policies,
    // where report-read is not bootstrap-open.
    .MapPermission(CrossBuy.BL.Reporting.InventoryReportPermissions.View,
        "Admin", "SuperAdmin", "Auditor", "Storekeeper")
    .MapPermission(CrossBuy.BL.Reporting.InventoryReportPermissions.Cost,
        "Admin", "SuperAdmin")
    .MapPermission(CrossBuy.BL.Reporting.CrmReportPermissions.View,
        "Admin", "SuperAdmin", "Auditor", "Sales")
    //   roster.reports.view              the roster schedule and planned-vs-actual datasets
    //
    // HrManager and HrOfficer are the operational roles for their own module's registers, mapped for
    // the same reason Accountant and Storekeeper are above. There is no second (cost/confidential)
    // tier here because a schedule and the hours worked against it are the same sensitivity — if
    // payroll money ever reaches this data it needs its own tier, and that is a payroll decision.
    .MapPermission(CrossBuy.BL.Reporting.RosterReportPermissions.View,
        "Admin", "SuperAdmin", "Auditor", "HrManager", "HrOfficer")
    //   hr.payroll.reports.view          the gratuity liability (HR10) - pay data, so administration only until an owner widens it
    .MapPermission(CrossBuy.BL.Reporting.HrAnalyticsCodes.PayPermission,
        "Admin", "SuperAdmin")
    //   admin.orgstructure.reports.view   the administrative structure (dbo.Hierarchicals)
    //   admin.orgstructure.reports.notes  additionally reveals the free-text Notes column
    //
    // HrManager and HrOfficer read the chart for the same reason Storekeeper reads stock: it is the
    // register of their own working domain. The NOTES tier is not given to them - a note on an
    // organisational unit is where a reorganisation-in-progress or a remark about a person is written,
    // so it stays with administration until an owner decides otherwise. Narrow or widen by editing
    // THESE lines; nothing in the platform changes.
    .MapPermission(CrossBuy.BL.Reporting.OrgStructureReportPermissions.View,
        "Admin", "SuperAdmin", "Auditor", "HrManager", "HrOfficer")
    .MapPermission(CrossBuy.BL.Reporting.OrgStructureReportPermissions.Notes,
        "Admin", "SuperAdmin")
    //   hyper.reports.view   best-selling items for a hypermarket branch: quantity sold, order
    //                        count and net sales. Sales is the operational role that runs the
    //                        shop floor, mapped for the same reason Storekeeper reads stock.
    //   hyper.reports.cost   additionally reveals COST and MARGIN on the same report, through the
    //                        per-field RequiredPermissionKey. Administration only, matching
    //                        inventory.reports.cost and accounting.reports.profitability - a
    //                        margin is the most commercially sensitive number the POS holds.
    //
    // Until these two lines existed the dataset was registered, listed and clickable, and refused
    // EVERY caller: no authority claims the "hyper." namespace, so an unmapped key is denied for
    // all. Narrow or widen by editing THESE lines; nothing in the platform changes.
    .MapPermission(CrossBuy.BL.Reporting.HyperReportPermissions.View,
        "Admin", "SuperAdmin", "Auditor", "Sales")
    .MapPermission(CrossBuy.BL.Reporting.HyperReportPermissions.Cost,
        "Admin", "SuperAdmin"));

// ---- ADR-037: THE MODULE FIELD AUTHORITY BOUNDARY ----------------------------------------------
//
// Reporting administration is authority over the REPORTING PLATFORM. It is not authority over what
// another module considers confidential. Until now it was both: the role-map evaluator answered true
// to every key for an administrator, so `reporting.administer` carried `accounting.reports.profitability`
// with it and the Accounting module was never consulted about its own margins.
//
// TWO CHANGES MAKE THE BOUNDARY REAL, and this is the second of them. The first narrowed that
// short-circuit to the `reporting.` namespace. This one puts the owning module in the path: an
// `accounting.*` key is now decided by AccountingAccessService - the same service that answers for
// posting and period control - instead of by a role map the Accounting module does not own.
//
// THE TWO MAPPINGS ABOVE FOR accounting.* NO LONGER DECIDE. They are deliberately left in place: they
// document the intended shape, and they still bound nothing wider than the module allows, because the
// module is asked second and refuses on its own terms. Delete them and behaviour does not change.
//
// LAST REGISTRATION WINS, which is how the adapter takes over from the evaluator registered inside
// AddCrossBusinessReporting. The role-map evaluator is registered by its concrete type as well, so the
// adapter can hold it for every key no module claims - reporting.*, crm.*, inventory.*, roster.* and
// admin.orgstructure.* keep answering exactly as they did.
builder.Services.AddScoped<CrossBuy.BL.Reporting.RoleMapReportPermissionEvaluator>();
// Resolved by CONCRETE type on purpose: IModuleAccessService has several implementations, so asking
// the container for "a module access service" would bind whichever registered last. Naming
// AccountingAccessService here is what guarantees the accounting authority is the accounting one.
builder.Services.AddScoped<CrossBuy.BL.Reporting.IReportModuleAuthority>(sp =>
    new CrossBuy.BL.Reporting.AccountingReportModuleAuthority(
        sp.GetRequiredService<AccountingAccessService>()));
// ---- WORK AND PROJECTS REPORTING AUTHORITY ----
//
// The SAME shape as Accounting above and for the same reason: the concrete access service is named, so
// the authority is asked of the module we meant rather than of whichever IModuleAccessService the
// container bound last. Both classes also verify Scope before deciding, so a mis-wire here denies
// instead of silently answering from the wrong module.
//
// NO MapPermission ACCOMPANIES THESE. A role-map entry for work.* or projects.* would no longer decide
// anything - the adapter hands a claimed namespace to its module and never reaches the map - and adding
// one would suggest Reporting could grant these keys by configuration. It cannot; the module does.
builder.Services.AddScoped<CrossBuy.BL.Reporting.IReportModuleAuthority>(sp =>
    new CrossBuy.BL.Reporting.WorkReportModuleAuthority(
        sp.GetRequiredService<CrossBuy.BL.TasksAccessService>()));
builder.Services.AddScoped<CrossBuy.BL.Reporting.IReportModuleAuthority>(sp =>
    new CrossBuy.BL.Reporting.ProjectsReportModuleAuthority(
        sp.GetRequiredService<CrossBuy.BL.ProjectsAccessService>()));

// The Projects SUBJECT PACK (RECONCILIATION-02), registered HERE and not inside
// AddCrossBusinessReporting because its two data sources need IProjectsAccessService - a service the
// reporting module does not own. AddCrossBusinessReporting is self-sufficient by contract and
// ReportingDiWiringTests pins that, so the coupling lives with the host that owns both modules.
// See ReportingServiceCollectionExtensions.AddProjectsReporting for the whole argument, including why
// the subject packs remain host-owned rather than part of the standalone reporting graph.
builder.Services.AddProjectsReporting();
// Work subjects require the deployed Hold schema. Enable only after readiness is proven.
if (builder.Configuration.GetValue<bool>("Reporting:Work:Enabled")) builder.Services.AddWorkReporting();
builder.Services.AddKpiReporting();
builder.Services.AddScoped<CrossBuy.BL.Reporting.IReportPermissionEvaluator,
    CrossBuy.BL.Reporting.ReportModulePermissionAdapter>();

// HR Product Batch 1 — employee onboarding. Appended in TAB-2's own region, next to the module's other
// registration. The service is scoped because it takes the request's DbContext and BusinessContext.
builder.Services.AddScoped<CrossBuy.BL.Hr.IReportClockShim, CrossBuy.BL.Hr.SystemOnboardingClock>();
builder.Services.AddScoped<CrossBuy.BL.Hr.IEmployeeOnboardingService, CrossBuy.BL.Hr.EmployeeOnboardingService>();

// HR Product Batch 2 — roster / shift management. Same TAB-2 region; scoped for the same reason.
builder.Services.AddScoped<CrossBuy.BL.Hr.IRosterClock, CrossBuy.BL.Hr.SystemRosterClock>();
builder.Services.AddScoped<CrossBuy.BL.Hr.IRosterService, CrossBuy.BL.Hr.RosterService>();

// HR Product Batch 3 — the canonical attendance baseline. AttendanceService now depends on it: it is
// what decides whether a published roster or the attendance policy defines an employee's planned
// window, and it is deliberately the only thing in the system that decides that.
builder.Services.AddScoped<CrossBuy.BL.Hr.IAttendanceBaselineResolver, CrossBuy.BL.Hr.AttendanceBaselineResolver>();

// ---- CrossBusiness Workspace (R1–R3) ----
//
// ONE line, same reasoning as the Reporting block above: this file is edited by several tabs at once and a
// multi-line block collides on every merge.
//
// The Workspace is a READ MODEL over services registered elsewhere in this file — it owns no table, no writer
// and no business rule, and it registers no hosted service. Its two extension points
// (IWorkspaceFavoritesSource / IWorkspaceActivitySource) let a module contribute rows by registering AFTER
// this call, without the Workspace learning about that module.
builder.Services.AddCrossBusinessWorkspace();

builder.Services.AddScoped<ICalendarService, CalendarService>();  // Company calendar (Metronic FullCalendar)
builder.Services.AddScoped<ICalendarInvitations, CalendarInvitations>();  // after-save bell + e-mail invite + refetch, shared by the screen and the assistant
builder.Services.AddScoped<CrossBuy.BL.TasksCalendar.IWorkspaceAgendaService, CrossBuy.BL.TasksCalendar.WorkspaceAgendaService>();
builder.Services.AddScoped<CrossBuy.BL.Uat.IUatDatasetSeeder, CrossBuy.BL.Uat.UatDatasetSeeder>();
builder.Services.AddScoped<CrossBuy.BL.TasksCalendar.ITaskChecklistService, CrossBuy.BL.TasksCalendar.TaskChecklistService>();
builder.Services.AddScoped<CrossBuy.BL.TasksCalendar.ITaskDependencyService, CrossBuy.BL.TasksCalendar.TaskDependencyService>();
builder.Services.AddScoped<CrossBuy.BL.TasksCalendar.ITaskTemplateService, CrossBuy.BL.TasksCalendar.TaskTemplateService>();
builder.Services.AddScoped<CrossBuy.BL.TasksCalendar.ITaskCalendarEventPublisher, CrossBuy.BL.TasksCalendar.TaskCalendarEventPublisher>();
builder.Services.AddScoped<CrossBuy.BL.TasksCalendar.ITaskNotificationService, CrossBuy.BL.TasksCalendar.TaskNotificationService>();
builder.Services.AddScoped<CrossBuy.BL.TasksCalendar.ITaskEscalationService, CrossBuy.BL.TasksCalendar.TaskEscalationService>();   // overdue -> direct-manager escalation
// SHF-01 shared-file change, approved for this closure and bounded to ONE call: the Tasks/Calendar
// worker composition. It registers ITaskOverdueSweepService, which had an implementation and tests but
// no registration and therefore no caller. Nothing above or below is reordered.
CrossBuy.BL.TasksCalendar.TasksCalendarRegistration.AddTasksCalendarWorkers(builder.Services);
builder.Services.AddScoped<CrossBuy.BL.TasksCalendar.ICalendarSchedulingService, CrossBuy.BL.TasksCalendar.CalendarSchedulingService>();
builder.Services.AddScoped<ICompanyService, CompanyService>();
builder.Services.AddScoped<IJobTitles, JobTitleService>();
builder.Services.AddScoped<IAdministrativeBodiesCompanyService, AdministrativeBodiesCompanyService>();
builder.Services.AddScoped<IAdministrativeStructureService, AdministrativeStructureService>();
builder.Services.AddScoped<IPolicesService, PolicesService>();
builder.Services.AddScoped<INotificationService, NotificationService>();
builder.Services.AddScoped<IChatService, ChatService>();
builder.Services.AddScoped<ILeaveDashboardService, LeaveDashboardService>();
builder.Services.AddScoped<ILeaveAccrualService, LeaveAccrualService>();
builder.Services.AddScoped<IHrDocumentService, HrDocumentService>();
builder.Services.AddScoped<IRecruitmentService, RecruitmentService>();   // Recruitment R0 — hiring pipeline + required-document catalog
builder.Services.AddScoped<IFinalSettlementService, FinalSettlementService>();
builder.Services.AddScoped<IHolidayService, HolidayService>();
builder.Services.AddScoped<IAttendanceService, AttendanceService>();
// ---- Accounting authorization composition (Phase 3B). The MINIMUM registration chain the two
//      Accounting controllers need to resolve at runtime — nothing broader. Deliberately NOT the
//      full Platform Kernel composition, AI, certification-runtime or module DI, which stay deferred.
builder.Services.AddScoped<CrossBuy.BL.Platform.ICompanyScopeHolder, CrossBuy.BL.Platform.CompanyScopeHolder>();
builder.Services.AddScoped<CrossBuy.BL.Platform.IBusinessContextFactory, CrossBuy.BL.Platform.BusinessContextFactory>();
builder.Services.AddScoped<CrossBuy.BL.Platform.IBusinessContextAccessor, CrossBuy.BL.Platform.BusinessContextAccessor>();
// this branch at all — AssertSafe above has already refused a certification database on a
// non-certification host, so this can only ever be true for the certification dataset.
var certificationRuntime = CrossBuy.BL.Platform.CertificationDataContract.IsCertificationRuntime(
    builder.Environment.IsDevelopment(),
    Environment.GetEnvironmentVariable(CrossBuy.BL.Platform.CertificationDataContract.EnableEnvironmentVariable),
    builder.Configuration.GetConnectionString("DefaultConnection"));

// The SAME decision the registrations below use is carried to /BusinessEventMonitor/Runtime, which the
// determinism gate reads to choose its contract. Registering the resolved value (rather than letting the
// endpoint re-evaluate it) is what guarantees "certification mode" and "writers suppressed" always
// describe this one process.
builder.Services.AddSingleton(new CrossBuy.BL.Platform.CertificationRuntimeState(certificationRuntime));

builder.Services.AddSingleton<CrossBuy.BL.Platform.ISecurityAuditSink, CrossBuy.BL.Platform.SecurityAuditSink>();   // GAPS §21 0.11
builder.Services.AddSingleton<CrossBuy.BL.Platform.ICompanyBypassAudit>(sp => new CrossBuy.BL.Platform.LoggingCompanyBypassAudit(
    sp.GetRequiredService<ILogger<CrossBuy.BL.Platform.LoggingCompanyBypassAudit>>(), sp.GetRequiredService<CrossBuy.BL.Platform.ISecurityAuditSink>()));
builder.Services.AddSingleton<CrossBuy.BL.Platform.ICompanyBypassPolicy, CrossBuy.BL.Platform.CompanyBypassPolicy>();
builder.Services.AddSingleton<CrossBuy.BL.Platform.IRuntimeInstanceInfo, CrossBuy.BL.Platform.RuntimeInstanceInfo>();
// Stage 0 Batch B — single-worker-process control. The gate holds ONE application lock for the
// process lifetime, so a second instance stays on standby instead of duplicating background work.
// Singleton for that reason: a scoped gate would take a new lock per request. The concrete type is
// registered too because WorkerGate is IAsyncDisposable and the lease must be released once, by the
// same instance that took it.
builder.Services.Configure<CrossBuy.BL.Platform.RuntimeOptions>(builder.Configuration.GetSection("Runtime"));

// COMPANY PINS COME FROM CONFIGURATION, NEVER FROM A COMPILED CONSTANT.
//
// PublicCatalogOptions documented itself as reading the "Store" section "and nowhere else", but no
// binding existed: IOptions<> handed out the class default and the section in appsettings.json was
// read by nothing. The storefront was therefore still pinned by a literal, just one that had moved.
// PosCompanyOptions is registered beside it so the same gap cannot open twice.
builder.Services.Configure<CrossBuy.Models.Platform.PublicCatalogOptions>(builder.Configuration.GetSection("Store"));
builder.Services.Configure<CrossBuy.Models.Platform.PosCompanyOptions>(builder.Configuration.GetSection("Pos"));
builder.Services.AddSingleton<CrossBuy.BL.Platform.WorkerGate>();
builder.Services.AddSingleton<CrossBuy.BL.Platform.IWorkerGate>(sp => sp.GetRequiredService<CrossBuy.BL.Platform.WorkerGate>());

// The company list every multi-company worker iterates. SCOPED, because it reads CrossDbContext.
//
// This was MISSING, and three committed workers already resolved it with GetRequiredService:
// TaskGeneratorHostedService, TaskScheduleMatchHostedService and TaskEscalationHostedService. An
// unregistered GetRequiredService throws, each of those catches and logs inside its own tick loop, and
// the result was three workers that failed on every cycle forever while looking like they were running.
// Their tests did not catch it because they inject a stub company scope instead of resolving one.
builder.Services.AddScoped<CrossBuy.BL.Platform.IWorkerCompanyScope, CrossBuy.BL.Platform.WorkerCompanyScope>();
builder.Services.AddScoped<CrossBuy.BL.Platform.ICompanyIsolationBypass, CrossBuy.BL.Platform.CompanyIsolationBypass>();
builder.Services.AddScoped<CrossBuy.BL.Platform.IEventDispatchStore, CrossBuy.BL.Platform.SqlEventDispatchStore>();            // ADR-003: per-consumer outbox state
builder.Services.AddScoped<CrossBuy.BL.Platform.IBusinessEventService, CrossBuy.BL.Platform.BusinessEventService>();           // ADR-001: in-transaction event recording
builder.Services.AddScoped<CrossBuy.BL.Platform.IPlatformAdminIdentity, CrossBuy.BL.Platform.IdentityPlatformAdminIdentity>();
builder.Services.AddSingleton<CrossBuy.BL.Platform.IPlatformPermissionVocabulary, CrossBuy.BL.ModulePermissions.HrPermissionVocabulary>();
builder.Services.AddSingleton<CrossBuy.BL.Platform.IPlatformPermissionVocabulary, CrossBuy.BL.ModulePermissions.ProjectsPermissionVocabulary>();
builder.Services.AddSingleton<CrossBuy.BL.Platform.IPlatformPermissionVocabulary, CrossBuy.BL.ModulePermissions.TasksPermissionVocabulary>();
builder.Services.AddSingleton<CrossBuy.BL.Platform.IPlatformPermissionVocabulary, CrossBuy.BL.ModulePermissions.CommunicationPermissionVocabulary>();
builder.Services.AddSingleton<CrossBuy.BL.Platform.IPlatformPermissionVocabulary, CrossBuy.BL.ModulePermissions.HospitalPermissionVocabulary>();   // H192: hospital roles become assignable (owner-approved 2026-11-18)
builder.Services.AddSingleton<CrossBuy.BL.Platform.IPlatformPermissionVocabularyRegistry, CrossBuy.BL.Platform.PlatformPermissionVocabularyRegistry>();
builder.Services.AddScoped<CrossBuy.BL.Platform.IPlatformGrantWriter, CrossBuy.BL.Platform.PlatformGrantWriter>();
builder.Services.AddScoped<CrossBuy.BL.Platform.ITimelineProjectionService, CrossBuy.BL.Platform.TimelineProjectionService>(); // the ONLY timeline read path
builder.Services.AddScoped<CrossBuy.BL.Platform.ILegacyTimelineAdapter, CrossBuy.BL.Platform.SalesInvoiceLegacyTimelineAdapter>();
builder.Services.AddScoped<CrossBuy.BL.Platform.ILegacyTimelineAdapter, CrossBuy.BL.Platform.CustomerLegacyTimelineAdapter>();               // slice 2
builder.Services.AddScoped<CrossBuy.BL.Platform.ILegacyTimelineAdapter, CrossBuy.BL.Platform.PurchaseInvoiceLegacyTimelineAdapter>();       // slice 2
builder.Services.AddScoped<CrossBuy.BL.Platform.ILegacyTimelineAdapter, CrossBuy.BL.Platform.ManufWorkOrderLegacyTimelineAdapter>();        // slice 2
builder.Services.AddScoped<CrossBuy.BL.Platform.ILegacyTimelineAdapter, CrossBuy.BL.Platform.SalesReturnLegacyTimelineAdapter>();            // returns: registry said SupportsTimeline, nothing ever read the history
builder.Services.AddScoped<CrossBuy.BL.Platform.ILegacyTimelineAdapter, CrossBuy.BL.Platform.PurchaseReturnLegacyTimelineAdapter>();
builder.Services.AddScoped<CrossBuy.BL.Platform.ILegacyTimelineAdapter, CrossBuy.BL.Platform.ReceiptLegacyTimelineAdapter>();                // money documents: no entity family existed at all
builder.Services.AddScoped<CrossBuy.BL.Platform.ILegacyTimelineAdapter, CrossBuy.BL.Platform.PaymentLegacyTimelineAdapter>();
builder.Services.AddScoped<CrossBuy.BL.Platform.IBusinessEventMonitorService, CrossBuy.BL.Platform.BusinessEventMonitorService>(); // Stage 0 Batch B: operator read model + guarded retry

// The transactional-outbox dispatcher. Nothing else drains BusinessEventDispatch, so without this the
// timeline, notification and AI consumers are constructed by no one and the fan-out is inert.
//
// Options bind from Platform:EventDispatch; every value has a safe class default, so a deployment with
// no section behaves exactly as the committed defaults describe.
//
// SUPPRESSED IN CERTIFICATION RUNTIME. The dispatcher mutates state - it claims rows, writes timeline
// and notification projections, and advances per-consumer dispatch state - and a conformance capture
// must OBSERVE stable data rather than consume it, or two runs of the same page disagree.
// `certificationRuntime` is the value HEAD already computes and carries; it is true only when
// development, the explicit opt-in variable and the certification catalogue ALL agree, so this cannot
// accidentally disable the dispatcher on a normal host. Only this worker is gated here.
builder.Services.Configure<CrossBuy.BL.Platform.BusinessEventDispatchOptions>(
    builder.Configuration.GetSection("Platform:EventDispatch"));
if (!certificationRuntime) builder.Services.AddHostedService<CrossBuy.BL.Platform.BusinessEventDispatchWorker>();
builder.Services.AddScoped<CrossBuy.BL.Platform.IRequestCompanyResolver, CrossBuy.BL.Platform.RequestCompanyResolver>();   // D1/CORRECTION-005: validated company source
builder.Services.AddScoped<CrossBuy.BL.Platform.IPlatformRoleDirectory, CrossBuy.BL.Platform.PlatformRoleDirectory>();
builder.Services.AddScoped<CrossBuy.BL.Platform.IOrgHierarchy, CrossBuy.BL.Platform.OrgHierarchy>();
builder.Services.AddScoped<CrossBuy.BL.Platform.IBootstrapAccessPolicyReader, CrossBuy.BL.Platform.BootstrapAccessPolicyReader>();
// Q8: per-module role enforcement, a company setting only platform security may change.
builder.Services.AddScoped<CrossBuy.BL.Platform.IModuleRoleEnforcement, CrossBuy.BL.Platform.ModuleRoleEnforcement>();

// Each access service behind the concrete type, its module interface, and IModuleAccessService — the
// last is what AccountingApiAuthorization resolves by scope, and what ApiPermAttribute asks for HR.
builder.Services.AddScoped<AccountingAccessService>();
builder.Services.AddScoped<IAccountingAccessService>(sp => sp.GetRequiredService<AccountingAccessService>());
builder.Services.AddScoped<CrossBuy.BL.Platform.IModuleAccessService>(sp => sp.GetRequiredService<AccountingAccessService>());
builder.Services.AddScoped<HrAccessService>();
builder.Services.AddScoped<IHrAccessService>(sp => sp.GetRequiredService<HrAccessService>());
builder.Services.AddScoped<CrossBuy.BL.Platform.IModuleAccessService>(sp => sp.GetRequiredService<HrAccessService>());

// The accounting API gate. It resolves the accounting module out of IEnumerable<IModuleAccessService>
// by scope, so it adds no permission rule of its own and cannot drift from the MVC screens decisions.
builder.Services.AddScoped<IAccountingApiAuthorization, AccountingApiAuthorization>();

// Accounting period control (close / soft-close / reopen). The posting GUARD already lives in
// JournalEntryService, the platform's only GL writer; this is the governed control around it -
// company-scoped, actor-recorded, readiness-gated, with its own history.
builder.Services.AddScoped<IAccountingPeriodControlService, AccountingPeriodControlService>();

// Projects authorization (Phase 3C-1). ProjectsAccessService needs the role directory and the
// accounting service, both already registered above, so this adds only the Projects surface.
builder.Services.AddScoped<ProjectsAccessService>();
builder.Services.AddScoped<IProjectsAccessService>(sp => sp.GetRequiredService<ProjectsAccessService>());
builder.Services.AddScoped<CrossBuy.BL.Platform.IModuleAccessService>(sp => sp.GetRequiredService<ProjectsAccessService>());
builder.Services.AddScoped<ILeaveWorkflowService, LeaveWorkflowService>();
builder.Services.AddScoped<IEmployeeRequestService, EmployeeRequestService>();
// Approval convergence: committed HR and Inventory producers and their rules.
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.InventoryApprovalRule>();
builder.Services.AddProjectBillingApprovalWork();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.LeaveApprovalRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.LeaveApprovalAdvanceCloseRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.EmployeeRequestApprovalRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.EmployeeRequestApprovalAdvanceCloseRule>();

builder.Services.AddScoped<IAppraisalService, AppraisalService>();
builder.Services.AddScoped<ITrainingService, TrainingService>();
builder.Services.AddScoped<IBrandService, BrandService>();
builder.Services.AddScoped<ICrmCustomFieldService, CrmCustomFieldService>();
builder.Services.AddScoped<ICrmAutomationService, CrmAutomationService>();
builder.Services.AddScoped<IProjectService, ProjectService>();
// STARTUP FIX, on the repository owner's instruction. BoqService took a dependency on
// IConstructionAuditService (CrossBuy/BL/Construction/, an untracked slice) and nothing registered it, so
// DI validation refused to build the container and the application would not start at all:
//
//   AggregateException: Error while validating the service descriptor 'ServiceType: CrossBuy.BL.IBoqService
//   ... Unable to resolve service for type 'CrossBuy.BL.Construction.IConstructionAuditService' while
//   attempting to activate 'CrossBuy.BL.BoqService'.
//
// SCOPED, because ConstructionAuditService(CrossDbContext) holds the request's DbContext and nothing else;
// a singleton would capture that context across requests. Placed immediately beside the same tab's own
// IBoqService line rather than in a new block, per SHF-01: append in the tab's region, reorder nothing.
//
// ISubcontractScopeService is registered here because subcontract certificate approval and posting
// enforce the C1 line-to-header cap. Commercial revisions are a separate C7 workflow consumed by
// variation approval.
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionAuditService,
                           CrossBuy.BL.Construction.ConstructionAuditService>();
builder.Services.AddScoped<CrossBuy.BL.Construction.ISubcontractScopeService,
                           CrossBuy.BL.Construction.SubcontractScopeService>();
builder.Services.AddScoped<CrossBuy.BL.Construction.ICommercialRevisionService,
                           CrossBuy.BL.Construction.CommercialRevisionService>();
builder.Services.AddScoped<IBoqService, BoqService>();   // Projects & Contracting P1 BOQ
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionBudgetPolicyService,
                           CrossBuy.BL.Construction.ConstructionBudgetPolicyService>();
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionBudgetVersionService,
                           CrossBuy.BL.Construction.ConstructionBudgetVersionService>();
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionFinancialSourceService,
                           CrossBuy.BL.Construction.ConstructionFinancialSourceService>();
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionOrderAllocationService,
                           CrossBuy.BL.Construction.ConstructionOrderAllocationService>();
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionCommitmentReservationService,
                           CrossBuy.BL.Construction.ConstructionCommitmentReservationService>();
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionBudgetExceptionService,
                           CrossBuy.BL.Construction.ConstructionBudgetExceptionService>();
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionPurchaseDraftService,
                           CrossBuy.BL.Construction.ConstructionPurchaseDraftService>();
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionPurchaseApprovalService,
                           CrossBuy.BL.Construction.ConstructionPurchaseApprovalService>();
builder.Services.AddScoped<CrossBuy.BL.Construction.ConstructionPurchaseApprovalService>(sp => (CrossBuy.BL.Construction.ConstructionPurchaseApprovalService)sp.GetRequiredService<CrossBuy.BL.Construction.IConstructionPurchaseApprovalService>());
builder.Services.AddScoped<CrossBuy.BL.Construction.ConstructionReservationRebaseRequestService>();
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionRebaseWorkspaceService, CrossBuy.BL.Construction.ConstructionRebaseWorkspaceService>();
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionPurchaseEditorService,
                           CrossBuy.BL.Construction.ConstructionPurchaseEditorService>();
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionPartialInvoiceService>(sp => new CrossBuy.BL.Construction.ConstructionPartialInvoiceService(
    sp.GetRequiredService<CrossDbContext>(), sp.GetRequiredService<IProjectsAccessService>(),
    sp.GetRequiredService<InventoryAccessService>(), sp.GetRequiredService<CrossBuy.BL.Construction.IConstructionAuditService>(),
    sp.GetRequiredService<ICurrencyRounding>(), sp.GetRequiredService<IPayableService>()));
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionActualCostWorkspace, CrossBuy.BL.Construction.ConstructionActualCostWorkspace>();
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionConsumptionWorkspace, CrossBuy.BL.Construction.ConstructionConsumptionWorkspace>();
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionCompanyPolicyWorkspace, CrossBuy.BL.Construction.ConstructionCompanyPolicyWorkspace>();
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionBudgetTransferPreview, CrossBuy.BL.Construction.ConstructionBudgetTransferPreview>();
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionCostForecastService, CrossBuy.BL.Construction.ConstructionCostForecastService>();
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionWarehouseExceptionRequests, CrossBuy.BL.Construction.ConstructionWarehouseExceptionRequests>();
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionWarehouseExceptionDecisions, CrossBuy.BL.Construction.ConstructionWarehouseExceptionDecisions>();
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionWarehouseExceptionWorkspace, CrossBuy.BL.Construction.ConstructionWarehouseExceptionWorkspace>();
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionRebasedWarehouseConsentService, CrossBuy.BL.Construction.ConstructionRebasedWarehouseConsentService>();
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionRebasedWarehouseConsentWorkspace, CrossBuy.BL.Construction.ConstructionRebasedWarehouseConsentWorkspace>();
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionCostForecastWorkspace, CrossBuy.BL.Construction.ConstructionCostForecastWorkspace>();
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionBudgetTransferRequests, CrossBuy.BL.Construction.ConstructionBudgetTransferRequestService>();
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionBudgetTransferDecisions, CrossBuy.BL.Construction.ConstructionBudgetTransferDecisionService>();
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionBudgetTransferApplications, CrossBuy.BL.Construction.ConstructionBudgetTransferApplicationService>();
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionActualCostService,
                           CrossBuy.BL.Construction.ConstructionActualCostService>();
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionMaterialConsumptionService,
                           CrossBuy.BL.Construction.ConstructionMaterialConsumptionService>();
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionBudgetExposureService,
                           CrossBuy.BL.Construction.ConstructionBudgetExposureService>();
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionWarehouseAccess,
                           CrossBuy.BL.Construction.ConstructionWarehouseAccess>();
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionStructureService,
                           CrossBuy.BL.Construction.ConstructionStructureService>();
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionDailySiteReportService,
                           CrossBuy.BL.Construction.ConstructionDailySiteReportService>();
builder.Services.AddScoped<IContractService, ContractService>();   // Projects & Contracting P2 contract (advance/retention)
builder.Services.AddScoped<IProgressService, ProgressService>();   // Projects & Contracting P3 execution/progress (operational)
builder.Services.AddScoped<IProgressBillingService, ProgressBillingService>();   // Projects & Contracting P4 progress billing (المستخلص)

// Project closeout. Scoped like every service that reads through the request DbContext. It starts
// nothing and registers one service: the readiness authority the screen and the close command SHARE,
// so a project cannot be closed down a path that never asked whether it could be.
builder.Services.AddScoped<IProjectCloseoutService, ProjectCloseoutService>();
builder.Services.AddScoped<IProjectMaterialIssueService, ProjectMaterialIssueService>();   // Projects & Contracting P5-أ material issue (actual cost)
builder.Services.AddScoped<IProjectLaborService, ProjectLaborService>();   // Projects & Contracting P5-ب project labor (actual cost)
builder.Services.AddScoped<IProjectBudgetService, ProjectBudgetService>();   // Projects & Contracting P6-أ budget-vs-actual report (read-only)
builder.Services.AddScoped<ISubcontractBillingService, SubcontractBillingService>();   // Projects & Contracting P6-ج subcontractor billing
builder.Services.AddScoped<IVariationOrderService, VariationOrderService>();   // Projects & Contracting P6-د variation orders
builder.Services.AddScoped<IEquipmentDepreciationService, EquipmentDepreciationService>();   // Projects & Contracting P6-هـ owned-equipment depreciation allocation
builder.Services.AddScoped<IMaintenanceService, MaintenanceService>();
builder.Services.AddScoped<IPosSetupService, PosSetupService>();
builder.Services.AddScoped<IPosOrderService, PosOrderService>();
builder.Services.AddScoped<KdsBoardService>();   // kitchen board: the expo pass, prep-time targets, and the board signal the page assistant reads
builder.Services.AddScoped<IPosCouponService, PosCouponService>();   // HM-26: basket coupons with redemption limits
builder.Services.AddScoped<IPosPromotionEngine, PosPromotionEngine>();   // HM-12: the "Promotions" capability's first consumer
builder.Services.AddScoped<IPosSalesAnalytics, PosSalesAnalytics>();   // shared per-item sales + COGS (hyper reports + restaurant menu engineering)
builder.Services.AddScoped<SelfOrderService>();   // QR self-ordering — anonymous guest lane, reuses IPosOrderService + IPosSetupService
builder.Services.AddScoped<IGiftCardService, GiftCardService>();   // gift cards / stored value — issue posts GL liability via JournalEntryService
// POS authorization (Phase 3C-2). Three registrations, not one: the concrete type, the module
// interface used by POS screens, and IModuleAccessService — the last is how the platform finds
// POS by scope, and without it the service resolves fine while authorizing nothing.
builder.Services.AddScoped<PosAccessService>();
builder.Services.AddScoped<IPosAccessService>(sp => sp.GetRequiredService<PosAccessService>());
builder.Services.AddScoped<CrossBuy.BL.Platform.IModuleAccessService>(sp => sp.GetRequiredService<PosAccessService>());

// Tasks authorization (Phase 3C-4). TasksAccessService asks the platform permission provider for
// the linked-entity check, so the provider and the entity registry it reads come with it.
builder.Services.AddScoped<CrossBuy.BL.Platform.IEntityRegistry, CrossBuy.BL.Platform.EntityRegistry>();

// Global cross-entity search: fans out over the registry's per-type search, gated by each module's
// IModuleAccessService (the kernel doc named Search as a planned reuser of that one permission engine).
builder.Services.AddScoped<CrossBuy.BL.Platform.IGlobalSearchService, CrossBuy.BL.Platform.GlobalSearchService>();
// Which SYSTEMS and screens a person may open — one rule, asked by the opening screen and by the
// header search box. It takes every IModuleAccessService and is not one itself, so there is no cycle.
builder.Services.AddScoped<CrossBuy.BL.Platform.ISystemVisibility, CrossBuy.BL.Platform.SystemVisibility>();

// ---- Central Document Platform: the SHARED SECURITY SPINE only ----
//
// No document schema, no versions, no metadata, no events - those belong to the document domain and are
// not registered here. What is registered is the seam that domain will call, so it does not have to
// reopen the tenant/owner decisions to build on it.
//
// The resolver takes EVERY IDocumentOwnerResolver and EVERY IModuleAccessService, so onboarding a family
// is one registration below rather than an edit to the resolver: the centre never learns a module name.
builder.Services.AddScoped<CrossBuy.BL.Platform.IDocumentOwnerResolver, CrossBuy.BL.EmployeeDocumentOwnerResolver>();
builder.Services.AddScoped<CrossBuy.BL.Platform.IDocumentOwnerResolver, CrossBuy.BL.Platform.CustomerDocumentOwnerResolver>();
builder.Services.AddScoped<CrossBuy.BL.Platform.IDocumentAccessResolver, CrossBuy.BL.Platform.DocumentAccessResolver>();

// Storage lives OUTSIDE wwwroot, deliberately: anything under the web root is reachable by
// UseStaticFiles, and a static pipeline cannot ask who is calling. A file stored here has no URL at all.
// Singleton because it holds only a root path. Nothing is migrated onto it in this batch.
builder.Services.AddSingleton<CrossBuy.BL.Platform.IDocumentStorage>(_ =>
    new CrossBuy.BL.Platform.LocalDocumentStorage(
        System.IO.Path.Combine(builder.Environment.ContentRootPath, "App_Data", "documents")));

// ---------------- Communication Platform (ADR-030) — ACTIVATED ----------------
//
// Dormant until now: the code, the EF mapping (CrossDbContext -> CommunicationModel.Configure) and the
// schema slice were all committed, but nothing registered the services, so every platform service
// resolved to null and every consumer reported the platform "not activated".
//
// WHY IT IS SAFE TO ACTIVATE, audited before flipping it on:
//   * EVERY registration inside is AddScoped. There is NO AddHostedService and NO BackgroundService in
//     AddCommunicationPlatform, so activation starts no worker and no timer. Nothing begins polling.
//   * It needs IEntityRegistry (the line above), IOrgHierarchy, IPlatformPermissionProvider and
//     ITimelineProjectionService. All four are already registered here and all are Scoped.
//   * The business-event bridge is NOT part of this call. AddCommunicationPlatform binds
//     NullCommBusinessEventBridge; the real PlatformBusinessEventBridge is a SEPARATE opt-in
//     (UseBusinessEventBridge) and is deliberately NOT called, because it makes RecordAsync a hard
//     dependency of every comment and CLAUDE.md records that coupling failing a whole screen when a
//     kernel table is missing (HM-D44/D45, HM-D53). Coordinate with the kernel owner before enabling it.
//
// SQL BEFORE CODE: deploy/sql/communication_platform_slice_001.sql (14 additive tables, idempotent) is
// applied first. Re-running it creates nothing, which is how it is meant to behave.
CrossBuy.BL.Communication.CommunicationPlatformRegistration.AddCommunicationPlatform(builder.Services, builder.Configuration);

// Client Portal (TAB-3). ONE registration extension method, per SHF-01. It registers the external
// identity resolver and the scoped read service - and deliberately no internal access service, so
// the container cannot hand a portal request the means to answer an employee question.
CrossBuy.BL.Portal.PortalRegistration.AddClientPortal(builder.Services);

// Central Document Platform (TAB-3). ONE registration extension method, per SHF-01. It registers a
// single scoped service and starts nothing - no hosted service, no timer, no sweep. It depends on the
// document spine registered above and never re-registers it.
CrossBuy.BL.Documents.DocumentPlatformRegistration.AddDocumentPlatform(builder.Services);
builder.Services.AddScoped<CrossBuy.BL.Platform.IPlatformPermissionProvider, CrossBuy.BL.Platform.PlatformPermissionProvider>();
builder.Services.AddScoped<CrossBuy.BL.Platform.IModulePermissionAdapter, CrossBuy.BL.Platform.DefaultPermissionAdapter>();

// The ten per-module adapters. Until now DefaultPermissionAdapter above was the ONLY registration, so
// PlatformPermissionProvider found no adapter for any scope but "None" and denied - correctly and fail
// closed, but for a configuration reason rather than a policy one. That denied 11 of the 14 registered
// entities, including all six that support a timeline, which is why the governed recent feed came back
// empty for every caller regardless of what they were entitled to see.
//
// NO SEMANTIC CHANGE. Each adapter delegates to its module's existing IModuleAccessService; the mapping
// from the three canonical platform actions onto module action strings was written with the adapters and
// is not touched here. Registering them lets the module answer instead of the platform refusing to ask.
//
// STILL FAIL CLOSED, in two ways worth stating because both look like bugs from outside:
//   * a scope with no adapter is unchanged - it denies, and PlatformPermissionVocabularyTests holds that;
//   * an adapter whose module has no IModuleAccessService registered denies too, naming the module. Four
//     are in that state today (Inventory, Manufacturing which delegates to Inventory, Crm, Communication):
//     their access services exist but are not registered as IModuleAccessService. Registering the adapter
//     changes only WHICH honest denial they get, never whether they are denied.
builder.Services.AddScoped<CrossBuy.BL.Platform.IModulePermissionAdapter, CrossBuy.BL.ModulePermissions.AccountingPermissionAdapter>();
builder.Services.AddScoped<CrossBuy.BL.Platform.IModulePermissionAdapter, CrossBuy.BL.ModulePermissions.InventoryPermissionAdapter>();
builder.Services.AddScoped<CrossBuy.BL.Platform.IModulePermissionAdapter, CrossBuy.BL.ModulePermissions.ManufacturingPermissionAdapter>();
builder.Services.AddScoped<CrossBuy.BL.Platform.IModulePermissionAdapter, CrossBuy.BL.ModulePermissions.CrmPermissionAdapter>();
builder.Services.AddScoped<CrossBuy.BL.Platform.IModulePermissionAdapter, CrossBuy.BL.ModulePermissions.PosPermissionAdapter>();
builder.Services.AddScoped<CrossBuy.BL.Platform.IModulePermissionAdapter, CrossBuy.BL.ModulePermissions.HrPermissionAdapter>();
builder.Services.AddScoped<CrossBuy.BL.Platform.IModulePermissionAdapter, CrossBuy.BL.ModulePermissions.ProjectsPermissionAdapter>();
builder.Services.AddScoped<CrossBuy.BL.Platform.IModulePermissionAdapter, CrossBuy.BL.ModulePermissions.CalendarPermissionAdapter>();
builder.Services.AddScoped<CrossBuy.BL.Platform.IModulePermissionAdapter, CrossBuy.BL.ModulePermissions.TasksPermissionAdapter>();
builder.Services.AddScoped<CrossBuy.BL.Platform.IModulePermissionAdapter, CrossBuy.BL.ModulePermissions.CommunicationPermissionAdapter>();

// Func<>, NOT the provider itself: the provider's adapters depend on IEnumerable<IModuleAccessService>,
// which contains this very service — a cycle that hung startup with no exception. The Func defers
// resolution past construction.
builder.Services.AddScoped<Func<CrossBuy.BL.Platform.IPlatformPermissionProvider>>(
    sp => () => sp.GetRequiredService<CrossBuy.BL.Platform.IPlatformPermissionProvider>());

builder.Services.AddScoped<CrossBuy.BL.TasksAccessService>();
builder.Services.AddScoped<CrossBuy.BL.ITasksAccessService>(sp => sp.GetRequiredService<CrossBuy.BL.TasksAccessService>());
builder.Services.AddScoped<CrossBuy.BL.Platform.IModuleAccessService>(sp => sp.GetRequiredService<CrossBuy.BL.TasksAccessService>());

builder.Services.AddScoped<CrossBuy.BL.CalendarAccessService>();
builder.Services.AddScoped<CrossBuy.BL.ICalendarAccessService>(sp => sp.GetRequiredService<CrossBuy.BL.CalendarAccessService>());
builder.Services.AddScoped<CrossBuy.BL.Platform.IModuleAccessService>(sp => sp.GetRequiredService<CrossBuy.BL.CalendarAccessService>());

// Hospital (industry pack H1): access service + platform adapter, the same two layers as every module.
// An adapter without the access service denies with "No IModuleAccessService registered for scope".
builder.Services.AddScoped<CrossBuy.BL.HospitalAccessService>();
builder.Services.AddScoped<CrossBuy.BL.IHospitalAccessService>(sp => sp.GetRequiredService<CrossBuy.BL.HospitalAccessService>());
builder.Services.AddScoped<CrossBuy.BL.Platform.IModuleAccessService>(sp => sp.GetRequiredService<CrossBuy.BL.HospitalAccessService>());
builder.Services.AddScoped<CrossBuy.BL.Platform.IModulePermissionAdapter, CrossBuy.BL.ModulePermissions.HospitalPermissionAdapter>();
builder.Services.AddScoped<CrossBuy.BL.Hospital.HospitalFacilityService>();
// Hospital H2: the patient registry.
builder.Services.AddScoped<CrossBuy.BL.Hospital.HospitalPatientService>();
// Hospital H3: accommodation (admit, transfer, discharge).
builder.Services.AddScoped<CrossBuy.BL.Hospital.HospitalAdmissionService>();
// Hospital H4: outpatient (practitioners, appointments, clinics board).
builder.Services.AddScoped<CrossBuy.BL.Hospital.HospitalOutpatientService>();
// Hospital H5: the consultation (worklist, encounter, diagnoses, prescription).
builder.Services.AddScoped<CrossBuy.BL.Hospital.HospitalConsultationService>();
// Hospital H6: billing and the cashier; the GL is reached only through the accounting journal engine.
builder.Services.AddScoped<CrossBuy.BL.Hospital.IHospitalLedger, CrossBuy.BL.Hospital.HospitalJournalLedger>();
// Hospital H7: price lists (the main list is the card price; every other list has one currency and a rule).
builder.Services.AddScoped<CrossBuy.BL.Hospital.HospitalPricingService>();
builder.Services.AddScoped<CrossBuy.BL.Hospital.HospitalBillingService>();
// Hospital H8: the laboratory (orders from signed visits, two-step results, critical values).
builder.Services.AddScoped<CrossBuy.BL.Hospital.HospitalLabService>();
builder.Services.AddScoped<CrossBuy.BL.Hospital.HospitalLabAlertService>();
builder.Services.AddScoped<CrossBuy.BL.Hospital.HospitalRadiologyService>();
builder.Services.AddScoped<CrossBuy.BL.Hospital.HospitalPharmacyService>();

// Communication, registered exactly as the five module access services above are: the concrete type,
// the module's own interface, and IModuleAccessService - all three resolving the SAME scoped instance.
//
// This is the layer the Communication scope was missing. CommunicationPermissionAdapter has been
// registered since the adapters landed, but an adapter with no IModuleAccessService behind it denies
// with "No IModuleAccessService is registered for scope 'Communication'" - fail closed and honest,
// but the module was never actually asked. Now it is.
//
// It takes no IPlatformPermissionProvider, so it adds nothing to the resolution cycle that
// TasksAccessService and CalendarAccessService break with Func<>.
// Answering a meeting invitation carried by a mail message. Scoped: it takes the request's
// DbContext and reads the message through ICommService so the company predicate applies.
builder.Services.AddScoped<CrossBuy.BL.IMailInviteResponder, CrossBuy.BL.MailInviteResponder>();
builder.Services.AddScoped<CrossBuy.BL.CommunicationAccessService>();
builder.Services.AddScoped<CrossBuy.BL.ICommunicationAccessService>(sp => sp.GetRequiredService<CrossBuy.BL.CommunicationAccessService>());
builder.Services.AddScoped<CrossBuy.BL.Platform.IModuleAccessService>(sp => sp.GetRequiredService<CrossBuy.BL.CommunicationAccessService>());
// TM-1: task management. CONSTRUCTED EXPLICITLY so the Hold dependencies cannot go missing quietly.
//
// TaskService has two constructors and .NET DI picks the greediest one it can SATISFY. If any of the
// four Hold dependencies were ever unregistered, DI would silently fall back to the three-argument
// constructor and every Hold operation would refuse with "Hold operations require the business event
// service" - a capability switching itself off with no startup error and no symptom until somebody
// tried to pause a task. Naming them here turns that into a container-build failure instead.
// Source authorization for the converged Inventory approval work. Project billing is not activated.
builder.Services.AddScoped<CrossBuy.BL.Platform.ITaskSourceVisibilityProvider, CrossBuy.BL.Platform.InventoryApprovalTaskVisibilityProvider>();
builder.Services.AddScoped<CrossBuy.BL.Platform.ITaskSourceReadEntranceProvider, CrossBuy.BL.Platform.InventoryApprovalTaskVisibilityProvider>();
builder.Services.AddScoped<CrossBuy.BL.Platform.ITaskSourceVisibility, CrossBuy.BL.Platform.TaskSourceVisibility>();
builder.Services.AddScoped<CrossBuy.BL.Platform.ITaskSourceReadEntrance, CrossBuy.BL.Platform.TaskSourceReadEntrance>();
builder.Services.AddScoped<Func<CrossBuy.BL.Platform.ITaskSourceVisibility>>(sp => () => sp.GetRequiredService<CrossBuy.BL.Platform.ITaskSourceVisibility>());
builder.Services.AddScoped<Func<CrossBuy.BL.Platform.ITaskSourceReadEntrance>>(sp => () => sp.GetRequiredService<CrossBuy.BL.Platform.ITaskSourceReadEntrance>());
builder.Services.AddScoped<ITaskReadAuthorizer, TaskReadAuthorizer>();
// Tasks Hub: assignment to teams, team queue claim, auto-pick (docs/CrossBuy_Tasks_Hub_Design.md section 4).
builder.Services.AddScoped<CrossBuy.BL.TasksHub.ITaskAssignmentService>(sp => new CrossBuy.BL.TasksHub.TaskAssignmentService(
    sp.GetRequiredService<CrossDbContext>(),
    sp.GetRequiredService<CrossBuy.BL.Platform.IBusinessEventService>(),
    sp.GetService<CrossBuy.BL.TasksCalendar.ITaskNotificationService>()));
builder.Services.AddScoped<CrossBuy.BL.TasksHub.ITaskDurationStats>(sp => new CrossBuy.BL.TasksHub.TaskDurationStats(sp.GetRequiredService<CrossDbContext>()));
builder.Services.AddScoped<CrossBuy.BL.TasksHub.ITaskCapacityService>(sp => new CrossBuy.BL.TasksHub.TaskCapacityService(sp.GetRequiredService<CrossDbContext>(), sp.GetRequiredService<CrossBuy.BL.TasksHub.ITaskDurationStats>()));
// Tasks Hub step 5: tasks.work / tasks.activity read rows for the AI tab (authorizer-filtered, bounded).
builder.Services.AddScoped<CrossBuy.BL.TasksHub.ITaskHubReadService, CrossBuy.BL.TasksHub.TaskHubReadService>();
builder.Services.AddScoped<CrossBuy.BL.TasksHub.ITaskHandoverService>(sp => new CrossBuy.BL.TasksHub.TaskHandoverService(
    sp.GetRequiredService<CrossDbContext>(),
    sp.GetRequiredService<CrossBuy.BL.Platform.IBusinessEventService>(),
    sp.GetService<CrossBuy.BL.TasksCalendar.ITaskNotificationService>()));
builder.Services.AddScoped<CrossBuy.BL.TasksHub.ITaskTeamAdminService>(sp => new CrossBuy.BL.TasksHub.TaskTeamAdminService(sp.GetRequiredService<CrossDbContext>()));
builder.Services.AddScoped<CrossBuy.BL.TasksHub.ITaskRecurrenceService, CrossBuy.BL.TasksHub.TaskRecurrenceService>();   // Tasks hub §10.2
builder.Services.AddScoped<CrossBuy.BL.TasksHub.ITaskRelationsService, CrossBuy.BL.TasksHub.TaskRelationsService>();
builder.Services.AddScoped<CrossBuy.BL.TasksHub.ITaskSkillService, CrossBuy.BL.TasksHub.TaskSkillService>();   // Tasks hub §10.10: skill-based routing   // Tasks hub §10.3 sub-tasks + followers
builder.Services.AddScoped<CrossBuy.BL.TasksHub.ITaskFieldService, CrossBuy.BL.TasksHub.TaskFieldService>();   // Tasks hub §10.11: custom fields per task type
builder.Services.AddScoped<CrossBuy.BL.TasksHub.ITaskStageService, CrossBuy.BL.TasksHub.TaskStageService>();   // Tasks hub §10.12: stages per task type
builder.Services.AddScoped<CrossBuy.BL.TasksHub.ITaskBulkService, CrossBuy.BL.TasksHub.TaskBulkService>();   // Tasks hub §10.13: bulk actions on the task list
builder.Services.AddScoped<CrossBuy.BL.TasksHub.ITaskSavedViewService, CrossBuy.BL.TasksHub.TaskSavedViewService>();   // Tasks hub §10.13: saved task-list views
// Tasks Hub §9.24: hourly queue sweep (run by TaskEscalationHostedService) — adopt teamless typed tasks, hand out day-old queue tasks.
builder.Services.AddScoped<CrossBuy.BL.TasksHub.ITaskQueueSweepService>(sp => new CrossBuy.BL.TasksHub.TaskQueueSweepService(
    sp.GetRequiredService<CrossDbContext>(),
    sp.GetRequiredService<CrossBuy.BL.TasksHub.ITaskAssignmentService>(),
    sp.GetRequiredService<CrossBuy.BL.Platform.IBusinessEventService>(),
    sp.GetService<CrossBuy.BL.TasksCalendar.ITaskNotificationService>(),
    sp.GetService<CrossBuy.BL.Platform.IBusinessContextAccessor>(),
    null,
    sp.GetService<Microsoft.Extensions.Configuration.IConfiguration>()));
builder.Services.AddScoped<ITaskService>(sp => new TaskService(
    sp.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>(),
    sp.GetRequiredService<CrossBuy.BL.TasksCalendar.ITaskCalendarEventPublisher>(),
    sp.GetRequiredService<CrossBuy.BL.TasksCalendar.ITaskNotificationService>(),
    sp.GetRequiredService<CrossBuy.BL.Platform.IBusinessEventService>(),
    sp.GetRequiredService<CrossBuy.BL.Platform.IBusinessContextAccessor>(),
    sp.GetRequiredService<CrossBuy.BL.ITasksAccessService>(),
    sp.GetRequiredService<CrossBuy.BL.Platform.IOrgHierarchy>(),
    sp.GetRequiredService<ITaskReadAuthorizer>()));
builder.Services.AddScoped<ITaskLinkResolver, TaskLinkResolver>();   // TM-2: polymorphic record link
builder.Services.AddScoped<ITimesheetService, TimesheetService>();   // TM-3: timesheet
builder.Services.AddScoped<IEmployeeCostService, EmployeeCostService>();   // TM-4: shared hourly cost
builder.Services.AddScoped<ITaskCostService, TaskCostService>();   // TM-4: task costing + WO labor posting
builder.Services.AddScoped<ITaskBillingService, TaskBillingService>();   // TM-5: task billing
builder.Services.AddScoped<ITaskGeneratorService, TaskGeneratorService>();   // TM-7: auto-task rules
builder.Services.AddScoped<ITaskScheduleMatcher, TaskScheduleMatcher>();   // TM-9-ب: scheduled-task matcher
builder.Services.AddScoped<IStoreCatalogService, StoreCatalogService>();   // E-commerce Phase 1: storefront catalog (display only)
builder.Services.AddScoped<IStoreOrderService, StoreOrderService>();   // GAPS §22 PHASE 1: cart + cash-on-delivery web orders, accepted by staff
builder.Services.AddSingleton<IIdProtector, IdProtector>();                 // encrypts entity IDs in public storefront URLs
builder.Services.AddScoped<ITaskReportService, TaskReportService>();   // TM-8: reports
builder.Services.AddScoped<IChartOfAccountsService, ChartOfAccountsService>();
builder.Services.AddScoped<IFiscalPeriodService, FiscalPeriodService>();
builder.Services.AddScoped<IJournalEntryService, JournalEntryService>();
builder.Services.AddScoped<IGeneralLedgerService, GeneralLedgerService>();
builder.Services.AddScoped<ICostCenterService, CostCenterService>();
builder.Services.AddScoped<IAccountingPostingService, AccountingPostingService>();
builder.Services.AddScoped<IReceivableService, ReceivableService>();
builder.Services.AddScoped<IPayableService, PayableService>();
builder.Services.AddScoped<IAccountingDashboardService, AccountingDashboardService>();
builder.Services.AddScoped<IExecutiveDashboardService, ExecutiveDashboardService>();
builder.Services.AddScoped<ICurrencyService, CurrencyService>();
builder.Services.AddScoped<ICurrencyRounding, CurrencyRounding>();   // HM-2: single source of currency rounding precision
builder.Services.AddScoped<IFxRevaluationService, FxRevaluationService>();
builder.Services.AddScoped<IBankService, BankService>();
builder.Services.AddScoped<IFixedAssetService, FixedAssetService>();
builder.Services.AddScoped<ITaxService, TaxService>();
builder.Services.AddScoped<IEtaInvoiceService, EtaInvoiceServiceStub>();
builder.Services.AddScoped<IFinancialStatementService, FinancialStatementService>();
builder.Services.AddScoped<IClosingService, ClosingService>();
builder.Services.AddScoped<CrossBuy.BL.MoneyFormat>();   // accounting views: the functional currency's decimals
builder.Services.AddScoped<CrossBuy.BL.IRecurringJournalService, CrossBuy.BL.RecurringJournalService>();   // recurring journals + auto-reversing accruals
builder.Services.AddScoped<CrossBuy.BL.IGlBudgetService, CrossBuy.BL.GlBudgetService>();   // GL budgets + budget vs actual (accounting Phase 1 item 7)
builder.Services.AddScoped<CrossBuy.BL.IAmortizationService, CrossBuy.BL.AmortizationService>();   // prepaid expenses + deferred revenue (accounting Phase 1 item 18)
builder.Services.AddScoped<CrossBuy.BL.ILeaseService, CrossBuy.BL.LeaseService>();   // IFRS 16 leases (accounting item 22)
builder.Services.AddScoped<CrossBuy.BL.IPettyCashService, CrossBuy.BL.PettyCashService>();   // petty cash, custody + employee advances view (accounting Phase 1 item 11)
builder.Services.AddScoped<CrossBuy.BL.IBankInstrumentService, CrossBuy.BL.BankInstrumentService>();   // letters of guarantee and credit (accounting Phase 1 item 12)
builder.Services.AddScoped<CrossBuy.BL.ILedgerImportService, CrossBuy.BL.LedgerImportService>();   // Excel import of accounts, opening balances and journals (accounting Phase 1 item 5)
builder.Services.AddScoped<CrossBuy.BL.IBankStatementService, CrossBuy.BL.BankStatementService>();   // bank statement import and matching (accounting Phase 1 item 9)
builder.Services.AddScoped<CrossBuy.BL.IKwLevyService, CrossBuy.BL.KwLevyService>();   // Kuwait levies: Zakat, NLST, KFAS (accounting Phase 1 item 2)
builder.Services.AddScoped<CrossBuy.BL.IIssuedChequeService, CrossBuy.BL.IssuedChequeService>();   // cheques issued + every cheque's due date (accounting Phase 1 item 10)
builder.Services.AddScoped<CrossBuy.BL.IPaymentRunService, CrossBuy.BL.PaymentRunService>();   // supplier payment runs (accounting Phase 1 item 13)
builder.Services.AddScoped<CrossBuy.BL.IDunningService, CrossBuy.BL.DunningService>();   // payment reminders by aging stage (accounting Phase 1 item 14)
builder.Services.AddScoped<IItemService, ItemService>();
builder.Services.AddScoped<IWarehouseService, WarehouseService>();
// The canonical bill-of-materials explosion. One registration, one implementation: POS RecipeAtSale,
// the Bundle route, immediate production, work-order planning, MRP and standard costing all resolve
// THIS instance, which is what stops one recipe from consuming different quantities down different
// routes. Scoped, like every service that reads through the request's CrossDbContext.
builder.Services.AddScoped<IBomExplosionService, BomExplosionService>();
// Physical consumption, recorded separately from the payment fact. Scoped like every request-bound
// service; it writes stock only through StockService and events only through the platform.
builder.Services.AddScoped<IPosPreparationService, PosPreparationService>();
// Restaurant inventory intelligence: a READ over evidence that already exists (the movement ledger,
// the canonical explosion, write-off documents, shortage events, warehouse thresholds). It writes
// nothing and posts nothing — opening a report must never be a business event.
builder.Services.AddScoped<IRestaurantInventoryIntelligenceService, RestaurantInventoryIntelligenceService>();
builder.Services.AddScoped<IStockService, StockService>();
builder.Services.AddScoped<IManufService, ManufService>();
builder.Services.AddScoped<CrossBuy.BL.Construction.IConstructionRebasedReceiptService,
                           CrossBuy.BL.Construction.ConstructionRebasedReceiptService>();
builder.Services.AddScoped<IProcurementService, ProcurementService>();
builder.Services.AddScoped<ISellingService, SellingService>();
builder.Services.AddScoped<IPricingService, PricingService>();
builder.Services.AddSingleton<IShelfLabelService, ShelfLabelService>();   // HM-4: EAN-13 SVG shelf-label generator (zero dependency).
// SINGLETON, not scoped: it holds only consts and pure methods, and IReportVisualRenderer — itself a
// singleton — now draws barcodes through it. A scoped dependency there would be captured for the life
// of the process by the first request that resolved it.
builder.Services.AddScoped<IThreeWayMatchService, ThreeWayMatchService>();
builder.Services.AddScoped<ICrmService, CrmService>();
builder.Services.AddScoped<ICrmCustomerLink, CrmCustomerLink>();
// CRM authorization. THREE registrations resolving ONE scoped instance, the same shape Tasks and
// Calendar use: registering IModuleAccessService with its own AddScoped<,> would hand a request two
// CrmAccessService objects, two role reads and two caches, and the two could disagree within one call.
//
// IModuleAccessService is what makes CrmPermissionAdapter able to answer at all. Until now the adapter
// was registered with nothing behind it, so PlatformPermissionProvider denied the Crm scope for a
// configuration reason rather than a policy one.
builder.Services.AddScoped<CrmAccessService>();
builder.Services.AddScoped<ICrmAccessService>(sp => sp.GetRequiredService<CrmAccessService>());
builder.Services.AddScoped<CrossBuy.BL.Platform.IModuleAccessService>(sp => sp.GetRequiredService<CrmAccessService>());
// Inventory authorization. THREE registrations resolving ONE scoped instance, the shape Accounting,
// Tasks, Calendar and CRM already use. Registering IModuleAccessService with its own AddScoped<,> would
// give a request two InventoryAccessService objects with two role reads that can disagree in one call.
//
// IModuleAccessService is what lets InventoryPermissionAdapter answer at all - and, because
// ManufacturingPermissionAdapter deliberately sets ModuleScope => ScopeInventory, it is also the
// authority Manufacturing resolves through. One engine, two adapters.
builder.Services.AddScoped<InventoryAccessService>();
builder.Services.AddScoped<IInventoryAccessService>(sp => sp.GetRequiredService<InventoryAccessService>());
builder.Services.AddScoped<CrossBuy.BL.Platform.IModuleAccessService>(sp => sp.GetRequiredService<InventoryAccessService>());

// THE SAFE-QUESTION LAYER for the AI assistant. Handlers are registered as a COLLECTION so the
// catalogue is exactly what is registered here and nothing else: there is no discovery, no
// reflection scan, no convention that could pick up a type nobody reviewed. Adding a question is a
// deliberate line in this file, which is also where someone looking for "what can it be asked?"
// will go. AskService resolves the company itself and re-checks every handler's module authority
// against IModuleAccessService, so a handler cannot answer by merely existing.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAskHandler, CrossBuy.BL.Platform.Ai.AskItemStockHandler>();
// p135: chat search from the assistant, only through ChatService.SearchAsync under the asker's own scope
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAskHandler, CrossBuy.BL.Platform.Ai.AskChatSearchHandler>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAskHandler, CrossBuy.BL.Platform.Ai.AskCashBalanceHandler>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAskHandler, CrossBuy.BL.Platform.Ai.AskOpenReceivablesHandler>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAskHandler, CrossBuy.BL.Platform.Ai.AskItemMovementsHandler>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAskHandler, CrossBuy.BL.Platform.Ai.AskMyWarehousesHandler>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAskHandler, CrossBuy.BL.Platform.Ai.AskAnomaliesHandler>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAskHandler, CrossBuy.BL.Platform.Ai.AskItemValueHandler>();
// HOW MANY ITEMS. Registered beside the other inventory readers; without it the nearest
// neighbour in the n-gram vocabulary (item CATEGORIES) answered the question instead.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAskHandler, CrossBuy.BL.Platform.Ai.AskItemCountHandler>();
// "What sells?" - asked by the owner and refused, because no handler existed rather than
// because the question was unclear. A catalogue of seven meets a person who has dozens.
// Four more, each chosen because this database was measured and found able to support it.
// The ones it could not - fill rate, supplier price variance, payables ageing, budget variance,
// stockout prediction, below-reorder-point - are deliberately absent rather than answered from
// data that does not exist.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAskHandler, CrossBuy.BL.Platform.Ai.AskDormantItemsHandler>();
// "What categories do we have?" - asked, and answered with a list of ITEMS, which is a
// confident answer to a different question. A category is not an item and nothing knew it.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAskHandler, CrossBuy.BL.Platform.Ai.AskItemCategoriesHandler>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAskHandler, CrossBuy.BL.Platform.Ai.AskCollectionDaysHandler>();
// THE SURFACE LAYER. One governed view of sales with its judgement baked in, and a question that
// is COMPOSED rather than chosen from a list - so the next sales question needs no code. It is
// still gated exactly as every other intent: company resolved, module authority checked, scope
// injected after the query is validated against what the surface declares.
// RETIRED: the three hand-written sales questions. Each was one fixed grouping and one
// fixed measure, and because their keywords were the more specific ones they intercepted
// questions the surface answers exactly - "الهامش لكل عميل" came back grouped by item, and
// "كام كمية اتباعت لكل صنف" came back as margin. sales.query replaces all three.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.AskSalesSurface>();
// PURCHASES, the second governed surface. Registered beside sales rather than inside it: the two
// are read under the same authority but answer different questions, and a surface is the unit of
// judgement here - see AskPurchasesSurface for what it refuses to expose (no margin on a purchase).
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.AskPurchasesSurface>();
// STOCK MOVEMENTS, the third governed surface and the first to carry a warehouse dimension -
// which is why it answers a class of question the assistant simply could not reach before.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.AskInventorySurface>();
// THE TILL, the fourth governed surface and the first carrying an HOUR and a BRANCH - so
// "which hour is busiest" and "which branch takes the most" become answerable at all.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.AskPosSurface>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.AskExpensesSurface>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.AskPractitionersSurface>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.AskMedicationsSurface>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.AskHospitalBillingSurface>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.AskHospitalClaimsSurface>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.AskAppointmentsSurface>();
// CLINICAL, AND THE ONLY SURFACE THAT READS UNDER `consult` RATHER THAN `read`. What a hospital is
// treating is the doctors' record; the aggregate names nobody, but it answers under the authority
// that governs the note it came from.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.AskHospitalDiagnosesSurface>();
// THE BED BOARD. A snapshot surface with no date column at all - beds have a state, not a history,
// and the occupancy RATE over a period is the Quality screen's, deliberately a different number.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.AskWardSurface>();
// THE LABORATORY, under the bench's own `lab` authority rather than the module read. It carries
// the one pair this whole layer most needed to reach: a result the lab flagged as critical, and
// whether a human acknowledged it.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.AskLabSurface>();
// THE ROSTER, the fifth governed surface and the first under Hr authority. It carries no pay
// data of any kind - see AskWorkforceSurface for why that is a decision and not an omission.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.AskWorkforceSurface>();
// TASKS use the same list authorizer as /Tasks, including linked-source visibility filtering.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.AskTasksSurface>();
// COMPOSING A QUERY, cheap-and-exact first. The rule composer resolves an ordinary sales question
// from the surface own declared vocabulary in microseconds; the model composer handles a wording
// nobody declared and costs seconds, so it is asked only when the rules decline.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.AskRuleComposer>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.AskQueryComposer>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAskQueryComposer>(sp =>
	new CrossBuy.BL.Platform.Ai.ChainedQueryComposer(new CrossBuy.BL.Platform.Ai.IAskQueryComposer[]
	{
		sp.GetRequiredService<CrossBuy.BL.Platform.Ai.AskRuleComposer>(),
		sp.GetRequiredService<CrossBuy.BL.Platform.Ai.AskQueryComposer>(),
	}));
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAskHandler, CrossBuy.BL.Platform.Ai.AskSalesQueryHandler>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAskHandler, CrossBuy.BL.Platform.Ai.AskPurchasesQueryHandler>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAskHandler, CrossBuy.BL.Platform.Ai.AskInventoryQueryHandler>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAskHandler, CrossBuy.BL.Platform.Ai.AskPosQueryHandler>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAskHandler, CrossBuy.BL.Platform.Ai.AskExpensesQueryHandler>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAskHandler, CrossBuy.BL.Platform.Ai.AskPractitionersQueryHandler>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAskHandler, CrossBuy.BL.Platform.Ai.AskMedicationsQueryHandler>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAskHandler, CrossBuy.BL.Platform.Ai.AskHospitalBillingQueryHandler>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAskHandler, CrossBuy.BL.Platform.Ai.AskHospitalClaimsQueryHandler>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAskHandler, CrossBuy.BL.Platform.Ai.AskAppointmentsQueryHandler>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAskHandler, CrossBuy.BL.Platform.Ai.AskHospitalDiagnosesQueryHandler>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAskHandler, CrossBuy.BL.Platform.Ai.AskLabQueryHandler>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAskHandler, CrossBuy.BL.Platform.Ai.AskWardQueryHandler>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAskHandler, CrossBuy.BL.Platform.Ai.AskWorkforceQueryHandler>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAskHandler, CrossBuy.BL.Platform.Ai.AskTasksQueryHandler>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAskService, CrossBuy.BL.Platform.Ai.AskService>();
// What the chat box was last talking about, so a follow-up need not restate its subject. Keyed by
// the authenticated user as well as the conversation, and it carries a PARAMETER, never an answer:
// every follow-up still passes the whole gate. Singleton over IMemoryCache because the store
// outlives the request that wrote it; AddMemoryCache is idempotent.
// WHAT THE ASSISTANT COULD NOT ANSWER, written down so the catalogue stops growing by
// anecdote. Singleton: it holds a write lock over one file per day and keeps no per-request
// state. It records the question and never who asked it - see the type's own header.
builder.Services.AddSingleton<CrossBuy.BL.Platform.Ai.IAskRefusalLog, CrossBuy.BL.Platform.Ai.AskRefusalLog>();
// Every question and how it ended, plus useful/not-useful marks (AI development plan, phase 0, 2026-12-29).
builder.Services.AddSingleton<CrossBuy.BL.Platform.Ai.IAskTrail, CrossBuy.BL.Platform.Ai.AskTrail>();
// WHAT IT LEARNED FROM BEING WRONG. A refusal followed, minutes later and on the same visit, by
// that same job getting done is evidence about what the refused wording meant. Singleton for the
// same reasons the refusal log is one, and it holds the unpaired refusals in memory only.
// A wording learned for a QUESTION comes into force on its own; a wording learned for an ACT never
// does, at any count - it waits for somebody who holds that act's own authority. See AskLearning.
builder.Services.AddSingleton<CrossBuy.BL.Platform.Ai.IAskLearning, CrossBuy.BL.Platform.Ai.AskLearning>();
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<CrossBuy.BL.Platform.Ai.IAskConversation, CrossBuy.BL.Platform.Ai.AskConversation>();

// ---- THE ASSISTANT ON THE PAGE: it reports on one screen, or it does that screen's work ----------
//
// A SEPARATE CATALOGUE FROM IAskHandler, ON PURPOSE. Ask's guarantee is that no path exists from
// text to a mutation; bolting a write onto IAskHandler would spend it. An IPageAction instead
// PLANS, the plan is shown field by field and confirmed, and only then does it run — which is the
// owner's standing rule (every save asks first and names what it saves) surviving contact with an
// assistant that acts.
//
// The plan store is a SINGLETON over IMemoryCache because a plan outlives the request that drew it;
// it is keyed by the authenticated user as well as the plan id, so a guessed id reaches nothing.
builder.Services.AddSingleton<CrossBuy.BL.Platform.Ai.IPagePlanStore, CrossBuy.BL.Platform.Ai.PagePlanStore>();
// HOW FAR A WRONG IDEA MAY TRAVEL. A singleton for the same reason the plan store is one: the
// ceiling it enforces is per person across their requests, not inside any one of them.
builder.Services.AddSingleton(new CrossBuy.BL.Platform.Ai.ActBudgetOptions());
builder.Services.AddSingleton<CrossBuy.BL.Platform.Ai.IActBudget, CrossBuy.BL.Platform.Ai.ActBudget>();
// AI-2: THE DURABLE RECORD of every act. A SINGLETON so it can never be handed the request's context: each write
// opens its own scope, so an act's rollback cannot erase it and an act's SaveChanges cannot carry it.
builder.Services.AddSingleton<CrossBuy.BL.Platform.Ai.IAiActRunLog, CrossBuy.BL.Platform.Ai.SqlAiActRunLog>();
// AI-3 + AI-4: the administrator's controls over the assistant (on/off, money ceilings), asked on every plan and run.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAiActPolicyGate, CrossBuy.BL.Platform.Ai.AiActPolicyGate>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAiActPolicyStore, CrossBuy.BL.Platform.Ai.AiActPolicyStore>();
// SKILLS, in the open Agent Skills format (a folder holding SKILL.md). The product's own ship in
// AiSkills/ and load first; a customer's go in App_Data/ai-skills and may add, never replace. Read
// again whenever a SKILL.md changes, so installing one needs no restart. A skill is text only: a
// folder carrying any script is refused, and nothing in one is ever run. See AiSkills.
builder.Services.AddSingleton<CrossBuy.BL.Platform.Ai.IAiSkills>(sp => new CrossBuy.BL.Platform.Ai.AiSkillCatalog(
	new[]
	{
		new CrossBuy.BL.Platform.Ai.AiSkillRoot(System.IO.Path.Combine(builder.Environment.ContentRootPath, "AiSkills"), "built-in"),
		new CrossBuy.BL.Platform.Ai.AiSkillRoot(System.IO.Path.Combine(builder.Environment.ContentRootPath, "App_Data", "ai-skills"), "installed"),
	},
	sp.GetService<Microsoft.Extensions.Logging.ILogger<CrossBuy.BL.Platform.Ai.AiSkillCatalog>>()));
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAssistant, CrossBuy.BL.Platform.Ai.PageAssistant>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.Pages.FrontDeskPage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi>(sp => sp.GetRequiredService<CrossBuy.BL.Platform.Ai.Pages.FrontDeskPage>());
// The hospital-wide page: every one of the hospital's 121 screens gets the assistant, and a screen
// that knows better takes over by registering its own IPageAi under its own key.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.HospitalPage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.PharmacyPage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.LabPage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.BillingPage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.EmergencyPage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.WardPage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.RadiologyPage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.DentalLabPage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.DentalLabBillAction>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.DentalPlansPage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.DentalKitIssueAction>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.DentalDiscountApproveAction>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.DentalDiscountRejectAction>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.DentalIndicatorsPage>();
// The central kitchen's month: the pool by source, whether it is allocated, a ward's share (HospitalKitchenService.MonthAsync). Read-only. See HospitalKitchenPage.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.HospitalKitchenPage>();
// How this facility numbers teeth (FDI / Universal / Palmer) and one tooth in all three (HospitalToothNotation). Read-only. See HospitalToothNotationPage.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.HospitalToothNotationPage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.DentalRecallPage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.DentalRecallMessageAction>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.FormularyPage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.SnomedMapPage>();   // SNOMED step 4: the allergy code map, read aloud
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.DiagnosisCodesPage>();   // SQL-163: the ICD-10 codes and their SNOMED CT concepts, read aloud
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.DentalAfterCareSendAction>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.AppointmentsPage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.ConsultsPage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.TheatrePage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.BloodBankPage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.ExternalConsultPage>();   // SQL-116: external consultants
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.NerveFunctionPage>();   // SQL-117: nerve function test (Sudoscan)
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.EwsResponsePage>();   // sg32: the early-warning response
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.DialysisPage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.FrontDeskArriveAction>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.FrontDeskWalkInAction>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.FrontDeskNoShowAction>();
// Opening a patient file. It was a described TASK — "that is done on its own screen" — until the
// owner asked why the assistant points instead of doing. It is an act now: same REGISTER
// permission, same duplicate check, and the screen's own SaveAsync does the writing.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.PatientRegisterAction>();
// The bench's acts. Collecting a specimen is deliberately absent — it needs a wristband scan,
// and an assistant can only reach it by sending the override that the scan rule exists to stop.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.LabReceiveAction>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.LabVerifyAction>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.LabAcknowledgeCriticalAction>();
// The counter's acts. Reviewing a prescription that carries a drug warning is deliberately NOT
// offered: the pharmacist decides that with the drug and the allergy in front of them, and this
// panel names no medicines (it is read with patients standing on the other side of the counter).
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.PharmacyVerifyAction>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.PharmacyDispenseAction>();
// The cashier's acts, on the bills list AND on the till. Writing off, waiving and refunding are
// deliberately absent: each is somebody deciding the hospital will not be paid, which needs an
// approver and a reason, on a screen that asks for both.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.BillingCollectAction>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.BillingCloseAction>();
// The emergency board's acts. Triage is deliberately absent - the severity level is the one
// number the whole board is sorted by, and it is arrived at by looking at the patient. So is
// closing a visit, which is a clinical outcome and not the easiest word to type.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.ErBayAction>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.ErMoveAction>();
// The ward's acts. Recording a dose is deliberately absent: it is guarded by a wristband scan and
// a pack scan, and an assistant can only reach it by sending the override those scans exist to
// stop - which would also spoil the number that measures whether they are being used.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.WardTaskDoneAction>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.WardHandoverAction>();
// The imaging department's acts. Writing and SIGNING a report are deliberately absent: the words
// of a report are a radiologist putting their name to what an image shows, and an assistant could
// only sign an empty template or compose findings it has no business composing.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.RadArriveAction>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.RadStartScanAction>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.RadEndScanAction>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.RadPriorityAction>();
// The book's acts. BOOKING is deliberately absent: a booking is a patient, a doctor, a date and a
// SLOT, and a confidently wrong slot tells a patient a time nobody is expecting them at. The grid
// books; the assistant does the two things the grid is a long walk for.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.ApptCancelAction>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.ApptCallNextAction>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.ApptRescheduleAction>();
// The consultations' acts. ANSWERING is deliberately absent: an answer is findings and
// recommendations - a specialist's opinion on a patient they went and saw - and saving an empty
// pair of them to make a red number go down is the worst thing this layer could do.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.ConsultAcceptAction>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.ConsultCancelAction>();
// The theatres' acts. TICKING THE SAFETY CHECKLIST is deliberately absent: each tick is a person
// in the theatre stating they have physically checked something, and a tick produced by typing is
// the paperwork of a check with the check removed. Booking is absent for accuracy, not safety.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.TheatreStartAction>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.TheatreFinishAction>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.TheatreCancelAction>();
// The blood bank's single act. Marking a request COMPATIBLE or INCOMPATIBLE is a cross-match
// result produced by a test in the laboratory, and ISSUING hands physical blood across a counter
// against the bag in somebody's hand. None of the three can be made true by a sentence.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.BloodCancelRequestAction>();
// The dialysis unit's single act. Starting, observing and finishing a session are MEASUREMENTS -
// a weight, a blood pressure, what was actually removed - and the unit computes its clinical
// warnings from exactly those numbers. Recording an ABSENCE measures nothing: it is the one entry
// here that exists purely to be written down, and the one most often guessed at later.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.DialysisMissAction>();

// ---- THE FIRST SCREEN OUTSIDE THE HOSPITAL ------------------------------------------------------
// The store's three real questions - what has run out, what is about to expire, what is waiting on
// a signature - were answerable by nothing: the inventory dashboard counts the CATALOGUE.
builder.Services.AddScoped<CrossBuy.BL.InventoryBoardService>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.InventoryPage>();
// Its single act. A write-off destroys value and needs a signed reason; a count is a sheet of
// counted quantities, not a sentence. A transfer is the one instruction that genuinely fits in a
// line - and it goes through the SAME approval limit the form does, so the assistant is not a way
// around the signature. See InventoryActions.cs.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.InventoryTransferAction>();

// BUYING. The store's own figures end at a purchase order, so the screen that reports what has
// been ordered is the other half of the inventory assistant. Its leading number - goods received
// with no supplier invoice against them - has no screen anywhere in the product today.
builder.Services.AddScoped<CrossBuy.BL.PurchasingBoardService>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.PurchasingPage>();
// Food safety (HACCP) — the kitchen's daily-checks board, and its on-screen assistant.
builder.Services.AddScoped<CrossBuy.BL.IFoodSafetyService, CrossBuy.BL.FoodSafetyService>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.FoodSafetyPage>();
// TASKS — the first assistant every employee has. Create is gated on `create`; complete is asked of the
// task row itself, in plan and run (see TaskActs).
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.TasksPage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.TasksTeamsPage>();
// Tasks hub — the screen's own numbers (ITaskHubReadService + TaskHubScreen.Build), read aloud. Tasks `read`.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.TasksHubPage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.TaskCreateAction>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.TaskCompleteAction>();
// ACCOUNTING — receipt and payment vouchers. `pay` like the screens; materiality via AccountingApproval.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.AccReceiptsPage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.AccPaymentsPage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.AccReceiptAction>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.AccPaymentAction>();
// A new customer / supplier card by sentence: Accounting "post", the quick-add's own writer. See AccountingPartyActs.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.AccCustomerCreateAction>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.AccVendorCreateAction>();
// Journal entries: the screen read aloud, and a two-line entry by sentence (Accounting "post"; a draft at/above the threshold, as CreateJournal). See AccountingJournalAct.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.AccJournalsPage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.AccJournalAction>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.AccPeriodsPage>();
// Change log, account mapping, executive dashboard: read aloud and asked about (who changed X; which account is AR; why DSO is «—»). Read-only. See AccountingSettingsPages.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.AccChangeLogPage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.AccAccountMapPage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.AccExecutivePage>();
// The income statement by branch: the ranking, one branch's net, what carries no branch (BranchPnl.LoadAsync). Read-only. See AccBranchPnlPage.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.AccBranchPnlPage>();
// IFRS 16 leases: the liability and the ledger check, what is due and posted, interest versus depreciation (LeaseService). Read-only. See AccLeasesPage.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.AccLeasesPage>();
// The dental chair schedule: which note template a procedure opens, why the visit note button is missing (HospitalDentalNotePack). Read-only. See DentalChairsPage.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.DentalChairsPage>();
// Orthodontic ceph tracings: the skeletal class, the angles out of norm, the change since the first tracing (HospitalCephRules). Read-only. See DentalCephPage.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.DentalCephPage>();
// Orthodontic progress photos: how many, the views the last session lacks, the first session against the latest (HospitalOrthoPhotoRules). Read-only. See DentalOrthoPhotosPage.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.DentalOrthoPhotosPage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.AccPeriodCloseAction>();
// HR (People › Leaves) — self-service: asked of HR about the CALLER (PageAuthority.Self); deciding asks the row's gate.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.HrLeavesPage>();
// Employees + attendance, payroll totals, sales invoices: subjects no screen answered (owner 2026-12-29).
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.HrEmployeesPage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.HrPayrollPage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.AccSalesInvoicesPage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.HrLeaveRequestAction>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.HrLeaveDecideAction>();
// CRM (Opportunities) — read is CRM `read`; moving a deal and logging a follow-up are CRM `edit`, on rows the caller sees.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.CrmDealsPage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.CrmDealMoveAction>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.CrmActivityLogAction>();
// BACKGROUND AGENTS (2026-12-10): each finds work and PREPARES the sentence for an existing act; the person gets a
// notification that opens the act's screen with it asked - the plan and the confirmation stay theirs. See AssistantAgents.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAssistantAgent, CrossBuy.BL.Platform.Ai.Agents.PayablesOverdueAgent>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAssistantAgent, CrossBuy.BL.Platform.Ai.Agents.CrmIdleDealsAgent>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAssistantAgentRunner, CrossBuy.BL.Platform.Ai.AssistantAgentRunner>();
// The invoice reader's memory: the duplicate check, the picture held until Save, what it learns (2026-12-10).
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.InvoiceReadingMemory>();
// Ungated here on purpose: the service itself stands down under certification (CertificationRuntimeState), and
// BusinessEventDispatchWorkerCompositionTests pins the dispatcher as the ONLY Program.cs-gated hosted service.
builder.Services.AddHostedService<CrossBuy.BL.Platform.Ai.AssistantAgentsHostedService>();
// Auto-replenishment — the scheduled arm of suggested purchasing, its assistant, and the night worker.
builder.Services.AddScoped<CrossBuy.BL.IAutoReplenishService, CrossBuy.BL.AutoReplenishService>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.AutoReplenishPage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.SalesRepsPage>();   // GAPS §19: the field force
builder.Services.AddHostedService<CrossBuy.BL.AutoReplenishWorker>();
// Menu engineering (restaurant) — its on-screen assistant.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.MenuEngineeringPage>();
// The bulk price screen read aloud, and ONE item set to ONE price by sentence: POS "manage", the screen's own writer (IPosSetupService Set mode). See PosPriceAct.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.PosBulkPricePage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.PosItemPriceAction>();
// The calendar read aloud, and a meeting booked by sentence: Calendar "create", ICalendarService the writer, ICalendarInvitations the announcer. See CalendarMeetingAct.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.CalendarPage>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.CalendarMeetingAction>();
// «أضف صنفًا جديدًا اسمه … بسعر …» — a new item through IItemService.CreateItemAsync, the Items screen's writer.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.InventoryItemCreateAction>();
// Kitchen display (KDS) assistant — reads Design's KdsBoardService signal; gated by the kitchen role.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.KdsPage>();
// Its single act, and the one the report points at. Raising a purchase order is a form another
// engineer's SuggestedPurchasing already drafts; receiving goods is a physical count with a batch
// and an expiry per line. Invoicing needs nothing that is not already recorded.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.PurchasingInvoiceAction>();

// SELLING. The mirror of buying, and the mirror is worse for the company that owns it: the buying
// side's unbilled goods are a liability outside the books, the selling side's are stock that left
// the building for which there is no money and no receivable to chase. Nothing shows it today.
builder.Services.AddScoped<CrossBuy.BL.SellingBoardService>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.SellingPage>();
// Gated by "doc", NOT "purchase" - the selling screen's own ConvertSoToInvoice carries "doc", and
// the two sides of the module do not mirror each other on permissions. Checked, not assumed.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAction, CrossBuy.BL.Platform.Ai.Pages.SellingInvoiceAction>();

// THE MODEL READS THE SENTENCE; the hand-written vocabularies become the fallback behind it.
// It chooses from the registered catalogue only, holds no authority, sees no rows and never
// writes - the gate re-derives everything after it. Local engine, as the standing rule requires.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IPageRouter, CrossBuy.BL.Platform.Ai.PageRouter>();
// Which screen's data answers a question, chosen by meaning on the local engine (owner 2026-12-29). Optional in PageAssistant.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IScreenChooser, CrossBuy.BL.Platform.Ai.ScreenChooser>();

// ---- THE CONVERSATION: a LOCAL model, writing from rows the gate already released ----------------
//
// Owner 2026-12-03: «ممنوع تستخدم اي شئ خارجي». One engine, llama.cpp's own server on the graphics
// card, bound to 127.0.0.1. The model never queries and never saves: it is handed rows that were
// already fetched for this person under this company's permission, and writes sentences from them.
// Acts still go through IPageAction — plan, show, confirm — so nothing is saved by a sentence.
//
// Singleton, because the engine it speaks to is one process that costs the better part of a minute
// to load onto the card; a scoped client would re-probe it on every request.
builder.Services.AddHttpClient("localchat");
// The engine's slots and context can now be set in AiService:LocalChat (defaults unchanged: 1 slot, 8192). Two slots let the
// screen chooser keep both catalogue orders cached (AiService:ScreenChooser:TwoOrders) — AI plan, phase 1/3, 2026-12-29.
builder.Services.AddSingleton(builder.Configuration.GetSection("AiService:LocalChat").Get<CrossBuy.BL.Platform.Ai.LocalChatOptions>()
    ?? new CrossBuy.BL.Platform.Ai.LocalChatOptions());
builder.Services.AddSingleton<CrossBuy.BL.Platform.Ai.ILocalChat, CrossBuy.BL.Platform.Ai.LocalChat>();
builder.Services.AddSingleton<CrossBuy.BL.Platform.Ai.IChatMemory, CrossBuy.BL.Platform.Ai.ChatMemory>();

// THE SENTENCE READ INTO THE FIELDS AN ACT DECLARED, under a schema the engine decodes inside.
// It labels the parts of ONE sentence the person typed - no rows, no database, no writing - and a
// value that is not in what they typed is thrown away before any act sees it (PageReading, the
// grounding rule). With no engine it reads nothing and every act keeps the reading it has today.
builder.Services.AddSingleton<CrossBuy.BL.Platform.Ai.IPageReader, CrossBuy.BL.Platform.Ai.PageReader>();

// THE SECOND READER: a larger local model on its own port may say NO to an act the matcher chose
// (never choose one). Not started by the app; when nothing answers on LocalAi:CheckPort it checks
// nothing. 0 turns it off. See ActCheck.
builder.Services.AddHttpClient("actcheck");
builder.Services.AddSingleton(new CrossBuy.BL.Platform.Ai.ActCheckOptions
{
	Port = builder.Configuration.GetValue("LocalAi:CheckPort", 8093),
});
builder.Services.AddSingleton<CrossBuy.BL.Platform.Ai.IActCheck, CrossBuy.BL.Platform.Ai.ActCheck>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAssistantChat, CrossBuy.BL.Platform.Ai.AssistantChat>();

// WHICH QUESTION IS THIS — the interchangeable part, registered in CAPABILITY ORDER.
//
// The understanding service generalises (character n-grams see a prefix, a suffix or a typo as
// what they are), so it is asked first; the keyword matcher follows, because a declared phrase
// appearing literally is strong evidence and is exactly what a statistical matcher under-scores.
// Either declining passes to the next, and only when all have declined is the question refused.
//
// The chain carries no authority: it chooses from intents already filtered to the asker, and its
// answer is re-checked by AskService. That is what makes a language model a drop-in here later
// rather than a new governance argument.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.ServiceIntentResolver>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.KeywordIntentResolver>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAskIntentResolver>(sp =>
	new CrossBuy.BL.Platform.Ai.ChainedIntentResolver(new CrossBuy.BL.Platform.Ai.IAskIntentResolver[]
	{
		sp.GetRequiredService<CrossBuy.BL.Platform.Ai.ServiceIntentResolver>(),
		sp.GetRequiredService<CrossBuy.BL.Platform.Ai.KeywordIntentResolver>(),
	}));

builder.Services.AddScoped<IInventoryApprovalService, InventoryApprovalService>();

// Approvals read platform (TAB-6, narrow read ownership). The reusable cross-silo inbox: it consumes
// the three module readers registered above and holds no CrossDbContext of its own, so it cannot
// query a module table even by accident. Read-only - approve/reject stay with the module services.
builder.Services.AddScoped<CrossBuy.BL.Approvals.IApprovalInboxService, CrossBuy.BL.Approvals.ApprovalInboxService>();

// Projects membership writer (TAB-6, narrow Projects foundation ownership). The ONE registration this
// pass adds. dbo.ProjectMembers had two readers and no writer, so a company that configured its first
// Projects role would have locked every non-role-holder out of its own projects. This service holds no
// permission rule of its own - it asks IProjectsAccessService, registered above, for every decision.
builder.Services.AddScoped<IProjectMembershipService, ProjectMembershipService>();
builder.Services.AddScoped<IOpeningBalanceService, OpeningBalanceService>();
builder.Services.AddScoped<IIntegrityCheckService, IntegrityCheckService>();
builder.Services.AddHostedService<IntegrityCheckHostedService>();
builder.Services.AddHostedService<CrmReminderHostedService>();

// Scheduled reports. Registered here rather than inside AddCrossBusinessReporting because a background
// loop is a decision about this PROCESS, not a property of the reporting library — the same reason the
// other workers are listed here. It is DISABLED unless a host calls RunScheduledReports(), so adding
// this line changes nothing on its own; see ReportScheduleHostedService for why that order matters.
builder.Services.AddHostedService<CrossBuy.BL.Reporting.ReportScheduleHostedService>();
builder.Services.AddHostedService<CrossBuy.BL.Hospital.HospitalMllpListenerService>();   // H227 (owner-approved 2026-11-22): opens no port unless Hospital:Mllp:Listeners is configured
builder.Services.AddHostedService<CrossBuy.BL.Hospital.HospitalDicomRetrieveService>();   // p103: brings an earlier study the staff asked for from the image archive (C-MOVE to the store port); does nothing unless Hospital:Dicom:Query and Hospital:Dicom:Store are both set
builder.Services.AddHostedService<CrossBuy.BL.Hospital.HospitalDicomCommitWorker>();   // p115 B2 (SQL-166): answers an imaging machine's Storage Commitment question (N-EVENT-REPORT to the address its configuration gives); does nothing unless Hospital:Dicom:Store is set
builder.Services.AddHostedService<CrossBuy.BL.Hospital.HospitalDicomStoreService>();   // SQL-146 (second review item 9, 2026-12-24): a scanner's pictures by DICOM C-STORE; opens no port unless Hospital:Dicom:Store names at least one device
builder.Services.AddHostedService<CrossBuy.BL.Hospital.HospitalDicomWorklistService>();   // H228 (owner-approved 2026-11-22): opens no port unless Hospital:Dicom:Worklist is configured
builder.Services.AddHostedService<CrossBuy.BL.Hospital.HospitalDeviceAlarmEscalatorService>();   // SQL-142 (owner-approved 2026-12-24): unacknowledged device alarms go up the line with nobody signed in; per-company setting, default on
builder.Services.AddHostedService<CrossBuy.BL.Communication.CommPresenceHeartbeat>();   // SQL-186 (p134, Primary 2026-12-26): presence and call state kept true in SQL - every process beats its connections; one ends calls whose side never came back and rings out what rang on a screen that is gone
builder.Services.AddHostedService<CrossBuy.BL.Hospital.HospitalConsultIdleSweep>();   // SQL-182 (p129, Primary 2026-12-26): every five minutes ends a remote exam nobody is in (the grant ended, or no activity for the idle limit)
builder.Services.AddHostedService<CrossBuy.BL.Hospital.HospitalOutboundSenderService>();   // H257 (owner-approved 2026-11-23): sends the enabled outbound HL7 feeds every minute
builder.Services.AddHostedService<CrossBuy.BL.Hospital.HospitalMllpTestReceiverService>();   // H257: the test exchange's MLLP receiver - Development only, loopback, files nothing
builder.Services.AddSingleton<CrossBuy.BL.Reporting.IReportMailSender, CrossBuy.BL.Reporting.SmtpReportMailSender>();   // H228 (owner-approved 2026-11-22, explicitly incl. patient data): real mail only when Smtp:Enabled AND Reporting:Delivery:Email:Enabled
builder.Services.AddHostedService<TaskGeneratorHostedService>();   // TM-7
builder.Services.AddHostedService<TaskScheduleMatchHostedService>();   // TM-9-ب: scheduled-task matcher
// Overdue manager escalation. It suppresses ITSELF when the host is a certification runtime, via
// CertificationRuntimeState.BackgroundWritersSuppressed, so this registration stays unconditional.
// Deliberately NOT gated here: Program.cs carries exactly one gated hosted service (the event
// dispatcher), an invariant asserted by BusinessEventDispatchWorkerCompositionTests. Suppressing
// inside the worker is also stronger, because it holds however the service is composed.
builder.Services.AddHostedService<CrossBuy.BL.TasksCalendar.TaskEscalationHostedService>();
// HR approval SLA (2026-11-09): hourly; escalates a step that passed its path's limit once. Suppresses itself on a
// certification runtime and parks on a lost lease, like the task escalation worker above.
builder.Services.AddHostedService<CrossBuy.BL.Hr.HrApprovalEscalationHostedService>();
builder.Services.AddHostedService<CrossBuy.BL.Communication.CommWorkerHostedService>();   // Communication v2: scheduled messages, reminders, message retention
builder.Services.AddHostedService<CrossBuy.BL.Comm.CommInboundHostedService>();   // Email phase 2 (owner 2026-11-23 "carry on with the plan"): reads the company mail account every minute; off with Smtp:Inbound:Enabled=false
builder.Services.AddSignalR();



// Persist DataProtection keys to a MACHINE-WIDE path (ProgramData) with a fixed app name + long
// lifetime, so the key ring is SHARED across every run mode (Kestrel CLI, IIS Express, VS) regardless
// of the running identity — and survives rebuilds. This is the root fix for "re-login on every rebuild":
// per-user %LOCALAPPDATA% keys aren't shared when IIS Express runs under a different identity, so each
// instance minted its own keys and couldn't decrypt the other's cookie. ProgramData is readable by all.
var keysDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "CrossBuy", "keys");
try { Directory.CreateDirectory(keysDir); }
catch { keysDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CrossBuy", "keys"); Directory.CreateDirectory(keysDir); }
builder.Services.AddDataProtection()
	.PersistKeysToFileSystem(new DirectoryInfo(keysDir))
	.SetApplicationName("CrossBuy")
	.SetDefaultKeyLifetime(TimeSpan.FromDays(3650));

// Store sessions in SQL Server (not in-memory) so Session["Employee"] survives restarts/rebuilds.
builder.Services.AddDistributedSqlServerCache(o =>
{
	o.ConnectionString = builder.Configuration.GetConnectionString("DefaultConnection");
	o.SchemaName = "dbo";
	o.TableName = "AppCache";
});
builder.Services.AddSession(options =>
{
	options.IdleTimeout = TimeSpan.FromHours(8);
	options.Cookie.HttpOnly = true;
	options.Cookie.IsEssential = true;
	options.Cookie.Name = "CrossBuy.Session";
	// the same login cookie must work whether the dev hits Kestrel (http://localhost:5000) or
	// IIS Express (https://localhost:44368) — a Secure-only cookie set on HTTPS is dropped on HTTP
	// (and vice-versa), forcing a re-login when switching instances. None + Lax keeps it usable on both.
	// GAPS §21 0.8: outside development the session cookie is HTTPS-only. In development it follows the request,
	// so an http Kestrel and an https IIS Express each keep their own (switching between them signs in again).
	options.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
	options.Cookie.SameSite = SameSiteMode.Lax;
});
// ================================================================================================
// SINGLE SIGN-ON (Microsoft / Google)
//
// EACH PROVIDER IS REGISTERED ONLY IF IT IS CONFIGURED. That is not defensive coding, it is the
// feature: the sign-in page renders a button for every scheme the application reports, so an
// unconfigured provider has no scheme, no button, and no way for a user to click something that
// cannot work. The sign-in screen used to carry Google and Apple buttons whose href was "#" — a door
// painted on a wall — and this is what stops that from coming back by accident.
//
// SECRETS DO NOT LIVE IN appsettings.json. Put them in user-secrets in development and in the
// environment (Authentication__Microsoft__ClientSecret) in production; the configuration system
// reads all three the same way, so nothing below changes when they move.
//
// WHAT AN EXTERNAL IDENTITY IS ALLOWED TO DO: sign in an account that ALREADY EXISTS, matched on
// e-mail. It may not create one. Accounts here carry a branch, a role and an employee record that
// only an administrator can decide, so a self-provisioned user would be an account with no place in
// the organisation. AccountController.ExternalLoginCallback is where that rule is enforced.
// ================================================================================================
var ssoMicrosoft = builder.Configuration.GetSection("Authentication:Microsoft");
var ssoGoogle = builder.Configuration.GetSection("Authentication:Google");

var authBuilder = builder.Services.AddAuthentication(
        CertificateAuthenticationDefaults.AuthenticationScheme)
    .AddCertificate()
    .AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, options =>
    {
        var jwt = builder.Configuration.GetSection("Jwt");
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwt["Issuer"],
            ValidAudience = jwt["Audience"],
            IssuerSigningKey = new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes(jwt["Key"]!)),
            ClockSkew = TimeSpan.Zero
        };
        // allow SignalR (mobile) to pass the JWT via the access_token query string
        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = ctx =>
            {
                var accessToken = ctx.Request.Query["access_token"];
                if (!string.IsNullOrEmpty(accessToken) &&
                    ctx.HttpContext.Request.Path.StartsWithSegments("/hubs"))
                {
                    ctx.Token = accessToken;
                }
                return Task.CompletedTask;
            },
            // GAPS §21 0.5: a signature and an expiry are not an account. Every request re-reads the user, the
            // employee and the security stamp, so disabling either or moving the stamp ends the token at once.
            OnTokenValidated = async ctx =>
            {
                var userId = CrossBuy.BL.Platform.MobileTokenCheck.UserIdOf(ctx.Principal);
                if (string.IsNullOrEmpty(userId)) { ctx.Fail("token names no user"); return; }
                var services = ctx.HttpContext.RequestServices;
                var users = services.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<CrossBuy.Models.Context.Admin.Users>>();
                var db = services.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>();
                var user = await users.FindByIdAsync(userId);
                // Employee carries no company filter by design (the company is resolved FROM it): no bypass needed.
                var employeeActive = user != null && await db.Employee
                    .AnyAsync(e => e.UserId == userId && e.IsActive);
                var refusal = CrossBuy.BL.Platform.MobileTokenCheck.Refusal(
                    ctx.Principal?.FindFirst(CrossBuy.BL.Platform.MobileTokenCheck.StampClaim)?.Value,
                    user != null, user?.IsActive == true, user?.IsEndUser == true, employeeActive, user?.SecurityStamp);
                if (refusal != null) ctx.Fail(refusal);
            }
        };
    });

// ---- the two providers, each behind its own configuration --------------------------------------
if (!string.IsNullOrWhiteSpace(ssoMicrosoft["ClientId"]) && !string.IsNullOrWhiteSpace(ssoMicrosoft["ClientSecret"]))
{
    authBuilder.AddMicrosoftAccount(options =>
    {
        options.ClientId = ssoMicrosoft["ClientId"]!;
        options.ClientSecret = ssoMicrosoft["ClientSecret"]!;
        // The callback path is the one registered with the provider; changing it here means changing
        // it in the Azure app registration too, so it is left at the framework default on purpose.
        options.SaveTokens = false;   // nothing in this application calls Graph on the user's behalf
    });
}

if (!string.IsNullOrWhiteSpace(ssoGoogle["ClientId"]) && !string.IsNullOrWhiteSpace(ssoGoogle["ClientSecret"]))
{
    authBuilder.AddGoogle(options =>
    {
        options.ClientId = ssoGoogle["ClientId"]!;
        options.ClientSecret = ssoGoogle["ClientSecret"]!;
        options.SaveTokens = false;
    });
}

// CLIENT PORTAL AUTHENTICATION - a dedicated scheme and cookie for the EXTERNAL audience.
//
// Placed AFTER the registrations above on purpose: those establish the application defaults
// (AddIdentity names the identity schemes, AddAuthentication(Certificate) names the DefaultScheme),
// and this one must be read as adding to them rather than competing with them. It calls
// AddAuthentication() with NO argument, so every default survives it untouched - which is the
// whole reason a portal cookie cannot satisfy an internal [Authorize].
//
// One line, by SHF-01: the scheme, the cookie policy and the authorization policy all live in
// PortalAuthenticationRegistration, where they can be tested.
builder.Services.AddCrossBuyPortalAuthentication();

// CORS so the mobile app (and any external client) can reach the API

builder.Services.AddCors(options =>
{
    options.AddPolicy("MobileCors", policy =>
        policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod());
});

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ITokenService, TokenService>();

// AI layer: typed client proxying to the Python AI service (crossbuy_ai, :8000).
// The shared secret is sent on every call; the Python side rejects without it.
builder.Services.AddHttpClient<IAiService, AiService>((sp, c) =>
{
    var cfg = sp.GetRequiredService<IConfiguration>();
    c.BaseAddress = new Uri(cfg["AiService:BaseUrl"] ?? "http://localhost:8000");
    // Attached ONLY when a usable secret exists. `?? ""` sent an EMPTY credential, which is
    // fail-open: the request still left the estate and was merely refused at the far end.
    // IsUsableSecret is the committed egress rule (AiEgressPolicy), so both layers agree.
    var secret = cfg["AiService:Secret"];
    if (CrossBuy.BL.Platform.Ai.AiEgressPolicy.IsUsableSecret(secret))
        c.DefaultRequestHeaders.Add("X-AI-Secret", secret);
    c.Timeout = TimeSpan.FromSeconds(120);
});
// AI GOVERNANCE RUNTIME (integration hotfix). Committed HEAD registered IAiInsightsService while
// its IAiEgressPolicy dependency had no registration, so ValidateOnBuild threw before startup and
// the application could not boot at all. These are the only two the graph actually needs.
//
// Neither enables anything. AiProviderAuthority approves NOTHING by construction — it returns
// UnderAssessment or OwnerDecisionRequired, both of which deny — and AiEgressPolicy is the gate that
// asks it. Registering them restores the refusal path; without them there is no path at all.
builder.Services.AddSingleton<CrossBuy.BL.Platform.Ai.IAiProviderAuthority, CrossBuy.BL.Platform.Ai.AiProviderAuthority>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAiEgressPolicy, CrossBuy.BL.Platform.Ai.AiEgressPolicy>();
builder.Services.AddScoped<IAiInsightsService, AiInsightsService>();

// ---- AI Foundation Increment 1 — read-only projection boundary ----
// The consumer writes AiProjections and NOTHING else: no business writes, no model call, no provider.
// Registration only decides what it is OFFERED; IAiConsumerGrants (default-deny) decides what it may keep.
// Outbox consumers. BusinessEventConsumers.Registered must stay in step with what is registered
// here, in BOTH directions: a name with no implementation accumulates dispatch rows nothing drains
// (BusinessEventDispatchWorker logs an error for each), and an implementation with no name is never
// dispatched to at all. All three names in Registered now have one.
builder.Services.AddScoped<CrossBuy.BL.Platform.IBusinessEventConsumer, CrossBuy.BL.Platform.TimelineProjectionConsumer>();
builder.Services.AddScoped<CrossBuy.BL.Platform.IBusinessEventConsumer, CrossBuy.BL.Platform.NotificationProjectionConsumer>();   // slice 2
builder.Services.AddScoped<CrossBuy.BL.Platform.IBusinessEventNotificationMapper, CrossBuy.BL.Platform.BusinessEventNotificationMapper>();
builder.Services.AddScoped<CrossBuy.BL.Platform.IBusinessEventConsumer, CrossBuy.BL.Platform.Ai.AiProjectionConsumer>();

// ---- CONVERGENCE STAGE 4 - TASK ORCHESTRATION (generic engine only) ----
//
// THREE REGISTRATIONS, AND NOT ONE RULE. The engine projects committed business events into managed
// work; the rules that decide WHICH events are work belong to their module waves and arrive with the
// producers that emit them. An unregistered rule set is not a gap here - the engine resolves
// IEnumerable<ITaskOrchestrationRule>, so an empty set means every event is Ignored, which is a
// successful no-op and exactly the intended state until the first module wave lands.
//
// THE CONSUMER NAME AND ITS IMPLEMENTATION LAND TOGETHER, which is why Stage 2 deferred the name.
// BusinessEventConsumers.Registered gained TaskOrchestration in this same commit: a name without an
// implementation accumulates dispatch rows nothing drains, and an implementation without a name is
// never dispatched to. Both directions are now satisfied.
//
// SCOPED, because the engine takes CrossDbContext and ITaskService. A singleton would capture a
// scoped context and fail intermittently under load rather than at startup.
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskWorkPolicyResolver, CrossBuy.BL.Platform.Orchestration.TaskWorkPolicyResolver>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationService, CrossBuy.BL.Platform.Orchestration.TaskOrchestrationService>();
builder.Services.AddScoped<CrossBuy.BL.Platform.IBusinessEventConsumer, CrossBuy.BL.Platform.Orchestration.TaskOrchestrationConsumer>();
builder.Services.AddScoped<CrossBuy.BL.Platform.IBusinessEventConsumer, CrossBuy.BL.Platform.Orchestration.TaskAutomationConsumer>();   // Tasks hub §10.17: automation rules (Task.* only)

// ---- TAB-6 P0 - THE FIRST BUSINESS ORCHESTRATION RULE ----
//
// The Stage 4 note above says the rules "arrive with the producers that emit them". Stage 5 landed
// that producer, so this is that arrival: ProjectMilestoneService emits ProjectMilestone.Created,
// StatusChanged and Deleted, and this rule is what turns them into managed work.
//
// ONE LINE, because ONE milestone is ONE commitment and ONE piece of work across its whole
// lifecycle: Created opens it and whichever fact settles the commitment - a terminal status or a
// deletion - closes that same task through one rule key. There is no second projection, so there is
// no second registration.
//
// SCOPED, matching the three registrations above and every other rule shape on the platform. The
// rule itself is stateless and pure, but the engine that resolves it is scoped, and a singleton rule
// in a scoped enumerable is a lifetime mismatch nobody needs to reason about later.
//
// NOTHING GENERIC CHANGED TO ACCOMMODATE IT. The engine already resolves
// IEnumerable<ITaskOrchestrationRule>; this simply makes the set non-empty for the first time.
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.ProjectMilestoneOrchestrationRule>();

// ---- DOCUMENT VERIFICATION - the second rule, and the first one whose producer is already live ----
//
// WHAT TURNS ON. PlatformDocumentService.SubmitAsync already emits DocumentSubmitted, and the only
// exits from Status="Submitted" are VerifyAsync/RejectAsync, both of which require employee-manage -
// an authority the submitter provably does not hold. So a submitted document is already work somebody
// owes an answer to; this registration is what makes that waiting VISIBLE as a task.
//
// WHAT DOES NOT. Upload is untouched: UploadAsync lands Status="Active" and emits nothing, so routine
// HR filing creates no work. A portal caller cannot reach SubmitAsync at all - ScopeAsync refuses a
// context with no employee - so no client upload can open an internal verification task.
//
// THE TASK IS CREATED UNASSIGNED, for a deployment to route through TaskAutoRule exactly as document
// EXPIRY work already is. Switch it off per company with TaskAutoRule(RuleType="DocumentVerification",
// IsActive=false); absent means on, which is the convention DocumentExpiryProjection established.
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.DocumentVerificationRule>();

// ---- CONVERGENCE STAGE 5 - PROJECTS-2 milestone service ----
// ONE scoped registration. A registration is not a permission: the milestone endpoints
// authorize through the Projects module authority that already exists, and this adds no
// MapPermission. Scoped because the DbContext is; a singleton would capture a scoped context.
builder.Services.AddScoped<IProjectMilestoneService, ProjectMilestoneService>();

builder.Services.AddSingleton<CrossBuy.BL.Platform.Ai.IAiConsumerGrants, CrossBuy.BL.Platform.Ai.AiConsumerGrants>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAiProjectionStore, CrossBuy.BL.Platform.Ai.AiProjectionStore>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAiProjectionBuilder, CrossBuy.BL.Platform.Ai.TaskLifecycleProjectionBuilder>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAiProjectionBuilder, CrossBuy.BL.Platform.Ai.CalendarSchedulingProjectionBuilder>();

// ---- AI Foundation Increment 2 — secure READ side + revocation ----
// The reader re-authorizes every row against the AUTHENTICATED USER's BusinessContext on every call; it
// never runs as a system context and exposes no IQueryable. Revocation is tenant-scoped and idempotent.
builder.Services.AddSingleton<CrossBuy.BL.Platform.Ai.IAiProjectionShapeRegistry, CrossBuy.BL.Platform.Ai.AiProjectionShapeRegistry>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAiProjectionReader, CrossBuy.BL.Platform.Ai.AiProjectionReader>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAiProjectionRevocationService, CrossBuy.BL.Platform.Ai.AiProjectionRevocationService>();

// ---- AI Foundation Increment 3 — egress governance + retention ----
// IAiEgressPolicy is the ONE boundary that approves outbound AI data; IAiService cannot be called
// without an AiEgressApproval that only this policy can mint. The retention registry decides how long
// AI-derived data may exist, and a shape with no declared policy is never persisted.
// IAiEgressPolicy is already registered above, in the AI GOVERNANCE RUNTIME block.
builder.Services.AddSingleton<CrossBuy.BL.Platform.Ai.IAiRetentionPolicyRegistry, CrossBuy.BL.Platform.Ai.AiRetentionPolicyRegistry>();

// ---- AI Foundation Increment 4.3 — RUNTIME PROVIDER APPROVAL (BLOCKER-1) ----
// The governance record that decides whether an EXTERNAL processor is approved. Registered as a
// SINGLETON because it holds no per-request state and reads nothing: no configuration, no HttpContext,
// no environment. Before this existed, `AiService:DestinationClass` in a settings file was the entire
// approval — a configuration line could confer authority the owner had never granted.
// IAiProviderAuthority is already registered above, in the AI GOVERNANCE RUNTIME block.

// ---- AI Foundation Increment 4.5 — cost, volume and failure controls ----
//
// SINGLETONS because they hold counters that must survive across requests — a per-request rate limiter
// counts to one and permits everything. They read IConfiguration for their NUMBERS only; none of them
// can approve a provider, and none is on the local-loopback path.
builder.Services.AddSingleton<CrossBuy.BL.Platform.Ai.IAiRateLimiter, CrossBuy.BL.Platform.Ai.AiRateLimiter>();
// GAPS §22 0.6: the anonymous storefront pages are throttled per client address (StoreThrottle); every other path is
// unlimited here. A global limiter keyed on the path, so it does not depend on where routing sits in this pipeline.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.GlobalLimiter = System.Threading.RateLimiting.PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
        CrossBuy.BL.StoreThrottle.Applies(ctx.Request.Path)
            ? System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter("store:" + (ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
                _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
                { PermitLimit = CrossBuy.BL.StoreThrottle.PermitPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 })
            : System.Threading.RateLimiting.RateLimitPartition.GetNoLimiter("other"));
});
builder.Services.AddSingleton<CrossBuy.BL.Platform.Ai.IAiPricingProvider, CrossBuy.BL.Platform.Ai.AiConfiguredPricingProvider>();
builder.Services.AddSingleton<CrossBuy.BL.Platform.Ai.IAiUsageGuard, CrossBuy.BL.Platform.Ai.AiUsageGuard>();
builder.Services.AddSingleton<CrossBuy.BL.Platform.Ai.IAiProviderSwitchboard, CrossBuy.BL.Platform.Ai.AiProviderSwitchboard>();
builder.Services.AddSingleton<CrossBuy.BL.Platform.Ai.IAiCircuitBreaker, CrossBuy.BL.Platform.Ai.AiCircuitBreaker>();

// ---- Increment 4.6 — the audit is now DURABLE as well as logged ----
//
// SCOPED, not singleton: the store takes CrossDbContext, which is scoped. AiEgressAuditSink writes the
// structured log line FIRST and the database row SECOND — the copy that cannot fail is written before
// the one that can — and a persistence failure never propagates to the caller. See the Phase 5 note on
// AiEgressAuditSink for why a failed audit does not fail (or retry) a paid provider call.
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAiEgressAuditStore, CrossBuy.BL.Platform.Ai.SqlAiEgressAuditStore>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAiEgressAuditSink, CrossBuy.BL.Platform.Ai.AiEgressAuditSink>();

// The OpenAI adapter. Registering it does NOT approve OpenAI: SendAsync requires an AiEgressApproval,
// which only AiEgressPolicy can mint and which it will not mint for an unapproved external processor.
// The adapter is resolvable, testable and — today — unreachable.
builder.Services.AddHttpClient(CrossBuy.BL.Platform.Ai.OpenAiProviderAdapter.HttpClientName, (sp, c) =>
{
    var cfg = sp.GetRequiredService<IConfiguration>();
    var opt = CrossBuy.BL.Platform.Ai.OpenAiOptions.FromConfiguration(cfg);

    // No Authorization header here. The credential is attached per request and never stored on a shared
    // handler, so it cannot outlive the call or be observed by another caller.
    c.Timeout = TimeSpan.FromSeconds(opt.TimeoutSeconds + 5);   // backstop; the adapter's own token fires first
});
builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAiExternalProvider, CrossBuy.BL.Platform.Ai.OpenAiProviderAdapter>();


// Swagger / OpenAPI — only documents the mobile/web REST API (the /api/* controllers)
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo
    {
        Title = "CrossBuy API",
        Version = "v1",
        Description = "REST API for the CrossBuy mobile app and React web (JWT-secured)."
    });

    // Only show the REST endpoints (skip the MVC view controllers to avoid route conflicts)
    c.DocInclusionPredicate((_, api) => api.RelativePath?.StartsWith("api/") == true);
    c.ResolveConflictingActions(apis => apis.First());

    // JWT bearer support in the Swagger UI ("Authorize" button)
    var scheme = new Microsoft.OpenApi.Models.OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = Microsoft.OpenApi.Models.SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = Microsoft.OpenApi.Models.ParameterLocation.Header,
        Description = "Paste the token from /api/auth/login (without the word 'Bearer').",
        Reference = new Microsoft.OpenApi.Models.OpenApiReference
        {
            Type = Microsoft.OpenApi.Models.ReferenceType.SecurityScheme,
            Id = "Bearer"
        }
    };
    c.AddSecurityDefinition("Bearer", scheme);
    c.AddSecurityRequirement(new Microsoft.OpenApi.Models.OpenApiSecurityRequirement
    {
        { scheme, Array.Empty<string>() }
    });
});

builder.Services.AddAutoMapper(typeof(Program));

builder.Services.AddScoped<CrossBuy.BL.Platform.ITagService, CrossBuy.BL.Platform.TagService>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.CrmFollowUpRule>();
// Tasks Hub step 4: hospital and pharmacy work becomes tasks (consultation, consult request, dispense).
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.HospitalConsultationWorkRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.HospitalConsultRequestRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.PharmacyDispenseWorkRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.HospitalReferralRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.PharmacyReturnWorkRule>();   // §9.30 lab and radiology work below
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.LabResultWorkRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.LabVerifyWorkRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.RadScanWorkRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.RadReportWorkRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.HospitalAdmitWorkRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.HospitalDischargeWorkRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.HospitalDischargeSummaryWorkRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.HospitalPreauthRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.OrderFollowUpRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.CrmDiscountApprovalRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.HospitalClaimBatchRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.DeliveryInvoicingRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.CrmDealPastCloseRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.VatReturnRule>();   // Tasks hub §9.37
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.PosSyncConflictRule>();   // Tasks hub §9.38
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.PeriodCloseRule>();   // Tasks hub §9.39
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.CrmLeadFirstContactRule>();   // Tasks hub §9.40
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.CrmConversationReplyRule>();   // Tasks hub §9.41
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.PosShiftLeftOpenRule>();   // Tasks hub §9.43
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.StockBatchExpiryRule>();   // Tasks hub §9.44
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.TaskRecurrenceRule>();   // Tasks hub §10.2
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.TaskRequestRule>();   // Tasks hub §10.15: request forms
builder.Services.AddScoped<CrossBuy.BL.TasksHub.ITaskRequestService, CrossBuy.BL.TasksHub.TaskRequestService>();   // Tasks hub §10.15
builder.Services.AddScoped<CrossBuy.BL.TasksHub.ITaskDayLogService, CrossBuy.BL.TasksHub.TaskDayLogService>();   // Tasks hub §10.16: my daily log
builder.Services.AddScoped<CrossBuy.BL.TasksHub.ITaskAutomationService, CrossBuy.BL.TasksHub.TaskAutomationService>();   // Tasks hub §10.17: automation rules
builder.Services.AddScoped<CrossBuy.BL.TasksHub.ITaskWorkloadService, CrossBuy.BL.TasksHub.TaskWorkloadService>();   // Tasks hub §10.18: workload grid
builder.Services.AddScoped<CrossBuy.BL.TasksHub.ITaskCustomerConversationService, CrossBuy.BL.TasksHub.TaskCustomerConversationService>();   // Tasks hub §10.20: the customer conversation on a portal request
builder.Services.AddScoped<CrossBuy.BL.TasksHub.ITaskOfflineSyncService, CrossBuy.BL.TasksHub.TaskOfflineSyncService>();   // Tasks hub §10.21: the phone's offline actions, each done once
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.StockDocumentWorkRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.BusinessDocumentWorkRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.PosShiftWorkRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.SiteReportWorkRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.SiteReportReviewRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.SiteReportApprovalRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.AssetWorkRule>();
// order matters: close the schedule's previous due task before opening the next one
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.MaintenanceDueCloseRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.MaintenanceDueOpenRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.KitchenShortageRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.KitchenWasteReviewRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.HrRenewalCloseRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.CrmTicketCloseRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.CrmTicketOpenRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.CrmTicketReplyCloseRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.CrmTicketReplyOpenRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.CrmTicketRescheduleRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.CrmTicketReplyRescheduleRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.BankReconciliationWorkRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.BankReconDifferenceCloseRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.BankReconDifferenceOpenRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.WorkOrderProductionCloseRule>();
builder.Services.AddScoped<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule, CrossBuy.BL.Platform.Orchestration.WorkOrderProductionOpenRule>();
var app = builder.Build();

// [DIAG] confirm DataProtection key ring is shared across run modes (CLI vs IIS Express vs VS)
{
    var keyCount = Directory.Exists(keysDir) ? Directory.GetFiles(keysDir, "key-*.xml").Length : 0;
    app.Logger.LogWarning("[AUTH-DIAG] DataProtection keysDir={Dir} keyFiles={Count} AppName=CrossBuy ContentRoot={Root} Urls={Urls}",
        keysDir, keyCount, app.Environment.ContentRootPath, string.Join(',', app.Urls.Count == 0 ? new[] { "(from launchSettings/ASPNETCORE_URLS)" } : app.Urls.ToArray()));
}

// AI SKILLS ARE READ AT STARTUP, AND A REFUSED ONE IS AN ERROR IN THE LOG. The catalogue used to be read
// lazily, so a skill the loader refused was logged only when someone first asked the assistant — and from
// 2026-12-13 every accounting skill was silently refused for a day. Each refusal is also logged on its own
// (file + reason) by AiSkillCatalog; AiSkillsTests.Every_shipped_skill_loads… fails on any of them.
{
    var aiSkills = app.Services.GetRequiredService<CrossBuy.BL.Platform.Ai.IAiSkills>();
    if (aiSkills.Rejected.Count > 0)
        app.Logger.LogError("[AI-SKILLS] {Refused} skill(s) refused at startup and never offered ({Loaded} loaded): {List}",
            aiSkills.Rejected.Count, aiSkills.Skills.Count, string.Join(" | ", aiSkills.Rejected.Select(r => r.Folder + ": " + r.Reason)));
    else
        app.Logger.LogInformation("[AI-SKILLS] {Loaded} skills loaded, none refused.", aiSkills.Skills.Count);
}

// GAPS §21 0.8: HSTS outside development (localhost is exempt by default), and the security headers on every
// response that did not set its own (SecurityHeaders explains the frame rule for the embeddable endpoints).
if (!app.Environment.IsDevelopment()) app.UseHsts();
app.Use(async (ctx, next) =>
{
    ctx.Response.OnStarting(() => { CrossBuy.BL.Platform.SecurityHeaders.Apply(ctx.Response.Headers); return Task.CompletedTask; });
    await next();
});

app.UseSwagger();
app.UseSwaggerUI(c =>
{
    c.SwaggerEndpoint("/swagger/v1/swagger.json", "CrossBuy API v1");
    c.DocumentTitle = "CrossBuy API";
});

app.UseAuthentication();

var localizationOptions = app.Services.GetRequiredService<IOptions<RequestLocalizationOptions>>().Value;
app.UseRequestLocalization(localizationOptions);

// serve modern image formats (avif/webp) — not in the default static-files MIME map,
// so without this they fall through to auth and return 302 instead of the image
var staticContentTypes = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();
staticContentTypes.Mappings[".avif"] = "image/avif";
staticContentTypes.Mappings[".webp"] = "image/webp";
staticContentTypes.Mappings[".webmanifest"] = "application/manifest+json";   // POS-9a: PWA manifest
// PrivateFileGate must sit immediately BEFORE UseStaticFiles: StaticFileMiddleware short-circuits and
// writes the response itself, so a gate placed after it never runs. Without this line every file the
// FileManager uploads under wwwroot/uploads/library is served anonymously to anyone with the URL.
CrossBuy.BL.Platform.PrivateFileGateExtensions.UsePrivateFileGate(app);
app.UseStaticFiles(new Microsoft.AspNetCore.Builder.StaticFileOptions
{
    ContentTypeProvider = staticContentTypes,
    // POS-9a: allow the root-served cashier service worker to claim the /pos/ scope
    OnPrepareResponse = ctx =>
    {
        if (ctx.File.Name.Equals("pos-sw.js", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Context.Response.Headers["Service-Worker-Allowed"] = "/pos/";
            ctx.Context.Response.Headers["Cache-Control"] = "no-cache";
        }
    }
});
app.UseRateLimiter();   // GAPS §22 0.6: after static files (never throttled), before the storefront actions
app.UseRouting();
app.UseCors("MobileCors");
// "Comm" is an ACTIVE feature - MainMenu registers an Email entry (Controller = "Comm", Action =
// "Index") and _LayoutInventory carries an Email button - but every one of those links is built by
// Url.Action, which emits "/Comm/Index". The bare "/Comm" was reached only by a hand-typed,
// bookmarked or shared URL, and by the UI conformance matrix, which is what reported it:
// authenticated "/Comm" resolved to CommController.Login, an action that does not exist, and
// returned an EMPTY 404 while "/Comm/Index" returned the real inbox. Unauthenticated it 302'd to
// sign-in, so the defect was invisible until a signed-in request asked for it. This maps the bare
// URL to the EXISTING Index action - no second screen, no redirect hop, no duplicated view.
app.MapControllerRoute(name: "comm-home", pattern: "Comm",
    defaults: new { controller = "Comm", action = "Index" });

app.MapControllerRoute(name: "calendar-home", pattern: "Calendar",
    defaults: new { controller = "Calendar", action = "Index" });

app.MapControllerRoute(name: "reports-home", pattern: "Reports",
    defaults: new { controller = "Reports", action = "Index" });

app.MapControllerRoute(name: "workspace-home", pattern: "Workspace",
    defaults: new { controller = "Workspace", action = "Index" });

// TAB-3 Internal Chat closure (F7). /Chat returned 404 while /Chat/Index worked: the default route
// supplies a controller but no action for a single-segment path, so the bare module URL never matched.
// Comm, Calendar, Reports and Workspace above already each carry this one line; Chat was simply missing
// from the list, which is why the navigation entry existed and the URL did not resolve. Same pattern,
// no new screen and no redirect chain.
app.MapControllerRoute(name: "chat-home", pattern: "Chat",
    defaults: new { controller = "Chat", action = "Index" });

app.MapControllerRoute(name: "business-event-monitor-home", pattern: "BusinessEventMonitor",
    defaults: new { controller = "BusinessEventMonitor", action = "Index" });

app.MapControllerRoute(name: "tasks-home", pattern: "Tasks",
    defaults: new { controller = "Tasks", action = "Index" });

// The notifications inbox: /Notifications returned an empty 404 (the default route's action is Login, which this
// controller does not have) while /Notifications/Index - what the bell's "View all" emits - worked. Same one line
// as Comm, Chat and Tasks above.
app.MapControllerRoute(name: "notifications-home", pattern: "Notifications",
    defaults: new { controller = "Notifications", action = "Index" });

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Account}/{action=Login}/{id?}");


app.Use(async (context, next) =>
{
    var culture = Thread.CurrentThread.CurrentCulture.TwoLetterISOLanguageName;

    context.Items["Culture"] = culture;

    await next.Invoke();
});

app.UseSession();

app.UseRouting();
app.MapControllers();
app.MapHub<NotificationsHub>("/hubs/notifications");
app.MapHub<CrossBuy.Hubs.PosHub>("/hubs/pos");
app.MapHub<CrossBuy.Hubs.ChatHub>("/hubs/chat");
app.MapHub<CrossBuy.Hubs.HospitalCallHub>("/hubs/calls");   // H176: hospital internal calls (ringing + WebRTC signalling only)
app.UseMiddleware<SessionValidationMiddleware>();

app.UseAuthentication();
app.UseAuthorization();

// Resolve the company scope ONCE per request, before any controller runs.
//
// The twelve pilot entities are filtered by ICompanyScopeHolder.FilterCompanyId, which is published
// only as a side effect of resolving a BusinessContext. A plain Accounting or Inventory screen
// queries CrossDbContext directly and resolves none, so its scope stayed 0 and the filter matched
// nothing: the Journals grid reported "0 results" against 2,740 rows that were sitting in the table.
//
// This middleware was written for exactly that and documents it in its own header; it had never been
// added to the pipeline. It does not throw, does not invent a company, and does not authorize - an
// anonymous request stays unresolved and simply reads no pilot rows.
app.UseMiddleware<CrossBuy.BL.Platform.CompanyScopeMiddleware>();

app.UseHttpsRedirection();

// ---- REPORTING: the platform rows the catalog implies ------------------------------------------
//
// EVERY REPORT RENDERS THROUGH A TEMPLATE, by owner's decision, so every registered report needs one
// to exist. SyncPlatformTemplatesAsync builds a Platform-scope template from each definition — its
// columns, its sorts, its page setup and a laid-out title/date/table — which is what makes the
// typeface, the paper, the margins and the heading of ANY report editable in Report Studio instead
// of being constants in C# that only a developer could change.
//
// Both syncs are IDEMPOTENT AND ADDITIVE and both say so in their own headers: they add what is
// missing and never rewrite or delete, so a deployment whose templates have been customised is left
// exactly as it is. SyncPlatformCategoriesAsync was written for start-up and had never been called
// from anywhere.
//
// IT MUST NOT STOP THE APPLICATION. A missing template degrades a report to the definition's own
// defaults; a seeder that throws on boot takes the whole product down. So it is logged and swallowed
// — the one case where that is the right trade.
using (var reportingScope = app.Services.CreateScope())
{
    try
    {
        var library = reportingScope.ServiceProvider.GetRequiredService<CrossBuy.BL.Reporting.IReportLibraryService>();
        var categories = await library.SyncPlatformCategoriesAsync();
        var templates = await library.SyncPlatformTemplatesAsync();

        // A SHIPPED DESIGN CORRECTED AFTER ITS FIRST START reaches the platform template the product wrote, as a
        // new version (every old one kept; a company's own template never touched). One line per template.
        // Reporting:RefreshShippedTemplates (default true), read once here, turns it off for an install without a deploy.
        if (app.Configuration.GetValue("Reporting:RefreshShippedTemplates", true))
        foreach (var r in await library.RefreshPlatformTemplatesAsync())
            app.Logger.LogInformation("[REPORTING] platform template {TemplateId} ({ReportCode}) given its corrected shipped design: version {From} -> {To}.",
                r.TemplateId, r.ReportCode, r.FromVersion, r.ToVersion);

        // AFTER the seed, because the rule is about what RUNS: a report resolves Personal before Company
        // before Platform, so a saved template of the user's own wins and the freshly seeded platform
        // default is never read. Seeding alone therefore left every template that actually runs falling
        // back to a font constant in code, which is what "everything renders from the template" forbids.
        var typography = await library.BackfillTemplateTypographyAsync();

        if (categories > 0 || templates > 0 || typography > 0)
            app.Logger.LogInformation(
                "[REPORTING] platform seed: +{Categories} categories, +{Templates} templates, "
                + "{Typography} templates given an explicit document face.",
                categories, templates, typography);
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "[REPORTING] platform seed failed; reports fall back to definition defaults.");
    }
}

app.Run();
