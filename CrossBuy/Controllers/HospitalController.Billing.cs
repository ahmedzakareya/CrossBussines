using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform;
using CrossBuy.Models;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers
{
	// ==========================================================================================
	// HOSPITAL — H6: billing and the cashier. The service catalogue, billing settings (tax and the
	// GL account map), bills, payments and cashier shifts. Every rule is HospitalBillingService's,
	// and the general ledger is reached only through the accounting journal engine.
	// ==========================================================================================
	public partial class HospitalController
	{
		public sealed class HospitalAddLineInput { public int ServiceId { get; set; } public decimal Quantity { get; set; } = 1; }
		public sealed class HospitalCollectInput { public decimal Amount { get; set; } public string Method { get; set; } = "Cash"; }
		public sealed class HospitalOpenShiftInput { public string Desk { get; set; } = ""; public decimal? OpeningFloat { get; set; } public int? TakeFrom { get; set; } }
		public sealed class HospitalCountShiftInput { public Dictionary<string, int> Counts { get; set; } = new(); public decimal LeftInDrawer { get; set; } public int? HandoverTo { get; set; } public string? Note { get; set; } }
		public sealed class HospitalReviewShiftInput { public string? Reason { get; set; } public string? RecountNote { get; set; } }

		private async Task<List<HospitalChoice>> PostingAccountsAsync(BusinessContext ctx, CancellationToken ct)
			=> await _db.Accounts.AsNoTracking().Where(a => a.CompanyID == ctx.CompanyId && a.IsActive && a.IsPostable).OrderBy(a => a.Code)
				.Select(a => new HospitalChoice(a.ID, a.Name, a.NameEn, a.Code)).ToListAsync(ct);

		// ---------------- the service catalogue ----------------

		[HospitalReceptionAllowed]   // H156: the reception desk works here (administrative)
		[HttpGet("Services")]
		[HospitalPerm(HospitalActions.Read)]
		public async Task<IActionResult> Services(string? category, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return RedirectToAction("Index", "Home");
			Chrome();
			ViewBag.Category = HospitalServiceCategories.IsKnown(category) ? category : null;
			ViewBag.CanManage = await _access.CanAsync(ctx, HospitalActions.Manage, null, ct);
			ViewBag.Departments = await _outpatient.DepartmentsAsync(ctx, ct);
			ViewBag.Accounts = await PostingAccountsAsync(ctx, ct);
			ViewBag.Currency = await _facility.CurrencyAsync(ctx, ct);
			ViewBag.All = await _billing.ServicesAsync(ctx, null, false, ct);
			return View(await _billing.ServicesAsync(ctx, ViewBag.Category as string, false, ct));
		}

		[HospitalReceptionAllowed]   // H156: the reception desk works here (administrative)
		[HttpPost("Services/Save"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		[NotAPatientRecord("a service of the price list")]
		public async Task<IActionResult> SaveService([FromBody] HospitalServiceInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await _billing.SaveServiceAsync(ctx, input ?? new(), ctx.EmployeeId, ct, HttpContext.Connection.RemoteIpAddress?.ToString()));   // sg113: the free-revisit audit names the address
		}

		[HospitalReceptionAllowed]   // H156: the reception desk works here (administrative)
		[HttpPost("Services/SeedDefaults"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		public async Task<IActionResult> SeedDefaultServices(CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await _billing.SeedDefaultServicesAsync(ctx, ctx.EmployeeId, ct));
		}

		/// The service picker (select2): `orderable` limits it to what a doctor orders.
		[HospitalReceptionAllowed]   // H156: the reception desk works here (administrative)
		[HttpGet("Services/Search")]
		[HospitalPerm(HospitalActions.Read)]
		public async Task<IActionResult> SearchServices(string? q, bool orderable = false, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			var term = (q ?? "").Trim();
			var currency = await _facility.CurrencyAsync(ctx, ct);
			var all = await _billing.ServicesAsync(ctx, null, true, ct);
			// H272: by the words typed, in any order, the Arabic folded (alef forms, the article) - "مجال الإبصار" found
			// nothing because the service is "فحص المجال البصري"; the best match first
			var words = term.Split(new[] { ' ', ',', '،', '+', '/', '-' }, StringSplitOptions.RemoveEmptyEntries)
				.Select(w => HospitalAllergyText.Fold(w.ToLowerInvariant())).Where(w => w.Length >= 2).Distinct().ToList();
			var pool = all.Where(s => s.Category != HospitalServiceCategories.Accommodation && (!orderable || HospitalServiceCategories.Orderable.Contains(s.Category)))
				.Select(s => (Service: s, Hay: HospitalAllergyText.Fold((s.Code + " " + s.Name + " " + s.NameEn).ToLowerInvariant()))).ToList();
			// a rare word weighs more than a common one ("فحص OCT": OCT before every other "فحص")
			var weight = words.ToDictionary(w => w, w => 1.0 / Math.Max(1, pool.Count(p => p.Hay.Contains(w, StringComparison.Ordinal))));
			double Score(string hay) => words.Count == 0 ? 1 : words.Where(w => hay.Contains(w, StringComparison.Ordinal)).Sum(w => weight[w]);
			var hits = pool.Select(p => (p.Service, Score: Score(p.Hay))).Where(x => x.Score > 0).OrderByDescending(x => x.Score).Select(x => x.Service)
				.Take(40);
			return Json(new
			{
				ok = true,
				results = hits.Select(s => new
				{
					id = s.ID, code = s.Code, name = DisplayName.Of(s.Name, s.NameEn), category = s.Category, price = s.Price,
					text = s.Code + " — " + DisplayName.Of(s.Name, s.NameEn) + " · " + (currency == null ? s.Price.ToString("0.00") : currency.Format(s.Price) + " " + currency.Label(DisplayName.IsArabic)),
				}),
			});
		}

		// ---------------- billing settings ----------------

		[HospitalReceptionAllowed]   // H156: the reception desk works here (administrative)
		[HttpGet("Settings/Billing")]
		[HospitalPerm(HospitalActions.Manage)]
		public async Task<IActionResult> BillingSettings(CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return RedirectToAction("Index", "Home");
			Chrome();
			ViewBag.Accounts = await PostingAccountsAsync(ctx, ct);
			ViewBag.Currency = await _facility.CurrencyAsync(ctx, ct);
			ViewBag.Insurance = await ClaimAccountingSvc.MappingAsync(ctx, ct);
			ViewBag.Payers = (await InsuranceSvc.PayersAsync(ctx, DateTime.UtcNow, ct)).Select(p => p.Payer).Where(p => p.IsActive).ToList();
			ViewBag.BloodMap = await BloodSvc.ProductServicesAsync(ctx, ct);   // H51
			ViewBag.Services = await _billing.ServicesAsync(ctx, null, true, ct);
			// SQL-122: the company's country, to name its legal cash limit when one is known
			ViewBag.Country = await _db.Companies.AsNoTracking().Where(c => c.CompanyID == ctx.CompanyId).Select(c => new[] { c.Country.CountryName, c.Country.CountryNameAr }).FirstOrDefaultAsync(ct);
			ViewBag.CashStep = await _billing.FacilityCashStepAsync(ctx, ct);   // sg99: the currency's smallest coin, or null
			ViewBag.FreeRevisitChanges = await _billing.FreeRevisitChangesAsync(ctx, 10, ct);   // sg113: who opened the window, and why
			return View(await _billing.SettingsAsync(ctx, ct));
		}

		public sealed class HospitalBloodServicesInput { public Dictionary<string, int?> Map { get; set; } = new(); }

		/// H51: what each blood product is charged as when a request is issued.
		[HospitalReceptionAllowed]   // H156: the reception desk works here (administrative)
		[HttpPost("Settings/Billing/Blood"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		public async Task<IActionResult> SaveBloodProductServices([FromBody] HospitalBloodServicesInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await BloodSvc.SaveProductServicesAsync(ctx, input.Map, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		[HospitalReceptionAllowed]   // H156: the reception desk works here (administrative)
		[HttpPost("Settings/Billing"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		public async Task<IActionResult> SaveBillingSettings([FromBody] HospitalBillingSettingsInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await _billing.SaveSettingsAsync(ctx, input ?? new(), ctx.EmployeeId, ct, HttpContext.Connection.RemoteIpAddress?.ToString()));   // sg113: the free-revisit audit names the address
		}

		// ---------------- bills ----------------

		[HospitalReceptionAllowed]   // H156: the reception desk works here (administrative)
		[HttpGet("Bills")]
		[HospitalPerm(HospitalActions.Read)]
		public async Task<IActionResult> Bills(string? status, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return RedirectToAction("Index", "Home");
			// Stays admitted before billing existed get their bill the first time the list is opened.
			var open = await _db.HospitalAdmissions.AsNoTracking().Where(a => a.CompanyId == ctx.CompanyId && a.Status == HospitalAdmissionStatus.Active).Select(a => a.ID).ToListAsync(ct);
			foreach (var id in open) await _billing.EnsureAdmissionBillAsync(ctx, id, ctx.EmployeeId, DateTime.UtcNow, ct);
			Chrome();
			ViewBag.Status = status is HospitalBillStatus.Open or HospitalBillStatus.Closed ? status : null;
			ViewBag.Currency = await _facility.CurrencyAsync(ctx, ct);
			return View(await _billing.BillsAsync(ctx, ViewBag.Status as string, null, DateTime.UtcNow, ct));
		}

		/// H271: one page of the bills - by bill number, the patient's name in either language or the file number, and the
		/// status - for the list's search and pager (the owner: every list has both).
		[HospitalReceptionAllowed]   // the same guard as the Bills page it fills
		[HttpGet("Bills/Data")]
		[HospitalPerm(HospitalActions.Read)]
		public async Task<IActionResult> BillsData(string? q, string? status, int page = 1, int pageSize = 25, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound();
			if (pageSize is < 1 or > 200) pageSize = 25;
			if (page < 1) page = 1;
			var st = status is HospitalBillStatus.Open or HospitalBillStatus.Closed ? status : null;
			IEnumerable<HospitalBillRow> all = await _billing.BillsAsync(ctx, st, null, DateTime.UtcNow, ct);
			foreach (var term in (q ?? "").Split(new[] { ' ', ',', '،' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
			{
				var t = term;
				all = all.Where(b => b.BillNo.Contains(t, StringComparison.OrdinalIgnoreCase) || b.Mrn.Contains(t, StringComparison.OrdinalIgnoreCase)
					|| b.PatientName.Contains(t, StringComparison.OrdinalIgnoreCase) || (b.PatientNameEn ?? "").Contains(t, StringComparison.OrdinalIgnoreCase));
			}
			var list = all.ToList();
			int pages = Math.Max(1, (int)Math.Ceiling(list.Count / (double)pageSize));
			if (page > pages) page = pages;
			Response.Headers["X-Total"] = list.Count.ToString();
			Response.Headers["X-Page"] = page.ToString();
			Response.Headers["X-Pages"] = pages.ToString();
			ViewBag.Currency = await _facility.CurrencyAsync(ctx, ct);
			return PartialView("_BillRows", list.Skip((page - 1) * pageSize).Take(pageSize).ToList());
		}

		[HospitalReceptionAllowed]   // H156: the reception desk works here (administrative)
		[HttpGet("Bill/{id:int}")]
		[HospitalPerm(HospitalActions.Read)]
		[HospitalRecord(HospitalRecordKind.Bill, "id")]
		public async Task<IActionResult> Bill(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return RedirectToAction("Index", "Home");
			var v = await _billing.BillAsync(ctx, id, DateTime.UtcNow, ct);
			if (v == null) return NotFound();
			Chrome();
			var (journal, missing) = await _billing.PreviewAsync(ctx, v, ct);
			var accIds = journal.Select(j => j.AccountId).Distinct().ToList();
			ViewBag.Journal = journal;
			ViewBag.JournalMissing = missing;
			ViewBag.AccountNames = await _db.Accounts.AsNoTracking().Where(a => a.CompanyID == ctx.CompanyId && accIds.Contains(a.ID))
				.ToDictionaryAsync(a => a.ID, a => a.Code + " · " + DisplayName.Of(a.Name, a.NameEn), ct);
			ViewBag.Currency = await _facility.CurrencyAsync(ctx, ct);
			ViewBag.CanBill = await _access.CanAsync(ctx, HospitalActions.Bill, null, ct);
			ViewBag.MyShift = ctx.EmployeeId is int me ? await _billing.OpenShiftOfAsync(ctx, me, ct) : null;
			ViewBag.CashStep = await _billing.CashStepAsync(ctx, ct, v.Foreign ? v.Bill.CurrencyId : null);   // sg99: cash on this bill is taken in whole coins; sg114: a foreign bill in its own currency's coins
			var (charity, charityReady) = await CharitySvc.ForBillAsync(ctx, v.Bill.ID, ct);   // H63
			ViewBag.Charity = charity; ViewBag.CharityReady = charityReady;
			ViewBag.CreditNotes = await _billing.CreditNotesAsync(ctx, v.Bill.ID, ct);   // H148
			ViewBag.CharityFunds = charityReady ? (await CharitySvc.FundsAsync(ctx, true, ct)).Funds.Where(f => f.AccountId != null).ToList() : new List<CrossBuy.Models.Context.Hospital.HospitalCharityFund>();
			ViewBag.CanManage = await _access.CanAsync(ctx, HospitalActions.Manage, null, ct);
			ViewBag.Me = ctx.EmployeeId;
			if (v.Bill.AdmissionId is int adm) ViewBag.Admission = await _db.HospitalAdmissions.AsNoTracking().FirstOrDefaultAsync(a => a.ID == adm && a.CompanyId == ctx.CompanyId, ct);
			if (v.Bill.EncounterId is int enc) ViewBag.Encounter = await _db.HospitalEncounters.AsNoTracking().FirstOrDefaultAsync(e => e.ID == enc && e.CompanyId == ctx.CompanyId, ct);
			return View(v);
		}

		[HospitalReceptionAllowed]   // H156: the reception desk works here (administrative)
		[HttpPost("Bill/{id:int}/Lines"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Bill)]
		[HospitalRecord(HospitalRecordKind.Bill, "id")]
		public async Task<IActionResult> AddBillLine(int id, [FromBody] HospitalAddLineInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await _billing.AddLineAsync(ctx, id, input?.ServiceId ?? 0, input?.Quantity ?? 1, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		[HospitalReceptionAllowed]   // H156: the reception desk works here (administrative)
		[HttpPost("BillLines/{id:int}/Remove"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Bill)]
		[HospitalRecord(HospitalRecordKind.BillLine, "id")]
		public async Task<IActionResult> RemoveBillLine(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await _billing.RemoveLineAsync(ctx, id, ct));
		}

		[HospitalReceptionAllowed]   // H156: the reception desk works here (administrative)
		[HttpPost("Bill/{id:int}/Collect"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Bill)]
		[HospitalRecord(HospitalRecordKind.Bill, "id")]
		public async Task<IActionResult> CollectPayment(int id, [FromBody] HospitalCollectInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx?.EmployeeId is not int me) return NotFound(new { ok = false, code = "not_found" });
			return Result(await _billing.CollectAsync(ctx, id, input?.Amount ?? 0, input?.Method ?? "", me, DateTime.UtcNow, ct));
		}

		[HospitalReceptionAllowed]   // H156: the reception desk works here (administrative)
		[HttpPost("Bill/{id:int}/Close"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Bill)]
		[HospitalRecord(HospitalRecordKind.Bill, "id")]
		public async Task<IActionResult> CloseBill(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await _billing.CloseAsync(ctx, id, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		// ---------------- the cashier: counts blind (SQL-205) ----------------

		private HospitalCashierShiftService? _shifts;
		private HospitalCashierShiftService ShiftSvc => _shifts ??= ActivatorUtilities.CreateInstance<HospitalCashierShiftService>(HttpContext.RequestServices, _billing);

		private static Dictionary<decimal, int> CountsOf(HospitalCountShiftInput? input)
		{
			var counts = new Dictionary<decimal, int>();
			foreach (var kv in input?.Counts ?? new())
				if (decimal.TryParse(kv.Key, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var d)) counts[d] = kv.Value;
			return counts;
		}

		/// The people named on the shifts, and what the count form needs: the notes and coins, and who may take the drawer.
		private async Task DrawerBagAsync(BusinessContext ctx, IEnumerable<int?> people, CancellationToken ct)
		{
			var currency = await _facility.CurrencyAsync(ctx, ct);
			ViewBag.Currency = currency;
			ViewBag.Denominations = HospitalBillingService.Denominations(currency?.Code);
			ViewBag.CashStaff = await ShiftSvc.CashStaffAsync(ctx, DateTime.UtcNow, ct);
			var ids = people.OfType<int>().Append(ctx.EmployeeId ?? 0).Distinct().ToList();
			ViewBag.People = (await _db.Employee.AsNoTracking().Where(e => ids.Contains(e.ID) && e.EmpCompanyID == ctx.CompanyId)
				.Select(e => new { e.ID, e.FullName, e.FullNameEn }).ToListAsync(ct)).ToDictionary(e => e.ID, e => (Name: DisplayName.Of(e.FullName, e.FullNameEn), En: e.FullNameEn ?? e.FullName));
			ViewBag.Photos = await EmployeePhotos.ResolveAsync(_db, ctx, ids, ct);
			ViewBag.Me = ctx.EmployeeId;
		}

		[HospitalReceptionAllowed]   // H156: the reception desk works here (administrative)
		[HttpGet("Cashier")]
		[HospitalPerm(HospitalActions.Bill)]
		public async Task<IActionResult> Cashier(CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx?.EmployeeId is not int me) return RedirectToAction("Index", "Home");
			Chrome();
			var mine = await ShiftSvc.MineAsync(ctx, me, DayStartUtc(DateTime.UtcNow), ct);
			var waiting = await ShiftSvc.WaitingForAsync(ctx, me, ct);
			ViewBag.Waiting = waiting;
			ViewBag.Current = await ShiftSvc.CurrentAsync(ctx, me, ct) is { } cur ? await _billing.ShiftFaceAsync(ctx, cur.ID, ct) : null;
			ViewBag.CanSupervise = await _access.CanAsync(ctx, HospitalActions.CashSupervise, null, ct);
			await DrawerBagAsync(ctx, waiting.Select(w => (int?)w.FromEmployeeId), ct);
			return View(mine);
		}

		[HospitalReceptionAllowed]   // H156: the reception desk works here (administrative)
		[HttpPost("Cashier/Open"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Bill)]
		[NotAPatientRecord("a cashier's drawer to take over")]
		public async Task<IActionResult> OpenShift([FromBody] HospitalOpenShiftInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx?.EmployeeId is not int me) return NotFound(new { ok = false, code = "not_found" });
			if (input?.OpeningFloat is not decimal f) return Result(HospitalResult.FailAt("openingFloat", "Write what you counted in the drawer; zero when it is empty"));
			return Result(await _billing.OpenShiftAsync(ctx, input.Desk ?? "", f, me, DateTime.UtcNow, ct, input.TakeFrom));
		}

		[HospitalReceptionAllowed]   // H156: the reception desk works here (administrative)
		[HttpPost("Cashier/{id:int}/Count"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Bill)]
		[NotAPatientRecord("a cashier's shift")]
		public async Task<IActionResult> CountShift(int id, [FromBody] HospitalCountShiftInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx?.EmployeeId is not int me) return NotFound(new { ok = false, code = "not_found" });
			return Result(await ShiftSvc.CountAsync(ctx, id, CountsOf(input), input?.LeftInDrawer ?? 0, input?.HandoverTo, null, me, DateTime.UtcNow, ct));
		}

		// ---------------- the cashiers' supervisor: sees the expected amount and closes (SQL-205) ----------------

		public sealed record HospitalCashierReviewPage(IReadOnlyList<HospitalShiftReview> Shifts, int Days, DateTime NowUtc);

		[HospitalReceptionAllowed]   // administrative: a cash supervisor reads no clinical content
		[HttpGet("CashierReview")]
		[HospitalPerm(HospitalActions.CashSupervise)]
		public async Task<IActionResult> CashierReview(int days = 7, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx?.EmployeeId is not int me) return RedirectToAction("Index", "Home");
			Chrome();
			if (days is not (1 or 7 or 30)) days = 7;
			var now = DateTime.UtcNow;
			var rows = await ShiftSvc.ReviewAsync(ctx, me, DayStartUtc(now).AddDays(1 - days), ct) ?? Array.Empty<HospitalShiftReview>();
			await DrawerBagAsync(ctx, rows.SelectMany(r => new int?[] { r.Shift.CashierEmployeeId, r.Shift.ClosedByEmployeeId, r.Shift.HandoverToEmployeeId, r.TakenByEmployeeId }
				.Concat(r.Counts.Select(c => (int?)c.ByEmployeeId))), ct);
			return View(new HospitalCashierReviewPage(rows, days, now));
		}

		[HospitalReceptionAllowed]   // administrative
		[HttpPost("CashierReview/{id:int}/Count"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.CashSupervise)]
		[NotAPatientRecord("a cashier's shift")]
		public async Task<IActionResult> CountAbsentShift(int id, [FromBody] HospitalCountShiftInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx?.EmployeeId is not int me) return NotFound(new { ok = false, code = "not_found" });
			return Result(await ShiftSvc.CountAsync(ctx, id, CountsOf(input), input?.LeftInDrawer ?? 0, input?.HandoverTo, input?.Note, me, DateTime.UtcNow, ct));
		}

		[HospitalReceptionAllowed]   // administrative
		[HttpPost("CashierReview/{id:int}/Recount"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.CashSupervise)]
		[NotAPatientRecord("a cashier's shift")]
		public async Task<IActionResult> RecountShift(int id, [FromBody] HospitalReviewShiftInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx?.EmployeeId is not int me) return NotFound(new { ok = false, code = "not_found" });
			return Result(await ShiftSvc.RecountAsync(ctx, id, input?.RecountNote, me, DateTime.UtcNow, ct));
		}

		[HospitalReceptionAllowed]   // administrative
		[HttpPost("CashierReview/{id:int}/Close"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.CashSupervise)]
		[NotAPatientRecord("a cashier's shift")]
		public async Task<IActionResult> CloseShift(int id, [FromBody] HospitalReviewShiftInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx?.EmployeeId is not int me) return NotFound(new { ok = false, code = "not_found" });
			return Result(await ShiftSvc.CloseAsync(ctx, id, input?.Reason, me, DateTime.UtcNow, ct));
		}
	}
}
