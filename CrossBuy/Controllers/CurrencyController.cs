using CrossBuy.BL;
using CrossBuy.Models;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;

namespace CrossBuy.Controllers
{
	// Multi-Currency 1-2: master screens — currencies, exchange rates, and branch/company
	// functional-currency setup (stable: locked after the first transaction).
	[SessionValidation]
	public class CurrencyController : Controller
	{
		private readonly CrossDbContext _context;
		private readonly ICurrencyService _currency;
		private readonly IFxRevaluationService _reval;
		private readonly IStringLocalizer<CrossBuy.SharedResources> L;

		// THE COMPANY IS RESOLVED, NEVER A COMPILE-TIME CONSTANT.
		//
		// This controller held `private const int DefaultCompanyId = 1`, so every screen under it showed
		// COMPANY 1 to whoever opened it — and these are WRITE screens. A company-2 accountant saw
		// company 1's branches and could set their functional currency. The guard was worse than the
		// display: "locked after the first posting" counted company 1's journal entries, so the
		// protection that makes a functional currency immutable was being measured against the wrong
		// books entirely.
		//
		// Same correction, same reasoning and same resolver as AccountingController's CORRECTION-005.
		private readonly CrossBuy.BL.Platform.IRequestCompanyResolver _company;

		public CurrencyController(CrossDbContext context, ICurrencyService currency, IFxRevaluationService reval, IStringLocalizer<CrossBuy.SharedResources> localizer, CrossBuy.BL.Platform.IRequestCompanyResolver company, IAccountingAccessService? access = null) { _context = context; _currency = currency; _reval = reval; L = localizer; _company = company; _access = access; }
		// §18 0.2: who posts a revaluation (it was posted with no actor).
		private readonly IAccountingAccessService? _access;

		// whether THIS company's books already have postings → functional currency becomes immutable
		private Task<bool> HasPostingsAsync(int companyId) => _context.JournalEntries.AnyAsync(e => e.CompanyID == companyId);

		// ---------------- Currencies ----------------
		// GAPS §18 0.1. The currency table is PLATFORM data: it has no CompanyID, and every company's rounding reads
		// its DecimalPlaces (CurrencyRounding). It was editable by any company's "manage" holder, so one accountant
		// setting KWD to 2 decimals cut the fils off every Kuwaiti company. Now only a platform administrator
		// (SuperAdmin / PlatformOps, the same test as the company directory) may add or edit a currency, and the
		// code and decimals of a currency IN USE cannot change at all, whoever asks.
		private bool IsPlatformAdministrator() => CrossBuy.BL.Platform.CompanyDirectoryScope.SeesAll(User);
		private static string Say(string ar, string en) => System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar" ? ar : en;

		// IN USE = something in ANY company is denominated in it. Read only from tables the company query filter does
		// not narrow (journal lines, branches, companies, bank accounts), so another company's use is never missed;
		// EGP is always in use because the rate tables pivot through it.
		public static async Task<HashSet<int>> CurrenciesInUseAsync(CrossDbContext db)
		{
			var ids = new HashSet<int>();
			ids.UnionWith(await db.JournalEntryLines.AsNoTracking().Where(l => l.CurrencyId != null).Select(l => l.CurrencyId!.Value).Distinct().ToListAsync());
			ids.UnionWith(await db.Branches.AsNoTracking().Where(b => b.FunctionalCurrencyId != null).Select(b => b.FunctionalCurrencyId!.Value).Distinct().ToListAsync());
			ids.UnionWith(await db.Companies.AsNoTracking().Where(c => c.DefaultCurrencyId != null).Select(c => c.DefaultCurrencyId!.Value).Distinct().ToListAsync());
			ids.UnionWith(await db.BankAccounts.AsNoTracking().Where(b => b.CurrencyId != null).Select(b => b.CurrencyId!.Value).Distinct().ToListAsync());
			ids.UnionWith(await db.Currencies.AsNoTracking().Where(c => c.Code == "EGP").Select(c => c.ID).ToListAsync());
			ids.Remove(0);
			return ids;
		}

