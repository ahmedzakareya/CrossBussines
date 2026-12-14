using System.Text.Json;
using CrossBuy.BL.TasksHub;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// Tasks hub §10.15 — REQUESTS on the client portal: the customer asks for a kind of work the company opened to customers
	// (TaskTypes.IsPortalRequestable) and follows its progress. Every action resolves the caller's portal context first and
	// hands the CONTEXT to the service, so the company and the customer are never values a request supplies. The customer
	// sees their request (subject, type, date, status, due date), never the internal task. Same shape as Support: a form
	// post and a redirect back; a refusal comes back in TempData and is shown in red under its field.
	public partial class ClientPortalController
	{
		private ITaskRequestService PortalRequests => HttpContext.RequestServices.GetRequiredService<ITaskRequestService>();

		[HttpGet("Requests")]
		public async Task<IActionResult> Requests(string? q, int page = 1, CancellationToken ct = default)
		{
			var me = await _contexts.TryGetCurrentAsync(ct);
			if (me == null) return View("NoAccess");
			const int pageSize = 10;
			var (rows, total) = await PortalRequests.MineAsync(me.CompanyId, null, me.CustomerId, q, page, pageSize, ct);
			int pages = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
			ViewBag.Types = await PortalRequests.TypesAsync(me.CompanyId, portal: true, ct);
			ViewBag.Q = q; ViewBag.Total = total;
			ViewBag.Page = Math.Min(Math.Max(1, page), pages); ViewBag.Pages = pages;
			return View("Requests", rows);
		}

		[HttpPost("Requests")]
		[ValidateAntiForgeryToken]
		public async Task<IActionResult> SubmitPortalRequest(string? typeCode, string? subject, string? details, CancellationToken ct = default)
		{
			var me = await _contexts.TryGetCurrentAsync(ct);
			if (me == null) return View("NoAccess");
			var r = await PortalRequests.SubmitPortalAsync(me, new TaskRequestInput { TypeCode = typeCode, Subject = subject, Details = details }, ct);
			if (!r.Ok)
			{
				bool ar = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
				TempData["PortalRequestErrors"] = JsonSerializer.Serialize(r.Errors.ToDictionary(kv => kv.Key, kv => ar ? kv.Value.Ar : kv.Value.En));
				TempData["PortalRequestType"] = typeCode; TempData["PortalRequestSubject"] = subject; TempData["PortalRequestDetails"] = details;
				return RedirectToAction(nameof(Requests));
			}
			TempData["PortalRequestSent"] = r.RequestId;
			return RedirectToAction(nameof(Requests));
		}
	}
}
