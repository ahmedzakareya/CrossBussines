using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.Models.Context;
using CrossBuy.Models.Platform;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// THE INCOME STATEMENT BY BRANCH, read aloud (Accounting › Financial reports, accounting item 17).
	//
	//   · «أي فرع حقق أعلى ربح هذا العام؟»     → the branches ranked by net profit
	//   · «ما صافي ربح الفرع X؟»               → that branch's revenue, expenses and net, and its share
	//   · «كم من الإيراد بلا فرع؟»              → what carries no branch, and why
	//
	// EVERY FIGURE IS BranchPnl.LoadAsync's — the screen's own call, with the screen's own default window
	// (the fiscal year to today) and the company's functional decimals. Nothing is re-summed here.
	//
	// «بدون فرع» IS SAID, NEVER HIDDEN. Entries written before journal lines carried a branch have none, so
	// most of the history sits in that column. A ranking that left it out would crown a branch with a small
	// share of the business; every answer that ranks or totals says how much carries no branch.
	// =================================================================================================
	public sealed class AccBranchPnlPage : IPageAi
	{
		public const string PageKey = "acc.branchpnl";
		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public AccBranchPnlPage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.BranchProfit };
		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeAccounting;
		/// Accounting `read`, the [AccPerm("read")] on IncomeStatementByBranch.
		public string Action => "read";
		public AskText Title => AskText.Of("قائمة الدخل حسب الفرع", "Income statement by branch");
		private static readonly Screen Me = Screen.At("Accounting", "IncomeStatementByBranch");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		/// The window a sentence names: this month, last year, else the fiscal year to today (the screen's default).
		public enum Window { Year, Month, LastYear }
		public static Window WindowSaid(string? question)
		{
			var f = ArabicText.Fold(question ?? "").ToLowerInvariant();
			if (f.Contains("هذا الشهر") || f.Contains("الشهر ده") || f.Contains("الشهر الحالي") || f.Contains("this month")) return Window.Month;
			if (f.Contains("العام الماضي") || f.Contains("السنه الماضيه") || f.Contains("السنه اللي فاتت") || f.Contains("last year")) return Window.LastYear;
			return Window.Year;
		}

		public static bool AsksBest(string? q) => Has(q, "اعلي", "اعلى", "افضل", "اكثر", "اكبر", "best", "most", "highest", "top");
		public static bool AsksWorst(string? q) => Has(q, "اقل", "اسوا", "اضعف", "خساره", "خسر", "يخسر", "worst", "least", "lowest", "loss", "losing");
		public static bool AsksUnbranched(string? q)
		{
			var f = ArabicText.Fold(q ?? "").ToLowerInvariant();
			return f.Contains("بدون فرع") || f.Contains("بلا فرع") || f.Contains("من غير فرع") || f.Contains("ليس له فرع")
				|| f.Contains("without a branch") || f.Contains("no branch") || f.Contains("unbranched") || f.Contains("without branch");
		}
		private static bool Has(string? q, params string[] stems)
		{
			var words = ArabicText.Words(q);
			return words.Any(w => stems.Any(s => w.Contains(s, StringComparison.Ordinal)));
		}

		/// The branch column a sentence names: the one whose name's words the sentence carries most of. Exposed for the tests.
		public static BranchPnlColumn? BranchNamed(string? question, IReadOnlyList<BranchPnlColumn> columns)
		{
			var said = ArabicText.Words(question).Select(ArabicLexicon.NameSafeStem).Where(w => w.Length > 1).ToHashSet(StringComparer.Ordinal);
			var generic = new HashSet<string>(new[] { "فرع", "الفرع", "branch" }.Select(w => ArabicLexicon.NameSafeStem(ArabicText.Fold(w))), StringComparer.Ordinal);
			int Hits(BranchPnlColumn c) => ArabicText.Words(c.NameAr + " " + c.NameEn).Select(ArabicLexicon.NameSafeStem)
				.Where(w => w.Length > 1 && !generic.Contains(w)).Distinct().Count(said.Contains);
			var scored = columns.Where(c => c.BranchId != null).Select(c => (c, n: Hits(c))).Where(x => x.n > 0).ToList();
			if (scored.Count == 0) return null;
			int best = scored.Max(x => x.n);
			var top = scored.Where(x => x.n == best).ToList();
			return top.Count == 1 ? top[0].c : null;
		}

		private static string M(decimal v, int dp) => "⁦" + v.ToString("#,0." + new string('0', Math.Max(0, dp)), CultureInfo.InvariantCulture).TrimEnd('.') + "⁩";
		/// A share in percent, to 0.1. A part that is not the whole never rounds to 100% (nor a non-zero part to 0%):
		/// live, 130,071.107 of 130,107.032 said «100%» beside two branches that had revenue.
		public static string Pct(decimal part, decimal whole)
		{
			if (whole == 0) return "—";
			decimal r = Math.Round(part * 100m / whole, 1, MidpointRounding.AwayFromZero);
			if (part != whole && r == 100m) r = 99.9m;
			if (part != 0 && r == 0m) r = part * whole > 0 ? 0.1m : -0.1m;
			return "⁦" + r.ToString("0.#", CultureInfo.InvariantCulture) + "%⁩";
		}
		private static AskText Name(BranchPnlColumn c) => c.BranchId == null
			? AskText.Of("بدون فرع", "No branch")
			: AskText.Of(c.NameAr, DisplayName.Or(c.NameEn, c.NameAr));
		private static AskText Span(BranchIncomeStatement st) => AskText.Of(
			$"من ⁦{st.From:yyyy-MM-dd}⁩ إلى ⁦{st.To:yyyy-MM-dd}⁩", $"from {st.From:yyyy-MM-dd} to {st.To:yyyy-MM-dd}");

		/// <summary>An expense total in words. A credit balance (a reversal or a credit in an expense account exceeds
		/// the debits) is said as a net credit, never as a "-1,014" expense.</summary>
		public static AskText Expense(decimal exp, int dp) => exp < 0
			? AskText.Of($"مصروف صافيه دائن {M(-exp, dp)}", $"expenses with a net credit of {M(-exp, dp)}")
			: AskText.Of($"مصروف {M(exp, dp)}", $"expenses {M(exp, dp)}");

		/// <summary>A net figure in words: profit, or a loss said as a positive amount.</summary>
		public static AskText Net(decimal net, int dp) => net < 0
			? AskText.Of($"صافي خسارة {M(-net, dp)}", $"net loss {M(-net, dp)}")
			: AskText.Of($"صافي ربح {M(net, dp)}", $"net profit {M(net, dp)}");

		/// <summary>What carries no branch, as one sentence — or null when everything carries one.</summary>
		public static AskText? Unbranched(BranchIncomeStatement st)
		{
			decimal rev = st.RevenueOf(null), exp = st.ExpensesOf(null);
			if (rev == 0 && exp == 0) return null;
			int dp = st.Decimals;
			AskText e = Expense(exp, dp), n = Net(st.NetOf(null), dp);
			return AskText.Of(
				$"بدون فرع: إيراد {M(rev, dp)} ({Pct(rev, st.RevenueTotal)} من الإيراد) و{e.Ar}، و{n.Ar}. القيود المسجّلة قبل أن تحمل سطور القيد فرعًا تظهر هنا، فلا يدل هذا العمود على فرع بعينه.",
				$"With no branch: revenue {M(rev, dp)} ({Pct(rev, st.RevenueTotal)} of revenue) and {e.En}, {n.En}. Entries written before journal lines carried a branch show here, so this column is no particular branch.");
		}

		/// <summary>The answer to a question, from the statement alone. Pure: exposed for the tests.</summary>
		public static (AskText Spoken, List<AskText> Facts) Say(BranchIncomeStatement st, string? question)
		{
			int dp = st.Decimals;
			var facts = new List<AskText>();
			var branches = st.Columns.Where(c => c.BranchId != null).ToList();
			var none = Unbranched(st);
			string Tail(AskText? t, bool ar) => t == null ? "" : " " + (ar ? t.Ar : t.En);

			if (st.Columns.Count == 0)
				return (AskText.Of($"لا إيراد ولا مصروف مرحّل {Span(st).Ar}.", $"No revenue or expense is posted {Span(st).En}."), facts);

			if (AsksUnbranched(question))
				return (none ?? AskText.Of($"كل الإيراد والمصروف {Span(st).Ar} يحمل فرعًا.", $"All revenue and expense {Span(st).En} carries a branch."), facts);

			if (BranchNamed(question, st.Columns) is BranchPnlColumn one)
			{
				var n = Name(one);
				decimal rev = st.RevenueOf(one.BranchId), exp = st.ExpensesOf(one.BranchId), net = st.NetOf(one.BranchId);
				AskText e = Expense(exp, dp), nt = Net(net, dp);
				return (AskText.Of(
					$"{n.Ar} {Span(st).Ar}: إيراد {M(rev, dp)}، و{e.Ar}، و{nt.Ar} — {Pct(rev, st.RevenueTotal)} من إيراد الشركة.{Tail(none, true)}",
					$"{n.En} {Span(st).En}: revenue {M(rev, dp)}, {e.En}, {nt.En} — {Pct(rev, st.RevenueTotal)} of the company's revenue.{Tail(none, false)}"), facts);
			}

			foreach (var c in branches.OrderByDescending(c => st.NetOf(c.BranchId)))
			{
				var n = Name(c);
				var nt = Net(st.NetOf(c.BranchId), dp);
				facts.Add(AskText.Of($"• {n.Ar}: {nt.Ar} (إيراد {M(st.RevenueOf(c.BranchId), dp)})",
					$"• {n.En}: {nt.En} (revenue {M(st.RevenueOf(c.BranchId), dp)})"));
			}

			if (branches.Count == 0)
			{
				bool rank = AsksBest(question) || AsksWorst(question);
				return (AskText.Of($"لا فرع يحمل حركة {Span(st).Ar}؛ كل الإيراد والمصروف بدون فرع{(rank ? "، فلا يمكن ترتيب الفروع" : "")}.{Tail(none, true)}",
					$"No branch carries activity {Span(st).En}; all revenue and expense has no branch{(rank ? ", so branches cannot be ranked" : "")}.{Tail(none, false)}"), facts);
			}

			if (AsksWorst(question) && branches.Count > 0)
			{
				var w = branches.OrderBy(c => st.NetOf(c.BranchId)).First();
				decimal net = st.NetOf(w.BranchId);
				return (AskText.Of($"أضعف فرع {Span(st).Ar}: {Name(w).Ar}، صافي {(net < 0 ? "خسارته" : "ربحه")} {M(Math.Abs(net), dp)}.{Tail(none, true)}",
					$"The weakest branch {Span(st).En}: {Name(w).En}, net {(net < 0 ? "loss" : "profit")} {M(Math.Abs(net), dp)}.{Tail(none, false)}"), facts);
			}
			if (AsksBest(question) && branches.Count > 0)
			{
				var b = branches.OrderByDescending(c => st.NetOf(c.BranchId)).First();
				return (AskText.Of($"أعلى فرع ربحًا {Span(st).Ar}: {Name(b).Ar}، {Net(st.NetOf(b.BranchId), dp).Ar} من إيراد {M(st.RevenueOf(b.BranchId), dp)}.{Tail(none, true)}",
					$"The most profitable branch {Span(st).En}: {Name(b).En}, {Net(st.NetOf(b.BranchId), dp).En} on revenue of {M(st.RevenueOf(b.BranchId), dp)}.{Tail(none, false)}"), facts);
			}

			var total = Net(st.NetTotal, dp);
			return (AskText.Of($"الشركة {Span(st).Ar}: {total.Ar} على إيراد {M(st.RevenueTotal, dp)}. عدد الفروع التي تحمل حركة: {AccSay.N(branches.Count)}، وترتيبها في الأرقام أدناه.{Tail(none, true)}",
				$"The company {Span(st).En}: {total.En} on revenue of {M(st.RevenueTotal, dp)}. Branches with activity: {branches.Count}, ranked in the figures below.{Tail(none, false)}"), facts);
		}

		private async Task<BranchIncomeStatement?> LoadAsync(string? question, CancellationToken ct)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return null;
			var db = _sp.GetRequiredService<CrossDbContext>();
			var today = DateTime.Today;
			DateTime from, to = today;
			switch (WindowSaid(question))
			{
				case Window.Month: from = new DateTime(today.Year, today.Month, 1); break;
				case Window.LastYear:
					var thisYear = await FiscalCalendar.YearStartAsync(db, ctx.CompanyId, today);
					from = await FiscalCalendar.YearStartAsync(db, ctx.CompanyId, thisYear.AddDays(-1));
					to = thisYear.AddDays(-1);
					break;
				default: from = await FiscalCalendar.YearStartAsync(db, ctx.CompanyId, today); break;
			}
			int dp = await _sp.GetRequiredService<ICurrencyRounding>().DecimalsAsync(ctx.CompanyId, null);
			return await BranchPnl.LoadAsync(db, ctx.CompanyId, from, to, dp, ct);
		}

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var st = await LoadAsync(null, ct);
			if (st == null) return new PageReport { Answered = false };
			var (spoken, _) = Say(st, null);
			var best = st.Columns.Where(c => c.BranchId != null).OrderByDescending(c => st.NetOf(c.BranchId)).Take(5).ToList();
			var findings = new List<PageFinding>();
			if (Unbranched(st) is AskText none) findings.Add(new PageFinding(none));
			return new PageReport
			{
				Answered = true,
				Spoken = spoken,
				Figures = best.Select(c => new PageFigure("b" + c.BranchId, Name(c), M(st.NetOf(c.BranchId), st.Decimals)))
					.Prepend(new PageFigure("net", AskText.Of("صافي الربح", "Net profit"), M(st.NetTotal, st.Decimals))).ToList(),
				Findings = findings,
			};
		}

		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			var st = await LoadAsync(question, ct);
			if (st == null) return null;
			var (spoken, facts) = Say(st, question);
			bool ar = AccSay.IsAr;
			return new PageAnswer { Answered = true, Spoken = spoken, Facts = facts.Select(f => ar ? f.Ar : f.En).ToList() };
		}
	}
}
