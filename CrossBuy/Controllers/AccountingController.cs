using System.Text.Json;
using CrossBuy.BL;
using CrossBuy.Models;
using CrossBuy.Models.Context;
using CrossBuy.ViewModel.Ai;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;

namespace CrossBuy.Controllers
{
	/// Pay source (bank / cash box) option for the disbursement dropdowns.
	/// PUBLIC (not anonymous) so the runtime-compiled Razor view can bind it via dynamic
	/// (anonymous types are internal → RuntimeBinderException across the view assembly).
	public class PaySourceOption { public int GlAccountId { get; set; } public string Name { get; set; } = ""; }
	// public DTO for AccountingRoles ViewBag (avoid anonymous-type dynamic binding across the Views assembly)
	public class AccRoleAssignmentRow { public int ID { get; set; } public int EmployeeId { get; set; } public string? EmployeeName { get; set; } public string Role { get; set; } = ""; }

	/// النظام المحاسبي — Accounting system.
	/// Same Metronic shell/header as the Admin back-office (cloned layout _LayoutAccounting).
	[SessionValidation]
	public partial class AccountingController : Controller
	{
		private readonly IChartOfAccountsService _coa;
		private readonly IJournalEntryService _journals;
		private readonly IGeneralLedgerService _gl;
		private readonly ICostCenterService _costCenters;
		private readonly IFiscalPeriodService _periods;
		private readonly IAccountingPostingService _posting;
		private readonly IReceivableService _ar;
		private readonly IPayableService _ap;
		private readonly IAccountingDashboardService _dashboard;
		private readonly IBankService _banks;
		private readonly IFixedAssetService _assets;
		private readonly ITaxService _tax;
		private readonly IEtaInvoiceService _eta;
		private readonly IFinancialStatementService _statements;
		private readonly IClosingService _closing;
		private readonly CrossDbContext _context;
		private readonly IAccountingAccessService _access;
		// D1/CORRECTION-005: the validated company source for remediated actions. See RequestCompanyResolver.
		private readonly CrossBuy.BL.Platform.IRequestCompanyResolver _company;
		private readonly IAiInsightsService _insights;
		private readonly IExecutiveDashboardService _executive;
		private readonly ICurrencyService _currency;
		private readonly IPricingService _pricing;
		private readonly IStringLocalizer<CrossBuy.SharedResources> L;
		public AccountingController(IChartOfAccountsService coa, IJournalEntryService journals,
			IGeneralLedgerService gl, ICostCenterService costCenters, IFiscalPeriodService periods,
			IAccountingPostingService posting, IReceivableService ar, IPayableService ap,
			IAccountingDashboardService dashboard, IBankService banks, IFixedAssetService assets,
			ITaxService tax, IEtaInvoiceService eta, IFinancialStatementService statements, IClosingService closing, CrossDbContext context, IAccountingAccessService access, IAiInsightsService insights, IExecutiveDashboardService executive, ICurrencyService currency, IPricingService pricing, IStringLocalizer<CrossBuy.SharedResources> localizer, CrossBuy.BL.Platform.IRequestCompanyResolver company)
		{
			_coa = coa; _journals = journals; _gl = gl; _costCenters = costCenters; _periods = periods; _posting = posting; _ar = ar; _ap = ap; _dashboard = dashboard; _banks = banks; _assets = assets; _tax = tax; _eta = eta; _statements = statements; _closing = closing; _context = context; _access = access; _insights = insights; _executive = executive; _currency = currency; _pricing = pricing; L = localizer; _company = company;
		}

		// ==========================================================================================
		// THE COMPANY FOR THIS REQUEST
		//
		// WHAT WAS HERE: `private const int co = 1;`, read by 184 lines across 109
		// actions — every customer, vendor, sales and purchase invoice, receipt, payment, journal,
		// statement, ageing and trial-balance figure in the module. On a multi-company install that is
		// not "a default": a company-2 accountant either saw company 1's books or saw nothing, and the
		// WRITE paths posted company 2's documents into company 1's ledger. It is a tenant-isolation
		// defect, not a display one.
		//
		// WHY THIS SHAPE AND NOT A PER-ACTION RESOLVE. A handful of actions here were already
		// remediated under CORRECTION-005 with an inline `_company.ResolveAsync()` plus a refusal; at
		// 109 call sites that is 700 lines of repetition and 109 chances to forget the refusal. The
		// cached-field shape is the one TasksController adopted for exactly the same problem at 56 call
		// sites, for the same reason: resolution is async so a constructor cannot do it, the controller
		// is per-request, so one resolution serves every call site and they cannot disagree.
		//
		// FAIL CLOSED, TWICE. `0` is returned when nothing resolves, and no row holds company 0, so
		// every `CompanyID == companyId` predicate matches nothing — reads and the row lookups writes
		// perform. On top of that floor each action refuses explicitly, so an unresolved caller is told,
		// rather than shown an empty screen that looks like "you have no invoices".
		private int? _companyId;

		private async Task<int> CompanyIdAsync()
		{
			if (_companyId.HasValue) return _companyId.Value;
			var scope = await _company.ResolveAsync();
			_companyId = scope.Ok ? scope.CompanyId : 0;
			return _companyId.Value;
		}

		/// Page-shaped refusal — the shape this controller's own CORRECTION-005 actions already use.
		/// The resolver's reason is deliberately not rendered: it names companies, and "your company is
		/// 2, the record is company 1" tells a caller a record exists somewhere they cannot see.
		private IActionResult CompanyRefusedView()
		{
			TempData["AccErr"] = L["You do not have permission to perform this action"].Value;
			return RedirectToAction(nameof(Index));
		}

		/// JSON-shaped refusal, for the AJAX endpoints the document screens call.
		private IActionResult CompanyRefusedJson() =>
			Json(new { success = false, message = L["You do not have permission to perform this action"].Value });

		// Multi-Currency helpers shared by the create-document screens
		private async Task<List<Models.Context.Accounting.Currency>> CurrencyListAsync() => await _context.Currencies.AsNoTracking().OrderBy(c => c.Code).ToListAsync();
		// HR: the payroll screens label money in the currency of the company's country rule pack, the same source the payroll
		// run, loans and the Report Studio payslip read; never a fixed label (the payslip used to say EGP on a KWD company).
		private async Task<string> PayrollCurrencyAsync(int co) =>
			(await new CrossBuy.BL.Hr.HrRulePackService(_context).EffectiveAsync(co, HttpContext.RequestAborted))?.Rules.Currency ?? "";
		// The company is now a PARAMETER on these three helpers rather than a constant they read: a
		// helper that resolves its own company could silently disagree with the action that called it.
		private Task<int> FunctionalCurrencyIdAsync(int companyId) => _currency.GetFunctionalCurrencyIdAsync(companyId, null);
		private CrossBuy.BL.IProjectService PrjSvc => (HttpContext.RequestServices.GetService(typeof(CrossBuy.BL.IProjectService)) as CrossBuy.BL.IProjectService)!;

		// رؤى ذكية — AI insights (anomaly + cash-flow + inventory), all from the local
		// ML service (no LLM / no API key). Server-rendered; the AI only surfaces findings.
		//
		// SECURITY REMEDIATION — this action used to pass `co` (the literal 1) to all three
		// insight calls. Because it is [SessionValidation] and nothing more, ANY authenticated user of ANY
		// company reached it, and six of the tables the service reads carry no Stage-1 global company
		// filter (Account, Vendor, Receipt, Payment, StockBalance, StockMovement) — so for those the
		// constant was the ONLY company control, and company 1's rows were read into this request.
		//
		// Measured, so the severity is not overstated: the OUTBOUND payload did not in fact contain that
		// data, because each payload is assembled by joining against globally-filtered entities (Items,
		// Customers) which return nothing for a mismatched scope. So this was a cross-company READ and a
		// functional break — every non-company-1 user got empty insights — rather than a proven
		// exfiltration. It was one refactor away from becoming one, which is why it is fixed here.
		//
		// The company now comes from IRequestCompanyResolver, the same trusted source the other remediated
		// actions in this controller use, and an unresolved company refuses BEFORE any data is gathered or
		// sent (see AiInsightsService.RequireCompany for the second line of defence).
		[SessionValidation]
		[HttpGet]
		public async Task<IActionResult> AiInsights()
		{
			// Resolved, never assumed. The resolver takes no request-supplied company here at all: this
			// action has no company parameter, so there is nothing a caller could offer to be validated.
			var scope = await _company.ResolveAsync();
			if (!scope.Ok)
			{
				// The established refusal pattern for a view-returning action in this controller — the same
				// TempData + redirect the other CORRECTION-005 remediated actions use. The resolver's own
				// reason is deliberately NOT rendered: it names companies, and "your company is 2, the
				// record is company 1" tells a caller that a record exists somewhere they cannot see.
				TempData["AccErr"] = L["You do not have permission to perform this action"].Value;
				return RedirectToAction(nameof(Index));
			}

			var vm = new AiInsightsVm { CompanyId = scope.CompanyId };

			// EACH CAPABILITY IS EVALUATED INDEPENDENTLY. Previously one try/catch wrapped all three and
			// one `ServiceDown` flag described them together, so a single failing call blanked the two
			// that had worked. They are separate models over separate data; they fail separately too.
			var anomaly = await ReadInsightAsync<AnomalyResult>(
				() => _insights.ScanJournalAnomaliesAsync(scope.CompanyId), scope.CompanyId,
				r => r.Scanned);
			vm.Anomaly = anomaly.Result;
			vm.AnomalyPanel = anomaly.Panel;

			var cashflow = await ReadInsightAsync<CashflowResult>(
				() => _insights.ForecastCashflowAsync(scope.CompanyId, CashflowHorizonDays), scope.CompanyId,
				// A projection with no periods is a projection of nothing: the horizon produced no weeks
				// to report, which is an input problem rather than a clean forecast.
				r => r.Periods.Count);
			vm.Cashflow = cashflow.Result;
			vm.CashflowPanel = cashflow.Panel;

			var inventory = await ReadInsightAsync<InventoryResult>(
				() => _insights.AnalyzeInventoryAsync(scope.CompanyId, InventorySlowDays), scope.CompanyId,
				r => r.ItemsAnalyzed);
			vm.Inventory = inventory.Result;
			vm.InventoryPanel = inventory.Panel;

			// THE COMPANY BY NAME, for the provenance strip. All four insight screens printed the
			// integer primary key as "Company 1", which is an internal handle: it tells a reader
			// nothing and looks identical on every installation. ViewBag.CompanyName is the
			// convention the Workspace layout already uses, and the partial falls back to the id.
			ViewBag.CompanyName = await CrossBuy.BL.CompanyDisplay.NameAsync(_context, vm.CompanyId);
			return View(vm);
		}

		private const int CashflowHorizonDays = 90;
		private const int InventorySlowDays = 90;

		/// <summary>Runs one local-ML insight and maps it onto a state the page can render honestly.</summary>
		/// <remarks>
		/// The CLASSIFICATION lives in AiInsightMapper, which is pure and directly tested. This method
		/// owns only the parts that cannot be pure: making the call and turning transport faults into the
		/// same vocabulary.
		///
		/// NOTHING FROM THE SERVICE REACHES THE USER AS TEXT. Every Detail is a constant chosen here; the
		/// upstream payload and any exception stay out of the view. The previous version assigned the raw
		/// response JSON and `ex.Message` straight into the model, putting service internals — and
		/// potentially the business rows the payload was built from — on a user's screen.
		/// </remarks>
		private async Task<(T? Result, AiInsightPanel Panel)> ReadInsightAsync<T>(
			Func<Task<AiProxyResult>> call, int companyId, Func<T, int> recordsConsidered) where T : class
		{
			var nowUtc = DateTime.UtcNow;
			var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

			try
			{
				var response = await call();
				if (response.Status != 200)
					return (null, AiInsightMapper.Map(response.Status, null, companyId, nowUtc));

				var parsed = JsonSerializer.Deserialize<T>(response.Json, opts);
				if (parsed == null)
					return (null, AiInsightMapper.Failed("ai-insight:unreadable-response", companyId, nowUtc));

				return (parsed, AiInsightMapper.Map(200, recordsConsidered(parsed), companyId, nowUtc));
			}
			catch (JsonException)
			{
				return (null, AiInsightMapper.Failed("ai-insight:unreadable-response", companyId, nowUtc));
			}
			catch (HttpRequestException)
			{
				// The local ML service is not running. Recoverable by an operator, and honestly "we could
				// not ask" rather than "the answer is no".
				return (null, AiInsightMapper.Unavailable("ai-insight:service-unavailable", companyId, nowUtc));
			}
			catch (TaskCanceledException)
			{
				// The HttpClient timeout surfaces as a cancellation, not an HttpRequestException. A slow
				// service is an unavailable one from the reader's side.
				return (null, AiInsightMapper.Unavailable("ai-insight:service-timeout", companyId, nowUtc));
			}
		}

		// ===== segregation of duties helpers (1c) =====
		// The materiality rule lives in AccountingApproval so the page assistant asks the SAME one.
		private Task<decimal> ApprovalThresholdAsync(int companyId) => AccountingApproval.ThresholdAsync(_context, companyId);
		private Task<bool> IsChiefAsync() => AccountingApproval.IsChiefAsync(_access);

		private async Task<List<AccountNode>> CashAccountsAsync(int companyId) =>
			(await _coa.GetFlatAsync(companyId, postableOnly: true)).Where(a => a.Code.StartsWith("1101")).ToList();


		[SessionValidation]
		[HttpGet]
		public async Task<IActionResult> Index()
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			return View(await _dashboard.BuildAsync(co));
		}

