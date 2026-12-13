using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.Models.Context;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Platform.Ai.Agents
{
	// =================================================================================================
	// SUPPLIERS PAST DUE — for whoever may pay suppliers.
	//
	// THE FIGURE IS THE AGING'S. IPayableService.AgingAsync is the one place a supplier's open balance is
	// worked out (posted invoices, less payments and returns, oldest first); "past due" is what it puts beyond
	// thirty days — the standard terms. Nothing here recomputes a balance.
	//
	// THE SENTENCE NAMES NO METHOD AND NO ACCOUNT. Cash or bank, and from which account, is the payer's
	// decision: the plan asks for them, exactly as it does when somebody types the sentence themselves.
	// =================================================================================================
	public sealed class PayablesOverdueAgent : IAssistantAgent
	{
		public const int MaxSuppliers = 5;
		private readonly IPayableService _ap;
		private readonly CrossDbContext _db;
		public PayablesOverdueAgent(IPayableService ap, CrossDbContext db) { _ap = ap; _db = db; }

		public string Key => "agent.payables.overdue";
		public string Act => "acc.payment";
		public AskText Title => AskText.Of("مستحقات موردين متأخرة", "Suppliers past due");

		public async Task<IReadOnlyList<AgentFinding>> FindAsync(int companyId, DateTime today, CancellationToken ct)
		{
			var aging = await _ap.AgingAsync(companyId, today);
			var late = aging.Select(r => (r.PartyId, Due: r.D30 + r.D60 + r.D90, Oldest: r.D90 > 0 ? 90 : r.D60 > 0 ? 60 : 30))
				.Where(r => r.Due > 0).OrderByDescending(r => r.Due).Take(MaxSuppliers).ToList();
			if (late.Count == 0) return Array.Empty<AgentFinding>();

			// The names from the vendor rows themselves: the aging names in the CURRENT culture, and a worker has none.
			var ids = late.Select(l => l.PartyId).ToList();
			var names = await _db.Vendors.AsNoTracking().Where(v => v.CompanyID == companyId && ids.Contains(v.ID))
				.Select(v => new { v.ID, v.Name, v.NameEn }).ToDictionaryAsync(v => v.ID, ct);

			var found = new List<AgentFinding>();
			foreach (var l in late)
			{
				if (!names.TryGetValue(l.PartyId, out var v)) continue;
				var en = string.IsNullOrWhiteSpace(v.NameEn) ? v.Name : v.NameEn!;
				var amount = Figure(l.Due);
				found.Add(new AgentFinding(null,
					AskText.Of($"مستحق متأخر للمورد «{v.Name}»", $"Past due to “{en}”"),
					AskText.Of($"على الشركة ⁦{amount}⁩ للمورد «{v.Name}» مضى عليها أكثر من {l.Oldest} يومًا. جهّزتُ سند الدفع؛ افتحه لتختار الطريقة والحساب ثم تؤكد.",
						$"{amount} owed to “{en}” is more than {l.Oldest} days old. The payment is prepared: open it to choose the method and account, then confirm."),
					AskText.Of($"ادفع {amount} للمورد {v.Name}", $"Pay {amount} to supplier {en}"),
					$"vendor:{v.ID}"));
			}
			return found;
		}

		/// An amount as a person would say it: no thousands separator, no trailing zeros («1250.5», «175»).
		public static string Figure(decimal d) => d.ToString("0.###", CultureInfo.InvariantCulture);
	}

	// =================================================================================================
	// DEALS GONE QUIET — for the deal's owner.
	//
	// An open deal (not Won, not Lost) with nothing logged against it for two weeks and nothing booked ahead is
	// the one that is lost without anybody deciding to lose it. The agent prepares a follow-up for TOMORROW; the
	// owner confirms it, changes it, or ignores it.
	//
	// NOT A SECOND REMINDER. CrmReminderHostedService reminds about follow-ups that EXIST; this is about deals
	// that have none.
	// =================================================================================================
	public sealed class CrmIdleDealsAgent : IAssistantAgent
	{
		public const int QuietDays = 14;
		public const int MaxPerOwner = 3;
		private readonly CrossDbContext _db;
		public CrmIdleDealsAgent(CrossDbContext db) { _db = db; }

		public string Key => "agent.crm.idle";
		public string Act => "crm.activity.log";
		public AskText Title => AskText.Of("صفقات بلا متابعة", "Deals gone quiet");

		public async Task<IReadOnlyList<AgentFinding>> FindAsync(int companyId, DateTime today, CancellationToken ct)
		{
			var since = today.AddDays(-QuietDays);
			var open = await _db.Opportunities.AsNoTracking()
				.Where(o => o.CompanyID == companyId && o.OwnerEmployeeId != null
					&& o.Stage != "Won" && o.Stage != "Lost"
					&& (o.CreatedAt == null || o.CreatedAt < since))
				.Select(o => new { o.ID, o.Title, o.TitleEn, Owner = o.OwnerEmployeeId!.Value, o.CreatedAt })
				.ToListAsync(ct);
			if (open.Count == 0) return Array.Empty<AgentFinding>();

			var ids = open.Select(o => o.ID).ToList();
			// anything logged lately, or anything still to do — either way the deal is being looked after
			var tended = await _db.Activities.AsNoTracking()
				.Where(a => a.CompanyID == companyId
					&& (a.OpportunityId != null && ids.Contains(a.OpportunityId.Value)
						|| a.EntityType == "Opportunity" && a.EntityId != null && ids.Contains(a.EntityId.Value))
					&& (a.CreatedAt >= since || (!a.Done && a.DueDate >= today)))
				.Select(a => a.OpportunityId ?? a.EntityId!.Value).Distinct().ToListAsync(ct);
			var quiet = open.Where(o => !tended.Contains(o.ID)).ToList();
			if (quiet.Count == 0) return Array.Empty<AgentFinding>();

			var found = new List<AgentFinding>();
			foreach (var mine in quiet.GroupBy(o => o.Owner))
				foreach (var o in mine.OrderBy(o => o.CreatedAt ?? DateTime.MinValue).Take(MaxPerOwner))
				{
					var titleEn = string.IsNullOrWhiteSpace(o.TitleEn) ? o.Title : o.TitleEn!;
					found.Add(new AgentFinding(o.Owner,
						AskText.Of($"صفقة بلا متابعة: «{o.Title}»", $"Deal gone quiet: “{titleEn}”"),
						AskText.Of($"لم يُسجَّل شيء على صفقة «{o.Title}» منذ أكثر من {QuietDays} يومًا، ولا متابعة قادمة. جهّزتُ متابعة لغدٍ؛ افتحها لتؤكد أو تعدّل.",
							$"Nothing has been logged on “{titleEn}” for more than {QuietDays} days, and no follow-up is booked. A follow-up for tomorrow is prepared: open it to confirm or change it."),
						// THE DEAL, NOT ITS ACCOUNT: a deal is usually named after its customer, and naming both made the act
						// ask «with which?» — the follow-up belongs on the deal, which is what went quiet.
						AskText.Of($"أضف متابعة مع {o.Title} غدًا", $"Add a follow-up with {titleEn} tomorrow"),
						$"deal:{o.ID}"));
				}
			return found;
		}
	}
}
