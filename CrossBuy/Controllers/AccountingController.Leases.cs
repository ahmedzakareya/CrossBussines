using System.Text.Json;
using CrossBuy.BL;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;

namespace CrossBuy.Controllers
{
	// ACCOUNTING item 22: IFRS 16 leases. Reading is accounting `read`; creating, activating, cancelling and running are
	// `post`, the permission that posts a journal entry by hand (same as the prepaid schedules of item 18). A refusal
	// that belongs to a field comes back as TempData "LeaseErr" = "<form>|<field>|<message>" and is shown in red under
	// that field when the dialog reopens with what was typed.
	public partial class AccountingController
	{
		private void LeaseRefused(string form, LeaseRefusal r)
			=> TempData["LeaseErr"] = form + "|" + (r.Field ?? "") + "|" + L[r.Message].Value;

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> Leases(string? q, int page = 1, [FromServices] ILeaseService leases = null!)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			const int size = 20;
			var today = DateTime.Today;
			var (rows, total) = await leases.ListAsync(co, q, page, size, today);
			ViewBag.Q = q; ViewBag.Page = Math.Max(1, page); ViewBag.PageSize = size; ViewBag.Total = total;
			ViewBag.Due = await leases.DueCountAsync(co, today);
			ViewBag.Accounts = await _coa.GetFlatAsync(co, postableOnly: true);
			// the dialog's defaults come from the account map (Settings › Account mapping); an unmapped role leaves the field
			// empty, never a guessed account. Cash and bank accounts are kept off the right-of-use asset and its depreciation.
			var cash = await CashAccounts.IdsAsync(_context, co);
			var map = new AccountMap(_context);
			var defaults = new Dictionary<string, int>();
			foreach (var (field, role) in LeaseDefaultRoles)
			{
				var r = await map.ResolveAsync(co, role);
				if (r.Refusal == null && r.AccountId is int aid && !(AccountRoles.Info(role).NoCash && cash.Contains(aid))) defaults[field] = aid;
			}
			ViewBag.LeaseDefaults = defaults;
			ViewBag.CashAccountIds = cash;
			ViewBag.CostCenters = await _costCenters.GetFlatAsync(co);
			ViewBag.Branches = await _context.Branches.AsNoTracking().Where(b => b.CompanyID == co)
				.OrderBy(b => b.Name).Select(b => new LeaseAccountRef { Id = b.ID, Name = b.NameAr ?? b.Name, NameEn = b.Name }).ToListAsync();   // Branch names are inverted: Name = English, NameAr = Arabic
			ViewBag.Vendors = await _context.Vendors.AsNoTracking().Where(v => v.CompanyID == co)
				.OrderBy(v => v.Name).Select(v => new LeaseAccountRef { Id = v.ID, Name = v.Name, NameEn = v.NameEn }).Take(500).ToListAsync();
			return View(rows);
		}

		// the new-lease dialog's fields and the account-map role that fills each
		internal static readonly (string Field, AccountRole Role)[] LeaseDefaultRoles =
		{
			("RouAssetAccountId", AccountRole.RightOfUseAsset), ("RouAccumDepAccountId", AccountRole.LeaseAccumDepreciation),
			("LiabilityAccountId", AccountRole.LeaseLiability), ("InterestAccountId", AccountRole.LeaseInterestExpense),
			("DepreciationAccountId", AccountRole.LeaseDepreciationExpense),
		};

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> Lease(int id, [FromServices] ILeaseService leases)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var d = await leases.GetAsync(co, id, DateTime.Today);
			if (d == null) return NotFound();
			return View(d);
		}

		/// The new-lease dialog's live preview: the same LeaseMath.Plan the save uses (no second copy of the arithmetic in
		/// the page). Reads nothing but the company's currency decimals and writes nothing.
		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> LeasePreview(DateTime? start, int? months, decimal? payment, decimal? ratePercent, string? timing, decimal? idc,
			[FromServices] ICurrencyRounding rounding)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return Json(new { ok = false });
			if (start == null || months is not int n || n < LeaseMath.MinTermMonths || n > 600 || payment is not decimal p || p <= 0
				|| ratePercent is not decimal r || r < 0 || r >= 100 || !LeaseTimings.IsKnown(timing) || (idc ?? 0) < 0)
				return Json(new { ok = false });
			var dp = await rounding.DecimalsAsync(co, null);
			var plan = LeaseMath.Plan(start.Value.Date, n, Math.Round(p, dp), r / 100m, timing!, Math.Round(idc ?? 0, dp), dp);
			var inv = System.Globalization.CultureInfo.InvariantCulture;
			return Json(new
			{
				ok = true, dp, liability = plan.Liability, rou = plan.RightOfUse, interest = plan.TotalInterest,
				months = plan.Months.Select(m => new { m.No, date = m.PeriodDate.ToString("yyyy-MM-dd", inv), m.Opening, m.Interest, m.Principal, m.Closing, m.Depreciation }),
			});
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> CreateLease(LeaseForm form, [FromServices] ILeaseService leases)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (refusal, id) = await leases.CreateAsync(co, form, _access.CurrentEmployeeId());
			if (refusal != null)
			{
				LeaseRefused("create", refusal);
				TempData["LeaseForm"] = JsonSerializer.Serialize(form);
				return RedirectToAction(nameof(Leases));
			}
			TempData["AccMsg"] = L["The lease was saved as a draft. Check its schedule, then activate it."].Value;
			return RedirectToAction(nameof(Lease), new { id });
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> ActivateLease(int id, [FromServices] ILeaseService leases)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await leases.ActivateAsync(co, id, _access.CurrentEmployeeId());
			TempData[refusal == null ? "AccMsg" : "AccErr"] = refusal == null ? L["The lease is active: its recognition entry is recorded."].Value : L[refusal.Message].Value;
			return RedirectToAction(nameof(Lease), new { id });
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> CancelLease(int id, [FromServices] ILeaseService leases)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await leases.CancelAsync(co, id, _access.CurrentEmployeeId());
			TempData[refusal == null ? "AccMsg" : "AccErr"] = refusal == null ? L["The lease was cancelled"].Value : L[refusal.Message].Value;
			return RedirectToAction(nameof(Lease), new { id });
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> RunLeasesDue(int? id, [FromServices] ILeaseService leases)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var r = await leases.RunDueAsync(co, DateTime.Today, _access.CurrentEmployeeId(), id);
			TempData["LeaseRun"] = JsonSerializer.Serialize(new
			{
				r.Posted, r.Drafts,
				// GetString(key, args): the indexer's .Value drops the arguments
				Failures = r.Failures.Select(f => new { f.What, Date = f.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), Error = L.GetString(f.Error, f.Amount).Value }).ToList(),
			});
			return id != null ? RedirectToAction(nameof(Lease), new { id }) : RedirectToAction(nameof(Leases));
		}
	}
}
