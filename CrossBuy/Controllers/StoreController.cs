using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
    // E-commerce storefront (DISPLAY ONLY). Reads storefront Items (STORE-*) from the DB.
    // No cart / stock / GL / transaction — just renders product/category data with the Nest theme design.
    // PUBLIC end-user area: browse without login (own visitor session), decoupled from the staff/admin login.
    [AllowAnonymous]
    public class StoreController : Controller
    {
        // Stage 1 Batch B / B3 — the bare constant is gone. The public catalogue company now comes from
        // configuration (Store:StoreCompanyId) through ICompanyIsolationBypass.PublicCatalogCompanyId, and every
        // read runs inside an explicit PublicCompanyRead scope.
        //
        // That scope PINS the company and stays fully filtered. It is deliberately NOT the cross-company
        // administrative bypass: an anonymous public page must never be able to hold a right that reads other
        // companies, and PublicCompanyRead.AllowsCrossCompany is false by construction.
        private int StoreCompanyId => _isolation.PublicCatalogCompanyId;
        private readonly CrossBuy.BL.IStoreCatalogService _catalog;
        private readonly CrossBuy.BL.IIdProtector _ids;
        private readonly CrossBuy.BL.Platform.ICompanyIsolationBypass _isolation;

        public StoreController(CrossBuy.BL.IStoreCatalogService catalog, CrossBuy.BL.IIdProtector ids, CrossBuy.BL.Platform.ICompanyIsolationBypass isolation)
        {
            _catalog = catalog; _ids = ids; _isolation = isolation;
        }

        // GAPS §22 0.5: a closed store (Store:Enabled = false, or no store company configured) is refused by the public
        // scope; that refusal is now a 404, not an unhandled exception (a 500). The refusal is still audited by the scope.
        private IDisposable? OpenStore(string reason)
        {
            try { return _isolation.BeginPublicCatalogRead(reason); }
            catch (CrossBuy.Models.Platform.CompanyBypassDeniedException e) when (e.Kind == CrossBuy.Models.Platform.CompanyBypassKind.PublicCompanyRead) { return null; }
        }

        // GET /Store/Product/{id} — GAPS §22 0.4: id is the product's stable slug (its code, lower-case), so a link can be shared,
        // bookmarked and indexed and survives a Data Protection key rotation. A link from before (an encrypted token) still
        // opens: it is answered with a permanent redirect to the slug, so old shares and search results move over by themselves.
        public async Task<IActionResult> Product(string id)
        {
            using var publicScope = OpenStore("Anonymous storefront: product page.");
            if (publicScope == null) return NotFound();
            var realId = await _catalog.ProductIdBySlugAsync(StoreCompanyId, id);
            if (realId == null)
            {
                var legacy = _ids.Unprotect(id);
                var slug = legacy == null ? null : await _catalog.ProductSlugAsync(StoreCompanyId, legacy.Value);
                return slug == null ? NotFound() : RedirectToActionPermanent(nameof(Product), new { id = slug });
            }
			var vm = await _catalog.GetProductAsync(StoreCompanyId, realId.Value);
            if (vm == null) return NotFound();
            ViewData["StoreMeta"] = await _catalog.GetStoreMetaAsync(StoreCompanyId);
            return View(vm);
        }

        // GET /Store/Category/{id} — the category's stable slug (its code); an old encrypted token redirects, as above
        public async Task<IActionResult> Category(string id)
        {
            using var publicScope = OpenStore("Anonymous storefront: category page.");
            if (publicScope == null) return NotFound();
            var realId = await _catalog.CategoryIdBySlugAsync(StoreCompanyId, id);
            if (realId == null)
            {
                var legacy = _ids.Unprotect(id);
                var slug = legacy == null ? null : await _catalog.CategorySlugAsync(StoreCompanyId, legacy.Value);
                return slug == null ? NotFound() : RedirectToActionPermanent(nameof(Category), new { id = slug });
            }
			var vm = await _catalog.GetCategoryAsync(StoreCompanyId, realId.Value);
            if (vm == null) return NotFound();
            ViewData["StoreMeta"] = await _catalog.GetStoreMetaAsync(StoreCompanyId);
            return View(vm);
        }
    }
}
