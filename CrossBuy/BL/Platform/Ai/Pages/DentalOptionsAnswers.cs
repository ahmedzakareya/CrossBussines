using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// TREATMENT-PLAN ALTERNATIVES, read aloud on the plans screen (the hospital tab's dental p1, 9efd7d5c / 24961079,
	// SQL-99). A phase may be offered with alternatives — «علاج قناة السن 26» (A) or «خلع السن 26 بدلًا منه» (B) —
	// and the patient accepts ONE, at the desk or in the portal; the others are set aside in the same save.
	//
	//   · «أي الخطط تنتظر اختيار المريض بين الخيارات؟»  → every choice with no option accepted and one still pending.
	//   · «ماذا اختار المريض للسن 26؟» / «… في الخطة TP-2026-0005؟» → that choice's options, which one was accepted,
	//     by whom and where (desk or portal), and which were set aside.
	//
	// EVERY RULE IS HospitalDentalOptionRules': the group (OptionOf → the first option), the order and letters, what
	// "set aside" means. This layer decides none of it and writes nothing: accepting is the patient's signature.
	// A missing OptionOf column (SQL-99 not applied) is said as such, never as "no plans have options".
	// =================================================================================================
	public static class DentalOptions
	{
		internal static readonly PageSay.ArNoun Choices = new("لا خيارات", "خيار واحد", "خياران", "خيارات", "خيارًا");
		/// A choice between options is a DECISION («اختيار»), not an option («خيار»): live, «خيار واحد ينتظر، واختير في
		/// 3 خيارات» read as if options were waiting.
		internal static readonly PageSay.ArNoun Decisions = new("لا اختيارات", "اختيار واحد", "اختياران", "اختيارات", "اختيارًا");
		/// The option letter isolated (LRI…PDI): a line that began with a bare «A» was laid out left-to-right in Arabic.
		private static string L(string? letter) => "⁦" + (letter ?? "") + "⁩";

		/// One choice: the options of one group, in HospitalDentalOptionRules' order, with the teeth each one's work is on.
		public sealed record Choice(int PlanId, string PlanNo, string Patient, string PatientEn, IReadOnlyList<HospitalDentalPlanPhase> Options,
			IReadOnlyDictionary<int, IReadOnlyList<int>> TeethByPhase)
		{
			public HospitalDentalPlanPhase? Accepted => Options.FirstOrDefault(o => o.Decision == HospitalDentalDecision.Accepted);
			/// Nothing accepted and an option still open: the patient has yet to choose.
			public bool Waiting => Accepted == null && Options.Any(o => o.Decision == HospitalDentalDecision.Pending);
			/// Every option declined, none accepted: the patient refused the step.
			public bool AllDeclined => Options.All(o => o.Decision == HospitalDentalDecision.Declined);
			public IEnumerable<int> Teeth => Options.SelectMany(o => TeethByPhase.GetValueOrDefault(o.ID) ?? Array.Empty<int>()).Distinct();
			public string PatientName(bool ar) => ar || string.IsNullOrWhiteSpace(PatientEn) ? Patient : PatientEn;
		}

		public sealed record Loaded(IReadOnlyList<Choice> Choices, string Notation, bool Missing);

		/// <summary>Does the sentence speak of a plan's options or alternatives, or of what the patient chose? Exposed for the tests.</summary>
		public static bool AsksOptions(string? question)
		{
			var w = ArabicText.Words(question);
			return w.Any(x => x.Contains("خيار", StringComparison.Ordinal) || x.Contains("بديل", StringComparison.Ordinal) || x.Contains("بدائل", StringComparison.Ordinal)
				|| x.Contains("اختار", StringComparison.Ordinal) || x.Contains("اختيار", StringComparison.Ordinal) || x.Contains("استبعد", StringComparison.Ordinal)
				|| x.StartsWith("option", StringComparison.Ordinal) || x.StartsWith("alternativ", StringComparison.Ordinal)
				|| x is "chose" or "chosen" or "choose" or "choice" or "choices");
		}

		/// <summary>The choices built from phase rows, one per (plan, group) with two options or more. Pure: exposed for the tests.</summary>
		public static List<Choice> Build(IEnumerable<HospitalDentalPlanPhase> phases, IReadOnlyDictionary<int, (string PlanNo, string Patient, string PatientEn)> plans,
			IReadOnlyDictionary<int, IReadOnlyList<int>> teethByPhase)
		{
			var list = phases.ToList();
			var done = new HashSet<(int, int)>();
			var result = new List<Choice>();
			foreach (var p in list.OrderBy(x => x.PlanId).ThenBy(x => x.Seq).ThenBy(x => x.ID))
			{
				var key = (p.PlanId, HospitalDentalOptionRules.Group(p));
				if (!done.Add(key)) continue;
				var group = HospitalDentalOptionRules.GroupOf(p, list);
				if (group.Count < 2 || !plans.TryGetValue(p.PlanId, out var plan)) continue;
				result.Add(new Choice(p.PlanId, plan.PlanNo, plan.Patient, plan.PatientEn, group, teethByPhase));
			}
			return result;
		}

		private static string Date(DateTime d) => "⁦" + d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "⁩";

		/// One option in words: its letter, its name, and what became of it.
		public static AskText Option(HospitalDentalPlanPhase o, Choice c)
		{
			string letter = HospitalDentalOptionRules.Letter(o, c.Options) ?? "";
			string tag = o.OptionOf == null ? " (المقترح)" : "";
			string tagEn = o.OptionOf == null ? " (recommended)" : "";
			string en = string.IsNullOrWhiteSpace(o.TitleEn) ? o.Title : o.TitleEn;
			AskText state;
			if (o.Decision == HospitalDentalDecision.Accepted)
			{
				string where = o.SignedPortalAccountId != null ? "من بوابة المريض" : "في الاستقبال";
				string whereEn = o.SignedPortalAccountId != null ? "in the patient portal" : "at the desk";
				string who = string.IsNullOrWhiteSpace(o.Signatory) ? "" : "، وقّع " + o.Signatory;
				string whoEn = string.IsNullOrWhiteSpace(o.Signatory) ? "" : ", signed by " + o.Signatory;
				string when = o.DecidedAt is DateTime d ? " " + Date(d) : "";
				state = AskText.Of($"اختاره المريض {where}{when}{who}", $"chosen {whereEn}{when}{whoEn}");
			}
			else if (HospitalDentalOptionRules.SetAside(o, c.Options))
				state = AskText.Of("استُبعد: اختير خيار آخر", "set aside: another option was chosen");
			else if (o.Decision == HospitalDentalDecision.Declined)
				state = AskText.Of("رفضه المريض", "declined");
			else
				state = AskText.Of("بانتظار الاختيار", "waiting for the choice");
			return AskText.Of($"الخيار {L(letter)} «{o.Title}»{tag}: {state.Ar}", $"Option {letter} “{en}”{tagEn}: {state.En}");
		}

		private static AskText Head(Choice c, string notation)
		{
			var teeth = c.Teeth.OrderBy(t => t).ToList();
			string ar = teeth.Count == 0 ? "" : " — " + (teeth.Count == 1 ? "سن " : "أسنان ") + string.Join("، ", teeth.Select(t => HospitalToothNotation.Shown(t, notation)));
			string en = teeth.Count == 0 ? "" : " — " + (teeth.Count == 1 ? "tooth " : "teeth ") + string.Join(", ", teeth.Select(t => HospitalToothNotation.Shown(t, notation)));
			return AskText.Of($"⁦{c.PlanNo}⁩ — {c.Patient}{ar}", $"{c.PlanNo} — {c.PatientName(false)}{en}");
		}

		/// <summary>The answer from the choices alone. Pure: exposed for the tests.</summary>
		/// <param name="planNo">The plan the sentence names, or null.</param>
		/// <param name="tooth">The tooth the sentence names, in FDI, or null.</param>
		public static (AskText Spoken, List<AskText> Facts) Say(IReadOnlyList<Choice> all, string? planNo, int? tooth, string? patient, string notation)
		{
			var facts = new List<AskText>();
			var hit = all.Where(c => (planNo == null || string.Equals(c.PlanNo, planNo, StringComparison.OrdinalIgnoreCase))
				&& (tooth == null || c.Teeth.Contains(tooth.Value))
				&& (patient == null || PageSubject.NameIs(patient, c.Patient, c.PatientEn))).ToList();
			bool narrowed = planNo != null || tooth != null || patient != null;
			string toothAr = tooth is int t ? " للسن " + HospitalToothNotation.Shown(t, notation) : "";
			string toothEn = tooth is int t2 ? " for tooth " + HospitalToothNotation.Shown(t2, notation) : "";

			if (narrowed)
			{
				if (hit.Count == 0)
					return (AskText.Of($"لا خيارات بديلة{toothAr}" + (planNo != null ? $" في الخطة ⁦{planNo}⁩" : "") + "؛ العلاج بخيار واحد.",
						$"No alternatives were offered{toothEn}" + (planNo != null ? $" on plan {planNo}" : "") + "; the treatment has a single option."), facts);
				foreach (var c in hit.Take(6))
				{
					var h = Head(c, notation);
					facts.Add(AskText.Of("• " + h.Ar, "• " + h.En));
					foreach (var o in c.Options) { var s = Option(o, c); facts.Add(AskText.Of("   " + s.Ar, "   " + s.En)); }
				}
				if (hit.Count == 1)
				{
					var c = hit[0];
					if (c.Accepted is HospitalDentalPlanPhase a)
					{
						string l = HospitalDentalOptionRules.Letter(a, c.Options) ?? "";
						string en = string.IsNullOrWhiteSpace(a.TitleEn) ? a.Title : a.TitleEn;
						return (AskText.Of($"اختار المريض{toothAr} الخيار {L(l)} «{a.Title}»، واستُبعد ما سواه. يُحسب هذا الخيار وحده في المجموع والمخطط وعرض السعر.",
							$"The patient chose{toothEn} option {l} “{en}”; the others were set aside. Only this option counts in the totals, the chart and the quote."), facts);
					}
					if (c.AllDeclined)
						return (AskText.Of($"رفض المريض كل الخيارات{toothAr}.", $"The patient declined every option{toothEn}."), facts);
					return (AskText.Of($"لم يختر المريض بعد{toothAr}: {PageSay.Ar(c.Options.Count, Choices)}، ويُحسب الخيار المقترح (الأول) في المجموع حتى يختار.",
						$"The patient has not chosen yet{toothEn}: {c.Options.Count} options; the recommended (first) one counts in the totals until a choice is made."), facts);
				}
				return (AskText.Of($"السؤال يطابق أكثر من اختيار: {PageSay.Ar(hit.Count, Decisions)}.", $"That fits more than one choice: {hit.Count}."), facts);
			}

			var waiting = all.Where(c => c.Waiting).ToList();
			int chosen = all.Count(c => c.Accepted != null);
			foreach (var c in waiting.Take(25))
			{
				var h = Head(c, notation);
				facts.Add(AskText.Of($"• {h.Ar}: " + string.Join(" / ", c.Options.Select(o => "الخيار " + L(HospitalDentalOptionRules.Letter(o, c.Options)) + " «" + o.Title + "»")),
					$"• {h.En}: " + string.Join(" / ", c.Options.Select(o => (HospitalDentalOptionRules.Letter(o, c.Options) ?? "") + " “" + (string.IsNullOrWhiteSpace(o.TitleEn) ? o.Title : o.TitleEn) + "”"))));
			}
			if (all.Count == 0)
				return (AskText.Of("لا خطة فيها خيارات بديلة بعد.", "No plan has alternatives yet."), facts);
			if (waiting.Count == 0)
				return (AskText.Of($"لا خطة تنتظر اختيار المريض. حُسم من قبل: {PageSay.Ar(chosen, Decisions)}.",
					$"No plan is waiting on the patient's choice; {chosen} {(chosen == 1 ? "choice was" : "choices were")} made already."), facts);
			return (AskText.Of($"تنتظر قرار المريض بين خيارات: {PageSay.Ar(waiting.Count, Decisions)}" + (chosen > 0 ? $"، وحُسم من قبل: {PageSay.Ar(chosen, Decisions)}" : "") + ". حتى يختار يُحسب الخيار المقترح (الأول) في المجموع.",
				$"{waiting.Count} {(waiting.Count == 1 ? "choice is" : "choices are")} waiting on the patient" + (chosen > 0 ? $", and {chosen} {(chosen == 1 ? "was" : "were")} made already" : "") + ". Until then the recommended (first) option counts in the totals."), facts);
		}

		internal static async Task<Loaded> LoadAsync(IServiceProvider sp, CrossBuy.Models.Platform.BusinessContext ctx, CancellationToken ct)
		{
			var db = sp.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>();
			var notation = await HospitalToothNotation.NotationAsync(db, ctx.CompanyId, ct);
			try
			{
				var all = db.Set<HospitalDentalPlanPhase>().AsNoTracking().Where(p => p.CompanyId == ctx.CompanyId);
				var phases = await all.Where(p => p.OptionOf != null || all.Any(x => x.OptionOf == p.ID)).Take(2000).ToListAsync(ct);
				if (phases.Count == 0) return new Loaded(Array.Empty<Choice>(), notation, false);
				var planIds = phases.Select(p => p.PlanId).Distinct().ToList();
				var plans = await (from p in db.Set<HospitalDentalPlan>().AsNoTracking().Where(p => p.CompanyId == ctx.CompanyId && planIds.Contains(p.ID))
								   join pt in db.HospitalPatients.AsNoTracking() on p.PatientId equals pt.ID
								   select new { p.ID, p.PlanNo, p.PatientId, pt.Name, pt.NameEn }).ToListAsync(ct);
				var mask = await HospitalNameMask.ForAsync(db, sp.GetRequiredService<IHospitalAccessService>(), ctx, ct);   // step 4: a restricted file by its plan number only
				var phaseIds = phases.Select(p => p.ID).ToList();
				var teeth = await db.Set<HospitalDentalPlanLine>().AsNoTracking()
					.Where(l => l.CompanyId == ctx.CompanyId && phaseIds.Contains(l.PhaseId) && l.Tooth != null)
					.Select(l => new { l.PhaseId, Tooth = l.Tooth!.Value }).ToListAsync(ct);
				var byPhase = teeth.GroupBy(x => x.PhaseId).ToDictionary(g => g.Key, g => (IReadOnlyList<int>)g.Select(x => x.Tooth).Distinct().ToList());
				var planMap = plans.ToDictionary(p => p.ID, p => (p.PlanNo, mask.Name(p.PatientId, p.Name ?? ""), mask.NameEn(p.PatientId, p.NameEn ?? "")));
				return new Loaded(Build(phases, planMap, byPhase), notation, false);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208)
			{
				return new Loaded(Array.Empty<Choice>(), notation, true);
			}
		}

		/// The plans-screen answer about options, or null when the sentence is not about them.
		internal static async Task<PageAnswer?> AnswerAsync(IServiceProvider sp, CrossBuy.Models.Platform.BusinessContext ctx, string question, bool ar, CancellationToken ct)
		{
			if (!AsksOptions(question)) return null;
			var loaded = await LoadAsync(sp, ctx, ct);
			if (loaded.Missing)
				return new PageAnswer { Answered = true, Spoken = AskText.Of("عمود الخيارات البديلة غير منشأ بعد في قاعدة البيانات (الشريحة SQL-99).", "The plan alternatives column is not created yet in the database (slice SQL-99).") };
			var plans = await DentalDiscounts.PlansAsync(sp, ctx, ct);
			string? planNo = DentalDiscounts.PlanNamed(question, plans)?.PlanNo;
			// The tooth is read in the facility's own notation, after the plan number is taken out of the sentence.
			var rest = planNo == null ? question : question.Replace(planNo, " ", StringComparison.OrdinalIgnoreCase);
			int? tooth = HospitalToothNotation.Parse(HospitalToothNotationPage.ToothSaid(rest), loaded.Notation);
			var (spoken, facts) = Say(loaded.Choices, planNo, tooth, null, loaded.Notation);
			return new PageAnswer
			{
				Answered = true,
				Spoken = spoken,
				Facts = facts.Select(f => ar ? f.Ar : f.En).ToList(),
				Notes = AskText.Of("الخيار البديل يُقترح من شاشة الخطة بزر «اقتراح بديل» (صلاحية الاستشارة)، والمريض يختار خيارًا واحدًا في الاستقبال أو من بوابة المريض.",
					"An alternative is offered on the plan with «Offer an alternative» (consult permission); the patient accepts one option at the desk or in the patient portal."),
			};
		}
	}
}
