using CrossBuy.Models;
using CrossBuy.BL.CrmIdentity;
using CrossBuy.Models.Context.Crm;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using A = CrossBuy.BL.CrmIdentity.CrmAutomationLogic;

namespace CrossBuy.Controllers
{
	// CRM C10 — the automation screens: the rules (with their runs in the last 30 days and the person each runs as),
	// the rule editor (trigger → conditions → actions), and the run log. Reading is open to CRM readers; changing a rule
	// needs CRM "manage", and whoever saves a rule becomes its owner: it runs with that person's rights from then on.
	public partial class CrmController
	{
		public sealed record RuleRow(CrmAutomationRule R, int Runs30, CrossBuy.BL.CrmIdentity.PersonRef? Owner);
		public sealed record RunRow(CrmAutomationRun X, string RuleName, string RecordName, CrossBuy.BL.CrmIdentity.PersonRef? RunAs, CrossBuy.BL.CrmIdentity.PersonRef? Actor = null);
		public sealed record RuleEditorVm(CrmAutomationRule Rule, string? Error, List<(int id, string name)> Sequences, List<(int id, string name)> Tags);

		bool UiAr => System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

		// activeOnly: the rules list, where an owner shown means the rule runs (the engine refuses an inactive owner).
		// The run log shows whoever a past run ran as, active or not.
		async Task<Dictionary<int, CrossBuy.BL.CrmIdentity.PersonRef>> AutoPeopleAsync(int cid, IEnumerable<int?> ids, bool activeOnly = false)
		{
			var set = ids.Where(i => i.HasValue).Select(i => i!.Value).Distinct().ToList();
			if (set.Count == 0) return new();
			var ar = UiAr;
			return (await _context.Employee.AsNoTracking().Where(e => e.EmpCompanyID == cid && set.Contains(e.ID) && (!activeOnly || e.IsActive)).Select(e => new { e.ID, e.FullName, e.FullNameEn, e.ProfileImage }).ToListAsync())
				.ToDictionary(e => e.ID, e => new CrossBuy.BL.CrmIdentity.PersonRef(e.ID, !ar && !string.IsNullOrWhiteSpace(e.FullNameEn) ? e.FullNameEn! : (e.FullName ?? ""), !string.IsNullOrWhiteSpace(e.ProfileImage)));
		}

		[HttpGet] public async Task<IActionResult> AutomationRules()
		{
			var (okCo, cid, denyCo) = await ResolveCompanyAsync();
			if (!okCo) return denyCo;
			var rules = await AutoSvc.GetRulesAsync(cid);
			var counts = await AutoSvc.RunCountsAsync(cid, DateTime.UtcNow.AddDays(-30));
			var people = await AutoPeopleAsync(cid, rules.Select(r => r.OwnerEmployeeId), activeOnly: true);
			ViewBag.CanManage = await _access.CanAsync("manage");
			return View(rules.Select(r => new RuleRow(r, counts.GetValueOrDefault(r.ID), r.OwnerEmployeeId is int o ? people.GetValueOrDefault(o) : null)).ToList());
		}

		[HttpGet][CrossBuy.Models.CrmPerm("manage")]
		public async Task<IActionResult> AutomationRule(int? id)
		{
			var (okCo, cid, denyCo) = await ResolveCompanyAsync();
			if (!okCo) return denyCo;
			var rule = id is > 0 ? (await AutoSvc.GetRulesAsync(cid)).FirstOrDefault(r => r.ID == id) : new CrmAutomationRule { TriggerType = "LeadCreated", IsActive = true };
			if (rule == null) return NotFound();
			// a rule written before C10 opens in the new shape: its stage filter becomes a condition, its action a row
			if (rule.ID > 0 && rule.ActionsJson == null)
			{
				rule.ConditionsJson = A.Write(CrossBuy.BL.CrmAutomationService.ConditionsOf(rule));
				rule.ActionsJson = A.Write(CrossBuy.BL.CrmAutomationService.ActionsOf(rule));
			}
			return View("AutomationRuleEditor", await EditorVmAsync(cid, rule, null));
		}

