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
	// THE ORTHODONTIC PROGRESS PHOTOS, read aloud (the hospital tab's dental p1, 6cd3d48b / 1142847f, SQL-102).
	//
	//   · «كم صورة لحالة OR-0004؟»                   → the live photos, in how many sessions, and the voided ones.
	//   · «ما الصور الناقصة في آخر جلسة؟»             → the views of the set the latest session lacks, and the retakes.
	//   · «قارن أول جلسة بآخر جلسة»                   → the views both sessions share, and those only one has.
	//
	// EVERY GROUPING IS HospitalOrthoPhotoRules': Sessions (day + stage, a retake replaces the earlier photo), Compare (the
	// first against the latest) and SharedViews — the same calls the screen makes. Voided photos are counted apart and kept
	// out of the sessions, as on the screen. Read-only: adding or voiding a photo is the screen's, under consult.
	// =================================================================================================
	public sealed class DentalOrthoPhotosPage : IPageAi
	{
		public const string PageKey = "hospital.dental.ortho-photos";
		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public DentalOrthoPhotosPage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		/// Hospital `clinical-read`: the photos screen's gate (1142847f) — a patient's face and teeth are clinical content.
		public string Action => HospitalActions.ClinicalRead;
		public AskText Title => AskText.Of("صور متابعة التقويم", "Orthodontic progress photos");
		/// The photos screen has a case in its address, so the menu leads to the orthodontic cases, whose photos icon opens it.
		private static readonly Screen Me = Screen.At("Hospital", "DentalOrtho");
		public AskText Where => Me.Where;
		public string Url => Me.Url;
		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.OrthoPhotos };

		public IReadOnlyList<PageTask> Tasks => new[]
		{
			new PageTask(
				Key: "hospital.dental.ortho-photo-add",
				Title: AskText.Of("إضافة صورة متابعة لحالة تقويم", "Add a progress photo to an orthodontic case"),
				Where: Me.Where,
				Url: Me.Url,
				Module: EntityRegistry.ScopeHospital,
				Action: HospitalActions.Consult,
				Keywords: new[]
				{
					"اضافه صوره متابعه", "اضيف صوره للحاله", "ارفاق صوره التقويم", "صور المتابعه", "الغاء صوره متابعه",
					"add a progress photo", "attach an ortho photo", "progress photos", "void a photo",
				},
				Steps: new[]
				{
					AskText.Of("افتح " + Me.Where.Ar + "، واضغط أيقونة صور المتابعة على صف الحالة فتُفتح شاشة «صور متابعة التقويم».",
						"Open " + Me.Where.En + " and press the progress photos icon on the case's row: the «Orthodontic progress photos» screen opens."),
					AskText.Of("تحت «إضافة صورة» اختر أيّ صورة من المجموعة هي (ثماني صور: ثلاث للوجه، وثلاث للأسنان وهي مطبقة، وصورتان للقوسين)، والمرحلة ويوم الالتقاط، ثم الملف، ثم «إرفاق».",
						"Under «Add a photo» choose which photo of the set it is (eight: three of the face, three of the teeth closed, two of the arches), the stage and the day taken, then the file, then «Attach»."),
					AskText.Of("تُقبل صور ⁦JPEG⁩ أو ⁦PNG⁩ أو ⁦WebP⁩ حتى ⁦15⁩ ميغابايت، ولا يُقبل يوم في المستقبل ولا ملف أشعة ⁦DICOM⁩ (الأشعة للأشعة). الرسالة تظهر تحت الحقل.",
						"JPEG, PNG or WebP up to 15 MB; a future day is refused, and so is a DICOM file (X-rays belong to radiology). The message shows under the field."),
					AskText.Of("الصورة لا تُحذف: «إلغاء» يطلب سببًا، وتنتقل إلى «الصور الملغاة» وتخرج من الجلسات والمقارنة. الإضافة والإلغاء تحتاجان صلاحية الكشف في المستشفى.",
						"A photo is never deleted: «Void» asks for a reason, and it moves to «Voided photos», out of the sessions and the comparison. Adding and voiding need the hospital consult permission."),
				}),
		};

		// ---------------------------------------------------------------------------------- words

		internal static readonly PageSay.ArNoun Photos = new("لا صور", "صورة واحدة", "صورتان", "صور", "صورة");
		/// Counted after «في»: the dual is genitive, «في جلستين».
		internal static readonly PageSay.ArNoun Sessions = new("لا جلسات", "جلسة واحدة", "جلستين", "جلسات", "جلسة");
		private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
		private static string D(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

		/// <summary>The photo of the set, named as the screen names it (HospitalResources pv:*).</summary>
		public static AskText View(string v) => v switch
		{
			HospitalOrthoPhotoView.ExtraFrontal => AskText.Of("الوجه من الأمام", "face, front"),
			HospitalOrthoPhotoView.ExtraSmile => AskText.Of("الوجه مبتسمًا", "face, smiling"),
			HospitalOrthoPhotoView.ExtraProfile => AskText.Of("الوجه من الجانب", "face, profile"),
			HospitalOrthoPhotoView.IntraFrontal => AskText.Of("الأسنان من الأمام", "teeth, front"),
			HospitalOrthoPhotoView.IntraRight => AskText.Of("الأسنان من اليمين", "teeth, right side"),
			HospitalOrthoPhotoView.IntraLeft => AskText.Of("الأسنان من اليسار", "teeth, left side"),
			HospitalOrthoPhotoView.OcclusalUpper => AskText.Of("القوس العلوي", "upper arch"),
			HospitalOrthoPhotoView.OcclusalLower => AskText.Of("القوس السفلي", "lower arch"),
			_ => AskText.Of(v, v),
		};

		private static AskText Views(IEnumerable<string> views)
		{
			var l = views.Select(View).ToList();
			return AskText.Of(string.Join("، ", l.Select(x => x.Ar)), string.Join(", ", l.Select(x => x.En)));
		}

		/// A session as the screen labels it: its day and its stage.
		public static AskText Session(HospitalOrthoPhotoSession s)
		{
			var st = DentalCephPage.Stage(s.Stage);
			return AskText.Of($"جلسة ⁦{D(s.TakenOn)}⁩ ({st.Ar})", $"the {D(s.TakenOn)} session ({st.En})");
		}

		// ---------------------------------------------------------------------------------- the question

		private static bool Any(string? q, Func<string, bool> f) => ArabicText.Words(q).Any(f);

		/// <summary>Is the sentence about the progress photos? Exposed for the tests.</summary>
		public static bool AsksPhotos(string? q) => Any(q, w =>
			w.Contains("صور", StringComparison.Ordinal) || w.Contains("جلس", StringComparison.Ordinal)
			|| w is "photo" or "photos" or "picture" or "pictures" or "session" or "sessions" or "views");

		/// «ما الصور الناقصة» / "which views are missing".
		public static bool AsksMissing(string? q) => Any(q, w =>
			w.Contains("ناقص", StringComparison.Ordinal) || w.StartsWith("ينقص", StringComparison.Ordinal) || w.StartsWith("تنقص", StringComparison.Ordinal)
			|| w is "تلتقط" or "يلتقط" or "missing" or "lacks" or "lacking" or "absent");

		/// «قارن أول جلسة بآخر جلسة» / "compare the first and latest session".
		public static bool AsksCompare(string? q) => Any(q, w =>
			w.StartsWith("قارن", StringComparison.Ordinal) || w.StartsWith("مقارن", StringComparison.Ordinal) || w.StartsWith("اقارن", StringComparison.Ordinal)
			|| w is "قبل" or "بعد" or "compare" or "comparison" or "before" or "after");

		// ---------------------------------------------------------------------------------- the answers (pure)

		private static AskText Who(string caseNo, string pAr, string pEn) => AskText.Of($"للمريض {pAr} (الحالة ⁦{caseNo}⁩)", $"for {pEn} (case {caseNo})");

		/// How many photos, in how many sessions, and how many voided; then each session.
		public static (AskText Spoken, List<AskText> Facts) SayCount(string caseNo, string pAr, string pEn, IReadOnlyList<HospitalOrthoPhotoRow> live, int voided)
		{
			var who = Who(caseNo, pAr, pEn);
			var sessions = HospitalOrthoPhotoRules.Sessions(live);
			var vAr = voided == 0 ? "" : $"، و{PageSay.Ar(voided, Photos)} {(voided == 2 ? "ملغاتان" : "ملغاة")} خارج الجلسات";
			var vEn = voided == 0 ? "" : $", and {voided} voided, kept out of the sessions";
			if (live.Count == 0)
				return (AskText.Of($"لا صور متابعة {who.Ar} بعد{vAr}.", $"No progress photos {who.En} yet{vEn}."), new List<AskText>());
			var facts = sessions.Select(s => Line(s)).ToList();
			return (AskText.Of($"صور المتابعة {who.Ar}: {PageSay.Ar(live.Count, Photos)} في {PageSay.Ar(sessions.Count, Sessions)}{vAr}.",
				$"Progress photos {who.En}: {live.Count} in {sessions.Count} session{(sessions.Count == 1 ? "" : "s")}{vEn}."), facts);
		}

		/// One session in a line: how much of the set it holds, what it lacks, and the retakes.
		public static AskText Line(HospitalOrthoPhotoSession s)
		{
			int all = HospitalOrthoPhotoView.All.Count, have = s.ByView.Count;
			var missing = HospitalOrthoPhotoView.All.Where(v => !s.ByView.ContainsKey(v)).ToList();
			var name = Session(s);
			var lackAr = missing.Count == 0 ? "المجموعة كاملة" : $"تنقصها: {Views(missing).Ar}";
			var lackEn = missing.Count == 0 ? "the full set" : $"lacks: {Views(missing).En}";
			var reAr = s.Retaken == 0 ? "" : $"، وأُعيد تصوير ⁦{N(s.Retaken)}⁩";
			var reEn = s.Retaken == 0 ? "" : $", {s.Retaken} retaken";
			return AskText.Of($"{name.Ar}: ⁦{N(have)}⁩ من ⁦{N(all)}⁩ صور المجموعة — {lackAr}{reAr}", $"{name.En}: {have} of {all} photos of the set — {lackEn}{reEn}");
		}

		/// The views the latest session lacks.
		public static (AskText Spoken, List<AskText> Facts) SayMissing(string caseNo, string pAr, string pEn, IReadOnlyList<HospitalOrthoPhotoRow> live)
		{
			var who = Who(caseNo, pAr, pEn);
			var sessions = HospitalOrthoPhotoRules.Sessions(live);
			if (sessions.Count == 0)
				return (AskText.Of($"لا جلسة تصوير {who.Ar} بعد: المجموعة كلها ناقصة (ثماني صور).", $"No photo session {who.En} yet: the whole set of eight is missing."), new List<AskText>());
			var last = sessions[^1];
			var missing = HospitalOrthoPhotoView.All.Where(v => !last.ByView.ContainsKey(v)).ToList();
			var name = Session(last);
			var re = last.Retaken == 0 ? AskText.Of("", "") : AskText.Of($" وأُعيد تصوير ⁦{N(last.Retaken)}⁩ فيها، والمعروض أحدث صورة لكل منظر.", $" {last.Retaken} retaken in it; the latest photo of each view is the one shown.");
			if (missing.Count == 0)
				return (AskText.Of($"آخر جلسة {who.Ar}، {name.Ar}، فيها صور المجموعة الثماني كلها.{re.Ar}", $"The latest session {who.En}, {name.En}, holds all eight photos of the set.{re.En}"), new List<AskText>());
			return (AskText.Of($"آخر جلسة {who.Ar}، {name.Ar}، تنقصها {PageSay.Ar(missing.Count, Photos)} من ثماني: {Views(missing).Ar}.{re.Ar}",
				$"The latest session {who.En}, {name.En}, lacks {missing.Count} of the eight: {Views(missing).En}.{re.En}"),
				missing.Select(View).ToList());
		}

		/// The first session against the latest, as the screen's «Before and after» puts them.
		public static (AskText Spoken, List<AskText> Facts) SayCompare(string caseNo, string pAr, string pEn, IReadOnlyList<HospitalOrthoPhotoRow> live)
		{
			var who = Who(caseNo, pAr, pEn);
			var sessions = HospitalOrthoPhotoRules.Sessions(live);
			var pair = HospitalOrthoPhotoRules.Compare(sessions, null, null);
			if (pair is null)
			{
				var only = sessions.Count == 1 ? AskText.Of($" الجلسة الوحيدة: {Session(sessions[0]).Ar}.", $" The only session: {Session(sessions[0]).En}.") : AskText.Of("", "");
				return (AskText.Of($"لا مقارنة بعد {who.Ar}: المقارنة تحتاج جلستين.{only.Ar}", $"No comparison yet {who.En}: it needs two sessions.{only.En}"), new List<AskText>());
			}
			var (before, after) = pair.Value;
			var shared = HospitalOrthoPhotoRules.SharedViews(before, after);
			var firstOnly = HospitalOrthoPhotoView.All.Where(v => before.ByView.ContainsKey(v) && !after.ByView.ContainsKey(v)).ToList();
			var lastOnly = HospitalOrthoPhotoView.All.Where(v => after.ByView.ContainsKey(v) && !before.ByView.ContainsKey(v)).ToList();
			var facts = new List<AskText>();
			if (firstOnly.Count > 0) facts.Add(AskText.Of($"في الأولى فقط: {Views(firstOnly).Ar}", $"Only in the first: {Views(firstOnly).En}"));
			if (lastOnly.Count > 0) facts.Add(AskText.Of($"في الأخيرة فقط: {Views(lastOnly).Ar}", $"Only in the latest: {Views(lastOnly).En}"));
			string b = Session(before).Ar, a = Session(after).Ar;
			if (shared.Count == 0)
				return (AskText.Of($"{b} و{a} {who.Ar} لا تشتركان في أي صورة من المجموعة، فلا شيء يُعرض جنبًا إلى جنب.",
					$"{Session(before).En} and {Session(after).En} {who.En} share no photo of the set, so nothing shows side by side."), facts);
			facts.Insert(0, AskText.Of($"جنبًا إلى جنب: {Views(shared).Ar}", $"Side by side: {Views(shared).En}"));
			return (AskText.Of($"قبل وبعد {who.Ar}: {b} مقابل {a} — {PageSay.Ar(shared.Count, Photos)} من المجموعة في الجلستين، تُعرض جنبًا إلى جنب في «قبل وبعد».",
				$"Before and after {who.En}: {Session(before).En} against {Session(after).En} — {shared.Count} photo{(shared.Count == 1 ? "" : "s")} of the set in both, shown side by side under «Before and after»."), facts);
		}

		// ---------------------------------------------------------------------------------- the data

		public sealed record CaseRow(int Id, string CaseNo, string Status, string Patient, string PatientEn, string Mrn, IReadOnlyList<HospitalOrthoPhotoRow> Live, int Voided);

		private static readonly HashSet<string> Mine = new(StringComparer.Ordinal)
		{
			"صوره", "صور", "الصور", "صورة", "جلسه", "الجلسه", "جلسات", "الجلسات", "اخر", "الاخيره", "اول", "الاولي", "الناقصه", "ناقصه", "قارن", "مقارنه",
			"المتابعه", "متابعه", "التقويم", "لحاله", "الحاله", "حاله", "قبل", "بعد", "photos", "photo", "session", "sessions", "missing", "compare", "first",
			"latest", "last", "views", "many", "does", "have", "and", "how", "which",
		};

		/// <summary>The case the sentence names. Pure: exposed for the tests.</summary>
		public static List<CaseRow> Named(string? q, IReadOnlyList<CaseRow> cases)
			=> DentalCephPage.NamedCase(q, cases, Mine, c => c.CaseNo, c => c.Patient, c => c.PatientEn, c => c.Mrn, c => c.Id,
				c => c.Live.Count > 0 ? c.Live.Max(r => r.TakenOn) : DateTime.MinValue);

		private async Task<List<CaseRow>?> LoadAsync(BusinessContext ctx, CancellationToken ct)
		{
			var db = _sp.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>();
			int co = ctx.CompanyId;
			try
			{
				var cases = await db.Set<HospitalOrthoCase>().AsNoTracking().Where(c => c.CompanyId == co)
					.OrderByDescending(c => c.ID).Take(2000).Select(c => new { c.ID, c.CaseNo, c.Status, c.PatientId }).ToListAsync(ct);
				var ids = cases.Select(c => c.ID).ToList();
				var photos = await db.Set<HospitalOrthoPhoto>().AsNoTracking().Where(x => x.CompanyId == co && ids.Contains(x.CaseId))
					.Select(x => new { x.ID, x.CaseId, x.View, x.Stage, x.TakenOn, x.FileName, x.Caption, x.CreatedAt, Voided = x.VoidedAt != null }).ToListAsync(ct);
				var pids = cases.Select(c => c.PatientId).Distinct().ToList();
				// step 4: every case the assistant reads - a restricted file by its number only
				var mask = await HospitalNameMask.ForAsync(db, _sp.GetRequiredService<IHospitalAccessService>(), ctx, ct);
				var people = (await db.HospitalPatients.AsNoTracking().Where(p => p.CompanyId == co && pids.Contains(p.ID))
					.Select(p => new { p.ID, p.Name, p.NameEn, p.Mrn }).ToListAsync(ct))
					.ToDictionary(p => p.ID, p => new { p.ID, Name = (string?)mask.Name(p.ID, p.Name ?? ""), NameEn = p.NameEn == null ? null : (string?)mask.NameEn(p.ID, p.NameEn), p.Mrn });
				var byCase = photos.ToLookup(x => x.CaseId);
				return cases.Where(c => people.ContainsKey(c.PatientId)).Select(c =>
				{
					var p = people[c.PatientId];
					var live = byCase[c.ID].Where(x => !x.Voided).Select(x => new HospitalOrthoPhotoRow(x.ID, x.View, x.Stage, x.TakenOn, x.FileName, x.Caption, x.CreatedAt)).ToList();
					return new CaseRow(c.ID, c.CaseNo, c.Status, p.Name ?? "", DisplayName.Or(p.NameEn, p.Name), p.Mrn ?? "", live, byCase[c.ID].Count(x => x.Voided));
				}).ToList();
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return null; }   // SQL-102 not applied
		}

		private static readonly AskText NotYet = AskText.Of("جدول صور متابعة التقويم غير منشأ في قاعدة البيانات بعد.", "The ortho progress photos table is not in the database yet.");

		/// <summary>The screen in one sentence. Pure: exposed for the tests.</summary>
		public static AskText Summary(int withPhotos, int activeWithout)
		{
			var rest = activeWithout == 0 ? AskText.Of("", "") : AskText.Of($" حالات نشطة بلا صور: ⁦{N(activeWithout)}⁩.", $" Active cases with no photos: {activeWithout}.");
			return withPhotos == 0
				? AskText.Of($"لا حالة تقويم لها صور متابعة بعد.{rest.Ar}", $"No orthodontic case has progress photos yet.{rest.En}")
				: AskText.Of($"حالات التقويم التي لها صور متابعة: ⁦{N(withPhotos)}⁩.{rest.Ar}", $"Orthodontic cases with progress photos: {withPhotos}.{rest.En}");
		}

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return PageReport.Refuse(AskRefusal.NoCompany, AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request."));
			var rows = await LoadAsync(ctx, ct);
			if (rows == null) return new PageReport { Answered = true, Spoken = NotYet, AtUtc = DateTime.UtcNow };
			int with = rows.Count(r => r.Live.Count > 0), without = rows.Count(r => r.Status == HospitalOrthoStatus.Active && r.Live.Count == 0);
			return new PageReport
			{
				Answered = true,
				Spoken = Summary(with, without),
				Figures = new List<PageFigure>
				{
					new("orthoPhotoCases", AskText.Of("حالات لها صور", "Cases with photos"), N(with)),
					new("orthoNoPhotos", AskText.Of("حالات نشطة بلا صور", "Active cases with no photos"), N(without), without > 0),
				},
				Findings = new List<PageFinding>(),
				AtUtc = DateTime.UtcNow,
				Provenance = new AskProvenance
				{
					CompanyId = scope.CompanyId,
					Sources = new[] { "HospitalOrthoCases", "HospitalOrthoPhotos" },
					Authority = EntityRegistry.ScopeHospital + ":" + HospitalActions.ClinicalRead,
				},
			};
		}

		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null || !AsksPhotos(question)) return null;
			bool ar = AccSay.IsAr;
			var rows = await LoadAsync(ctx, ct);
			if (rows == null) return AccSay.Say(NotYet);
			var named = Named(question, rows);
			if (named.Count == 0)
				return AccSay.Say(AskText.Of("لأي حالة؟ اذكر رقم حالة التقويم أو اسم المريض أو رقم ملفه، مثل «كم صورة متابعة لحالة OR-0004؟».",
					"Which case? Name the orthodontic case, the patient or the file number, e.g. “how many progress photos does OR-0004 have?”."));
			if (named.Count > 1)
				return new PageAnswer
				{
					Answered = true,
					Spoken = AskText.Of("أي مريض تقصد؟ الاسم يطابق أكثر من مريض له حالة تقويم:", "Which patient? The name fits more than one patient with an orthodontic case:"),
					Facts = named.Take(12).Select(c => $"• {(ar ? c.Patient : c.PatientEn)} — {c.Mrn} — {c.CaseNo}").ToList(),
				};
			var one = named[0];
			var (spoken, facts) = AsksMissing(question) ? SayMissing(one.CaseNo, one.Patient, one.PatientEn, one.Live)
				: AsksCompare(question) ? SayCompare(one.CaseNo, one.Patient, one.PatientEn, one.Live)
				: SayCount(one.CaseNo, one.Patient, one.PatientEn, one.Live, one.Voided);
			return new PageAnswer
			{
				Answered = true,
				Spoken = spoken,
				Facts = facts.Select(f => ar ? f.Ar : f.En).ToList(),
				Notes = AskText.Of("الصور نفسها في شاشة «صور متابعة التقويم» من أيقونة الصور على صف الحالة.", "The photos themselves are on the «Orthodontic progress photos» screen, from the photos icon on the case's row."),
			};
		}
	}
}
