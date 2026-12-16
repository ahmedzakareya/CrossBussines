using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// THE CHAIR SCHEDULE, read aloud — the dental visit notes (the hospital tab's dental p1, 2af74ed7 / 21a3e7a3 / 9ff4e7de).
	//
	//   · «أي ملاحظة يفتحها علاج العصب؟»          → the procedure's note template (DENT-ENDO) and its fields, by section.
	//   · «لماذا لا يظهر زر ملاحظة الزيارة؟»       → the visit is not Arrived / In room, or the user cannot consult;
	//     and, when the facility has not laid in the templates yet, the manager's button that does.
	//   · «كم قالب ملاحظة للأسنان عندنا؟»          → which of the seven templates exist, which are missing.
	//
	// EVERY RULE IS HospitalDentalNotePack's: ForProcedure (a D4xxx code takes the perio note; Diagnostic none;
	// Cosmetic the restoration note) and the templates' own fields. The procedure is found on its dental card
	// (category, CDT) the way HospitalSpecialtyVisitService finds it. Read-only: opening a note is the visit's button.
	// =================================================================================================
	public sealed class DentalChairsPage : IPageAi
	{
		public const string PageKey = "hospital.dental.chairs";
		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public DentalChairsPage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		/// Hospital `read`, the chair schedule's own gate.
		public string Action => HospitalActions.Read;
		public AskText Title => AskText.Of("جدول كراسي الأسنان", "Dental chair schedule");
		private static readonly Screen Me = Screen.At("Hospital", "Dental");
		public AskText Where => Me.Where;
		public string Url => Me.Url;
		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.DentalNotes };

		public IReadOnlyList<PageTask> Tasks => new[]
		{
			new PageTask(
				Key: "hospital.dental.visit-note",
				Title: AskText.Of("فتح ملاحظة زيارة الأسنان", "Open a dental visit note"),
				Where: Me.Where,
				Url: Me.Url,
				Module: EntityRegistry.ScopeHospital,
				Action: HospitalActions.Consult,
				Keywords: new[]
				{
					"ملاحظه الزياره", "ملاحظه زياره الاسنان", "افتح ملاحظه الزياره", "اكتب ملاحظه الزياره", "قالب الملاحظه", "ملاحظه الحشوه",
					"visit note", "dental visit note", "open the visit note", "note template",
				},
				Steps: new[]
				{
					AskText.Of("افتح " + Me.Where.Ar + ". على صف الزيارة يظهر زر «ملاحظة الزيارة» حين يكون المريض «حاضر» أو «في الغرفة»، ولمن يملك صلاحية الكشف.",
						"Open " + Me.Where.En + ". The «Visit note» button shows on a visit row when the patient is Arrived or In room, to users who can consult."),
					AskText.Of("اضغطه فتُفتح الزيارة على شاشة الملاحظة التخصصية، وعليها قالب إجراء الزيارة وحده (مثل «ملاحظة الحشوة» لحشوة). بقية القوالب في قائمة إضافة نموذج.",
						"Press it: the visit opens on the specialty note, with only the visit procedure's template (e.g. «Restoration note» for a filling). The other templates are in the add-form picker."),
					AskText.Of("إن لم تكن القوالب منشأة بعد، يظهر للمدير زر «قوالب ملاحظات الأسنان» في الشاشة نفسها، ويختفي بعد إنشائها.",
						"If the templates are not laid in yet, a manager sees «Dental note templates» on the same screen; it goes once they exist."),
				}),
		};

		private static bool Has(string[] w, params string[] stems) => w.Any(x => stems.Any(s => x.Contains(s, StringComparison.Ordinal)));

		/// <summary>Does the sentence speak of a visit note or a note template? Exposed for the tests.</summary>
		public static bool AsksNote(string? q)
		{
			var w = ArabicText.Words(q);
			return Has(w, "ملاحظ", "قالب", "قوالب", "نموذج", "نماذج") || w.Any(x => x is "note" or "notes" or "template" or "templates" or "form");
		}

		/// <summary>Does it ask why the visit note button is missing? Exposed for the tests.</summary>
		public static bool AsksWhyNoButton(string? q)
		{
			var w = ArabicText.Words(q);
			bool why = w.Any(x => x is "لماذا" or "ليه" or "ليش" or "لم" or "why" or "missing" || x.Contains("يظهر", StringComparison.Ordinal) || x.Contains("ظاهر", StringComparison.Ordinal));
			bool button = Has(w, "زر", "زرار") || w.Any(x => x is "button" or "see" or "show" or "shown");
			return why && button;
		}

		/// <summary>The category a sentence names in plain words, or null. Language only: the template is ForProcedure's.</summary>
		public static string? CategorySaid(string? q)
		{
			var w = ArabicText.Words(q);
			if (Has(w, "قناه", "عصب", "endo") || (w.Contains("root") && w.Contains("canal"))) return HospitalDentalCategory.Endodontic;
			if (Has(w, "زرع", "implant")) return HospitalDentalCategory.Implant;
			if (Has(w, "خلع", "جراح", "extract", "surg")) return HospitalDentalCategory.Surgery;
			if (Has(w, "تاج", "تيجان", "جسر", "تركيب", "crown", "bridge", "dentur", "prosth")) return HospitalDentalCategory.Prosthetic;
			if (Has(w, "حشو", "ترميم", "تجميل", "restor", "filling", "composite", "veneer", "cosmetic")) return HospitalDentalCategory.Restorative;
			if (Has(w, "وقاي", "فلورايد", "سيلانت", "prevent", "fluorid", "sealant")) return HospitalDentalCategory.Preventive;
			if (Has(w, "كشف", "فحص", "diagnos", "exam")) return HospitalDentalCategory.Diagnostic;
			return null;
		}

		/// <summary>Scaling and root planing is a perio note whatever its category (ForProcedure reads D4xxx). Exposed for the tests.</summary>
		public static bool PerioSaid(string? q)
		{
			var w = ArabicText.Words(q);
			return Has(w, "تقليح", "لثه", "perio", "scaling") || (Has(w, "تسويه") && Has(w, "جذور"));
		}

		/// <summary>A template's fields, grouped by section, in words. Pure: exposed for the tests.</summary>
		public static List<AskText> Fields(HospitalPackTemplate t)
		{
			var names = HospitalDentalNotePack.Concepts.ToDictionary(c => c.Code, c => c);
			AskText Name(HospitalPackField f) => names.TryGetValue(f.Concept, out var c) ? AskText.Of(c.Ar, c.En) : AskText.Of(f.Concept == "72514-3" ? "شدة الألم" : f.Concept, f.Concept == "72514-3" ? "Pain score" : f.Concept);
			return t.Fields.GroupBy(f => (f.SectionAr, f.SectionEn)).Select(g =>
				AskText.Of($"• {g.Key.SectionAr}: " + string.Join("، ", g.Select(f => Name(f).Ar + (f.Required ? " (إلزامي)" : ""))),
					$"• {g.Key.SectionEn}: " + string.Join(", ", g.Select(f => Name(f).En + (f.Required ? " (required)" : ""))))).ToList();
		}

		/// <summary>The age a sentence gives («عمره 8», «8 سنوات», "aged 8", "8 years"), or null. Exposed for the tests.</summary>
		public static decimal? AgeSaid(string? q)
		{
			var t = HospitalDrugSafetyRules.NormalizeDigits(q ?? "");
			var m = System.Text.RegularExpressions.Regex.Match(t, @"(?:عمره|عمرها|عمر|aged|age)\s*(\d{1,2})(?!\d)|(?<!\d)(\d{1,2})\s*(?:سنه|سنة|سنوات|سنين|عام|اعوام|أعوام|years?|yrs?|-year)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
			if (!m.Success) return null;
			return decimal.Parse(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value, CultureInfo.InvariantCulture);
		}

		/// <summary>The CDT code a sentence writes («D4341»), upper-cased, or null. Exposed for the tests.</summary>
		public static string? CdtSaid(string? q)
		{
			var m = System.Text.RegularExpressions.Regex.Match(q ?? "", @"(?<![A-Za-z0-9])[Dd]\d{4}(?!\d)");
			return m.Success ? m.Value.ToUpperInvariant() : null;
		}

		/// <summary>Is the patient said to be a child, with no age? Exposed for the tests.</summary>
		public static bool ChildSaid(string? q)
			=> ArabicText.Words(q).Any(w => w.Contains("طفل", StringComparison.Ordinal) || w.Contains("اطفال", StringComparison.Ordinal) || w is "child" or "kid" or "children" or "paediatric" or "pediatric");

		private static string Names(IReadOnlyList<string> codes, bool ar) => string.Join(ar ? " ثم " : " then ", codes.Select(c =>
		{
			var t = HospitalDentalNotePack.Templates.First(x => x.Code == c);
			return ar ? $"«{t.Ar}» (⁦{t.Code}⁩)" : $"“{t.En}” ({t.Code})";
		}));

		/// <summary>The notes a visit for this procedure opens, in words: HospitalDentalNotePack.ForVisit's, age-aware.
		/// With no age said, the adult answer, and the child's beside it when it differs. Pure: exposed for the tests.</summary>
		public static (AskText Spoken, List<AskText> Facts) SayTemplate(string? category, string? cdt, string? procedureAr, string? procedureEn, decimal? age = null)
		{
			string pAr = procedureAr ?? "هذا الإجراء", pEn = procedureEn ?? "this procedure";
			var codes = HospitalDentalNotePack.ForVisit(category, cdt, age);
			int under = HospitalDentalNotePack.ChildUnderYears;
			string forAr = age is decimal a ? $" لمريض عمره ⁦{a.ToString("0.#", CultureInfo.InvariantCulture)}⁩" : "";
			string forEn = age is decimal a2 ? $" for a patient aged {a2.ToString("0.#", CultureInfo.InvariantCulture)}" : "";
			var facts = new List<AskText>();
			AskText spoken;
			if (codes.Count == 0)
				spoken = AskText.Of($"{pAr}{forAr} لا يفتح قالب ملاحظة خاصًا: الفحص هو الكشف نفسه، فتُكتب ملاحظة الكشف العادية.",
					$"{pEn}{forEn} opens no note template of its own: an examination is the consultation itself, written in the ordinary consultation note.");
			else
			{
				spoken = AskText.Of($"{pAr}{forAr} يفتح {Names(codes, true)}.", $"{pEn}{forEn} opens {Names(codes, false)}.");
				foreach (var c in codes)
				{
					var t = HospitalDentalNotePack.Templates.First(x => x.Code == c);
					if (codes.Count > 1) facts.Add(AskText.Of($"«{t.Ar}»:", $"“{t.En}”:"));
					facts.AddRange(Fields(t));
				}
			}
			if (age == null)
			{
				var child = HospitalDentalNotePack.ForVisit(category, cdt, under - 1);
				if (!child.SequenceEqual(codes))
					facts.Add(child.Count == 0
						? AskText.Of($"لطفل دون {under} سنة: لا قالب خاص.", $"For a child under {under}: no template of its own.")
						: AskText.Of($"لطفل دون {under} سنة: يفتح {Names(child, true)}.", $"For a child under {under}: it opens {Names(child, false)}."));
			}
			return (spoken, facts);
		}

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return PageReport.Refuse(AskRefusal.NoCompany, AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request."));
			var have = await TemplatesAsync(ctx, ct);
			int all = HospitalDentalNotePack.Templates.Count, missing = all - have.Count;
			return new PageReport
			{
				Answered = true,
				Spoken = missing == 0
					? AskText.Of($"قوالب ملاحظات الأسنان منشأة كلها ({all.ToString(CultureInfo.InvariantCulture)}): كل زيارة تفتح قالب إجرائها.", $"All {all} dental note templates are in place: each visit opens its procedure's template.")
					: AskText.Of($"قوالب ملاحظات الأسنان الناقصة: {missing.ToString(CultureInfo.InvariantCulture)} من {all.ToString(CultureInfo.InvariantCulture)}. ينشئها المدير بزر «قوالب ملاحظات الأسنان».",
						$"{missing} of {all} dental note templates are missing; a manager lays them in with «Dental note templates»."),
				Figures = new List<PageFigure>
				{
					new("noteTemplates", AskText.Of("قوالب الملاحظات", "Note templates"), have.Count.ToString(CultureInfo.InvariantCulture) + " / " + all.ToString(CultureInfo.InvariantCulture), missing > 0),
				},
				Findings = new List<PageFinding>(),
				AtUtc = DateTime.UtcNow,
				Provenance = new AskProvenance
				{
					CompanyId = scope.CompanyId,
					Sources = new[] { "HospitalClinicalTemplates", "HospitalDentalProcedures" },
					Authority = EntityRegistry.ScopeHospital + ":" + HospitalActions.Read,
				},
			};
		}

		/// The dental note templates the facility has, by code.
		private async Task<HashSet<string>> TemplatesAsync(BusinessContext ctx, CancellationToken ct)
		{
			var db = _sp.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>();
			var codes = HospitalDentalNotePack.Templates.Select(t => t.Code).ToList();
			try
			{
				return (await db.Set<HospitalClinicalTemplate>().AsNoTracking().Where(t => t.CompanyId == ctx.CompanyId && codes.Contains(t.Code)).Select(t => t.Code).ToListAsync(ct))
					.ToHashSet(StringComparer.Ordinal);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return new HashSet<string>(); }
		}

		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null || !AsksNote(question)) return null;
			bool ar = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			var have = await TemplatesAsync(ctx, ct);
			int missing = HospitalDentalNotePack.Templates.Count - have.Count;
			AskText? seed = missing > 0
				? AskText.Of($"قوالب الأسنان غير منشأة كلها بعد (ناقص {missing.ToString(CultureInfo.InvariantCulture)}): يظهر للمدير زر «قوالب ملاحظات الأسنان» في هذه الشاشة.",
					$"The dental templates are not all laid in yet ({missing} missing): a manager sees «Dental note templates» on this screen.")
				: null;

			if (AsksWhyNoButton(question))
				return new PageAnswer
				{
					Answered = true,
					Spoken = AskText.Of("زر «ملاحظة الزيارة» يظهر على صف الزيارة بشرطين: أن يكون المريض «حاضر» أو «في الغرفة» (لا «محجوز» ولا «انتهى»)، وأن تملك صلاحية الكشف في المستشفى.",
						"The «Visit note» button shows on a visit row on two conditions: the patient is Arrived or In room (not Booked or Done), and you hold the hospital consult permission."),
					Notes = seed,
				};

			// THE TEMPLATE A PROCEDURE OPENS: the procedure on its dental card first, then the words of a category.
			var db = _sp.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>();
			List<(int ServiceId, string Code, string Name, string NameEn, int? KitItemId)> procs;
			Dictionary<int, (string Category, string? Cdt)> cards;
			try
			{
				var rows = await (from p in db.Set<HospitalDentalProcedure>().AsNoTracking().Where(p => p.CompanyId == ctx.CompanyId)
								  join s in db.HospitalServices.AsNoTracking() on p.ServiceId equals s.ID
								  select new { p.ServiceId, s.Code, s.Name, s.NameEn, p.Category, p.CdtCode }).Take(1000).ToListAsync(ct);
				procs = rows.Select(r => (r.ServiceId, r.Code, r.Name ?? "", r.NameEn ?? "", (int?)null)).ToList();
				cards = rows.ToDictionary(r => r.ServiceId, r => (r.Category, r.CdtCode));
				// A CDT code typed («D3310») names its procedure outright; ProceduresNamed reads the service code only.
				var byCdt = rows.Where(r => !string.IsNullOrEmpty(r.CdtCode) && ArabicText.SaysCode(question, r.CdtCode)).ToList();
				if (byCdt.Count == 1) procs = new() { (byCdt[0].ServiceId, byCdt[0].CdtCode!, byCdt[0].Name ?? "", byCdt[0].NameEn ?? "", null) };
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { procs = new(); cards = new(); }

			var named = DentalPlansPage.ProceduresNamed(question, procs);
			// The patient's age, when the sentence gives it; a child named with no age is read as under ChildUnderYears.
			decimal? age = AgeSaid(question) ?? (ChildSaid(question) ? HospitalDentalNotePack.ChildUnderYears - 1 : null);
			(AskText Spoken, List<AskText> Facts) said;
			if (named.Count == 1 && cards.TryGetValue(named[0].ServiceId, out var card))
				said = SayTemplate(card.Category, card.Cdt, $"الإجراء ⁦{named[0].Code}⁩ «{named[0].Name}»", $"Procedure {named[0].Code} “{DisplayName.Or(named[0].NameEn, named[0].Name)}”", age);
			else if (CdtSaid(question) is string cdt)
			{
				// A CDT code no dental card carries: a D4xxx code still decides the note by itself (ForProcedure reads it);
				// any other code needs its procedure's category, which only a card gives.
				said = cdt.StartsWith("D4", StringComparison.Ordinal)
					? SayTemplate(null, cdt, $"الرمز ⁦{cdt}⁩", $"Code {cdt}", age)
					: (AskText.Of($"لا إجراء على بطاقة الأسنان يحمل الرمز ⁦{cdt}⁩، فلا تُعرف فئته ولا قالبه. أضف الرمز على بطاقة الإجراء في إعدادات عيادة الأسنان.",
						$"No procedure's dental card carries code {cdt}, so its category and note are unknown. Add the code on the procedure's dental card in the dental settings."), new List<AskText>());
			}
			else if (PerioSaid(question))
				said = SayTemplate(HospitalDentalCategory.Preventive, "D4341", "التقليح وتسوية الجذور", "Scaling and root planing", age);
			else if (CategorySaid(question) is string cat)
				said = SayTemplate(cat, null, null, null, age);
			else
			{
				var list = HospitalDentalNotePack.Templates.Select(t => AskText.Of($"• ⁦{t.Code}⁩ «{t.Ar}»" + (have.Contains(t.Code) ? "" : " — غير منشأ"), $"• {t.Code} “{t.En}”" + (have.Contains(t.Code) ? "" : " — not laid in"))).ToList();
				int under = HospitalDentalNotePack.ChildUnderYears;
				said = (AskText.Of($"لكل إجراء أسنان قالب ملاحظة بحسب فئته: الحشوة والتجميل «ملاحظة الحشوة»، وعلاج العصب، والجراحة، والتركيبات، والزرع، والوقاية؛ وأي رمز CDT يبدأ بـ D4 يفتح ملاحظة التقليح، وتسبقها لبالغ ملاحظة تشخيص اللثة. لطفل دون {under} سنة تُضاف ملاحظة طب أسنان الأطفال، وفي زيارة الوقاية أو الفحص تكون وحدها. فحص البالغ لا قالب له.",
					$"Each dental procedure opens a note template by its category: restorative and cosmetic the restoration note, then root canal, surgery, prosthodontic, implant and preventive; any CDT code starting D4 opens the scaling note, preceded for an adult by the periodontal diagnosis. A child under {under} also gets the paediatric note, alone on a preventive or diagnostic visit. An adult examination has none."), list);
			}
			return new PageAnswer
			{
				Answered = true,
				Spoken = said.Spoken,
				Facts = said.Facts.Select(f => ar ? f.Ar : f.En).ToList(),
				Notes = seed ?? AskText.Of("القالب يُفتح من زر «ملاحظة الزيارة» على صف الزيارة؛ بقية القوالب في قائمة إضافة نموذج.", "The template opens from the «Visit note» button on the visit row; the others are in the add-form picker."),
			};
		}
	}
}
