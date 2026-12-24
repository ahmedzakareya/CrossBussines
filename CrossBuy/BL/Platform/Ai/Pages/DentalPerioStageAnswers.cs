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
	// THE SUGGESTED PERIODONTITIS STAGE, read aloud on the dental chart (the hospital tab's e2a3a379).
	//
	//   · «ما مرحلة التهاب دواعم السن المقترحة لمحمود سعيد؟» → the stage (I–IV) and extent from the patient's latest
	//     perio exam, with the measurements that decided it, and that the dentist confirms it and sets the grade.
	//
	// EVERY FIGURE IS HospitalPerioStaging.Suggest's, on the same exam the chart's panel uses (the latest). This layer
	// decides none of it and writes nothing: the diagnosis is recorded in the periodontal diagnosis note (DENT-PDX).
	// =================================================================================================
	public static class DentalPerioStage
	{
		/// <summary>Does the sentence ask for the periodontitis stage? Exposed for the tests.</summary>
		public static bool AsksStage(string? q)
		{
			var w = ArabicText.Words(q);
			bool stage = w.Any(x => x.Contains("مرحل", StringComparison.Ordinal) || x.Contains("درج", StringComparison.Ordinal) || x is "stage" or "staging" or "stages");
			bool perio = w.Any(x => x.Contains("لثه", StringComparison.Ordinal) || x.Contains("دواعم", StringComparison.Ordinal) || x.Contains("perio", StringComparison.Ordinal));
			return stage && perio;
		}

		/// The extent in words.
		public static AskText Extent(string? e) => e switch
		{
			"L" => AskText.Of("موضعي (أقل من 30% من الأسنان)", "localized (under 30% of teeth)"),
			"G" => AskText.Of("معمَّم (30% من الأسنان فأكثر)", "generalized (30% of teeth or more)"),
			"MI" => AskText.Of("نمط الأرحاء الأولى والقواطع", "molar–incisor pattern"),
			_ => AskText.Of("—", "—"),
		};

		/// One reason Suggest gives («loss:5», «depth:6», «furcation:2», «mobility:2»), in words.
		public static AskText Reason(string r)
		{
			var parts = r.Split(':'); string v = parts.Length > 1 ? parts[1] : "";
			return parts[0] switch
			{
				"loss" => AskText.Of($"أسوأ فقد ارتباط بين الأسنان ⁦{v}⁩ ملم", $"worst interdental attachment loss {v} mm"),
				"depth" => AskText.Of($"جيب بعمق ⁦{v}⁩ ملم يرفع المرحلة الثانية إلى الثالثة", $"a {v} mm pocket raises stage II to III"),
				"furcation" => AskText.Of($"إصابة مفترق الجذور من الدرجة ⁦{v}⁩ ترفع المرحلة الثانية إلى الثالثة", $"a class {v} furcation raises stage II to III"),
				"mobility" => AskText.Of($"حركة سن بدرجة ⁦{v}⁩ ترفع المرحلة الثالثة إلى الرابعة", $"mobility {v} raises stage III to IV"),
				_ => AskText.Of(r, r),
			};
		}

		/// <summary>The suggestion in words. Pure: exposed for the tests.</summary>
		public static (AskText Spoken, List<AskText> Facts) Say(HospitalPerioStage s, string patientAr, string patientEn, DateTime examDate)
		{
			string d = "⁦" + examDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "⁩";
			var facts = new List<AskText>
			{
				AskText.Of($"• الأسنان المفحوصة: ⁦{s.TeethProbed}⁩، المصابة منها: ⁦{s.TeethInvolved}⁩", $"• Teeth probed: {s.TeethProbed}, involved: {s.TeethInvolved}"),
				AskText.Of($"• أعمق جيب ⁦{s.MaxDepth}⁩ ملم، أعلى مفترق ⁦{s.MaxFurcation}⁩، أعلى حركة ⁦{s.MaxMobility}⁩", $"• Deepest pocket {s.MaxDepth} mm, worst furcation {s.MaxFurcation}, worst mobility {s.MaxMobility}"),
			};
			facts.AddRange(s.Reasons.Select(r => { var x = Reason(r); return AskText.Of("• " + x.Ar, "• " + x.En); }));
			var tail = AskText.Of(" هذا اقتراح من القياسات وحدها: يؤكده الطبيب ويحدد الدرجة (A–C) في ملاحظة تشخيص اللثة، ومنها عدد الأسنان المفقودة بسبب اللثة الذي لا يعرفه المخطط.",
				" This is a suggestion from the measurements alone: the dentist confirms it and sets the grade (A–C) in the periodontal diagnosis note, including teeth lost to periodontitis, which the chart cannot tell.");
			if (s.Stage is not int st)
				return (AskText.Of($"فحص اللثة الأخير لـ{patientAr} ({d}) لا يُظهر فقد ارتباط بين الأسنان، فلا مرحلة التهاب دواعم مقترحة.{tail.Ar}",
					$"{patientEn}'s latest perio exam ({examDate:yyyy-MM-dd}) shows no interdental attachment loss, so no periodontitis stage is suggested.{tail.En}"), facts);
			string roman = HospitalPerioStaging.Roman(st);
			var ext = Extent(s.Extent);
			return (AskText.Of($"المرحلة المقترحة لـ{patientAr} من فحص {d}: المرحلة ⁦{roman}⁩، {ext.Ar}.{tail.Ar}",
				$"Suggested for {patientEn} from the {examDate:yyyy-MM-dd} exam: stage {roman}, {ext.En}.{tail.En}"), facts);
		}

		private static readonly HashSet<string> NotNameWords = new(StringComparer.Ordinal)
		{
			"مرحله", "المرحله", "درجه", "الدرجه", "التهاب", "دواعم", "السن", "الاسنان", "اللثه", "لثه", "المقترحه", "مقترحه", "المريض", "مريض", "لمريض",
			"stage", "staging", "perio", "periodontitis", "suggested", "patient", "what", "the", "for", "is", "of",
		};

		/// <summary>The patients a sentence names: by file number, else by the most name words said. Pure: exposed for the tests.</summary>
		public static List<T> Named<T>(string? q, IReadOnlyList<T> people, Func<T, string> name, Func<T, string> nameEn, Func<T, string> mrn)
		{
			var byMrn = people.Where(p => !string.IsNullOrEmpty(mrn(p)) && ArabicText.SaysCode(q, mrn(p))).ToList();
			if (byMrn.Count > 0) return byMrn;
			static string Bare(string w) => w.StartsWith("ل", StringComparison.Ordinal) && w.Length > 4 ? w[1..] : w;
			var said = ArabicText.Words(q).Select(w => ArabicLexicon.NameSafeStem(Bare(w))).Where(w => w.Length >= 3 && !NotNameWords.Contains(w)).ToHashSet(StringComparer.Ordinal);
			if (said.Count == 0) return new List<T>();
			var scored = people.Select(p => (p, n: ArabicText.Words(name(p) + " " + nameEn(p)).Select(ArabicLexicon.NameSafeStem).Distinct().Count(said.Contains))).Where(x => x.n > 0).ToList();
			if (scored.Count == 0) return new List<T>();
			int best = scored.Max(x => x.n);
			return scored.Where(x => x.n == best).Select(x => x.p).ToList();
		}

		/// The dental chart's answer about the stage, or null when the sentence is not about it.
		internal static async Task<PageAnswer?> AnswerAsync(IServiceProvider sp, CrossBuy.Models.Platform.BusinessContext ctx, string question, CancellationToken ct)
		{
			if (!AsksStage(question)) return null;
			// A perio finding is the clinical content of the file (H155): hospital clinical-read, not the chart's read alone.
			if (!await sp.GetRequiredService<IHospitalAccessService>().CanAsync(ctx, HospitalActions.ClinicalRead, null, ct))
				return AccSay.Say(AskText.Of("مرحلة التهاب اللثة من المحتوى السريري لملف المريض، وتحتاج صلاحية القراءة السريرية في المستشفى.",
					"The perio stage is clinical content of the patient's file and needs the hospital clinical-read permission."));
			int companyId = ctx.CompanyId;
			bool ar = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			var db = sp.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>();
			// The patients who have a perio exam: the latest exam of each.
			var latest = await (from e in db.Set<HospitalPerioExam>().AsNoTracking().Where(e => e.CompanyId == companyId)
								group e by e.PatientId into g
								select new { PatientId = g.Key, ExamId = g.OrderByDescending(x => x.ExamDate).ThenByDescending(x => x.ID).Select(x => x.ID).First() }).Take(2000).ToListAsync(ct);
			if (latest.Count == 0) return AccSay.Say(AskText.Of("لا فحص لثة مسجّل لأي مريض بعد.", "No perio exam is recorded for any patient yet."));
			var ids = latest.Select(l => l.PatientId).ToList();
			// step 4: a restricted file is found by its number only, and answered under the mask's words
			var mask = await HospitalNameMask.ForAsync(db, sp.GetRequiredService<IHospitalAccessService>(), ctx, ct);
			var people = (await db.HospitalPatients.AsNoTracking().Where(p => p.CompanyId == ctx.CompanyId && ids.Contains(p.ID)).Select(p => new { p.ID, p.Name, p.NameEn, p.Mrn }).ToListAsync(ct))
				.Select(p => new { p.ID, Name = (string?)mask.Name(p.ID, p.Name ?? ""), NameEn = p.NameEn == null ? null : (string?)mask.NameEn(p.ID, p.NameEn), p.Mrn }).ToList();
			var named = Named(question, people, p => p.Name ?? "", p => p.NameEn ?? "", p => p.Mrn ?? "");
			if (named.Count == 0)
				return AccSay.Say(AskText.Of("لمن؟ اذكر اسم المريض أو رقم ملفه، مثل «ما المرحلة المقترحة لالتهاب اللثة لـ MRN-100023؟».",
					"For whom? Name the patient or the file number, e.g. “suggested perio stage for MRN-100023”."));
			if (named.Count > 1)
				return new PageAnswer
				{
					Answered = true,
					Spoken = AskText.Of("أي مريض تقصد؟ الاسم يطابق أكثر من مريض له فحص لثة:", "Which patient? The name fits more than one patient with a perio exam:"),
					Facts = named.Take(12).Select(p => $"• {(ar ? p.Name : DisplayName.Or(p.NameEn, p.Name))} — {p.Mrn}").ToList(),
				};
			var who = named[0];
			int examId = latest.First(l => l.PatientId == who.ID).ExamId;
			var exam = await db.Set<HospitalPerioExam>().AsNoTracking().FirstAsync(e => e.ID == examId, ct);
			var teeth = await db.Set<HospitalPerioTooth>().AsNoTracking().Where(t => t.ExamId == examId && t.CompanyId == companyId).ToListAsync(ct);
			var (spoken, facts) = Say(HospitalPerioStaging.Suggest(teeth), who.Name ?? "", DisplayName.Or(who.NameEn, who.Name), exam.ExamDate);
			return new PageAnswer
			{
				Answered = true,
				Spoken = spoken,
				Facts = facts.Select(f => ar ? f.Ar : f.En).ToList(),
				Notes = AskText.Of("تظهر المرحلة المقترحة في تبويب «مخطط اللثة» فوق «مقارنة فحوص اللثة».", "The suggested stage shows on the «Periodontal chart» tab, above «Compare perio exams»."),
			};
		}
	}
}
