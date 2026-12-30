using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.Models.Context;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// OPPORTUNITIES (CRM › Opportunities), read aloud: the open pipeline I may see, what is stuck past its
	// expected close, and my follow-ups that are late.
	//
	// THE ROWS ARE THE SCREEN'S ROWS. Every query here is narrowed by the CRM's own owner whitelist
	// (CrmAccessService.VisibleOwnerIdsAsync) with the service's own rule — null sees all, empty sees
	// nothing, an unowned row is everyone's — so a sales rep hears about their deals and a manager about
	// their team's, exactly as the list shows them.
	// =================================================================================================
	public sealed class CrmDealsPage : IPageAi
	{
		public const string PageKey = "crm.opportunities";
		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public CrmDealsPage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeCrm;
		public string Action => "read";
		public AskText Title => AskText.Of("الفرص البيعية", "Opportunities");
		private static Screen Me => Screen.At("Crm", "Opportunities");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		private static string N(int v) => v.ToString(CultureInfo.InvariantCulture);

		/// <summary>Deals by the period the question names (AskPeriod): open ones due to close in it, or won / lost ones.</summary>
		/// <remarks>
		/// «كم صفقة متوقع تتقفل الشهر ده؟» and «وش الصفقات اللي خسرناها الشهر هذا؟» were answered with the whole open
		/// pipeline (live 2026-12-30). Open deals are cut by their expected close date. A won or lost deal keeps NO date of
		/// its own closing, so it is counted by its expected close date too, and the reply says so rather than imply more.
		/// </remarks>
		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			// ONLY ABOUT THIS SCREEN'S OWN SUBJECT (live 2026-12-30: «كم صافي المرتبات الشهر اللي فات؟» was answered by the
			// payments screen, because the sentence named a period). A period alone claims nothing; the sentence must also
			// name what this screen holds, or the page stays silent and the next reading / report has it.
			var folded = AskSearch.Normalise(question);
			if (!new[] { "صفق", "فرص", "فرصه", "deal", "opportunit", "pipeline" }.Any(w => folded.Contains(AskSearch.Normalise(w), StringComparison.Ordinal))) return null;
			var period = AskPeriod.Read(question, DateTime.Today);
			if (period == null) return null;
			bool lost = new[] { "خسر", "خسرنا", "خسرناها", "المفقوده", "lost", "lose" }.Any(w => folded.Contains(AskSearch.Normalise(w), StringComparison.Ordinal));
			bool won = !lost && new[] { "كسبنا", "كسبناها", "ربحنا", "فزنا", "الرابحه", "won", "win" }.Any(w => folded.Contains(AskSearch.Normalise(w), StringComparison.Ordinal));

			var db = _sp.GetRequiredService<CrossDbContext>();
			var visible = await CrmDeals.VisibleAsync(_sp, _context, ct);
			bool ar = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			List<CrmDeals.Deal> deals;
			AskText noun;
			if (lost || won)
			{
				deals = await CrmDeals.ClosedAsync(db, visible, scope.CompanyId, won, ct);
				noun = won ? AskText.Of("صفقات مكسوبة", "won deal(s)") : AskText.Of("صفقات خاسرة", "lost deal(s)");
			}
			else
			{
				deals = await CrmDeals.OpenAsync(db, visible, scope.CompanyId, ct);
				noun = AskText.Of("صفقات مفتوحة يُتوقَّع إغلاقها", "open deal(s) expected to close");
			}
			var hit = deals.Where(d => d.Close is DateTime c && period.Holds(c)).OrderBy(d => d.Close).ToList();
			var value = CrmDeals.Money(hit.Sum(d => d.Amount));
			var byDate = lost || won
				? AskText.Of(" (بحسب تاريخ الإغلاق المتوقع؛ لا يحفظ النظام تاريخ الإغلاق الفعلي)", " (by expected close date; the system keeps no actual closing date)")
				: AskText.Of("", "");
			return new PageAnswer
			{
				Answered = true,
				Spoken = hit.Count == 0
					? AskText.Of($"لا توجد {noun.Ar} خلال {period.Label.Ar}{byDate.Ar}.", $"No {noun.En} for {period.Label.En}{byDate.En}.")
					: AskText.Of($"{noun.Ar} خلال {period.Label.Ar}: {N(hit.Count)}، قيمتها ⁦{value}⁩{byDate.Ar}.",
						$"{N(hit.Count)} {noun.En} for {period.Label.En}, worth {value}{byDate.En}."),
				Facts = hit.Take(8).Select(d => ar
					? $"- {d.Title} — ⁦{CrmDeals.Money(d.Amount)}⁩ — ⁦{d.Close:yyyy-MM-dd}⁩"
					: $"- {d.Shown(false)} — {CrmDeals.Money(d.Amount)} — {d.Close:yyyy-MM-dd}").ToList(),
			};
		}

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var db = _sp.GetRequiredService<CrossDbContext>();
			var visible = await CrmDeals.VisibleAsync(_sp, _context, ct);
			var deals = await CrmDeals.OpenAsync(db, visible, scope.CompanyId, ct);
			var words = CrmDeals.StageWordsFor(_sp);
			var today = DateTime.Today;

			var late = deals.Where(d => d.Close is DateTime c && c.Date < today).OrderBy(d => d.Close).ToList();
			var soon = deals.Where(d => d.Close is DateTime c && c.Date >= today && c.Date <= today.AddDays(30)).ToList();

			var ctx = await _context.TryGetCurrentAsync(ct);
			int lateWork = 0;
			if (ctx?.EmployeeId is int me && me > 0)
				lateWork = await db.Activities.AsNoTracking()
					.CountAsync(a => a.CompanyID == scope.CompanyId && !a.Done && a.OwnerEmployeeId == me && a.DueDate != null && a.DueDate < today, ct);

			var figures = new List<PageFigure>
			{
				new("open", AskText.Of("صفقات مفتوحة", "Open deals"), N(deals.Count)),
				new("value", AskText.Of("قيمتها", "Their value"), CrmDeals.Money(deals.Sum(d => d.Amount))),
				new("soon", AskText.Of("تُغلق خلال 30 يومًا", "Closing within 30 days"), N(soon.Count)),
				new("late", AskText.Of("تجاوزت تاريخ الإغلاق", "Past expected close"), N(late.Count), late.Count > 0),
				new("work", AskText.Of("متابعاتي المتأخرة", "My late follow-ups"), N(lateWork), lateWork > 0),
			};
			foreach (var g in deals.GroupBy(d => d.Stage).OrderBy(g => g.Min(d => d.StageSort)).Take(4))
			{
				var (ar, en) = words(g.Key, null);
				figures.Add(new("st_" + g.Key, AskText.Of(ar, en), N(g.Count())));
			}

			AskText spoken = AskText.Of(
				// NO TWO NUMBERS SIDE BY SIDE: «بقيمة 535,861. 12 منها» rendered as «535,861 12.» — a word between them.
				$"لديك {N(deals.Count)} صفقة مفتوحة، قيمتها ⁦{CrmDeals.Money(deals.Sum(d => d.Amount))}⁩."
					+ (late.Count > 0 ? $" وتجاوز {N(late.Count)} منها تاريخ الإغلاق المتوقع." : "")
					+ (lateWork > 0 ? $" ومتابعاتك المتأخرة: {N(lateWork)}." : ""),
				$"You have {N(deals.Count)} open deal(s) worth {CrmDeals.Money(deals.Sum(d => d.Amount))}."
					+ (late.Count > 0 ? $" {N(late.Count)} are past their expected close." : "")
					+ (lateWork > 0 ? $" {N(lateWork)} of your follow-ups are late." : ""));

			var shown = late.Take(3).Concat(deals.Except(late).OrderByDescending(d => d.Amount).Take(5 - Math.Min(3, late.Count)));
			return new PageReport
			{
				Answered = true,
				Spoken = spoken,
				Figures = figures,
				Findings = shown.Select(d =>
				{
					var (sa, se) = words(d.Stage, d.StageEn);
					bool isLate = late.Contains(d);
					string close(bool ar) => d.Close is DateTime c
						? (ar ? " — الإغلاق " : " — closes ") + "⁦" + c.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "⁩"
						: "";
					return new PageFinding(AskText.Of(
						$"{d.Title} — {sa} — ⁦{CrmDeals.Money(d.Amount)}⁩{close(true)}",
						$"{d.Shown(false)} — {se} — {CrmDeals.Money(d.Amount)}{close(false)}"), isLate);
				}).ToList(),
			};
		}
	}

	/// The open deals one caller may see, and the words for their stages — shared by the report and the acts,
	/// so the panel can never list a deal the act then refuses to find, or the other way round.
	internal static class CrmDeals
	{
		internal sealed record Deal(int Id, string Title, string? TitleEn, string? Account, string? AccountEn,
			string Stage, string? StageEn, int StageSort, int? PipelineId, decimal Amount, DateTime? Close, int? Owner)
		{
			public string Shown(bool ar) => ar || string.IsNullOrWhiteSpace(TitleEn) ? Title : TitleEn!;
			public string AccountShown(bool ar) => ar || string.IsNullOrWhiteSpace(AccountEn) ? (Account ?? "") : AccountEn!;
		}

		internal static string Money(decimal v) => v.ToString("#,0.##", CultureInfo.InvariantCulture);

		internal static async Task<HashSet<int>?> VisibleAsync(IServiceProvider sp, IBusinessContextAccessor contexts, CancellationToken ct)
		{
			var ctx = await contexts.TryGetCurrentAsync(ct);
			if (ctx == null) return new HashSet<int>();
			return await sp.GetRequiredService<CrmAccessService>().VisibleOwnerIdsAsync(ctx, ct);
		}

		/// The service's own visibility rule (CrmService.OwnerVisibleAsync): null sees all, empty sees nothing,
		/// an unowned row is everyone's.
		internal static bool Sees(HashSet<int>? visible, int? owner) =>
			visible == null || (visible.Count > 0 && (owner is not int o || visible.Contains(o)));

		/// Open = not in a won or lost stage, by the stage row when there is one and by the legacy word when not.
		internal static async Task<List<Deal>> OpenAsync(CrossDbContext db, HashSet<int>? visible, int cid, CancellationToken ct)
		{
			var q = db.Opportunities.AsNoTracking().Where(o => o.CompanyID == cid && o.Stage != "Won" && o.Stage != "Lost");
			if (visible != null) q = q.Where(o => visible.Count > 0 && (o.OwnerEmployeeId == null || visible.Contains(o.OwnerEmployeeId.Value)));
			var rows = await (from o in q
							  join s in db.CrmPipelineStages.AsNoTracking() on o.StageId equals (int?)s.ID into sj
							  from s in sj.DefaultIfEmpty()
							  where s == null || (!s.IsWon && !s.IsLost)
							  join a in db.CrmAccounts.AsNoTracking() on o.AccountId equals (int?)a.ID into aj
							  from a in aj.DefaultIfEmpty()
							  orderby o.ID descending
							  select new Deal(o.ID, o.Title, o.TitleEn, a == null ? null : a.Name, a == null ? null : a.NameEn,
								  o.Stage, s == null ? null : s.NameEn, s == null ? 0 : s.Sort, o.PipelineId, o.Amount, o.ExpectedCloseDate, o.OwnerEmployeeId))
							 .Take(500).ToListAsync(ct);
			return rows;
		}

		/// Won (or lost) deals, by the stage row when there is one and by the legacy word when not; same visibility as OpenAsync.
		internal static async Task<List<Deal>> ClosedAsync(CrossDbContext db, HashSet<int>? visible, int cid, bool won, CancellationToken ct)
		{
			var word = won ? "Won" : "Lost";
			var q = db.Opportunities.AsNoTracking().Where(o => o.CompanyID == cid);
			if (visible != null) q = q.Where(o => visible.Count > 0 && (o.OwnerEmployeeId == null || visible.Contains(o.OwnerEmployeeId.Value)));
			return await (from o in q
						  join s in db.CrmPipelineStages.AsNoTracking() on o.StageId equals (int?)s.ID into sj
						  from s in sj.DefaultIfEmpty()
						  where s == null ? o.Stage == word : (won ? s.IsWon : s.IsLost)
						  orderby o.ID descending
						  select new Deal(o.ID, o.Title, o.TitleEn, null, null,
							  o.Stage, s == null ? null : s.NameEn, s == null ? 0 : s.Sort, o.PipelineId, o.Amount, o.ExpectedCloseDate, o.OwnerEmployeeId))
						 .Take(500).ToListAsync(ct);
		}

		/// A stage's two names. The stored name is a CODE the screens localize through the shared resources
		/// («Negotiation» → «تفاوض»); a custom stage the code does not know shows as it was typed.
		internal static Func<string, string?, (string ar, string en)> StageWordsFor(IServiceProvider sp)
		{
			var l = sp.GetService<IStringLocalizer<CrossBuy.SharedResources>>();
			return (name, nameEn) =>
			{
				string In(string culture)
				{
					if (l == null) return name;
					var was = CultureInfo.CurrentUICulture;
					try { CultureInfo.CurrentUICulture = new CultureInfo(culture); var s = l[name]; return s.ResourceNotFound ? name : s.Value; }
					finally { CultureInfo.CurrentUICulture = was; }
				}
				var en = string.IsNullOrWhiteSpace(nameEn) ? name : nameEn!;
				return (In("ar"), en);
			};
		}
	}
}
