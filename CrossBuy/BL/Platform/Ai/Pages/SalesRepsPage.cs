using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.Models.Context;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// THE SALES-REPS ASSISTANT — the field force, read aloud (GAPS §19).
	//
	// A sales manager asks four things of the reps: is today's round being worked, is the month on
	// pace for its targets, how much cash is still in the reps' hands, and what is sitting in the vans.
	// Each answer comes from the service its own screen uses — SalesRepRouteService for visits and
	// targets, RepCashHandoverService for the cash (the ledger balance of the custody boxes),
	// SalesRepVanService for the vans — so the assistant and the screens never disagree.
	//
	// The loudest finding is the cash: money in a rep's box at the end of the day is the one figure
	// here that can walk away. The next is the pace: a month is judged by the share of it gone, not
	// by the total, so a rep at 40% on the 10th is ahead and at 40% on the 25th is behind.
	// =================================================================================================
	public sealed class SalesRepsPage : IPageAi
	{
		public const string PageKey = "inventory.salesreps";

		private readonly CrossDbContext _db;
		public SalesRepsPage(CrossDbContext db) => _db = db;

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeInventory;
		// the rep screens are inventory "manage" (routes, visits, performance, targets, vans): the report is no wider
		public string Action => InventoryPageActions.Manage;
		public AskText Title => AskText.Of("المندوبون", "Sales reps");
		private static readonly Screen Me = Screen.At("SalesRep", "Performance");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.SalesReps };

		private static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		private static string N(int v) => v.ToString(CultureInfo.InvariantCulture);
		private static string M(decimal v) => v.ToString("#,##0.000", CultureInfo.InvariantCulture);   // as the rep screens show money
		private static string P(decimal? v) => v == null ? "—" : v.Value.ToString("0.#", CultureInfo.InvariantCulture) + "%";

		/// The share of the month gone by the end of `today`, in percent: the pace a month's target is judged by.
		public static decimal MonthPace(DateTime today) =>
			Math.Round((decimal)today.Day / DateTime.DaysInMonth(today.Year, today.Month) * 100m, 1);

		/// Reps behind the month's pace: a target for the period, and an achievement under the share of the month gone.
		public static int BehindPace(IEnumerable<SalesRepRouteService.RepPerformance> month, decimal pace) =>
			month.Count(r => r.Target > 0 && (r.Achievement ?? 0m) < pace);

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var today = DateTime.Today;
			var m0 = new DateTime(today.Year, today.Month, 1);
			var reps = new SalesRepRouteService(_db);
			var day = await reps.PerformanceAsync(scope.CompanyId, today, today, null, IsAr, ct);
			var month = await reps.PerformanceAsync(scope.CompanyId, m0, today, null, IsAr, ct);
			var (cash, _) = await new RepCashHandoverService(_db).ListAsync(scope.CompanyId, null, 1, 500, today, ct);
			var (vans, _) = await new SalesRepVanService(_db).ListAsync(scope.CompanyId, null, 1, 500, ct);

			int planned = day.Sum(r => r.Planned), done = day.Sum(r => r.Done), open = day.Sum(r => r.Open);
			decimal monthValue = month.Sum(r => r.OrderValue), monthTarget = month.Sum(r => r.Target);
			decimal? monthPct = monthTarget > 0 ? Math.Round(monthValue / monthTarget * 100m, 1) : null;
			var pace = MonthPace(today);
			int behind = BehindPace(month, pace);
			var holders = cash.Where(c => c.Balance > 0).ToList();
			decimal held = holders.Sum(c => c.Balance);
			decimal vanValue = vans.Sum(v => v.Value);

			var figures = new List<PageFigure>
			{
				new("today", AskText.Of("زيارات اليوم", "Today's visits"), $"{N(done)} / {N(planned)}", open > 0),
				new("month", AskText.Of("طلبيات الشهر", "Orders this month"), M(monthValue)),
				new("achieved", AskText.Of("تحقيق هدف الشهر", "Month target achieved"), P(monthPct), behind > 0),
				new("behind", AskText.Of("مندوبون خلف الوتيرة", "Reps behind pace"), N(behind), behind > 0),
				new("cash", AskText.Of("نقدية لدى المندوبين", "Cash held by reps"), M(held), held > 0),
				new("vans", AskText.Of("قيمة ما في السيارات", "Stock in the vans"), M(vanValue)),
			};

			var findings = new List<PageFinding>();
			if (held > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"لدى {PageSay.Ar(holders.Count, Reps)} نقدية قدرها {M(held)} لم تُسلَّم بعد — استلمها من «تسليم نقدية المندوبين».",
					$"{N(holders.Count)} rep(s) still hold {M(held)} in cash — receive it on Rep cash handover.")));
			if (behind > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"{PageSay.Ar(behind, Reps)} دون وتيرة الشهر ({P(pace)} من الشهر مضى).",
					$"{N(behind)} rep(s) are below the month's pace ({P(pace)} of the month has gone).")));
			if (open > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"{PageSay.Ar(open, PageSay.Visits)} اليوم لم تُغلق بعد.",
					$"{N(open)} of today's visits are still open."), false));
			if (monthTarget <= 0 && month.Count > 0)
				findings.Add(new PageFinding(AskText.Of(
					"لا أهداف لهذا الشهر — حدّدها من «أهداف المندوبين» ليُقاس الأداء عليها.",
					"No targets for this month — set them on Rep targets so performance is measured against them."), false));

			AskText spoken = month.Count == 0 && planned == 0 && held == 0
				? AskText.Of("لا زيارات ولا طلبيات للمندوبين هذا الشهر، ولا نقدية لديهم.",
							 "No rep visits or orders this month, and no cash in their hands.")
				: AskText.Of(
					(planned == 0 ? "لا زيارات مخطّطة اليوم. الشهر:" : $"اليوم: تمت {N(done)} من {N(planned)} زيارة. الشهر:") + $" طلبيات بقيمة {M(monthValue)}" + (monthPct != null ? $"، أي {P(monthPct)} من الهدف" : "") +
						(held > 0 ? $"، ولدى المندوبين نقدية {M(held)} لم تُسلَّم." : "."),
					(planned == 0 ? "No visits planned today. This month:" : $"Today: {N(done)} of {N(planned)} visits done. This month:") + $" orders worth {M(monthValue)}" + (monthPct != null ? $", {P(monthPct)} of target" : "") +
						(held > 0 ? $", and the reps still hold {M(held)} in cash." : "."));

			return new PageReport { Answered = true, Spoken = spoken, Figures = figures, Findings = findings };
		}

		private static readonly PageSay.ArNoun Reps = new("لا مندوبين", "مندوب واحد", "مندوبان", "مندوبين", "مندوبًا");
	}
}
