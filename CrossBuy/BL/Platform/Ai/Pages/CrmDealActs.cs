using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.CrmIdentity;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Crm;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// THE TWO THINGS A SALES PERSON SAYS MOST.
	//
	//   · MOVE   — «انقل صفقة غسيل الصحون إلى التفاوض» / «كسبنا صفقة أفران الأحمدي».
	//   · FOLLOW — «سجّل مكالمة مع مطاعم البحر غدًا بخصوص العرض».
	//
	// THE SCREEN'S RULES, THROUGH THE SCREEN'S OWN CODE.
	//   · Both are CRM `edit` — the [CrmPerm("edit")] on MoveOpportunity, DealMove and SaveActivity.
	//   · Only rows the caller may SEE are offered (CrmAccessService.VisibleOwnerIdsAsync, the service's rule),
	//     asked again in run: a deal handed to someone outside my team between plan and run is not mine to move.
	//   · A move asks the STAGE GATE (ICrmDealService.GateAsync) — the requirements a stage demands before a
	//     deal enters it — in plan and run, then the same transition (ICrmService.UpdateOpportunityStageAsync)
	//     and the same automation trigger ("OpportunityStageChanged") as the board and the deal workspace.
	//   · A follow-up is saved by ICrmService.SaveActivityAsync, which checks every link and records the
	//     follow-up fact; the activity is the caller's own, as on the Activities screen.
	// =================================================================================================
	public abstract class CrmActBase : IPageAction
	{
		protected readonly IServiceProvider Sp;
		protected readonly IBusinessContextAccessor Context;

		protected CrmActBase(IServiceProvider sp, IBusinessContextAccessor context)
		{
			Sp = sp ?? throw new ArgumentNullException(nameof(sp));
			Context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => CrmDealsPage.PageKey;
		public IReadOnlyCollection<string> AlsoOn => Array.Empty<string>();
		public string Module => EntityRegistry.ScopeCrm;
		public string Action => "edit";
		public abstract string Key { get; }
		public abstract PageUndo Undo { get; }
		public abstract AskText Title { get; }
		public abstract AskText Example { get; }
		public abstract IReadOnlyCollection<string> Keywords { get; }
		public abstract IReadOnlyList<AskText> Steps { get; }
		public abstract IReadOnlyList<PageField> Reads { get; }

		public Task<PagePlan> PlanAsync(string question, AskScope scope, CancellationToken ct = default)
			=> PlanAsync(question, PageReading.Nothing, scope, ct);
		public abstract Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope, CancellationToken ct = default);
		public abstract Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default);

		protected static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		protected static string N(int v) => v.ToString(CultureInfo.InvariantCulture);

		/// A pressed choice carries underscores and digits only — `_12` a deal, `__12` a stage or a lead,
		/// `___12` an account. Letters would tip ReplyLanguage; a number glued to `_` is never read as a date.
		protected static int? Pressed(string q, int underscores)
		{
			var m = Regex.Match(q, "(?<!_)" + new string('_', underscores) + @"(\d{1,9})\b");
			return m.Success && int.TryParse(m.Groups[1].Value, out var id) ? id : null;
		}
		protected static readonly Regex TokenRx = new(@"_+\d+\b", RegexOptions.CultureInvariant);
		protected static string Token(int id, int underscores) => " " + new string('_', underscores) + id.ToString(CultureInfo.InvariantCulture);

		protected PagePlan Blocked(AskText label, AskText problem, IReadOnlyList<PageChoice>? choices = null, params PagePlanField[] before)
			=> new()
			{
				Page = Page,
				Fields = before.Append(new PagePlanField("blocked", label, null, problem)).ToList(),
				Choices = choices ?? Array.Empty<PageChoice>(),
			};

		/// The CRM service answers in Arabic constants and English keys alike; the shared resources carry both.
		protected AskText Said(string? error)
		{
			var text = string.IsNullOrWhiteSpace(error) ? "Operation failed" : error!;
			var (ar, en) = InBoth(() => Sp.GetService<IStringLocalizer<CrossBuy.SharedResources>>()?[text].Value ?? text);
			return AskText.Of(ar, en);
		}

		/// One string read under each UI culture — how a resource is said in both languages of the reply.
		protected static (string ar, string en) InBoth(Func<string> read)
		{
			var was = CultureInfo.CurrentUICulture;
			try
			{
				CultureInfo.CurrentUICulture = new CultureInfo("ar"); var ar = read();
				CultureInfo.CurrentUICulture = new CultureInfo("en"); var en = read();
				return (ar, en);
			}
			finally { CultureInfo.CurrentUICulture = was; }
		}

		/// The words of a sentence that can name a record: folded, stemmed, no tokens, no digits, none of `drop`.
		protected static List<string> NameWords(string text, HashSet<string> drop) =>
			ArabicText.Fold(TokenRx.Replace(text ?? "", " ")).Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Where(w => !w.Any(char.IsDigit)).Select(ArabicLexicon.NameSafeStem)
				.Where(w => w.Length > 1 && !drop.Contains(w)).Distinct().ToList();

		protected static HashSet<string> Stems(params string?[] names) =>
			names.Where(n => !string.IsNullOrWhiteSpace(n))
				.SelectMany(n => ArabicText.Fold(n).Split(' ', StringSplitOptions.RemoveEmptyEntries))
				.Select(ArabicLexicon.NameSafeStem).ToHashSet(StringComparer.Ordinal);

		/// Words that are in half the customer names — «شركة», "group". They never pick a record on their own
		/// when the sentence also says a specific name: «شركة دلتا» listed every «شركة …» (measured), because
		/// «دلتا» matched nothing and «شركة» matched everything.
		private static readonly HashSet<string> Generic = DropOf(
			"شركة", "شركه", "مؤسسة", "مؤسسه", "مجموعة", "مجموعه", "مطاعم", "مطعم", "فرع", "company", "co", "group", "est", "llc");

		/// The rows with the most typed words in their names; none when nothing typed is in any name.
		/// A generic word counts only when the sentence says nothing more specific.
		protected static List<T> Best<T>(IEnumerable<T> rows, List<string> typed, Func<T, HashSet<string>> words)
		{
			var specific = typed.Where(w => !Generic.Contains(w)).ToList();
			if (specific.Count > 0 && specific.Count < typed.Count) typed = specific;
			var scored = rows.Select(r => (r, n: typed.Count(words(r).Contains))).Where(x => x.n > 0).ToList();
			if (scored.Count == 0) return new List<T>();
			int top = scored.Max(x => x.n);
			return scored.Where(x => x.n == top).Select(x => x.r).ToList();
		}

		protected static HashSet<string> DropOf(params string[] words) =>
			new(words.SelectMany(ArabicLexicon.NameSafeStems), StringComparer.Ordinal);
	}

	// -------------------------------------------------------------------------------------------------
	// «انقل صفقة غسيل الصحون إلى التفاوض»
	// -------------------------------------------------------------------------------------------------
	public sealed class CrmDealMoveAction : CrmActBase
	{
		public CrmDealMoveAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }

		public override string Key => "crm.deal.move";
		/// An open stage can be moved again; Won and Lost close the deal, and the plan says so before it runs.
		public override PageUndo Undo => PageUndo.Correctable;
		public override AskText Title => AskText.Of("نقل صفقة إلى مرحلة", "Move a deal to a stage");
		public override AskText Example => AskText.Of("انقل صفقة غسيل الصحون إلى التفاوض", "Move the dish-washing deal to Negotiation");
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			"انقل صفقة", "انقل الصفقة", "انقل فرصة", "انقل الفرصة", "حرك الصفقة", "حرك صفقة", "غير مرحلة", "مرحلة الصفقة",
			"رجع صفقة", "رجع الصفقة", "ارجع الصفقة", "أرجع الصفقة", "اعد الصفقة", "أعد الصفقة", "move the deal back",
			"كسبنا صفقة", "كسبنا الصفقة", "خسرنا صفقة", "خسرنا الصفقة", "الصفقة مكسوبة", "الصفقة خاسرة",
			"move deal", "move the deal", "move opportunity", "move the opportunity", "deal stage", "mark the deal won", "mark the deal lost",
			"we won the deal", "we lost the deal",
		};
		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("افتح «خط الأنابيب» واسحب بطاقة الصفقة إلى عمود المرحلة.", "Open “Pipeline” and drag the deal's card into the stage's column."),
			AskText.Of("أو افتح الصفقة واضغط المرحلة في مسار المراحل أعلاها.", "Or open the deal and press the stage on its stage path."),
		};

		private static readonly PageField DealField = new("deal", AskText.Of("الصفقة", "Deal"),
			AskText.Of("اسم الصفقة أو العميل كما قيل في الجملة، أو لا شيء.", "The deal's or customer's name as said in the sentence, or null. Example: in «انقل صفقة ثلاجات العرض إلى الإغلاق» the deal is «ثلاجات العرض»."));
		private static readonly PageField StageField = new("stage", AskText.Of("المرحلة", "Stage"),
			AskText.Of("المرحلة التي تُنقل إليها الصفقة كما قيلت، أو لا شيء.", "The stage the deal moves to, as said, or null. Example: in «انقل صفقة ثلاجات العرض إلى الإغلاق» the stage is «الإغلاق»; in «move it to closing» it is «closing»."));
		public override IReadOnlyList<PageField> Reads => new[] { DealField, StageField };

		private static readonly AskText FDeal = AskText.Of("الصفقة", "Deal");
		private static readonly AskText FStage = AskText.Of("المرحلة", "Stage");

		private static readonly string[] WonWords = { "كسبنا", "ربحنا", "فزنا", "مكسوبة", "اكسب", "won", "win" };
		private static readonly string[] LostWords = { "خسرنا", "خاسرة", "خسرت", "lost", "lose" };

		private static readonly HashSet<string> Drop = DropOf(
			"انقل", "حرك", "غير", "رجع", "ارجع", "أرجع", "اعد", "أعد", "back", "صفقة", "الصفقة", "فرصة", "الفرصة", "مرحلة", "المرحلة", "الى", "إلى", "في", "على", "من", "مع",
			"كسبنا", "ربحنا", "فزنا", "مكسوبة", "خسرنا", "خاسرة", "خسرت", "اكسب",
			"move", "the", "deal", "opportunity", "to", "stage", "mark", "as", "we", "won", "lost", "win", "lose", "into");

		private sealed record Stage(int Id, string Name, string ar, string en, bool IsWon, bool IsLost, int Sort);

		private async Task<List<Stage>> StagesAsync(CrossDbContext db, int cid, int? pipelineId, CancellationToken ct)
		{
			var pid = pipelineId ?? await Sp.GetRequiredService<ICrmService>().GetDefaultPipelineIdAsync(cid);
			var rows = await db.CrmPipelineStages.AsNoTracking().Where(s => s.CompanyID == cid && s.PipelineId == pid)
				.OrderBy(s => s.Sort).ToListAsync(ct);
			var words = CrmDeals.StageWordsFor(Sp);
			return rows.Select(s => { var (ar, en) = words(s.Name, s.NameEn); return new Stage(s.ID, s.Name, ar, en, s.IsWon, s.IsLost, s.Sort); }).ToList();
		}

		/// The stage the sentence names — the longest name found wins («عرض سعر» over a stray «عرض»).
		private static Stage? StageIn(string q, List<Stage> stages, string? said)
		{
			var f = " " + ArabicText.Fold(TokenRx.Replace(q, " ")) + " ";
			bool Has(string w) { var x = ArabicText.Fold(w).Trim(); return x.Length > 1 && (f.Contains(" " + x + " ") || f.Contains(" ال" + x + " ") || f.Contains(" لل" + x + " ")); }
			var hit = stages.SelectMany(s => new[] { s.ar, s.en, s.Name }.Where(Has).Select(w => (s, len: w.Length)))
				.OrderByDescending(x => x.len).Select(x => x.s).FirstOrDefault();
			if (hit != null) return hit;
			if (WonWords.Any(Has)) return stages.FirstOrDefault(s => s.IsWon);
			if (LostWords.Any(Has)) return stages.FirstOrDefault(s => s.IsLost);
			if (!string.IsNullOrWhiteSpace(said)) return StageIn(said!, stages, null);
			return null;
		}

		private HashSet<string> StageStems(List<Stage> stages) => Stems(stages.SelectMany(s => new[] { s.ar, s.en, s.Name }).ToArray());

		public override async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope, CancellationToken ct = default)
		{
			reading ??= PageReading.Nothing;
			var q = question ?? "";
			var db = Sp.GetRequiredService<CrossDbContext>();
			bool ar = IsAr;
			var visible = await CrmDeals.VisibleAsync(Sp, Context, ct);
			var deals = await CrmDeals.OpenAsync(db, visible, scope.CompanyId, ct);
			if (deals.Count == 0)
				return Blocked(FDeal, AskText.Of("لا توجد صفقات مفتوحة تراها.", "There is no open deal you can see."));

			var words = CrmDeals.StageWordsFor(Sp);
			PageChoice Offer(CrmDeals.Deal d)
			{
				var (sa, se) = words(d.Stage, d.StageEn);
				return new(d.Shown(ar), (string.IsNullOrWhiteSpace(d.Account) ? "" : d.AccountShown(ar) + " — ") + (ar ? sa : se) + " — " + CrmDeals.Money(d.Amount),
					null, q.Trim() + Token(d.Id, 1));
			}

			var anyStages = await StagesAsync(db, scope.CompanyId, null, ct);
			var pick = Pressed(q, 1) is int id ? deals.FirstOrDefault(d => d.Id == id) : null;
			if (pick == null)
			{
				var drop = new HashSet<string>(Drop.Concat(StageStems(anyStages)), StringComparer.Ordinal);
				var typed = NameWords(q, drop);
				var hits = typed.Count == 0 ? deals : Best(deals, typed, d => Stems(d.Title, d.TitleEn, d.Account, d.AccountEn));
				hits = PageSubject.Narrow(hits, reading.Said(DealField.Key), x => x,
					s => Best(deals, NameWords(s, drop), d => Stems(d.Title, d.TitleEn, d.Account, d.AccountEn)));
				if (hits.Count == 0)
					return Blocked(FDeal, AskText.Of("لا أجد صفقة مفتوحة بهذا الاسم. اختر:", "No open deal has that name. Choose:"),
						deals.OrderByDescending(d => d.Amount).Take(12).Select(Offer).ToList());
				if (hits.Count > 1)
					return Blocked(FDeal, AskText.Of("أي صفقة؟", "Which deal?"), hits.Take(12).Select(Offer).ToList());
				pick = hits[0];
			}

			var (curAr, curEn) = words(pick.Stage, pick.StageEn);
			var dealField = new PagePlanField("deal", FDeal, pick.Shown(ar),
				Detail: (string.IsNullOrWhiteSpace(pick.Account) ? "" : pick.AccountShown(ar) + " — ") + (ar ? curAr : curEn) + " — " + CrmDeals.Money(pick.Amount));

			var stages = await StagesAsync(db, scope.CompanyId, pick.PipelineId, ct);
			var target = Pressed(q, 2) is int sid ? stages.FirstOrDefault(s => s.Id == sid) : StageIn(q, stages, reading.Said(StageField.Key));
			if (target == null)
				return Blocked(FStage, AskText.Of("إلى أي مرحلة؟", "To which stage?"),
					stages.Where(s => !string.Equals(s.Name, pick.Stage, StringComparison.Ordinal))
						.Select(s => new PageChoice(ar ? s.ar : s.en, null, null, q.Trim() + (Pressed(q, 1) == null ? Token(pick.Id, 1) : "") + Token(s.Id, 2))).ToList(),
					dealField);
			if (string.Equals(target.Name, pick.Stage, StringComparison.Ordinal))
				return Blocked(FStage, AskText.Of($"الصفقة في مرحلة «{target.ar}» أصلًا.", $"The deal is already in “{target.en}”."), null, dealField);

			// THE STAGE GATE, the one the board and the workspace ask: what this stage demands before a deal enters it.
			var unmet = await ActivatorUtilities.CreateInstance<CrmDealService>(Sp).GateAsync(scope.CompanyId, pick.Id, target.Name, target.Id, null);
			if (unmet.Count > 0)
			{
				var cl = Sp.GetRequiredService<IStringLocalizer<CrossBuy.CrmResources>>();
				var la = await CrmRequirementLabels.ForAsync(db, cl, scope.CompanyId, unmet, true, ct);
				var le = await CrmRequirementLabels.ForAsync(db, cl, scope.CompanyId, unmet, false, ct);
				var (needAr, needEn) = InBoth(() => cl["Before this stage the deal still needs:"].Value);
				var (_, enLabels) = InBoth(() => string.Join(", ", le));
				var (arLabels, _) = InBoth(() => string.Join("، ", la));
				return Blocked(AskText.Of("ما ينقص", "Missing"), AskText.Of($"{needAr} {arLabels}. أكملها من صفحة الصفقة ثم أعد الطلب.", $"{needEn} {enLabels}. Complete them on the deal's page, then ask again."),
					null, dealField, new PagePlanField("stage", FStage, ar ? target.ar : target.en));
			}

			var closes = target.IsWon || target.IsLost;
			return new PagePlan
			{
				Page = Page,
				Summary = target.IsWon
					? AskText.Of($"ستُسجَّل صفقة «{pick.Title}» مكسوبة، فتُغلق ويُربط عميلها بالحسابات. لا تُعاد فتحها بعد ذلك.",
						$"“{pick.Shown(false)}” will be marked won: it closes and its customer is linked to accounting. It cannot be reopened.")
					: target.IsLost
						? AskText.Of($"ستُسجَّل صفقة «{pick.Title}» خاسرة وتُغلق. لا تُعاد فتحها بعد ذلك.",
							$"“{pick.Shown(false)}” will be marked lost and closed. It cannot be reopened.")
						: AskText.Of($"ستنتقل صفقة «{pick.Title}» من «{curAr}» إلى «{target.ar}».",
							$"“{pick.Shown(false)}” will move from “{curEn}” to “{target.en}”."),
				Fields = new List<PagePlanField>
				{
					dealField,
					new("from", AskText.Of("من مرحلة", "From"), ar ? curAr : curEn),
					new("stage", FStage, ar ? target.ar : target.en,
						Warning: closes ? AskText.Of("هذه المرحلة تُغلق الصفقة نهائيًا.", "This stage closes the deal for good.") : null),
				},
				Parameters = new Dictionary<string, string?>
				{
					["deal"] = N(pick.Id),
					["stage"] = N(target.Id),
					["title"] = pick.Shown(ar),
					["stageAr"] = target.ar,
					["stageEn"] = target.en,
				},
			};
		}

		public override async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var p = plan.Parameters;
			if (!int.TryParse(p.GetValueOrDefault("deal"), out var id) || !int.TryParse(p.GetValueOrDefault("stage"), out var stageId))
				return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");
			int cid = scope.CompanyId;
			var db = Sp.GetRequiredService<CrossDbContext>();

			// ASKED AGAIN, NOT REMEMBERED: the deal may have changed hands, or the stage's rules, since the plan.
			var visible = await CrmDeals.VisibleAsync(Sp, Context, ct);
			var deal = await db.Opportunities.AsNoTracking().Where(o => o.CompanyID == cid && o.ID == id)
				.Select(o => new { o.OwnerEmployeeId }).FirstOrDefaultAsync(ct);
			if (deal == null || !CrmDeals.Sees(visible, deal.OwnerEmployeeId))
				return new PageDone(false, AskText.Of("لم تعد هذه الصفقة ضمن ما تراه.", "This deal is no longer one you can see."), "forbidden");
			var stage = await db.CrmPipelineStages.AsNoTracking().Where(s => s.CompanyID == cid && s.ID == stageId).Select(s => s.Name).FirstOrDefaultAsync(ct);
			if (stage == null) return new PageDone(false, AskText.Of("المرحلة غير موجودة.", "The stage no longer exists."), "bad_plan");
			var unmet = await ActivatorUtilities.CreateInstance<CrmDealService>(Sp).GateAsync(cid, id, stage, stageId, null);
			if (unmet.Count > 0)
				return new PageDone(false, AskText.Of("تغيّرت متطلبات المرحلة: أكملها من صفحة الصفقة.", "The stage's requirements changed: complete them on the deal's page."), "gate");

			var (ok, error) = await Sp.GetRequiredService<ICrmService>().UpdateOpportunityStageAsync(cid, id, stage);
			if (!ok)
			{
				var why = Said(error);
				return new PageDone(false, AskText.Of($"لم تُنقل الصفقة: {why.Ar}", $"Not moved: {why.En}"), "refused");
			}
			await Sp.GetRequiredService<ICrmAutomationService>().RunAsync(cid, "OpportunityStageChanged", stage, null, id, deal.OwnerEmployeeId);
			var title = p.GetValueOrDefault("title") ?? "";
			return new PageDone(true, AskText.Of($"انتقلت صفقة «{title}» إلى «{p.GetValueOrDefault("stageAr")}».",
				$"“{title}” is now in “{p.GetValueOrDefault("stageEn")}”."), null, id, "/Crm/Deal/" + N(id));
		}
	}

	// -------------------------------------------------------------------------------------------------
	// «سجّل مكالمة مع مطاعم البحر غدًا بخصوص العرض»
	// -------------------------------------------------------------------------------------------------
	public sealed class CrmActivityLogAction : CrmActBase
	{
		public CrmActivityLogAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }

		public override string Key => "crm.activity.log";
		/// The follow-up stays editable on the Activities screen, and can be ticked done or changed there.
		public override PageUndo Undo => PageUndo.Correctable;
		public override AskText Title => AskText.Of("تسجيل متابعة مع عميل", "Log a follow-up with a customer");
		public override AskText Example => AskText.Of("سجّل مكالمة مع مطاعم البحر غدًا بخصوص العرض", "Log a call with Al-Bahar restaurants tomorrow about the offer");
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			"سجل مكالمة", "سجل متابعة", "اضف متابعة", "أضف متابعة", "سجل اجتماع", "سجل نشاط", "اضف نشاط", "ذكرني اتصل", "ذكرني بالاتصال",
			"متابعة مع", "مكالمة مع", "اجتماع مع", "اتصل ب",
			"log a call", "log call", "log a meeting", "add a follow up", "add follow-up", "follow up with", "schedule a call", "call with", "meeting with",
		};
		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("افتح «الأنشطة والمهام» واضغط «نشاط جديد».", "Open “Activities” and press “New activity”."),
			AskText.Of("اختر النوع والموضوع والتاريخ، واربطه بالصفقة أو العميل.", "Choose the type, subject and date, and link it to the deal or customer."),
		};

		private static readonly PageField WhoField = new("with", AskText.Of("مع", "With"),
			AskText.Of("اسم العميل أو الصفقة أو العميل المحتمل كما قيل، أو لا شيء.", "The customer, deal or lead named in the sentence, or null. Example: in «سجل مكالمة مع فندق الواحة بكرة» it is «فندق الواحة»; in «log a call with Oasis Hotel» it is «Oasis Hotel»."));
		private static readonly PageField AboutField = new("about", AskText.Of("الموضوع", "Subject"),
			AskText.Of("موضوع المتابعة كما قيل، أو لا شيء.", "The follow-up's subject as said, or null. Example: in «سجل مكالمة مع فندق الواحة بخصوص التسعير» it is «التسعير»."));
		public override IReadOnlyList<PageField> Reads => new[] { WhoField, AboutField };

		private static readonly AskText FWith = AskText.Of("مع", "With");

		private sealed record Target(string Kind, int Id, string Name, string? NameEn, string? Detail, int? Owner)
		{
			public string Shown(bool ar) => ar || string.IsNullOrWhiteSpace(NameEn) ? Name : NameEn!;
			public int Marks => Kind switch { "Opportunity" => 1, "Lead" => 2, _ => 3 };
			public (string ar, string en) KindWords => Kind switch
			{
				"Opportunity" => ("صفقة", "Deal"),
				"Lead" => ("عميل محتمل", "Lead"),
				_ => ("حساب", "Account"),
			};
		}

		private static readonly (string type, string ar, string en, string[] words)[] Types =
		{
			("Call", "مكالمة", "Call", new[] { "مكالمة", "مكالمه", "اتصال", "اتصل", "كلم", "call", "phone" }),
			("Meeting", "اجتماع", "Meeting", new[] { "اجتماع", "لقاء", "زيارة", "meeting", "meet", "visit" }),
			("Email", "بريد", "Email", new[] { "بريد", "ايميل", "إيميل", "رسالة", "email", "mail" }),
		};

		// What separates the subject from the rest: «بخصوص العرض», «عن السعر», "about the price", or a colon.
		private static readonly Regex AboutRx = new(@"(?:\s(?:بخصوص|بشأن|حول|عن|لمناقشة|about|regarding|re)\s|:)(?<s>.+)$",
			RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

		private static readonly HashSet<string> Drop = DropOf(
			"سجل", "اضف", "أضف", "ذكرني", "متابعة", "نشاط", "مع", "الى", "إلى", "في", "على", "من", "ب", "لي",
			"مكالمة", "مكالمه", "اتصال", "اتصل", "بالاتصال", "كلم", "اجتماع", "لقاء", "زيارة", "بريد", "ايميل", "رسالة",
			"اليوم", "غدا", "غدًا", "بكرة", "بكره", "بعد", "غد", "السبت", "الأحد", "الاحد", "الاثنين", "الثلاثاء", "الأربعاء", "الاربعاء", "الخميس", "الجمعة",
			"صفقة", "الصفقة", "عميل", "العميل", "حساب",
			"log", "add", "a", "an", "the", "follow", "up", "with", "call", "meeting", "email", "schedule", "today", "tomorrow", "to", "on",
			"monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday", "deal", "lead", "account");

		private async Task<List<Target>> TargetsAsync(CrossDbContext db, int cid, CancellationToken ct)
		{
			var visible = await CrmDeals.VisibleAsync(Sp, Context, ct);
			var list = (await CrmDeals.OpenAsync(db, visible, cid, ct))
				.Select(d => new Target("Opportunity", d.Id, d.Title, d.TitleEn, d.Account, d.Owner)).ToList();

			var leads = db.Leads.AsNoTracking().Where(l => l.CompanyID == cid && l.Status != "Converted" && l.Status != "Lost");
			var accounts = db.CrmAccounts.AsNoTracking().Where(a => a.CompanyID == cid && a.IsActive);
			if (visible != null)
			{
				leads = leads.Where(l => visible.Count > 0 && (l.OwnerEmployeeId == null || visible.Contains(l.OwnerEmployeeId.Value)));
				accounts = accounts.Where(a => visible.Count > 0 && (a.OwnerEmployeeId == null || visible.Contains(a.OwnerEmployeeId.Value)));
			}
			list.AddRange((await leads.OrderByDescending(l => l.ID).Take(500).Select(l => new { l.ID, l.Name, l.NameEn, l.Company, l.OwnerEmployeeId }).ToListAsync(ct))
				.Select(l => new Target("Lead", l.ID, l.Name, l.NameEn, l.Company, l.OwnerEmployeeId)));
			list.AddRange((await accounts.OrderByDescending(a => a.ID).Take(500).Select(a => new { a.ID, a.Name, a.NameEn, a.OwnerEmployeeId }).ToListAsync(ct))
				.Select(a => new Target("Account", a.ID, a.Name, a.NameEn, null, a.OwnerEmployeeId)));
			return list;
		}

		public override async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope, CancellationToken ct = default)
		{
			reading ??= PageReading.Nothing;
			var q = question ?? "";
			var raw = TokenRx.Replace(q, " ");
			var db = Sp.GetRequiredService<CrossDbContext>();
			bool ar = IsAr;
			var targets = await TargetsAsync(db, scope.CompanyId, ct);
			if (targets.Count == 0)
				return Blocked(FWith, AskText.Of("لا يوجد عميل ولا صفقة تراها لتُسجَّل المتابعة عليه.", "There is no customer or deal you can see to log it against."));

			// THE SUBJECT IS SPLIT OFF FIRST: «بخصوص العرض» must not be read as part of the customer's name.
			var about = AboutRx.Match(raw);
			string subject = about.Success ? about.Groups["s"].Value.Trim() : (reading.Said(AboutField.Key) ?? "").Trim();
			string head = about.Success ? raw[..about.Index] : raw;

			var fold = " " + ArabicText.Fold(head) + " ";
			var type = Types.FirstOrDefault(t => t.words.Any(w => fold.Contains(" " + ArabicText.Fold(w))));
			if (type.type == null) type = ("Task", "متابعة", "Follow-up", Array.Empty<string>());

			PageChoice Offer(Target t)
			{
				var (ka, ke) = t.KindWords;
				return new(t.Shown(ar), (ar ? ka : ke) + (string.IsNullOrWhiteSpace(t.Detail) ? "" : " — " + t.Detail), null, q.Trim() + Token(t.Id, t.Marks));
			}

			Target? pick = null;
			foreach (var marks in new[] { 3, 2, 1 })
				if (pick == null && Pressed(q, marks) is int id)
					pick = targets.FirstOrDefault(t => t.Marks == marks && t.Id == id);
			if (pick == null)
			{
				var typed = NameWords(head, Drop);
				if (typed.Count == 0 && string.IsNullOrWhiteSpace(reading.Said(WhoField.Key)))
					return Blocked(FWith, AskText.Of("مع من؟ اختر:", "With whom? Choose:"), targets.Take(12).Select(Offer).ToList());
				var hits = Best(targets, typed, t => Stems(t.Name, t.NameEn, t.Detail));
				hits = PageSubject.Narrow(hits, reading.Said(WhoField.Key), x => x, s => Best(targets, NameWords(s, Drop), t => Stems(t.Name, t.NameEn, t.Detail)));
				if (hits.Count == 0)
					return Blocked(FWith, AskText.Of("لا أجد عميلًا ولا صفقة بهذا الاسم. اختر:", "No customer or deal has that name. Choose:"), targets.Take(12).Select(Offer).ToList());
				// one deal of the named customer is the likeliest meaning; otherwise ask
				if (hits.Count > 1)
					return Blocked(FWith, AskText.Of("مع أيٍّ منها؟", "Which one?"), hits.Take(12).Select(Offer).ToList());
				pick = hits[0];
			}

			var (day, said) = AppointmentsPage.DayIn(head, DateTime.Today);
			if (string.IsNullOrWhiteSpace(subject))
				subject = (ar ? type.ar + " مع " : type.en + " with ") + pick.Shown(ar);

			var (kindAr, kindEn) = pick.KindWords;
			string dayText = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of($"ستُسجَّل {type.ar} باسمك مع «{pick.Name}» بتاريخ ⁦{dayText}⁩: {subject}.",
					$"A {type.en.ToLowerInvariant()} will be logged in your name with “{pick.Shown(false)}” on {dayText}: {subject}."),
				Fields = new List<PagePlanField>
				{
					new("with", FWith, pick.Shown(ar), Detail: (ar ? kindAr : kindEn) + (string.IsNullOrWhiteSpace(pick.Detail) ? "" : " — " + pick.Detail)),
					new("type", AskText.Of("النوع", "Type"), ar ? type.ar : type.en),
					new("due", AskText.Of("التاريخ", "Date"), dayText + " (" + (ar ? said.Ar : said.En) + ")"),
					new("subject", AskText.Of("الموضوع", "Subject"), subject),
				},
				Parameters = new Dictionary<string, string?>
				{
					["kind"] = pick.Kind,
					["id"] = N(pick.Id),
					["type"] = type.type,
					["due"] = dayText,
					["subject"] = subject,
					["name"] = pick.Shown(ar),
				},
			};
		}

		public override async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var p = plan.Parameters;
			var kind = p.GetValueOrDefault("kind");
			if (kind is not ("Opportunity" or "Lead" or "Account") || !int.TryParse(p.GetValueOrDefault("id"), out var id)
				|| !DateTime.TryParseExact(p.GetValueOrDefault("due"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var due)
				|| string.IsNullOrWhiteSpace(p.GetValueOrDefault("subject")))
				return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");
			int cid = scope.CompanyId;

			// ASKED AGAIN: the record may have been handed to someone outside my reach since the plan.
			var db = Sp.GetRequiredService<CrossDbContext>();
			var target = (await TargetsAsync(db, cid, ct)).FirstOrDefault(t => t.Kind == kind && t.Id == id);
			if (target == null)
				return new PageDone(false, AskText.Of("لم يعد هذا السجل ضمن ما تراه.", "This record is no longer one you can see."), "forbidden");

			var type = p.GetValueOrDefault("type");
			var dto = new Activity
			{
				Type = type is "Call" or "Meeting" or "Email" ? type : "Task",
				Subject = p["subject"]!.Trim(),
				DueDate = due,
				EntityType = kind,
				EntityId = id,
				OpportunityId = kind == "Opportunity" ? id : null,
				LeadId = kind == "Lead" ? id : null,
			};
			var user = Sp.GetService<IHttpContextAccessor>()?.HttpContext?.User?.Identity?.Name;
			var (ok, error) = await Sp.GetRequiredService<ICrmService>().SaveActivityAsync(cid, dto, user);
			if (!ok)
			{
				var why = Said(error);
				return new PageDone(false, AskText.Of($"لم تُسجَّل المتابعة: {why.Ar}", $"Not logged: {why.En}"), "refused");
			}
			var name = p.GetValueOrDefault("name") ?? "";
			return new PageDone(true, AskText.Of($"سُجِّلت المتابعة مع «{name}».", $"The follow-up with “{name}” is logged."), null, null, "/Crm/Activities");
		}
	}
}
