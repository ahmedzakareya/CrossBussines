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
        private readonly CrossBuy.BL.IStoreOrderService _orders;

        public StoreController(CrossBuy.BL.IStoreCatalogService catalog, CrossBuy.BL.IIdProtector ids, CrossBuy.BL.Platform.ICompanyIsolationBypass isolation, CrossBuy.BL.IStoreOrderService orders)
        {
            _catalog = catalog; _ids = ids; _isolation = isolation; _orders = orders;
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
            ViewData["StoreSettings"] = await _orders.GetSettingsAsync(StoreCompanyId);   // GAPS §22 PHASE 1: may an out-of-stock item be ordered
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

        // ================= GAPS §22 PHASE 1: cart and cash-on-delivery checkout =================
        //
        // The cart lives in the shopper's browser as product links and quantities, nothing more. Every price, tax and
        // total on these pages is worked out here from the published catalogue; nothing the browser sends is a price.
        // The checkout writes ONLY the web order (StoreOrderService): staff accept it into a sales order.

        // GET /Store/Cart
        public async Task<IActionResult> Cart()
        {
            using var publicScope = OpenStore("Anonymous storefront: cart page.");
            if (publicScope == null) return NotFound();
            ViewData["StoreMeta"] = await _catalog.GetStoreMetaAsync(StoreCompanyId);
            return View();
        }

        // GET /Store/CartLines?c=[{"slug":"store-0005","qty":2}] - the cart priced, as HTML in the page's language.
        // A GET: it reads and changes nothing, so it carries no anti-forgery token.
        public async Task<IActionResult> CartLines(string? c, bool summary = false)
        {
            using var publicScope = OpenStore("Anonymous storefront: pricing a cart.");
            if (publicScope == null) return NotFound();
            var cart = await _orders.PriceCartAsync(StoreCompanyId, ParseCart(c));
            ViewData["StoreMeta"] = await _catalog.GetStoreMetaAsync(StoreCompanyId);
            ViewData["Summary"] = summary;
            Response.Headers["Cache-Control"] = "no-store";
            return PartialView("_CartLines", cart);
        }

        // GET /Store/Checkout
        public async Task<IActionResult> Checkout()
        {
            using var publicScope = OpenStore("Anonymous storefront: checkout page.");
            if (publicScope == null) return NotFound();
            ViewData["StoreMeta"] = await _catalog.GetStoreMetaAsync(StoreCompanyId);
            return View(new CrossBuy.BL.StoreCheckoutInput { Country = "KW" });
        }

        // POST /Store/Checkout - the order, placed. On success the shopper lands on the order's own page.
        [HttpPost, ValidateAntiForgeryToken]
        [CrossBuy.Models.Platform.AnonymousByDesign("A shopper orders without an account (guest checkout). The request writes ONLY the web-order intake, " +
            "priced on the server from the published catalogue, in the configured store company; staff accept it into a sales order. " +
            "Throttled per address (StoreThrottle), anti-forgery checked, and one order per checkout key.")]
        public async Task<IActionResult> Checkout(CrossBuy.BL.StoreCheckoutInput input, string? cartJson)
        {
            using var publicScope = OpenStore("Anonymous storefront: placing an order.");
            if (publicScope == null) return NotFound();
            input.Lines = ParseCart(cartJson);
            var res = await _orders.PlaceAsync(StoreCompanyId, input);
            if (res.Ok) return RedirectToAction(nameof(Order), new { id = res.PublicKey, placed = "1" });
            ViewData["StoreMeta"] = await _catalog.GetStoreMetaAsync(StoreCompanyId);
            ViewData["Result"] = res;
            return View(input);
        }

        // GET /Store/Order/{publicKey} - the shopper's own order. The key is random and unguessable; the sequential
        // order number is never the link. Not for search engines.
        public async Task<IActionResult> Order(string id)
        {
            using var publicScope = OpenStore("Anonymous storefront: a shopper's order page.");
            if (publicScope == null) return NotFound();
            var order = await _orders.GetByPublicKeyAsync(StoreCompanyId, id);
            if (order == null) return NotFound();
            ViewData["StoreMeta"] = await _catalog.GetStoreMetaAsync(StoreCompanyId);
            Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
            Response.Headers["Cache-Control"] = "no-store";
            return View(order);
        }

        /// <summary>The browser's cart, as [{slug, qty}]. Anything unreadable is an empty cart, never an error page.</summary>
        [NonAction] public static List<CrossBuy.BL.StoreCartLineInput> ParseCart(string? json)
        {
            if (string.IsNullOrWhiteSpace(json) || json.Length > 8000) return new();
            try
            {
                return System.Text.Json.JsonSerializer.Deserialize<List<CrossBuy.BL.StoreCartLineInput>>(json,
                    new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true })?.Take(100).ToList() ?? new();
            }
            catch (System.Text.Json.JsonException) { return new(); }
        }
    }
}
