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
	// THE ORTHODONTIC CEPH TRACINGS, read aloud (the hospital tab's dental p1, 985f7df7 / 1980b9fd, SQL-101).
	//
	//   · «ما الصنف الهيكلي لـ OR-0004؟»          → the class from ANB and the vertical pattern from SN–MP, latest tracing.
	//   · «أي الزوايا خارج المعدل لمحمود؟»        → each measured angle outside its norm, high or low, with the norm.
	//   · «كيف تغيرت ANB منذ البداية؟»            → the first live tracing against the latest, as the screen compares them.
	//
	// EVERY ANGLE AND EVERY BAND IS HospitalCephRules.Analyse's — the same call the screen makes on every read. The
	// tracings are read as HospitalDentalCasesService.CephPageAsync reads them: the case's own, ordered by the day
	// taken, voided ones left out of the comparison, first against last only when there are two. Read-only:
	// placing landmarks is the screen's.
	// =================================================================================================
	public sealed class DentalCephPage : IPageAi
	{
		public const string PageKey = "hospital.dental.ceph";
		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public DentalCephPage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		/// Hospital `clinical-read`: HospitalController.DentalCeph's gate and CephPageAsync's (1142847f): an X-ray and its angles are
		/// clinical content, never the reception desk's.
		public string Action => HospitalActions.ClinicalRead;
		public AskText Title => AskText.Of("التتبع السيفالومتري لتقويم الأسنان", "Orthodontic cephalometric tracings");
		/// The tracing screen has a case in its address, so the menu leads to the orthodontic cases, whose picture icon opens it.
		private static readonly Screen Me = Screen.At("Hospital", "DentalOrtho");
		public AskText Where => Me.Where;
		public string Url => Me.Url;
		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.Ceph };

		public IReadOnlyList<PageTask> Tasks => new[]
		{
			new PageTask(
				Key: "hospital.dental.ceph-trace",
				Title: AskText.Of("تتبع صورة الرأس الجانبية لحالة تقويم", "Trace a lateral cephalogram for an orthodontic case"),
				Where: Me.Where,
				Url: Me.Url,
				Module: EntityRegistry.ScopeHospital,
				Action: HospitalActions.Consult,
				Keywords: new[]
				{
					"تتبع جديد", "تتبع سيفالومتري", "اضع النقاط المرجعيه", "نقاط التتبع", "تتبع صوره الراس",
					"new tracing", "trace a cephalogram", "place the landmarks", "ceph tracing",
				},
				Steps: new[]
				{
					AskText.Of("افتح " + Me.Where.Ar + "، واضغط أيقونة الصورة على صف الحالة فتُفتح شاشة «التتبع السيفالومتري».",
						"Open " + Me.Where.En + " and press the picture icon on the case's row: the «Cephalometric tracing» screen opens."),
					AskText.Of("تحت «تتبع جديد» اختر صورة الأشعة (JPEG أو PNG مرفقة بطلب أشعة المريض)، والمرحلة وتاريخ التصوير، ثم «إنشاء».",
						"Under «New tracing» choose the X-ray (a JPEG or PNG attached to the patient's imaging order), the stage and the day taken, then «Create»."),
					AskText.Of("اختر نقطة ثم اضغط مكانها على الصورة، والنقطة الناقصة التالية تُختار وحدها. احفظ بـ«حفظ النقاط المرجعية» فتُحسب الزوايا.",
						"Choose a landmark, then click its place on the X-ray; the next missing one is chosen for you. «Save the landmarks» works the angles out."),
				}),
		};

		// ---------------------------------------------------------------------------------- words

		/// <summary>The measurement's printed name.</summary>
		public static AskText Name(string code) => code switch
		{
			"SNMP" => AskText.Of("⁦SN-MP⁩", "SN-MP"),
			"U1SN" => AskText.Of("⁦U1-SN⁩", "U1-SN"),
			"II" => AskText.Of("الزاوية بين القواطع", "the interincisal angle"),
			_ => AskText.Of("⁦" + code + "⁩", code),
		};

		public static string Deg(decimal v) => v.ToString("0.0", CultureInfo.InvariantCulture) + "°";
		private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

		public static AskText Vertical(string? v) => v switch
		{
			"High" => AskText.Of("زاوية مرتفعة (نمط وجه طويل)", "high angle (long face pattern)"),
			"Low" => AskText.Of("زاوية منخفضة (نمط وجه قصير)", "low angle (short face pattern)"),
			"Normal" => AskText.Of("نمط عمودي طبيعي", "normal vertical pattern"),
			_ => AskText.Of("النمط العمودي غير محسوب بعد", "vertical pattern not worked out yet"),
		};

		public static AskText Stage(string stage) => stage switch
		{
			HospitalCephStage.Initial => AskText.Of("قبل العلاج", "initial"),
			HospitalCephStage.Progress => AskText.Of("أثناء العلاج", "progress"),
			HospitalCephStage.Final => AskText.Of("نهائي", "final"),
			_ => AskText.Of(stage, stage),
		};

		/// One measure, with its norm and where it falls.
		public static AskText Line(HospitalCephMeasure m)
		{
			var name = Name(m.Code);
			string norm = m.Norm.ToString("0", CultureInfo.InvariantCulture) + " ± " + m.Sd.ToString("0", CultureInfo.InvariantCulture);
			if (m.Value is not decimal v)
				return AskText.Of($"{name.Ar}: لم تُقس بعد (تنقصها نقاط)", $"{name.En}: not measured yet (landmarks missing)");
			var band = m.Band switch
			{
				"High" => AskText.Of("أعلى من المعدل", "above the norm"),
				"Low" => AskText.Of("أدنى من المعدل", "below the norm"),
				_ => AskText.Of("ضمن المعدل", "within the norm"),
			};
			return AskText.Of($"{name.Ar} ⁦{Deg(v)}⁩ — {band.Ar} (⁦{norm}⁩)", $"{name.En} {Deg(v)} — {band.En} ({norm})");
		}

		// ---------------------------------------------------------------------------------- the question

		private static bool Any(string? q, Func<string, bool> f) => ArabicText.Words(q).Any(f);

		/// <summary>Is the sentence about a ceph tracing at all? Exposed for the tests.</summary>
		public static bool AsksCeph(string? q) => Any(q, w =>
			w.Contains("سيفالو", StringComparison.Ordinal) || w.Contains("هيكلي", StringComparison.Ordinal)
			|| w is "anb" or "sna" or "snb" or "fma" or "impa" or "sn-mp" or "snmp" or "ceph" or "cephs" or "cephalometric" or "skeletal" or "tracing" or "tracings")
			|| AsksOutOfNorm(q);

		/// «أي الزوايا خارج المعدل» / "which angles are out of norm".
		public static bool AsksOutOfNorm(string? q)
		{
			var w = ArabicText.Words(q);
			bool angle = w.Any(x => x.Contains("زاوي", StringComparison.Ordinal) || x.Contains("زوايا", StringComparison.Ordinal) || x is "angle" or "angles");
			bool off = w.Any(x => x is "خارج" or "غير" or "out" or "outside" or "abnormal" or "off");
			return angle && off;
		}

		/// «كيف تغيرت ANB منذ البداية» / "how did ANB change since the start".
		public static bool AsksChange(string? q) => Any(q, w =>
			w.StartsWith("تغير", StringComparison.Ordinal) || w.StartsWith("اتغير", StringComparison.Ordinal) || w.StartsWith("مقارن", StringComparison.Ordinal)
			|| w is "منذ" or "البدايه" or "بدايه" or "الاول" or "change" or "changed" or "changes" or "since" or "compare" or "compared" or "start" or "baseline");

		/// The measurement the sentence names, or null. SN-MP comes apart into «sn» and «mp» in some spellings.
		public static string? CodeSaid(string? q)
		{
			var w = ArabicText.Words(q);
			foreach (var code in HospitalCephRules.MeasureCodes)
				if (w.Any(x => string.Equals(x, code, StringComparison.OrdinalIgnoreCase))) return code;
			if (w.Any(x => x is "sn-mp" or "mp") || (q ?? "").Contains("SN-MP", StringComparison.OrdinalIgnoreCase)) return "SNMP";
			if ((q ?? "").Contains("U1-SN", StringComparison.OrdinalIgnoreCase)) return "U1SN";
			if (w.Any(x => x.Contains("القواطع", StringComparison.Ordinal) || x == "interincisal")) return "II";
			return null;
		}

		// ---------------------------------------------------------------------------------- the answers (pure)

		/// One live tracing: when, which stage, what it says.
		public sealed record Tracing(DateTime TakenOn, string Stage, HospitalCephAnalysis Analysis);

		private static (AskText Head, AskText Of) Who(string caseNo, string pAr, string pEn, Tracing t)
			=> (AskText.Of($"للمريض {pAr} (الحالة ⁦{caseNo}⁩)", $"for {pEn} (case {caseNo})"),
				AskText.Of($"تتبع ⁦{t.TakenOn:yyyy-MM-dd}⁩، {Stage(t.Stage).Ar}", $"tracing of {t.TakenOn:yyyy-MM-dd}, {Stage(t.Stage).En}"));

		private static AskText Missing(HospitalCephAnalysis a) => a.Missing.Count == 0 ? AskText.Of("", "")
			: AskText.Of($" تنقص نقاط: ⁦{string.Join("، ", a.Missing)}⁩.", $" Landmarks missing: {string.Join(", ", a.Missing)}.");

		/// The skeletal class and the vertical pattern of the latest tracing.
		public static (AskText Spoken, List<AskText> Facts) SayClass(string caseNo, string pAr, string pEn, Tracing latest)
		{
			var (head, of) = Who(caseNo, pAr, pEn, latest);
			var a = latest.Analysis;
			var facts = a.Measures.Select(Line).ToList();
			var anb = a.Measures.First(m => m.Code == "ANB").Value;
			var snmp = a.Measures.First(m => m.Code == "SNMP").Value;
			if (a.SkeletalClass == null)
				return (AskText.Of($"الصنف الهيكلي {head.Ar} غير محسوب بعد في {of.Ar}: يحتاج ⁦ANB⁩ نقاط S وN وA وB.{Missing(a).Ar}",
					$"The skeletal class {head.En} is not worked out yet on the {of.En}: ANB needs S, N, A and B.{Missing(a).En}"), facts);
			string vAr = snmp is decimal s ? $"{Vertical(a.Vertical).Ar} (⁦SN-MP {Deg(s)}⁩)" : Vertical(null).Ar;
			string vEn = snmp is decimal s2 ? $"{Vertical(a.Vertical).En} (SN-MP {Deg(s2)})" : Vertical(null).En;
			return (AskText.Of($"الصنف الهيكلي {head.Ar} من {of.Ar}: الصنف ⁦{a.SkeletalClass}⁩ (⁦ANB {Deg(anb!.Value)}⁩)، و{vAr}.{Missing(a).Ar}",
				$"Skeletal class {head.En} from the {of.En}: class {a.SkeletalClass} (ANB {Deg(anb!.Value)}), {vEn}.{Missing(a).En}"), facts);
		}

		/// The measured angles outside their norm.
		public static (AskText Spoken, List<AskText> Facts) SayOutOfNorm(string caseNo, string pAr, string pEn, Tracing latest)
		{
			var (head, of) = Who(caseNo, pAr, pEn, latest);
			var a = latest.Analysis;
			var measured = a.Measures.Where(m => m.Value != null).ToList();
			var off = measured.Where(m => m.Band is "High" or "Low").ToList();
			int unmeasured = a.Measures.Count - measured.Count;
			var tail = unmeasured == 0 ? AskText.Of("", "")
				: AskText.Of($" لم تُقس {N(unmeasured)} من {N(a.Measures.Count)} لنقص النقاط.", $" {unmeasured} of {a.Measures.Count} are not measured: landmarks missing.");
			if (measured.Count == 0)
				return (AskText.Of($"لا زاوية مقيسة بعد {head.Ar} في {of.Ar}: لم توضع النقاط المرجعية.", $"No angle is measured yet {head.En} on the {of.En}: no landmarks placed."), new List<AskText>());
			if (off.Count == 0)
				return (AskText.Of($"كل الزوايا المقيسة {head.Ar} ضمن المعدل في {of.Ar} (عددها ⁦{N(measured.Count)}⁩).{tail.Ar}",
					$"Every measured angle {head.En} is within the norm on the {of.En} ({measured.Count}).{tail.En}"), measured.Select(Line).ToList());
			return (AskText.Of($"الزوايا الخارجة عن المعدل {head.Ar} في {of.Ar}: ⁦{N(off.Count)}⁩ من أصل ⁦{N(measured.Count)}⁩ زوايا مقيسة.{tail.Ar}",
				$"Outside the norm {head.En} on the {of.En}: {off.Count} of {measured.Count} measured angles.{tail.En}"), off.Select(Line).ToList());
		}

		/// The first live tracing against the latest, on one measurement (ANB unless another is named).
		public static (AskText Spoken, List<AskText> Facts) SayChange(string caseNo, string pAr, string pEn, IReadOnlyList<Tracing> live, string? code)
		{
			code ??= "ANB";
			var name = Name(code);
			var head = AskText.Of($"للمريض {pAr} (الحالة ⁦{caseNo}⁩)", $"for {pEn} (case {caseNo})");
			if (live.Count < 2)
			{
				var only = live.Count == 1 ? AskText.Of($" التتبع الوحيد بتاريخ ⁦{live[0].TakenOn:yyyy-MM-dd}⁩.", $" The only tracing is of {live[0].TakenOn:yyyy-MM-dd}.") : AskText.Of("", "");
				return (AskText.Of($"لا مقارنة بعد {head.Ar}: المقارنة تحتاج تتبعين على الأقل.{only.Ar}",
					$"No comparison yet {head.En}: it needs at least two tracings.{only.En}"), new List<AskText>());
			}
			Tracing first = live[0], last = live[^1];
			var facts = new List<AskText>();
			foreach (var c in HospitalCephRules.MeasureCodes)
			{
				decimal? x = first.Analysis.Measures.First(m => m.Code == c).Value, y = last.Analysis.Measures.First(m => m.Code == c).Value;
				var n = Name(c);
				facts.Add(x is decimal a && y is decimal b
					? AskText.Of($"{n.Ar}: ⁦{Deg(a)}⁩ ← ⁦{Deg(b)}⁩ (⁦{Signed(b - a)}⁩)", $"{n.En}: {Deg(a)} → {Deg(b)} ({Signed(b - a)})")
					: AskText.Of($"{n.Ar}: لا تُقارن، لم تُقس في أحد التتبعين", $"{n.En}: not comparable, unmeasured on one tracing"));
			}
			if (first.Analysis.SkeletalClass != null && last.Analysis.SkeletalClass != null)
				facts.Add(first.Analysis.SkeletalClass == last.Analysis.SkeletalClass
					? AskText.Of($"الصنف الهيكلي بقي ⁦{last.Analysis.SkeletalClass}⁩", $"The skeletal class stayed {last.Analysis.SkeletalClass}")
					: AskText.Of($"الصنف الهيكلي من ⁦{first.Analysis.SkeletalClass}⁩ إلى ⁦{last.Analysis.SkeletalClass}⁩", $"The skeletal class went from {first.Analysis.SkeletalClass} to {last.Analysis.SkeletalClass}"));
			decimal? v0 = first.Analysis.Measures.First(m => m.Code == code).Value, v1 = last.Analysis.Measures.First(m => m.Code == code).Value;
			string d0 = first.TakenOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), d1 = last.TakenOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
			if (v0 is not decimal p || v1 is not decimal q)
				return (AskText.Of($"{name.Ar} {head.Ar} لا تُقارن بين تتبع ⁦{d0}⁩ وتتبع ⁦{d1}⁩: لم تُقس في أحدهما.",
					$"{name.En} {head.En} cannot be compared between {d0} and {d1}: it is unmeasured on one of them."), facts);
			var how = (q - p) == 0 ? AskText.Of("لم تتغير", "unchanged") : AskText.Of($"تغيّرت ⁦{Signed(q - p)}⁩", $"a change of {Signed(q - p)}");
			return (AskText.Of($"{name.Ar} {head.Ar}: من ⁦{Deg(p)}⁩ في أول تتبع (⁦{d0}⁩) إلى ⁦{Deg(q)}⁩ في آخر تتبع (⁦{d1}⁩) — {how.Ar}. بين البداية والآخر ⁦{N(live.Count)}⁩ تتبعات.",
				$"{name.En} {head.En}: from {Deg(p)} on the first tracing ({d0}) to {Deg(q)} on the latest ({d1}) — {how.En}. {live.Count} tracings in all."), facts);
		}

		public static string Signed(decimal d) => (d > 0 ? "+" : d < 0 ? "−" : "") + Math.Abs(d).ToString("0.0", CultureInfo.InvariantCulture) + "°";

		// ---------------------------------------------------------------------------------- the data

		/// A case the sentence can name, with its live tracings in the screen's order.
		public sealed record CaseRow(int Id, string CaseNo, string Status, string Patient, string PatientEn, string Mrn, IReadOnlyList<Tracing> Live);

		/// The words of this screen, taken out before the patient's name is looked for.
		private static readonly HashSet<string> Mine = new(StringComparer.Ordinal)
		{
			"الصنف", "صنف", "الهيكلي", "هيكلي", "التصنيف", "الزوايا", "زوايا", "الزاويه", "زاويه", "خارج", "المعدل", "معدل", "تغيرت", "تغير", "منذ",
			"البدايه", "التتبع", "تتبع", "السيفالومتري", "anb", "sna", "snb", "fma", "impa", "skeletal", "class", "angles", "angle", "norm", "out", "change",
			"changed", "since", "start", "tracing", "ceph", "which", "how", "did",
		};

		/// <summary>The case the sentence names: its number, else the patient's file number or name. Pure: exposed for the tests.</summary>
		public static List<CaseRow> Named(string? q, IReadOnlyList<CaseRow> cases)
			=> NamedCase(q, cases, Mine, c => c.CaseNo, c => c.Patient, c => c.PatientEn, c => c.Mrn, c => c.Id,
				c => c.Live.Count > 0 ? c.Live[^1].TakenOn : DateTime.MinValue);

		/// <summary>An orthodontic case the sentence names: its number, else the patient's file number or name, the screen's own
		/// words taken out first. One patient with several cases: the one with the latest record speaks for the patient. Shared
		/// by the ortho screens' assistants (the ceph tracings, the progress photos).</summary>
		public static List<T> NamedCase<T>(string? q, IReadOnlyList<T> cases, ISet<string> screenWords, Func<T, string> caseNo, Func<T, string> patient,
			Func<T, string> patientEn, Func<T, string> mrn, Func<T, int> id, Func<T, DateTime> latest)
		{
			var byNo = cases.Where(c => ArabicText.SaysCode(q, caseNo(c))).OrderByDescending(c => caseNo(c).Length).Take(1).ToList();
			if (byNo.Count > 0) return byNo;
			string rest = string.Join(" ", (q ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !ArabicText.Words(w).Any(screenWords.Contains)));
			var people = DentalPerioStage.Named(rest, cases, patient, patientEn, mrn);
			return people.GroupBy(c => mrn(c) + "|" + patient(c))
				.Select(g => g.OrderByDescending(latest).ThenByDescending(id).First()).ToList();
		}

		private async Task<List<CaseRow>?> LoadAsync(BusinessContext ctx, CancellationToken ct)
		{
			var db = _sp.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>();
			int co = ctx.CompanyId;
			try
			{
				var cases = await db.Set<HospitalOrthoCase>().AsNoTracking().Where(c => c.CompanyId == co)
					.OrderByDescending(c => c.ID).Take(2000).Select(c => new { c.ID, c.CaseNo, c.Status, c.PatientId }).ToListAsync(ct);
				var ids = cases.Select(c => c.ID).ToList();
				var cephs = await db.Set<HospitalOrthoCeph>().AsNoTracking().Where(x => x.CompanyId == co && x.VoidedAt == null && ids.Contains(x.CaseId))
					.OrderBy(x => x.TakenOn).ThenBy(x => x.ID).Select(x => new { x.CaseId, x.TakenOn, x.Stage, x.Points }).ToListAsync(ct);
				var pids = cases.Select(c => c.PatientId).Distinct().ToList();
				// step 4: every case the assistant reads - a restricted file by its number only
				var mask = await HospitalNameMask.ForAsync(db, _sp.GetRequiredService<IHospitalAccessService>(), ctx, ct);
				var people = (await db.HospitalPatients.AsNoTracking().Where(p => p.CompanyId == co && pids.Contains(p.ID))
					.Select(p => new { p.ID, p.Name, p.NameEn, p.Mrn }).ToListAsync(ct))
					.ToDictionary(p => p.ID, p => new { p.ID, Name = (string?)mask.Name(p.ID, p.Name ?? ""), NameEn = p.NameEn == null ? null : (string?)mask.NameEn(p.ID, p.NameEn), p.Mrn });
				var byCase = cephs.ToLookup(x => x.CaseId);
				return cases.Where(c => people.ContainsKey(c.PatientId)).Select(c =>
				{
					var p = people[c.PatientId];
					var live = byCase[c.ID].Select(x => new Tracing(x.TakenOn, x.Stage, HospitalCephRules.Analyse(HospitalCephRules.Read(x.Points) ?? new()))).ToList();
					return new CaseRow(c.ID, c.CaseNo, c.Status, p.Name ?? "", DisplayName.Or(p.NameEn, p.Name), p.Mrn ?? "", live);
				}).ToList();
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return null; }   // SQL-101 not applied
		}

		private static readonly AskText NotYet = AskText.Of("جدول التتبع السيفالومتري غير منشأ في قاعدة البيانات بعد.", "The ceph tracing table is not in the database yet.");

		/// <summary>The screen in one sentence: a class count only when it is not zero. Pure: exposed for the tests.</summary>
		public static AskText Summary(int traced, int classII, int classIII, int untraced)
		{
			if (traced == 0)
				return AskText.Of($"لا حالة تقويم متتبَّعة بعد. حالات نشطة بلا تتبع: ⁦{N(untraced)}⁩.", $"No orthodontic case is traced yet. Active cases with no tracing: {untraced}.");
			var parts = new List<AskText>();
			if (classII > 0) parts.Add(AskText.Of($"الصنف الهيكلي ⁦II⁩: ⁦{N(classII)}⁩", $"skeletal class II: {classII}"));
			if (classIII > 0) parts.Add(AskText.Of($"الصنف الهيكلي ⁦III⁩: ⁦{N(classIII)}⁩", $"skeletal class III: {classIII}"));
			var classes = parts.Count == 0
				? AskText.Of("لا صنف ⁦II⁩ ولا ⁦III⁩ في آخر تتبع", "no class II or III on the latest tracing")
				: AskText.Of(string.Join("، ", parts.Select(x => x.Ar)) + " في آخر تتبع", string.Join(", ", parts.Select(x => x.En)) + " on the latest tracing");
			var rest = untraced == 0 ? AskText.Of("", "") : AskText.Of($" حالات نشطة بلا تتبع: ⁦{N(untraced)}⁩.", $" Active cases with no tracing: {untraced}.");
			return AskText.Of($"حالات التقويم المتتبَّعة: ⁦{N(traced)}⁩ ({classes.Ar}).{rest.Ar}", $"Traced orthodontic cases: {traced} ({classes.En}).{rest.En}");
		}

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return PageReport.Refuse(AskRefusal.NoCompany, AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request."));
			var rows = await LoadAsync(ctx, ct);
			if (rows == null) return new PageReport { Answered = true, Spoken = NotYet, AtUtc = DateTime.UtcNow };
			var traced = rows.Where(r => r.Live.Count > 0).ToList();
			var open = rows.Where(r => r.Status == HospitalOrthoStatus.Active).ToList();
			int untraced = open.Count(r => r.Live.Count == 0);
			int classII = traced.Count(r => r.Live[^1].Analysis.SkeletalClass == "II"), classIII = traced.Count(r => r.Live[^1].Analysis.SkeletalClass == "III");
			return new PageReport
			{
				Answered = true,
				Spoken = Summary(traced.Count, classII, classIII, untraced),
				Figures = new List<PageFigure>
				{
					new("cephTraced", AskText.Of("حالات متتبَّعة", "Traced cases"), N(traced.Count)),
					new("cephUntraced", AskText.Of("حالات نشطة بلا تتبع", "Active cases with no tracing"), N(untraced), untraced > 0),
				},
				Findings = new List<PageFinding>(),
				AtUtc = DateTime.UtcNow,
				Provenance = new AskProvenance
				{
					CompanyId = scope.CompanyId,
					Sources = new[] { "HospitalOrthoCases", "HospitalOrthoCephs" },
					Authority = EntityRegistry.ScopeHospital + ":" + HospitalActions.ClinicalRead,
				},
			};
		}

		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null || !AsksCeph(question)) return null;
			bool ar = AccSay.IsAr;
			var rows = await LoadAsync(ctx, ct);
			if (rows == null) return AccSay.Say(NotYet);
			var named = Named(question, rows);
			if (named.Count == 0)
				return AccSay.Say(AskText.Of("لأي حالة؟ اذكر رقم حالة التقويم أو اسم المريض أو رقم ملفه، مثل «ما الصنف الهيكلي لـ OR-0004؟».",
					"Which case? Name the orthodontic case, the patient or the file number, e.g. “what is the skeletal class of OR-0004?”."));
			if (named.Count > 1)
				return new PageAnswer
				{
					Answered = true,
					Spoken = AskText.Of("أي مريض تقصد؟ الاسم يطابق أكثر من مريض له حالة تقويم:", "Which patient? The name fits more than one patient with an orthodontic case:"),
					Facts = named.Take(12).Select(c => $"• {(ar ? c.Patient : c.PatientEn)} — {c.Mrn} — {c.CaseNo}").ToList(),
				};
			var one = named[0];
			if (one.Live.Count == 0)
				return AccSay.Say(AskText.Of($"لا تتبع سيفالومتري بعد للمريض {one.Patient} (الحالة ⁦{one.CaseNo}⁩). يُنشأ من أيقونة الصورة على صف الحالة في {Me.Where.Ar}.",
					$"No ceph tracing yet for {one.PatientEn} (case {one.CaseNo}). Start one from the picture icon on the case's row in {Me.Where.En}."));
			var (spoken, facts) = AsksChange(question) ? SayChange(one.CaseNo, one.Patient, one.PatientEn, one.Live, CodeSaid(question))
				: AsksOutOfNorm(question) ? SayOutOfNorm(one.CaseNo, one.Patient, one.PatientEn, one.Live[^1])
				: SayClass(one.CaseNo, one.Patient, one.PatientEn, one.Live[^1]);
			return new PageAnswer
			{
				Answered = true,
				Spoken = spoken,
				Facts = facts.Select(f => ar ? f.Ar : f.En).ToList(),
				Notes = AskText.Of("المعدلات هي القيم المرجعية الشائعة (⁦Steiner, Tweed, Downs⁩)، ويؤكدها الطبيب. الزوايا كاملة في شاشة «التتبع السيفالومتري».",
					"The norms are the usual textbook values (Steiner, Tweed, Downs); the clinician confirms them. Every angle is on the «Cephalometric tracing» screen."),
			};
		}
	}
}
