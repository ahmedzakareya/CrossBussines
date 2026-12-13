using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.Models.Context;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// THE KITCHEN DISPLAY (KDS) ASSISTANT — the pass, read aloud.
	//
	// It owns NO timing of its own. Every number here comes from KdsBoardService.BoardSignalAsync — the
	// SAME computation the kitchen screen draws its ticket colours from (Design owns it) — so the board
	// and the assistant can never disagree. A chef at the pass has three live questions: what is LATE and
	// where, what is READY to carry out, and what is still HELD waiting to fire. Those lead; the station
	// breakdown follows.
	//
	// HONEST ABOUT STALE DATA: a board can carry test orders left open for days, and those make the "late"
	// count read like a kitchen on fire when it is not. When a ticket's age is measured in days, the report
	// says so in its own sentence rather than letting the headline mislead.
	//
	// Authority: Module = Pos, Action = "kitchen" — which PosAccessService maps to IsKitchen(roles)
	// (pos-kitchen or pos-manager), the exact people who can open /pos/kitchen. The on-screen button on the
	// KDS is wired to the Pos Kds-Ai endpoints, gated by the same [PosPerm("kitchen")].
	// =================================================================================================
	public sealed class KdsPage : IPageAi
	{
		public const string PageKey = "pos.kds";
		private const int StaleMinutes = 2880;   // 2 days — past this, a ticket is almost certainly a left-open test order

		private readonly CrossDbContext _db;
		private readonly KdsBoardService _kds;
		public KdsPage(CrossDbContext db, KdsBoardService kds) { _db = db; _kds = kds; }

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopePos;
		public string Action => "kitchen";
		public AskText Title => AskText.Of("شاشة المطبخ", "Kitchen display");
		// DECLARED, NOT COPIED: the path and the URL are read from the menu and the routing
		// table, so a screen that moves takes its own answer with it. See ScreenDirectory.
		private static readonly Screen Me = Screen.At("PosApp", "Kitchen");
		public AskText Where => Me.Where;
		public string Url => Me.Url;
		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.KitchenPass };

		private static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		private static string N(int v) => v.ToString(CultureInfo.InvariantCulture);

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			int co = scope.CompanyId;
			var branches = await _db.Branches.AsNoTracking()
				.Where(b => b.CompanyID == co && (b.ActivityPresetCode == "Restaurant" || b.ActivityPresetCode == "Cafe" || b.ActivityPresetCode == null))
				.Select(b => new { b.ID, b.Name, b.NameAr }).ToListAsync(ct);

			int ready = 0, held = 0, open = 0, late = 0, stale = 0;
			// late stations, carried with their branch for the findings
			var lateStations = new List<(string Branch, string Station, int Late, int Oldest)>();

			foreach (var b in branches)
			{
				KdsBoardSignal sig;
				try { sig = await _kds.BoardSignalAsync(co, b.ID, null); }
				catch { continue; }   // a branch with no kitchen set up simply contributes nothing
				ready += sig.ReadyToServe;
				held += sig.WaitingToFire;
				open += sig.Tickets.Count;
				late += sig.Tickets.Count(t => t.Late);
				stale += sig.Tickets.Count(t => t.AgeMinutes >= StaleMinutes);
				string bn = IsAr ? (string.IsNullOrWhiteSpace(b.NameAr) ? b.Name : b.NameAr) : b.Name;
				foreach (var s in sig.Stations.Where(s => s.Late > 0))
					lateStations.Add((bn, s.Station, s.Late, s.OldestMinutes));
			}

			var figures = new List<PageFigure>
			{
				new("late",  AskText.Of("تذاكر متأخرة", "Late tickets"), N(late), late > 0),
				new("ready", AskText.Of("جاهزة للتقديم", "Ready to serve"), N(ready), ready > 0),
				new("held",  AskText.Of("بانتظار الإطلاق", "Waiting to fire"), N(held)),
				new("open",  AskText.Of("تذاكر مفتوحة", "Open tickets"), N(open)),
			};

			var findings = new List<PageFinding>();
			foreach (var s in lateStations.OrderByDescending(x => x.Late).ThenByDescending(x => x.Oldest).Take(4))
			{
				int mins = s.Oldest;
				string ageAr = PageSay.Wait(mins).Ar;
				string ageEn = mins >= 1440 ? $"{N(mins / 1440)}d" : $"{N(mins)} min";
				findings.Add(new PageFinding(AskText.Of(
					$"متأخر في {s.Station} ({s.Branch}): {PageSay.Ar(s.Late, PageSay.Tickets)}، أقدمها {ageAr}.",
					$"Late at {s.Station} ({s.Branch}): {N(s.Late)} ticket(s), oldest {ageEn}.")));
			}
			if (ready > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"جاهز بالكامل وينتظر الحمل من ممر التقديم: {PageSay.Ar(ready, PageSay.Orders)}.",
					$"{N(ready)} order(s) are fully ready and waiting at the pass."), ready > 0));
			if (stale > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"تنبيه: {PageSay.Ar(stale, PageSay.Tickets)} عمرها أكثر من يومين — غالبًا طلبات تجريبية بقيت مفتوحة، وهي ترفع عدّاد المتأخر. راجعها قبل قراءة الرقم على ظاهره.",
					$"Caveat: {N(stale)} ticket(s) are older than two days — almost certainly left-open test orders, and they inflate the late count. Weigh that before taking the figure at face value."), false));

			AskText spoken;
			if (open == 0)
				spoken = AskText.Of("لا توجد تذاكر مفتوحة على المطبخ الآن.", "No open tickets on the kitchen right now.");
			else if (late > 0)
				spoken = AskText.Of(
					$"على المطبخ: {PageSay.Ar(late, PageSay.Tickets)} متأخرة، والجاهز للتقديم {PageSay.Ar(ready, PageSay.Orders)}." + (stale > 0 ? $" (منها {PageSay.Ar(stale, PageSay.Tickets)} قديمة جدًا، على الأرجح تجريبية.)" : ""),
					$"On the kitchen: {N(late)} late ticket(s) and {N(ready)} order(s) ready to serve." + (stale > 0 ? $" ({N(stale)} are very old, likely test orders.)" : ""));
			else
				spoken = AskText.Of(
					$"المطبخ منضبط: لا تأخير، والجاهز للتقديم {PageSay.Ar(ready, PageSay.Orders)}، وقيد التحضير {PageSay.Ar(open, PageSay.Tickets)}.",
					$"The kitchen is on time: nothing late, {N(ready)} ready and {N(open)} ticket(s) in progress.");

			return new PageReport { Answered = true, Spoken = spoken, Figures = figures, Findings = findings };
		}
	}
}
