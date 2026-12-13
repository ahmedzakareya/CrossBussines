using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.Models.Context;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// =================================================================================================
	// THE MATERIALITY RULE, IN ONE PLACE.
	//
	// A receipt, a payment or a journal entry at or above the company's approval threshold may only be
	// recorded by a ChiefAccountant. The rule lived as two private helpers inside AccountingController,
	// which was fine while the screen was the only door. The page assistant is a second door, and a
	// second COPY of the rule is how the two start to disagree — so both now ask here.
	// =================================================================================================
	public static class AccountingApproval
	{
		public const string ChiefRole = "ChiefAccountant";

		/// The company's threshold, or 0 when none is set (0 means no amount needs the chief).
		public static async Task<decimal> ThresholdAsync(CrossDbContext db, int companyId, CancellationToken ct = default)
			=> (await db.AccountingSettings.AsNoTracking().Where(s => s.CompanyID == companyId)
				.Select(s => (decimal?)s.ApprovalThreshold).FirstOrDefaultAsync(ct)) ?? 0m;

		/// Does this amount, against this threshold, need the chief accountant?
		public static bool NeedsChief(decimal threshold, decimal amount) => threshold > 0 && amount >= threshold;

		public static async Task<bool> IsChiefAsync(IAccountingAccessService access)
			=> (await access.MyRolesAsync()).Contains(ChiefRole);

		/// Is this employee a chief accountant IN THIS COMPANY? Read from the role table directly, so a
		/// caller with no browser session (the REST API) gets the same answer as the screen.
		public static async Task<bool> IsChiefAsync(CrossDbContext db, int companyId, int? employeeId, CancellationToken ct = default)
			=> employeeId is > 0 && await db.AccountingUserRoles.AsNoTracking()
				.AnyAsync(r => r.CompanyID == companyId && r.EmployeeId == employeeId && r.Role == ChiefRole, ct);

		// ---------------------------------------------------------------------------------------------
		// THE JOURNAL RULE — one decision for every door a person can post or reverse a journal through:
		// the screen (AccountingController), the REST API (AccountingApiController) and the page assistant.
		// The API used to post with no threshold and no segregation check at all, so any `post` holder
		// could self-approve a material entry the screen would have stopped.
		//
		//   * CreateAndPost of a material entry → it is saved as a DRAFT instead; its creator can never be
		//     the one who approves it.
		//   * PostDraft or Reverse of a material entry → only a chief accountant, and never the person who
		//     created the entry (segregation of duties).
		//   * Below the threshold (or with no threshold set) → allowed.
		// ---------------------------------------------------------------------------------------------
		public enum JournalAct { CreateAndPost, PostDraft, Reverse }

		public sealed record JournalDecision(bool Allowed, bool ForceDraft, string? Refusal, decimal Total)
		{
			public static JournalDecision Allow(decimal total) => new(true, false, null, total);
			public static JournalDecision Draft(decimal total) => new(false, true, null, total);
			public static JournalDecision Refuse(string why, decimal total) => new(false, false, why, total);
		}

		// English keys, localized by the caller (the screen through L[...], with Total as {0}).
		public const string ChiefRequired = "The entry ({0:N2}) exceeds the approval threshold — the chief accountant's approval is required";
		public const string CreatorCannotApprove = "Segregation of duties: the entry's creator cannot approve it — another chief accountant is required";
		public const string CreatorCannotReverse = "Segregation of duties: the entry's creator cannot reverse it — another chief accountant is required";

		public static async Task<JournalDecision> DecideJournalAsync(
			CrossDbContext db, int companyId, JournalAct act, decimal total, int? creatorId, int? actorId, CancellationToken ct = default)
		{
			if (!NeedsChief(await ThresholdAsync(db, companyId, ct), total)) return JournalDecision.Allow(total);
			if (act == JournalAct.CreateAndPost) return JournalDecision.Draft(total);
			if (!await IsChiefAsync(db, companyId, actorId, ct)) return JournalDecision.Refuse(ChiefRequired, total);
			if (creatorId != null && creatorId == actorId)
				return JournalDecision.Refuse(act == JournalAct.Reverse ? CreatorCannotReverse : CreatorCannotApprove, total);
			return JournalDecision.Allow(total);
		}

		/// The same decision for an EXISTING entry, read inside its company. Null when the entry is not
		/// this company's — the caller answers "not found".
		public static async Task<JournalDecision?> DecideForEntryAsync(
			CrossDbContext db, int companyId, int entryId, JournalAct act, int? actorId, CancellationToken ct = default)
		{
			var e = await db.JournalEntries.AsNoTracking().Where(x => x.ID == entryId && x.CompanyID == companyId)
				.Select(x => new { x.CreatedBy, Total = db.JournalEntryLines.Where(l => l.JournalEntryId == x.ID).Sum(l => (decimal?)l.Debit) ?? 0m })
				.FirstOrDefaultAsync(ct);
			if (e == null) return null;
			return await DecideJournalAsync(db, companyId, act, e.Total, e.CreatedBy, actorId, ct);
		}
	}
}
