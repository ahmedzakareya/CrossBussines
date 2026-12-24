using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// THE TREATMENT PLANS SCREEN, read aloud — the dental work's consumables (the kits), and issuing a kit.
	// Its discounts (dental phase 3c) and the manager's decision on them live in DentalDiscountActs.cs.
	//
	//   · «أي الإجراءات المنجزة لم يُصرف طقمها؟»  → done work whose kit has not left the dental store, and for
	//     each line WHY (no store chosen, the store is short of an item, the kit has no components), plus the
	//     done work whose procedure names no kit at all — consumables that never reached the stock.
	//   · «ماذا يستخدم إجراء DEN-410؟»           → the procedure's kit and its components, with what the store holds.
	//   · «اصرف طقم الخطة TP-2026-0001 سن 36»     → the act: that line's kit leaves the dental store.
	//
	// From dental phase 0b: a done line's kit leaves the store through HospitalDentalKitService.IssueAsync —
	// the one place a dental kit becomes stock movements (IStockService, costed to cost of goods). A refusal
	// there never undoes the work: the line waits as "kit not issued". This page makes that wait visible.
	//
	// NOTHING HERE DECIDES WHETHER A KIT MAY LEAVE. HospitalDentalKitRules.IssueRefusal, the store check and
	// HospitalKitStock decide, and IssueAsync asks all of it again on confirm, with the authority (consult,
	// pharmacy or manage), under its own "once" claim. This layer reads the same checks into the plan so a
	// refusal is said before the confirm, in words.
	// =================================================================================================
	public sealed class DentalPlansPage : IPageAi
	{
		public const string PageKey = "hospital.dental.plans";

		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public DentalPlansPage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		/// The screen's own gate (HospitalController.DentalPlans is `read`).
		public string Action => HospitalActions.Read;
		public AskText Title => AskText.Of("خطط العلاج", "Treatment plans");

		private static readonly Screen Me = Screen.At("Hospital", "DentalPlans");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.DentalKits, AskVocabulary.DentalDiscounts, AskVocabulary.DentalTerms, AskVocabulary.DentalAfterCare, AskVocabulary.DentalOptions };

		/// OFFERING AN ALTERNATIVE IS DONE BY HAND on the plan (dental p1, 9efd7d5c): the assistant says where and how.
		public IReadOnlyList<PageTask> Tasks => new[]
		{
			new PageTask(
				Key: "hospital.dental.plan-alternative",
				Title: AskText.Of("اقتراح خيار بديل في خطة العلاج", "Offer an alternative in a treatment plan"),
				Where: Me.Where,
				Url: Me.Url,
				Module: EntityRegistry.ScopeHospital,
				Action: HospitalActions.Consult,
				Keywords: new[]
				{
					"اقتراح بديل", "خيار بديل", "علاج بديل", "بديل في الخطه", "خيارات العلاج", "اضيف بديل للمرحله",
					"offer an alternative", "treatment alternative", "plan alternative", "treatment options",
				},
				Steps: new[]
				{
					AskText.Of("افتح " + Me.Where.Ar + " ثم الخطة. على مرحلة لم يقرر فيها المريض بعد اضغط «اقتراح بديل».",
						"Open " + Me.Where.En + ", then the plan. On a phase the patient has not decided yet press «Offer an alternative»."),
					AskText.Of("اكتب اسم الخيار بالعربية ثم بالإنجليزية، مثل «خلع السن 26 بدلًا من علاج العصب». هو طريقة أخرى للخطوة نفسها، وأضف أعماله إليه.",
						"Give the option's name in Arabic, then in English, e.g. «Extract tooth 26 instead of the root canal». It is another way of doing the same step; add its work to it."),
					AskText.Of("للاختيار أربعة خيارات على الأكثر (A–D). الأول هو المقترح ويُحسب في المجموع حتى يختار المريض، والبقية بدائل لا تُحسب إلا إذا اختيرت.",
						"A choice has at most 4 options (A–D). The first is the recommended one and counts in the totals until the patient chooses; the others count only if chosen."),
					AskText.Of("يقبل المريض خيارًا واحدًا في الاستقبال (قبول مع اسم الموقّع) أو من بوابة المريض، فتُستبعد بقية الخيارات في الحفظ نفسه وتُلغى علاماتها في المخطط. الاستبعاد ليس رفضًا للعلاج، فلا يخفض نسبة القبول.",
						"The patient accepts one option at the desk (Accept, with a signatory) or in the patient portal; the other options are set aside in the same save and their chart marks voided. Setting aside is not a refusal, so case acceptance does not drop."),
				}),
		};

		/// Built the way HospitalController builds it (ActivatorUtilities) — the service is not registered in DI.
		internal static HospitalDentalKitService KitSvc(IServiceProvider sp) => ActivatorUtilities.CreateInstance<HospitalDentalKitService>(sp);

		internal static readonly PageSay.ArNoun Works = new("لا أعمال", "عمل واحد", "عملان", "أعمال", "عملًا");

		/// One done line that is still waiting for its kit (or whose procedure names none).
		public sealed record KitLine(int LineId, int PlanId, string PlanNo, int? Tooth, int ServiceId, string Code, string Proc, string ProcEn,
			string Patient, string PatientEn, string Mrn, string? Photo, DateTime? DoneAt, int? KitItemId)
		{
			public string ProcName(bool ar) => ar || string.IsNullOrWhiteSpace(ProcEn) ? Proc : ProcEn;
			public string PatientName(bool ar) => ar || string.IsNullOrWhiteSpace(PatientEn) ? Patient : PatientEn;
			public string ToothSay(bool ar) => Tooth is int t ? (ar ? " — سن ⁦" + t.ToString(CultureInfo.InvariantCulture) + "⁩" : " — tooth " + t.ToString(CultureInfo.InvariantCulture)) : "";
		}

		/// Everything a kit answer needs: the store, every procedure's kit, the done lines still waiting, and why.
		internal sealed record Kits(int? Store, string? StoreName, IReadOnlyList<(int ServiceId, string Code, string Name, string NameEn, int? KitItemId)> Procedures,
			IReadOnlyList<KitLine> Waiting, IReadOnlyDictionary<int, HospitalResult?> WhyByKit, bool Missing)
		{
			/// The lines whose procedure names a kit that has not left yet.
			public IReadOnlyList<KitLine> Pending => Waiting.Where(l => l.KitItemId != null).ToList();
			/// The done lines whose procedure names no kit: their consumables never reached the stock.
			public IReadOnlyList<KitLine> NoKit => Waiting.Where(l => l.KitItemId == null).ToList();

			/// Why this line's kit cannot leave now — the rule's own order — or null.
			public HospitalResult? Why(KitLine l)
			{
				if (l.KitItemId is not int kid) return HospitalResult.Fail(HospitalDentalKitRules.NoKit);
				if (Store == null) return HospitalResult.Fail(HospitalDentalKitRules.NoStore);
				return WhyByKit.GetValueOrDefault(kid);
			}
		}

		internal static async Task<Kits> KitsAsync(IServiceProvider sp, CrossBuy.Models.Platform.BusinessContext ctx, CancellationToken ct)
		{
			var db = sp.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>();
			var svc = KitSvc(sp);
			var store = await svc.StoreAsync(ctx, ct);
			var procs = await svc.ProcedureKitsAsync(ctx, ct);
			var kitOf = procs.ToDictionary(p => p.ServiceId, p => p.KitItemId);
			List<KitLine> waiting;
			try
			{
				var rows = await (from l in db.Set<HospitalDentalPlanLine>().AsNoTracking()
								  where l.CompanyId == ctx.CompanyId && l.Status == HospitalDentalLineStatus.Completed && l.KitIssuedAt == null
								  join p in db.Set<HospitalDentalPlan>().AsNoTracking() on l.PlanId equals p.ID
								  join pt in db.HospitalPatients.AsNoTracking() on p.PatientId equals pt.ID
								  join s in db.HospitalServices.AsNoTracking() on l.ServiceId equals s.ID
								  orderby l.CompletedAt
								  select new { l.ID, l.PlanId, p.PlanNo, l.Tooth, l.ServiceId, s.Code, s.Name, s.NameEn, PatientId = pt.ID, P = pt.Name, PEn = pt.NameEn, pt.Mrn, pt.PhotoPath, l.CompletedAt })
								  .Take(500).ToListAsync(ct);
				var mask = await HospitalNameMask.ForAsync(db, sp.GetRequiredService<IHospitalAccessService>(), ctx, ct);   // step 4: the kits waiting - a restricted file by its number only
				waiting = rows.Select(r => new KitLine(r.ID, r.PlanId, r.PlanNo, r.Tooth, r.ServiceId, r.Code, r.Name, r.NameEn, mask.Name(r.PatientId, r.P), r.PEn == null ? null! : mask.NameEn(r.PatientId, r.PEn), r.Mrn, mask.Detail(r.PatientId, r.PhotoPath), r.CompletedAt,
					kitOf.GetValueOrDefault(r.ServiceId))).ToList();
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208)
			{
				return new Kits(store, null, procs, Array.Empty<KitLine>(), new Dictionary<int, HospitalResult?>(), true);
			}

			// Each kit asked once, in the order IssueAsync asks: components, cost-of-goods accounts, then the store's stock.
			var why = new Dictionary<int, HospitalResult?>();
			if (store != null)
			{
				var bom = sp.GetRequiredService<IBomExplosionService>();
				foreach (var kid in waiting.Where(w => w.KitItemId != null).Select(w => w.KitItemId!.Value).Distinct())
				{
					var lines = await HospitalKitStock.LinesAsync(db, bom, ctx.CompanyId, kid, store, ct);
					if (lines.Count == 0) { why[kid] = HospitalResult.Fail(HospitalDentalKitRules.NoComponents); continue; }
					var (noCogs, _) = await HospitalKitStock.CostAccountsAsync(db, ctx.CompanyId, lines, ct);
					why[kid] = noCogs ?? HospitalKitStock.ShortRefusal(lines, 1);
				}
			}
			return new Kits(store, await HospitalKitStock.StoreNameAsync(db, ctx.CompanyId, store, ct), procs, waiting, why, false);
		}

		/// The kit service's refusal, said in words a dentist or a storekeeper can act on.
		public static AskText Refusal(HospitalResult r)
		{
			string A(int i) => r.Args != null && r.Args.Length > i ? Convert.ToString(r.Args[i], CultureInfo.InvariantCulture) ?? "" : "";
			return r.Error switch
			{
				HospitalDentalKitRules.AlreadyIssued => AskText.Of("صُرف طقم هذا العمل من قبل", "this work's kit has already left the store"),
				HospitalDentalKitRules.NotDone => AskText.Of("يُصرف الطقم بعد إنجاز العمل", "the kit is issued once the work is done"),
				HospitalDentalKitRules.NoKit => AskText.Of("لا طقم معرّف لهذا الإجراء — عرّفه من بطاقة المستلزمات في إعدادات عيادة الأسنان", "this procedure names no kit — set it on the consumables card of the dental settings"),
				HospitalDentalKitRules.NoStore => AskText.Of("لم يُختر مخزن الأسنان — اختره من بطاقة المستلزمات في إعدادات عيادة الأسنان", "no dental store is chosen — choose it on the consumables card of the dental settings"),
				HospitalDentalKitRules.NoComponents => AskText.Of("صنف الطقم بلا مكونات — عرّف مكوناته في المخزون", "the kit item has no components — set its bill of materials in Inventory"),
				"Not enough {0} in the store: {1} of {2}" => AskText.Of($"لا يكفي «{A(0)}» في المخزن: المتوفر {A(1)} من {A(2)}", $"not enough “{A(0)}” in the store: {A(1)} of {A(2)}"),
				"Map the cost-of-goods account of {0}'s inventory category first" => AskText.Of($"عرّف أولًا حساب تكلفة البضاعة لفئة «{A(0)}» في المخزون", $"map the cost-of-goods account of “{A(0)}”'s inventory category first"),
				"forbidden" => AskText.Of("صرف الطقم لمن أنجز العمل أو لأمين المخزن أو للإدارة", "issuing a kit is for whoever did the work, the store's keepers or management"),
				"not_found" => AskText.Of("لم يُعثر على هذا العمل", "this work was not found"),
				HospitalDentalKitService.NoTables => AskText.Of("أعمدة أطقم الأسنان غير منشأة بعد في قاعدة البيانات", "the dental kit columns are not created yet in the database"),
				"{0}: {1}" => AskText.Of($"{A(0)}: {A(1)}", $"{A(0)}: {A(1)}"),
				_ => AskText.Of(r.Error ?? "", r.Error ?? ""),
			};
		}

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null)
				return PageReport.Refuse(AskRefusal.NoCompany, AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request."));

			var insurance = ActivatorUtilities.CreateInstance<HospitalInsuranceService>(_sp);
			var dental = ActivatorUtilities.CreateInstance<HospitalDentalService>(_sp, insurance);
			var (_, stats) = await dental.PlansAsync(ctx, DateTime.UtcNow, ct);
			var k = await KitsAsync(_sp, ctx, ct);
			var waiting = await DentalDiscounts.WaitingAsync(_sp, ctx, await DentalDiscounts.PlansAsync(_sp, ctx, ct), ct);
			static string N(int v) => v.ToString(CultureInfo.InvariantCulture);
			string money = stats.AcceptedNotDone.ToString("N" + stats.Decimals, CultureInfo.InvariantCulture) + (stats.Currency is string c ? " " + c : "");
			int pending = k.Pending.Count, noKit = k.NoKit.Count;
			int withKit = k.Procedures.Count(p => p.KitItemId != null);

			var findings = new List<PageFinding>();
			if (pending > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"أعمال منجزة لم يُصرف طقمها من مخزن الأسنان: {PageSay.Ar(pending, Works)} — مخزونها في الدفاتر أعلى مما على الرف.",
					$"Done work whose kit has not left the dental store: {PageSay.En(pending, "line", "lines")} — the books show more stock than the shelf holds.")));
			if (noKit > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"أعمال منجزة لا طقم معرّف لإجرائها: {PageSay.Ar(noKit, Works)} — مستلزماتها لم تُخصم من المخزون ولا تكلفة لها.",
					$"Done work whose procedure names no kit: {PageSay.En(noKit, "line", "lines")} — its consumables were never taken from stock or costed.")));
			if (k.Store == null && withKit > 0)
				findings.Add(new PageFinding(AskText.Of("لم يُختر مخزن الأسنان، فلا يخرج أي طقم.", "No dental store is chosen, so no kit can leave.")));
			if (waiting.Count > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"طلبات خصم تنتظر موافقة مدير: {PageSay.Ar(waiting.Count, DentalDiscounts.Requests)}؛ أقدمها على الخطة ⁦{waiting[0].Plan.PlanNo}⁩ ({DentalDiscounts.Pct(waiting[0].Pct)}).",
					$"{PageSay.En(waiting.Count, "discount is", "discounts are")} waiting for a manager; the oldest is on plan {waiting[0].Plan.PlanNo} ({DentalDiscounts.Pct(waiting[0].Pct)}).")));
			if (findings.Count == 0)
				findings.Add(new PageFinding(AskText.Of("كل عمل منجز صُرف طقمه.", "Every piece of done work has had its kit issued."), false));

			return new PageReport
			{
				Answered = true,
				Spoken = AskText.Of(
					$"خطط قُدّمت هذا الشهر: {N(stats.PresentedThisMonth)}، وعمل مقبول لم يُنجز بقيمة {money}. "
						+ (pending + noKit == 0 ? "ولا عمل منجز ينتظر طقمه." : $"أعمال منجزة بلا طقم مصروف: {PageSay.Ar(pending + noKit, Works)}."),
					$"{N(stats.PresentedThisMonth)} plans presented this month, and {money} of accepted work not done yet. "
						+ (pending + noKit == 0 ? "No done work is waiting for its kit." : $"{PageSay.En(pending + noKit, "done line has", "done lines have")} no kit issued.")),
				Figures = new List<PageFigure>
				{
					new("presented", AskText.Of("خطط هذا الشهر", "Plans this month"), N(stats.PresentedThisMonth)),
					new("acceptance", AskText.Of("نسبة القبول", "Acceptance"), stats.AcceptanceRate == null ? "—" : stats.AcceptanceRate.Value.ToString("0.#", CultureInfo.InvariantCulture) + "%"),
					new("acceptedNotDone", AskText.Of("مقبول لم يُنجز", "Accepted, not done"), money),
					new("kitPending", AskText.Of("بانتظار صرف الطقم", "Kit not issued"), N(pending), pending > 0),
					new("noKit", AskText.Of("منجز بلا طقم معرّف", "Done, no kit set"), N(noKit), noKit > 0),
					new("store", AskText.Of("مخزن الأسنان", "Dental store"), k.StoreName ?? "—", k.Store == null),
					new("discountsWaiting", AskText.Of("خصومات تنتظر الموافقة", "Discounts waiting"), N(waiting.Count), waiting.Count > 0),
				},
				Findings = findings,
				AtUtc = DateTime.UtcNow,
				Provenance = new AskProvenance
				{
					CompanyId = scope.CompanyId,
					Sources = new[] { "HospitalDentalPlans", "HospitalDentalPlanLines", "HospitalProcedureKits", "HospitalUnitKits", "StockBalances", "HospitalDentalDiscounts" },
					Authority = EntityRegistry.ScopeHospital + ":" + HospitalActions.Read,
				},
			};
		}

		/// <summary>Does the sentence speak of the kit or the consumables? Exposed for the tests.</summary>
		public static bool AsksKit(string? question)
			=> ArabicText.Words(question).Any(w =>
				w.Contains("طقم", StringComparison.Ordinal) || w.Contains("اطقم", StringComparison.Ordinal)
				|| w.Contains("مستلزم", StringComparison.Ordinal) || w.Contains("مستهلك", StringComparison.Ordinal)
				|| w is "kit" or "kits" or "consumable" or "consumables" or "supplies");

		/// <summary>Does the sentence ask what a procedure uses? Exposed for the tests.</summary>
		public static bool AsksUses(string? question)
			=> ArabicText.Words(question).Any(w =>
				w.Contains("يستخدم", StringComparison.Ordinal) || w.Contains("يستهلك", StringComparison.Ordinal) || w.Contains("مكونات", StringComparison.Ordinal)
				|| w is "يحتاج" or "محتاج" or "uses" or "use" or "components" or "contains" or "needs");

		// Words that say "kit" or "procedure" — never part of a procedure's NAME match («طقم أسنان» is a procedure).
		private static readonly HashSet<string> NotNameWords = new(StringComparer.Ordinal)
		{
			"طقم", "اطقم", "مستلزمات", "مستهلكات", "اجراء", "عمليه", "يستخدم", "يستهلك", "مكونات", "ماذا", "ايه", "ايش", "وش", "شو", "في", "من", "علي", "الي",
			"kit", "kits", "procedure", "what", "does", "the", "use", "uses", "for", "of", "in",
		};

		private static string Bare(string w) => w.StartsWith("ال", StringComparison.Ordinal) && w.Length > 4 ? w[2..] : w;

		/// <summary>The procedure the sentence names: its code («DEN-410»), or the words of its name. Exposed for the tests.</summary>
		/// <returns>The one procedure, or every candidate when the name words fit more than one equally.</returns>
		public static IReadOnlyList<(int ServiceId, string Code, string Name, string NameEn, int? KitItemId)> ProceduresNamed(
			string? question, IReadOnlyList<(int ServiceId, string Code, string Name, string NameEn, int? KitItemId)> procs)
		{
			var byCode = procs.Where(p => ArabicText.SaysCode(question, p.Code)).OrderByDescending(p => p.Code.Length).ToList();
			if (byCode.Count > 0) return byCode.Take(1).ToList();
			var said = ArabicText.Words(question).Select(Bare).Where(w => w.Length >= 3 && !NotNameWords.Contains(w)).ToHashSet(StringComparer.Ordinal);
			if (said.Count == 0) return Array.Empty<(int, string, string, string, int?)>();
			var scored = procs.Select(p => (p, n: ArabicText.Words(p.Name + " " + p.NameEn).Select(Bare).Where(w => w.Length >= 3 && !NotNameWords.Contains(w)).Distinct().Count(said.Contains)))
				.Where(x => x.n > 0).ToList();
			if (scored.Count == 0) return Array.Empty<(int, string, string, string, int?)>();
			int best = scored.Max(x => x.n);
			return scored.Where(x => x.n == best).Select(x => x.p).ToList();
		}

		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return null;
			bool ar = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			// THE PLAN DISCOUNTS (dental phase 3c) — DentalDiscountActs.cs.
			if (await DentalDiscounts.AnswerAsync(_sp, ctx, question, ar, ct) is PageAnswer discount) return discount;
			if (await DentalTerms.AnswerAsync(_sp, ctx, question, ar, ct) is PageAnswer terms) return terms;   // dental phase 3b: instalments
			if (await DentalAfterCare.AnswerAsync(_sp, ctx, question, ar, ct) is PageAnswer care) return care;   // dental phase 3g: care instructions
			if (await DentalOptions.AnswerAsync(_sp, ctx, question, ar, ct) is PageAnswer options) return options;   // dental p1: plan alternatives
			bool kit = AsksKit(question), uses = AsksUses(question);
			if (!kit && !uses) return null;
			var k = await KitsAsync(_sp, ctx, ct);
			if (k.Missing)
				return new PageAnswer { Answered = true, Spoken = Refusal(HospitalResult.Fail(HospitalDentalKitService.NoTables)) };

			// FACTS, NOT ROWS (see DentalLabPage): the reason beside each line IS the answer, so it passes through as written.

			// WHAT A PROCEDURE USES.
			var named = ProceduresNamed(question, k.Procedures);
			if (named.Count > 1 && named.Count <= 12)
				return new PageAnswer
				{
					Answered = true,
					Spoken = AskText.Of("أي إجراء تقصد؟ الاسم يطابق أكثر من إجراء:", "Which procedure? The name fits more than one:"),
					Facts = named.Select(p => $"• {p.Code} — " + (ar ? p.Name : p.NameEn)).ToList(),
				};
			if (named.Count == 1)
			{
				var p = named[0];
				string pn = ar ? p.Name : p.NameEn;
				if (p.KitItemId is not int kid)
					return new PageAnswer
					{
						Answered = true,
						Spoken = AskText.Of($"الإجراء {p.Code} «{p.Name}» لا طقم معرّف له، فلا يخرج شيء من المخزون حين يُنجز.",
							$"Procedure {p.Code} “{p.NameEn}” names no kit, so nothing leaves the stock when it is done."),
						Notes = AskText.Of("يُعرّف الطقم من بطاقة المستلزمات في إعدادات عيادة الأسنان (صلاحية الإدارة).", "A kit is set on the consumables card of the dental settings (manage permission)."),
					};
				var db = _sp.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>();
				var lines = await HospitalKitStock.LinesAsync(db, _sp.GetRequiredService<IBomExplosionService>(), ctx.CompanyId, kid, k.Store, ct);
				var kitName = await db.Items.AsNoTracking().Where(i => i.ID == kid && i.CompanyID == ctx.CompanyId).Select(i => new { i.ItemCode, i.Name, i.NameEn }).FirstOrDefaultAsync(ct);
				string kn = kitName == null ? "#" + kid : kitName.ItemCode + " · " + (ar ? kitName.Name : DisplayName.Or(kitName.NameEn, kitName.Name));
				var inv = CultureInfo.InvariantCulture;
				return new PageAnswer
				{
					Answered = true,
					Spoken = lines.Count == 0
						? AskText.Of($"طقم الإجراء {p.Code} «{p.Name}» هو {kn}، لكنه بلا مكونات معرّفة.", $"Procedure {p.Code} “{p.NameEn}” uses kit {kn}, but it has no components set.")
						: AskText.Of($"الإجراء {p.Code} «{p.Name}» يصرف الطقم {kn}: {PageSay.Ar(lines.Count, PageSay.Items)}.",
							$"Procedure {p.Code} “{p.NameEn}” issues kit {kn}: {PageSay.En(lines.Count, "item", "items")}."),
					Facts = lines.Select(l => ar
						? $"• {l.Name} — {l.Qty.ToString("0.###", inv)}" + (k.Store != null ? $" (في المخزن {l.InStore.ToString("0.###", inv)})" : "")
						: $"• {DisplayName.Or(l.NameEn, l.Name)} — {l.Qty.ToString("0.###", inv)}" + (k.Store != null ? $" (in store {l.InStore.ToString("0.###", inv)})" : "")).ToList(),
					Notes = k.Store == null ? Refusal(HospitalResult.Fail(HospitalDentalKitRules.NoStore)) : null,
				};
			}
			if (!kit) return null;

			// THE DONE WORK STILL WAITING FOR ITS KIT.
			var pending = k.Pending;
			var noKit = k.NoKit;
			if (pending.Count + noKit.Count == 0)
				return new PageAnswer
				{
					Answered = true,
					Spoken = AskText.Of("كل عمل منجز صُرف طقمه من مخزن الأسنان.", "Every piece of done work has had its kit issued from the dental store."),
				};
			var facts = pending.Take(25).Select(l =>
			{
				var why = k.Why(l);
				return ar
					? $"• ⁦{l.PlanNo}⁩{l.ToothSay(true)} — {l.Patient} — {l.Proc} — " + (why == null ? "جاهز للصرف" : Refusal(why).Ar)
					: $"• {l.PlanNo}{l.ToothSay(false)} — {l.PatientName(false)} — {l.ProcName(false)} — " + (why == null ? "ready to issue" : Refusal(why).En);
			}).ToList();
			if (noKit.Count > 0)
			{
				var procs = noKit.GroupBy(l => l.Code).Select(g => g.Key + " " + (ar ? g.First().Proc : g.First().ProcName(false))).Take(8);
				facts.Add(ar
					? $"• بلا طقم معرّف ({PageSay.Ar(noKit.Count, Works)}): " + string.Join("، ", procs)
					: $"• No kit set ({PageSay.En(noKit.Count, "line", "lines")}): " + string.Join(", ", procs));
			}
			int ready = pending.Count(l => k.Why(l) == null);
			return new PageAnswer
			{
				Answered = true,
				Spoken = AskText.Of(
					(pending.Count > 0 ? $"أعمال منجزة لم يُصرف طقمها: {PageSay.Ar(pending.Count, Works)}" + (ready > 0 ? $"، جاهز للصرف منها {PageSay.Ar(ready, Works)}" : "، ولا شيء منها يمكن صرفه الآن — السبب أمام كل عمل") + ". " : "")
						+ (noKit.Count > 0 ? (pending.Count > 0 ? "و" : "") + $"أعمال منجزة لا طقم لإجرائها: {PageSay.Ar(noKit.Count, Works)} — مستلزماتها لم تُخصم من المخزون." : ""),
					(pending.Count > 0 ? $"{PageSay.En(pending.Count, "done line has", "done lines have")} no kit issued" + (ready > 0 ? $"; {ready} can be issued now" : "; none can be issued yet — the reason is beside each") + ". " : "")
						+ (noKit.Count > 0 ? $"{PageSay.En(noKit.Count, "done line's", "done lines'")} procedure names no kit — those consumables never left the stock." : "")),
				Facts = facts,
				Notes = AskText.Of(
					"صرف الطقم يُخرج مكوناته من مخزن الأسنان بتكلفتها إلى حساب تكلفة البضاعة. قل «اصرف طقم الخطة … سن …»، أو اضغط «اصرف الطقم» في الخطة.",
					"Issuing a kit takes its components out of the dental store at cost, to cost of goods. Say “issue the kit for plan … tooth …”, or press “Issue the kit” on the plan."),
			};
		}
	}

	// «اصرف طقم الخطة TP-2026-0001 سن 36»
	public sealed class DentalKitIssueAction : IPageAction
	{
		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public DentalKitIssueAction(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => DentalPlansPage.PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		/// IssueAsync accepts consult, pharmacy or manage; the plan's own button is shown to `consult`.
		public string Action => HospitalActions.Consult;
		public string Key => "dental.kit.issue";
		/// Stock movements are corrected by the line's undo (the kit comes back at the cost it left at), never deleted.
		public PageUndo Undo => PageUndo.Correctable;
		public AskText Title => AskText.Of("صرف طقم عمل أسنان", "Issue a dental kit");
		public AskText Example => AskText.Of("اصرف طقم الخطة TP-2026-0001 سن 36", "Issue the kit for plan TP-2026-0001 tooth 36");

		/// <summary>EVERY PHRASE SAYS «طقم» WITH A VERB OF ISSUING.</summary>
		/// The patient, for a sentence that names them instead of the plan number. Narrow's rule.
		public IReadOnlyList<PageField> Reads => PageSubject.PatientOnly;

		public IReadOnlyCollection<string> Keywords => new[]
		{
			"اصرف الطقم", "اصرف طقم", "صرف الطقم", "صرف طقم", "اخرج الطقم", "اخرج طقم", "اصرفلي الطقم", "اصرفلي طقم",
			"issue the kit", "issue kit", "issue the dental kit", "dispense the kit",
		};

		public IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("افتح «خطط العلاج» ثم الخطة.", "Open “Treatment plans”, then the plan."),
			AskText.Of("العمل المنجز الذي لم يُصرف طقمه عليه شارة «لم يُصرف الطقم» وزر «اصرف الطقم».", "Done work whose kit has not left carries “Kit not issued” and an “Issue the kit” button."),
			AskText.Of("قبلها: اختر مخزن الأسنان وعرّف طقم كل إجراء من بطاقة المستلزمات في إعدادات عيادة الأسنان.", "Before that: choose the dental store and set each procedure's kit on the consumables card of the dental settings."),
		};

		private static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		private static readonly AskText FWork = AskText.Of("العمل", "Work");
		private static readonly AskText FKit = AskText.Of("الطقم", "Kit");
		private static readonly AskText NoCompany = AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request.");

		private PagePlan Blocked(AskText label, AskText problem, IReadOnlyList<PageChoice>? choices = null, params PagePlanField[] before)
			=> new()
			{
				Page = Page,
				Fields = before.Append(new PagePlanField("blocked", label, null, problem)).ToList(),
				Choices = choices ?? Array.Empty<PageChoice>(),
			};

		private static int? Pressed(string q)
		{
			var m = Regex.Match(q, @"_p(\d{1,9})\b");
			return m.Success && int.TryParse(m.Groups[1].Value, out var id) ? id : null;
		}

		/// <summary>The lines the sentence narrows to: the plan it names, then the tooth. Exposed for the tests.</summary>
		public static IReadOnlyList<DentalPlansPage.KitLine> LinesNamed(string? question, IReadOnlyList<DentalPlansPage.KitLine> lines)
		{
			var plans = lines.Select(l => l.PlanNo).Distinct().Where(no => ArabicText.SaysCode(question, no)).OrderByDescending(no => no.Length).Take(1).ToList();
			var hit = plans.Count == 1 ? lines.Where(l => l.PlanNo == plans[0]).ToList() : new List<DentalPlansPage.KitLine>();
			if (hit.Count == 0) return hit;
			// A tooth is a two-digit FDI number (11–48 permanent, 51–85 primary) that is not part of the plan number.
			var rest = Regex.Replace(ArabicText.Fold(question).Replace(ArabicText.Fold(plans[0]), " ", StringComparison.Ordinal), @"[^\d٠-٩]+", " ");
			var teeth = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(DentalLabPage.Digits)
				.Select(d => int.TryParse(d, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0).Where(n => n is >= 11 and <= 85).ToHashSet();
			if (teeth.Count > 0)
			{
				var byTooth = hit.Where(l => l.Tooth is int t && teeth.Contains(t)).ToList();
				if (byTooth.Count > 0) return byTooth;
			}
			return hit;
		}

		public Task<PagePlan> PlanAsync(string question, AskScope scope, CancellationToken ct = default)
			=> PlanAsync(question, PageReading.Nothing, scope, ct);

		public async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);
			var q = question ?? "";
			bool ar = IsAr;
			var k = await DentalPlansPage.KitsAsync(_sp, ctx, ct);
			if (k.Missing) return Blocked(FKit, DentalPlansPage.Refusal(HospitalResult.Fail(HospitalDentalKitService.NoTables)));

			DentalPlansPage.KitLine? line = null;
			IReadOnlyList<DentalPlansPage.KitLine> offer = k.Pending;
			if (Pressed(q) is int id) line = k.Waiting.FirstOrDefault(l => l.LineId == id);
			else
			{
				var named = PageSubject.Narrow(LinesNamed(q, k.Waiting).ToList(), (reading ?? PageReading.Nothing).Said(PageSubject.PatientKey),
					f => f, f => k.Waiting.Where(x => PageSubject.NameIs(f, x.Patient, x.PatientEn)).ToList());
				if (named.Count == 1) line = named[0];
				else if (named.Count > 1) offer = named;
			}

			if (line == null)
			{
				if (offer.Count == 0)
					return Blocked(FWork, k.NoKit.Count > 0
						? AskText.Of($"لا عمل منجز ينتظر طقمًا معرّفًا. أعمال منجزة بلا طقم معرّف لإجرائها: {PageSay.Ar(k.NoKit.Count, DentalPlansPage.Works)} — عرّف أطقمها أولًا من إعدادات عيادة الأسنان.",
							$"No done work is waiting for a kit that is set. {PageSay.En(k.NoKit.Count, "done line's", "done lines'")} procedure names no kit — set those kits first in the dental settings.")
						: AskText.Of("لا عمل منجز ينتظر طقمه؛ كل طقم صُرف.", "No done work is waiting for its kit; every kit has left."));
				return Blocked(FWork, AskText.Of("أي عمل تقصد؟ هذه أعمال منجزة لم يُصرف طقمها:", "Which work? These are done and their kit has not left:"),
					offer.Take(12).Select(l => new PageChoice(
						Label: l.PlanNo + l.ToothSay(ar) + " · " + l.PatientName(ar),
						Detail: l.Code + " " + l.ProcName(ar) + (k.Why(l) is { } w ? " · " + (ar ? DentalPlansPage.Refusal(w).Ar : DentalPlansPage.Refusal(w).En) : ""),
						Photo: l.Photo ?? string.Empty,
						Question: q.Trim() + " _p" + l.LineId.ToString(CultureInfo.InvariantCulture),
						Initials: HospitalUi.Initials(l.Patient))).ToList());
			}

			var keep = new List<PagePlanField>
			{
				new("work", FWork, line.Code + " · " + line.ProcName(ar) + line.ToothSay(ar), Detail: line.PatientName(ar) + " · " + line.Mrn),
				new("plan", AskText.Of("الخطة", "Plan"), line.PlanNo),
				new("store", AskText.Of("المخزن", "Store"), k.StoreName ?? "—"),
			};

			// THE SERVICE'S OWN CHECKS, before the confirm and in words — IssueAsync asks them again on run.
			if (k.Why(line) is { } why)
				return Blocked(FKit, AskText.Of(DentalPlansPage.Refusal(why).Ar + ".", DentalPlansPage.Refusal(why).En + "."), null, keep.ToArray());

			keep.Add(new PagePlanField("entry", AskText.Of("ما سيُحفظ", "What will be saved"), ar
				? "حركة صرف لكل مكوّن من مخزن الأسنان بتكلفته، مقابل حساب تكلفة البضاعة لفئته — ويُختم العمل بها فلا يُصرف طقمه مرتين."
				: "An issue movement for each component out of the dental store at cost, against its category's cost-of-goods account — and the work is stamped, so its kit cannot leave twice."));
			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"سيُصرف طقم «{line.Proc}» للخطة ⁦{line.PlanNo}⁩{line.ToothSay(true)} من {k.StoreName}. تصحيحه بالتراجع عن إنجاز العمل فيعود الطقم إلى المخزن بتكلفته.",
					$"The kit of “{line.ProcName(false)}” for plan {line.PlanNo}{line.ToothSay(false)} will leave {k.StoreName}. Undoing the work brings the kit back at its cost."),
				Fields = keep,
				Parameters = new Dictionary<string, string?>
				{
					["line"] = line.LineId.ToString(CultureInfo.InvariantCulture),
					["planNo"] = line.PlanNo,
					["plan"] = line.PlanId.ToString(CultureInfo.InvariantCulture),
				},
			};
		}

		public async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			if (!int.TryParse(plan.Parameters.GetValueOrDefault("line"), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
				return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");
			var no = plan.Parameters.GetValueOrDefault("planNo") ?? "";
			var planId = plan.Parameters.GetValueOrDefault("plan") ?? "";

			// The service asks everything again — authority, the rule, the store, the stock — and writes through IStockService.
			var r = await DentalPlansPage.KitSvc(_sp).IssueAsync(ctx, id, ctx.UserId, DateTime.UtcNow, ct);
			if (!r.Ok)
			{
				var why = DentalPlansPage.Refusal(r);
				return new PageDone(false, AskText.Of($"لم يُصرف الطقم ({no}): {why.Ar}", $"The kit was not issued ({no}): {why.En}"), r.Error);
			}
			return new PageDone(true, AskText.Of($"صُرف الطقم من مخزن الأسنان ({no}).", $"The kit has left the dental store ({no})."), null, r.Id, "/Hospital/Dental/Plan/" + planId);
		}
	}
}
