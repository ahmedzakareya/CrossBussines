using CrossBuy.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using System.Diagnostics;
using System.Globalization;

namespace CrossBuy.Controllers
{
    // PARTIAL: the public CRM lead form (CRM C2) lives in HomeController.WebForms.cs, on the same public surface.
    public partial class HomeController : Controller
    {
        private readonly ILogger<HomeController> _logger;
        private readonly IStringLocalizer<SharedResources> _localizer;
        private readonly CrossBuy.BL.IStoreCatalogService _catalog;   // E-commerce Phase 1 (display only)
        // Stage 1 Batch B / B3: from configuration via the public catalogue scope, not a bare constant. See StoreController.
        private int StoreCompanyId => _isolation.PublicCatalogCompanyId;
        private readonly CrossBuy.BL.Platform.ICompanyIsolationBypass _isolation;

        public HomeController(ILogger<HomeController> logger , IStringLocalizer<SharedResources> localizer, CrossBuy.BL.IStoreCatalogService catalog, CrossBuy.BL.Platform.ICompanyIsolationBypass isolation)
        {
            _logger = logger;
            _localizer = localizer;
            _catalog = catalog;
            _isolation = isolation;
        }

        public IActionResult Index()
        {
            ViewData["Culture"] = CultureInfo.CurrentCulture.Name;

            //var welcomeText = _localizer["WelcomeText"];
            //ViewBag.WelcomeMessage = welcomeText;

            var welcomeMessage = CrossBuy.Resources.SharedResources.WelcomeMessage;
            //ViewBag.WelcomeMessage = welcomeText;
            return View();
        }

        // GAPS §22 0.5: a closed store (Store:Enabled = false, or no store company configured) is refused by the public
        // scope; that refusal is now a 404, not an unhandled exception (a 500). The refusal is still audited by the scope.
        private IDisposable? OpenStore(string reason)
        {
            try { return _isolation.BeginPublicCatalogRead(reason); }
            catch (CrossBuy.Models.Platform.CompanyBypassDeniedException e) when (e.Kind == CrossBuy.Models.Platform.CompanyBypassKind.PublicCompanyRead) { return null; }
        }

        public IActionResult Privacy()
        {
            return View();
        }
        // E-commerce storefront catalog (display only) — reads the real Items + ItemCategories from the DB.
        [AllowAnonymous]   // public storefront — end users browse without the staff/admin login
        // GAPS §22 PHASE 1: search (q), category slug (cat), sort and in-stock-only, all optional and in the address,
        // so a filtered list can be shared like any other link.
        public async Task<IActionResult> Store(int page = 1, string? q = null, string? cat = null, string? sort = null, bool instock = false)
        {
            ViewBag.WelcomeMessage = CrossBuy.Resources.SharedResources.WelcomeMessage;
            // Explicit public catalogue scope — pinned to the configured company, read-only, not cross-company.
            using var publicScope = OpenStore("Anonymous storefront: catalogue home.");
            if (publicScope == null) return NotFound();
            var vm = new CrossBuy.ViewModel.StoreCatalogVM
            {
                Categories = await _catalog.GetCategoriesAsync(StoreCompanyId),
            };
            vm.Query = new CrossBuy.ViewModel.StoreQuery { Q = q, Cat = string.IsNullOrWhiteSpace(cat) ? null : cat.Trim(), Sort = sort, InStock = instock, Page = Math.Max(1, page) };
            (vm.Products, vm.Total) = await _catalog.SearchAsync(StoreCompanyId, vm.Query);
            vm.Page = vm.Query.Page;
            ViewData["StoreMeta"] = await _catalog.GetStoreMetaAsync(StoreCompanyId);
            return View(vm);
        }
        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        public IActionResult Error()
        {
            return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
        }

    }
}
