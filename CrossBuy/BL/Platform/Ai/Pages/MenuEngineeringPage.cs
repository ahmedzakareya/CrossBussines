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
	// THE MENU-ENGINEERING ASSISTANT — the stars-and-dogs report, read aloud.
	//
	// The screen plots every dish sold this period by popularity × profitability into Star / Plowhorse /
	// Puzzle / Dog. The owner's actual question is not "how many of each" — it is "which dish do I ACT on,
	// and how": a Dog (unpopular AND thin) is a candidate to drop or rework, a Puzzle (profitable but
	// unpopular) is one to push. So the report names those by dish, not just the four counts.
	//
	// It reads the SAME settled-sales + COGS source the screen uses (IPosSalesAnalytics.ItemSalesAsync) and
	// classifies by the SAME rule (qty ≥ average = popular, margin% ≥ average = profitable), so a dish's
	// quadrant can never disagree between the screen and the assistant. Un-costed dishes are counted apart,
	// never guessed — an unknown margin is not a zero one.
	// =================================================================================================
	public sealed class MenuEngineeringPage : IPageAi
	{
		public const string PageKey = "pos.menueng";

		private readonly CrossDbContext _db;
		private readonly IPosSalesAnalytics _analytics;
		public MenuEngineeringPage(CrossDbContext db, IPosSalesAnalytics analytics) { _db = db; _analytics = analytics; }

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopePos;
		public string Action => "view";
		public AskText Title => AskText.Of("تحليل الأصناف", "Menu engineering");
		// DECLARED, NOT COPIED: the path and the URL are read from the menu and the routing
		// table, so a screen that moves takes its own answer with it. See ScreenDirectory.
		private static readonly Screen Me = Screen.At("Pos", "MenuEngineering");
		public AskText Where => Me.Where;
		public string Url => Me.Url;
		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.MenuMix };

		private static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		private static string N(int v) => v.ToString(CultureInfo.InvariantCulture);
		private static string P(decimal v) => v.ToString("0.#", CultureInfo.InvariantCulture);

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var withMargin = await DishesAsync(scope, ct);

			var costed = withMargin.Where(r => r.Pct != null).ToList();
			decimal avgQty = withMargin.Count > 0 ? withMargin.Average(r => r.Qty) : 0m;
			decimal avgPct = costed.Count > 0 ? costed.Average(r => r.Pct!.Value) : 0m;

			int star = 0, plow = 0, puzzle = 0, dog = 0, unknown = 0;
			var dogs = new List<(string Name, decimal Qty, decimal Pct)>();
			var puzzles = new List<(string Name, decimal Qty, decimal Pct)>();
			foreach (var r in withMargin)
			{
				if (r.Pct == null) { unknown++; continue; }
				bool pop = r.Qty >= avgQty, prof = r.Pct.Value >= avgPct;
				if (pop && prof) star++;
				else if (pop && !prof) plow++;
				else if (!pop && prof) { puzzle++; puzzles.Add((r.Name, r.Qty, r.Pct.Value)); }
				else { dog++; dogs.Add((r.Name, r.Qty, r.Pct.Value)); }
			}

			var figures = new List<PageFigure>
			{
				new("star",   AskText.Of("مطلوب ومربح", "Popular & profitable"), N(star)),
				new("plow",   AskText.Of("مطلوب بهامش ضعيف", "Popular, thin margin"), N(plow)),
				new("puzzle", AskText.Of("مربح وقليل الطلب", "Profitable, low demand"), N(puzzle), puzzle > 0),
				new("dog",    AskText.Of("ضعيف — للمراجعة أو الحذف", "Weak — review or drop"), N(dog), dog > 0),
				new("unknown",AskText.Of("بلا تكلفة مُرحَّلة", "Cost not posted"), N(unknown), unknown > 0),
			};

			var findings = new List<PageFinding>();
			foreach (var d in dogs.OrderBy(x => x.Qty).ThenBy(x => x.Pct).Take(3))
				findings.Add(new PageFinding(AskText.Of(
					$"صنف ضعيف: {d.Name} — مبيع {P(d.Qty)}، هامش {P(d.Pct)}٪. مُرشَّح للمراجعة أو الحذف.",
					$"Weak item: {d.Name} — sold {P(d.Qty)}, margin {P(d.Pct)}%. A candidate to rework or drop.")));
			foreach (var p in puzzles.OrderByDescending(x => x.Pct).Take(2))
				findings.Add(new PageFinding(AskText.Of(
					$"مربح وقليل الطلب: {p.Name} — هامش {P(p.Pct)}٪. يستحق ترويجًا أوضح في القائمة.",
					$"Profitable but under-sold: {p.Name} — margin {P(p.Pct)}%. Worth a clearer push on the menu."), false));
			if (unknown > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"{PageSay.Ar(unknown, PageSay.Items)} بلا تكلفة مُرحَّلة، فالهامش غير معروف ولا تصنيف.",
					$"{N(unknown)} item(s) have no posted cost — their margin is unknown and they are unclassified.")));

			AskText spoken;
			int classified = star + plow + puzzle + dog;
			if (classified == 0)
				spoken = AskText.Of("لا توجد مبيعات مُصنَّفة هذا الشهر بعد.", "No classified sales this month yet.");
			else
				spoken = AskText.Of(
					$"هذا الشهر، من {PageSay.Ar(classified, PageSay.Items)} مُصنَّفة: المطلوب والمربح {PageSay.Ar(star, PageSay.Items)}، والضعيف {PageSay.Ar(dog, PageSay.Items)}. ابدأ بالضعيف.",
					$"This month: {N(star)} popular-and-profitable and {N(dog)} weak of {N(classified)} classified dishes. Start with the weak ones.");

			return new PageReport { Answered = true, Spoken = spoken, Figures = figures, Findings = findings };
		}

		// =============================================================================================
		// THE ACTUAL QUESTION, not the screen's summary. Routed here, «ايه اكتر الاصناف ربحية» deserves
		// the ranked dishes — the report answers "how is this screen", which is a different sentence.
		// The ranking follows the WAY it was asked: by profit, by demand, or the weak ones to act on.
		// =============================================================================================
		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			var said = ArabicLexicon.Said(question);
			if (said.Count == 0 || !Hits(said, AskVocabulary.MenuMix)) return null;   // not this screen's subject

			var dishes = await DishesAsync(scope, ct);
			if (dishes.Count == 0)
				return new PageAnswer { Answered = true,
					Spoken = AskText.Of("لا مبيعات لأصناف هذا الشهر بعد.", "No item sales this month yet.") };

			var costed = dishes.Where(d => d.Pct != null).ToList();
			decimal avgQty = dishes.Average(d => d.Qty);
			decimal avgPct = costed.Count > 0 ? costed.Average(d => d.Pct!.Value) : 0m;

			// WHICH WAY DID THEY ASK. Folded substring, because the concept hit already proved it is a
			// menu question — this only picks the ordering, it never decides whether to answer.
			string q = ArabicText.Fold(question);
			bool byProfit = ContainsAny(q, "ربح", "مربح", "هامش", "profit", "margin");
			bool byDrop   = ContainsAny(q, "اوقف", "اشيل", "احذف", "الضعيف", "drop", "worst", "weak", "stop");
			bool bySales  = ContainsAny(q, "مبيع", "طلب", "sold", "sell", "demand", "popular", "best");

			List<Dish> ranked;
			AskText spoken, notes;
			if (byDrop || (!byProfit && !bySales))
			{
				// THE WEAK ONES — under the average on BOTH demand and margin: rework or drop.
				ranked = costed.Where(d => d.Qty < avgQty && d.Pct!.Value < avgPct)
					.OrderBy(d => d.Qty).ThenBy(d => d.Pct!.Value).ToList();
				spoken = ranked.Count == 0
					? AskText.Of("لا يوجد صنف ضعيف هذا الشهر — لا صنف تحت متوسط الطلب والهامش معًا.",
								 "No weak dish this month — nothing is below both the average demand and the average margin.")
					: AskText.Of($"الأصناف الضعيفة (تحت متوسط الطلب والهامش معًا): {N(ranked.Count)}. ابدأ بأضعفها.",
								 $"Weak dishes (below both average demand and margin): {N(ranked.Count)}. Start with the weakest.");
				notes = AskText.Of("ضعيف = مبيعه تحت المتوسط وهامشه تحت المتوسط — مرشّح للمراجعة أو الحذف من القائمة.",
								   "Weak = both demand and margin below average — a candidate to rework or drop from the menu.");
			}
			else if (byProfit)
			{
				ranked = costed.OrderByDescending(d => d.Pct!.Value).ThenByDescending(d => d.Qty).ToList();
				spoken = AskText.Of("الأصناف الأعلى ربحية هذا الشهر، من الأعلى هامشًا.",
									"This month's most profitable dishes, highest margin first.");
				notes = AskText.Of("الترتيب بنسبة الهامش (الإيراد ناقص التكلفة ÷ الإيراد). الأصناف بلا تكلفة مُرحَّلة غير مُدرَجة.",
								   "Ranked by margin percent (revenue minus cost ÷ revenue). Dishes with no posted cost are not listed.");
			}
			else
			{
				ranked = dishes.OrderByDescending(d => d.Qty).ToList();
				spoken = AskText.Of("الأصناف الأكثر طلبًا هذا الشهر، من الأعلى كمية.",
									"This month's most-ordered dishes, highest quantity first.");
				notes = AskText.Of("الترتيب بالكمية المباعة هذا الشهر.", "Ranked by quantity sold this month.");
			}

			var people = ranked.Take(25).Select(d => new PagePerson(
				Name: d.Name,
				Detail: string.Join(" · ", new[]
				{
					IsAr ? $"مبيع {P(d.Qty)}" : $"sold {P(d.Qty)}",
					d.Pct != null ? (IsAr ? $"هامش {P(d.Pct.Value)}٪" : $"margin {P(d.Pct.Value)}%")
								  : (IsAr ? "بلا تكلفة مُرحَّلة" : "no posted cost"),
				}),
				Photo: null, Initials: null,
				Url: "/Pos/MenuEngineering")).ToList();

			var facts = ranked.Take(5).Select(d => IsAr
				? $"{d.Name}: مبيع {P(d.Qty)}" + (d.Pct != null ? $"، هامش {P(d.Pct.Value)}٪" : "، بلا تكلفة مُرحَّلة")
				: $"{d.Name}: sold {P(d.Qty)}" + (d.Pct != null ? $", margin {P(d.Pct.Value)}%" : ", no posted cost")).ToList();

			return new PageAnswer { Answered = true, Spoken = spoken, Notes = notes, Facts = facts, People = people };
		}

		/// This month's dishes with each one's quantity and margin percent — the SAME source and rule
		/// the screen draws, loaded once so the report and the answer can never disagree.
		private async Task<List<Dish>> DishesAsync(AskScope scope, CancellationToken ct)
		{
			int co = scope.CompanyId;
			var f = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
			var toExcl = DateTime.Today.AddDays(1);

			var branchIds = await _db.Branches.AsNoTracking()
				.Where(b => b.CompanyID == co && (b.ActivityPresetCode == "Restaurant" || b.ActivityPresetCode == "Cafe" || b.ActivityPresetCode == null))
				.Select(b => b.ID).ToListAsync(ct);

			var core = branchIds.Count == 0 ? new List<ItemSalesRow>() : await _analytics.ItemSalesAsync(co, branchIds, f, toExcl, ct);

			return core.Select(a =>
			{
				bool known = a.Status != "Unposted";
				decimal margin = a.RevenueFunc - a.Cogs;
				decimal? pct = (known && a.RevenueFunc != 0m) ? Math.Round(margin / a.RevenueFunc * 100m, 1) : (decimal?)null;
				return new Dish(a.ItemId, a.ItemName, a.Qty, pct);
			}).ToList();
		}

		private sealed record Dish(int ItemId, string Name, decimal Qty, decimal? Pct);

		private static bool Hits(HashSet<string> said, string concept)
			=> AskVocabulary.Of(concept).Any(p => ArabicLexicon.Weigh(said, p) > 0);

		private static bool ContainsAny(string folded, params string[] needles)
			=> needles.Any(n => folded.Contains(n, StringComparison.Ordinal));
	}
}