		// Cross-module executive command center (KPIs + ratios + trends from every module)
		[SessionValidation]
		[HttpGet]
		public async Task<IActionResult> Executive()
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			return View(await _executive.BuildAsync(co));
		}

		// شجرة الحسابات — Chart of Accounts tree
		[SessionValidation]
		[HttpGet]
		public async Task<IActionResult> ChartOfAccounts()
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			ViewBag.AccountTypes = await _coa.GetAccountTypesAsync();
			ViewBag.AllAccounts = await _coa.GetFlatAsync(co);
			ViewBag.CanManage = await _access.CanAsync("manage");   // sg100: CreateAccount / EditAccount are AccPerm("manage")
			var tree = await _coa.GetTreeAsync(co);
			return View(tree);
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
			[CrossBuy.Models.AccPerm("manage")]
		public async Task<IActionResult> CreateAccount(string code, string name, string? nameEn, int accountTypeId, int? parentId, bool isPostable, bool requireCostCenter, string? cashFlowCategory)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (ok, err, _) = await _coa.CreateAsync(co, code, name, nameEn ?? "", accountTypeId, parentId, isPostable, requireCostCenter, cashFlowCategory, null);
			TempData[ok ? "AccMsg" : "AccErr"] = ok ? L["Account added"].Value : err;
			return RedirectToAction(nameof(ChartOfAccounts));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
			[CrossBuy.Models.AccPerm("manage")]
		public async Task<IActionResult> EditAccount(int id, string code, string name, string? nameEn, bool isPostable, bool isActive, bool requireCostCenter, string? cashFlowCategory)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (ok, err) = await _coa.UpdateAsync(co, id, code, name, nameEn ?? "", isPostable, isActive, requireCostCenter, cashFlowCategory, null);
			TempData[ok ? "AccMsg" : "AccErr"] = ok ? L["Account updated"].Value : err;
			return RedirectToAction(nameof(ChartOfAccounts));
		}

		// تفاصيل قيد — Journal entry detail (header + lines)
		[SessionValidation][HttpGet]
		public async Task<IActionResult> JournalEntry(int id)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var e = await _context.JournalEntries.AsNoTracking().Include(x => x.Lines).FirstOrDefaultAsync(x => x.ID == id && x.CompanyID == co);
			if (e == null) return RedirectToAction(nameof(Journals));
			var accIds = e.Lines.Select(l => l.AccountId).Distinct().ToList();
			ViewBag.Accounts = await _context.Accounts.AsNoTracking().Where(a => accIds.Contains(a.ID)).ToDictionaryAsync(a => a.ID, a => new[] { a.Code, a.Name, a.NameEn });
			var ccIds = e.Lines.Where(l => l.CostCenterId.HasValue).Select(l => l.CostCenterId!.Value).Distinct().ToList();
			ViewBag.CostCenters = await _context.CostCenters.AsNoTracking().Where(c => ccIds.Contains(c.ID)).ToDictionaryAsync(c => c.ID, c => c.Name);
			// item 21: the entry's change log, its lines' included
			ViewBag.ChangeLog = await AccountingChangeLog.ForRecordAsync(_context, co, nameof(CrossBuy.Models.Context.Accounting.JournalEntry), id, e.Lines.Select(l => l.ID));
			return View(e);
		}

		// تفاصيل فاتورة بيع
		[SessionValidation][HttpGet]
		public async Task<IActionResult> SalesInvoiceDetail(int id)
		{
			// CORRECTION-005 — the company is RESOLVED, never the compile-time constant. The screen above
			// this action is company-scoped, so a constant here meant a company-2 accountant either saw
			// company 1 or saw nothing, depending only on which ids happened to exist.
			var scope = await _company.ResolveAsync();
			if (!scope.Ok)
			{
				TempData["AccErr"] = L["You do not have permission to perform this action"].Value;
				return RedirectToAction(nameof(Index));
			}

			// The company predicate is IN THE QUERY, so a foreign invoice is not found rather than found
			// and then refused. Missing and inaccessible therefore return the SAME redirect, and a caller
			// cannot use the difference to learn that an invoice exists in another company.
			var inv = await _context.SalesInvoices.AsNoTracking().Include(i => i.Lines).FirstOrDefaultAsync(i => i.ID == id && i.CompanyID == scope.CompanyId);
			if (inv == null) return RedirectToAction(nameof(SalesInvoices));
			ViewBag.Customer = await _context.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.ID == inv.CustomerId);
			return View(inv);
		}

		// HM-8: official A4 invoice — back-office (accountant) path. Gate = SessionValidation; guard = company (co).
		[SessionValidation][HttpGet]
		public async Task<IActionResult> PrintInvoice(int id)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var inv = await _context.SalesInvoices.AsNoTracking().Include(i => i.Lines)
				.FirstOrDefaultAsync(i => i.ID == id && i.CompanyID == co);
			if (inv == null) return RedirectToAction(nameof(SalesInvoices));
			bool isAr = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			var pd = await CrossBuy.BL.OfficialInvoiceHelper.LoadPrintDataAsync(_context, inv, isAr);
			ViewBag.Company = pd.Company; ViewBag.Customer = pd.Customer; ViewBag.Dp = pd.Dp;
			ViewBag.CurrencyCode = pd.CurrencyCode; ViewBag.Uoms = pd.Uoms;
			return View("SalesInvoicePrint", inv);
		}

		// HM-8: stamp a walk-in beneficiary onto the invoice's DISPLAY fields (set-once, tax-zero only). Financials untouched.
		//
		// STAGE 1 BATCH D1 WAVE 1 — CRITICAL. What this action could do before remediation: ANY signed-in
		// employee could rewrite the legal beneficiary NAME and TAX NUMBER on any posted sales invoice in
		// company 1. `SessionValidation` proves a session exists and `ValidateAntiForgeryToken` proves the form
		// came from our page — neither is authorization, and the company came from the compile-time constant
		// `co`, not from the caller. The result is alteration of a printed statutory tax document.
		//
		// Two things were added, and deliberately only two:
		//
		//   1. AccPerm("post") — the SAME right that already governs journals and sales/purchase invoices in
		//      AccountingAccessService. Stamping the beneficiary of an issued invoice is an invoice mutation, so
		//      it takes the invoice-mutation right rather than a new vocabulary invented for one action.
		//   2. The company from the resolved BusinessContext (CORRECTION-005), replacing co.
		//
		// The statutory POLICY was already correct and is untouched: OfficialInvoiceHelper.StampCustomer refuses
		// a second stamp (SET-ONCE — a printed document's beneficiary cannot change once issued) and refuses any
		// invoice carrying tax (TAX-ZERO ONLY — a taxed invoice's beneficiary must be the ledger account holder).
		// It also already records the ACTOR and the timestamp. So no correction workflow was invented here; the
		// missing controls were authorization and company, and those are what changed.
		//
		// NOT SUPPORTED BY THE MODEL, reported rather than invented: SalesInvoice has no "reason" column for a
		// beneficiary change, so the brief's "record the reason" cannot be satisfied without a schema change.
		// Declared in the Wave 1 report as a gap, not silently skipped.
		[SessionValidation][HttpPost][ValidateAntiForgeryToken][CrossBuy.Models.AccPerm("post")]
		public async Task<IActionResult> StampInvoiceCustomer(int id, string name, string? taxNo)
		{
			// The company is resolved, never assumed. An unresolved identity writes nothing.
			var scope = await _company.ResolveAsync();
			if (!scope.Ok)
			{
				TempData["AccErr"] = L["You do not have permission to perform this action"].Value;
				return RedirectToAction(nameof(SalesInvoices));
			}

			// Company comes from the RESOLVED scope, and the invoice row is the ownership authority. An invoice
			// in another company answers exactly like one that does not exist — the id cannot be probed.
			var inv = await _context.SalesInvoices.FirstOrDefaultAsync(i => i.ID == id && i.CompanyID == scope.CompanyId);
			if (inv == null) { TempData["AccErr"] = L["Sales invoice not found"].Value; return RedirectToAction(nameof(SalesInvoices)); }
			// The actor recorded is the RESOLVED employee, not the session-parsed one.
			var (ok, err) = CrossBuy.BL.OfficialInvoiceHelper.StampCustomer(inv, name, taxNo, scope.EmployeeId?.ToString());
			if (!ok) { TempData["AccErr"] = L[err ?? ""].Value; return RedirectToAction(nameof(PrintInvoice), new { id }); }   // sg58 B4: in the reader's language
			await _context.SaveChangesAsync();
			TempData["AccMsg"] = L["The invoice beneficiary was stamped"].Value;
			return RedirectToAction(nameof(PrintInvoice), new { id });
		}

		// تفاصيل فاتورة شراء
		[SessionValidation][HttpGet]
		public async Task<IActionResult> PurchaseInvoiceDetail(int id)
		{
			// Same remediation and same reasoning as SalesInvoiceDetail above.
			var scope = await _company.ResolveAsync();
			if (!scope.Ok)
			{
				TempData["AccErr"] = L["You do not have permission to perform this action"].Value;
				return RedirectToAction(nameof(Index));
			}

			var inv = await _context.PurchaseInvoices.AsNoTracking().Include(i => i.Lines).FirstOrDefaultAsync(i => i.ID == id && i.CompanyID == scope.CompanyId);
			if (inv == null) return RedirectToAction(nameof(PurchaseInvoices));
			ViewBag.Vendor = await _context.Vendors.AsNoTracking().FirstOrDefaultAsync(v => v.ID == inv.VendorId);
			// The item names for the lines, in ONE query. A line's description is often blank, and the
			// screen has to say what was bought; both halves are carried so the view picks by culture.
			ViewBag.LineItemNames = await LineItemNamesAsync(inv.Lines);
			return View(inv);
		}


		// Item names for a document's lines, keyed by item id, both language halves kept separate.
		// One query for the whole document - a per-row lookup in the view would be N queries on a
		// screen that renders every line.
		private async Task<Dictionary<int, string[]>> LineItemNamesAsync(IEnumerable<CrossBuy.Models.Context.Accounting.PurchaseInvoiceLine>? lines)
		{
			var ids = (lines ?? Enumerable.Empty<CrossBuy.Models.Context.Accounting.PurchaseInvoiceLine>())
				.Where(l => l.ItemId != null).Select(l => l.ItemId!.Value).Distinct().ToList();
			if (ids.Count == 0) return new Dictionary<int, string[]>();
			return await _context.Items.AsNoTracking().Where(i => ids.Contains(i.ID))
				.ToDictionaryAsync(i => i.ID, i => new[] { i.Name ?? "", i.NameEn ?? "" });
		}

		// كشف حساب عميل
		[SessionValidation][HttpGet]
		public async Task<IActionResult> CustomerStatement(int id, DateTime? from = null, DateTime? to = null, int page = 1, int pageSize = 50)
		{
			// RESOLVED, not the compile-time constant: this screen is company-scoped, and the constant is
			// what made a company-2 accountant either see company 1 or see nothing.
			var scope = await _company.ResolveAsync();
			if (!scope.Ok) { TempData["AccErr"] = L["You do not have permission to perform this action"].Value; return RedirectToAction(nameof(Index)); }

			// Reached from the menu with no party: ask for one instead of bouncing to another list.
			if (id <= 0)
			{
				bool ar = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
				ViewBag.PartyPicker = (await _context.Customers.AsNoTracking()
					.Where(x => x.CompanyID == scope.CompanyId && x.IsActive)
					.OrderBy(x => x.Name).Select(x => new { x.ID, x.Name, x.NameEn }).ToListAsync())
					.Select(x => new PartyPickItem(x.ID, ar ? x.Name : DisplayName.Or(x.NameEn, x.Name))).ToList();
				return View("PartyStatementPicker");
			}

			var c = await _context.Customers.AsNoTracking().FirstOrDefaultAsync(x => x.ID == id && x.CompanyID == scope.CompanyId);
			if (c == null) return RedirectToAction(nameof(Customers));

			bool isAr = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			ViewBag.Customer = c;
			return View(await BuildPartyStatementAsync(scope.CompanyId, id, isCustomer: true,
				partyName: isAr ? c.Name : DisplayName.Or(c.NameEn, c.Name), from: from, to: to,
				page: page, pageSize: pageSize));
		}

		// ================================================================================================
		// MOVEMENT SUMMARY — one screen that holds a whole movement.
		//
		// Until now a movement was spread over four detail screens and two that did not exist at all: a
		// receipt and a payment have only a LIST, and neither the returns nor the invoices showed the
		// journal entries they produced. So "what actually happened here" meant opening three screens and
		// holding the answer in your head.
		//
		// This is one screen for every kind: the document, the settlements against it, every journal entry
		// it produced one under the other, and the timeline.
		//
		// THE KIND IS THE JOURNAL'S OWN SourceType, not a new vocabulary. Those values are what the posting
		// services already write (SalesInvoice, Receipt, PurchaseInvoice, SalesReturn, PurchaseReturn,
		// Payment), so the entries are found by the link that already exists rather than by a second one
		// invented here. Anything outside that list is refused rather than guessed at.
		// ================================================================================================

		/// One labelled fact on the header strip. A LIST rather than fifteen nullable properties because the
		/// facts a movement actually has differ by kind — a receipt has a method and a cash account, a return
		/// has a warehouse and an original invoice — and a list shows exactly the ones that exist.
		public sealed class MovementFact
		{
			public string Label { get; init; } = "";
			public string Value { get; init; } = "";
			public string? Url { get; init; }
			public bool Mono { get; init; }          // render as a code badge (document numbers, codes)
		}

		public sealed class MovementLine
		{
			public int No { get; init; }
			public string Description { get; init; } = "";
			public string? ItemCode { get; init; }
			public string? Unit { get; init; }
			public string? Warehouse { get; init; }
			public string? CostCenter { get; init; }
			public decimal Qty { get; init; }
			public decimal UnitPrice { get; init; }
			public decimal Discount { get; init; }
			public decimal TaxRate { get; init; }
			public decimal Total { get; init; }
		}

		public sealed class MovementJournalLine
		{
			public string AccountCode { get; init; } = "";
			public string AccountName { get; init; } = "";
			public string? CostCenter { get; init; }
			public string? Project { get; init; }
			public decimal Debit { get; init; }
			public decimal Credit { get; init; }
			public string? Note { get; init; }
		}

		public sealed class MovementJournal
		{
			public int Id { get; init; }
			public string? EntryNo { get; init; }
			public DateTime Date { get; init; }
			public string Status { get; init; } = "";
			public string JournalType { get; init; } = "";
			public string? Description { get; init; }
			public string? CreatedByName { get; init; }
			public string? CreatedByPhoto { get; init; }
			public DateTime? CreatedAt { get; init; }
			public string? PostedByName { get; init; }
			public DateTime? PostedAt { get; init; }
			public int? ReversedByEntryId { get; init; }
			public string? ReversedByNo { get; init; }
			public string? Url { get; init; }
			public List<MovementJournalLine> Lines { get; init; } = new();
			public decimal Total => Lines.Sum(l => l.Debit);
			public decimal TotalCredit => Lines.Sum(l => l.Credit);
			public bool Balanced => Total == TotalCredit;
		}

		/// A settlement seen from either side: on an invoice it is the receipt that paid it, on a receipt
		/// it is the invoice it went against.
		public sealed class MovementSettlement
		{
			public string Kind { get; init; } = "";
			public int Id { get; init; }
			public string DocNo { get; init; } = "";
			public DateTime Date { get; init; }
			public decimal Amount { get; init; }
			public string? Url { get; init; }
			public string? Label { get; init; }      // used by the related-documents list
		}

		public sealed class MovementSummaryModel
		{
			public string Kind { get; init; } = "";
			public string KindLabel { get; init; } = "";
			public int Id { get; init; }
			public string DocNo { get; init; } = "";
			public DateTime Date { get; init; }
			public string Status { get; init; } = "";
			public string PartyName { get; init; } = "";
			public int? PartyId { get; init; }
			public bool PartyIsCustomer { get; init; }
			public string? Notes { get; init; }
			public decimal SubTotal { get; init; }
			public decimal TaxTotal { get; init; }
			public decimal GrandTotal { get; init; }
			public decimal DiscountTotal { get; init; }
			public string? CurrencyCode { get; init; }
			public decimal? ExchangeRate { get; init; }
			public decimal? GrandTotalBase { get; init; }
			public bool IsMoneyDoc { get; init; }            // receipt/payment: no lines, no tax, no discount
			public List<MovementFact> Facts { get; init; } = new();
			public List<MovementLine> Lines { get; init; } = new();
			public List<MovementSettlement> Settlements { get; init; } = new();
			public List<MovementSettlement> Related { get; init; } = new();
			public List<MovementJournal> Journals { get; init; } = new();
			public string? TimelineCode { get; init; }      // an EntityRegistry code, when the family has one
			public decimal SettledAmount => Settlements.Sum(s => s.Amount);
			public decimal Outstanding => GrandTotal - SettledAmount;
		}

		/// The kinds this screen understands, mapped to the registry code whose timeline it can show.
		/// A kind with no registry family still gets every other section — the timeline is simply absent,
		/// which is the honest state rather than an empty widget.
		private static readonly Dictionary<string, string?> MovementKinds = new(StringComparer.Ordinal)
		{
			["SalesInvoice"] = CrossBuy.BL.Platform.EntityRegistry.SalesInvoice,
			["PurchaseInvoice"] = CrossBuy.BL.Platform.EntityRegistry.PurchaseInvoice,
			["SalesReturn"] = CrossBuy.BL.Platform.EntityRegistry.SalesReturn,
			["PurchaseReturn"] = CrossBuy.BL.Platform.EntityRegistry.PurchaseReturn,
			["Receipt"] = CrossBuy.BL.Platform.EntityRegistry.Receipt,
			["Payment"] = CrossBuy.BL.Platform.EntityRegistry.Payment,
		};

		// ملخص الحركة — the whole movement on one screen.
		[SessionValidation][HttpGet]
		public async Task<IActionResult> MovementSummary(string kind, int id)
		{
			var scope = await _company.ResolveAsync();
			if (!scope.Ok) { TempData["AccErr"] = L["You do not have permission to perform this action"].Value; return RedirectToAction(nameof(Index)); }
			if (string.IsNullOrWhiteSpace(kind) || !MovementKinds.ContainsKey(kind) || id <= 0) return NotFound();

			int co = scope.CompanyId;
			bool isAr = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			MovementSummaryModel? m = null;
			var settlements = new List<MovementSettlement>();
			var facts = new List<MovementFact>();
			var related = new List<MovementSettlement>();

			// ---- the lookups every kind may need, read once ------------------------------------------
			var curs = await _context.Currencies.AsNoTracking().ToDictionaryAsync(c => c.ID, c => c.Code);
			string? CurCode(int? cid) => cid != null && curs.TryGetValue(cid.Value, out var c) ? c : null;
			var whs = await _context.Warehouses.AsNoTracking().Where(w => w.CompanyID == co)
				.ToDictionaryAsync(w => w.ID, w => isAr ? w.Name : DisplayName.Or(w.NameEn, w.Name));
			var prjs = await _context.Projects.AsNoTracking().Where(p => p.CompanyID == co)
				.ToDictionaryAsync(p => p.ID, p => isAr ? p.Name : DisplayName.Or(p.NameEn, p.Name));
			var ccs = await _context.CostCenters.AsNoTracking().Where(c => c.CompanyID == co)
				.ToDictionaryAsync(c => c.ID, c => isAr ? c.Name : DisplayName.Or(c.NameEn, c.Name));
			var uoms = await _context.UnitsOfMeasure.AsNoTracking().Where(u => u.CompanyID == co)
				.ToDictionaryAsync(u => u.ID, u => isAr ? u.Name : DisplayName.Or(u.NameEn, u.Name));

			// THE ITEM'S OWN NAME, because the LINE has no English one on three of the six kinds.
			// SalesInvoiceLine and PurchaseInvoiceLine carry ItemDescriptionEn; SalesReturnLine,
			// PurchaseReturnLine and the money documents do not — so on an English screen a return line
			// printed the Arabic description it was stored with. The item master is where the English
			// name actually lives (PurchaseReturnDetail already resolves it this way), and it is the
			// FALLBACK, not the override: a line description the user typed still wins over the catalogue.
			var items = isAr ? new Dictionary<int, string>()
				: await _context.Items.AsNoTracking().Where(i => i.CompanyID == co && i.NameEn != null && i.NameEn != "")
					.ToDictionaryAsync(i => i.ID, i => i.NameEn!);

			string? Look(Dictionary<int, string> d, int? k) => k != null && d.TryGetValue(k.Value, out var v) ? v : null;
			// Arabic UI: the stored description, always. Otherwise: the line's own English text if it has
			// one, else the item's English name, else the stored description — never a blank.
			string LineText(string? en, string stored, int? itemId) =>
				isAr ? stored
				     : !string.IsNullOrWhiteSpace(en) ? en!
				     : (itemId != null && items.TryGetValue(itemId.Value, out var n) ? n : stored);
			void Fact(string label, string? value, string? url = null, bool mono = false)
			{ if (!string.IsNullOrWhiteSpace(value)) facts.Add(new MovementFact { Label = label, Value = value!, Url = url, Mono = mono }); }

			// The party's own identity fields, added by every branch that has a party.
			void PartyFacts(string? phone, string? taxNo, string? email, int? termDays)
			{
				Fact(L["Phone"].Value, phone);
				Fact(L["Tax registration number"].Value, taxNo, null, true);
				Fact(L["Email"].Value, email);
				if (termDays is > 0) Fact(L["Payment terms"].Value, string.Format(isAr ? "{0} يوم" : "{0} days", termDays));
			}

			// The money facts shared by every kind: currency, rate and the base-currency figure when the
			// document is not in the base currency. A rate of 1 says nothing, so it is not shown.
			void MoneyFacts(int? currencyId, decimal? rate, decimal? baseTotal)
			{
				Fact(L["Currency"].Value, CurCode(currencyId), null, true);
				if (rate is > 0 && rate != 1m)
				{
					Fact(L["Exchange rate"].Value, rate.Value.ToString("0.####"));
					if (baseTotal is > 0) Fact(L["Amount in base currency"].Value, baseTotal.Value.ToString("N2"));
				}
			}

			if (kind == "SalesInvoice")
			{
				var d = await _context.SalesInvoices.AsNoTracking().Include(x => x.Lines)
					.FirstOrDefaultAsync(x => x.ID == id && x.CompanyID == co);
				if (d == null) return NotFound();
				var cu = await _context.Customers.AsNoTracking().FirstOrDefaultAsync(x => x.ID == d.CustomerId);
				// The receipts that settled it, through the allocation table rather than by guessing at dates.
				settlements = await (from a in _context.ReceiptAllocations.AsNoTracking()
									 join r in _context.Receipts.AsNoTracking() on a.ReceiptId equals r.ID
									 where a.CompanyID == co && a.SalesInvoiceId == id
									 select new MovementSettlement
									 {
										 Kind = "Receipt", Id = r.ID, DocNo = r.ReceiptNo ?? ("#" + r.ID),
										 Date = r.ReceiptDate, Amount = a.ForeignAmount,
									 }).ToListAsync();
				// What came back against it — a return is part of the same movement, not a separate story.
				related = await _context.SalesReturns.AsNoTracking()
					.Where(r => r.CompanyID == co && r.OriginalInvoiceId == id)
					.Select(r => new MovementSettlement
					{
						Kind = "SalesReturn", Id = r.ID, DocNo = r.ReturnNo ?? ("#" + r.ID),
						Date = r.ReturnDate, Amount = r.GrandTotal, Label = L["Sales return"].Value,
					}).ToListAsync();

				MoneyFacts(d.CurrencyId, d.ExchangeRate, d.GrandTotalBase);
				Fact(L["Project"].Value, Look(prjs, d.ProjectId));
				Fact(L["ETA status"].Value, d.EtaStatus);
				Fact(L["ETA UUID"].Value, d.EtaUuid, null, true);
				if (!string.IsNullOrWhiteSpace(d.CustomerNameOverride))
					Fact(L["Invoice beneficiary"].Value, d.CustomerNameOverride);
				PartyFacts(cu?.Phone, cu?.TaxRegNo, cu?.Email, cu?.PaymentTermsDays);
				if (d.CreatedAt != null) Fact(L["Created at"].Value, d.CreatedAt.Value.ToString("yyyy-MM-dd HH:mm"));

				m = new MovementSummaryModel
				{
					Kind = kind, KindLabel = L["Sales invoice"].Value, Id = d.ID,
					DocNo = d.InvoiceNo ?? ("#" + d.ID), Date = d.InvoiceDate, Status = d.Status,
					PartyName = cu == null ? "" : (isAr ? cu.Name : DisplayName.Or(cu.NameEn, cu.Name)),
					PartyId = d.CustomerId, PartyIsCustomer = true, Notes = d.Notes,
					SubTotal = d.SubTotal, TaxTotal = d.TaxTotal, GrandTotal = d.GrandTotal,
					DiscountTotal = d.Lines.Sum(l => l.DiscountAmount),
					CurrencyCode = CurCode(d.CurrencyId), ExchangeRate = d.ExchangeRate, GrandTotalBase = d.GrandTotalBase,
					Lines = d.Lines.OrderBy(l => l.LineNo).Select(l => new MovementLine
					{
						No = l.LineNo,
						Description = LineText(l.ItemDescriptionEn, l.ItemDescription, l.ItemId),
						ItemCode = l.ItemCode, Unit = Look(uoms, l.UoMId), Warehouse = Look(whs, l.WarehouseId),
						Qty = l.Qty, UnitPrice = l.UnitPrice, Discount = l.DiscountAmount, TaxRate = l.TaxRate, Total = l.LineTotal,
					}).ToList(),
					TimelineCode = MovementKinds[kind],
					Facts = facts,
				};
			}
			else if (kind == "PurchaseInvoice")
			{
				var d = await _context.PurchaseInvoices.AsNoTracking().Include(x => x.Lines)
					.FirstOrDefaultAsync(x => x.ID == id && x.CompanyID == co);
				if (d == null) return NotFound();
				var ve = await _context.Vendors.AsNoTracking().FirstOrDefaultAsync(x => x.ID == d.VendorId);
				settlements = await (from a in _context.PaymentAllocations.AsNoTracking()
									 join p in _context.Payments.AsNoTracking() on a.PaymentId equals p.ID
									 where a.CompanyID == co && a.PurchaseInvoiceId == id
									 select new MovementSettlement
									 {
										 Kind = "Payment", Id = p.ID, DocNo = p.PaymentNo ?? ("#" + p.ID),
										 Date = p.PaymentDate, Amount = a.ForeignAmount,
									 }).ToListAsync();
				related = await _context.PurchaseReturns.AsNoTracking()
					.Where(r => r.CompanyID == co && r.OriginalInvoiceId == id)
					.Select(r => new MovementSettlement
					{
						Kind = "PurchaseReturn", Id = r.ID, DocNo = r.ReturnNo ?? ("#" + r.ID),
						Date = r.ReturnDate, Amount = r.GrandTotal, Label = L["Purchase return"].Value,
					}).ToListAsync();

				MoneyFacts(d.CurrencyId, d.ExchangeRate, d.GrandTotalBase);
				Fact(L["Project"].Value, Look(prjs, d.ProjectId));
				PartyFacts(ve?.Phone, ve?.TaxRegNo, ve?.Email, ve?.PaymentTermsDays);
				if (d.CreatedAt != null) Fact(L["Created at"].Value, d.CreatedAt.Value.ToString("yyyy-MM-dd HH:mm"));

				m = new MovementSummaryModel
				{
					Kind = kind, KindLabel = L["Purchase Invoice"].Value, Id = d.ID,
					DocNo = d.InvoiceNo ?? ("#" + d.ID), Date = d.InvoiceDate, Status = d.Status,
					PartyName = ve == null ? "" : (isAr ? ve.Name : DisplayName.Or(ve.NameEn, ve.Name)),
					PartyId = d.VendorId, PartyIsCustomer = false, Notes = d.Notes,
					SubTotal = d.SubTotal, TaxTotal = d.TaxTotal, GrandTotal = d.GrandTotal,
					DiscountTotal = d.Lines.Sum(l => l.DiscountAmount),
					CurrencyCode = CurCode(d.CurrencyId), ExchangeRate = d.ExchangeRate, GrandTotalBase = d.GrandTotalBase,
					Lines = d.Lines.OrderBy(l => l.LineNo).Select(l => new MovementLine
					{
						No = l.LineNo,
						Description = LineText(l.ItemDescriptionEn, l.ItemDescription, l.ItemId),
						Warehouse = Look(whs, l.WarehouseId), CostCenter = Look(ccs, l.CostCenterId),
						Qty = l.Qty, UnitPrice = l.UnitPrice, Discount = l.DiscountAmount, TaxRate = l.TaxRate, Total = l.LineTotal,
					}).ToList(),
					TimelineCode = MovementKinds[kind],
					Facts = facts,
				};
			}
			else if (kind == "SalesReturn")
			{
				var d = await _context.SalesReturns.AsNoTracking().Include(x => x.Lines)
					.FirstOrDefaultAsync(x => x.ID == id && x.CompanyID == co);
				if (d == null) return NotFound();
				var cu = await _context.Customers.AsNoTracking().FirstOrDefaultAsync(x => x.ID == d.CustomerId);
				// The invoice it came back against — the first thing anyone opening a return asks for.
				if (d.OriginalInvoiceId != null)
				{
					var oi = await _context.SalesInvoices.AsNoTracking()
						.Where(i => i.ID == d.OriginalInvoiceId && i.CompanyID == co)
						.Select(i => new { i.ID, i.InvoiceNo, i.InvoiceDate, i.GrandTotal }).FirstOrDefaultAsync();
					if (oi != null) related.Add(new MovementSettlement
					{
						Kind = "SalesInvoice", Id = oi.ID, DocNo = oi.InvoiceNo ?? ("#" + oi.ID),
						Date = oi.InvoiceDate, Amount = oi.GrandTotal, Label = L["Original invoice"].Value,
					});
				}

				MoneyFacts(d.CurrencyId, d.ExchangeRate, d.GrandTotalBase);
				Fact(L["Warehouse"].Value, Look(whs, d.WarehouseId));
				PartyFacts(cu?.Phone, cu?.TaxRegNo, cu?.Email, cu?.PaymentTermsDays);
				if (d.CreatedAt != null) Fact(L["Created at"].Value, d.CreatedAt.Value.ToString("yyyy-MM-dd HH:mm"));

				m = new MovementSummaryModel
				{
					Kind = kind, KindLabel = L["Sales return"].Value, Id = d.ID,
					DocNo = d.ReturnNo ?? ("#" + d.ID), Date = d.ReturnDate, Status = d.Status,
					PartyName = cu == null ? "" : (isAr ? cu.Name : DisplayName.Or(cu.NameEn, cu.Name)),
					PartyId = d.CustomerId, PartyIsCustomer = true, Notes = d.Notes,
					SubTotal = d.SubTotal, TaxTotal = d.TaxTotal, GrandTotal = d.GrandTotal,
					DiscountTotal = d.Lines.Sum(l => l.DiscountAmount),
					CurrencyCode = CurCode(d.CurrencyId), ExchangeRate = d.ExchangeRate, GrandTotalBase = d.GrandTotalBase,
					Lines = d.Lines.OrderBy(l => l.LineNo).Select(l => new MovementLine
					{
						No = l.LineNo, Description = LineText(null, l.ItemDescription, l.ItemId), Warehouse = Look(whs, l.WarehouseId),
						Qty = l.Qty, UnitPrice = l.UnitPrice,
						Discount = l.DiscountAmount, TaxRate = l.TaxRate, Total = l.LineTotal,
					}).ToList(),
					TimelineCode = MovementKinds[kind],
					Facts = facts,
				};
			}
			else if (kind == "PurchaseReturn")
			{
				var d = await _context.PurchaseReturns.AsNoTracking().Include(x => x.Lines)
					.FirstOrDefaultAsync(x => x.ID == id && x.CompanyID == co);
				if (d == null) return NotFound();
				var ve = await _context.Vendors.AsNoTracking().FirstOrDefaultAsync(x => x.ID == d.VendorId);
				if (d.OriginalInvoiceId != null)
				{
					var oi = await _context.PurchaseInvoices.AsNoTracking()
						.Where(i => i.ID == d.OriginalInvoiceId && i.CompanyID == co)
						.Select(i => new { i.ID, i.InvoiceNo, i.InvoiceDate, i.GrandTotal }).FirstOrDefaultAsync();
					if (oi != null) related.Add(new MovementSettlement
					{
						Kind = "PurchaseInvoice", Id = oi.ID, DocNo = oi.InvoiceNo ?? ("#" + oi.ID),
						Date = oi.InvoiceDate, Amount = oi.GrandTotal, Label = L["Original invoice"].Value,
					});
				}

				MoneyFacts(d.CurrencyId, d.ExchangeRate, d.GrandTotalBase);
				Fact(L["Warehouse"].Value, Look(whs, d.WarehouseId));
				PartyFacts(ve?.Phone, ve?.TaxRegNo, ve?.Email, ve?.PaymentTermsDays);
				if (d.CreatedAt != null) Fact(L["Created at"].Value, d.CreatedAt.Value.ToString("yyyy-MM-dd HH:mm"));

				m = new MovementSummaryModel
				{
					Kind = kind, KindLabel = L["Purchase return"].Value, Id = d.ID,
					DocNo = d.ReturnNo ?? ("#" + d.ID), Date = d.ReturnDate, Status = d.Status,
					PartyName = ve == null ? "" : (isAr ? ve.Name : DisplayName.Or(ve.NameEn, ve.Name)),
					PartyId = d.VendorId, PartyIsCustomer = false, Notes = d.Notes,
					SubTotal = d.SubTotal, TaxTotal = d.TaxTotal, GrandTotal = d.GrandTotal,
					CurrencyCode = CurCode(d.CurrencyId), ExchangeRate = d.ExchangeRate, GrandTotalBase = d.GrandTotalBase,
					Lines = d.Lines.OrderBy(l => l.LineNo).Select(l => new MovementLine
					{
						No = l.LineNo, Description = LineText(null, l.ItemDescription, l.ItemId), Warehouse = Look(whs, l.WarehouseId),
						Qty = l.Qty, UnitPrice = l.UnitCost,
						Discount = 0, TaxRate = l.TaxRate, Total = l.LineTotal,
					}).ToList(),
					TimelineCode = MovementKinds[kind],
					Facts = facts,
				};
			}
			else if (kind == "Receipt")
			{
				var d = await _context.Receipts.AsNoTracking().FirstOrDefaultAsync(x => x.ID == id && x.CompanyID == co);
				if (d == null) return NotFound();
				var cu = d.CustomerId == null ? null : await _context.Customers.AsNoTracking().FirstOrDefaultAsync(x => x.ID == d.CustomerId);
				// Seen from the other side: the invoices this receipt went against.
				settlements = await (from a in _context.ReceiptAllocations.AsNoTracking()
									 join i in _context.SalesInvoices.AsNoTracking() on a.SalesInvoiceId equals i.ID
									 where a.CompanyID == co && a.ReceiptId == id
									 select new MovementSettlement
									 {
										 Kind = "SalesInvoice", Id = i.ID, DocNo = i.InvoiceNo ?? ("#" + i.ID),
										 Date = i.InvoiceDate, Amount = a.ForeignAmount,
									 }).ToListAsync();

				var cash = await _context.Accounts.AsNoTracking().Where(a => a.ID == d.CashAccountId)
					.Select(a => new { a.Code, a.Name, a.NameEn }).FirstOrDefaultAsync();
				Fact(L["Payment method"].Value, CrossBuy.BL.Platform.MoneyMethodNames.For(d.Method, isAr));
				if (cash != null) Fact(L["Cash/bank account"].Value,
					cash.Code + " — " + (isAr ? cash.Name : DisplayName.Or(cash.NameEn, cash.Name)));
				MoneyFacts(d.CurrencyId, d.ExchangeRate, d.AmountBase);
				PartyFacts(cu?.Phone, cu?.TaxRegNo, cu?.Email, null);
				if (d.CreatedAt != null) Fact(L["Created at"].Value, d.CreatedAt.Value.ToString("yyyy-MM-dd HH:mm"));

				m = new MovementSummaryModel
				{
					Kind = kind, KindLabel = L["Receipt"].Value, Id = d.ID,
					DocNo = d.ReceiptNo ?? ("#" + d.ID), Date = d.ReceiptDate, Status = d.Status,
					PartyName = cu == null ? "" : (isAr ? cu.Name : DisplayName.Or(cu.NameEn, cu.Name)),
					PartyId = d.CustomerId, PartyIsCustomer = true, Notes = d.Notes,
					SubTotal = d.Amount, TaxTotal = 0, GrandTotal = d.Amount,
					CurrencyCode = CurCode(d.CurrencyId), ExchangeRate = d.ExchangeRate, GrandTotalBase = d.AmountBase,
					IsMoneyDoc = true,
					TimelineCode = MovementKinds[kind],
					Facts = facts,
				};
			}
			else // Payment
			{
				var d = await _context.Payments.AsNoTracking().FirstOrDefaultAsync(x => x.ID == id && x.CompanyID == co);
				if (d == null) return NotFound();
				var ve = d.VendorId == null ? null : await _context.Vendors.AsNoTracking().FirstOrDefaultAsync(x => x.ID == d.VendorId);
				settlements = await (from a in _context.PaymentAllocations.AsNoTracking()
									 join i in _context.PurchaseInvoices.AsNoTracking() on a.PurchaseInvoiceId equals i.ID
									 where a.CompanyID == co && a.PaymentId == id
									 select new MovementSettlement
									 {
										 Kind = "PurchaseInvoice", Id = i.ID, DocNo = i.InvoiceNo ?? ("#" + i.ID),
										 Date = i.InvoiceDate, Amount = a.ForeignAmount,
									 }).ToListAsync();

				var cash = await _context.Accounts.AsNoTracking().Where(a => a.ID == d.CashAccountId)
					.Select(a => new { a.Code, a.Name, a.NameEn }).FirstOrDefaultAsync();
				Fact(L["Payment method"].Value, CrossBuy.BL.Platform.MoneyMethodNames.For(d.Method, isAr));
				if (cash != null) Fact(L["Cash/bank account"].Value,
					cash.Code + " — " + (isAr ? cash.Name : DisplayName.Or(cash.NameEn, cash.Name)));
				MoneyFacts(d.CurrencyId, d.ExchangeRate, d.AmountBase);
				PartyFacts(ve?.Phone, ve?.TaxRegNo, ve?.Email, null);
				if (d.CreatedAt != null) Fact(L["Created at"].Value, d.CreatedAt.Value.ToString("yyyy-MM-dd HH:mm"));

				m = new MovementSummaryModel
				{
					Kind = kind, KindLabel = L["Payment"].Value, Id = d.ID,
					DocNo = d.PaymentNo ?? ("#" + d.ID), Date = d.PaymentDate, Status = d.Status,
					PartyName = ve == null ? "" : (isAr ? ve.Name : DisplayName.Or(ve.NameEn, ve.Name)),
					PartyId = d.VendorId, PartyIsCustomer = false, Notes = d.Notes,
					SubTotal = d.Amount, TaxTotal = 0, GrandTotal = d.Amount,
					CurrencyCode = CurCode(d.CurrencyId), ExchangeRate = d.ExchangeRate, GrandTotalBase = d.AmountBase,
					IsMoneyDoc = true,
					TimelineCode = MovementKinds[kind],
					Facts = facts,
				};
			}

			// Each settlement gets a link back into this same screen, so the chain can be walked in both
			// directions without ever leaving it.
			foreach (var s in settlements)
				m.Settlements.Add(new MovementSettlement
				{
					Kind = s.Kind, Id = s.Id, DocNo = s.DocNo, Date = s.Date, Amount = s.Amount,
					// Back into this same screen, so the chain walks in both directions without leaving it.
					Url = Url.Action(nameof(MovementSummary), new { kind = s.Kind, id = s.Id }),
				});

			foreach (var r in related)
				m.Related.Add(new MovementSettlement
				{
					Kind = r.Kind, Id = r.Id, DocNo = r.DocNo, Date = r.Date, Amount = r.Amount, Label = r.Label,
					Url = Url.Action(nameof(MovementSummary), new { kind = r.Kind, id = r.Id }),
				});

			// EVERY JOURNAL THIS MOVEMENT PRODUCED, in order, each with its own lines. The link is the
			// posting services' own SourceType/SourceId — the same pair the reversal and the audit use.
			var jes = await _context.JournalEntries.AsNoTracking().Include(e => e.Lines)
				.Where(e => e.CompanyID == co && e.SourceType == kind && e.SourceId == id)
				.OrderBy(e => e.EntryDate).ThenBy(e => e.ID).ToListAsync();

			var acctIds = jes.SelectMany(e => e.Lines).Select(l => l.AccountId).Distinct().ToList();
			var accts = await _context.Accounts.AsNoTracking().Where(a => acctIds.Contains(a.ID))
				.Select(a => new { a.ID, a.Code, a.Name, a.NameEn }).ToDictionaryAsync(a => a.ID);

			// Who made it and who posted it — CreatedBy/PostedBy hold Employee ids, so the photo the owner
			// asked for on the timeline is available on the journal card too.
			var empIds = jes.SelectMany(e => new[] { e.CreatedBy, e.PostedBy }).Where(x => x != null)
				.Select(x => x!.Value).Distinct().ToList();
			var emps = await _context.Employee.AsNoTracking().Where(e => empIds.Contains(e.ID))
				.Select(e => new { e.ID, e.FullName, e.ProfileImage }).ToDictionaryAsync(e => e.ID);

			// A reversed entry names the entry that reversed it; show its number, not a bare id.
			var revIds = jes.Where(e => e.ReversedByEntryId != null).Select(e => e.ReversedByEntryId!.Value).Distinct().ToList();
			var revNos = revIds.Count == 0 ? new Dictionary<int, string?>()
				: await _context.JournalEntries.AsNoTracking().Where(e => revIds.Contains(e.ID))
					.ToDictionaryAsync(e => e.ID, e => e.EntryNo);

			foreach (var e in jes)
			{
				string? photo = null, createdBy = null, postedBy = null;
				if (e.CreatedBy != null && emps.TryGetValue(e.CreatedBy.Value, out var ce))
				{
					createdBy = ce.FullName;
					if (!string.IsNullOrWhiteSpace(ce.ProfileImage)) photo = Url.Content("~" + ce.ProfileImage!.Replace("\\", "/"));
				}
				if (e.PostedBy != null && emps.TryGetValue(e.PostedBy.Value, out var pe)) postedBy = pe.FullName;

				m.Journals.Add(new MovementJournal
				{
					Id = e.ID, EntryNo = e.EntryNo, Date = e.EntryDate, Status = e.Status, JournalType = e.JournalType,
					Description = isAr ? e.Description : DisplayName.Or(e.DescriptionEn, e.Description),
					CreatedByName = createdBy, CreatedByPhoto = photo, CreatedAt = e.CreatedAt,
					PostedByName = postedBy, PostedAt = e.PostedAt,
					ReversedByEntryId = e.ReversedByEntryId,
					ReversedByNo = e.ReversedByEntryId != null && revNos.TryGetValue(e.ReversedByEntryId.Value, out var rn) ? rn : null,
					Url = Url.Action(nameof(JournalEntry), new { id = e.ID }),
					Lines = e.Lines.OrderBy(l => l.LineNo).Select(l => new MovementJournalLine
					{
						AccountCode = accts.TryGetValue(l.AccountId, out var a) ? (a.Code ?? "") : "",
						AccountName = accts.TryGetValue(l.AccountId, out var a2) ? (isAr ? a2.Name : DisplayName.Or(a2.NameEn, a2.Name)) : "",
						CostCenter = Look(ccs, l.CostCenterId), Project = Look(prjs, l.ProjectId),
						Debit = l.Debit, Credit = l.Credit,
						Note = isAr ? l.Description : DisplayName.Or(l.DescriptionEn, l.Description),
					}).ToList(),
				});
			}

			return View(m);
		}


		// كشف حساب مورد
		[SessionValidation][HttpGet]
		public async Task<IActionResult> VendorStatement(int id, DateTime? from = null, DateTime? to = null, int page = 1, int pageSize = 50)
		{
			var scope = await _company.ResolveAsync();
			if (!scope.Ok) { TempData["AccErr"] = L["You do not have permission to perform this action"].Value; return RedirectToAction(nameof(Index)); }

			if (id <= 0)
			{
				bool ar = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
				ViewBag.PartyPicker = (await _context.Vendors.AsNoTracking()
					.Where(x => x.CompanyID == scope.CompanyId && x.IsActive)
					.OrderBy(x => x.Name).Select(x => new { x.ID, x.Name, x.NameEn }).ToListAsync())
					.Select(x => new PartyPickItem(x.ID, ar ? x.Name : DisplayName.Or(x.NameEn, x.Name))).ToList();
				ViewBag.PickerIsVendor = true;
				return View("PartyStatementPicker");
			}

			var v = await _context.Vendors.AsNoTracking().FirstOrDefaultAsync(x => x.ID == id && x.CompanyID == scope.CompanyId);
			if (v == null) return RedirectToAction(nameof(Vendors));

			bool isAr = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			ViewBag.Vendor = v;
			return View(await BuildPartyStatementAsync(scope.CompanyId, id, isCustomer: false,
				partyName: isAr ? v.Name : DisplayName.Or(v.NameEn, v.Name), from: from, to: to,
				page: page, pageSize: pageSize));
		}

		// ================================================================================================
		// THE PARTY STATEMENT — every movement on one customer or one vendor.
		//
		// The pair of actions this replaces fetched two document types and nothing else, so a customer who
		// returned goods saw a balance that DISAGREED WITH THE LEDGER, and neither query carried a company
		// predicate: Receipts, Payments, SalesReturns and PurchaseReturns have no global company filter
		// either (only SalesInvoice, PurchaseInvoice and Customer do), so a receipt belonging to another
		// company was read whenever the party id happened to exist there.
		//
		// WHY THIS IS BUILT FROM DOCUMENTS AND NOT FROM THE LEDGER — the question asked first, because a
		// ledger-driven statement is the textbook answer:
		//   JournalEntryLine carries AccountId, CostCenterId, ProjectId and EmployeeId. It carries NO
		//   customer and NO vendor. Customer.ControlAccountId is a CONTROL account shared by every customer,
		//   so filtering the ledger by it returns all of them together. There is no subsidiary ledger in
		//   this schema, so the documents ARE the only per-party record that exists.
		//   The consequence is stated rather than hidden: a manual journal posted straight to the control
		//   account cannot appear on any one party's statement, because nothing records which party it was
		//   for. That needs a party dimension on the journal line, which is a schema change.
		//
		// AMOUNTS ARE THE BASE-CURRENCY ONES. A statement that adds a dollar invoice to a pound receipt is
		// arithmetic nobody can use; *Base is what the ledger posted. Older rows predate those columns, so
		// the raw amount is the fallback rather than a zero.
		//
		// ONLY POSTED DOCUMENTS MOVE THE BALANCE. A draft invoice is not a receivable, and showing it would
		// make the statement disagree with the ledger in the other direction.
		// ================================================================================================

		/// PUBLIC and named, not anonymous: a runtime-compiled view lives in another assembly and cannot
		/// bind to an internal anonymous type through `dynamic`.
		public sealed record PartyPickItem(int Id, string Text);

		public sealed class PartyStatementRow
		{
			public DateTime Date { get; init; }
			public string Kind { get; init; } = "";      // localised label
			public string DocNo { get; init; } = "";
			public string? Note { get; init; }
			public decimal Debit { get; init; }
			public decimal Credit { get; init; }
			public string? Url { get; init; }            // the document behind the line, when it has a screen
			public decimal Balance { get; set; }         // running, filled after the sort
		}

		public sealed class PartyStatementModel
		{
			public int PartyId { get; init; }
			public string PartyName { get; init; } = "";
			public bool IsCustomer { get; init; }
			public DateTime? From { get; init; }
			public DateTime? To { get; init; }
			public decimal Opening { get; init; }
			public decimal Closing { get; init; }
			public decimal TotalDebit { get; init; }
			public decimal TotalCredit { get; init; }
			public List<PartyStatementRow> Rows { get; init; } = new();

			// Paging. Opening is the period's; CarriedForward is THIS page's starting balance, which is
			// the same figure on page 1 and the previous page's closing on every page after it.
			public int Page { get; init; } = 1;
			public int PageSize { get; init; } = 50;
			public int TotalRows { get; init; }
			public decimal CarriedForward { get; init; }
			public int PageCount => Math.Max(1, (int)Math.Ceiling(TotalRows / (double)(PageSize < 1 ? 50 : PageSize)));
		}

		/// A movement as it is read out of a document table, before the period is applied.
		private sealed record Movement(DateTime Date, string Kind, string DocNo, string? Note,
									   decimal Debit, decimal Credit, string? Url);

		private static decimal Base(decimal? baseAmount, decimal raw) => baseAmount ?? raw;

		private async Task<PartyStatementModel> BuildPartyStatementAsync(
			int companyId, int partyId, bool isCustomer, string partyName, DateTime? from, DateTime? to,
			int page = 1, int pageSize = 50)
		{
			var moves = new List<Movement>();

			if (isCustomer)
			{
				// AR: what the customer owes rises on a debit.
				foreach (var i in await _context.SalesInvoices.AsNoTracking()
					.Where(i => i.CustomerId == partyId && i.CompanyID == companyId && i.Status == "Posted")
					.Select(i => new { i.ID, i.InvoiceDate, i.InvoiceNo, i.GrandTotal, i.GrandTotalBase, i.Notes }).ToListAsync())
					moves.Add(new Movement(i.InvoiceDate, L["Sales invoice"].Value, i.InvoiceNo ?? ("#" + i.ID), i.Notes,
						Base(i.GrandTotalBase, i.GrandTotal), 0, Url.Action(nameof(MovementSummary), new { kind = "SalesInvoice", id = i.ID })));

				// The credit note that was missing entirely. Without it a returned order still showed as owed.
				foreach (var r in await _context.SalesReturns.AsNoTracking()
					.Where(r => r.CustomerId == partyId && r.CompanyID == companyId && r.Status == "Posted")
					.Select(r => new { r.ID, r.ReturnDate, r.ReturnNo, r.GrandTotal, r.GrandTotalBase, r.Notes }).ToListAsync())
					moves.Add(new Movement(r.ReturnDate, L["Sales return"].Value, r.ReturnNo ?? ("#" + r.ID), r.Notes,
						0, Base(r.GrandTotalBase, r.GrandTotal), Url.Action(nameof(MovementSummary), new { kind = "SalesReturn", id = r.ID })));

				foreach (var r in await _context.Receipts.AsNoTracking()
					.Where(r => r.CustomerId == partyId && r.CompanyID == companyId && r.Status == "Posted")
					.Select(r => new { r.ID, r.ReceiptDate, r.ReceiptNo, r.Amount, r.AmountBase, r.Notes }).ToListAsync())
					// Receipts have a LIST screen and no per-row action, so the link goes there rather than to a
					// detail page that does not exist — a link that 404s is worse than a link to the list.
					moves.Add(new Movement(r.ReceiptDate, L["Receipt"].Value, r.ReceiptNo ?? ("#" + r.ID), r.Notes,
						0, Base(r.AmountBase, r.Amount), Url.Action(nameof(MovementSummary), new { kind = "Receipt", id = r.ID })));
			}
			else
			{
				// AP: what we owe the vendor rises on a credit — the mirror of the block above.
				foreach (var i in await _context.PurchaseInvoices.AsNoTracking()
					.Where(i => i.VendorId == partyId && i.CompanyID == companyId && i.Status == "Posted")
					.Select(i => new { i.ID, i.InvoiceDate, i.InvoiceNo, i.GrandTotal, i.GrandTotalBase, i.Notes }).ToListAsync())
					moves.Add(new Movement(i.InvoiceDate, L["Purchase Invoice"].Value, i.InvoiceNo ?? ("#" + i.ID), i.Notes,
						0, Base(i.GrandTotalBase, i.GrandTotal), Url.Action(nameof(MovementSummary), new { kind = "PurchaseInvoice", id = i.ID })));

				foreach (var r in await _context.PurchaseReturns.AsNoTracking()
					.Where(r => r.VendorId == partyId && r.CompanyID == companyId && r.Status == "Posted")
					.Select(r => new { r.ID, r.ReturnDate, r.ReturnNo, r.GrandTotal, r.GrandTotalBase, r.Notes }).ToListAsync())
					moves.Add(new Movement(r.ReturnDate, L["Purchase return"].Value, r.ReturnNo ?? ("#" + r.ID), r.Notes,
						Base(r.GrandTotalBase, r.GrandTotal), 0, Url.Action(nameof(MovementSummary), new { kind = "PurchaseReturn", id = r.ID })));

				foreach (var p in await _context.Payments.AsNoTracking()
					.Where(p => p.VendorId == partyId && p.CompanyID == companyId && p.Status == "Posted")
					.Select(p => new { p.ID, p.PaymentDate, p.PaymentNo, p.Amount, p.AmountBase, p.Notes }).ToListAsync())
					moves.Add(new Movement(p.PaymentDate, L["Payment"].Value, p.PaymentNo ?? ("#" + p.ID), p.Notes,
						Base(p.AmountBase, p.Amount), 0, Url.Action(nameof(MovementSummary), new { kind = "Payment", id = p.ID })));
			}

			// THE OPENING BALANCE IS EVERYTHING BEFORE THE PERIOD, not a stored figure: a statement whose
			// opening does not equal the sum of what came before it is the classic way one stops reconciling.
			decimal opening = 0;
			if (from.HasValue)
			{
				foreach (var m in moves.Where(m => m.Date.Date < from.Value.Date)) opening += m.Debit - m.Credit;
			}

			var inPeriod = moves
				.Where(m => (!from.HasValue || m.Date.Date >= from.Value.Date)
						 && (!to.HasValue || m.Date.Date <= to.Value.Date))
				.OrderBy(m => m.Date).ThenBy(m => m.DocNo, StringComparer.Ordinal)
				.ToList();

			// The balance is run over the WHOLE period BEFORE any slicing, so a row's balance does not
			// depend on which page it happens to land on.
			var all = new List<PartyStatementRow>(inPeriod.Count);
			decimal running = opening, td = 0, tc = 0;
			foreach (var m in inPeriod)
			{
				running += m.Debit - m.Credit; td += m.Debit; tc += m.Credit;
				all.Add(new PartyStatementRow
				{
					Date = m.Date, Kind = m.Kind, DocNo = m.DocNo, Note = m.Note,
					Debit = m.Debit, Credit = m.Credit, Url = m.Url, Balance = running,
				});
			}

			if (pageSize < 1) pageSize = 50; else if (pageSize > 500) pageSize = 500;
			int pages = Math.Max(1, (int)Math.Ceiling(all.Count / (double)pageSize));
			if (page < 1) page = 1; else if (page > pages) page = pages;
			int skip = (page - 1) * pageSize;

			// What this page starts from: the period's opening on page 1, the previous page's closing after.
			decimal carried = skip == 0 ? opening : all[skip - 1].Balance;

			return new PartyStatementModel
			{
				PartyId = partyId, PartyName = partyName, IsCustomer = isCustomer,
				From = from, To = to, Opening = opening, Closing = running,
				TotalDebit = td, TotalCredit = tc,
				Rows = all.Skip(skip).Take(pageSize).ToList(),
				Page = page, PageSize = pageSize, TotalRows = all.Count, CarriedForward = carried,
			};
		}


		// قائمة القيود — Journal entries list
		[SessionValidation]
		[HttpGet]
		public IActionResult Journals() => View();   // shell; rows via JournalsData

		[SessionValidation][HttpGet]
		public async Task<IActionResult> JournalsData(string? q, string? status, int page = 1, int pageSize = 25)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedJson();
			var query = _context.JournalEntries.AsNoTracking().Where(e => e.CompanyID == co);
			var terms = SearchTerms.Parse(q);
			if (terms.Count > 0)
			{
				var pred = PredicateBuilder.AnyTerm<Models.Context.Accounting.JournalEntry>(terms, s =>
					e => (e.EntryNo != null && e.EntryNo.Contains(s)) || (e.Description != null && e.Description.Contains(s)) || (e.DescriptionEn != null && e.DescriptionEn.Contains(s)) || (e.JournalType != null && e.JournalType.Contains(s)));
				if (pred != null) query = query.Where(pred);
			}
			if (!string.IsNullOrWhiteSpace(status)) query = query.Where(e => e.Status == status);
			var total = await query.CountAsync();
			if (page < 1) page = 1; if (pageSize < 1) pageSize = 25; else if (pageSize > 200) pageSize = 200;
			var list = await query.OrderByDescending(e => e.ID).Skip((page - 1) * pageSize).Take(pageSize)
				.Select(e => new JournalListItem
				{
					Id = e.ID, EntryNo = e.EntryNo, EntryDate = e.EntryDate, JournalType = e.JournalType,
					Status = e.Status, Description = e.Description, DescriptionEn = e.DescriptionEn, SourceType = e.SourceType, SourceId = e.SourceId,
					Total = _context.JournalEntryLines.Where(l => l.JournalEntryId == e.ID).Sum(l => (decimal?)l.Debit) ?? 0,
				}).ToListAsync();
			SetPaging(total, page, pageSize);
			return PartialView("_JournalRows", list);
		}

		// إنشاء قيد — New journal entry (form)
		[SessionValidation]
		[HttpGet]
		public async Task<IActionResult> CreateJournal()
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			ViewBag.Accounts = await _coa.GetFlatAsync(co, postableOnly: true);
			ViewBag.CostCenters = await _costCenters.GetFlatAsync(co);
			ViewBag.Projects = await PrjSvc.ForPickAsync(co);   // manual JE lines can carry a Project (JournalLineInput.ProjectId flows through)
			return View();
		}

		[SessionValidation]
		[HttpPost]
		[ValidateAntiForgeryToken]
			[CrossBuy.Models.AccPerm("post")]
		public async Task<IActionResult> CreateJournal(DateTime entryDate, string? description, string? linesJson, string action)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			List<JournalLineInput> lines;
			try { lines = JsonSerializer.Deserialize<List<JournalLineInput>>(linesJson ?? "[]", new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new(); }
			catch { lines = new(); }

			var input = new JournalEntryInput
			{
				CompanyID = co, EntryDate = entryDate, Description = description, Lines = lines,
			};

			var empId = _access.CurrentEmployeeId();
			var post = action == "post";

			// large entries can't be self-posted: above the threshold they are saved as a draft for a ChiefAccountant to approve & post (SoD)
			var total = lines.Sum(l => l.Debit);
			bool forcedDraft = false;
			if (post && (await AccountingApproval.DecideJournalAsync(_context, co, AccountingApproval.JournalAct.CreateAndPost, total, empId, empId)).ForceDraft)
			{ post = false; forcedDraft = true; }

			bool ok; string? err;
			if (post)
			{
				var (o, e, _) = await _journals.CreateAndPostAsync(input, empId);
				ok = o; err = e;
			}
			else
			{
				var (o, e, _) = await _journals.CreateDraftAsync(input, empId);
				ok = o; err = e;
			}

			if (!ok)
			{
				// The service layer has no localizer by design, so its message arrives in English. A
				// localizer returns the key unchanged when there is no entry, so passing the service's
				// own sentence through L is safe and translates wherever a key exists.
				// sg58: the refusal is red in the form (under the date when it is the date's), and the form is drawn
				// again with what was typed: the date, the description and every line.
				RefuseJournal(err);
				await JournalFormAsync(co, entryDate, description, lines);
				return View();
			}
			TempData["AccMsg"] = forcedDraft ? L["The entry ({0:N2}) exceeds the approval threshold — saved as a draft awaiting the chief accountant's approval", total].Value
				: post ? L["The journal entry was posted successfully"].Value : L["The journal entry was saved as a draft"].Value;
			return RedirectToAction(nameof(Journals));
		}

		// تعديل قيد — EDIT A DRAFT MANUAL ENTRY.
		//
		// The rules live in IJournalEntryService.LoadEditableDraftAsync, not here: draft-only, manual-only,
		// no source document, no reversal attached, and both the old and the new date must fall in an OPEN
		// period. This action only decides whether to draw the form.
		//
		// It draws the SAME view the create uses. The lines editor — the classic table and the Excel grid
		// that shares it — exists once; a second copy for editing would drift from it within a week.
		[SessionValidation]
		[HttpGet]
		[CrossBuy.Models.AccPerm("post")]
		public async Task<IActionResult> EditJournal(int id)
		{
			var scope = await _company.ResolveAsync();
			if (!scope.Ok) { TempData["AccErr"] = L["You do not have permission to perform this action"].Value; return RedirectToAction(nameof(Journals)); }

			// The company predicate is IN the query, so an entry belonging to another company is NOT FOUND
			// rather than found-then-refused — otherwise the id becomes an existence oracle across tenants.
			var entry = await _context.JournalEntries.AsNoTracking().Include(e => e.Lines)
				.FirstOrDefaultAsync(e => e.ID == id && e.CompanyID == scope.CompanyId);
			if (entry == null) { TempData["AccErr"] = L["Journal entry not found"].Value; return RedirectToAction(nameof(Journals)); }

			// A cheap pre-check so the form is not drawn for something that cannot be saved. It is NOT the
			// gate — the service re-checks all of it, including the period, on the post.
			if (entry.Status != "Draft")
			{ TempData["AccErr"] = L["Only a draft entry can be changed — a posted entry is corrected by a reversal"].Value; return RedirectToAction(nameof(Journals)); }
			if (entry.JournalType != "Manual" || !string.IsNullOrWhiteSpace(entry.SourceType) || entry.SourceId != null)
			{ TempData["AccErr"] = L["Only a manual entry can be changed — this entry was generated by the system"].Value; return RedirectToAction(nameof(Journals)); }

			ViewBag.Accounts = await _coa.GetFlatAsync(scope.CompanyId, postableOnly: true);
			ViewBag.CostCenters = await _costCenters.GetFlatAsync(scope.CompanyId);
			ViewBag.Projects = await PrjSvc.ForPickAsync(scope.CompanyId);
			ViewBag.EditId = entry.ID;
			ViewBag.EntryDate = entry.EntryDate;
			ViewBag.EntryDescription = entry.Description;
			ViewBag.ExistingLines = entry.Lines.OrderBy(l => l.LineNo).Select(l => new {
				accountId = l.AccountId, debit = l.Debit, credit = l.Credit,
				costCenterId = l.CostCenterId, projectId = l.ProjectId, description = l.Description
			}).ToList();
			return View("CreateJournal");
		}

		[SessionValidation]
		[HttpPost]
		[ValidateAntiForgeryToken]
		[CrossBuy.Models.AccPerm("post")]
		public async Task<IActionResult> EditJournal(int id, DateTime entryDate, string? description, string? linesJson)
		{
			var scope = await _company.ResolveAsync();
			if (!scope.Ok) { TempData["AccErr"] = L["You do not have permission to perform this action"].Value; return RedirectToAction(nameof(Journals)); }

			List<JournalLineInput> lines;
			try { lines = JsonSerializer.Deserialize<List<JournalLineInput>>(linesJson ?? "[]", new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new(); }
			catch { lines = new(); }

			var input = new JournalEntryInput { CompanyID = scope.CompanyId, EntryDate = entryDate, Description = description, Lines = lines };
			var (ok, err) = await _journals.UpdateDraftAsync(id, scope.CompanyId, input, _access.CurrentEmployeeId());
			if (!ok)
			{
				// The service layer has no localizer by design; a localizer returns the key unchanged when
				// there is no entry, so passing its sentence through L is safe and translates where a key exists.
				// sg58: an entry that can no longer be edited goes back to the list (red at the top of the page);
				// any other refusal draws the edit again with what was typed, not the entry as it was saved.
				if (JournalGone(err)) { TempData["AccErr"] = L[err!].Value; return RedirectToAction(nameof(Journals)); }
				RefuseJournal(err);
				await JournalFormAsync(scope.CompanyId, entryDate, description, lines);
				ViewBag.EditId = id;
				return View("CreateJournal");
			}
			TempData["AccMsg"] = L["The draft entry was updated"].Value;
			return RedirectToAction(nameof(Journals));
		}

		// حذف مسودة — a draft written by mistake has no other remedy: it cannot be posted away and it
		// cannot be reversed (a reversal answers a POSTED entry). Same guard as the edit, deliberately.
		[SessionValidation]
		[HttpPost]
		[ValidateAntiForgeryToken]
		[CrossBuy.Models.AccPerm("post")]
		public async Task<IActionResult> DeleteJournal(int id)
		{
			var scope = await _company.ResolveAsync();
			if (!scope.Ok) { TempData["AccErr"] = L["You do not have permission to perform this action"].Value; return RedirectToAction(nameof(Journals)); }

			var (ok, err) = await _journals.DeleteDraftAsync(id, scope.CompanyId, _access.CurrentEmployeeId());
			if (!ok) TempData["AccErr"] = string.IsNullOrWhiteSpace(err) ? err : L[err].Value;
			else TempData["AccMsg"] = L["The draft entry was deleted"].Value;
			return RedirectToAction(nameof(Journals));
		}

		[SessionValidation]
		[HttpPost]
		[ValidateAntiForgeryToken]
			[CrossBuy.Models.AccPerm("post")]
		public async Task<IActionResult> PostJournal(int id)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var empId = _access.CurrentEmployeeId();
			// material entry → only a ChiefAccountant may approve & post, and not the one who created it (SoD).
			// The rule is AccountingApproval's, shared with the REST API and the page assistant.
			var decision = await AccountingApproval.DecideForEntryAsync(_context, co, id, AccountingApproval.JournalAct.PostDraft, empId);
			if (decision == null) { TempData["AccErr"] = L["Journal entry not found"].Value; return RedirectToAction(nameof(Journals)); }
			if (!decision.Allowed) { TempData["AccErr"] = L[decision.Refusal!, decision.Total].Value; return RedirectToAction(nameof(Journals)); }

			var (ok, err) = await _journals.PostAsync(id, co, empId);
			TempData[ok ? "AccMsg" : "AccErr"] = ok ? L["Posted and approved"].Value : (string.IsNullOrWhiteSpace(err) ? err : L[err].Value);
			return RedirectToAction(nameof(Journals));
		}

		[SessionValidation]
		[HttpPost]
		[ValidateAntiForgeryToken]
			[CrossBuy.Models.AccPerm("post")]
		// A manual reversal records WHO reversed it, applies the same materiality and segregation rule as
		// posting, and may be dated (in an open period) instead of always today. It used to pass no actor
		// at all, so the reversal of any entry was anonymous.
		public async Task<IActionResult> ReverseJournal(int id, DateTime? reversalDate, string? reason)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var empId = _access.CurrentEmployeeId();
			// An entry owned by a source document is cancelled from that document, never reversed here (ManualReversalGuard).
			var src = await _context.JournalEntries.AsNoTracking().Where(e => e.ID == id && e.CompanyID == co).Select(e => new { e.SourceType, e.SourceId }).FirstOrDefaultAsync();
			if (src != null && ManualReversalGuard.IsDocumentOwned(src.SourceType, src.SourceId))
			{ TempData["RevErr"] = L[ManualReversalGuard.RefusalKey].Value; return RedirectToAction(nameof(JournalEntry), new { id }); }
			var decision = await AccountingApproval.DecideForEntryAsync(_context, co, id, AccountingApproval.JournalAct.Reverse, empId);
			if (decision == null) { TempData["AccErr"] = L["Journal entry not found"].Value; return RedirectToAction(nameof(Journals)); }
			if (!decision.Allowed) { TempData["AccErr"] = L[decision.Refusal!, decision.Total].Value; return RedirectToAction(nameof(Journals)); }
			var (ok, err, _) = await _journals.ReverseAsync(id, empId, string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(), reversalDate, co);
			TempData[ok ? "AccMsg" : "AccErr"] = ok ? L["The journal entry was reversed"].Value : (string.IsNullOrWhiteSpace(err) ? err : L[err].Value);
			return RedirectToAction(nameof(Journals));
		}

		// ميزان المراجعة — Trial Balance (optional cost-center slice)
		[SessionValidation]
		[HttpGet]
		public async Task<IActionResult> TrialBalance(DateTime? from, DateTime? to, int? costCenterId, string? compare)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var tb = await _gl.TrialBalanceAsync(co, from, to, costCenterId);
			ViewBag.From = from; ViewBag.To = to;
			// Comparative column (Phase 1 item 8). A comparison needs an end date to shift; "all time" has no prior.
			if (ComparisonModes.IsValid(compare))
			{
				ViewBag.Compare = compare;
				if (to == null) ViewBag.CompareError = L["Choose an end date to compare with a prior period"].Value;
				else
				{
					DateTime? pf = null; DateTime pt;
					if (from != null) (pf, pt) = ComparativePeriod.PriorRange(from.Value, to.Value, compare!);
					else pt = ComparativePeriod.PriorAsOf(to.Value, compare!);
					ViewBag.PriorFrom = pf; ViewBag.PriorTo = pt;
					ViewBag.Prior = await _gl.TrialBalanceAsync(co, pf, pt, costCenterId);
				}
			}
			ViewBag.CostCenterId = costCenterId;
			ViewBag.CostCenters = await _costCenters.GetFlatAsync(co);
			return View(tb);
		}

		// مراكز التكلفة — Cost Centers (tree, linked to the org hierarchy)
		[SessionValidation]
		[HttpGet]
		public async Task<IActionResult> CostCenters()
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var tree = await _costCenters.GetTreeAsync(co);
			return View(tree);
		}

		// الفترات المالية — Fiscal Periods (open / soft-close / close)
		[SessionValidation]
		[HttpGet]
		public async Task<IActionResult> Periods()
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var list = await _periods.ListAsync(co);
			return View(list);
		}

		// ROUTED THROUGH THE GOVERNED CONTROL SERVICE.
		//
		// This action used to call FiscalPeriodService.SetStatusAsync(id, status), which took no company
		// and no actor - so this screen could close ANOTHER company's period, over an out-of-balance
		// journal, with nothing recorded. It was also gated on AccPerm("manage"), the ROLE-MANAGEMENT
		// right, so sealing a month required the power to grant accounting roles.
		//
		// The authority now lives in the service (period-close / period-reopen, both NeverBootstrapOpen),
		// which also resolves the company from the period's own fiscal year, gates on readiness, and
		// writes the audit row. Nothing about posting, stock, journals, receivables or payments changes
		// here - this is the same screen, asking a governed service instead of an ungoverned setter.
		[SessionValidation]
		[HttpPost]
		[ValidateAntiForgeryToken]
		public async Task<IActionResult> SetPeriodStatus(int id, string status, string? reason, bool overrideWarnings = false)
		{
			// Same service-locator pattern this controller already uses for BusinessContexts, so the
			// constructor is untouched - the smallest possible edit to a shared file.
			var __periodControl = HttpContext.RequestServices.GetService(typeof(IAccountingPeriodControlService))
				as IAccountingPeriodControlService;
			var ctx = BusinessContexts == null ? null : await BusinessContexts.TryGetCurrentAsync();
			if (__periodControl == null) ctx = null;
			if (ctx == null)
			{
				TempData["AccErr"] = L["You do not have permission to perform this action"].Value;
				return RedirectToAction(nameof(Periods));
			}

			// The required authority depends on the requested transition, so it is resolved from the status
			// and asked AT THE BOUNDARY. The POLICY still lives in one place - AccountingAccessService decides
			// which roles hold period-close and period-reopen - and the control service asks again before it
			// writes. This call is the boundary refusal, not a second copy of the rule.
			var __required = status == CrossBuy.Models.Context.Accounting.AccountingPeriodStatuses.Open
				? AccountingActions.PeriodReopen
				: AccountingActions.PeriodClose;
			var __accounting = HttpContext.RequestServices.GetService(typeof(AccountingAccessService)) as AccountingAccessService;
			if (__accounting == null || !await __accounting.CanAsync(ctx, __required))
			{
				TempData["AccErr"] = L["You do not have permission to perform this action"].Value;
				return RedirectToAction(nameof(Periods));
			}

			// A reopen must say why (the period audit keeps it). Refused here, under the reason field, before the service.
			if (status == CrossBuy.Models.Context.Accounting.AccountingPeriodStatuses.Open && string.IsNullOrWhiteSpace(reason))
			{
				TempData["PeriodReasonErr"] = L["A reason for reopening is required"].Value;
				TempData["PeriodReasonId"] = id;
				return RedirectToAction(nameof(Periods));
			}

			var (ok, err) = status switch
			{
				CrossBuy.Models.Context.Accounting.AccountingPeriodStatuses.SoftClosed
					=> await __periodControl!.SoftCloseAsync(ctx, id),
				CrossBuy.Models.Context.Accounting.AccountingPeriodStatuses.Closed
					=> await __periodControl!.CloseAsync(ctx, id, overrideWarnings),
				CrossBuy.Models.Context.Accounting.AccountingPeriodStatuses.Open
					=> await __periodControl!.ReopenAsync(ctx, id, reason ?? ""),
				_ => (false, L["Invalid status"].Value),
			};
			TempData[ok ? "AccMsg" : "AccErr"] = ok ? L["The period status was updated"].Value : err;
			return RedirectToAction(nameof(Periods));
		}

		// ---------------- HR6 (2026-11-08): payroll is HR's data, and its period is never a compiled-in date ----------------
		// Every employee's pay is on these screens, so reading them is HR's payroll-view and posting is HR's payroll-manage —
		// in ADDITION to the accounting right each endpoint already demands (the entry still lands in the ledger). The period
		// used to default to 2026/1 everywhere; it now defaults to the month in hand.
		private async Task<bool> PayrollHrAllowsAsync(string action)
		{
			var ctx = BusinessContexts == null ? null : await BusinessContexts.TryGetCurrentAsync();
			if (ctx == null || ctx.CompanyId <= 0) return false;
			var hr = HttpContext.RequestServices.GetService(typeof(CrossBuy.BL.IHrAccessService)) as CrossBuy.BL.IHrAccessService;
			return hr != null && await hr.CanAsync(ctx, action, null);
		}

		private IActionResult PayrollRefused(bool manage)
		{
			TempData["AccErr"] = manage
				? L["Posting payroll needs HR's payroll-manage right (the Payroll officer role)."].Value
				: L["Payroll is HR data: viewing it needs HR's payroll-view right."].Value;
			return RedirectToAction(nameof(Index));
		}

		/// The latest month that has payslips (for the payslip and disbursement screens), else the current month.
		private async Task<(int Year, int Month)> LatestPayrollPeriodAsync(int co)
		{
			var last = await _context.Payslips.AsNoTracking().Where(s => s.CompanyID == co && s.ReversedAt == null)
				.OrderByDescending(s => s.Year).ThenByDescending(s => s.Month).Select(s => new { s.Year, s.Month }).FirstOrDefaultAsync();
			return last == null ? (DateTime.Today.Year, DateTime.Today.Month) : (last.Year, last.Month);
		}

		// قيد الرواتب — Payroll posting (preview computed payroll, then post the journal)
		[SessionValidation]
		[HttpGet]
		public async Task<IActionResult> Payroll(int? year, int? month)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			if (!await PayrollHrAllowsAsync(CrossBuy.BL.HrActions.PayrollView)) return PayrollRefused(false);
			var y = year ?? DateTime.Today.Year;      // HR6: the month in hand, not a compiled-in 2026/1
			var m = month ?? DateTime.Today.Month;
			ViewBag.CanPostPayroll = await PayrollHrAllowsAsync(CrossBuy.BL.HrActions.PayrollManage);
			var paySet = await _context.AccountingSettings.AsNoTracking().Where(x => x.CompanyID == co)
				.Select(x => new { x.PayrollPostingDetail, x.PayrollRerunAfterReversal }).FirstOrDefaultAsync();
			ViewBag.PayrollPostingDetail = paySet?.PayrollPostingDetail ?? Models.Context.Accounting.AccountingSettings.PayrollGrouped;
			ViewBag.PayrollRerunAfterReversal = paySet?.PayrollRerunAfterReversal ?? Models.Context.Accounting.AccountingSettings.PayrollRerunAllowed;
			var preview = await _posting.PreviewPayrollAsync(co, y, m);
			return View(preview);
		}

		[SessionValidation]
		[HttpPost]
		[ValidateAntiForgeryToken]
			[CrossBuy.Models.AccPerm("manage")]
		public async Task<IActionResult> PostPayroll(int year, int month)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			if (!await PayrollHrAllowsAsync(CrossBuy.BL.HrActions.PayrollManage)) return PayrollRefused(true);
			var (ok, err, _) = await _posting.PostPayrollRunAsync(co, year, month, _access.CurrentEmployeeId());   // §8 P0-4: the poster is recorded on the entry and the event
			TempData[ok ? "AccMsg" : "AccErr"] = ok ? L["The payroll entry was posted and payslips issued successfully"].Value : err;
			return RedirectToAction(nameof(Payroll), new { year, month });
		}

		// GAPS section 8 P0-3: reverse a posted payroll month. Same two gates as the post; the reason is required.
		[SessionValidation]
		[HttpPost]
		[ValidateAntiForgeryToken]
		[CrossBuy.Models.AccPerm("manage")]
		public async Task<IActionResult> ReversePayroll(int year, int month, string? reason)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			if (!await PayrollHrAllowsAsync(CrossBuy.BL.HrActions.PayrollManage)) return PayrollRefused(true);
			if (string.IsNullOrWhiteSpace(reason))
			{
				TempData["PayrollErr_Reason"] = L["Write the reason for the reversal"].Value;
				return RedirectToAction(nameof(Payroll), new { year, month });
			}
			var (ok, err, _) = await _posting.ReversePayrollRunAsync(co, year, month, reason, _access.CurrentEmployeeId());
			TempData[ok ? "AccMsg" : "AccErr"] = ok ? L["The payroll month was reversed. Its payslips are kept, marked reversed."].Value : err;
			return RedirectToAction(nameof(Payroll), new { year, month });
		}

		// GAPS section 8 P0-3: the company's two payroll policies (owner 2026-12-18: a policy choice is a company setting).
		[SessionValidation]
		[HttpPost]
		[ValidateAntiForgeryToken]
		[CrossBuy.Models.AccPerm("manage")]
		public async Task<IActionResult> SavePayrollPolicies(int year, int month, string? payrollPostingDetail, string? payrollRerunAfterReversal)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			if (!await PayrollHrAllowsAsync(CrossBuy.BL.HrActions.PayrollManage)) return PayrollRefused(true);
			var badDetail = payrollPostingDetail is not (Models.Context.Accounting.AccountingSettings.PayrollGrouped or Models.Context.Accounting.AccountingSettings.PayrollPerEmployee);
			var badRerun = payrollRerunAfterReversal is not (Models.Context.Accounting.AccountingSettings.PayrollRerunAllowed or Models.Context.Accounting.AccountingSettings.PayrollRerunBlocked);
			if (badDetail || badRerun)
			{
				if (badDetail) TempData["PayrollPolicyErr_Detail"] = L["Choose one of the listed options"].Value;
				if (badRerun) TempData["PayrollPolicyErr_Rerun"] = L["Choose one of the listed options"].Value;
				return RedirectToAction(nameof(Payroll), new { year, month });
			}
			var s = await _context.AccountingSettings.FirstOrDefaultAsync(x => x.CompanyID == co);
			if (s == null) { s = new Models.Context.Accounting.AccountingSettings { CompanyID = co, CreatedAt = DateTime.UtcNow }; _context.AccountingSettings.Add(s); }
			s.PayrollPostingDetail = payrollPostingDetail!;
			s.PayrollRerunAfterReversal = payrollRerunAfterReversal!;
			await _context.SaveChangesAsync();
			TempData["AccMsg"] = L["The payroll policies were saved. They apply to payroll posted from now on."].Value;
			return RedirectToAction(nameof(Payroll), new { year, month });
		}

		// ---------------- Payroll disbursement & statutory remittance (HR-4) ----------------
		[SessionValidation][HttpGet]
		public async Task<IActionResult> PayrollDisbursement(int? year, int? month)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			if (!await PayrollHrAllowsAsync(CrossBuy.BL.HrActions.PayrollView)) return PayrollRefused(false);
			var (ly, lm) = await LatestPayrollPeriodAsync(co);   // HR6: the latest posted month, not 2026/1
			var y = year ?? ly; var m = month ?? lm;
			ViewBag.Year = y; ViewBag.Month = m;
			var banks = await _banks.GetBankAccountsAsync(co);
			var boxes = await _banks.GetCashBoxesAsync(co);
			ViewBag.PaySources = banks.Select(b => new PaySourceOption { GlAccountId = b.GlAccountId, Name = b.BankName })
				.Concat(boxes.Select(c => new PaySourceOption { GlAccountId = c.GlAccountId, Name = c.Name })).ToList();
			ViewBag.Currency = await PayrollCurrencyAsync(co);
			return View(await _posting.GetDisbursementViewAsync(co, y, m));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken][CrossBuy.Models.AccPerm("pay")]
		public async Task<IActionResult> DisbursePayroll(int year, int month, int payFromGlAccountId, DateTime payDate)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (ok, err) = await _posting.DisbursePayrollAsync(co, year, month, payFromGlAccountId, payDate, _access.CurrentEmployeeId());   // §8 P0-4
			TempData[ok ? "AccMsg" : "AccErr"] = ok ? L["Net payroll was disbursed"].Value : err;
			return RedirectToAction(nameof(PayrollDisbursement), new { year, month });
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken][CrossBuy.Models.AccPerm("pay")]
		public async Task<IActionResult> RemitStatutory(int year, int month, string component, int payFromGlAccountId, DateTime payDate)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (ok, err) = await _posting.RemitStatutoryAsync(co, year, month, component, payFromGlAccountId, payDate, _access.CurrentEmployeeId());   // §8 P0-4
			TempData[ok ? "AccMsg" : "AccErr"] = ok ? L["The deduction was remitted to the authority"].Value : err;
			return RedirectToAction(nameof(PayrollDisbursement), new { year, month });
		}

		// ---------------- Payroll tax brackets & SI settings (HR-2d) ----------------
		[SessionValidation][HttpGet]
		public async Task<IActionResult> PayrollTaxSettings()
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			ViewBag.Settings = await _context.PayrollSettings.AsNoTracking().FirstOrDefaultAsync(s => s.CompanyID == co)
				?? new Models.Context.Accounting.PayrollSettings { CompanyID = co };
			return View(await _context.PayrollTaxBrackets.AsNoTracking()
				.Where(b => b.CompanyID == co).OrderBy(b => b.Ordinal).ToListAsync());
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken][CrossBuy.Models.AccPerm("manage")]
		public async Task<IActionResult> SavePayrollSettings(decimal personalExemptionAnnual, bool taxBaseExcludesEmployeeSI, decimal siMinMonthly, decimal siMaxMonthly, decimal standardMonthlyHours)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var s = await _context.PayrollSettings.FirstOrDefaultAsync(x => x.CompanyID == co);
			if (s == null) { s = new Models.Context.Accounting.PayrollSettings { CompanyID = co, CreatedAt = DateTime.UtcNow }; _context.PayrollSettings.Add(s); }
			s.PersonalExemptionAnnual = personalExemptionAnnual < 0 ? 0 : personalExemptionAnnual;
			s.TaxBaseExcludesEmployeeSI = taxBaseExcludesEmployeeSI;
			s.SiMinMonthly = siMinMonthly < 0 ? 0 : siMinMonthly;
			s.SiMaxMonthly = siMaxMonthly < 0 ? 0 : siMaxMonthly;
			s.StandardMonthlyHours = standardMonthlyHours <= 0 ? 176 : standardMonthlyHours;
			await _context.SaveChangesAsync();
			TempData["AccMsg"] = L["Payroll settings saved"].Value;
			return RedirectToAction(nameof(PayrollTaxSettings));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken][CrossBuy.Models.AccPerm("manage")]
		public async Task<IActionResult> SavePayrollBracket(int id, int ordinal, decimal fromAmount, decimal? toAmount, decimal rate)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			if (toAmount.HasValue && toAmount.Value <= fromAmount)
			{
				// sg58: red under the upper limit of the bracket that was being saved (the new one, or its row), with what was typed
				var inv = System.Globalization.CultureInfo.InvariantCulture;
				FormRefusal.Write(TempData, "bracket:" + id, "toAmount", L["The bracket's upper limit must exceed the lower limit"].Value,
					new { ordinal = ordinal.ToString(inv), fromAmount = fromAmount.ToString(inv), toAmount = toAmount.Value.ToString(inv), rate = rate.ToString(inv) });
				return RedirectToAction(nameof(PayrollTaxSettings));
			}
			var b = id > 0 ? await _context.PayrollTaxBrackets.FirstOrDefaultAsync(x => x.ID == id && x.CompanyID == co) : null;
			if (b == null) { b = new Models.Context.Accounting.PayrollTaxBracket { CompanyID = co, CreatedAt = DateTime.UtcNow }; _context.PayrollTaxBrackets.Add(b); }
			b.Ordinal = ordinal; b.FromAmount = fromAmount < 0 ? 0 : fromAmount; b.ToAmount = toAmount; b.Rate = rate < 0 ? 0 : rate;
			await _context.SaveChangesAsync();
			TempData["AccMsg"] = L["Tax bracket saved"].Value;
			return RedirectToAction(nameof(PayrollTaxSettings));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken][CrossBuy.Models.AccPerm("manage")]
		public async Task<IActionResult> DeletePayrollBracket(int id)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var b = await _context.PayrollTaxBrackets.FirstOrDefaultAsync(x => x.ID == id && x.CompanyID == co);
			if (b != null) { _context.PayrollTaxBrackets.Remove(b); await _context.SaveChangesAsync(); TempData["AccMsg"] = L["Bracket deleted"].Value; }
			return RedirectToAction(nameof(PayrollTaxSettings));
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> Payslips(int? year, int? month)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			if (!await PayrollHrAllowsAsync(CrossBuy.BL.HrActions.PayrollView)) return PayrollRefused(false);
			var (ly, lm) = await LatestPayrollPeriodAsync(co);   // HR6: the latest posted month, not 2026/1
			var y = year ?? ly; var m = month ?? lm;
			ViewBag.Year = y; ViewBag.Month = m;
			return View(await _context.Payslips.AsNoTracking().Where(s => s.CompanyID == co && s.Year == y && s.Month == m && s.ReversedAt == null).OrderBy(s => s.EmployeeName).ToListAsync());
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> Payslip(int id)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			if (!await PayrollHrAllowsAsync(CrossBuy.BL.HrActions.PayrollView)) return PayrollRefused(false);
			var slip = await _context.Payslips.AsNoTracking().FirstOrDefaultAsync(s => s.ID == id && s.CompanyID == co && s.ReversedAt == null);
			if (slip == null) { TempData["AccErr"] = L["Payslip not found"].Value; return RedirectToAction(nameof(Payslips)); }
			ViewBag.Currency = await PayrollCurrencyAsync(co);
			return View(slip);
		}

		// ---------------- AR: Customers / Sales invoices / Receipts ----------------
		[SessionValidation][HttpGet]
		public IActionResult Customers() => View();   // shell; rows loaded via CustomersData

		[SessionValidation][HttpGet]
		public async Task<IActionResult> CustomersData(string? q, bool? active, int page = 1, int pageSize = 25)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedJson();
			var (rows, total) = await _ar.SearchCustomersAsync(co, q, active, page, pageSize);
			// per-customer outstanding (posted invoices − receipts − credit notes) — computed ONLY for this page's customers
			var ids = rows.Select(c => c.ID).ToList();
			var outstanding = new Dictionary<int, decimal>();
			if (ids.Count > 0)
			{
				var inv = await _context.SalesInvoices.AsNoTracking().Where(i => i.CompanyID == co && i.Status == "Posted" && ids.Contains(i.CustomerId)).GroupBy(i => i.CustomerId).Select(g => new { id = g.Key, v = g.Sum(x => x.GrandTotal) }).ToListAsync();
				var rcp = await _context.Receipts.AsNoTracking().Where(r => r.CompanyID == co && r.Status == "Posted" && r.CustomerId != null && ids.Contains(r.CustomerId!.Value)).GroupBy(r => r.CustomerId!.Value).Select(g => new { id = g.Key, v = g.Sum(x => x.Amount) }).ToListAsync();
				var ret = await _context.SalesReturns.AsNoTracking().Where(s => s.CompanyID == co && s.Status == "Posted" && ids.Contains(s.CustomerId)).GroupBy(s => s.CustomerId).Select(g => new { id = g.Key, v = g.Sum(x => x.GrandTotal) }).ToListAsync();
				foreach (var x in inv) outstanding[x.id] = outstanding.GetValueOrDefault(x.id) + x.v;
				foreach (var x in rcp) outstanding[x.id] = outstanding.GetValueOrDefault(x.id) - x.v;
				foreach (var x in ret) outstanding[x.id] = outstanding.GetValueOrDefault(x.id) - x.v;
			}
			ViewBag.Outstanding = outstanding;
			var pages = (int)Math.Ceiling(total / (double)(pageSize < 1 ? 25 : pageSize));
			Response.Headers["X-Total"] = total.ToString();
			Response.Headers["X-Page"] = (page < 1 ? 1 : page).ToString();
			Response.Headers["X-Pages"] = Math.Max(1, pages).ToString();
			return PartialView("_CustomerRows", rows);
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> CustomersExport(string? q, bool? active)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (rows, _) = await _ar.SearchCustomersAsync(co, q, active, 1, 100000);
			var headers = new[] { L["Name"].Value, "Name (EN)", L["Tax Reg. No."].Value, L["Phone"].Value, L["Email"].Value, L["Contact Person"].Value, L["Segment"].Value, L["Credit Limit"].Value, L["Payment Terms (days)"].Value, L["Status"].Value };
			var data = rows.Select(c => (IReadOnlyList<object?>)new object?[] { c.Name, c.NameEn, c.TaxRegNo, c.Phone, c.Email, c.ContactPerson, c.Segment, c.CreditLimit, c.PaymentTermsDays, c.IsActive ? L["Active"].Value : L["Suspended"].Value });
			return File(CrossBuy.BL.ExcelExporter.Build(L["Customers"].Value, headers, data, L["Customers — CrossBuy"].Value), CrossBuy.BL.ExcelExporter.ContentType, "customers.xlsx");
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> VendorsExport(string? q, bool? active)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (rows, _) = await _ap.SearchVendorsAsync(co, q, active, 1, 100000);
			var headers = new[] { L["Name"].Value, "Name (EN)", L["Tax Reg. No."].Value, L["Phone"].Value, L["Email"].Value, L["Contact Person"].Value, L["Segment"].Value, L["Payment Terms (days)"].Value, L["Status"].Value };
			var data = rows.Select(v => (IReadOnlyList<object?>)new object?[] { v.Name, v.NameEn, v.TaxRegNo, v.Phone, v.Email, v.ContactPerson, v.Segment, v.PaymentTermsDays, v.IsActive ? L["Active"].Value : L["Suspended"].Value });
			return File(CrossBuy.BL.ExcelExporter.Build(L["Vendors"].Value, headers, data, L["Vendors — CrossBuy"].Value), CrossBuy.BL.ExcelExporter.ContentType, "vendors.xlsx");
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> SalesInvoicesExport(string? q, string? status)
		{
			// CORRECTION-005 — resolved company. An unresolved scope must not export a workbook at
			// all: a spreadsheet leaves the application and cannot be recalled.
			var scope = await _company.ResolveAsync();
			if (!scope.Ok)
			{
				TempData["AccErr"] = L["You do not have permission to perform this action"].Value;
				return RedirectToAction(nameof(Index));
			}

			var query = _context.SalesInvoices.AsNoTracking().Where(i => i.CompanyID == scope.CompanyId);
			var terms = SearchTerms.Parse(q);
			if (terms.Count > 0) { var pred = PredicateBuilder.AnyTerm<Models.Context.Accounting.SalesInvoice>(terms, s => i => i.InvoiceNo.Contains(s) || (i.Notes != null && i.Notes.Contains(s))); if (pred != null) query = query.Where(pred); }
			if (!string.IsNullOrWhiteSpace(status)) query = query.Where(i => i.Status == status);
			var rows = await query.OrderByDescending(i => i.ID).ToListAsync();
			var headers = new[] { L["Invoice No."].Value, L["Date"].Value, L["Subtotal"].Value, L["Tax"].Value, L["Total"].Value, L["Status"].Value };
			var data = rows.Select(i => (IReadOnlyList<object?>)new object?[] { i.InvoiceNo, i.InvoiceDate, i.SubTotal, i.TaxTotal, i.GrandTotal, i.Status });
			return File(CrossBuy.BL.ExcelExporter.Build(L["Sales Invoices"].Value, headers, data, L["Sales Invoices — CrossBuy"].Value), CrossBuy.BL.ExcelExporter.ContentType, "sales-invoices.xlsx");
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> PurchaseInvoicesExport(string? q, string? status)
		{
			// CORRECTION-005 — resolved company. An unresolved scope must not export a workbook at
			// all: a spreadsheet leaves the application and cannot be recalled.
			var scope = await _company.ResolveAsync();
			if (!scope.Ok)
			{
				TempData["AccErr"] = L["You do not have permission to perform this action"].Value;
				return RedirectToAction(nameof(Index));
			}

			var query = _context.PurchaseInvoices.AsNoTracking().Where(i => i.CompanyID == scope.CompanyId);
			var terms = SearchTerms.Parse(q);
			if (terms.Count > 0) { var pred = PredicateBuilder.AnyTerm<Models.Context.Accounting.PurchaseInvoice>(terms, s => i => i.InvoiceNo.Contains(s) || (i.Notes != null && i.Notes.Contains(s))); if (pred != null) query = query.Where(pred); }
			if (!string.IsNullOrWhiteSpace(status)) query = query.Where(i => i.Status == status);
			var rows = await query.OrderByDescending(i => i.ID).ToListAsync();
			var headers = new[] { L["Invoice No."].Value, L["Date"].Value, L["Subtotal"].Value, L["Tax"].Value, L["Total"].Value, L["Status"].Value };
			var data = rows.Select(i => (IReadOnlyList<object?>)new object?[] { i.InvoiceNo, i.InvoiceDate, i.SubTotal, i.TaxTotal, i.GrandTotal, i.Status });
			return File(CrossBuy.BL.ExcelExporter.Build(L["Purchase Invoices"].Value, headers, data, L["Purchase Invoices — CrossBuy"].Value), CrossBuy.BL.ExcelExporter.ContentType, "purchase-invoices.xlsx");
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> ReceiptsExport(string? q)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var query = _context.Receipts.AsNoTracking().Where(r => r.CompanyID == co);
			var terms = SearchTerms.Parse(q);
			if (terms.Count > 0) { var pred = PredicateBuilder.AnyTerm<Models.Context.Accounting.Receipt>(terms, PaymentMethodNames.ReceiptTerm); if (pred != null) query = query.Where(pred); }
			var rows = await query.OrderByDescending(r => r.ID).ToListAsync();
			var headers = new[] { L["Voucher No."].Value, L["Date"].Value, L["Amount"].Value, L["Method"].Value };
			var data = rows.Select(r => (IReadOnlyList<object?>)new object?[] { r.ReceiptNo, r.ReceiptDate, r.Amount, PaymentMethodNames.Name(r.Method, PaymentMethodNames.UiIsArabic) });
			return File(CrossBuy.BL.ExcelExporter.Build(L["Receipts"].Value, headers, data, L["Receipts — CrossBuy"].Value), CrossBuy.BL.ExcelExporter.ContentType, "receipts.xlsx");
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> PaymentsExport(string? q)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var query = _context.Payments.AsNoTracking().Where(p => p.CompanyID == co);
			var terms = SearchTerms.Parse(q);
			if (terms.Count > 0) { var pred = PredicateBuilder.AnyTerm<Models.Context.Accounting.Payment>(terms, PaymentMethodNames.PaymentTerm); if (pred != null) query = query.Where(pred); }
			var rows = await query.OrderByDescending(p => p.ID).ToListAsync();
			var headers = new[] { L["Voucher No."].Value, L["Date"].Value, L["Amount"].Value, L["Method"].Value };
			var data = rows.Select(p => (IReadOnlyList<object?>)new object?[] { p.PaymentNo, p.PaymentDate, p.Amount, PaymentMethodNames.Name(p.Method, PaymentMethodNames.UiIsArabic) });
			return File(CrossBuy.BL.ExcelExporter.Build(L["Payments"].Value, headers, data, L["Payments — CrossBuy"].Value), CrossBuy.BL.ExcelExporter.ContentType, "payments.xlsx");
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> JournalsExport(string? q, string? status)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var query = _context.JournalEntries.AsNoTracking().Where(e => e.CompanyID == co);
			var terms = SearchTerms.Parse(q);
			if (terms.Count > 0) { var pred = PredicateBuilder.AnyTerm<Models.Context.Accounting.JournalEntry>(terms, s => e => (e.EntryNo != null && e.EntryNo.Contains(s)) || (e.Description != null && e.Description.Contains(s)) || (e.JournalType != null && e.JournalType.Contains(s))); if (pred != null) query = query.Where(pred); }
			if (!string.IsNullOrWhiteSpace(status)) query = query.Where(e => e.Status == status);
			var rows = await query.OrderByDescending(e => e.ID).Select(e => new { e.EntryNo, e.EntryDate, e.JournalType, e.Status, e.Description, Total = _context.JournalEntryLines.Where(l => l.JournalEntryId == e.ID).Sum(l => (decimal?)l.Debit) ?? 0 }).ToListAsync();
			var headers = new[] { L["Entry No."].Value, L["Date"].Value, L["Type"].Value, L["Status"].Value, L["Description"].Value, L["Total"].Value };
			var data = rows.Select(e => (IReadOnlyList<object?>)new object?[] { e.EntryNo, e.EntryDate, e.JournalType, e.Status, e.Description, e.Total });
			return File(CrossBuy.BL.ExcelExporter.Build(L["Journals"].Value, headers, data, L["Journal Entries — CrossBuy"].Value), CrossBuy.BL.ExcelExporter.ContentType, "journals.xlsx");
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> CustomersSuggest(string? term)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedJson();
			var list = await _ar.SuggestCustomersAsync(co, term, 10);
			return Json(list.Select(x => new { value = x.value, name = x.name }));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
			[CrossBuy.Models.AccPerm("post")]
		public async Task<IActionResult> SaveCustomer(int id, string name, string? nameEn, string? taxRegNo, decimal? creditLimit, int? paymentTermsDays,
			string? phone, string? email, string? contactPerson, string? segment, string? address, string? shippingAddress, bool isActive = true)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (ok, err) = await _ar.SaveCustomerAsync(co, new Models.Context.Accounting.Customer
			{
				ID = id, Name = name ?? "", NameEn = nameEn, TaxRegNo = taxRegNo, CreditLimit = creditLimit, PaymentTermsDays = paymentTermsDays,
				Phone = phone, Email = email, ContactPerson = contactPerson, Segment = segment, Address = address, ShippingAddress = shippingAddress, IsActive = isActive,
			});
			TempData[ok ? "AccMsg" : "AccErr"] = ok ? (id > 0 ? L["Customer updated"].Value : L["Customer added"].Value) : err;
			return RedirectToAction(nameof(Customers));
		}

		// shared: write pagination headers consumed by the list views' fetch JS
		private void SetPaging(int total, int page, int pageSize)
		{
			var pages = (int)Math.Ceiling(total / (double)(pageSize < 1 ? 25 : pageSize));
			Response.Headers["X-Total"] = total.ToString();
			Response.Headers["X-Page"] = (page < 1 ? 1 : page).ToString();
			Response.Headers["X-Pages"] = Math.Max(1, pages).ToString();
		}

		[SessionValidation][HttpGet]
		public IActionResult SalesInvoices() => View();   // shell; rows via SalesInvoicesData

		[SessionValidation][HttpGet]
		public async Task<IActionResult> SalesInvoicesData(string? q, string? status, int page = 1, int pageSize = 25)
		{
			// CORRECTION-005 — resolved company, and it is the FIRST thing this action does: an
			// unresolved scope returns an empty grid rather than another company's invoices.
			var scope = await _company.ResolveAsync();
			if (!scope.Ok) { SetPaging(0, 1, pageSize); return PartialView("_SalesInvoiceRows", System.Array.Empty<Models.Context.Accounting.SalesInvoice>()); }

			var query = _context.SalesInvoices.AsNoTracking().Where(i => i.CompanyID == scope.CompanyId);
			var terms = SearchTerms.Parse(q);
			if (terms.Count > 0)
			{
				var pred = PredicateBuilder.AnyTerm<Models.Context.Accounting.SalesInvoice>(terms, s => i => i.InvoiceNo.Contains(s) || (i.Notes != null && i.Notes.Contains(s)));
				if (pred != null) query = query.Where(pred);
			}
			if (!string.IsNullOrWhiteSpace(status)) query = query.Where(i => i.Status == status);
			var total = await query.CountAsync();
			if (page < 1) page = 1; if (pageSize < 1) pageSize = 25; else if (pageSize > 200) pageSize = 200;
			var rows = await query.OrderByDescending(i => i.ID).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
			SetPaging(total, page, pageSize);
			return PartialView("_SalesInvoiceRows", rows);
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> NewSalesInvoice()
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			ViewBag.Customers = await _ar.GetCustomersAsync(co);
			ViewBag.RevenueAccounts = (await _coa.GetFlatAsync(co, postableOnly: true)).Where(a => a.TypeCode == "REV").ToList();
			// line items are now searched on-demand via Inventory/ItemPickData (no full-catalog preload)
			ViewBag.InvWarehouses = await _context.Warehouses.AsNoTracking().Where(w => w.CompanyID == co && w.IsActive).OrderBy(w => w.Code).ToListAsync();
			ViewBag.Currencies = await CurrencyListAsync();
			ViewBag.FunctionalCurrencyId = await FunctionalCurrencyIdAsync(co);
			ViewBag.Projects = await PrjSvc.ForPickAsync(co);
			ViewBag.Branches = await BranchPickAsync(co);

			// The units a line may be sold in. SalesInvoiceLine.UoMId has always carried this and the stock
			// path has always converted it; the screen simply never offered the choice, so every line was
			// silently the item's base unit. CompanyID is in the predicate like every other list here.
			ViewBag.Units = await _context.UnitsOfMeasure.AsNoTracking()
				.Where(u => u.CompanyID == co).OrderBy(u => u.Name).ToListAsync();
			return View();
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
			[CrossBuy.Models.AccPerm("post")]
		[KeepFormOnRefusal]
		public async Task<IActionResult> CreateSalesInvoice(int customerId, DateTime invoiceDate, string? notes, string? linesJson, int? currencyId, decimal? exchangeRate, int? projectId, int? branchId = null)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			List<SalesLineInput> lines;
			try { lines = JsonSerializer.Deserialize<List<SalesLineInput>>(linesJson ?? "[]", new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new(); } catch { lines = new(); }
			var functional = await FunctionalCurrencyIdAsync(co);
			if (currencyId.HasValue && currencyId.Value != functional && !await _access.CanAsync("currency-override"))
			{ FormRefusal.Write(TempData, "sales", "currencyId", L["You do not have permission to issue a document in a currency other than the branch currency"].Value, null); return RedirectToAction(nameof(NewSalesInvoice)); }
			// Pricing 2A — gross-margin floor: Block rejects the invoice; Warn proceeds and notifies.
			var (mBlock, mWarn) = await CheckLineMarginsAsync(co, lines.Select(l => (l.ItemId, l.Qty, l.UnitPrice, l.DiscountAmount)), currencyId, exchangeRate, invoiceDate);
			// sg58 B4: the margin and discount blocks are about the lines, so they stand at the top of the form (red, not a toast)
			if (mBlock != null) { FormRefusal.Write(TempData, "sales", "", mBlock, null); return RedirectToAction(nameof(NewSalesInvoice)); }
			// Pricing 2D — discount approval ceiling.
			var (dBlock, dWarn) = await _pricing.EvaluateLineDiscountsAsync(co, lines.Select(l => (l.Qty, l.UnitPrice, l.DiscountAmount)), await _access.CanAsync("manage"));
			if (dBlock != null) { FormRefusal.Write(TempData, "sales", "", dBlock, null); return RedirectToAction(nameof(NewSalesInvoice)); }
			if (await BranchRefusedAsync(co, branchId)) return RedirectToAction(nameof(NewSalesInvoice));
			var (ok, err, _) = await _ar.CreateSalesInvoiceAsync(co, customerId, invoiceDate, lines, notes, null, currencyId, exchangeRate, projectId, null, branchId);
			if (!ok) { RefuseDocument("sales", err); return RedirectToAction(nameof(NewSalesInvoice)); }
			var okMsg2 = string.Join(" · ", new[] { mWarn, dWarn }.Where(m => m != null));
			TempData[okMsg2.Length > 0 ? "AccWarn" : "AccMsg"] = okMsg2.Length > 0 ? okMsg2 : L["The sales invoice was issued and posted"].Value;
			return RedirectToAction(nameof(SalesInvoices));
		}

		// P3: edit a posted sales invoice (reuses the New screen in edit mode → UpdateSalesInvoice)
		[SessionValidation][HttpGet]
		[CrossBuy.Models.AccPerm("post")]
		public async Task<IActionResult> EditSalesInvoice(int id)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var inv = await _context.SalesInvoices.AsNoTracking().Include(i => i.Lines)
				.FirstOrDefaultAsync(i => i.ID == id && i.CompanyID == co);
			if (inv == null) return NotFound();
			if (inv.Status != "Posted") { TempData["AccErr"] = L["Only posted invoices can be edited"].Value; return RedirectToAction(nameof(SalesInvoices)); }
			// Name the receipt(s) holding this invoice. The old message said only "a receipt",
			// which left the user to search for it - and this is the common case, not a rare one.
			var blockingReceipts = await (from a in _context.ReceiptAllocations.AsNoTracking()
										   join r in _context.Receipts.AsNoTracking() on a.ReceiptId equals r.ID
										   where a.CompanyID == co && a.SalesInvoiceId == id
										   select new { r.ReceiptNo, a.ForeignAmount }).ToListAsync();
			if (blockingReceipts.Count > 0)
			{
				var named = string.Join(", ", blockingReceipts.Take(2).Select(r => $"{r.ReceiptNo} ({r.ForeignAmount:N2})"));
				if (blockingReceipts.Count > 2) named += L[" and {0} more", blockingReceipts.Count - 2].Value;
				TempData["AccErr"] = L["Cannot edit {0}: receipt {1} is allocated to it. Unallocate it from Receipts first.",
					inv.InvoiceNo, named].Value;
				return RedirectToAction(nameof(SalesInvoices));
			}
			ViewBag.Customers = await _ar.GetCustomersAsync(co);
			ViewBag.RevenueAccounts = (await _coa.GetFlatAsync(co, postableOnly: true)).Where(a => a.TypeCode == "REV").ToList();
			ViewBag.InvWarehouses = await _context.Warehouses.AsNoTracking().Where(w => w.CompanyID == co && w.IsActive).OrderBy(w => w.Code).ToListAsync();
			ViewBag.Currencies = await CurrencyListAsync();
			ViewBag.FunctionalCurrencyId = await FunctionalCurrencyIdAsync(co);
			ViewBag.Projects = await PrjSvc.ForPickAsync(co);
			ViewBag.Branches = await BranchPickAsync(co);

			// The units a line may be sold in. SalesInvoiceLine.UoMId has always carried this and the stock
			// path has always converted it; the screen simply never offered the choice, so every line was
			// silently the item's base unit. CompanyID is in the predicate like every other list here.
			ViewBag.Units = await _context.UnitsOfMeasure.AsNoTracking()
				.Where(u => u.CompanyID == co).OrderBy(u => u.Name).ToListAsync();
			var slIds = inv.Lines.Where(l => l.ItemId != null).Select(l => l.ItemId!.Value).Distinct().ToList();
			ViewBag.ItemBarcodes = await _context.Items.AsNoTracking().Where(i => i.CompanyID == co && slIds.Contains(i.ID)).ToDictionaryAsync(i => i.ID, i => i.Barcode ?? "");
			ViewBag.EditInvoice = inv;
			return View("NewSalesInvoice", inv);
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[CrossBuy.Models.AccPerm("post")]
		[KeepFormOnRefusal]
		public async Task<IActionResult> UpdateSalesInvoice(int id, int customerId, DateTime invoiceDate, string? notes, string? linesJson, int? currencyId, decimal? exchangeRate, int? projectId, int? branchId = null)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			List<SalesLineInput> lines;
			try { lines = JsonSerializer.Deserialize<List<SalesLineInput>>(linesJson ?? "[]", new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new(); } catch { lines = new(); }
			var functional = await FunctionalCurrencyIdAsync(co);
			if (currencyId.HasValue && currencyId.Value != functional && !await _access.CanAsync("currency-override"))
			{ FormRefusal.Write(TempData, "sales", "currencyId", L["You do not have permission to issue a document in a currency other than the branch currency"].Value, null); return RedirectToAction(nameof(EditSalesInvoice), new { id }); }
			var (mBlock, mWarn) = await CheckLineMarginsAsync(co, lines.Select(l => (l.ItemId, l.Qty, l.UnitPrice, l.DiscountAmount)), currencyId, exchangeRate, invoiceDate);
			if (mBlock != null) { FormRefusal.Write(TempData, "sales", "", mBlock, null); return RedirectToAction(nameof(EditSalesInvoice), new { id }); }
			var (dBlock, dWarn) = await _pricing.EvaluateLineDiscountsAsync(co, lines.Select(l => (l.Qty, l.UnitPrice, l.DiscountAmount)), await _access.CanAsync("manage"));
			if (dBlock != null) { FormRefusal.Write(TempData, "sales", "", dBlock, null); return RedirectToAction(nameof(EditSalesInvoice), new { id }); }
			if (await BranchRefusedAsync(co, branchId)) return RedirectToAction(nameof(EditSalesInvoice), new { id });
			var (ok, err, _) = await _ar.EditSalesInvoiceAsync(co, id, customerId, invoiceDate, lines, notes, null, currencyId, exchangeRate, projectId, branchId);
			// an invoice that can no longer be edited has no form to draw again: the list says it
			if (!ok && err != null && SalesInvoiceGone.Contains(err)) { TempData["AccErr"] = L[err].Value; return RedirectToAction(nameof(SalesInvoices)); }
			if (!ok) { RefuseDocument("sales", err); return RedirectToAction(nameof(EditSalesInvoice), new { id }); }
			var okMsg = string.Join(" · ", new[] { mWarn, dWarn }.Where(m => m != null));
			TempData[okMsg.Length > 0 ? "AccWarn" : "AccMsg"] = okMsg.Length > 0 ? okMsg : L["The sales invoice was updated"].Value;
			return RedirectToAction(nameof(SalesInvoices));
		}

		// Pricing 2A — evaluate the gross-margin floor for each stock line (see PricingService.CheckMarginAsync).
		private async Task<(string? block, string? warn)> CheckLineMarginsAsync(
			int companyId,
			IEnumerable<(int? ItemId, decimal Qty, decimal UnitPrice, decimal DiscountAmount)> lines,
			int? currencyId, decimal? exchangeRate, DateTime asOf)
		{
			var warns = new List<string>();
			foreach (var l in lines)
			{
				if (!l.ItemId.HasValue || l.ItemId.Value <= 0) continue;
				decimal net = l.Qty > 0 ? (l.UnitPrice - l.DiscountAmount / l.Qty) : l.UnitPrice;
				var mc = await _pricing.CheckMarginAsync(companyId, l.ItemId.Value, net, currencyId, exchangeRate, asOf);
				if (mc.Mode == "Off" || mc.Ok || mc.Skipped) continue;
				string msg = L["«{0}»: the price {1:N2} is below the floor {2:N2} (cost {3:N2} + margin {4:N2}%)", mc.ItemName, mc.PriceFunctional, mc.FloorFunctional, mc.CostFunctional, mc.MarginPct].Value;
				if (mc.Mode == "Block") return (L["Margin floor block — "].Value + msg, null);
				warns.Add(msg);
			}
			return (null, warns.Count > 0 ? L["Margin floor warning — "].Value + string.Join(" · ", warns) : null);
		}

		// ---------------- Sales returns / credit notes (P3-3a) ----------------
		[SessionValidation][HttpGet]
		public async Task<IActionResult> SalesReturns()
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			ViewBag.Customers = await _ar.GetCustomersAsync(co);
			return View(await _ar.GetSalesReturnsAsync(co));
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> NewSalesReturn()
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			ViewBag.Customers = await _ar.GetCustomersAsync(co);
			ViewBag.RevenueAccounts = (await _coa.GetFlatAsync(co, postableOnly: true)).Where(a => a.TypeCode == "REV").ToList();
			// line items are now searched on-demand via Inventory/ItemPickData (no full-catalog preload)
			ViewBag.InvWarehouses = await _context.Warehouses.AsNoTracking().Where(w => w.CompanyID == co && w.IsActive).OrderBy(w => w.Code).ToListAsync();
			return View();
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
			[CrossBuy.Models.AccPerm("post")]
		public async Task<IActionResult> CreateSalesReturn(int customerId, int? originalInvoiceId, DateTime returnDate, string? notes, string? linesJson)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			List<SalesLineInput> lines;
			try { lines = JsonSerializer.Deserialize<List<SalesLineInput>>(linesJson ?? "[]", new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new(); } catch { lines = new(); }
			var (ok, err, _) = await _ar.CreateSalesReturnAsync(co, customerId, originalInvoiceId, returnDate, lines, notes, null);
			TempData[ok ? "AccMsg" : "AccErr"] = ok ? L["The sales return was recorded and a credit note issued"].Value : err;
			return ok ? RedirectToAction(nameof(SalesReturns)) : RedirectToAction(nameof(NewSalesReturn));
		}

		// P3: edit a posted sales return (reuses the New screen → UpdateSalesReturn)
		[SessionValidation][HttpGet]
		[CrossBuy.Models.AccPerm("post")]
		public async Task<IActionResult> EditSalesReturn(int id)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var ret = await _ar.GetSalesReturnAsync(co, id);
			if (ret == null) { TempData["AccErr"] = L["Return not found"].Value; return RedirectToAction(nameof(SalesReturns)); }
			if (ret.Status != "Posted") { TempData["AccErr"] = L["Only posted invoices can be edited"].Value; return RedirectToAction(nameof(SalesReturns)); }
			ViewBag.Customers = await _ar.GetCustomersAsync(co);
			ViewBag.RevenueAccounts = (await _coa.GetFlatAsync(co, postableOnly: true)).Where(a => a.TypeCode == "REV").ToList();
			ViewBag.InvWarehouses = await _context.Warehouses.AsNoTracking().Where(w => w.CompanyID == co && w.IsActive).OrderBy(w => w.Code).ToListAsync();
			var ids = ret.Lines.Where(l => l.ItemId != null).Select(l => l.ItemId!.Value).Distinct().ToList();
			ViewBag.ItemBarcodes = await _context.Items.AsNoTracking().Where(i => i.CompanyID == co && ids.Contains(i.ID)).ToDictionaryAsync(i => i.ID, i => i.Barcode ?? "");
			ViewBag.EditReturn = ret;
			return View("NewSalesReturn", ret);
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[CrossBuy.Models.AccPerm("post")]
		public async Task<IActionResult> UpdateSalesReturn(int id, int customerId, int? originalInvoiceId, DateTime returnDate, string? notes, string? linesJson)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			List<SalesLineInput> lines;
			try { lines = JsonSerializer.Deserialize<List<SalesLineInput>>(linesJson ?? "[]", new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new(); } catch { lines = new(); }
			var (ok, err, _) = await _ar.EditSalesReturnAsync(co, id, customerId, originalInvoiceId, returnDate, lines, notes, null);
			TempData[ok ? "AccMsg" : "AccErr"] = ok ? L["The sales return was updated"].Value : err;
			return ok ? RedirectToAction(nameof(SalesReturns)) : RedirectToAction(nameof(EditSalesReturn), new { id });
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> SalesReturnDetail(int id)
		{
			// The company is RESOLVED, not a constant: the screen below shows the document's own currency,
			// and reading the right row for the wrong company is the failure that produces a right-looking
			// number about somebody else's document.
			var scope = await _company.ResolveAsync();
			if (!scope.Ok) { TempData["AccErr"] = L["You do not have permission to perform this action"].Value; return RedirectToAction(nameof(Index)); }
			var ret = await _ar.GetSalesReturnAsync(scope.CompanyId, id);
			if (ret == null) { TempData["AccErr"] = L["Return not found"].Value; return RedirectToAction(nameof(SalesReturns)); }
			ViewBag.Customer = await _context.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.ID == ret.CustomerId);
			await ReturnDetailFactsAsync(scope.CompanyId, ret.CurrencyId, ret.JournalEntryId, ret.OriginalInvoiceId, isSales: true);
			return View(ret);
		}

		// The three facts BOTH return screens were showing wrong, resolved once.
		//
		//   · THE CURRENCY WAS THE LITERAL "EGP", printed next to the total. On a document in another
		//     currency that is not a missing label, it is a WRONG ONE — and such documents exist (sales
		//     return 4049 is KWD at a rate of 163). The document's own CurrencyId decides.
		//   · "الفاتورة الأصلية #12509" and "قيد يومية #15162" showed ROW IDS. A reader cannot look up an
		//     id: the invoice is known by its number, and the entry by JV-YYYY-NNNNNN.
		private async Task ReturnDetailFactsAsync(
			int companyId, int? currencyId, int? journalEntryId, int? originalInvoiceId, bool isSales)
		{
			// A document with no CurrencyId is not a document with no currency — it is one recorded in the
			// company's FUNCTIONAL currency, which is exactly what the figure beside it is denominated in.
			// Falling back to it is why the label can be trusted; printing nothing would leave the reader
			// guessing, and printing a constant is what was wrong here in the first place.
			var effectiveCurrencyId = currencyId ?? await _currency.GetFunctionalCurrencyIdAsync(companyId, null);
			ViewBag.CurrencyCode = await _context.Currencies.AsNoTracking()
				.Where(c => c.ID == effectiveCurrencyId).Select(c => c.Code).FirstOrDefaultAsync();

			ViewBag.JournalEntryNo = journalEntryId == null ? null
				: await _context.JournalEntries.AsNoTracking()
					.Where(e => e.ID == journalEntryId && e.CompanyID == companyId)
					.Select(e => e.EntryNo).FirstOrDefaultAsync();

			if (originalInvoiceId != null)
				ViewBag.OriginalInvoiceNo = isSales
					? await _context.SalesInvoices.AsNoTracking()
						.Where(i => i.ID == originalInvoiceId && i.CompanyID == companyId)
						.Select(i => i.InvoiceNo).FirstOrDefaultAsync()
					: await _context.PurchaseInvoices.AsNoTracking()
						.Where(i => i.ID == originalInvoiceId && i.CompanyID == companyId)
						.Select(i => i.InvoiceNo).FirstOrDefaultAsync();
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> Receipts()
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			ViewBag.Customers = await _ar.GetCustomersAsync(co);
			ViewBag.CashAccounts = (await _coa.GetFlatAsync(co, postableOnly: true)).Where(a => a.Code.StartsWith("1101")).ToList();
			ViewBag.Branches = await BranchPickAsync(co);
			ViewBag.Currencies = await CurrencyListAsync();
			ViewBag.FunctionalCurrencyId = await FunctionalCurrencyIdAsync(co);
			return View();   // shell; rows via ReceiptsData
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> ReceiptsData(string? q, int page = 1, int pageSize = 25)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var query = _context.Receipts.AsNoTracking().Where(r => r.CompanyID == co);
			var terms = SearchTerms.Parse(q);
			if (terms.Count > 0)
			{
				var pred = PredicateBuilder.AnyTerm<Models.Context.Accounting.Receipt>(terms, PaymentMethodNames.ReceiptTerm);
				if (pred != null) query = query.Where(pred);
			}
			var total = await query.CountAsync();
			if (page < 1) page = 1; if (pageSize < 1) pageSize = 25; else if (pageSize > 200) pageSize = 200;
			var rows = await query.OrderByDescending(r => r.ID).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
			SetPaging(total, page, pageSize);
			return PartialView("_ReceiptRows", rows);
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
			[CrossBuy.Models.AccPerm("pay")]
		[KeepFormOnRefusal]
		public async Task<IActionResult> CreateReceipt(int customerId, DateTime receiptDate, decimal amount, string method, int cashAccountId, string? notes, int? currencyId, decimal? exchangeRate, int? branchId = null)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var functional = await FunctionalCurrencyIdAsync(co);
			if (currencyId.HasValue && currencyId.Value != functional && !await _access.CanAsync("currency-override"))
			{ FormRefusal.Write(TempData, "receipt", "currencyId", L["You do not have permission to issue a document in a currency other than the branch currency"].Value, null); return RedirectToAction(nameof(Receipts)); }
			var th = await ApprovalThresholdAsync(co);
			if (th > 0 && amount >= th && !await IsChiefAsync()) { FormRefusal.Write(TempData, "receipt", "amount", L["The amount ({0:N2}) exceeds the approval threshold — the chief accountant is required", amount].Value, null); return RedirectToAction(nameof(Receipts)); }
			if (await BranchRefusedAsync(co, branchId)) return RedirectToAction(nameof(Receipts));
			var (ok, err) = await _ar.CreateReceiptAsync(co, customerId, receiptDate, amount, method, cashAccountId, notes, null, currencyId, exchangeRate, null, null, branchId);
			if (ok) TempData["AccMsg"] = L["The receipt voucher was recorded and posted"].Value; else RefuseDocument("receipt", err);
			return RedirectToAction(nameof(Receipts));
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> ArAging()
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			return View(await _ar.AgingAsync(co, DateTime.UtcNow));
		}

		// 2.8 customer analytics — profitability / LTV / segment analysis
		[SessionValidation][HttpGet]
		public async Task<IActionResult> CustomerAnalytics()
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			return View(await _ar.GetCustomerAnalyticsAsync(co));
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> CustomerAnalyticsExport()
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var a = await _ar.GetCustomerAnalyticsAsync(co);
			var headers = new[] { L["Customer"].Value, L["Segment"].Value, L["Sales"].Value, L["Collections"].Value, L["Returns"].Value, L["Outstanding"].Value, L["Revenue"].Value, L["Cost"].Value, L["Gross Profit"].Value, L["Margin %"].Value, L["Invoice Count"].Value, L["First Invoice"].Value, L["Last Invoice"].Value, L["Avg Invoice"].Value };
			var rows = a.Rows.Select(x => (IReadOnlyList<object?>)new object?[] { x.Name, x.Segment, x.Invoiced, x.Received, x.Returns, x.Outstanding, x.Revenue, x.Cogs, x.Margin, x.MarginPct, x.InvoiceCount, x.FirstInvoice, x.LastInvoice, x.AvgInvoice });
			var bytes = ExcelExporter.Build(L["Customer Analytics"].Value, headers, rows, L["Customer Analytics — CrossBuy"].Value);
			return File(bytes, ExcelExporter.ContentType, "customer-analytics.xlsx");
		}

		// ---------------- AP: Vendors / Purchase invoices / Payments ----------------
		[SessionValidation][HttpGet]
		public IActionResult Vendors() => View();   // shell; rows loaded via VendorsData

		[SessionValidation][HttpGet]
		public async Task<IActionResult> VendorsData(string? q, bool? active, int page = 1, int pageSize = 25)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedJson();
			var (rows, total) = await _ap.SearchVendorsAsync(co, q, active, page, pageSize);
			var pages = (int)Math.Ceiling(total / (double)(pageSize < 1 ? 25 : pageSize));
			Response.Headers["X-Total"] = total.ToString();
			Response.Headers["X-Page"] = (page < 1 ? 1 : page).ToString();
			Response.Headers["X-Pages"] = Math.Max(1, pages).ToString();
			return PartialView("_VendorRows", rows);
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> VendorsSuggest(string? term)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedJson();
			var list = await _ap.SuggestVendorsAsync(co, term, 10);
			return Json(list.Select(x => new { value = x.value, name = x.name }));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
			[CrossBuy.Models.AccPerm("post")]
		public async Task<IActionResult> SaveVendor(int id, string name, string? nameEn, string? taxRegNo, int? paymentTermsDays,
			string? phone, string? email, string? contactPerson, string? segment, string? address, bool isActive = true)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (ok, err) = await _ap.SaveVendorAsync(co, new Models.Context.Accounting.Vendor
			{
				ID = id, Name = name ?? "", NameEn = nameEn, TaxRegNo = taxRegNo, PaymentTermsDays = paymentTermsDays,
				Phone = phone, Email = email, ContactPerson = contactPerson, Segment = segment, Address = address, IsActive = isActive,
			});
			TempData[ok ? "AccMsg" : "AccErr"] = ok ? (id > 0 ? L["Vendor updated"].Value : L["Vendor added"].Value) : err;
			return RedirectToAction(nameof(Vendors));
		}

		// Inline "quick add" from any document screen's Vendor dropdown → returns {ok,id,name} to append+select.
		// D1 WAVE 1 — CRITICAL (financial master data). A vendor is the payable side of the ledger: creating one
		// silently is how an unauthorized payee enters the system. The right is DERIVED, not invented — `SaveVendor`
		// in this same controller already carries AccPerm("post"), and this creates the same entity, so it takes the
		// same right. ApiPerm, not AccPerm, because this action returns JSON to an inline dropdown: AccPerm would
		// answer a fetch() caller with 302 -> an HTML login page.
		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[CrossBuy.Models.ApiPerm(CrossBuy.Models.ApiPermAttribute.Accounting, "post")]
		public async Task<IActionResult> VendorQuickAdd(string name, string? nameEn, string? taxRegNo)
		{
			if (string.IsNullOrWhiteSpace(name)) return Json(new { ok = false, error = L["Name is required"].Value });
			var scope = await _company.ResolveAsync();
			if (!scope.Ok) return Json(new { ok = false, error = L["You do not have permission to perform this action"].Value });
			// The service refuses when the payables control account is missing, and the reason is the whole
			// point - a bare 500 here would put "something went wrong" in front of a problem that names its
			// own fix. This endpoint already answers {ok,error}, so the refusal travels on its own contract.
			CrossBuy.Models.Context.Accounting.Vendor v;
			try
			{
				v = await _ap.CreateVendorAsync(scope.CompanyId, name.Trim(),
					string.IsNullOrWhiteSpace(nameEn) ? null : nameEn.Trim(),
					string.IsNullOrWhiteSpace(taxRegNo) ? null : taxRegNo.Trim());
			}
			catch (InvalidOperationException ex) { return Json(new { ok = false, error = ex.Message }); }
			var isAr = (HttpContext.Items["Culture"]?.ToString() == "ar");
			return Json(new { ok = true, id = v.ID, name = isAr ? v.Name : (v.NameEn ?? v.Name) });
		}

		// Inline "quick add" for the Customer dropdown on sales document screens → {ok,id,name}.
		// D1 WAVE 1 — CRITICAL (financial master data). Same reasoning as VendorQuickAdd: `SaveCustomer` in this
		// controller carries AccPerm("post") and this creates the same entity. A customer carries a control account
		// and a credit limit, so an unauthorized one is a receivable nobody approved.
		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[CrossBuy.Models.ApiPerm(CrossBuy.Models.ApiPermAttribute.Accounting, "post")]
		public async Task<IActionResult> CustomerQuickAdd(string name, string? nameEn, string? taxRegNo)
		{
			if (string.IsNullOrWhiteSpace(name)) return Json(new { ok = false, error = L["Name is required"].Value });
			var scope = await _company.ResolveAsync();
			if (!scope.Ok) return Json(new { ok = false, error = L["You do not have permission to perform this action"].Value });
			// Same as VendorQuickAdd: the refusal names the missing account, so it must reach the screen.
			CrossBuy.Models.Context.Accounting.Customer c;
			try
			{
				c = await _ar.CreateCustomerAsync(scope.CompanyId, name.Trim(),
					string.IsNullOrWhiteSpace(nameEn) ? null : nameEn.Trim(),
					string.IsNullOrWhiteSpace(taxRegNo) ? null : taxRegNo.Trim(), null);
			}
			catch (InvalidOperationException ex) { return Json(new { ok = false, error = ex.Message }); }
			var isAr = (HttpContext.Items["Culture"]?.ToString() == "ar");
			return Json(new { ok = true, id = c.ID, name = isAr ? c.Name : (c.NameEn ?? c.Name) });
		}

		[SessionValidation][HttpGet]
		public IActionResult PurchaseInvoices() => View();   // shell; rows via PurchaseInvoicesData

		[SessionValidation][HttpGet]
		public async Task<IActionResult> PurchaseInvoicesData(string? q, string? status, int page = 1, int pageSize = 25)
		{
			// CORRECTION-005 — resolved company, and it is the FIRST thing this action does: an
			// unresolved scope returns an empty grid rather than another company's invoices.
			var scope = await _company.ResolveAsync();
			if (!scope.Ok) { SetPaging(0, 1, pageSize); return PartialView("_PurchaseInvoiceRows", System.Array.Empty<Models.Context.Accounting.PurchaseInvoice>()); }

			var query = _context.PurchaseInvoices.AsNoTracking().Where(i => i.CompanyID == scope.CompanyId);
			var terms = SearchTerms.Parse(q);
			if (terms.Count > 0)
			{
				var pred = PredicateBuilder.AnyTerm<Models.Context.Accounting.PurchaseInvoice>(terms, s => i => i.InvoiceNo.Contains(s) || (i.Notes != null && i.Notes.Contains(s)));
				if (pred != null) query = query.Where(pred);
			}
			if (!string.IsNullOrWhiteSpace(status)) query = query.Where(i => i.Status == status);
			var total = await query.CountAsync();
			if (page < 1) page = 1; if (pageSize < 1) pageSize = 25; else if (pageSize > 200) pageSize = 200;
			var rows = await query.OrderByDescending(i => i.ID).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
			SetPaging(total, page, pageSize);
			return PartialView("_PurchaseInvoiceRows", rows);
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> NewPurchaseInvoice()
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			ViewBag.Vendors = await _ap.GetVendorsAsync(co);
			ViewBag.ExpenseAccounts = (await _coa.GetFlatAsync(co, postableOnly: true)).Where(a => a.TypeCode == "EXP" || a.TypeCode == "ASSET").ToList();
			ViewBag.CostCenters = await _costCenters.GetFlatAsync(co);
			// line items are now searched on-demand via Inventory/ItemPickData (no full-catalog preload)
			ViewBag.InvWarehouses = await _context.Warehouses.AsNoTracking().Where(w => w.CompanyID == co && w.IsActive).OrderBy(w => w.Code).ToListAsync();
			// THE SECTIONS AND RACKS INSIDE THOSE WAREHOUSES, so a purchase line can say where the
			// goods were put away. One flat list for every warehouse the user may pick; the editor
			// filters it client-side when the warehouse on a line changes, which beats a round trip
			// per keystroke on a grid where every row has its own warehouse.
			//
			// Scoped through Warehouses, which carries the company filter - BinLocation has no
			// CompanyID of its own, exactly as WarehouseService.GetBinLocationsAsync documents.
			ViewBag.InvBins = await _context.BinLocations.AsNoTracking()
				.Where(b => b.IsActive && b.LocationType != "Bin"
					&& _context.Warehouses.Any(w => w.ID == b.WarehouseId && w.CompanyID == co && w.IsActive))
				.OrderBy(b => b.WarehouseId).ThenBy(b => b.Code).ToListAsync();
			ViewBag.Currencies = await CurrencyListAsync();
			ViewBag.FunctionalCurrencyId = await FunctionalCurrencyIdAsync(co);
			ViewBag.Projects = await PrjSvc.ForPickAsync(co);
			ViewBag.Branches = await BranchPickAsync(co);
			return View();
		}

		// =====================================================================================
		// COPYING LINES OFF AN EARLIER INVOICE FROM THE SAME VENDOR.
		//
		// A purchase invoice to a regular supplier is mostly last month's invoice again. Retyping
		// it is where the wrong item code and the stale price come from, and the information that
		// would prevent both is already in the database - one vendor away.
		//
		// TWO READS, NOT ONE. The list is cheap and is asked for every time the picker opens; the
		// lines are only fetched for the one invoice the reader actually chooses. Returning every
		// invoice WITH its lines would be most of a vendor's purchase history on one click.
		//
		// NOTHING HERE WRITES. Copying is a convenience on an unsaved form: the lines land in the
		// browser, the reader edits them, and the invoice is created by the ordinary post. So
		// these are GETs, and the new invoice goes through CreatePurchaseInvoice exactly as a
		// hand-typed one does - including its authorization.
		// =====================================================================================

		/// Earlier invoices from ONE vendor, newest first. The vendor is part of the question, not
		/// a filter applied afterwards: a picker opened from a vendor must not be able to page
		/// through somebody else's purchases.
		[SessionValidation][HttpGet]
		public async Task<IActionResult> PurchaseInvoicesForVendor(int vendorId, string? q = null, int take = 25)
		{
			var scope = await _company.ResolveAsync();
			if (!scope.Ok || vendorId <= 0) return Json(System.Array.Empty<object>());
			if (take < 1) take = 25; else if (take > 100) take = 100;

			var query = _context.PurchaseInvoices.AsNoTracking()
				.Where(i => i.CompanyID == scope.CompanyId && i.VendorId == vendorId);

			if (!string.IsNullOrWhiteSpace(q))
			{
				var s = q.Trim();
				query = query.Where(i => (i.InvoiceNo != null && i.InvoiceNo.Contains(s))
									  || (i.Notes != null && i.Notes.Contains(s)));
			}

			var rows = await query.OrderByDescending(i => i.InvoiceDate).ThenByDescending(i => i.ID)
				.Take(take)
				.Select(i => new
				{
					id = i.ID,
					no = i.InvoiceNo,
					date = i.InvoiceDate,
					total = i.GrandTotal,
					status = i.Status,
					currencyId = i.CurrencyId,
					// Counted in the database rather than by loading the lines: the picker shows
					// "6 lines" and would otherwise pay for six hundred rows to say so.
					lines = i.Lines.Count(),
				})
				.ToListAsync();

			var codes = (await CurrencyListAsync()).ToDictionary(c => c.ID, c => c.Code);
			return Json(rows.Select(r => new
			{
				r.id, r.no, r.total, r.status, r.lines,
				date = r.date.ToString("yyyy-MM-dd"),
				currency = (r.currencyId != null && codes.ContainsKey(r.currencyId.Value)) ? codes[r.currencyId.Value] : "",
			}));
		}

		/// One invoice's lines, in the exact shape the new-invoice screen's own fillRow() consumes,
		/// so a copied line and an edited line travel the same path and cannot drift apart.
		[SessionValidation][HttpGet]
		public async Task<IActionResult> PurchaseInvoiceLinesForCopy(int id)
		{
			var scope = await _company.ResolveAsync();
			if (!scope.Ok || id <= 0) return Json(new { ok = false, lines = System.Array.Empty<object>() });

			var inv = await _context.PurchaseInvoices.AsNoTracking().Include(i => i.Lines)
				.FirstOrDefaultAsync(i => i.ID == id && i.CompanyID == scope.CompanyId);
			if (inv == null) return Json(new { ok = false, lines = System.Array.Empty<object>() });

			var itemIds = inv.Lines.Where(l => l.ItemId != null).Select(l => l.ItemId!.Value).Distinct().ToList();
			bool ar = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

			// THE ITEM, NOT THE DESCRIPTION, IS WHAT IDENTIFIES A LINE.
			//
			// The picker first showed the line description, on the assumption that it names the
			// thing bought. It often does not: the description is free text an operator may leave
			// blank, or fill with a note, or - seen on real data - with "0". Picking lines off that
			// means picking blind, and the item is the only field that cannot be anything else.
			//
			// THE BARCODE COMES WITH IT. It is how this warehouse's staff say which item they mean;
			// two items can share a name and never a barcode. It travels anyway for the copied row,
			// so showing it costs nothing and settles the ambiguity the name can leave.
			//
			// The description stays, in its own column, because it carries the note that is NOT the
			// item - a size, a project, a delivery reference - and that is worth seeing before
			// copying a line.
			var items = await _context.Items.AsNoTracking()
				.Where(i => i.CompanyID == scope.CompanyId && itemIds.Contains(i.ID))
				.Select(i => new { i.ID, i.Barcode, i.Name, i.NameEn })
				.ToListAsync();
			var barcodes = items.ToDictionary(i => i.ID, i => i.Barcode ?? "");
			var itemNames = items.ToDictionary(i => i.ID, i => ar ? i.Name : DisplayName.Or(i.NameEn, i.Name));

			string ItemNameOf(Models.Context.Accounting.PurchaseInvoiceLine l) =>
				l.ItemId != null && itemNames.TryGetValue(l.ItemId.Value, out var n) ? (n ?? "") : "";

			/// The description as this reader should see it. Returned as stored-but-localized; it is
			/// NOT dressed up with the item name any more - that has its own column now, and folding
			/// the two together made a line with no description look as though it had one.
			string Label(Models.Context.Accounting.PurchaseInvoiceLine l) =>
				ar ? (l.ItemDescription ?? "") : (DisplayName.Or(l.ItemDescriptionEn, l.ItemDescription) ?? "");

			return Json(new
			{
				ok = true,
				no = inv.InvoiceNo,
				date = inv.InvoiceDate.ToString("yyyy-MM-dd"),
				lines = inv.Lines.OrderBy(l => l.LineNo).Select(l => new
				{
					itemId = l.ItemId,
					name = l.ItemDescription,
					wh = l.WarehouseId,
					// THE STORED DESCRIPTION, not the localized one. This value is copied into a
					// field that will be SAVED, so handing an English reader the English twin would
					// quietly replace the Arabic primary on the new invoice. `label` below is the
					// localized one, and it is what the picker shows.
					d = l.ItemDescription,
					q = l.Qty,
					p = l.UnitPrice,
					disc = l.DiscountAmount,
					tax = l.TaxRate,
					acc = l.ExpenseAccountId,
					cc = l.CostCenterId,
					barcode = (l.ItemId != null && barcodes.ContainsKey(l.ItemId.Value)) ? barcodes[l.ItemId.Value] : "",
					itemName = ItemNameOf(l),
					label = Label(l),
					lineTotal = l.LineTotal,
				}).ToList()
			});
		}

		// ---- the same two reads for the SALES side ------------------------------------------
		//
		// A repeat sale to a regular customer is mostly last month's invoice again, exactly as a
		// repeat purchase is. The shape is deliberately identical - same payload field names, same
		// two-step picker - because the two screens' fillRow() already agree on them, and one
		// dialog serving both is one dialog to keep right.
		//
		// WHAT IS NOT THE SAME: a sales line carries a REVENUE account and a unit of measure where
		// a purchase line carries an expense account and a cost centre. `acc` means the account the
		// screen's own save handler reads, so it means a different column here - which is why these
		// are two endpoints rather than one with a flag.

		/// Earlier invoices to ONE customer, newest first.
		[SessionValidation][HttpGet]
		public async Task<IActionResult> SalesInvoicesForCustomer(int customerId, string? q = null, int take = 25)
		{
			var scope = await _company.ResolveAsync();
			if (!scope.Ok || customerId <= 0) return Json(System.Array.Empty<object>());
			if (take < 1) take = 25; else if (take > 100) take = 100;

			var query = _context.SalesInvoices.AsNoTracking()
				.Where(i => i.CompanyID == scope.CompanyId && i.CustomerId == customerId);

			if (!string.IsNullOrWhiteSpace(q))
			{
				var s = q.Trim();
				query = query.Where(i => (i.InvoiceNo != null && i.InvoiceNo.Contains(s))
									  || (i.Notes != null && i.Notes.Contains(s)));
			}

			var rows = await query.OrderByDescending(i => i.InvoiceDate).ThenByDescending(i => i.ID)
				.Take(take)
				.Select(i => new
				{
					id = i.ID,
					no = i.InvoiceNo,
					date = i.InvoiceDate,
					total = i.GrandTotal,
					status = i.Status,
					currencyId = i.CurrencyId,
					lines = i.Lines.Count(),
				})
				.ToListAsync();

			var codes = (await CurrencyListAsync()).ToDictionary(c => c.ID, c => c.Code);
			return Json(rows.Select(r => new
			{
				r.id, r.no, r.total, r.status, r.lines,
				date = r.date.ToString("yyyy-MM-dd"),
				currency = (r.currencyId != null && codes.ContainsKey(r.currencyId.Value)) ? codes[r.currencyId.Value] : "",
			}));
		}

		/// One sales invoice's lines, in the shape the new-invoice screen's own fillRow() consumes.
		[SessionValidation][HttpGet]
		public async Task<IActionResult> SalesInvoiceLinesForCopy(int id)
		{
			var scope = await _company.ResolveAsync();
			if (!scope.Ok || id <= 0) return Json(new { ok = false, lines = System.Array.Empty<object>() });

			var inv = await _context.SalesInvoices.AsNoTracking().Include(i => i.Lines)
				.FirstOrDefaultAsync(i => i.ID == id && i.CompanyID == scope.CompanyId);
			if (inv == null) return Json(new { ok = false, lines = System.Array.Empty<object>() });

			var itemIds = inv.Lines.Where(l => l.ItemId != null).Select(l => l.ItemId!.Value).Distinct().ToList();
			bool ar = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

			var items = await _context.Items.AsNoTracking()
				.Where(i => i.CompanyID == scope.CompanyId && itemIds.Contains(i.ID))
				.Select(i => new { i.ID, i.Barcode, i.Name, i.NameEn })
				.ToListAsync();
			var barcodes = items.ToDictionary(i => i.ID, i => i.Barcode ?? "");
			var itemNames = items.ToDictionary(i => i.ID, i => ar ? i.Name : DisplayName.Or(i.NameEn, i.Name));

			return Json(new
			{
				ok = true,
				no = inv.InvoiceNo,
				date = inv.InvoiceDate.ToString("yyyy-MM-dd"),
				lines = inv.Lines.OrderBy(l => l.LineNo).Select(l => new
				{
					itemId = l.ItemId,
					name = l.ItemDescription,
					wh = l.WarehouseId,
					d = l.ItemDescription,          // stored, because this is what gets SAVED
					q = l.Qty,
					p = l.UnitPrice,
					disc = l.DiscountAmount,
					tax = l.TaxRate,
					acc = l.RevenueAccountId,       // the sales screen's `.acc` is the revenue account
					uom = l.UoMId,
					barcode = (l.ItemId != null && barcodes.ContainsKey(l.ItemId.Value)) ? barcodes[l.ItemId.Value] : "",
					itemName = l.ItemId != null && itemNames.TryGetValue(l.ItemId.Value, out var n) ? (n ?? "") : "",
					label = ar ? (l.ItemDescription ?? "") : (DisplayName.Or(l.ItemDescriptionEn, l.ItemDescription) ?? ""),
					lineTotal = l.LineTotal,
				}).ToList()
			});
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
			[CrossBuy.Models.AccPerm("post")]
		[KeepFormOnRefusal]
		public async Task<IActionResult> CreatePurchaseInvoice(int vendorId, DateTime invoiceDate, string? notes, string? linesJson, int? currencyId, decimal? exchangeRate, int? projectId,
			string? vendorInvoiceNo = null, string? aiPictureToken = null, string? aiLinesJson = null, int? branchId = null)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			List<PurchaseLineInput> lines;
			try { lines = JsonSerializer.Deserialize<List<PurchaseLineInput>>(linesJson ?? "[]", new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new(); } catch { lines = new(); }
			// currency-override guard: issuing a document in a non-functional currency needs the permission
			var functional = await FunctionalCurrencyIdAsync(co);
			if (currencyId.HasValue && currencyId.Value != functional && !await _access.CanAsync("currency-override"))
			{ FormRefusal.Write(TempData, "purchase", "currencyId", L["You do not have permission to issue a document in a currency other than the branch currency"].Value, null); return RedirectToAction(nameof(NewPurchaseInvoice)); }
			// THE SAME SUPPLIER INVOICE TWICE IS REFUSED (the form already says so under its field; this is the
			// server's own check, for a form that skipped it).
			var memory = HttpContext.RequestServices.GetService(typeof(CrossBuy.BL.Platform.Ai.InvoiceReadingMemory)) as CrossBuy.BL.Platform.Ai.InvoiceReadingMemory;
			if (memory != null && await memory.FindDuplicateAsync(co, vendorId, vendorInvoiceNo) is { } dup)
			{
				// sg58: under the supplier's invoice number, the earlier invoice's number and date isolated (the date invariant)
				FormRefusal.Write(TempData, "purchase", "vendorInvoiceNo", L["This supplier invoice is already recorded as {0} on {1}",
					"\u2066" + dup.InvoiceNo + "\u2069", "\u2066" + dup.InvoiceDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + "\u2069"].Value, null);
				return RedirectToAction(nameof(NewPurchaseInvoice));
			}
			if (await BranchRefusedAsync(co, branchId)) return RedirectToAction(nameof(NewPurchaseInvoice));
			var (ok, err, created) = await _ap.CreatePurchaseInvoiceAsync(co, vendorId, invoiceDate, lines, notes, null, currencyId, exchangeRate, projectId, branchId);
			if (ok && created != null && memory != null)
				await AfterReadInvoiceSavedAsync(memory, co, created, vendorId, vendorInvoiceNo, aiPictureToken, aiLinesJson);
			if (ok) TempData["AccMsg"] = L["The purchase invoice was recorded and posted"].Value; else RefuseDocument("purchase", err);
			return ok ? RedirectToAction(nameof(PurchaseInvoices)) : RedirectToAction(nameof(NewPurchaseInvoice));
		}

		// AFTER A PURCHASE INVOICE IS RECORDED: the supplier's own number, the photographed original attached to
		// it, and what the invoice reader learns from the items the person kept. The invoice is already posted
		// and committed - none of these may undo it, so a failure here is logged and the invoice stands.
		private async Task AfterReadInvoiceSavedAsync(CrossBuy.BL.Platform.Ai.InvoiceReadingMemory memory, int co,
			CrossBuy.Models.Context.Accounting.PurchaseInvoice created, int vendorId, string? vendorInvoiceNo, string? aiPictureToken, string? aiLinesJson)
		{
			try
			{
				await memory.SetVendorInvoiceNoAsync(co, created.ID, vendorInvoiceNo);
				var emp = _access.CurrentEmployeeId() ?? 0;
				if (emp > 0 && !string.IsNullOrWhiteSpace(aiPictureToken))
					await memory.AttachAsync(co, emp, aiPictureToken, created.ID, created.InvoiceNo);
				if (!string.IsNullOrWhiteSpace(aiLinesJson))
				{
					var choices = JsonSerializer.Deserialize<List<CrossBuy.BL.Platform.Ai.ReadLineChoice>>(aiLinesJson,
						new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
					await memory.RememberAsync(co, emp, vendorId, choices, DateTime.UtcNow);
				}
			}
			catch (Exception e)
			{
				if (HttpContext.RequestServices.GetService(typeof(Microsoft.Extensions.Logging.ILogger<AccountingController>)) is Microsoft.Extensions.Logging.ILogger log)
					Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(log, e, "After-save steps of a read invoice failed for invoice {Id}", created.ID);
			}
		}

		// ===== HM-16: vendor-invoice ↔ goods-receipt matching (1:1, minimal). Lists a vendor's OPEN goods receipts
		// (Posted, not yet invoiced) and turns a chosen one into a purchase invoice that CLEARS its GRNI (Dr GRNI / Cr AP,
		// no second stock movement). Price/tax variance is NOT supported here — the invoice value must equal the received
		// value, else the match is REJECTED. The invoice is booked in the branch functional currency (GRNI is a functional
		// balance), so the receipt's functional line costs pass straight through with no re-conversion.
		[SessionValidation][HttpGet]
		public async Task<IActionResult> MatchReceipts(int? vendorId)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			ViewBag.Vendors = await _ap.GetVendorsAsync(co);
			ViewBag.SelVendor = vendorId;
			if (vendorId is int vid)
				ViewBag.OpenReceipts = await _context.GoodsReceipts.AsNoTracking()
					.Where(g => g.CompanyID == co && g.Status == "Posted" && g.InvoiceId == null && g.VendorId == vid)
					.OrderByDescending(g => g.ID).ToListAsync();
			return View();
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[CrossBuy.Models.AccPerm("post")]
		public async Task<IActionResult> CreateInvoiceFromReceipt(int goodsReceiptId, DateTime invoiceDate, decimal invoiceAmount)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			// thin: all validation (posted / open / vendor / value-guard), line-building and set-once live in the service.
			var vendorForReturn = await _context.GoodsReceipts.AsNoTracking().Where(g => g.ID == goodsReceiptId && g.CompanyID == co).Select(g => g.VendorId).FirstOrDefaultAsync();
			var (ok, err, _) = await _ap.MatchGoodsReceiptToInvoiceAsync(co, goodsReceiptId, invoiceDate, invoiceAmount, null);
			TempData[ok ? "AccMsg" : "AccErr"] = ok ? L["The vendor invoice was matched to the goods receipt and GRNI was cleared"].Value : err;
			return ok ? RedirectToAction(nameof(PurchaseInvoices)) : RedirectToAction(nameof(MatchReceipts), new { vendorId = vendorForReturn });
		}

		// P3: edit a posted purchase invoice (reuses the New screen → UpdatePurchaseInvoice)
		[SessionValidation][HttpGet]
		[CrossBuy.Models.AccPerm("post")]
		public async Task<IActionResult> EditPurchaseInvoice(int id)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var inv = await _context.PurchaseInvoices.AsNoTracking().Include(i => i.Lines)
				.FirstOrDefaultAsync(i => i.ID == id && i.CompanyID == co);
			if (inv == null) return NotFound();
			if (inv.Status != "Posted") { TempData["AccErr"] = L["Only posted invoices can be edited"].Value; return RedirectToAction(nameof(PurchaseInvoices)); }
			// Same as the sales side: say WHICH payment, not just that there is one.
			var blockingPayments = await (from a in _context.PaymentAllocations.AsNoTracking()
										   join pm in _context.Payments.AsNoTracking() on a.PaymentId equals pm.ID
										   where a.CompanyID == co && a.PurchaseInvoiceId == id
										   select new { pm.PaymentNo, a.ForeignAmount }).ToListAsync();
			if (blockingPayments.Count > 0)
			{
				var named = string.Join(", ", blockingPayments.Take(2).Select(x => $"{x.PaymentNo} ({x.ForeignAmount:N2})"));
				if (blockingPayments.Count > 2) named += L[" and {0} more", blockingPayments.Count - 2].Value;
				TempData["AccErr"] = L["Cannot edit {0}: payment {1} is allocated to it. Unallocate it from Payments first.",
					inv.InvoiceNo, named].Value;
				return RedirectToAction(nameof(PurchaseInvoices));
			}
			ViewBag.Vendors = await _ap.GetVendorsAsync(co);
			ViewBag.ExpenseAccounts = (await _coa.GetFlatAsync(co, postableOnly: true)).Where(a => a.TypeCode == "EXP" || a.TypeCode == "ASSET").ToList();
			ViewBag.CostCenters = await _costCenters.GetFlatAsync(co);
			ViewBag.InvWarehouses = await _context.Warehouses.AsNoTracking().Where(w => w.CompanyID == co && w.IsActive).OrderBy(w => w.Code).ToListAsync();
			// THE SECTIONS AND RACKS INSIDE THOSE WAREHOUSES, so a purchase line can say where the
			// goods were put away. One flat list for every warehouse the user may pick; the editor
			// filters it client-side when the warehouse on a line changes, which beats a round trip
			// per keystroke on a grid where every row has its own warehouse.
			//
			// Scoped through Warehouses, which carries the company filter - BinLocation has no
			// CompanyID of its own, exactly as WarehouseService.GetBinLocationsAsync documents.
			ViewBag.InvBins = await _context.BinLocations.AsNoTracking()
				.Where(b => b.IsActive && b.LocationType != "Bin"
					&& _context.Warehouses.Any(w => w.ID == b.WarehouseId && w.CompanyID == co && w.IsActive))
				.OrderBy(b => b.WarehouseId).ThenBy(b => b.Code).ToListAsync();
			ViewBag.Currencies = await CurrencyListAsync();
			ViewBag.FunctionalCurrencyId = await FunctionalCurrencyIdAsync(co);
			ViewBag.Projects = await PrjSvc.ForPickAsync(co);
			ViewBag.Branches = await BranchPickAsync(co);
			var plIds = inv.Lines.Where(l => l.ItemId != null).Select(l => l.ItemId!.Value).Distinct().ToList();
			ViewBag.ItemBarcodes = await _context.Items.AsNoTracking().Where(i => i.CompanyID == co && plIds.Contains(i.ID)).ToDictionaryAsync(i => i.ID, i => i.Barcode ?? "");
			ViewBag.EditInvoice = inv;
			return View("NewPurchaseInvoice", inv);
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[CrossBuy.Models.AccPerm("post")]
		[KeepFormOnRefusal]
		public async Task<IActionResult> UpdatePurchaseInvoice(int id, int vendorId, DateTime invoiceDate, string? notes, string? linesJson, int? currencyId, decimal? exchangeRate, int? projectId, int? branchId = null)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			List<PurchaseLineInput> lines;
			try { lines = JsonSerializer.Deserialize<List<PurchaseLineInput>>(linesJson ?? "[]", new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new(); } catch { lines = new(); }
			var functional = await FunctionalCurrencyIdAsync(co);
			if (currencyId.HasValue && currencyId.Value != functional && !await _access.CanAsync("currency-override"))
			{ FormRefusal.Write(TempData, "purchase", "currencyId", L["You do not have permission to issue a document in a currency other than the branch currency"].Value, null); return RedirectToAction(nameof(EditPurchaseInvoice), new { id }); }
			if (await BranchRefusedAsync(co, branchId)) return RedirectToAction(nameof(EditPurchaseInvoice), new { id });
			var (ok, err, _) = await _ap.EditPurchaseInvoiceAsync(co, id, vendorId, invoiceDate, lines, notes, null, currencyId, exchangeRate, projectId, branchId);
			if (ok) TempData["AccMsg"] = L["The purchase invoice was updated"].Value; else RefuseDocument("purchase", err);
			return ok ? RedirectToAction(nameof(PurchaseInvoices)) : RedirectToAction(nameof(EditPurchaseInvoice), new { id });
		}

		// ---------------- Purchase returns / debit notes (P3-3b) ----------------
		[SessionValidation][HttpGet]
		public async Task<IActionResult> PurchaseReturns()
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			ViewBag.Vendors = await _ap.GetVendorsAsync(co);
			return View(await _ap.GetPurchaseReturnsAsync(co));
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> NewPurchaseReturn()
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			ViewBag.Vendors = await _ap.GetVendorsAsync(co);
			// line items are now searched on-demand via Inventory/ItemPickData (no full-catalog preload)
			ViewBag.InvWarehouses = await _context.Warehouses.AsNoTracking().Where(w => w.CompanyID == co && w.IsActive).OrderBy(w => w.Code).ToListAsync();
			return View();
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
			[CrossBuy.Models.AccPerm("post")]
		[KeepFormOnRefusal]
		public async Task<IActionResult> CreatePurchaseReturn(int vendorId, int? originalInvoiceId, DateTime returnDate, string? notes, string? linesJson)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			List<PurchaseLineInput> lines;
			try { lines = JsonSerializer.Deserialize<List<PurchaseLineInput>>(linesJson ?? "[]", new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new(); } catch { lines = new(); }
			// Gaps §13 0.2: a purchase return is always against an invoice of this supplier (its cap, and its cost when the
			// company chose invoice cost, come from it).
			if (originalInvoiceId == null) { FormRefusal.Write(TempData, "return", "originalInvoiceId", L["Choose the original invoice"].Value, null); return RedirectToAction(nameof(NewPurchaseReturn)); }
			var (ok, err, _) = await _ap.CreatePurchaseReturnAsync(co, vendorId, originalInvoiceId, returnDate, lines, notes, null);
			if (ok) TempData["AccMsg"] = L["The purchase return was recorded and a debit note issued"].Value; else RefuseDocument("return", err);
			return ok ? RedirectToAction(nameof(PurchaseReturns)) : RedirectToAction(nameof(NewPurchaseReturn));
		}

		// P3: edit a posted purchase return (reuses the New screen → UpdatePurchaseReturn)
		[SessionValidation][HttpGet]
		[CrossBuy.Models.AccPerm("post")]
		public async Task<IActionResult> EditPurchaseReturn(int id)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var ret = await _ap.GetPurchaseReturnAsync(co, id);
			if (ret == null) { TempData["AccErr"] = L["Return not found"].Value; return RedirectToAction(nameof(PurchaseReturns)); }
			if (ret.Status != "Posted") { TempData["AccErr"] = L["Only posted invoices can be edited"].Value; return RedirectToAction(nameof(PurchaseReturns)); }
			ViewBag.Vendors = await _ap.GetVendorsAsync(co);
			ViewBag.InvWarehouses = await _context.Warehouses.AsNoTracking().Where(w => w.CompanyID == co && w.IsActive).OrderBy(w => w.Code).ToListAsync();
			var ids = ret.Lines.Where(l => l.ItemId != 0).Select(l => l.ItemId).Distinct().ToList();
			ViewBag.ItemBarcodes = await _context.Items.AsNoTracking().Where(i => i.CompanyID == co && ids.Contains(i.ID)).ToDictionaryAsync(i => i.ID, i => i.Barcode ?? "");
			ViewBag.EditReturn = ret;
			return View("NewPurchaseReturn", ret);
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[CrossBuy.Models.AccPerm("post")]
		[KeepFormOnRefusal]
		public async Task<IActionResult> UpdatePurchaseReturn(int id, int vendorId, int? originalInvoiceId, DateTime returnDate, string? notes, string? linesJson)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			List<PurchaseLineInput> lines;
			try { lines = JsonSerializer.Deserialize<List<PurchaseLineInput>>(linesJson ?? "[]", new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new(); } catch { lines = new(); }
			if (originalInvoiceId == null) { FormRefusal.Write(TempData, "return", "originalInvoiceId", L["Choose the original invoice"].Value, null); return RedirectToAction(nameof(EditPurchaseReturn), new { id }); }
			var (ok, err, _) = await _ap.EditPurchaseReturnAsync(co, id, vendorId, originalInvoiceId, returnDate, lines, notes, null);
			if (ok) TempData["AccMsg"] = L["The purchase return was updated"].Value; else RefuseDocument("return", err);
			return ok ? RedirectToAction(nameof(PurchaseReturns)) : RedirectToAction(nameof(EditPurchaseReturn), new { id });
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> PurchaseReturnDetail(int id)
		{
			var scope = await _company.ResolveAsync();
			if (!scope.Ok) { TempData["AccErr"] = L["You do not have permission to perform this action"].Value; return RedirectToAction(nameof(Index)); }
			var ret = await _ap.GetPurchaseReturnAsync(scope.CompanyId, id);
			if (ret == null) { TempData["AccErr"] = L["Return not found"].Value; return RedirectToAction(nameof(PurchaseReturns)); }
			ViewBag.Vendor = await _context.Vendors.AsNoTracking().FirstOrDefaultAsync(v => v.ID == ret.VendorId);
			await ReturnDetailFactsAsync(scope.CompanyId, ret.CurrencyId, ret.JournalEntryId, ret.OriginalInvoiceId, isSales: false);
			var retIsEn = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "ar";
			var retItemIds = ret.Lines.Where(l => l.ItemId > 0).Select(l => l.ItemId).Distinct().ToList();
			ViewBag.ItemNames = await _context.Items.AsNoTracking().Where(i => retItemIds.Contains(i.ID))
				.ToDictionaryAsync(i => i.ID, i => retIsEn ? (string.IsNullOrEmpty(i.NameEn) ? i.Name : i.NameEn) : i.Name);
			return View(ret);
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> Payments()
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			ViewBag.Vendors = await _ap.GetVendorsAsync(co);
			ViewBag.CashAccounts = (await _coa.GetFlatAsync(co, postableOnly: true)).Where(a => a.Code.StartsWith("1101")).ToList();
			ViewBag.Branches = await BranchPickAsync(co);
			ViewBag.WhtCodes = (await _tax.GetCodesAsync(co)).Where(c => c.Kind == "WHT" && c.IsActive).ToList();
			ViewBag.Currencies = await CurrencyListAsync();
			ViewBag.FunctionalCurrencyId = await FunctionalCurrencyIdAsync(co);
			return View();   // shell; rows via PaymentsData
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> PaymentsData(string? q, int page = 1, int pageSize = 25)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var query = _context.Payments.AsNoTracking().Where(p => p.CompanyID == co);
			var terms = SearchTerms.Parse(q);
			if (terms.Count > 0)
			{
				var pred = PredicateBuilder.AnyTerm<Models.Context.Accounting.Payment>(terms, PaymentMethodNames.PaymentTerm);
				if (pred != null) query = query.Where(pred);
			}
			var total = await query.CountAsync();
			if (page < 1) page = 1; if (pageSize < 1) pageSize = 25; else if (pageSize > 200) pageSize = 200;
			var rows = await query.OrderByDescending(p => p.ID).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
			SetPaging(total, page, pageSize);
			return PartialView("_PaymentRows", rows);
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
			[CrossBuy.Models.AccPerm("pay")]
		[KeepFormOnRefusal]
		public async Task<IActionResult> CreatePayment(int vendorId, DateTime paymentDate, decimal amount, string method, int cashAccountId, string? notes, decimal whtRate = 0, int? currencyId = null, decimal? exchangeRate = null, int? branchId = null)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var functional = await FunctionalCurrencyIdAsync(co);
			if (currencyId.HasValue && currencyId.Value != functional && !await _access.CanAsync("currency-override"))
			{ FormRefusal.Write(TempData, "payment", "currencyId", L["You do not have permission to issue a document in a currency other than the branch currency"].Value, null); return RedirectToAction(nameof(Payments)); }
			var th = await ApprovalThresholdAsync(co);
			if (th > 0 && amount >= th && !await IsChiefAsync()) { FormRefusal.Write(TempData, "payment", "amount", L["The amount ({0:N2}) exceeds the approval threshold — the chief accountant is required", amount].Value, null); return RedirectToAction(nameof(Payments)); }
			if (await BranchRefusedAsync(co, branchId)) return RedirectToAction(nameof(Payments));
			var (ok, err) = await _ap.CreatePaymentAsync(co, vendorId, paymentDate, amount, method, cashAccountId, notes, null, whtRate, currencyId, exchangeRate, null, branchId);
			if (ok) TempData["AccMsg"] = L["The payment voucher was recorded and posted"].Value; else RefuseDocument("payment", err);
			return RedirectToAction(nameof(Payments));
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> ApAging()
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			return View(await _ap.AgingAsync(co, DateTime.UtcNow));
		}

		// ---------------- Banks / Cash boxes / Transfers / Reconciliation ----------------
		[SessionValidation][HttpGet]
		public async Task<IActionResult> BankAccounts()
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			ViewBag.CashAccounts = await CashAccountsAsync(co);
			ViewBag.Currencies = await CurrencyListAsync();
			ViewBag.FunctionalCurrencyId = await FunctionalCurrencyIdAsync(co);
			return View(await _banks.GetBankAccountsAsync(co));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
			[CrossBuy.Models.AccPerm("manage")]
		public async Task<IActionResult> CreateBankAccount(string bankName, string? bankNameEn, string? accountNumber, string? iban, int glAccountId, decimal openingBalance, int? currencyId, decimal? foreignBalance)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			// sg58: red under the field that is missing, in the reopened dialog, with what was typed
			if (string.IsNullOrWhiteSpace(bankName) || glAccountId == 0)
				FormRefusal.Write(TempData, "bank", string.IsNullOrWhiteSpace(bankName) ? "bankName" : "glAccountId", L["The bank name and ledger account are required"].Value,
					new { bankName, bankNameEn, accountNumber, iban, glAccountId = glAccountId.ToString(), openingBalance = openingBalance.ToString(System.Globalization.CultureInfo.InvariantCulture),
						currencyId = currencyId?.ToString(), foreignBalance = foreignBalance?.ToString(System.Globalization.CultureInfo.InvariantCulture) });
			else { await _banks.CreateBankAccountAsync(co, bankName, bankNameEn, accountNumber, iban, glAccountId, openingBalance, currencyId, foreignBalance); TempData["AccMsg"] = L["Bank account added"].Value; }
			return RedirectToAction(nameof(BankAccounts));
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> CashBoxes()
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			ViewBag.CashAccounts = await CashAccountsAsync(co);
			// GAPS §19: who holds each box (a sales rep collects into the box in their custody).
			ViewBag.Employees = (await _context.Employee.AsNoTracking().Where(e => e.EmpCompanyID == co && e.IsActive)
				.Select(e => new { e.ID, e.FullName, e.FullNameEn, e.ProfileImage }).ToListAsync())
				.Select(e => (e.ID, Name: EmployeeNames.Of(e.FullName, e.FullNameEn, e.ID), Photo: e.ProfileImage)).OrderBy(e => e.Name).ToList();
			return View(await _banks.GetCashBoxesAsync(co));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
			[CrossBuy.Models.AccPerm("manage")]
		public async Task<IActionResult> CreateCashBox(string name, string? nameEn, int glAccountId, int? custodianEmployeeId)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			// sg58: red under the field that is refused, in the reopened dialog, with what was typed
			var typedBox = new { name, nameEn, glAccountId = glAccountId.ToString(), custodianEmployeeId = custodianEmployeeId?.ToString() ?? "" };
			if (string.IsNullOrWhiteSpace(name) || glAccountId == 0)
				FormRefusal.Write(TempData, "cashbox", string.IsNullOrWhiteSpace(name) ? "name" : "glAccountId", L["The name and ledger account are required"].Value, typedBox);
			else if (!await new RepCashHandoverService(_context).IsEligibleCustodianAsync(co, custodianEmployeeId))
				FormRefusal.Write(TempData, "cashbox", "custodianEmployeeId", L[RepCashHandoverService.CustodianNotEmployee].Value, typedBox);
			else { await _banks.CreateCashBoxAsync(co, name, nameEn, glAccountId, custodianEmployeeId); TempData["AccMsg"] = L["Cash box added"].Value; }
			return RedirectToAction(nameof(CashBoxes));
		}

		// GAPS §19: give a cash box to an employee (a sales rep's custody), or take it back. Only an empty box changes
		// hands. A refusal comes back in red under the custodian field when the box's window reopens.
		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
			[CrossBuy.Models.AccPerm("manage")]
		public async Task<IActionResult> SetCashBoxCustodian(int id, int? custodianEmployeeId, [FromServices] MoneyFormat fmt)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await new RepCashHandoverService(_context).SetCustodianAsync(co, id, custodianEmployeeId is > 0 ? custodianEmployeeId : null);
			if (refusal == null) TempData["AccMsg"] = L["The custodian was saved"].Value;
			else await RefuseAsync("custodian", new FieldRefusal("custodianEmployeeId", refusal.Message, refusal.Args),
				new { id = id.ToString(), custodianEmployeeId = custodianEmployeeId?.ToString() ?? "" }, fmt);
			return RedirectToAction(nameof(CashBoxes));
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> Transfer()
		{
			// This action never named the constant itself — it reached company 1 indirectly, through
			// CashAccountsAsync(). Resolving here is what makes the helper's new parameter honest.
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			ViewBag.CashAccounts = await CashAccountsAsync(co);
			return View();
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
			[CrossBuy.Models.AccPerm("pay")]
		public async Task<IActionResult> DoTransfer(int fromGlAccountId, int toGlAccountId, decimal amount, DateTime date, string? notes)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (ok, err) = await _banks.TransferAsync(co, fromGlAccountId, toGlAccountId, amount, date, notes, null);
			TempData[ok ? "AccMsg" : "AccErr"] = ok ? L["The transfer was made and posted"].Value : err;
			return RedirectToAction(nameof(Transfer));
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> Reconcile(int? bankAccountId, DateTime? statementDate)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			ViewBag.Banks = await _banks.GetBankAccountsAsync(co);
			ViewBag.BankAccountId = bankAccountId;
			ViewBag.StatementDate = statementDate;
			if (bankAccountId.HasValue)
			{
				var (bank, book, lines) = await _banks.GetReconciliationViewAsync(co, bankAccountId.Value, statementDate ?? DateTime.UtcNow);
				ViewBag.Bank = bank; ViewBag.BookBalance = book;
				return View(lines);
			}
			return View(new List<ReconLine>());
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
			[CrossBuy.Models.AccPerm("manage")]
		public async Task<IActionResult> DoReconcile(int bankAccountId, DateTime statementDate, decimal statementBalance, List<int>? clearedLineIds)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (ok, err, _) = await _banks.ReconcileAsync(co, bankAccountId, statementDate, statementBalance, clearedLineIds ?? new());
			TempData[ok ? "AccMsg" : "AccErr"] = ok ? L["The bank reconciliation was saved"].Value : err;
			return RedirectToAction(nameof(Reconciliations));
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> Reconciliations()
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			return View(await _banks.GetReconciliationsAsync(co));
		}

		// كشف حساب — Account ledger (drill-down)
		[SessionValidation]
		[HttpGet]
		public async Task<IActionResult> Ledger(int accountId, DateTime? from, DateTime? to)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var st = await _gl.AccountStatementAsync(co, accountId, from, to);
			if (st == null) return RedirectToAction(nameof(TrialBalance));
			ViewBag.From = from; ViewBag.To = to;
			return View(st);
		}

		// ===== Phase 6: Fixed Assets & Depreciation =====

		[SessionValidation][HttpGet]
		public async Task<IActionResult> FixedAssets(string? q, string? status, int page = 1)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			const int size = 25;
			var all = await _assets.GetAssetsAsync(co);
			var term = (q ?? "").Trim();
			IEnumerable<CrossBuy.Models.Context.Accounting.FixedAsset> shown = all;
			if (term.Length > 0) shown = shown.Where(a => (a.AssetNo ?? "").Contains(term, StringComparison.OrdinalIgnoreCase) || (a.Name ?? "").Contains(term, StringComparison.OrdinalIgnoreCase) || (a.NameEn ?? "").Contains(term, StringComparison.OrdinalIgnoreCase));
			if (!string.IsNullOrEmpty(status)) shown = shown.Where(a => a.Status == status);
			var list = shown.ToList();
			var p = Math.Max(1, page);
			ViewBag.Q = q; ViewBag.Status = status; ViewBag.Page = p; ViewBag.PageSize = size; ViewBag.Total = list.Count;
			ViewBag.CanPost = await _access.CanAsync("post");
			ViewBag.Categories = await _assets.GetCategoriesAsync(co);
			ViewBag.CostCenters = await _costCenters.GetFlatAsync(co);
			ViewBag.FundingAccounts = (await _coa.GetFlatAsync(co, postableOnly: true))
				.Where(a => a.Code.StartsWith("1101") || a.TypeCode == "LIAB").ToList();
			ViewBag.Branches = await _assets.BranchesAsync(co);
			return View(list.Skip((p - 1) * size).Take(size).ToList());
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
			[CrossBuy.Models.AccPerm("post")]
		public async Task<IActionResult> CreateFixedAsset(string name, string? nameEn, int? categoryId, DateTime acquisitionDate,
			decimal cost, decimal salvageValue, int usefulLifeMonths, int? costCenterId, int fundingAccountId, string? notes,
			string? method, decimal? decliningFactor, decimal? totalUnits, int? branchId, [FromServices] MoneyFormat fmt)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var input = new FixedAssetInput
			{
				Name = name ?? "", NameEn = nameEn, CategoryId = categoryId, AcquisitionDate = acquisitionDate, Cost = cost,
				SalvageValue = salvageValue, UsefulLifeMonths = usefulLifeMonths, CostCenterId = costCenterId,
				FundingAccountId = fundingAccountId, Notes = notes,
				Method = method, DecliningFactor = decliningFactor, TotalUnits = totalUnits, BranchId = branchId,
			};
			var typed = new { name, nameEn, categoryId, acquisitionDate = acquisitionDate == default ? "" : acquisitionDate.ToString("yyyy-MM-dd"), cost, salvageValue, usefulLifeMonths, costCenterId, fundingAccountId, notes, method, decliningFactor, totalUnits, branchId };
			// the same method defaulting and checks the service runs, so the refusal lands under its field
			var cat = categoryId.HasValue ? (await _assets.GetCategoriesAsync(co)).FirstOrDefault(c => c.ID == categoryId) : null;
			DepreciationSchedule.ResolveMethod(input, cat);
			var refusal = DepreciationSchedule.CheckAsset(input);
			if (refusal != null) { await RefuseAsync("asset", refusal, typed, fmt); return RedirectToAction(nameof(FixedAssets)); }
			var (ok, err, _) = await _assets.CreateAssetAsync(co, input, _access.CurrentEmployeeId());
			if (ok) TempData["AccMsg"] = L["The asset was recorded and its acquisition entry posted"].Value;
			else await RefuseAsync("asset", new FieldRefusal("", err ?? ""), typed, fmt);
			return RedirectToAction(nameof(FixedAssets));
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> FixedAssetDetail(int id)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var asset = await _assets.GetAssetAsync(co, id);
			if (asset == null) return RedirectToAction(nameof(FixedAssets));
			ViewBag.History = await _assets.GetAssetHistoryAsync(id);
			ViewBag.Monthly = _assets.MonthlyDepreciation(asset);
			ViewBag.CashAccounts = await CashAccountsAsync(co);
			// item 16: remeasurement, transfer and units of production
			ViewBag.Category = asset.CategoryId.HasValue ? (await _assets.GetCategoriesAsync(co)).FirstOrDefault(c => c.ID == asset.CategoryId) : null;
			ViewBag.Adjustments = await _assets.GetAdjustmentsAsync(co, id);
			ViewBag.Usages = asset.DepreciationMethod == FixedAssetMethods.UnitsOfProduction ? await _assets.GetUsagesAsync(co, id) : new List<CrossBuy.Models.Context.Accounting.FixedAssetUsage>();
			ViewBag.CostCenters = await _costCenters.GetFlatAsync(co);
			ViewBag.Branches = await _assets.BranchesAsync(co);
			ViewBag.CanManage = await _access.CanAsync("manage");
			ViewBag.CanPost = await _access.CanAsync("post");
			ViewBag.MaintSchedules = await MntSvc.GetSchedulesAsync(co, id);   // asset maintenance
			ViewBag.MaintRecords = await MntSvc.GetRecordsAsync(co, id);
			ViewBag.ChangeLog = await AccountingChangeLog.ForRecordAsync(_context, co, nameof(CrossBuy.Models.Context.Accounting.FixedAsset), id);   // item 21
			ViewBag.Projects = await PrjSvc.ForPickAsync(co);
			return View(asset);
		}

		// ===== Asset scheduled maintenance =====
		private CrossBuy.BL.IMaintenanceService MntSvc => (HttpContext.RequestServices.GetService(typeof(CrossBuy.BL.IMaintenanceService)) as CrossBuy.BL.IMaintenanceService)!;

		[SessionValidation][HttpPost][ValidateAntiForgeryToken][CrossBuy.Models.AccPerm("manage")]
		public async Task<IActionResult> SaveMaintenanceSchedule(int id, int assetId, string title, string? titleEn, string type, int intervalMonths, DateTime nextDueDate, decimal? estimatedCost, bool isActive)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (ok, err, _) = await MntSvc.SaveScheduleAsync(new CrossBuy.Models.Context.Accounting.MaintenanceSchedule { ID = id, CompanyID = co, AssetId = assetId, Title = title ?? "", TitleEn = titleEn, Type = type, IntervalMonths = intervalMonths, NextDueDate = nextDueDate, EstimatedCost = estimatedCost, IsActive = isActive });
			TempData[ok ? "AccMsg" : "AccErr"] = ok ? L["The maintenance schedule was saved"].Value : err;
			return RedirectToAction(nameof(FixedAssetDetail), new { id = assetId });
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken][CrossBuy.Models.AccPerm("manage")]
		public async Task<IActionResult> DeleteMaintenanceSchedule(int id, int assetId)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			await MntSvc.DeleteScheduleAsync(co, id);
			TempData["AccMsg"] = L["Schedule deleted"].Value;
			return RedirectToAction(nameof(FixedAssetDetail), new { id = assetId });
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken][CrossBuy.Models.AccPerm("post")]
		public async Task<IActionResult> LogMaintenance(int assetId, int? scheduleId, DateTime date, string? description, decimal cost, string? vendor, int? payFromGlAccountId, int? projectId)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (ok, err) = await MntSvc.LogMaintenanceAsync(co, assetId, scheduleId, date, description, cost, vendor, payFromGlAccountId, projectId, null);
			TempData[ok ? "AccMsg" : "AccErr"] = ok ? (payFromGlAccountId.HasValue && cost > 0 ? L["Maintenance logged and the journal entry posted"].Value : L["Maintenance logged"].Value) : err;
			return RedirectToAction(nameof(FixedAssetDetail), new { id = assetId });
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> MaintenanceDue(int days = 30)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			ViewBag.Days = days;
			return View(await MntSvc.DueSoonAsync(co, days));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
			[CrossBuy.Models.AccPerm("manage")]
		public async Task<IActionResult> DisposeAsset(int id, DateTime disposalDate, decimal proceeds, int cashAccountId, string? reason, [FromServices] MoneyFormat fmt)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var typed = new { disposalDate = disposalDate == default ? "" : disposalDate.ToString("yyyy-MM-dd"), proceeds, cashAccountId, reason };
			FieldRefusal? refusal = disposalDate == default ? new("disposalDate", "Enter the disposal date")
				: cashAccountId <= 0 ? new("cashAccountId", "Choose the account the proceeds were received in")
				: proceeds < 0 ? new("proceeds", "The sale value cannot be negative") : null;
			if (refusal == null)
			{
				var (ok, err) = await _assets.DisposeAssetAsync(co, id, disposalDate, proceeds, cashAccountId, _access.CurrentEmployeeId(), reason);
				if (ok) { TempData["AccMsg"] = L["The asset was disposed and the journal entry posted"].Value; return RedirectToAction(nameof(FixedAssetDetail), new { id }); }
				refusal = new("", err ?? "");
			}
			await RefuseAsync("dispose", refusal, typed, fmt);
			return RedirectToAction(nameof(FixedAssetDetail), new { id });
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> AssetCategories(string? q, int page = 1)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			ViewBag.Accounts = await _coa.GetFlatAsync(co, postableOnly: true);
			ViewBag.CanManage = await _access.CanAsync("manage");
			const int size = 25;
			var term = (q ?? "").Trim();
			var list = (await _assets.GetCategoriesAsync(co))
				.Where(c => term.Length == 0 || (c.Name ?? "").Contains(term, StringComparison.OrdinalIgnoreCase) || (c.NameEn ?? "").Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
			var p = Math.Max(1, page);
			ViewBag.Q = q; ViewBag.Page = p; ViewBag.PageSize = size; ViewBag.Total = list.Count;
			return View(list.Skip((p - 1) * size).Take(size).ToList());
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> DepreciationRuns()
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			// the run's confirm names the month and how many assets it depreciates
			ViewBag.ActiveAssets = (await _assets.GetAssetsAsync(co)).Count(a => a.Status == "Active");
			return View(await _assets.GetRunsAsync(co));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
			[CrossBuy.Models.AccPerm("manage")]
		public async Task<IActionResult> RunDepreciation(DateTime periodDate, [FromServices] MoneyFormat fmt)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (refusal, _) = await _assets.RunDepreciationAsync(co, periodDate, null);
			if (refusal == null) TempData["AccMsg"] = L["Depreciation was calculated and posted"].Value;
			else await RefuseAsync("run", refusal, new { periodDate = periodDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) }, fmt);
			return RedirectToAction(nameof(DepreciationRuns));
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> DepreciationRunDetail(int id)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var run = await _assets.GetRunAsync(co, id);
			if (run == null) return RedirectToAction(nameof(DepreciationRuns));
			var assetIds = run.Lines.Select(l => l.FixedAssetId).ToList();
			ViewBag.AssetNames = (await _assets.GetAssetsAsync(co))
				.Where(a => assetIds.Contains(a.ID)).ToDictionary(a => a.ID, a => a);
			return View(run);
		}

		// ===== Phase 7: Taxes & ETA =====

		[SessionValidation][HttpGet]
		public async Task<IActionResult> TaxCodes()
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			return View(await _tax.GetCodesAsync(co));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
			[CrossBuy.Models.AccPerm("manage")]
		public async Task<IActionResult> CreateTaxCode(string code, string name, string? nameEn, string kind, decimal rate, bool isDefault)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (ok, err) = await _tax.CreateCodeAsync(co, code, name, nameEn, kind, rate, isDefault);
			TempData[ok ? "AccMsg" : "AccErr"] = ok ? L["Tax code added"].Value : err;
			return RedirectToAction(nameof(TaxCodes));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
			[CrossBuy.Models.AccPerm("manage")]
		public async Task<IActionResult> UpdateTaxCode(int id, string name, string? nameEn, decimal rate, bool isDefault)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (ok, err) = await _tax.UpdateCodeAsync(co, id, name, nameEn, rate, isDefault);
			TempData[ok ? "AccMsg" : "AccErr"] = ok ? L["Tax code updated"].Value : err;
			return RedirectToAction(nameof(TaxCodes));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
			[CrossBuy.Models.AccPerm("manage")]
		public async Task<IActionResult> ToggleTaxCode(int id)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (ok, err) = await _tax.ToggleCodeAsync(co, id);
			TempData[ok ? "AccMsg" : "AccErr"] = ok ? L["Tax code updated"].Value : err;
			return RedirectToAction(nameof(TaxCodes));
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> VatReturns()
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			ViewBag.Codes = (await _tax.GetCodesAsync(co)).Where(c => c.Kind == "VAT").ToList();
			return View(await _tax.GetReturnsAsync(co));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
			[CrossBuy.Models.AccPerm("manage")]
		public async Task<IActionResult> FileVatReturn(DateTime periodStart, DateTime periodEnd, string? notes)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (ok, err, _) = await _tax.FileVatReturnAsync(co, periodStart, periodEnd, notes);
			TempData[ok ? "AccMsg" : "AccErr"] = ok ? L["The VAT return was filed"].Value : err;
			return RedirectToAction(nameof(VatReturns));
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> VatReturnDetail(int id)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var ret = await _tax.GetReturnAsync(co, id);
			if (ret == null) return RedirectToAction(nameof(VatReturns));
			ViewBag.Breakdown = await _tax.BreakdownAsync(co, ret.PeriodStart, ret.PeriodEnd);
			return View(ret);
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
			[CrossBuy.Models.AccPerm("manage")]
		public async Task<IActionResult> SettleVatReturn(int id, DateTime settleDate)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (ok, err) = await _tax.SettleVatReturnAsync(co, id, settleDate, _access.CurrentEmployeeId());   // the actor is recorded on the settlement entry
			TempData[ok ? "AccMsg" : "AccErr"] = ok ? L["The VAT settlement entry was posted"].Value : err;
			return RedirectToAction(nameof(VatReturnDetail), new { id });
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> EtaStatus()
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var settings = await _tax.GetEtaSettingsAsync(co);
			ViewBag.Enabled = _eta.IsEnabled(settings);
			ViewBag.Invoices = await _context.SalesInvoices.AsNoTracking()
				.Where(i => i.CompanyID == co).OrderByDescending(i => i.ID).Take(50).ToListAsync();
			return View(settings);
		}

		// ===== Phase 8: Financial Statements =====

		[SessionValidation][HttpGet]
		public async Task<IActionResult> IncomeStatement(DateTime? from, DateTime? to, string? compare)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var f = from ?? await FiscalCalendar.YearStartAsync(_context, co, DateTime.Today);   // the fiscal year to date, not 1 January
			var t = to ?? DateTime.Today;
			ViewBag.From = f; ViewBag.To = t;
			if (ComparisonModes.IsValid(compare))
			{
				var (pf, pt) = ComparativePeriod.PriorRange(f, t, compare!);
				ViewBag.Compare = compare; ViewBag.PriorFrom = pf; ViewBag.PriorTo = pt;
				ViewBag.Prior = await _statements.IncomeStatementAsync(co, pf, pt);
			}
			return View(await _statements.IncomeStatementAsync(co, f, t));
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> BalanceSheet(DateTime? asOf, string? compare)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var d = asOf ?? DateTime.Today;
			ViewBag.AsOf = d;
			if (ComparisonModes.IsValid(compare))
			{
				var pd = ComparativePeriod.PriorAsOf(d, compare!);
				ViewBag.Compare = compare; ViewBag.PriorAsOf = pd;
				ViewBag.Prior = await _statements.BalanceSheetAsync(co, pd);
			}
			return View(await _statements.BalanceSheetAsync(co, d));
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> CashFlow(DateTime? from, DateTime? to)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var f = from ?? await FiscalCalendar.YearStartAsync(_context, co, DateTime.Today);   // the fiscal year to date, not 1 January
			var t = to ?? DateTime.Today;
			ViewBag.From = f; ViewBag.To = t;
			return View(await _statements.CashFlowAsync(co, f, t));
		}

		// ===== Phase 9: Year-end Close =====

		[SessionValidation][HttpGet]
		public async Task<IActionResult> YearEndClose()
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			ViewBag.Closings = await _closing.GetClosingsAsync(co);
			var years = await _closing.GetYearsAsync(co);
			var previews = new Dictionary<int, YearClosePreview>();
			foreach (var y in years) previews[y.ID] = await _closing.PreviewAsync(co, y.ID);
			ViewBag.Previews = previews;
			// The "open the next year" form starts where the calendar left off: the month after the latest
			// year ends (April for an April-March company) and the year that month falls in.
			var nextMonth = await FiscalCalendar.NextStartMonthAsync(_context, co);
			var lastEnd = years.Count == 0 ? (DateTime?)null : years.Max(y => y.EndDate);
			ViewBag.NextStartMonth = nextMonth;
			ViewBag.NextYear = lastEnd.HasValue ? lastEnd.Value.AddDays(1).Year : DateTime.Today.Year;
			return View(years);
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
			[CrossBuy.Models.AccPerm("manage")]
		public async Task<IActionResult> CloseYear(int fiscalYearId, bool overrideWarnings = false)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			// The resolved BusinessContext carries the company AND the actor; the year close records both
			// and closes each month through the governed period-control service.
			var ctx = BusinessContexts == null ? null : await BusinessContexts.TryGetCurrentAsync();
			if (ctx == null || ctx.CompanyId != co)
			{
				TempData["AccErr"] = L["You do not have permission to perform this action"].Value;
				return RedirectToAction(nameof(YearEndClose));
			}
			var (ok, err) = await _closing.CloseYearAsync(ctx, fiscalYearId, overrideWarnings);
			if (!ok && !string.IsNullOrWhiteSpace(err)) err = L[err].Value;
			TempData[ok ? "AccMsg" : "AccErr"] = ok ? L["The fiscal year was closed and the closing entry posted"].Value : err;
			return RedirectToAction(nameof(YearEndClose));
		}

		// Opening the NEXT year. CloseYearAsync does not do it -- it posts the closing entry and marks
		// the year closed -- and before this there was no way to create a fiscal year in the product at
		// all, so a company could post only within a calendar someone had written by hand.
		//
		// manage is the chief-accountant tier, the same gate as closing a year, and the company comes
		// from the server rather than the form.
		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
			[CrossBuy.Models.AccPerm("manage")]
		public async Task<IActionResult> OpenYear(int year, int startMonth = 1)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (ok, err) = await _closing.OpenYearAsync(co, year, startMonth);
			// A refusal (overlap, bad month) belongs to the form: it is shown under the year field.
			if (ok) TempData["AccMsg"] = L["The fiscal year was opened"].Value;
			else TempData["OpenYearErr"] = L[err ?? ""].Value;
			return RedirectToAction(nameof(YearEndClose));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
			[CrossBuy.Models.AccPerm("manage")]
		public async Task<IActionResult> ReopenYear(int closingId, string? reason)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var ctx = BusinessContexts == null ? null : await BusinessContexts.TryGetCurrentAsync();
			if (ctx == null || ctx.CompanyId != co)
			{
				TempData["AccErr"] = L["You do not have permission to perform this action"].Value;
				return RedirectToAction(nameof(YearEndClose));
			}
			// A missing reason is a field problem: it goes back under the reason box, not into a toast.
			if (string.IsNullOrWhiteSpace(reason))
			{
				TempData["ReopenReasonErr"] = L["A reason for reopening is required"].Value;
				TempData["ReopenClosingId"] = closingId;
				return RedirectToAction(nameof(YearEndClose));
			}
			var (ok, err) = await _closing.ReopenYearAsync(ctx, closingId, reason);
			if (!ok && !string.IsNullOrWhiteSpace(err)) err = L[err].Value;
			TempData[ok ? "AccMsg" : "AccErr"] = ok ? L["The year was reopened and the closing entry reversed"].Value : err;
			return RedirectToAction(nameof(YearEndClose));
		}

		// ================= Accounting roles & segregation of duties (1c) =================
		[SessionValidation][HttpGet][AccPerm("manage")]
		public async Task<IActionResult> AccountingRoles()
		{
            var scope = await _company.ResolveAsync();
            if (!scope.Ok) return NotFound();
			var accSet = await _context.AccountingSettings.AsNoTracking().Where(x => x.CompanyID == scope.CompanyId)
				.Select(x => new { x.ApprovalThreshold, x.PurchaseReturnCostBasis, x.WoPartialReceiptCost, x.RepCollectionRight }).FirstOrDefaultAsync();
			ViewBag.Threshold = accSet?.ApprovalThreshold ?? 0m;
			ViewBag.ReturnCostBasis = accSet?.PurchaseReturnCostBasis ?? Models.Context.Accounting.AccountingSettings.ReturnCostAverage;
			ViewBag.WoPartialReceiptCost = accSet?.WoPartialReceiptCost ?? Models.Context.Accounting.AccountingSettings.WoCostDayEstimate;
			ViewBag.RepCollectionRight = accSet?.RepCollectionRight ?? Models.Context.Accounting.AccountingSettings.RepCollectPay;
			var accIsAr = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			ViewBag.Employees = (await _context.Employee.AsNoTracking().Where(e => e.EmpCompanyID == scope.CompanyId && e.IsActive)
					.Select(e => new { e.ID, e.FullName, e.FullNameEn }).ToListAsync())
				.Select(e => new CrossBuy.ViewModel.EmployeeViewModel { ID = e.ID, FullName = !accIsAr && !string.IsNullOrWhiteSpace(e.FullNameEn) ? e.FullNameEn : e.FullName })
				.OrderBy(e => e.FullName).ToList();
			ViewBag.Assignments = (await (from r in _context.AccountingUserRoles.AsNoTracking().Where(r => r.CompanyID == scope.CompanyId)
										 join e in _context.Employee.AsNoTracking() on r.EmployeeId equals e.ID into ej
										 from e in ej.DefaultIfEmpty()
										 orderby r.ID descending
										 select new { r.ID, r.EmployeeId, e.FullName, e.FullNameEn, r.Role }).ToListAsync())
				.Select(x => new AccRoleAssignmentRow { ID = x.ID, EmployeeId = x.EmployeeId, EmployeeName = x.FullName != null ? (!accIsAr && !string.IsNullOrWhiteSpace(x.FullNameEn) ? x.FullNameEn : x.FullName) : ("#" + x.EmployeeId), Role = x.Role }).ToList();
			return View();
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken][AccPerm("manage")]
		public async Task<IActionResult> AssignAccRole(int employeeId, string role, string? reason)
		{
            var scope = await _company.ResolveAsync();
            if (!scope.Ok) return NotFound();
			var allowed = new[] { "ChiefAccountant", "Accountant", "Cashier", "Auditor", AccountingActions.CustomerDocumentUploader, AccountingActions.CustomerDocumentPublisher };
			// sg58: each refusal under its own field (the form's existing RoleErr_ slots), with the reason kept
			if (employeeId <= 0 || !allowed.Contains(role))
			{
				if (employeeId <= 0) TempData["RoleErr_Employee"] = L["Pick an employee"].Value;
				else TempData["RoleErr_Role"] = L["Choose a role"].Value;
				TempData["RoleReason"] = reason;
				return RedirectToAction(nameof(AccountingRoles));
			}
			if (!await _context.Employee.AsNoTracking().AnyAsync(e => e.ID == employeeId && e.EmpCompanyID == scope.CompanyId)) return NotFound();
			// GAPS §21 0.7: no self-grant, a reason, and a SecurityAuditLog row in the same save.
			var actor = _access.CurrentEmployeeId();
			var (roleField, roleError) = CrossBuy.BL.Platform.ModuleRoleAudit.Refusal(actor, employeeId, reason, true);
			if (roleField != null)
			{
				TempData["RoleErr_" + roleField] = roleError!.ForCulture(System.Globalization.CultureInfo.CurrentUICulture);
				TempData["RoleReason"] = reason;
				return RedirectToAction(nameof(AccountingRoles));
			}
            bool exists = await _context.AccountingUserRoles.AnyAsync(r => r.CompanyID == scope.CompanyId && r.EmployeeId == employeeId && r.Role == role);
			if (!exists)
			{
				_context.AccountingUserRoles.Add(new Models.Context.Accounting.AccountingUserRole { CompanyID = scope.CompanyId, EmployeeId = employeeId, Role = role, CreatedAt = DateTime.UtcNow });
				_context.SecurityAuditLog.Add(CrossBuy.BL.Platform.ModuleRoleAudit.Entry(scope.CompanyId, true, "Accounting", actor, employeeId, role, null, reason, HttpContext.Connection.RemoteIpAddress?.ToString()));
				await _context.SaveChangesAsync();
			}
			TempData["AccMsg"] = L["Role assigned"].Value;
			return RedirectToAction(nameof(AccountingRoles));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken][AccPerm("manage")]
		public async Task<IActionResult> SaveAccSettings(decimal approvalThreshold)
		{
            var scope = await _company.ResolveAsync();
            if (!scope.Ok) return NotFound();
			var s = await _context.AccountingSettings.FirstOrDefaultAsync(x => x.CompanyID == scope.CompanyId);
			if (s == null) { s = new Models.Context.Accounting.AccountingSettings { CompanyID = scope.CompanyId, CreatedAt = DateTime.UtcNow }; _context.AccountingSettings.Add(s); }
			s.ApprovalThreshold = approvalThreshold < 0 ? 0 : approvalThreshold;
			await _context.SaveChangesAsync();
			TempData["AccMsg"] = L["The approval threshold was saved"].Value;
			return RedirectToAction(nameof(AccountingRoles));
		}

		// Accounting policies (owner 2026-12-18: a policy choice is a company setting). Each applies to documents made
		// AFTER the save; nothing already posted is touched. A value outside the list is refused under its own field.
		[SessionValidation][HttpPost][ValidateAntiForgeryToken][AccPerm("manage")]
		public async Task<IActionResult> SaveAccPolicies(string? purchaseReturnCostBasis, string? woPartialReceiptCost, string? repCollectionRight)
		{
            var scope = await _company.ResolveAsync();
            if (!scope.Ok) return NotFound();
			var badReturn = purchaseReturnCostBasis is not (Models.Context.Accounting.AccountingSettings.ReturnCostAverage or Models.Context.Accounting.AccountingSettings.ReturnCostInvoice);
			var badWo = woPartialReceiptCost is not (Models.Context.Accounting.AccountingSettings.WoCostDayEstimate or Models.Context.Accounting.AccountingSettings.WoCostFirstReceipt);
			var badRep = repCollectionRight is not (Models.Context.Accounting.AccountingSettings.RepCollectPay or Models.Context.Accounting.AccountingSettings.RepCollectOwnRoute);
			if (badReturn || badWo || badRep)
			{
				if (badReturn) TempData["AccPolicyErr_Return"] = L["Choose one of the listed options"].Value;
				if (badWo) TempData["AccPolicyErr_Wo"] = L["Choose one of the listed options"].Value;
				if (badRep) TempData["AccPolicyErr_Rep"] = L["Choose one of the listed options"].Value;
				return RedirectToAction(nameof(AccountingRoles));
			}
			var s = await _context.AccountingSettings.FirstOrDefaultAsync(x => x.CompanyID == scope.CompanyId);
			if (s == null) { s = new Models.Context.Accounting.AccountingSettings { CompanyID = scope.CompanyId, CreatedAt = DateTime.UtcNow }; _context.AccountingSettings.Add(s); }
			s.PurchaseReturnCostBasis = purchaseReturnCostBasis!;
			s.WoPartialReceiptCost = woPartialReceiptCost!;
			s.RepCollectionRight = repCollectionRight!;
			await _context.SaveChangesAsync();
			TempData["AccMsg"] = L["The accounting policies were saved. They apply to new documents only."].Value;
			return RedirectToAction(nameof(AccountingRoles));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken][AccPerm("manage")]
		public async Task<IActionResult> RemoveAccRole(int id, string? reason)
		{
            var scope = await _company.ResolveAsync();
            if (!scope.Ok) return NotFound();
			var r = await _context.AccountingUserRoles.FirstOrDefaultAsync(x => x.ID == id && x.CompanyID == scope.CompanyId);
			if (r != null)
			{
				// GAPS §21 0.7: a reason, and the removed row kept in SecurityAuditLog in the same save.
				var actor = _access.CurrentEmployeeId();
				var (roleField, roleError) = CrossBuy.BL.Platform.ModuleRoleAudit.Refusal(actor, r.EmployeeId, reason, false);
				if (roleField != null)
				{
					TempData["RoleErr_" + roleField] = roleError!.ForCulture(System.Globalization.CultureInfo.CurrentUICulture);
					TempData["RoleReason"] = reason;
					TempData["RoleErr_RemoveId"] = id;
					return RedirectToAction(nameof(AccountingRoles));
				}
				_context.AccountingUserRoles.Remove(r);
				_context.SecurityAuditLog.Add(CrossBuy.BL.Platform.ModuleRoleAudit.Entry(scope.CompanyId, false, "Accounting", actor, r.EmployeeId, r.Role, null, reason, HttpContext.Connection.RemoteIpAddress?.ToString()));
				await _context.SaveChangesAsync();
			}
			TempData["AccMsg"] = L["Role deleted"].Value;
			return RedirectToAction(nameof(AccountingRoles));
		}

		// =============================================================================================
		// BUSINESS CONVERSATIONS on sales and purchase invoices.
		//
		// The conversation is NOT stored here. There is no invoice-comment table and no second
		// communication store: the thread, the comments, the mentions, the actors and the audit trail all
		// belong to the Communication Platform, reached through its entity-reference abstraction
		// (CommEntityRef + ICommEntitySurface). This controller contributes a permission decision and a
		// projection, nothing else. Tasks proved the same architecture; this reuses it rather than
		// re-implementing it, and the two invoice endpoints share ONE gate and ONE projection below.
		//
		// ORDER OF CHECKS IS THE SECURITY PROPERTY, and it is deliberate:
		//
		//   1. company resolved  — from IRequestCompanyResolver, never from co and never
		//                          from anything the caller supplied.
		//   2. module permission — IAccountingAccessService "read", the approved contract. It fails closed
		//                          on an unresolved company and denies an unknown action.
		//   3. THE ROW          — the invoice must exist IN THE RESOLVED COMPANY.
		//   4. platform present — only now may the caller learn whether Communication is deployed.
		//   5. capability       — and whether this entity family carries comments at all.
		//
		// Steps 2 and 3 return the IDENTICAL refusal, deliberately: "no such invoice" and "that invoice
		// belongs to another company" must be indistinguishable. Otherwise the endpoint becomes an
		// existence oracle — a caller could enumerate ids and learn which invoices exist elsewhere. For
		// the same reason the refusal carries no thread id, no participant name, no mention count and no
		// comment body, and the resolver's own reason is never rendered (it names companies).
		// =============================================================================================

		/// The families this surface serves, mapped to the frozen EntityRegistry codes. An entity code
		/// arriving from the query string is matched against THIS list and nothing else: a caller cannot
		/// name an arbitrary family and have it forwarded to the platform.
		private static readonly Dictionary<string, string> ConversationFamilies =
			new(StringComparer.Ordinal)
			{
				["SalesInvoice"] = CrossBuy.BL.Platform.EntityRegistry.SalesInvoice,
				["PurchaseInvoice"] = CrossBuy.BL.Platform.EntityRegistry.PurchaseInvoice,

				// The credit and debit notes go through the SAME endpoints. They are the same question
				// asked of a different table, and three more actions per document family is how a
				// permission gate ends up written four ways.
				["SalesReturn"] = CrossBuy.BL.Platform.EntityRegistry.SalesReturn,
				["PurchaseReturn"] = CrossBuy.BL.Platform.EntityRegistry.PurchaseReturn,

				// The money documents, for the same reason: a receipt is discussed exactly as often as the
				// invoice it settled, and it had nowhere to be discussed because it had no family at all.
				["Receipt"] = CrossBuy.BL.Platform.EntityRegistry.Receipt,

				// THE SUPPORT TICKET, through these same endpoints and for the reason stated above: a
				// conversation is one question asked of a different table, and a second copy of this
				// gate in CrmController would be a permission rule written twice. The AUTHORITY still
				// differs - a ticket is governed by the CRM module, not Accounting - and the gate picks
				// it per family below rather than assuming its own module everywhere.
				["CrmTicket"] = CrossBuy.BL.Platform.EntityRegistry.CrmTicket,
				["Payment"] = CrossBuy.BL.Platform.EntityRegistry.Payment,

				// THE JOURNAL ENTRY, which every document above eventually becomes. It is the record an
				// accountant argues about — why this account, why this date, why it was reversed — and it
				// is the one place where the answer belongs beside the posting rather than in a mail
				// thread nobody can find from the entry.
				["JournalEntry"] = CrossBuy.BL.Platform.EntityRegistry.JournalEntry,
			};

		/// Resolved outcome of steps 1-3. `Ok == false` carries no detail on purpose.
		private sealed class ConversationGate
		{
			public bool Ok;
			public CrossBuy.Models.Platform.BusinessContext? Context;
			public string EntityCode = "";
		}

		private CrossBuy.BL.Platform.IBusinessContextAccessor? BusinessContexts =>
			HttpContext.RequestServices.GetService(typeof(CrossBuy.BL.Platform.IBusinessContextAccessor))
				as CrossBuy.BL.Platform.IBusinessContextAccessor;

		/// Steps 1-3. One helper, so the two invoice endpoints cannot drift apart on authorization.
		private async Task<ConversationGate> ConversationGateAsync(string? entity, int id, CancellationToken ct)
		{
			if (id <= 0) return new ConversationGate();
			if (string.IsNullOrWhiteSpace(entity) || !ConversationFamilies.TryGetValue(entity, out var code))
				return new ConversationGate();

			// 1 — the company is RESOLVED. An unresolved scope refuses before any row is read.
			var scope = await _company.ResolveAsync();
			if (!scope.Ok) return new ConversationGate();

			var ctx = BusinessContexts == null ? null : await BusinessContexts.TryGetCurrentAsync(ct);
			if (ctx == null || ctx.CompanyId <= 0) return new ConversationGate();

			// 2 — the module permission, asked of the approved service rather than decided here.
			//
			// The SESSION-FREE overload, on the concrete AccountingAccessService: it takes the resolved
			// BusinessContext and the target explicitly, so nothing is inferred from ambient session
			// state. IAccountingAccessService only publishes the session-based CanAsync(action), which is
			// why TasksController takes the concrete type for exactly this call — same precedent here.
			// If the service cannot be resolved the gate REFUSES; it does not fall through to allow.
			// THE AUTHORITY IS THE ONE THAT OWNS THE RECORD, not the controller these actions live on.
			// Accounting documents are governed by AccountingAccessService; a CRM ticket is governed by
			// the CRM module, and asking the accounting authority about it would grant or refuse a
			// conversation on a rule that has nothing to do with the record.
			//
			// Either way an unresolvable authority REFUSES; neither branch falls through to allow.
			if (code == CrossBuy.BL.Platform.EntityRegistry.CrmTicket)
			{
				var crm = HttpContext.RequestServices.GetService(typeof(CrossBuy.BL.ICrmAccessService))
					as CrossBuy.BL.ICrmAccessService;
				if (crm == null) return new ConversationGate();
				if (!await crm.CanAsync("read")) return new ConversationGate();
				// Module access alone is not enough: apply the same owner/department visibility
				// rule used by CRM's ticket detail screen before exposing the conversation.
				var crmRecords = HttpContext.RequestServices.GetService(typeof(CrossBuy.BL.ICrmService))
					as CrossBuy.BL.ICrmService;
				if (crmRecords == null || await crmRecords.GetTicketAsync(ctx.CompanyId, id) == null)
					return new ConversationGate();
			}
			else
			{
				var accounting = HttpContext.RequestServices.GetService(typeof(AccountingAccessService))
					as AccountingAccessService;
				if (accounting == null) return new ConversationGate();

				if (!await accounting.CanAsync(ctx, "read",
						CrossBuy.Models.Platform.PermissionTarget.ForEntity(code, id), ct))
					return new ConversationGate();
			}

			// 3 — the ROW, in the caller's own company. Company is in the WHERE clause, never checked
			// after loading: a row from another company must never be materialised here at all.
			bool exists = code switch
			{
				var c when c == CrossBuy.BL.Platform.EntityRegistry.SalesInvoice =>
					await _context.SalesInvoices.AsNoTracking()
						.AnyAsync(i => i.ID == id && i.CompanyID == ctx.CompanyId, ct),
				var c when c == CrossBuy.BL.Platform.EntityRegistry.PurchaseInvoice =>
					await _context.PurchaseInvoices.AsNoTracking()
						.AnyAsync(i => i.ID == id && i.CompanyID == ctx.CompanyId, ct),
				var c when c == CrossBuy.BL.Platform.EntityRegistry.SalesReturn =>
					await _context.SalesReturns.AsNoTracking()
						.AnyAsync(r => r.ID == id && r.CompanyID == ctx.CompanyId, ct),
				var c when c == CrossBuy.BL.Platform.EntityRegistry.PurchaseReturn =>
					await _context.PurchaseReturns.AsNoTracking()
						.AnyAsync(r => r.ID == id && r.CompanyID == ctx.CompanyId, ct),
				var c when c == CrossBuy.BL.Platform.EntityRegistry.Receipt =>
					await _context.Receipts.AsNoTracking()
						.AnyAsync(r => r.ID == id && r.CompanyID == ctx.CompanyId, ct),
				var c when c == CrossBuy.BL.Platform.EntityRegistry.Payment =>
					await _context.Payments.AsNoTracking()
						.AnyAsync(p => p.ID == id && p.CompanyID == ctx.CompanyId, ct),
				var c when c == CrossBuy.BL.Platform.EntityRegistry.JournalEntry =>
					await _context.JournalEntries.AsNoTracking()
						.AnyAsync(j => j.ID == id && j.CompanyID == ctx.CompanyId, ct),

				// The ticket, in the caller’s own company - company in the WHERE clause like every
				// arm above. GetTicketAsync above also enforces the CRM record-visibility rule.
				var c when c == CrossBuy.BL.Platform.EntityRegistry.CrmTicket =>
					await _context.CrmTickets.AsNoTracking()
						.AnyAsync(t => t.ID == id && t.CompanyID == ctx.CompanyId, ct),

				// A family in the map with no row check here would be a document nobody verified
				// exists — refuse rather than fall through to the last table in the chain.
				_ => false,
			};

			if (!exists) return new ConversationGate();

			return new ConversationGate { Ok = true, Context = ctx, EntityCode = code };
		}

		/// The optional platform, asked for and never required — the same shape TasksController uses.
		/// Both services come from ONE registration, so a half-present pair is treated as absent rather
		/// than used: a conversation that can list but not add is a worse answer than an honest 503.
		private (CrossBuy.BL.Communication.ICommThreadService Threads,
		         CrossBuy.BL.Communication.ICommCommentService Comments,
		         CrossBuy.BL.Communication.ICommEntitySurface Surface,
		         CrossBuy.BL.Communication.ICommReactionService? Reactions)? TryConversation()
		{
			var sp = HttpContext.RequestServices;
			var threads = sp.GetService(typeof(CrossBuy.BL.Communication.ICommThreadService))
				as CrossBuy.BL.Communication.ICommThreadService;
			var comments = sp.GetService(typeof(CrossBuy.BL.Communication.ICommCommentService))
				as CrossBuy.BL.Communication.ICommCommentService;
			var surface = sp.GetService(typeof(CrossBuy.BL.Communication.ICommEntitySurface))
				as CrossBuy.BL.Communication.ICommEntitySurface;

			// REACTIONS ARE OPTIONAL WHERE THE OTHER THREE ARE NOT. A deployment without them still has
			// a working conversation — the panel simply offers no emoji — whereas a conversation that
			// can list but not add is the half-present pair this method already refuses.
			var reactions = sp.GetService(typeof(CrossBuy.BL.Communication.ICommReactionService))
				as CrossBuy.BL.Communication.ICommReactionService;

			return threads is null || comments is null || surface is null
				? null : (threads, comments, surface, reactions);
		}

		/// The machine code the browser branches on. A CODE, not a sentence: an unavailable capability
		/// must be distinguishable from a refusal and from a failure, and a translated sentence cannot
		/// carry that distinction.
		public const string ConversationUnavailableCode = "communication_unavailable";

		private IActionResult ConversationUnavailable() =>
			StatusCode(StatusCodes.Status503ServiceUnavailable, new
			{
				ok = false,
				unavailable = true,
				code = ConversationUnavailableCode,
				error = L["Conversations are unavailable in this environment"].Value,
			});

		// GET /Accounting/InvoiceConversationMentions?entity=SalesInvoice&id=123&q=ahm
		//
		// WHO CAN BE OFFERED IN THE @-PICKER on this document's conversation.
		//
		// IT GOES THROUGH THE SAME GATE AS THE CONVERSATION ITSELF, and that is the point: a caller
		// who may not read this thread may not page through the staff directory from it either. The
		// Tasks equivalent checks only the session, which is right for a screen whose own gate ran
		// before it rendered; here the picker is reachable by url, so it repeats the document's gate
		// rather than assuming the page did.
		//
		// A REFUSAL IS AN EMPTY LIST, not a 404. The picker is a typeahead: it has no state to put a
		// refusal in, and a "not found" would be reported as a broken feature rather than as "there
		// is nobody to offer". The gate above already decides whether the panel renders at all.
		[SessionValidation][HttpGet]
		public async Task<IActionResult> InvoiceConversationMentions(
			string? entity, int id, string? q, CancellationToken ct = default)
		{
			var gate = await ConversationGateAsync(entity, id, ct);
			if (!gate.Ok || gate.Context == null) return Json(System.Array.Empty<object>());

			var rows = await CrossBuy.BL.Communication.CommMentionCandidates.SearchAsync(
				_context, gate.Context.CompanyId, gate.Context.EmployeeId, q,
				arabic: System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar",
				cancellationToken: ct);

			return Json(rows.Select(r => new { id = r.Id, name = r.Name, avatar = r.Avatar }));
		}

		// GET /Accounting/InvoiceConversation?entity=SalesInvoice&id=123
		[SessionValidation][HttpGet]
		public async Task<IActionResult> InvoiceConversation(string? entity, int id, CancellationToken ct = default)
		{
			var gate = await ConversationGateAsync(entity, id, ct);
			if (!gate.Ok) return NotFound(new { ok = false, code = "not_found" });

			var comm = TryConversation();
			if (comm == null) return ConversationUnavailable();

			var reference = new CrossBuy.Models.Communication.CommEntityRef(gate.EntityCode, id);

			// The registry decides whether this family carries comments — not this controller.
			var allowed = await comm.Value.Surface.EvaluateAsync(
				reference, CrossBuy.BL.Communication.CommCapabilities.Comments);
			if (!allowed.Allowed)
				return StatusCode(StatusCodes.Status503ServiceUnavailable, new
				{
					ok = false, unavailable = true, code = "capability_disabled",
					error = L["Conversations are unavailable in this environment"].Value,
				});

			// READ, NEVER CREATE. This is a GET: opening an invoice must not write a CommThreads row, nor
			// stamp a CreatedBy and CreatedAt for somebody who only looked at the record. The thread is
			// created by the FIRST COMMENT — CommCommentService.AddAsync resolves it itself when no
			// ThreadId is supplied, which is exactly what InvoiceConversationAdd passes.
			//
			// SELECTED BY IDENTITY, NOT BY RECENCY. ListForEntityAsync returns every thread on this
			// record ordered by LastActivityAt, across all kinds. UX_CommThreads_Anchor keys the
			// canonical thread on (CompanyID, EntityType, EntityId, Kind, ThreadKey) and
			// CommThreadRequest defaults to Discussion with an empty key — so taking the first row back
			// would hand this panel a Notes or Review thread whenever one of those was busier, which is
			// a different conversation wearing the same name.
			var threads = await comm.Value.Threads.ListForEntityAsync(gate.Context!, reference, ct);
			var thread = threads.FirstOrDefault(t =>
				string.Equals(t.Kind, CrossBuy.Models.Communication.CommThreadKind.Discussion, StringComparison.Ordinal)
				&& t.ThreadKey.Length == 0);

			var page = thread == null
				? CrossBuy.Models.Communication.CommPage<CrossBuy.Models.Communication.CommCommentDto>.Empty()
				: await comm.Value.Comments.ListAsync(gate.Context!, thread.ThreadId, null, ct);
			bool isAr = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

			// THE AUTHORS' PHOTOGRAPHS, resolved once for the page rather than per comment. Scoped to
			// this company by the resolver: an author from outside it comes back with no photo and the
			// panel falls back to initials, so a thread cannot be used to read staff pictures out of a
			// company the caller cannot see.
			var avatars = await CrossBuy.BL.Platform.EmployeePhotos.ResolveAsync(
				_context, gate.Context!, page.Items.Select(c => c.Author.EmployeeId), ct);

			var meId = gate.Context!.EmployeeId ?? 0;
			var pageIds = page.Items.Select(c => c.CommentId).ToList();
			var mentionedMe = meId <= 0 || pageIds.Count == 0
				? new HashSet<long>()
				: (await new CrossBuy.BL.Communication.CommDb(_context).MentionRecipients.AsNoTracking()
					.Where(r => r.EmployeeId == meId && pageIds.Contains(r.CommentId))
					.Select(r => r.CommentId).Distinct().ToListAsync(ct)).ToHashSet();

			return Json(new
			{
				ok = true,
				// NULL until the first comment creates the thread. The field is kept so the response
				// shape is unchanged; no client reads it today.
				threadId = thread?.ThreadId,
				entity = new { code = gate.EntityCode, id },
				canReact = comm.Value.Reactions is not null,
				me = await CrossBuy.BL.Communication.CommPanel.MeAsync(_context, gate.Context!, isAr, ct),

				// ONE PROJECTION for every module that renders this panel — parent, attachments,
				// reactions and per-comment capabilities included. See CommPanel for what is
				// deliberately left out (raw storage keys, mention target ids).
				// WHICH OF THESE NAMED ME. One read for the whole page, from the recipient table the
				// platform already materialises - so a mention that arrived through a team or a
				// department is counted the same as one that used my name.
				comments = CrossBuy.BL.Communication.CommPanel.Project(page.Items, isAr, avatars, mentionedMe),
			});
		}

		// POST /Accounting/InvoiceConversationAdd
		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[RequestSizeLimit(21_000_000)]   // CommPanel.MaxUploadBytes plus the form envelope
		public async Task<IActionResult> InvoiceConversationAdd(string? entity, int id, string? body,
			long? parentCommentId, IFormFile? file, int[]? mentionIds, CancellationToken ct = default)
		{
			// The SAME gate as the read. A caller who may not read the invoice may not comment on it,
			// and the refusal is identical so the write path is not an existence oracle either.
			var gate = await ConversationGateAsync(entity, id, ct);
			if (!gate.Ok) return NotFound(new { ok = false, code = "not_found" });

			// A MESSAGE MAY BE A FILE. Requiring text would make "here is the signed copy" impossible
			// to send without typing something to go with it.
			if (string.IsNullOrWhiteSpace(body) && (file is null || file.Length == 0))
				return Json(new { ok = false, error = L["Write a comment"].Value });

			var comm = TryConversation();
			if (comm == null) return ConversationUnavailable();

			var reference = new CrossBuy.Models.Communication.CommEntityRef(gate.EntityCode, id);

			var allowed = await comm.Value.Surface.EvaluateAsync(
				reference, CrossBuy.BL.Communication.CommCapabilities.Comments);
			if (!allowed.Allowed)
				return StatusCode(StatusCodes.Status503ServiceUnavailable, new
				{
					ok = false, unavailable = true, code = "capability_disabled",
					error = L["Conversations are unavailable in this environment"].Value,
				});

			// NOTHING REACHES DISK BEFORE THE GATE. The upload is staged only after the same permission
			// check the read path runs, so a refused caller never leaves an orphan file behind — the
			// ordering ChatController documents as F8-A, for the same reason.
			CrossBuy.Models.Communication.CommAttachmentRequest? attachment = null;
			if (file is { Length: > 0 })
			{
				// Resolved per request rather than injected: this controller's constructor is long and
				// shared, and the web root is needed on exactly one path.
				var env = HttpContext.RequestServices
					.GetService(typeof(Microsoft.AspNetCore.Hosting.IWebHostEnvironment))
					as Microsoft.AspNetCore.Hosting.IWebHostEnvironment;
				if (env is null) return Json(new { ok = false, error = L["The file could not be attached"].Value });

				var (staged, refusal) = await CrossBuy.BL.Communication.CommPanel.StageAsync(
					file, env.WebRootPath, ct);
				if (staged is null)
					return Json(new { ok = false, code = refusal, error = AttachmentRefusalText(refusal) });
				attachment = staged;
			}

			// The platform owns body policy, mention parsing, the audit row and any notification fan-out.
			// Nothing about a comment is re-implemented here, and no second notification channel exists.
			var added = await comm.Value.Comments.AddAsync(gate.Context!,
				new CrossBuy.Models.Communication.CommCommentRequest
				{
					Entity = reference,
					Body = body ?? "",
					ParentCommentId = parentCommentId is > 0 ? parentCommentId : null,
					Attachments = attachment is null ? null : new[] { attachment },

					// THE PICKER'S OWN IDS. The composer shows the reader a NAME and sends the id beside
					// it, because the platform grammar is unreadable in the middle of a sentence someone
					// is writing. The service unions these with whatever it parses out of the body and
					// dedupes, so an author who types the raw token still works.
					//
					// NOT TRUSTED AS A GRANT. An id arriving here only says "mention this employee"; who
					// actually ends up notified is still decided by CommNotificationService, which drops
					// the author and anyone who may not read this document.
					Mentions = (mentionIds ?? Array.Empty<int>())
						.Where(m => m > 0).Distinct()
						.Select(m => new CrossBuy.Models.Communication.CommMentionRequest
						{
							TargetKind = CrossBuy.Models.Communication.CommMentionTargetKind.Employee,
							TargetId = m,
						}).ToList(),
				}, ct);

			// A REPLY ON A TICKET IS A RESPONSE.
			//
			// FirstRespondedAt only moved when somebody changed the ticket STATUS, so a department
			// that answered the customer here and left the status alone still counted as never
			// having responded - and the breach sweep escalated a ticket that had been answered.
			//
			// Resolved per request rather than injected: this constructor is long and shared, and the
			// CRM service is needed on exactly one branch of one action.
			DateTime? firstResponded = null;
			if (string.Equals(gate.EntityCode, CrossBuy.BL.Platform.EntityRegistry.CrmTicket, StringComparison.Ordinal))
			{
				var crm = HttpContext.RequestServices.GetService(typeof(CrossBuy.BL.ICrmService)) as CrossBuy.BL.ICrmService;
				if (crm != null && gate.Context != null)
					firstResponded = await crm.MarkRespondedAsync(gate.Context.CompanyId, id, User?.Identity?.Name);
			}

			// firstResponded travels back so the ticket screen can repaint its SLA card in place. It is
			// null on every other entity and on every later reply, and the screen ignores it then.
			return Json(new { ok = true, id = added.CommentId, threadId = added.ThreadId, firstResponded });
		}

		/// One sentence per machine code, so the browser never has to compose a refusal.
		private string AttachmentRefusalText(string code) => code switch
		{
			CrossBuy.BL.Communication.CommPanel.UploadRefusal.TooLarge =>
				L["The file is larger than 20 MB"].Value,
			CrossBuy.BL.Communication.CommPanel.UploadRefusal.Type =>
				L["This kind of file cannot be attached"].Value,
			_ => L["The file could not be attached"].Value,
		};

		// POST /Accounting/InvoiceConversationReact
		//
		// The SAME gate as the read, so reacting is not an existence oracle either. The platform decides
		// whether this caller may react to this comment (CommCommentCapabilities.CanReact) and refuses
		// on its own terms — this endpoint does not second-guess it.
		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> InvoiceConversationReact(string? entity, int id, long commentId,
			string? key, bool on, CancellationToken ct = default)
		{
			var gate = await ConversationGateAsync(entity, id, ct);
			if (!gate.Ok) return NotFound(new { ok = false, code = "not_found" });

			var comm = TryConversation();
			if (comm?.Reactions is null) return ConversationUnavailable();
			if (commentId <= 0 || string.IsNullOrWhiteSpace(key))
				return Json(new { ok = false, error = L["The reaction could not be saved"].Value });

			try
			{
				var summary = on
					? await comm.Value.Reactions.AddAsync(gate.Context!, commentId, key, ct)
					: await comm.Value.Reactions.RemoveAsync(gate.Context!, commentId, key, ct);

				return Json(new
				{
					ok = true,
					commentId,
					reactions = summary.Where(r => r.Count > 0)
						.Select(r => new { key = r.ReactionKey, count = r.Count, mine = r.Mine }),
				});
			}
			catch (CrossBuy.Models.Communication.CommAccessDeniedException)
			{
				// Indistinguishable from "no such comment", as everywhere else on this surface.
				return NotFound(new { ok = false, code = "not_found" });
			}
			catch (CrossBuy.Models.Communication.CommValidationException)
			{
				return Json(new { ok = false, error = L["The reaction could not be saved"].Value });
			}
		}
	}

	public class JournalListItem
	{
		public int Id { get; set; }
		public string? EntryNo { get; set; }
		public DateTime EntryDate { get; set; }
		public string JournalType { get; set; } = "";
		public string Status { get; set; } = "";
		public string? Description { get; set; }
		public string? DescriptionEn { get; set; }
		public string? SourceType { get; set; }
		public int? SourceId { get; set; }      // the row needs it to decide whether to offer Edit; the service still re-checks
		public decimal Total { get; set; }
	}
}