		async Task<RuleEditorVm> EditorVmAsync(int cid, CrmAutomationRule rule, string? error)
		{
			var ar = UiAr;
			var seqs = (await _context.Set<CrmSequence>().AsNoTracking().Where(s => s.CompanyId == cid && s.Target == "Lead" && s.IsActive).OrderBy(s => s.Name)
				.Select(s => new { s.ID, s.Name, s.NameEn }).ToListAsync()).Select(s => (s.ID, !ar && !string.IsNullOrWhiteSpace(s.NameEn) ? s.NameEn! : s.Name)).ToList();
			var tags = (await TagSvc.GetTagsAsync(cid)).Select(t => (t.ID, t.Name)).ToList();
			return new RuleEditorVm(rule, error, seqs, tags);
		}

		[HttpPost][ValidateAntiForgeryToken][CrossBuy.Models.CrmPerm("manage")]
		public async Task<IActionResult> SaveAutomationRule(int id, string name, string? nameEn, string triggerType, int? triggerAfter,
			string? conditionsJson, string? actionsJson, bool isActive, int sortOrder)
		{
			var (okCo, cid, denyCo) = await ResolveCompanyAsync();
			if (!okCo) return denyCo;
			var dto = new CrmAutomationRule { ID = id, CompanyID = cid, Name = name ?? "", NameEn = nameEn, TriggerType = triggerType ?? "", TriggerAfter = triggerAfter,
				ConditionsJson = conditionsJson, ActionsJson = actionsJson, IsActive = isActive, SortOrder = sortOrder,
				// whoever saves the rule answers for it: it runs with THIS person's CRM rights, never elevated ones
				OwnerEmployeeId = _access.CurrentEmployeeId() };
			var (ok, err, newId) = await AutoSvc.SaveRuleAsync(dto);
			if (!ok) return View("AutomationRuleEditor", await EditorVmAsync(cid, dto, err));
			this.ToastResult(true, UiAr ? "حُفظت القاعدة، وستعمل بصلاحياتك" : "Rule saved — it runs with your rights");
			return RedirectToAction(nameof(AutomationRules));
		}

		[HttpPost][ValidateAntiForgeryToken][CrossBuy.Models.CrmPerm("manage")]
		public async Task<IActionResult> ToggleAutomationRule(int id, bool on)
		{
			var (okCo, cid, denyCo) = await ResolveCompanyAsync();
			if (!okCo) return denyCo;
			var r = await _context.CrmAutomationRules.FirstOrDefaultAsync(x => x.CompanyID == cid && x.ID == id);
			if (r == null) return NotFound();
			r.IsActive = on;
			await _context.SaveChangesAsync();
			this.ToastResult(true, on ? (UiAr ? "فُعّلت القاعدة" : "Rule switched on") : (UiAr ? "أُوقفت القاعدة" : "Rule switched off"));
			return RedirectToAction(nameof(AutomationRules));
		}

		[HttpPost][ValidateAntiForgeryToken][CrossBuy.Models.CrmPerm("manage")]
		public async Task<IActionResult> DeleteAutomationRule(int id)
		{
			var (okCo, cid, denyCo) = await ResolveCompanyAsync();
			if (!okCo) return denyCo;
			await AutoSvc.DeleteRuleAsync(cid, id);
			this.ToastSuccess(L["Rule deleted"].Value);
			return RedirectToAction(nameof(AutomationRules));
		}

		// ---------------- the run log (house cbServerList: q / page / pageSize in, rows out) ----------------
		[HttpGet] public async Task<IActionResult> AutomationRuns(int? ruleId)
		{
			var (okCo, cid, denyCo) = await ResolveCompanyAsync();
			if (!okCo) return denyCo;
			var ar = UiAr;
			ViewBag.Rules = (await AutoSvc.GetRulesAsync(cid)).Select(r => (r.ID, ar || string.IsNullOrWhiteSpace(r.NameEn) ? r.Name : r.NameEn!)).ToList();
			ViewBag.RuleId = ruleId;
			return View();
		}