		[HttpGet]
		public async Task<IActionResult> Currencies()
		{
			ViewBag.CanEdit = IsPlatformAdministrator();
			ViewBag.InUse = await CurrenciesInUseAsync(_context);
			return View(await _context.Currencies.AsNoTracking().OrderBy(c => c.Code).ToListAsync());
		}

		[HttpGet]
		public async Task<IActionResult> CurrenciesData()   // for any ajax consumers (kept simple)
			=> Json(await _context.Currencies.AsNoTracking().OrderBy(c => c.Code)
				.Select(c => new { c.ID, c.Code, c.Symbol, c.Name, c.NameEn, c.DecimalPlaces }).ToListAsync());

		[HttpPost][ValidateAntiForgeryToken][AccPerm("manage")]
		public async Task<IActionResult> SaveCurrency(int id, string code, string? symbol, string name, string? nameEn, byte decimalPlaces, decimal? cashStep = null)
		{
			if (!IsPlatformAdministrator())
			{
				TempData["AccErr"] = Say("العملات بيانات مشتركة بين كل الشركات، فلا يضيفها أو يعدّلها إلا مدير المنصة.",
					"Currencies are shared by every company, so only a platform administrator may add or edit one.");
				return RedirectToAction(nameof(Currencies));
			}
			code = (code ?? "").Trim().ToUpperInvariant();
			// sg62: what was typed wrong is red under its field in the reopened dialog, with what was typed
			var typed = new { id, code, symbol, name, nameEn, decimalPlaces, cashStep };
			if (code.Length < 2 || string.IsNullOrWhiteSpace(name))
			{ FormRefusal.Write(TempData, "currency", code.Length < 2 ? "code" : "name", L["The code and name are required"].Value, typed); return RedirectToAction(nameof(Currencies)); }
			if (decimalPlaces > 4) decimalPlaces = 4;
			// sg99: the smallest coin a till holds (cash is rounded to it where a module turns rounding on): one of the coins the
			// till is counted in, and a whole number of the currency's units. Empty: cash is taken exact.
			if (CrossBuy.BL.CashRounding.StepRefusal(cashStep, code, decimalPlaces) is (string stepKey, object[] stepArgs))
			{ FormRefusal.Write(TempData, "currency", "cashStep", L[stepKey, stepArgs].Value, typed); return RedirectToAction(nameof(Currencies)); }

			if (id > 0)
			{
				var c = await _context.Currencies.FirstOrDefaultAsync(x => x.ID == id);
				if (c == null) { TempData["AccErr"] = L["Currency not found"].Value; return RedirectToAction(nameof(Currencies)); }
				// code stays unique; block rename onto another currency's code
				if (await _context.Currencies.AnyAsync(x => x.ID != id && x.Code == code))
				{ FormRefusal.Write(TempData, "currency", "code", L["The currency code is already in use"].Value, typed); return RedirectToAction(nameof(Currencies)); }
				if ((c.Code != code || c.DecimalPlaces != decimalPlaces) && (await CurrenciesInUseAsync(_context)).Contains(c.ID))
				{
					FormRefusal.Write(TempData, "currency", c.Code != code ? "code" : "decimalPlaces", Say($"العملة {c.Code} مستخدمة في قيود أو إعدادات، فلا يتغيّر رمزها ولا عدد منازلها العشرية؛ وإلا تغيّر تقريب كل مبلغ سُجّل بها.",
						$"{c.Code} is in use in entries or settings, so its code and decimals cannot change; that would change how every amount recorded in it is rounded."), typed);
					return RedirectToAction(nameof(Currencies));
				}
				c.Code = code; c.Symbol = symbol; c.Name = name; c.NameEn = nameEn; c.DecimalPlaces = decimalPlaces; c.CashStep = cashStep;
			}
			else
			{
				if (await _context.Currencies.AnyAsync(x => x.Code == code))
				{ FormRefusal.Write(TempData, "currency", "code", L["The currency code already exists"].Value, typed); return RedirectToAction(nameof(Currencies)); }
				_context.Currencies.Add(new Currency { Code = code, Symbol = symbol, Name = name, NameEn = nameEn, DecimalPlaces = decimalPlaces, CashStep = cashStep });
			}
			await _context.SaveChangesAsync();
			TempData["AccMsg"] = id > 0 ? L["Currency updated"].Value : L["Currency added"].Value;
			return RedirectToAction(nameof(Currencies));
		}

