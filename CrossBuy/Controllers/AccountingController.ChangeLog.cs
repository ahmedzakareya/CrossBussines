using CrossBuy.BL;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers
{
	// ACCOUNTING PHASE 1 (item 21): Settings › Change log. Read-only, accounting `read` like every other accounting
	// report; nothing on this screen writes. The rows come from AccountingAuditInterceptor.
	public partial class AccountingController
	{
		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> ChangeLog(string? q, string? entity, int? actor, string? source, DateTime? from, DateTime? to, int page = 1)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			// an entity or source the screen does not offer is ignored rather than searched for
			if (entity != null && !AccountingChangeLog.EntityLabels.ContainsKey(entity)) entity = null;
			if (source != null && source.Length > 40) source = null;
			if (from.HasValue && to.HasValue && from > to) (from, to) = (to, from);
			var filter = new AccountingChangeLog.Filter(q, entity, actor, from, to, source, page);
			ViewBag.Filter = filter;
			// the people who appear in this company's log, for the person filter
			var actorIds = await _context.AccountingFieldAudits.AsNoTracking()
				.Where(a => a.CompanyID == co && a.ActorEmployeeId != null).Select(a => a.ActorEmployeeId!.Value).Distinct().ToListAsync();
			ViewBag.Actors = await _context.Employee.AsNoTracking().Where(e => actorIds.Contains(e.ID)).OrderBy(e => e.FullName)
				.Select(e => new AccountingChangeLog.Person(e.ID, e.FullName, e.FullNameEn, e.ProfileImage)).ToListAsync();
			return View(await AccountingChangeLog.PageAsync(_context, co, filter));
		}
	}
}
