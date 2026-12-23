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
	// THE DRUG FORMULARY SCREEN, read aloud — and what a medicine IS (Hospital GAP-2, commit 6e9515e4).
	//
	//   · «ما المادة الفعالة في بنادول؟» → the active ingredient a brand stands for, its strength and form, its
	//     place on the formulary (restricted, off the list, high-alert, controlled), its other brand names, and the
	//     other products on the list with the same ingredient.
	//   · «كم دواء ناقص وصفه؟»           → the formulary's own figures.
	//
	// WHICH RECORD A NAME MEANS is HospitalDrugIdentity.Resolve's — the same lookup the drug-safety checks use, so
	// the assistant and the dispense warnings can never disagree about what «بنادول» is. Read only; no act: the
	// drug record is the pharmacist's, edited on the screen.
	// =================================================================================================
	public static class DrugIdentityAnswers
	{
		/// Does the sentence ask what a medicine is made of, or for another product with the same ingredient? Exposed for the tests.
		public static bool AsksIngredient(string? question)
		{
			var w = ArabicText.Words(question);
			bool C(string x, string s) => x.Contains(s, StringComparison.Ordinal);
			return w.Any(x => C(x, "فعال") || C(x, "علمي") || C(x, "تركيب") || C(x, "مكونات") || C(x, "بديل") || C(x, "بدائل") || C(x, "جنيس")
				|| x.StartsWith("ingredient", StringComparison.Ordinal) || x is "generic" or "alternative" or "alternatives" or "substitute" or "equivalent" or "contains" or "molecule");
		}

		/// Does the sentence ask for ANOTHER product (an alternative), not only what the medicine is? Exposed for the tests.
		public static bool AsksAlternative(string? question)
		{
			var w = ArabicText.Words(question);
			return w.Any(x => x.Contains("بديل", StringComparison.Ordinal) || x.Contains("بدائل", StringComparison.Ordinal) || x.Contains("جنيس", StringComparison.Ordinal)
				|| x is "alternative" or "alternatives" or "substitute" or "equivalent");
		}

		/// The sentence with each word also written without a joined «ال» / «ل» / «ب» / «و», so «البنادول» and «لبنادول» find «بنادول».
		public static string Unjoined(string? question)
		{
			var words = ArabicText.Words(question);
			var extra = words.SelectMany(w => new[]
			{
				w.Length > 4 && w.StartsWith("ال", StringComparison.Ordinal) ? w[2..] : null,
				w.Length > 4 && (w.StartsWith("لل", StringComparison.Ordinal) || w.StartsWith("بال", StringComparison.Ordinal) || w.StartsWith("وال", StringComparison.Ordinal)) ? w[(w.StartsWith("لل", StringComparison.Ordinal) ? 2 : 3)..] : null,
				w.Length > 3 && (w[0] == 'ل' || w[0] == 'ب' || w[0] == 'و') ? w[1..] : null,
			}).Where(x => x != null);
			return string.Join(" ", words.Concat(extra!));
		}

		/// The record the sentence names: HospitalDrugIdentity.Resolve over the sentence, unjoined. Exposed for the tests.
		public static HospitalDrug? Named(string? question, IEnumerable<HospitalDrug> drugs)
		{
			var list = drugs as IReadOnlyCollection<HospitalDrug> ?? drugs.ToList();
			return HospitalDrugIdentity.Resolve(question, null, list) ?? HospitalDrugIdentity.Resolve(Unjoined(question), null, list) ?? Folded(question, list);
		}

		/// The last try, with BOTH sides folded: «للأموكسيسيلين» never met «أموكسيسيلين» because the lookup compares the
		/// stored hamza as written (live probe 2026-12-14). Whole folded words, the longest name wins, as in Resolve.
		private static HospitalDrug? Folded(string? question, IReadOnlyCollection<HospitalDrug> drugs)
		{
			var said = " " + Unjoined(question) + " ";
			return drugs.SelectMany(d => new[] { d.GenericNameEn, d.GenericName }.Concat(HospitalDrugIdentity.Brands(d.BrandNames))
					.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => (d, n: ArabicText.Fold(n))))
				.Where(x => x.n.Length >= 3 && said.Contains(" " + x.n + " ", StringComparison.Ordinal))
				.OrderByDescending(x => x.n.Length).Select(x => x.d).FirstOrDefault();
		}

		/// The dosage form, said in Arabic when the record holds the common English code.
		internal static string Form(string? form, bool ar)
		{
			if (string.IsNullOrWhiteSpace(form)) return "";
			if (!ar) return " " + form;
			var f = form.Trim().ToLowerInvariant();
			string? t = f switch
			{
				"tablet" or "tablets" => "أقراص", "capsule" or "capsules" => "كبسولات", "injection" => "حقن", "syrup" => "شراب",
				"suspension" => "معلّق", "cream" => "كريم", "ointment" => "مرهم", "drops" => "قطرة", "inhaler" => "بخاخ", "suppository" => "تحاميل",
				"infusion" => "محلول وريدي", "patch" => "لصقة", "gel" => "جل", _ => null,
			};
			return " " + (t ?? form);
		}

		private static string Ing(HospitalDrug d, bool ar) => ar
			? (string.IsNullOrWhiteSpace(d.GenericName) ? d.GenericNameEn ?? "" : d.GenericName + (string.IsNullOrWhiteSpace(d.GenericNameEn) || d.GenericNameEn == d.GenericName ? "" : $" (⁦{d.GenericNameEn}⁩)"))
			: DisplayName.Or(d.GenericNameEn, d.GenericName);

		private static string Strength(HospitalDrug d) => d.Strength is decimal s
			? "⁦" + s.ToString("0.###", CultureInfo.InvariantCulture) + (string.IsNullOrWhiteSpace(d.StrengthUnit) ? "" : " " + d.StrengthUnit) + "⁩" : "";

		internal static AskText Status(string s) => s switch
		{
			HospitalFormularyStatus.Restricted => AskText.Of("مقيّد: لخدمات محددة أو بموافقة", "restricted: for named services or with approval"),
			HospitalFormularyStatus.NonFormulary => AskText.Of("خارج القائمة: يُصرف بطلب مبرَّر فقط", "off the list: dispensed only on a justified request"),
			HospitalFormularyStatus.Unavailable => AskText.Of("غير متوفر", "unavailable"),
			_ => AskText.Of("ضمن القائمة", "on the formulary"),
		};

		internal static async Task<IReadOnlyList<HospitalDrugRow>> RowsAsync(IServiceProvider sp, BusinessContext ctx, CancellationToken ct)
		{
			try { return (await ActivatorUtilities.CreateInstance<HospitalDrugMasterService>(sp).ListAsync(ctx, null, null, 1, 5000, ct)).Rows; }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return Array.Empty<HospitalDrugRow>(); }
		}

		/// The answer to «what is in X», or null when the sentence does not ask it.
		internal static async Task<PageAnswer?> AnswerAsync(IServiceProvider sp, BusinessContext ctx, string question, bool ar, CancellationToken ct)
		{
			if (!AsksIngredient(question)) return null;
			var rows = await RowsAsync(sp, ctx, ct);
			var drugs = rows.Where(r => r.Drug != null).Select(r => r.Drug!).ToList();
			var d = Named(question, drugs);
			if (d == null)
				return new PageAnswer
				{
					Answered = true,
					Spoken = AskText.Of("لم أجد هذا الدواء في دليل الأدوية باسمه العلمي أو التجاري. الأسماء التجارية تُضاف في سجل الدواء من شاشة دليل الأدوية.",
						"I did not find that medicine in the formulary by its generic or brand name. Brand names are added on the drug's record on the formulary screen."),
				};
			var row = rows.FirstOrDefault(r => r.Drug?.ID == d.ID);
			string product = row == null ? "" : ar ? row.Name : DisplayName.Or(row.NameEn, row.Name);
			var brands = HospitalDrugIdentity.Brands(d.BrandNames);
			var same = rows.Where(r => r.Drug != null && r.Drug.ID != d.ID && HospitalDrugIdentity.SameIngredient(r.Drug, d)).ToList();
			var flags = new List<AskText>();
			if (d.HighAlert) flags.Add(AskText.Of("دواء عالي الخطورة: تحقق ثانٍ قبل الإعطاء", "high-alert: a second check before giving"));
			if (!string.IsNullOrWhiteSpace(d.ControlledSchedule)) flags.Add(AskText.Of($"دواء خاضع للرقابة ({d.ControlledSchedule})", $"controlled ({d.ControlledSchedule})"));
			if (!string.IsNullOrWhiteSpace(d.LasaWith)) flags.Add(AskText.Of($"يتشابه اسمًا أو شكلًا مع: {d.LasaWith}", $"looks or sounds alike: {d.LasaWith}"));
			if (!string.IsNullOrWhiteSpace(d.RestrictionNote)) flags.Add(AskText.Of(d.RestrictionNote!, DisplayName.Or(d.RestrictionNoteEn, d.RestrictionNote)));
			return new PageAnswer
			{
				Answered = true,
				Spoken = AskText.Of(
					$"المادة الفعالة: {Ing(d, true)} {Strength(d)}{Form(d.Form, true)}" + (product.Length > 0 ? $" — الصنف «{product}»" : "") + $". {Status(d.FormularyStatus).Ar}."
						+ (same.Count > 0 ? $" منتجات أخرى بالمادة نفسها: {same.Count}." : AsksAlternative(question) ? " لا بديل في الدليل: لا منتج آخر بالمادة الفعالة نفسها." : ""),
					$"Active ingredient: {Ing(d, false)} {Strength(d)}{Form(d.Form, false)}" + (product.Length > 0 ? $" — item “{product}”" : "") + $". {Status(d.FormularyStatus).En}."
						+ (same.Count > 0 ? $" Other products with the same ingredient: {same.Count}." : AsksAlternative(question) ? " No alternative in the formulary: no other product has the same active ingredient." : "")),
				Facts = new[]
					{
						brands.Count > 0 ? (ar ? "• الأسماء التجارية: " : "• Brand names: ") + string.Join(ar ? "، " : ", ", brands) : null,
						string.IsNullOrWhiteSpace(d.TherapeuticClass) ? null : (ar ? "• الفئة العلاجية: " : "• Therapeutic class: ") + d.TherapeuticClass + (string.IsNullOrWhiteSpace(d.Atc) ? "" : $" (ATC ⁦{d.Atc}⁩)"),
						string.IsNullOrWhiteSpace(d.Routes) ? null : (ar ? "• طرق الإعطاء: " : "• Routes: ") + d.Routes,
					}.Where(x => x != null).Select(x => x!)
					.Concat(flags.Select(f => "• " + (ar ? f.Ar : f.En)))
					.Concat(same.Take(8).Select(r => (ar ? "• بالمادة نفسها: " : "• Same ingredient: ") + (ar ? r.Name : DisplayName.Or(r.NameEn, r.Name)) + " " + Strength(r.Drug!) + " — " + (ar ? Status(r.Drug!.FormularyStatus).Ar : Status(r.Drug!.FormularyStatus).En)))
					.ToList(),
				Notes = AskText.Of("الاسم يُطابق بالاسم العلمي أو بأحد الأسماء التجارية في سجل الدواء — المطابقة نفسها التي تستعملها فحوص سلامة الدواء.",
					"The name is matched to the generic name or one of the brand names on the drug record — the same match the drug-safety checks use."),
			};
		}
	}

	public sealed class FormularyPage : IPageAi
	{
		public const string PageKey = "hospital.formulary";

		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public FormularyPage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		/// The screen's own gate (HospitalController.Formulary is `read`).
		public string Action => HospitalActions.Read;
		public AskText Title => AskText.Of("دليل الأدوية", "Drug formulary");

		private static readonly Screen Me = Screen.At("Hospital", "Formulary");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.DrugIdentity };

		private async Task<bool> MayReadAsync(BusinessContext ctx, CancellationToken ct) =>
			await _sp.GetRequiredService<IHospitalAccessService>().CanAsync(ctx, HospitalActions.Read, null, ct);

		private static string N(int v) => v.ToString(CultureInfo.InvariantCulture);

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null)
				return PageReport.Refuse(AskRefusal.NoCompany, AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request."));
			if (!await MayReadAsync(ctx, ct))
				return PageReport.Refuse(AskRefusal.NotPermitted, AskText.Of("دليل الأدوية يحتاج صلاحية القراءة في المستشفى.", "The formulary needs the hospital read permission."));
			HospitalFormularyStats s;
			try { s = await ActivatorUtilities.CreateInstance<HospitalDrugMasterService>(_sp).StatsAsync(ctx, ct); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { s = new HospitalFormularyStats(0, 0, 0, 0, 0, 0, 0, 0); }
			int undescribed = s.Medicines - s.Described;
			var findings = new List<PageFinding>();
			if (undescribed > 0) findings.Add(new PageFinding(AskText.Of($"أدوية بلا سجل دواء (بلا مادة فعالة): {N(undescribed)} — فحوص السلامة لا تعرفها.", $"{N(undescribed)} medicines have no drug record (no active ingredient) — the safety checks cannot see them.")));
			if (s.Incomplete > 0) findings.Add(new PageFinding(AskText.Of($"سجلات ناقصة: {N(s.Incomplete)}.", $"{N(s.Incomplete)} records are incomplete.")));
			if (findings.Count == 0) findings.Add(new PageFinding(AskText.Of("كل الأدوية موصوفة بسجل كامل.", "Every medicine has a complete record."), false));
			return new PageReport
			{
				Answered = true,
				Spoken = AskText.Of($"في الدليل {N(s.Medicines)} دواء، الموصوف منها {N(s.Described)}. عالية الخطورة {N(s.HighAlert)}، والخاضعة للرقابة {N(s.Controlled)}.",
					$"{N(s.Medicines)} medicines, {N(s.Described)} described. {N(s.HighAlert)} high-alert, {N(s.Controlled)} controlled."),
				Figures = new List<PageFigure>
				{
					new("medicines", AskText.Of("الأدوية", "Medicines"), N(s.Medicines)),
					new("described", AskText.Of("موصوفة", "Described"), N(s.Described)),
					new("incomplete", AskText.Of("ناقصة", "Incomplete"), N(s.Incomplete), s.Incomplete > 0),
					new("restricted", AskText.Of("مقيّدة", "Restricted"), N(s.Restricted)),
					new("highAlert", AskText.Of("عالية الخطورة", "High-alert"), N(s.HighAlert)),
				},
				Findings = findings,
				AtUtc = DateTime.UtcNow,
				Provenance = new AskProvenance
				{
					CompanyId = scope.CompanyId,
					Sources = new[] { "HospitalDrugs", "Items" },
					Authority = EntityRegistry.ScopeHospital + ":" + HospitalActions.Read,
				},
			};
		}

		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null || !await MayReadAsync(ctx, ct)) return null;
			bool ar = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			return await DrugIdentityAnswers.AnswerAsync(_sp, ctx, question, ar, ct);
		}
	}
}
