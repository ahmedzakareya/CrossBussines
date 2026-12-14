using System.Text.Json;
using CrossBuy.BL;
using CrossBuy.BL.Hr;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers
{
	// ACCOUNTING PHASE 1 (item 13): the supplier payment run.
	// Reading is accounting `read`. Making, approving, paying and cancelling a run, the bank file and the suppliers' bank
	// accounts are `pay`, the permission of the payment voucher a run posts; the maker-checker rule (the person who made a
	// run cannot approve it) and the chief accountant at the threshold are enforced in the service, not here. The supplier
	// file's format is `manage`. A refusal that belongs to a field comes back as TempData "PrErr" =
	// "<form>|<field>|<message>" (form: new | cancel | approve | pay | bank | format) and is shown in red under that field,
	// with what was typed (TempData "PrForm"); one with no field is shown in one place on the page it belongs to.
	public partial class AccountingController
	{
		private async Task PaymentRunRefusedAsync(string form, PaymentRunRefusal r, object? typed, MoneyFormat fmt)
		{
			await fmt.LoadAsync();
			// every value is isolated (U+2066 … U+2069), so a number or a name keeps its own order inside an Arabic sentence
			var args = r.Args.Select(a => (object)("\u2066" + (a is decimal d ? d.ToString(fmt.N) : Convert.ToString(a, System.Globalization.CultureInfo.InvariantCulture)) + "\u2069")).ToArray();
			TempData["PrErr"] = form + "|" + (r.Field ?? "") + "|" + L[r.Message, args].Value;
			if (typed != null) TempData["PrForm"] = JsonSerializer.Serialize(typed);
		}

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> PaymentRuns(string? q, string? status, int page = 1, [FromServices] IPaymentRunService pr = null!, CancellationToken ct = default)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			const int size = 20;
			var (rows, total) = await pr.ListAsync(co, q, status, page, size, ct);
			ViewBag.Q = q; ViewBag.Status = status; ViewBag.Page = Math.Max(1, page); ViewBag.PageSize = size; ViewBag.Total = total;
			ViewBag.Banks = await pr.BanksAsync(co);
			ViewBag.Today = DateTime.Today;
			ViewBag.CanPay = await _access.CanAsync("pay");
			ViewBag.CanManage = await _access.CanAsync("manage");
			return View(rows);
		}

		/// The proposal: what falls due by the chosen date, per supplier, ready to tick. Nothing is saved here.
		[SessionValidation][HttpGet]
		[AccPerm("pay")]
		public async Task<IActionResult> PaymentRunNew(int? bankAccountId, DateTime? payDate, DateTime? dueBy, [FromServices] IPaymentRunService pr, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var today = DateTime.Today;
			var form = new PaymentRunForm { BankAccountId = bankAccountId, PayDate = payDate ?? today, DueBy = dueBy ?? payDate ?? today };
			ViewBag.Banks = await pr.BanksAsync(co);
			ViewBag.Form = form;
			var proposal = new List<PaymentRunVendor>();
			if (bankAccountId is > 0) proposal = await pr.ProposeAsync(co, bankAccountId.Value, form.DueBy!.Value, null, ct);
			return View(proposal);
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("pay")]
		public async Task<IActionResult> CreatePaymentRun(PaymentRunForm form, [FromServices] IPaymentRunService pr, [FromServices] MoneyFormat fmt, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (refusal, id) = await pr.CreateAsync(co, form, _access.CurrentEmployeeId(), ct);
			if (refusal != null)
			{
				await PaymentRunRefusedAsync("new", refusal, form, fmt);
				return RedirectToAction(nameof(PaymentRunNew), new { form.BankAccountId, payDate = form.PayDate?.ToString("yyyy-MM-dd"), dueBy = form.DueBy?.ToString("yyyy-MM-dd") });
			}
			TempData["AccMsg"] = L["The payment run was made as a draft: someone else must approve it before it is paid"].Value;
			return RedirectToAction(nameof(PaymentRun), new { id });
		}

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> PaymentRun(int id, [FromServices] IPaymentRunService pr, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var d = await pr.DetailAsync(co, id, ct);
			if (d == null) return NotFound();
			// who made, approved, paid or cancelled it: shown by name, not by number
			var ids = new[] { (int?)d.Run.CreatedBy, d.Run.ApprovedBy, d.Run.PaidBy, d.Run.CancelledBy }.Where(x => x is > 0).Select(x => x!.Value).Distinct().ToList();
			ViewBag.People = (await _context.Employee.AsNoTracking().Where(e => ids.Contains(e.ID)).Select(e => new { e.ID, e.FullName, e.FullNameEn }).ToListAsync(ct))
				.ToDictionary(e => e.ID, e => EmployeeNames.Of(e.FullName, e.FullNameEn, e.ID));
			ViewBag.CanPay = await _access.CanAsync("pay");
			ViewBag.Me = _access.CurrentEmployeeId();
			return View(d);
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("pay")]
		public async Task<IActionResult> ApprovePaymentRun(int id, [FromServices] IPaymentRunService pr, [FromServices] MoneyFormat fmt, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await pr.ApproveAsync(co, id, _access.CurrentEmployeeId(), ct);
			if (refusal != null) await PaymentRunRefusedAsync("approve", refusal, null, fmt);
			else TempData["AccMsg"] = L["The payment run was approved: download the bank file, then record the payment"].Value;
			return RedirectToAction(nameof(PaymentRun), new { id });
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("pay")]
		public async Task<IActionResult> PayPaymentRun(int id, [FromServices] IPaymentRunService pr, [FromServices] MoneyFormat fmt, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await pr.PayAsync(co, id, _access.CurrentEmployeeId(), ct);
			if (refusal != null) await PaymentRunRefusedAsync("pay", refusal, null, fmt);
			else TempData["AccMsg"] = L["The payment run was paid: one payment voucher per supplier was posted"].Value;
			return RedirectToAction(nameof(PaymentRun), new { id });
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("pay")]
		public async Task<IActionResult> CancelPaymentRun(int id, string? reason, [FromServices] IPaymentRunService pr, [FromServices] MoneyFormat fmt, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await pr.CancelAsync(co, id, reason, _access.CurrentEmployeeId(), ct);
			if (refusal != null) await PaymentRunRefusedAsync("cancel", refusal, new { Reason = reason }, fmt);
			else TempData["AccMsg"] = L["The payment run was cancelled and its invoices released"].Value;
			return RedirectToAction(nameof(PaymentRun), new { id });
		}

		/// The bank transfer file of an approved (or paid) run, in the company's supplier file format. A data file for the
		/// bank's portal, not a print: the printed run goes through Report Studio.
		[SessionValidation][HttpGet]
		[AccPerm("pay")]
		public async Task<IActionResult> PaymentRunBankFile(int id, [FromServices] IPaymentRunService pr, [FromServices] MoneyFormat fmt, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (refusal, file) = await pr.BankFileAsync(co, id, ct);
			if (refusal != null || file == null)
			{
				await PaymentRunRefusedAsync("file", refusal ?? new PaymentRunRefusal(null, PaymentRunService.MsgNotFound), null, fmt);
				return RedirectToAction(nameof(PaymentRun), new { id });
			}
			var type = file.FileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ? "text/plain" : "text/csv";
			return File(file.Content, type + "; charset=utf-8", file.FileName);
		}

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> VendorBankAccounts(string? q, bool missing = false, int page = 1, [FromServices] IPaymentRunService pr = null!, CancellationToken ct = default)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			const int size = 25;
			var (rows, total) = await pr.VendorBanksAsync(co, q, missing, page, size, ct);
			ViewBag.Q = q; ViewBag.Missing = missing; ViewBag.Page = Math.Max(1, page); ViewBag.PageSize = size; ViewBag.Total = total;
			ViewBag.CanPay = await _access.CanAsync("pay");
			return View(rows);
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("pay")]
		public async Task<IActionResult> SaveVendorBank(VendorBankForm form, string? q, bool missing, int page, [FromServices] IPaymentRunService pr, [FromServices] MoneyFormat fmt, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await pr.SaveVendorBankAsync(co, form, _access.CurrentEmployeeId(), ct);
			if (refusal != null) await PaymentRunRefusedAsync("bank", refusal, form, fmt);
			else TempData["AccMsg"] = L["The supplier's bank account was saved"].Value;
			return RedirectToAction(nameof(VendorBankAccounts), new { q, missing, page });
		}

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> SupplierFileFormat(CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (format, saved) = await new HrBankFileService(_context).FormatAsync(co, HrBankFileFields.Supplier, ct);
			ViewBag.Saved = saved;
			ViewBag.CanManage = await _access.CanAsync("manage");
			return View(format);
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("manage")]
		public async Task<IActionResult> SaveSupplierFileFormat(string? bankName, string delimiter, bool withBom, bool headerRow, string dateFormat, int decimalPlaces,
			string trailerRow, string fileNamePattern, string? companyAccount, string[]? colField, string[]? colHeader, string[]? colValue, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var cols = new List<HrBankFileColumn>();
			for (int i = 0; i < (colField?.Length ?? 0); i++)
				cols.Add(new HrBankFileColumn { Field = colField![i], Header = colHeader?.ElementAtOrDefault(i)?.Trim() ?? "", Value = colValue?.ElementAtOrDefault(i) });
			// the value date is the run's payment date (PaymentDay is set per run when the file is made), so it is stored as 0
			var (ok, ar, en) = await new HrBankFileService(_context).SaveAsync(co, new Models.Context.Admin.HrBankFileFormat
			{
				Kind = HrBankFileFields.Supplier, BankName = bankName, Delimiter = delimiter == "tab" ? "\t" : delimiter, WithBom = withBom, HeaderRow = headerRow,
				DateFormat = dateFormat ?? "dd/MM/yyyy", DecimalPlaces = decimalPlaces, TrailerRow = trailerRow, FileNamePattern = fileNamePattern ?? "",
				CompanyAccount = companyAccount, PaymentDay = 0,
			}, cols, _access.CurrentEmployeeId(), ct);
			if (ok) TempData["AccMsg"] = L["The supplier file format was saved"].Value;
			else TempData["PrErr"] = "format||" + (EmployeeNames.Arabic ? ar : en);
			return RedirectToAction(nameof(SupplierFileFormat));
		}
	}
}
