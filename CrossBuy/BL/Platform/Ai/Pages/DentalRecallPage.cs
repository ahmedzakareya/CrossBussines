using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// THE RECALL SCREEN, read aloud (dental phase 3, commit 7ff19a05) — the hygiene recall and its message.
	//
	//   · «مين مستحق للاستدعاء ومش حاجز؟»       → the recalls overdue or due within 14 days with no chair visit
	//     booked, and for each whether the recall message can go (no mobile, asked for no messages, already
	//     written for this due date).
	//   · «كم رسالة استدعاء اتبعتت؟»             → the recall messages of the last 30 days by status.
	//   · «أرسل رسائل الاستدعاء» / «… لـ MRN-x» → the act: every due patient, or one, into the SMS queue.
	//
	// NOTHING HERE DECIDES WHO IS DUE OR WHO MAY BE MESSAGED. HospitalDentalRecallSmsRules.Due, the dedup key and
	// HospitalSmsService.QueueAsync (mobile, opt-out, template switched off) decide, and SendAsync / SendAllAsync
	// ask all of it again on confirm, with the authority (book). This layer reads the same checks into the plan so
	// a skip is said before the confirm, in words. FACTS, NOT ROWS (see RadiologyPage).
	// =================================================================================================
	public sealed class DentalRecallPage : IPageAi
	{
		public const string PageKey = "hospital.dental.recall";

		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public DentalRecallPage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		/// The screen's own gate (HospitalController.DentalRecall is `read`).
		public string Action => HospitalActions.Read;
		public AskText Title => AskText.Of("الاستدعاء والتعقيم", "Recall & sterilisation");

		private static readonly Screen Me = Screen.At("Hospital", "DentalRecall");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.DentalRecall };

		// ---------------------------------------------------------------------------------------------
		// THE BOARD — one read shared by the page and the act
		// ---------------------------------------------------------------------------------------------

		/// What would happen to this recall's message now. "Ready" goes into the queue.
		public const string Ready = "Ready", Already = "Already", NoPhone = "NoPhone", OptedOut = "OptOut", Off = "Off";

		public sealed record Due(int RecallId, int PatientId, string Name, string NameEn, string Mrn, string? Photo, DateTime DueDate, string State, int Attempts, string Outcome)
		{
			public string PatientName(bool ar) => ar ? Name : DisplayName.Or(NameEn, Name);
			public bool Overdue => State == "Overdue";
		}

		public sealed record Board(IReadOnlyList<Due> Due, int Booked, int Later, IReadOnlyDictionary<string, int> Sent30, bool Missing)
		{
			public IReadOnlyList<Due> ToSend => Due.Where(d => d.Outcome == Ready).ToList();
			public int Count(string outcome) => Due.Count(d => d.Outcome == outcome);
		}

		private static readonly Board None = new(Array.Empty<Due>(), 0, 0, new Dictionary<string, int>(), true);

		/// Built the way HospitalController builds them: neither the insurance nor the dental service is in DI.
		internal static HospitalDentalRecallSmsService SmsSvc(IServiceProvider sp) => ActivatorUtilities.CreateInstance<HospitalDentalRecallSmsService>(sp);

		/// The outcome a message would have — the same order QueueAsync / OneAsync test it in. Exposed for the tests.
		public static string OutcomeOf(bool alreadyWritten, bool templateOff, bool optedOut, string? phone) =>
			alreadyWritten ? Already : templateOff ? Off : optedOut ? OptedOut : HospitalSmsRules.Phone(phone) == null ? NoPhone : Ready;

		internal static async Task<Board> BoardAsync(IServiceProvider sp, BusinessContext ctx, DateTime today, DateTime nowUtc, CancellationToken ct)
		{
			try
			{
				var (rows, _) = await DentalLabPage.Svc(sp).RecallsAsync(ctx, today, ct);
				var due = rows.Where(r => HospitalDentalRecallSmsRules.Due(r.State, r.Recall.DueDate, today)).ToList();
				var db = sp.GetRequiredService<CrossDbContext>();
				var keys = due.Select(r => HospitalDentalRecallSmsRules.Key(r.Recall.ID, r.Recall.DueDate)).ToList();
				var written = keys.Count == 0 ? new HashSet<string>() : (await db.Set<HospitalSmsMessage>().AsNoTracking()
					.Where(m => m.CompanyId == ctx.CompanyId && keys.Contains(m.DedupKey)).Select(m => m.DedupKey).ToListAsync(ct)).ToHashSet();
				var ids = due.Select(r => r.Recall.PatientId).Distinct().ToList();
				var opted = ids.Count == 0 ? new HashSet<int>() : (await db.Set<HospitalSmsOptOut>().AsNoTracking()
					.Where(o => o.CompanyId == ctx.CompanyId && ids.Contains(o.PatientId)).Select(o => o.PatientId).ToListAsync(ct)).ToHashSet();
				bool off = await db.Set<HospitalSmsTemplate>().AsNoTracking().AnyAsync(t => t.CompanyId == ctx.CompanyId && t.Kind == HospitalSmsKind.Recall && !t.IsActive, ct);
				var since = nowUtc.AddDays(-30);
				var sent = await db.Set<HospitalSmsMessage>().AsNoTracking()
					.Where(m => m.CompanyId == ctx.CompanyId && m.Kind == HospitalSmsKind.Recall && m.QueuedAt >= since)
					.GroupBy(m => m.Status).Select(g => new { g.Key, N = g.Count() }).ToListAsync(ct);
				return new Board(
					due.Select(r => new Due(r.Recall.ID, r.Recall.PatientId, r.PatientName, r.PatientNameEn, r.Mrn, r.Photo, r.Recall.DueDate, r.State, r.Recall.Attempts,
						OutcomeOf(written.Contains(HospitalDentalRecallSmsRules.Key(r.Recall.ID, r.Recall.DueDate)), off, opted.Contains(r.Recall.PatientId), r.Phone))).ToList(),
					rows.Count(r => r.State == "Booked"), rows.Count - due.Count - rows.Count(r => r.State == "Booked"),
					sent.ToDictionary(x => x.Key, x => x.N), false);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return None; }
		}

		// ---------------------------------------------------------------------------------------------
		// WORDS
		// ---------------------------------------------------------------------------------------------

		internal static readonly PageSay.ArNoun Messages = new("لا رسائل", "رسالة واحدة", "رسالتان", "رسائل", "رسالة");
		internal static readonly PageSay.ArNoun Recalls = new("لا استدعاءات", "استدعاء واحد", "استدعاءان", "استدعاءات", "استدعاءً");
		private static string N(int v) => v.ToString(CultureInfo.InvariantCulture);
		internal static string Date(DateTime d) => "⁦" + d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "⁩";

		/// Why a message will not go, in words.
		internal static AskText Why(string outcome) => outcome switch
		{
			Already => AskText.Of("كُتبت رسالة الاستدعاء لموعد الاستحقاق هذا من قبل", "the recall message for this due date was already written"),
			Off => AskText.Of("رسالة الاستدعاء موقوفة من شاشة الرسائل القصيرة", "the recall message is turned off on the SMS screen"),
			OptedOut => AskText.Of("طلب المريض ألا تصله رسائل", "the patient asked for no messages"),
			NoPhone => AskText.Of("لا رقم جوال صالح في ملف المريض", "no valid mobile number on the patient's file"),
			_ => AskText.Of("ستدخل طابور الرسائل", "it goes into the message queue"),
		};

		/// The service's refusals, in words.
		public static AskText Refusal(HospitalResult r) => r.Error switch
		{
			"forbidden" => AskText.Of("إرسال رسالة الاستدعاء يحتاج صلاحية الحجز في المستشفى", "Sending the recall message needs the hospital book permission"),
			"not_found" => AskText.Of("هذا الاستدعاء غير موجود", "That recall does not exist"),
			HospitalDentalRecallSmsRules.Already => Why(Already),
			HospitalDentalRecallSmsRules.Off => Why(Off),
			HospitalDentalRecallSmsRules.NotDue => AskText.Of("هذا الاستدعاء محجوز أو لم يحن موعده بعد", "This recall is booked or not due yet"),
			"The patient asked for no messages" => Why(OptedOut),
			"No valid mobile number on the patient's file" => Why(NoPhone),
			_ => AskText.Of(r.Error ?? "تعذّر الإرسال", r.Error ?? "It could not be sent"),
		};

		private static string Status(string s, bool ar) => s switch
		{
			HospitalSmsStatus.Queued => ar ? "في الطابور" : "queued",
			HospitalSmsStatus.Sent => ar ? "أُرسلت" : "sent",
			HospitalSmsStatus.Skipped => ar ? "تُخطّيت" : "skipped",
			HospitalSmsStatus.Failed => ar ? "فشلت" : "failed",
			HospitalSmsStatus.Cancelled => ar ? "أُلغيت" : "cancelled",
			_ => s,
		};

		// ---------------------------------------------------------------------------------------------
		// MATCHERS
		// ---------------------------------------------------------------------------------------------

		/// Does the sentence ask about the recall MESSAGES (rather than who is due)? Exposed for the tests.
		public static bool AsksMessages(string? question) => ArabicText.Words(question).Any(w =>
			w.Contains("رساله", StringComparison.Ordinal) || w.Contains("رسائل", StringComparison.Ordinal) || w.Contains("مسج", StringComparison.Ordinal)
			|| w is "sms" or "message" or "messages" or "texts" or "texted" or "sent");

		/// The due patients the sentence names: by file number (or its digits), else by two words of the name. Exposed for the tests.
		public static IReadOnlyList<Due> PatientsNamed(string? question, IReadOnlyList<Due> due)
		{
			var byCode = due.Where(d => ArabicText.SaysCode(question, d.Mrn) || Digits(d.Mrn) is { Length: >= 5 } dg && Regex.IsMatch(DentalLabPage.Digits(question ?? ""), @"(?<!\d)" + dg + @"(?!\d)")).ToList();
			if (byCode.Count > 0) return byCode;
			// «لسارة» / «للشمري» / «وخالد»: a joined preposition or «و» comes off the SENTENCE's words too.
			var said = ArabicText.Words(question).SelectMany(w => new[] { Bare(w), w.Length > 4 && w.StartsWith("لل", StringComparison.Ordinal) ? w[2..] : "",
				w.Length > 3 && (w[0] == 'ل' || w[0] == 'ب' || w[0] == 'و') ? Bare(w[1..]) : "" }).Where(w => w.Length > 0).ToHashSet();
			int Hits(Due d) => ArabicText.Words(d.Name).Concat(ArabicText.Words(d.NameEn)).Select(Bare).Where(w => w.Length >= 2).Distinct().Count(said.Contains);
			var scored = due.Select(d => (d, n: Hits(d))).Where(x => x.n >= 2).ToList();
			if (scored.Count == 0) return Array.Empty<Due>();
			int best = scored.Max(x => x.n);
			return scored.Where(x => x.n == best).Select(x => x.d).ToList();
		}

		private static string Digits(string? s) => new((s ?? "").Where(char.IsAsciiDigit).ToArray());
		/// «ال» off a word, so «الشمري» and «شمري» are one name (see arabic-matching-needs-the-article).
		private static string Bare(string w) => w.Length > 3 && w.StartsWith("ال", StringComparison.Ordinal) ? w[2..] : w;

		// ---------------------------------------------------------------------------------------------
		// THE PAGE
		// ---------------------------------------------------------------------------------------------

		private async Task<bool> MayReadAsync(BusinessContext ctx, CancellationToken ct) =>
			await _sp.GetRequiredService<IHospitalAccessService>().CanAsync(ctx, HospitalActions.Read, null, ct);

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null)
				return PageReport.Refuse(AskRefusal.NoCompany, AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request."));
			if (!await MayReadAsync(ctx, ct))
				return PageReport.Refuse(AskRefusal.NotPermitted, AskText.Of("الاستدعاء يحتاج صلاحية القراءة في المستشفى.", "The recall needs the hospital read permission."));
			var b = await BoardAsync(_sp, ctx, DateTime.Now.Date, DateTime.UtcNow, ct);

			var findings = new List<PageFinding>();
			int overdue = b.Due.Count(d => d.Overdue), ready = b.ToSend.Count, blocked = b.Count(NoPhone) + b.Count(OptedOut);
			if (ready > 0)
				findings.Add(new PageFinding(AskText.Of($"مرضى مستحقون بلا حجز ولم تُرسل لهم رسالة الاستدعاء: {N(ready)}.", $"{N(ready)} due patients with no booking have not had the recall message.")));
			if (blocked > 0)
				findings.Add(new PageFinding(AskText.Of($"مرضى مستحقون لا تصلهم رسالة (بلا جوال صالح أو طلبوا عدم المراسلة): {N(blocked)} — اتصل بهم.", $"{N(blocked)} due patients cannot get a message (no valid mobile, or asked for none) — call them.")));
			if (findings.Count == 0)
				findings.Add(new PageFinding(AskText.Of("لا مريض مستحق للاستدعاء ينتظر رسالة.", "No patient due for recall is waiting for a message."), false));

			return new PageReport
			{
				Answered = true,
				Spoken = b.Due.Count == 0
					? AskText.Of($"لا مريض مستحق للاستدعاء بلا حجز. محجوزون: {N(b.Booked)}، ولم يحن موعدهم: {N(b.Later)}.",
						$"No patient is due for recall without a booking. Booked: {N(b.Booked)}; not due yet: {N(b.Later)}.")
					: AskText.Of(
						$"مستحقون للاستدعاء بلا حجز: {PageSay.Ar(b.Due.Count, PageSay.Patients)}، منهم متأخرون {N(overdue)}. محجوزون: {N(b.Booked)}.",
						$"Due for recall with no booking: {N(b.Due.Count)}, {N(overdue)} of them overdue. Booked: {N(b.Booked)}."),
				Figures = new List<PageFigure>
				{
					new("due", AskText.Of("مستحق بلا حجز", "Due, not booked"), N(b.Due.Count), b.Due.Count > 0),
					new("overdue", AskText.Of("متأخر", "Overdue"), N(overdue), overdue > 0),
					new("toSend", AskText.Of("تنتظر الرسالة", "Waiting for the message"), N(ready), ready > 0),
					new("sent30", AskText.Of("رسائل آخر 30 يومًا", "Messages, last 30 days"), N(b.Sent30.Values.Sum())),
				},
				Findings = findings,
				AtUtc = DateTime.UtcNow,
				Provenance = new AskProvenance
				{
					CompanyId = scope.CompanyId,
					Sources = new[] { "HospitalDentalRecalls", "HospitalAppointments", "HospitalSmsMessages", "HospitalSmsOptOuts" },
					Authority = EntityRegistry.ScopeHospital + ":" + HospitalActions.Read,
				},
			};
		}

		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null || !await MayReadAsync(ctx, ct)) return null;
			bool ar = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			var b = await BoardAsync(_sp, ctx, DateTime.Now.Date, DateTime.UtcNow, ct);
			if (b.Missing)
				return Say(AskText.Of("الاستدعاء أو الرسائل القصيرة غير مثبّتة بعد على قاعدة البيانات.", "The recall or the SMS tables are not installed on the database yet."));

			string Line(Due d) => ar
				? $"• {d.Name} ({d.Mrn}) — مستحق {Date(d.DueDate)}{(d.Overdue ? " (متأخر)" : "")}{(d.Attempts > 0 ? $" — محاولات التواصل {N(d.Attempts)}" : "")} — {Why(d.Outcome).Ar}"
				: $"• {d.PatientName(false)} ({d.Mrn}) — due {Date(d.DueDate)}{(d.Overdue ? " (overdue)" : "")}{(d.Attempts > 0 ? $" — {N(d.Attempts)} contact attempts" : "")} — {Why(d.Outcome).En}";

			// ONE PATIENT, by file number or name.
			var named = PatientsNamed(question, b.Due);
			if (named.Count == 1)
			{
				var d = named[0];
				return new PageAnswer
				{
					Answered = true,
					Spoken = AskText.Of(
						$"{d.Name} مستحق للاستدعاء في {Date(d.DueDate)}{(d.Overdue ? " وهو متأخر" : "")} بلا حجز. رسالة الاستدعاء: {Why(d.Outcome).Ar}.",
						$"{d.PatientName(false)} is due for recall on {Date(d.DueDate)}{(d.Overdue ? ", overdue," : "")} with no booking. The recall message: {Why(d.Outcome).En}."),
				};
			}

			if (AsksMessages(question))
			{
				var parts = b.Sent30.OrderByDescending(x => x.Value).Select(x => $"{Status(x.Key, ar)} {N(x.Value)}").ToList();
				int total = b.Sent30.Values.Sum();
				return new PageAnswer
				{
					Answered = true,
					Spoken = total == 0
						? AskText.Of($"لم تُكتب رسالة استدعاء في آخر 30 يومًا. تنتظر الرسالة الآن: {PageSay.Ar(b.ToSend.Count, PageSay.Patients)}.",
							$"No recall message was written in the last 30 days. Waiting for the message now: {PageSay.En(b.ToSend.Count, "patient", "patients")}.")
						: AskText.Of($"رسائل الاستدعاء في آخر 30 يومًا: {PageSay.Ar(total, Messages)} — {string.Join("، ", parts)}. تنتظر الرسالة الآن: {PageSay.Ar(b.ToSend.Count, PageSay.Patients)}.",
							$"Recall messages in the last 30 days: {N(total)} — {string.Join(", ", parts)}. Waiting for the message now: {PageSay.En(b.ToSend.Count, "patient", "patients")}."),
					Facts = b.ToSend.Take(15).Select(Line).ToList(),
					Notes = AskText.Of("الرسالة في الطابور تخرج حين يرسل مزوّد الرسائل القصيرة الطابور، وتُحسب محاولة تواصل.", "A queued message goes out when the SMS provider sends the queue, and counts as a contact attempt."),
				};
			}

			if (b.Due.Count == 0)
				return Say(AskText.Of(
					$"لا مريض مستحق للاستدعاء بلا حجز (متأخر أو خلال {N(HospitalDentalRecallSmsRules.DaysAhead)} يومًا). محجوزون: {N(b.Booked)}، ولم يحن موعدهم: {N(b.Later)}.",
					$"No patient is due for recall without a booking (overdue or within {N(HospitalDentalRecallSmsRules.DaysAhead)} days). Booked: {N(b.Booked)}; not due yet: {N(b.Later)}."));

			int overdue = b.Due.Count(d => d.Overdue);
			return new PageAnswer
			{
				Answered = true,
				Spoken = AskText.Of(
					$"مستحقون للاستدعاء بلا حجز: {PageSay.Ar(b.Due.Count, PageSay.Patients)}، منهم متأخرون {N(overdue)}. تنتظر رسالة الاستدعاء: {N(b.ToSend.Count)}.",
					$"Due for recall with no booking: {N(b.Due.Count)}, {N(overdue)} overdue. Waiting for the recall message: {N(b.ToSend.Count)}."),
				Facts = b.Due.Take(15).Select(Line).ToList(),
				Notes = AskText.Of($"المستحق: موعده فات أو خلال {N(HospitalDentalRecallSmsRules.DaysAhead)} يومًا، وليس له زيارة كرسي محجوزة.", $"Due: the date has passed or is within {N(HospitalDentalRecallSmsRules.DaysAhead)} days, and no chair visit is booked."),
			};
		}

		private static PageAnswer Say(AskText t) => new() { Answered = true, Spoken = t };
	}

	// =================================================================================================
	// THE ACT — the recall message, to every due patient or to one.
	// =================================================================================================
	public sealed class DentalRecallMessageAction : IPageAction
	{
		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public DentalRecallMessageAction(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => DentalRecallPage.PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		/// SendAsync / SendAllAsync ask `book`, the same as the screen's message buttons.
		public string Action => HospitalActions.Book;
		public string Key => "dental.recall.message";
		/// A queued message can be cancelled on the SMS screen until the provider sends it.
		public PageUndo Undo => PageUndo.Correctable;
		public AskText Title => AskText.Of("إرسال رسالة الاستدعاء", "Send the recall message");
		public AskText Example => AskText.Of("أرسل رسائل الاستدعاء للمستحقين", "Send the recall messages to the patients due");

		/// <summary>EVERY PHRASE SAYS A VERB OF SENDING WITH «الاستدعاء» OR «recall».</summary>
		/// The patient, for a name PatientsNamed's two-word rule did not catch («ذكّر سارة»). Narrow's rule.
		public IReadOnlyList<PageField> Reads => PageSubject.PatientOnly;

		public IReadOnlyCollection<string> Keywords => new[]
		{
			"ارسل رساله الاستدعاء", "ارسل رسائل الاستدعاء", "ابعت رساله الاستدعاء", "ابعت رسائل الاستدعاء", "ابعتلهم رساله الاستدعاء",
			"ارسل رساله استدعاء", "ابعت رساله استدعاء", "راسل المستحقين للاستدعاء", "ذكر المستحقين للاستدعاء",
			"send the recall message", "send the recall messages", "send recall messages", "send a recall message", "send recall sms", "text the recall",
		};

		public IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("افتح «طب الأسنان» ثم «الاستدعاء والتعقيم».", "Open “Dentistry”, then “Recall & sterilisation”."),
			AskText.Of("بجوار كل استدعاء متأخر أو مستحق خلال 14 يومًا بلا حجز زر رسالة؛ و«أرسل رسالة الاستدعاء» أعلى البطاقة يرسلها للجميع.", "Each recall overdue or due within 14 days and not booked has a message button; “Send the recall message” on the card sends it to all of them."),
			AskText.Of("نص الرسالة يُعدَّل من شاشة الرسائل القصيرة.", "The message text is edited on the SMS screen."),
		};

		private static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		private static readonly AskText FWho = AskText.Of("المريض", "Patient");
		private static readonly AskText FMsg = AskText.Of("الرسالة", "Message");
		private static readonly AskText NoCompany = AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request.");

		private PagePlan Blocked(AskText label, AskText problem, IReadOnlyList<PageChoice>? choices = null, params PagePlanField[] before)
			=> new()
			{
				Page = Page,
				Fields = before.Append(new PagePlanField("blocked", label, null, problem)).ToList(),
				Choices = choices ?? Array.Empty<PageChoice>(),
			};

		/// `_p{recallId}` picks one patient; `_p0` picks everyone due.
		private static int? Pressed(string q)
		{
			var m = Regex.Match(q, @"_p(\d{1,9})\b");
			return m.Success && int.TryParse(m.Groups[1].Value, out var id) ? id : null;
		}

		/// Does the sentence mean everyone due? Exposed for the tests.
		public static bool SaysAll(string? question) => ArabicText.Words(question).Any(w =>
			w is "الكل" or "كل" or "لكل" or "للكل" or "جميع" or "لجميع" or "كلهم" or "للجميع" or "الجميع" or "المستحقين" or "للمستحقين" or "رسائل" or "all" or "everyone" or "messages");

		public Task<PagePlan> PlanAsync(string question, AskScope scope, CancellationToken ct = default)
			=> PlanAsync(question, PageReading.Nothing, scope, ct);

		public async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);
			var q = question ?? "";
			bool ar = IsAr;
			var b = await DentalRecallPage.BoardAsync(_sp, ctx, DateTime.Now.Date, DateTime.UtcNow, ct);
			if (b.Missing) return Blocked(FMsg, AskText.Of("الاستدعاء أو الرسائل القصيرة غير مثبّتة بعد على قاعدة البيانات.", "The recall or the SMS tables are not installed on the database yet."));
			if (b.Due.Count == 0)
				return Blocked(FWho, AskText.Of($"لا مريض مستحق للاستدعاء بلا حجز (متأخر أو خلال {HospitalDentalRecallSmsRules.DaysAhead} يومًا)، فلا رسالة تُرسل.",
					$"No patient is due for recall without a booking (overdue or within {HospitalDentalRecallSmsRules.DaysAhead} days), so there is no message to send."));

			DentalRecallPage.Due? one = null;
			bool all = false;
			var pressed = Pressed(q);
			if (pressed == 0) all = true;
			else if (pressed is int id) one = b.Due.FirstOrDefault(d => d.RecallId == id);
			else
			{
				var named = PageSubject.Narrow(DentalRecallPage.PatientsNamed(q, b.Due).ToList(), (reading ?? PageReading.Nothing).Said(PageSubject.PatientKey),
					f => f, f => b.Due.Where(d => PageSubject.NameIs(f, d.Name, d.NameEn)).ToList());
				if (named.Count == 1) one = named[0];
				else if (named.Count == 0 && SaysAll(q)) all = true;
				else if (named.Count == 0 && b.Due.Count == 1) one = b.Due[0];
			}

			if (!all && one == null)
			{
				var offer = new List<PageChoice>
				{
					new(Label: ar ? $"كل المستحقين ({b.Due.Count})" : $"Everyone due ({b.Due.Count})",
						Detail: ar ? $"ستدخل الطابور {b.ToSend.Count}" : $"{b.ToSend.Count} go into the queue",
						Photo: string.Empty, Question: q.Trim() + " _p0", Initials: "∗"),
				};
				offer.AddRange(b.Due.Take(11).Select(d => new PageChoice(
					Label: d.PatientName(ar) + " · " + d.Mrn,
					Detail: (ar ? "مستحق " : "due ") + DentalRecallPage.Date(d.DueDate) + " · " + (ar ? DentalRecallPage.Why(d.Outcome).Ar : DentalRecallPage.Why(d.Outcome).En),
					Photo: d.Photo ?? string.Empty,
					Question: q.Trim() + " _p" + d.RecallId.ToString(CultureInfo.InvariantCulture),
					Initials: HospitalUi.Initials(d.Name))));
				return Blocked(FWho, AskText.Of("لمن؟ هؤلاء مستحقون للاستدعاء بلا حجز:", "To whom? These are due for recall with no booking:"), offer);
			}

			if (one != null)
			{
				var keep = new List<PagePlanField>
				{
					new("patient", FWho, one.PatientName(ar), Detail: one.Mrn),
					new("due", AskText.Of("موعد الاستحقاق", "Due"), DentalRecallPage.Date(one.DueDate) + (one.Overdue ? (ar ? " (متأخر)" : " (overdue)") : "")),
				};
				// THE SERVICE'S OWN CHECKS, before the confirm and in words — SendAsync asks them again on run.
				if (one.Outcome != DentalRecallPage.Ready)
					return Blocked(FMsg, AskText.Of(DentalRecallPage.Why(one.Outcome).Ar + ".", DentalRecallPage.Why(one.Outcome).En + "."), null, keep.ToArray());
				keep.Add(new PagePlanField("entry", AskText.Of("ما سيُحفظ", "What will be saved"), ar
					? "رسالة الاستدعاء في طابور الرسائل القصيرة، وتُحسب محاولة تواصل. لا تُكتب مرة ثانية لموعد الاستحقاق نفسه."
					: "The recall message in the SMS queue, counted as a contact attempt. It is never written twice for the same due date."));
				return new PagePlan
				{
					Page = Page,
					Summary = AskText.Of(
						$"ستُرسل رسالة الاستدعاء إلى {one.Name} ({one.Mrn}). تُلغى من شاشة الرسائل القصيرة ما دامت في الطابور.",
						$"The recall message will go to {one.PatientName(false)} ({one.Mrn}). It can be cancelled on the SMS screen while it is queued."),
					Fields = keep,
					Parameters = new Dictionary<string, string?> { ["recall"] = one.RecallId.ToString(CultureInfo.InvariantCulture), ["who"] = one.PatientName(ar) },
				};
			}

			// EVERYONE DUE.
			int ready = b.ToSend.Count, already = b.Count(DentalRecallPage.Already), skip = b.Count(DentalRecallPage.NoPhone) + b.Count(DentalRecallPage.OptedOut);
			if (b.Count(DentalRecallPage.Off) > 0)
				return Blocked(FMsg, AskText.Of(DentalRecallPage.Why(DentalRecallPage.Off).Ar + ".", DentalRecallPage.Why(DentalRecallPage.Off).En + "."));
			if (ready == 0)
				return Blocked(FMsg, AskText.Of(
					$"لا رسالة جديدة تُرسل: كُتبت من قبل لـ{already}، ولا تصل {skip} (بلا جوال صالح أو طلبوا عدم المراسلة).",
					$"No new message to send: already written for {already}; {skip} cannot get one (no valid mobile, or asked for none)."));
			var fields = new List<PagePlanField>
			{
				new("queue", AskText.Of("ستدخل الطابور", "Into the queue"), ready.ToString(CultureInfo.InvariantCulture),
					Detail: string.Join(ar ? "، " : ", ", b.ToSend.Take(6).Select(d => d.PatientName(ar))) + (ready > 6 ? "…" : "")),
			};
			if (skip > 0) fields.Add(new PagePlanField("skip", AskText.Of("تُكتب متخطّاة مع السبب", "Written as skipped, with why"), skip.ToString(CultureInfo.InvariantCulture),
				Detail: ar ? "بلا جوال صالح أو طلبوا عدم المراسلة — اتصل بهم" : "no valid mobile, or asked for none — call them"));
			if (already > 0) fields.Add(new PagePlanField("already", AskText.Of("كُتبت من قبل", "Already written"), already.ToString(CultureInfo.InvariantCulture)));
			fields.Add(new PagePlanField("entry", AskText.Of("ما سيُحفظ", "What will be saved"), ar
				? "رسالة لكل مريض في طابور الرسائل القصيرة، وتُحسب لكل منهم محاولة تواصل؛ مرة واحدة لكل موعد استحقاق."
				: "One message per patient in the SMS queue, each counted as a contact attempt; once per due date."));
			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"ستُرسل رسالة الاستدعاء إلى {PageSay.Ar(ready, PageSay.Patients)}. تُلغى أي منها من شاشة الرسائل القصيرة ما دامت في الطابور.",
					$"The recall message will go to {PageSay.En(ready, "patient", "patients")}. Any of them can be cancelled on the SMS screen while it is queued."),
				Fields = fields,
				Parameters = new Dictionary<string, string?> { ["recall"] = "all" },
			};
		}

		public async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var which = plan.Parameters.GetValueOrDefault("recall");
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");
			var svc = DentalRecallPage.SmsSvc(_sp);
			const string url = "/Hospital/Dental/Recall";

			// The service asks everything again — authority, who is due, the dedup key, the mobile and the opt-out.
			if (which == "all")
			{
				var run = await svc.SendAllAsync(ctx, ctx.EmployeeId, DateTime.UtcNow, DateTime.Now.Date, ct);
				if (run == null) return new PageDone(false, DentalRecallPage.Refusal(HospitalResult.Fail("forbidden")), "forbidden");
				return new PageDone(run.Queued > 0,
					AskText.Of($"دخلت الطابور {run.Queued}، وتُخطّيت {run.Skipped}، وكانت مكتوبة من قبل {run.Already}.",
						$"{run.Queued} queued, {run.Skipped} skipped, {run.Already} already written."),
					run.Queued > 0 ? null : "nothing_queued", null, url);
			}
			if (!int.TryParse(which, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
				return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");
			var who = plan.Parameters.GetValueOrDefault("who") ?? "";
			var r = await svc.SendAsync(ctx, id, ctx.EmployeeId, DateTime.UtcNow, DateTime.Now.Date, ct);
			if (!r.Ok)
			{
				var why = DentalRecallPage.Refusal(r);
				return new PageDone(false, AskText.Of($"لم تُرسل رسالة الاستدعاء ({who}): {why.Ar}.", $"The recall message was not sent ({who}): {why.En}."), r.Error);
			}
			return new PageDone(true, AskText.Of($"دخلت رسالة الاستدعاء الطابور ({who}).", $"The recall message is queued ({who})."), null, r.Id, url);
		}
	}
}