		// ---------------- Exchange rates ----------------
		[HttpGet]
		public async Task<IActionResult> ExchangeRates()
		{
			ViewBag.Currencies = await _context.Currencies.AsNoTracking().OrderBy(c => c.Code).ToListAsync();
			var rows = await (from r in _context.ExchangeRates.AsNoTracking()
							  join c in _context.Currencies.AsNoTracking() on r.CurrencyId equals c.ID
							  orderby r.RateDate descending, c.Code
							  select new ExchangeRateRow { ID = r.ID, CurrencyId = c.ID, Code = c.Code, Name = c.Name, NameEn = c.NameEn, RateDate = r.RateDate, RateType = r.RateType, Rate = r.Rate })
							 .Take(500).ToListAsync();
			return View(rows);
		}

		[HttpPost][ValidateAntiForgeryToken][AccPerm("post")]
		public async Task<IActionResult> SaveExchangeRate(int currencyId, DateTime rateDate, string rateType, decimal rate)
		{
			var allowed = new[] { "Buy", "Sell", "Central" };
			if (currencyId <= 0 || rate <= 0 || !allowed.Contains(rateType))
			{
				// sg62: under the field that is wrong, in the reopened dialog, with what was typed
				FormRefusal.Write(TempData, "rate", currencyId <= 0 ? "currencyId" : rate <= 0 ? "rate" : "rateType", L["Invalid exchange rate data"].Value,
					new { currencyId, rateDate = rateDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), rateType, rate });
				return RedirectToAction(nameof(ExchangeRates));
			}
			var d = rateDate.Date;
			var existing = await _context.ExchangeRates.FirstOrDefaultAsync(x => x.CurrencyId == currencyId && x.RateDate == d && x.RateType == rateType);
			if (existing != null) existing.Rate = rate;
			else _context.ExchangeRates.Add(new ExchangeRate { CurrencyId = currencyId, RateDate = d, RateType = rateType, Rate = rate });
			await _context.SaveChangesAsync();
			TempData["AccMsg"] = existing != null ? L["Exchange rate updated"].Value : L["Exchange rate added"].Value;
			return RedirectToAction(nameof(ExchangeRates));
		}

		// ---------------- Functional-currency setup (stable) ----------------
		[HttpGet]
		public async Task<IActionResult> Setup()
		{
			var scope = await _company.ResolveAsync();
			if (!scope.Ok)
			{
				TempData["AccErr"] = L["You do not have permission to perform this action"].Value;
				return RedirectToAction(nameof(Currencies));
			}

			ViewBag.Currencies = await _context.Currencies.AsNoTracking().OrderBy(c => c.Code).ToListAsync();
			ViewBag.HasPostings = await HasPostingsAsync(scope.CompanyId);
			ViewBag.Company = await _context.Companies.AsNoTracking()
				.Where(c => c.CompanyID == scope.CompanyId)
				.FirstOrDefaultAsync();
			return View(await _context.Branches.AsNoTracking().Where(b => b.CompanyID == scope.CompanyId).ToListAsync());
		}

		[HttpPost][ValidateAntiForgeryToken][AccPerm("manage")]
		public async Task<IActionResult> SetCompanyCurrency(int currencyId)
		{
			var scope = await _company.ResolveAsync();
			if (!scope.Ok)
			{ TempData["AccErr"] = L["You do not have permission to perform this action"].Value; return RedirectToAction(nameof(Setup)); }

			if (await HasPostingsAsync(scope.CompanyId))
			{ TempData["AccErr"] = L["The company currency cannot be changed once postings exist — the currency is locked"].Value; return RedirectToAction(nameof(Setup)); }
			if (!await _context.Currencies.AnyAsync(c => c.ID == currencyId))
			{ TempData["AccErr"] = L["Currency not found"].Value; return RedirectToAction(nameof(Setup)); }
			var co = await _context.Companies.FirstOrDefaultAsync(c => c.CompanyID == scope.CompanyId);
			if (co != null) { co.DefaultCurrencyId = currencyId; await _context.SaveChangesAsync(); TempData["AccMsg"] = L["The company default currency has been set"].Value; }
			return RedirectToAction(nameof(Setup));
		}

