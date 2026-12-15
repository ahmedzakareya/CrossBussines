using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// THE CENTRAL KITCHEN'S MONTH, read aloud (Hospital › Central kitchen & cafeteria, H44).
	//
	//   · «كم تكلفة المطبخ هذا الشهر ومن أين جاءت؟»   → the pool and its sources
	//   · «هل وُزّعت تكلفة المطبخ لشهر نوفمبر؟»        → posted, with its entry number, or a preview
	//   · «كم نصيب الجناح X من تكلفة الوجبات؟»          → that consumer's meals, share and allocated cost
	//
	// EVERY FIGURE IS HospitalKitchenService.MonthAsync's — the screen's own call. The pool is never re-summed
	// from the ledger here: the service counts Posted and Reversed entries and files each reversal under the
	// source it cancels (HospitalKitchenRules.Pool); a Posted-only sum was a real bug, fixed in the service.
	// Source names are the screen's own «src:…» keys. Read-only: running the allocation (a journal entry,
	// `manage`) stays on the screen.
	// =================================================================================================
	public sealed class HospitalKitchenPage : IPageAi
	{
		public const string PageKey = "hospital.kitchen";
		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public HospitalKitchenPage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		/// The words this screen answers about (AskVocabulary), so it keeps first refusal on its own screen.
		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.KitchenCost };
		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		/// Hospital `read`, the [HospitalPerm(HospitalActions.Read)] on the screen.
		public string Action => HospitalActions.Read;
		public AskText Title => AskText.Of("المطبخ المركزي والكافتيريا", "Central kitchen & cafeteria");
		private static readonly Screen Me = Screen.At("Hospital", "Kitchen");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		private static string Money(decimal v) => "⁦" + v.ToString("#,0.000", CultureInfo.InvariantCulture) + "⁩";
		private static string N(int v) => v.ToString(CultureInfo.InvariantCulture);
		private AskText Src(string source) => AccSay.Res<CrossBuy.HospitalResources>(_sp, "src:" + source);

		private static readonly string[] MonthsAr = { "يناير", "فبراير", "مارس", "ابريل", "مايو", "يونيو", "يوليو", "اغسطس", "سبتمبر", "اكتوبر", "نوفمبر", "ديسمبر" };
		private static readonly string[] MonthsAr2 = { "كانون الثاني", "شباط", "اذار", "نيسان", "ايار", "حزيران", "تموز", "اب", "ايلول", "تشرين الاول", "تشرين الثاني", "كانون الاول" };
		private static readonly string[] MonthsEn = CultureInfo.InvariantCulture.DateTimeFormat.MonthNames.Take(12).Select(m => m.ToLowerInvariant()).ToArray();

		/// The month a sentence names (a month name, "last month"), else this month. Never a future month.
		public static DateTime MonthSaid(string question, DateTime today)
		{
			var folded = ArabicText.Fold(question);
			var words = ArabicText.Words(question);
			var thisMonth = new DateTime(today.Year, today.Month, 1);
			if (folded.Contains("الشهر الماضي") || folded.Contains("الشهر اللي فات") || folded.Contains("الشهر السابق") || folded.Contains("last month"))
				return thisMonth.AddMonths(-1);
			for (int i = 0; i < 12; i++)
			{
				bool named = words.Any(w => w == ArabicText.Fold(MonthsAr[i]) || w == "ل" + ArabicText.Fold(MonthsAr[i]) || w == "ب" + ArabicText.Fold(MonthsAr[i]) || w == MonthsEn[i])
					|| (i != 7 && folded.Contains(ArabicText.Fold(MonthsAr2[i])));
				if (!named) continue;
				var m = new DateTime(today.Year, i + 1, 1);
				return m > thisMonth ? m.AddYears(-1) : m;   // «نوفمبر» said in January means last November
			}
			return thisMonth;
		}

		private static AskText MonthName(DateTime m) =>
			AskText.Of($"{MonthsAr[m.Month - 1].Replace("ابريل", "أبريل").Replace("اغسطس", "أغسطس").Replace("اكتوبر", "أكتوبر")} ⁦{m.Year}⁩", m.ToString("MMMM yyyy", CultureInfo.InvariantCulture));

		private async Task<(BusinessContext? Ctx, HospitalKitchenMonth? Month, DateTime Today)> LoadAsync(DateTime? month, string? question, CancellationToken ct)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			var today = HospitalDietaryService.Today(DateTime.UtcNow);
			if (ctx == null) return (null, null, today);
			var m = month ?? MonthSaid(question ?? "", today);
			var svc = ActivatorUtilities.CreateInstance<HospitalKitchenService>(_sp);
			try { return (ctx, await svc.MonthAsync(ctx, m, ct), today); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 208) { return (ctx, null, today); }   // kitchen tables not deployed
		}

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var (ctx, m, _) = await LoadAsync(null, null, ct);
			if (ctx == null || m == null) return new PageReport { Answered = false };
			var name = MonthName(m.Month);
			return new PageReport
			{
				Answered = true,
				Spoken = m.PoolTotal == 0 && m.Meals == 0
					? AskText.Of($"لا تكلفة ولا وجبات مسجّلة للمطبخ في {name.Ar} بعد.", $"No kitchen cost or meals recorded for {name.En} yet.")
					: AskText.Of($"تكلفة المطبخ في {name.Ar}: {Money(m.PoolTotal)} على {N(m.Meals)} وجبة. {(m.Posted != null ? $"وُزّعت بالقيد ⁦{m.PostedEntryNo}⁩." : "لم تُوزَّع بعد.")}",
						$"Kitchen cost for {name.En}: {Money(m.PoolTotal)} over {N(m.Meals)} meals. {(m.Posted != null ? $"Allocated by entry {m.PostedEntryNo}." : "Not allocated yet.")}"),
				Figures = new List<PageFigure>
				{
					new("pool", AskText.Of("تكلفة المطبخ", "Kitchen cost"), Money(m.PoolTotal)),
					new("meals", AskText.Of("الوجبات", "Meals"), N(m.Meals)),
					new("avg", AskText.Of("متوسط تكلفة الوجبة", "Average cost per meal"), m.Meals > 0 ? Money(m.PoolTotal / m.Meals) : "—"),
				},
				Findings = m.Pool.Select(p => { var s = Src(p.Source); return new PageFinding(AskText.Of($"{s.Ar}: {Money(p.Amount)}", $"{s.En}: {Money(p.Amount)}")); }).ToList(),
			};
		}

		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			var words = ArabicText.Words(question);
			bool allocation = AccSay.Has(words, "وزع", "توزع", "توزيع", "اتوزع", "وزعت", "allocat", "رحل", "ترحيل", "posted");
			bool share = AccSay.Has(words, "نصيب", "حصه", "share");
			bool cost = AccSay.Has(words, "تكلف", "التكلف", "كلف", "مصدر", "مصادر", "اين", "cost", "source", "pool");
			if (!allocation && !share && !cost) return null;

			var (ctx, m, _) = await LoadAsync(null, question, ct);
			if (ctx == null) return null;
			bool ar = AccSay.IsAr;
			if (m == null) return AccSay.Say(AskText.Of("المطبخ المركزي غير مُفعَّل في قاعدة البيانات بعد.", "The central kitchen is not set up in the database yet."));
			var name = MonthName(m.Month);

			if (share)
			{
				// the consumer named in the sentence, by its own name in either language — never a guess
				var named = m.Shares.Where(x => Names(x).Any(n => n.Length > 1 && ArabicText.Fold(question).Contains(n))).ToList();
				if (m.Shares.Count == 0)
					return AccSay.Say(AskText.Of($"لا وجبات في {name.Ar}، فلا نصيب لأحد.", $"No meals in {name.En}, so nobody has a share."));
				string Line(HospitalKitchenShare x, bool a) => (a ? x.Name : DisplayName.Or(x.NameEn, x.Name))
					+ $" — {(a ? "الوجبات" : "meals")} {N(x.Meals)} — {(a ? "النصيب" : "share")} {(m.PoolTotal > 0 ? "⁦" + (x.Allocated * 100 / m.PoolTotal).ToString("0.0", CultureInfo.InvariantCulture) + "%⁩" : "—")} — {Money(x.Allocated)}";
				var state = m.Posted != null ? AskText.Of($"(مُرحَّل بالقيد ⁦{m.PostedEntryNo}⁩)", $"(posted as {m.PostedEntryNo})") : AskText.Of("(معاينة؛ لم يُرحَّل شيء بعد)", "(a preview; nothing is posted yet)");
				if (named.Count == 1)
				{
					var x = named[0];
					return AccSay.Say(AskText.Of($"نصيب {x.Name} من تكلفة المطبخ في {name.Ar}: {Money(x.Allocated)} عن {N(x.Meals)} وجبة {state.Ar}.",
						$"{DisplayName.Or(x.NameEn, x.Name)}'s share of the kitchen cost in {name.En}: {Money(x.Allocated)} for {N(x.Meals)} meals {state.En}."));
				}
				return new PageAnswer
				{
					Answered = true,
					Spoken = AskText.Of($"توزيع تكلفة المطبخ في {name.Ar} {state.Ar}:", $"The kitchen cost split for {name.En} {state.En}:"),
					Facts = m.Shares.OrderByDescending(x => x.Allocated).Take(20).Select(x => "• " + Line(x, ar)).ToList(),
					Notes = AskText.Of("النصيب = وجبات الجهة × التكلفة المعيارية لوصفتها، مقسومًا على مجموع ذلك لكل الجهات، ثم يُوزَّع مجموع التكلفة بهذه النسبة حتى آخر فلس.",
						"Share = the consumer's meals × its recipe's standard cost, over that total for everyone; the whole pool is split by it to the last fils."),
				};
			}

			var run = AccSay.Res<CrossBuy.HospitalResources>(_sp, "Run month allocation");
			if (allocation && !cost)
				return AccSay.Say(m.Posted != null
					? AskText.Of($"نعم، وُزّعت تكلفة المطبخ لشهر {name.Ar} بالقيد ⁦{m.PostedEntryNo}⁩: {Money(m.PoolTotal)} على {N(m.Meals)} وجبة.",
						$"Yes — the kitchen cost for {name.En} was allocated by entry {m.PostedEntryNo}: {Money(m.PoolTotal)} over {N(m.Meals)} meals.")
					: AskText.Of($"لا، لم تُوزَّع تكلفة المطبخ لشهر {name.Ar} بعد. ما على الشاشة معاينة ({Money(m.PoolTotal)})؛ التوزيع يرحّل قيدًا واحدًا ويحتاج صلاحية الإدارة، من زر «{run.Ar}».",
						$"No — the kitchen cost for {name.En} is not allocated yet. The screen shows a preview ({Money(m.PoolTotal)}); allocating posts one journal entry and needs the manage right, from «{run.En}»."));

			if (m.Pool.Count == 0)
				return AccSay.Say(AskText.Of($"لا شيء مسجّل على حساب تكلفة المطبخ في {name.Ar}.", $"Nothing is booked to the kitchen cost pool in {name.En}."));
			return new PageAnswer
			{
				Answered = true,
				Spoken = AskText.Of($"تكلفة المطبخ في {name.Ar}: {Money(m.PoolTotal)} على {N(m.Meals)} وجبة{(m.Meals > 0 ? $"، أي {Money(m.PoolTotal / m.Meals)} للوجبة" : "")}. {(m.Posted != null ? $"وُزّعت بالقيد ⁦{m.PostedEntryNo}⁩." : "لم تُوزَّع بعد.")}",
					$"Kitchen cost in {name.En}: {Money(m.PoolTotal)} over {N(m.Meals)} meals{(m.Meals > 0 ? $", {Money(m.PoolTotal / m.Meals)} a meal" : "")}. {(m.Posted != null ? $"Allocated by entry {m.PostedEntryNo}." : "Not allocated yet.")}"),
				Facts = m.Pool.Select(p => { var s = Src(p.Source); return "• " + (ar ? $"{s.Ar}: {Money(p.Amount)}" : $"{s.En}: {Money(p.Amount)}"); }).ToList(),
				Notes = AskText.Of("المصادر: ما سُجّل على حساب تكلفة المطبخ في الشهر حسب مصدره (المخزون، الرواتب، الأصول، المصروفات). القيد المعكوس يُخصم من مصدر القيد الذي يلغيه.",
					"Sources: what was booked to the kitchen pool account in the month, by where it came from (stock, payroll, assets, expenses). A reversal counts against the source of the entry it cancels."),
			};
		}

		private static IEnumerable<string> Names(HospitalKitchenShare x)
		{
			yield return ArabicText.Fold(x.Name);
			if (!string.IsNullOrWhiteSpace(x.NameEn)) yield return ArabicText.Fold(x.NameEn);
		}
	}
}
