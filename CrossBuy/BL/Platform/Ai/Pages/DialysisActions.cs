using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// THE ONE THING A DIALYSIS UNIT SAYS ALL MORNING — "he did not come."
	//
	// STARTING AND FINISHING A SESSION ARE NOT HERE, and neither is recording an observation.
	//   · STARTING takes the pre-weight and the prescription for that run; it is read off a scale
	//     and a machine standing in front of the patient.
	//   · AN OBSERVATION is a blood pressure and a flow rate at a moment in time.
	//   · FINISHING takes the post-weight and what was actually removed, and the unit computes its
	//     warnings from exactly those numbers. A finish without them is a session record that looks
	//     complete and tells nobody anything — worse than an open one, which at least looks unfinished.
	// Every one of them is a measurement. None can be made true by a sentence.
	//
	// RECORDING AN ABSENCE IS DIFFERENT IN KIND. Nothing is measured: a patient on a standing list
	// did not arrive, and somebody knows why — he was admitted, he travelled, the transport did not
	// come. It is the one entry in this unit that exists purely to be WRITTEN DOWN, it is the one
	// most often left until the end of the day and then guessed at, and it is what makes the
	// missed-session count mean anything at all.
	//
	// IT TAKES A REASON, and the service refuses an empty one. A unit reviewing why its patients
	// miss dialysis cannot act on a column of blanks.
	// =================================================================================================
	public sealed class DialysisMissAction : IPageAction
	{
		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public DialysisMissAction(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => DialysisPage.PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		/// The same authority the unit's own button needs to treat.
		public string Action => HospitalActions.Consult;
		public string Key => "dialysis.miss";

		/// <summary>WHAT THIS ACT ASKS TO HAVE READ: who it is about, and why it is being done.
		/// The reason matters as much as the name — it is written into a record and read later,
		/// and the subtractive reader below can only find one when the person left a dash or
		/// enough spare words after the name.</summary>
		public IReadOnlyList<PageField> Reads => PageSubject.PatientAndReason;


		public IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("من القائمة: المستشفى ← العيادات ← «وحدة الغسيل الكلوي».",
				"From the menu: Hospital → Clinics → “Dialysis unit”."),
			AskText.Of("افتح جدول اليوم وابحث عن جلسة المريض.",
				"Open today's schedule and find the patient's session."),
			AskText.Of("اضغط «غياب» واكتب السبب. للجلسة الفائتة أثر علاجي، فالسبب مهم وليس شكليات.",
				"Press “Missed” and give the reason. A missed session has a clinical consequence, so the reason matters and is not a formality."),
			AskText.Of("يُسجَّل الغياب في خطة المريض ويؤثّر في المتابعة والفوترة. ولا يُحذف بعد ذلك.",
				"The absence is recorded on the patient's plan and affects both follow-up and billing. It is not removed afterwards."),
		};
		public AskText Title => AskText.Of("تسجيل غياب عن الغسيل", "Record a missed session");
		public AskText Example => AskText.Of(
			"سالم مجاش الغسيل — منوَّم في المستشفى", "Salem missed dialysis — admitted to hospital");
		public IReadOnlyCollection<string> Keywords => new[]
		{
			"مجاش", "ما جاش", "لم يحضر", "لم يأت", "تغيب", "غاب", "سجل غياب", "فوّت الجلسة",
			"missed", "did not come", "no show", "absent", "record absence", "skipped",
		};

		private static readonly AskText NoCompany = AskText.Of(
			"لا يوجد سياق شركة لهذا الطلب.", "No company context for this request.");
		private static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

		/// Only somebody due today and not yet on a machine. A patient already running, finished or
		/// recorded absent is not somebody who "did not come".
		private static bool Eligible(HospitalDialysisBoardRow r) => r.State == "Due";

		/// <summary>Without a reading — exactly what this act did before the reader existed.</summary>
		public Task<PagePlan> PlanAsync(string question, AskScope scope, CancellationToken ct = default)
			=> PlanAsync(question, PageReading.Nothing, scope, ct);

		public async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);

			var now = DateTime.UtcNow;
			var (board, ready) = await DialysisPage.Svc(_sp).BoardAsync(ctx, null, null, null, null, 1, 200, now, ct);
			if (!ready)
				return Blocked(AskText.Of("الوحدة", "Unit"), AskText.Of(
					"وحدة الغسيل الكلوي غير مثبَّتة على قاعدة البيانات هذه.",
					"The dialysis module is not installed on this database."));

			var due = board.Rows.Where(Eligible).ToList();

			var marked = System.Text.RegularExpressions.Regex.Match(question ?? "", @"#(\d{1,9})");
			if (marked.Success && int.TryParse(marked.Groups[1].Value, out var pressed))
			{
				var one = due.FirstOrDefault(r => r.Plan.ID == pressed);
				if (one == null)
					return Blocked(AskText.Of("المريض", "Patient"), AskText.Of(
						"هذا المريض لم يعد مستحقًا لجلسة اليوم.", "That patient is no longer due today."), Offer(due, ""));
				var why0 = Reason(question, reading, one);
				return string.IsNullOrWhiteSpace(why0)
					? NeedReason(one)
					: PlanFor(one, why0);
			}

			reading ??= PageReading.Nothing;

			// A FILE NUMBER NAMES THE PATIENT OUTRIGHT, AND IS READ BEFORE ANY NAME — the board
			// prints it beside every row. Subject() below drops the digits; see PageSubject.Numbered.
			//
			// THE USEFUL REFUSAL IS REPEATED HERE ON PURPOSE. Answering only out of today's due list
			// would mean a patient who IS on the unit's list but is already on a machine falls
			// through to «مَن لم يحضر؟» with nothing left to search on — the file number having been
			// dropped — and the person is offered a list of strangers instead of being told the one
			// true thing about the patient they named.
			if (PageSubject.Numbered(question) != null)
			{
				if (PageSubject.ByCode(question, due, r => r.Mrn) is HospitalDialysisBoardRow byNumber)
				{
					var whyN = Reason(question, reading, byNumber);
					return string.IsNullOrWhiteSpace(whyN) ? NeedReason(byNumber) : PlanFor(byNumber, whyN);
				}
				if (PageSubject.ByCode(question, board.Rows, r => r.Mrn) is HospitalDialysisBoardRow notDue)
					return Blocked(AskText.Of("المريض", "Patient"), AskText.Of(
						$"{notDue.Name} حالته اليوم: {DialysisPage.StateText(notDue.State).Ar}.",
						$"{DialysisPage.NameEn(notDue)} is {DialysisPage.StateText(notDue.State).En} today."));
			}

			var typed = Subject(question);
			if (typed.Length < 2)
				return due.Count == 0
					? Blocked(AskText.Of("المريض", "Patient"), AskText.Of(
						"لا أحد مستحق لجلسة اليوم ولم يبدأ.", "Nobody is due today and not yet started."))
					: Blocked(AskText.Of("المريض", "Patient"), AskText.Of("مَن لم يحضر؟", "Who did not come?"),
						Offer(due, question));

			var hits = due.Where(r => NameMatches(typed, r)).ToList();
			// Consulted only where subtraction found none or several — PageSubject.Narrow.
			hits = PageSubject.Narrow(hits, reading.Said(PageSubject.PatientKey), s => Subject(s),
				s => due.Where(r => NameMatches(s, r)).ToList());
			if (hits.Count == 0)
			{
				// THE USEFUL REFUSAL: this patient IS on the unit's list, but today they are already
				// on a machine, or already finished, or already recorded absent.
				var elsewhere = board.Rows.Where(r => NameMatches(typed, r)).ToList();
				if (elsewhere.Count > 0)
					return Blocked(AskText.Of("المريض", "Patient"), AskText.Of(
						$"{elsewhere[0].Name} حالته اليوم: {DialysisPage.StateText(elsewhere[0].State).Ar}.",
						$"{DialysisPage.NameEn(elsewhere[0])} is {DialysisPage.StateText(elsewhere[0].State).En} today."));
				return Blocked(AskText.Of("المريض", "Patient"), AskText.Of(
					$"لا أحد مستحق اليوم يطابق «{typed}».", $"Nobody due today matches “{typed}”."), Offer(due, question));
			}
			if (hits.Count > 1)
				return Blocked(AskText.Of("المريض", "Patient"), AskText.Of(
					$"أكثر من مريض يطابق «{typed}». اختر المريض:",
					$"More than one patient matches “{typed}”. Choose which:"), Offer(hits, question));

			var row = hits[0];
			var why = Reason(question, reading, row);
			return string.IsNullOrWhiteSpace(why) ? NeedReason(row) : PlanFor(row, why);
		}

		private PagePlan NeedReason(HospitalDialysisBoardRow row) =>
			Blocked(AskText.Of("السبب", "Reason"), AskText.Of(
				$"لماذا لم يحضر؟ اكتب السبب في الجملة: «{row.Name} مجاش الغسيل — منوَّم في المستشفى».",
				$"Why did they not come? Say the reason in the sentence: “{DialysisPage.NameEn(row)} missed dialysis — admitted to hospital”."),
				null, PatientField(row));

		private PagePlan PlanFor(HospitalDialysisBoardRow row, string reason)
		{
			var fields = new List<PagePlanField>
			{
				PatientField(row),
				new("shift", AskText.Of("الوردية", "Shift"), row.Plan.Shift.ToString(CultureInfo.InvariantCulture)),
				new("reason", AskText.Of("السبب", "Reason"), reason),
				new("act", AskText.Of("ما سيُحفظ", "What will be saved"), IsAr
					? "تُسجَّل جلسة اليوم «لم يحضر» بسببك ووقتك، وتدخل في عدّ الغياب الذي تُراجعه الوحدة."
					: "Today's session is recorded as Missed with your reason and the time, and counts towards the"
						+ " absence figure the unit reviews."),
			};
			// A PATTERN IS NOT THE SAME AS A DAY OFF, and the unit's own thirty-day count is the
			// thing that tells them apart. Said as a warning, not a block: recording the absence is
			// still the right thing to do — somebody just needs to know it is the third one.
			if (row.Outcome is { Warnings.Count: > 0 })
				fields.Add(new PagePlanField("warn", AskText.Of("تنبيه الوحدة", "Unit warning"), null,
					Warning: AskText.Of(
						"آخر جلسة لهذا المريض عليها تنبيه: " + string.Join("، ", row.Outcome.Warnings) + ".",
						"This patient's last session carries a warning: " + string.Join(", ", row.Outcome.Warnings) + ".")));

			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"سيُسجَّل غياب {row.Name} عن جلسة اليوم، بسبب: {reason}.",
					$"{DialysisPage.NameEn(row)} will be recorded as having missed today's session, because: {reason}."),
				Fields = fields,
				Parameters = new Dictionary<string, string?>
				{
					["planId"] = row.Plan.ID.ToString(CultureInfo.InvariantCulture),
					["who"] = row.Name,
					["reason"] = reason,
				},
			};
		}

		public async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");
			if (!int.TryParse(plan.Parameters.GetValueOrDefault("planId"), out var planId))
				return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			var who = plan.Parameters.GetValueOrDefault("who") ?? "";
			var input = new HospitalDialysisMissInput { PlanId = planId, Reason = plan.Parameters.GetValueOrDefault("reason") };
			var r = await DialysisPage.Svc(_sp).MissAsync(ctx, input, ctx.EmployeeId, DateTime.UtcNow, ct);
			return r.Ok
				? new PageDone(true, AskText.Of($"سُجِّل غياب {who} عن جلسة اليوم.", $"{who} is recorded as having missed today."),
					null, r.Id, "/Hospital/Dialysis")
				: new PageDone(false, AskText.Of($"لم يُسجَّل الغياب: {r.Error}", $"Not recorded: {r.Error}"), r.Error);
		}

		// ---- the usual machinery -----------------------------------------------------------------

		private string Subject(string question)
		{
			var drop = AskVocabulary.NotANameStems(AskVocabulary.DialysisBoard, AskVocabulary.DialysisMissed);
			foreach (var k in Keywords)
				foreach (var s in ArabicLexicon.NameSafeStems(k)) drop.Add(s);

			var kept = new List<string>();
			foreach (var raw in ArabicText.Fold(question ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
			{
				var stem = ArabicLexicon.NameSafeStem(raw);
				if (stem.Length == 0 || drop.Contains(stem)) continue;
				kept.Add(raw);
			}
			return string.Join(" ", ArabicText.Words(string.Join(" ", kept)).Where(w => !w.All(char.IsDigit))).Trim();
		}

		private static bool NameMatches(string typed, HospitalDialysisBoardRow r)
		{
			var want = typed.Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).Where(w => w.Length > 0).ToList();
			if (want.Count == 0) return false;
			var have = (ArabicText.Fold(r.Name) + " " + ArabicText.Fold(r.NameEn ?? ""))
				.Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).ToHashSet(StringComparer.Ordinal);
			return want.All(have.Contains);
		}

		/// The words after the dash or colon — verbatim, because a reason is a record.
		/// <summary>The reason the sentence gave — the act's own reading first, as always.</summary>
		private string Reason(string question, PageReading? reading, HospitalDialysisBoardRow row)
		{
			var mine = Reason(question, row);
			return mine.Length > 0 ? mine
				: PageSubject.Words((reading ?? PageReading.Nothing).Said(PageSubject.ReasonKey), 3) ?? "";
		}

		private string Reason(string question, HospitalDialysisBoardRow row)
		{
			var text = (question ?? "").Trim();
			int cut = text.IndexOfAny(new[] { '—', '-', ':', '：', '؛' });
			if (cut >= 0 && cut + 1 < text.Length)
			{
				var tail = text[(cut + 1)..].Trim();
				if (tail.Length >= 3) return tail;
			}
			var drop = (ArabicText.Fold(row.Name) + " " + ArabicText.Fold(row.NameEn ?? ""))
				.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
			var kept = ArabicText.Words(Subject(question)).Where(w => !drop.Contains(w)).ToList();
			return kept.Count >= 2 ? string.Join(" ", kept) : "";
		}

		private IReadOnlyList<PageChoice> Offer(IEnumerable<HospitalDialysisBoardRow> rows, string asked) =>
			rows.OrderBy(r => r.Plan.Shift).Take(12).Select(r => new PageChoice(
				Label: IsAr ? r.Name : DialysisPage.NameEn(r),
				Detail: r.Mrn + " · " + (IsAr ? $"الوردية {r.Plan.Shift}" : $"shift {r.Plan.Shift}"),
				Photo: r.Photo ?? string.Empty,
				Question: (string.IsNullOrWhiteSpace(asked) ? Keywords.First() : asked.Trim())
					+ " #" + r.Plan.ID.ToString(CultureInfo.InvariantCulture),
				Initials: HospitalUi.Initials(r.Name))).ToList();

		private PagePlanField PatientField(HospitalDialysisBoardRow r) => new(
			"patient", AskText.Of("المريض", "Patient"), IsAr ? r.Name : DialysisPage.NameEn(r),
			Photo: r.Photo ?? string.Empty,
			Detail: r.Mrn,
			Initials: HospitalUi.Initials(r.Name));

		private PagePlan Blocked(AskText label, AskText problem, IReadOnlyList<PageChoice>? choices = null,
			params PagePlanField[] before)
			=> new()
			{
				Page = Page,
				Fields = before.Append(new PagePlanField("blocked", label, null, problem)).ToList(),
				Choices = choices ?? Array.Empty<PageChoice>(),
			};
	}
}