		[HttpPost][ValidateAntiForgeryToken][AccPerm("manage")]
		public async Task<IActionResult> SetBranchCurrency(int branchId, int currencyId)
		{
			var scope = await _company.ResolveAsync();
			if (!scope.Ok)
			{ TempData["AccErr"] = L["You do not have permission to perform this action"].Value; return RedirectToAction(nameof(Setup)); }

			// THE COMPANY PREDICATE IS IN THE QUERY, so a branch belonging to someone else is NOT FOUND
			// rather than found and then refused — and "not found" is the same answer a bad id gets, so
			// the difference cannot be used to learn that a branch exists in another company.
			var b = await _context.Branches.FirstOrDefaultAsync(x => x.ID == branchId && x.CompanyID == scope.CompanyId);
			if (b == null) { TempData["AccErr"] = L["Branch not found"].Value; return RedirectToAction(nameof(Setup)); }
			if (b.CurrencyLockedAt != null)
			{ TempData["AccErr"] = L["This branch currency is locked after the first transaction — it cannot be changed"].Value; return RedirectToAction(nameof(Setup)); }
			if (!await _context.Currencies.AnyAsync(c => c.ID == currencyId))
			{ TempData["AccErr"] = L["Currency not found"].Value; return RedirectToAction(nameof(Setup)); }
			b.FunctionalCurrencyId = currencyId;
			await _context.SaveChangesAsync();
			TempData["AccMsg"] = L["The branch functional currency has been set"].Value;
			return RedirectToAction(nameof(Setup));
		}

		// ---------------- Period-end FX revaluation (unrealized) ----------------
		[HttpGet]
		public async Task<IActionResult> Revaluation(DateTime? asOf, string rateType = "Central")
		{
			var d = asOf ?? new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1).AddDays(-1); // default: end of last month
			var scope = await _company.ResolveAsync();
			if (!scope.Ok)
			{
				TempData["AccErr"] = L["You do not have permission to perform this action"].Value;
				return RedirectToAction(nameof(Currencies));
			}

			ViewBag.AsOf = d; ViewBag.RateType = rateType;
			ViewBag.History = await _reval.HistoryAsync(scope.CompanyId);
			return View(await _reval.PreviewAsync(scope.CompanyId, d, rateType));
		}

		[HttpPost][ValidateAntiForgeryToken][AccPerm("manage")]
		public async Task<IActionResult> PostRevaluation(DateTime asOf, string rateType)
		{
			var scope = await _company.ResolveAsync();
			if (!scope.Ok)
			{ TempData["AccErr"] = L["You do not have permission to perform this action"].Value; return RedirectToAction(nameof(Revaluation)); }

			// POSTING A REVALUATION WRITES JOURNAL ENTRIES. A constant here did not merely show the wrong
			// company's numbers — it would have posted into its books.
			var (ok, err, _) = await _reval.PostAsync(scope.CompanyId, asOf, rateType, _access?.CurrentEmployeeId()?.ToString());
			TempData[ok ? "AccMsg" : "AccErr"] = ok ? L["The revaluation and its automatic reversing entry have been posted"].Value : err;
			return RedirectToAction(nameof(Revaluation), new { asOf = asOf.ToString("yyyy-MM-dd"), rateType });
		}

		public class ExchangeRateRow
		{
			public int ID { get; set; }
			public int CurrencyId { get; set; }
			public string Code { get; set; } = "";
			public string Name { get; set; } = "";
			public string? NameEn { get; set; }
			public DateTime RateDate { get; set; }
			public string RateType { get; set; } = "";
			public decimal Rate { get; set; }
		}
	}
}