		/// q: a record number, or words of a rule's name (Arabic or English).
		[HttpGet] public async Task<IActionResult> AutomationRunsData(string? q, int? ruleId, string? result, int page = 1, int pageSize = 25)
		{
			var (okCo, cid, denyCo) = await ResolveCompanyAsync();
			if (!okCo) return denyCo;
			var ar = UiAr;
			var all = await AutoSvc.GetRulesAsync(cid);
			var rules = all.ToDictionary(r => r.ID, r => ar || string.IsNullOrWhiteSpace(r.NameEn) ? r.Name : r.NameEn!);
			IReadOnlyCollection<int>? ids = ruleId is > 0 ? new[] { ruleId.Value } : null;
			int? entityId = null;
			var t = (q ?? "").Trim();
			if (int.TryParse(t, out var n) && n > 0) entityId = n;
			else if (t.Length > 0)
			{
				var words = t.Split(new[] { ' ', ',', '،' }, StringSplitOptions.RemoveEmptyEntries);
				var hit = all.Where(r => words.All(w => r.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || (r.NameEn ?? "").Contains(w, StringComparison.OrdinalIgnoreCase))).Select(r => r.ID);
				ids = (ids ?? all.Select(r => r.ID)).Intersect(hit).ToList();
			}
			var (rows, total) = await AutoSvc.RunsAsync(cid, ids, entityId, result, page, pageSize);
			var people = await AutoPeopleAsync(cid, rows.Select(r => r.RunAsEmployeeId).Concat(rows.Select(r => CrossBuy.BL.CrmIdentity.CrmAutomationLogic.ActorEmployee(r.CausedBy))));
			var names = await RecordNamesAsync(cid, rows, ar);
			SetPaging(total, page, pageSize);
			return PartialView("_AutomationRunRows", rows.Select(x => new RunRow(x,
				rules.GetValueOrDefault(x.RuleId) ?? (ar ? "قاعدة محذوفة #" : "Deleted rule #") + x.RuleId,
				names.GetValueOrDefault((x.EntityType, x.EntityId)) ?? "#" + x.EntityId,
				x.RunAsEmployeeId is int p ? people.GetValueOrDefault(p) : null,
				CrossBuy.BL.CrmIdentity.CrmAutomationLogic.ActorEmployee(x.CausedBy) is int a ? people.GetValueOrDefault(a) : null)).ToList());
		}

		async Task<Dictionary<(string, int), string>> RecordNamesAsync(int cid, List<CrmAutomationRun> rows, bool ar)
		{
			var d = new Dictionary<(string, int), string>();
			var leads = rows.Where(r => r.EntityType == "Lead").Select(r => r.EntityId).Distinct().ToList();
			var opps = rows.Where(r => r.EntityType == "Opportunity").Select(r => r.EntityId).Distinct().ToList();
			var tickets = rows.Where(r => r.EntityType == "Ticket").Select(r => r.EntityId).Distinct().ToList();
			if (leads.Count > 0) foreach (var l in await _context.Leads.AsNoTracking().Where(x => x.CompanyID == cid && leads.Contains(x.ID)).Select(x => new { x.ID, x.Name, x.NameEn }).ToListAsync())
				d[("Lead", l.ID)] = !ar && !string.IsNullOrWhiteSpace(l.NameEn) ? l.NameEn! : l.Name;
			if (opps.Count > 0) foreach (var o in await _context.Opportunities.AsNoTracking().Where(x => x.CompanyID == cid && opps.Contains(x.ID)).Select(x => new { x.ID, x.Title, x.TitleEn }).ToListAsync())
				d[("Opportunity", o.ID)] = !ar && !string.IsNullOrWhiteSpace(o.TitleEn) ? o.TitleEn! : o.Title;
			if (tickets.Count > 0) foreach (var t in await _context.CrmTickets.AsNoTracking().Where(x => x.CompanyID == cid && tickets.Contains(x.ID)).Select(x => new { x.ID, x.Subject, x.SubjectEn }).ToListAsync())
				d[("Ticket", t.ID)] = !ar && !string.IsNullOrWhiteSpace(t.SubjectEn) ? t.SubjectEn! : t.Subject;
			return d;
		}
	}
}
