using System.Text.Json;
using CrossBuy.BL;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers
{
	// GAPS §19 PHASE 1: the sales reps' daily cash handover. Reading is accounting `read`; receiving the cash is `pay`,
	// the permission of the cash transfer it posts (DoTransfer). A refusal comes back as TempData "RhErr" =
	// "<box>|<field>|<message>" and is shown in red under that field when the box's window reopens with what was typed.
	public partial class AccountingController
	{
		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> RepCashHandover(string? q, int page = 1)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			const int size = 20;
			var svc = new RepCashHandoverService(_context);
			var (rows, total) = await svc.ListAsync(co, q, page, size, DateTime.Today, HttpContext.RequestAborted);
			var receiving = await svc.ReceivingAccountIdsAsync(co, HttpContext.RequestAborted);
			ViewBag.Receiving = (await _context.Accounts.AsNoTracking().Where(a => a.CompanyID == co && receiving.Contains(a.ID) && a.IsActive)
				.OrderBy(a => a.Code).Select(a => new { a.ID, a.Code, a.Name, a.NameEn }).ToListAsync())
				.Select(a => (a.ID, a.Code, Name: System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar" ? a.Name : DisplayName.Or(a.NameEn, a.Name))).ToList();
			ViewBag.Q = q; ViewBag.Page = Math.Max(1, page); ViewBag.PageSize = size; ViewBag.Total = total;
			return View(rows);
		}

		public sealed class RepCashForm
		{
			public int BoxId { get; set; }
			public decimal? Amount { get; set; }
			public int? ToAccountId { get; set; }
			public string? Notes { get; set; }
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("pay")]
		public async Task<IActionResult> ReceiveRepCash(RepCashForm form, [FromServices] MoneyFormat fmt)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await new RepCashHandoverService(_context).ReceiveAsync(_banks, co, form.BoxId, form.Amount, form.ToAccountId, form.Notes,
				_access.CurrentEmployeeId(), DateTime.Today, HttpContext.RequestAborted);
			if (refusal != null)
			{
				await fmt.LoadAsync();
				var args = refusal.Args.Select(a => a is decimal d ? (object)d.ToString(fmt.N) : a).ToArray();
				TempData["RhErr"] = form.BoxId + "|" + refusal.Field + "|" + L[refusal.Message, args].Value;
				TempData["RhForm"] = JsonSerializer.Serialize(form);
			}
			else TempData["AccMsg"] = L["The rep's cash was received and posted"].Value;
			return RedirectToAction(nameof(RepCashHandover));
		}
	}
}
