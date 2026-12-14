using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// THE PHARMACY, READ ALOUD — the second screen to claim the assistant for itself.
	//
	// It is second because of what it costs to get wrong rather than how often it is opened. A
	// pharmacist works a queue of prescriptions under the same pressure as the front desk, and the
	// two questions they ask between patients — "what is waiting" and "what is about to expire" —
	// are answered by figures already on the screen and by nothing the model could work out.
	//
	// SAME SHAPE AS THE FRONT DESK, AND DELIBERATELY SO. The report is built from the pharmacy's
	// own service — StatsAsync and QueueAsync, the two calls the controller makes — so the
	// assistant can never disagree with the tiles beside it. The derived answers (who has waited
	// longest, what is late) are computed in C# and STATED, because a 4B model asked to compare
	// timestamps names the wrong row often enough to matter.
	//
	// NO DRUG NAMES IN A LIST. The queue is read at a counter with people on the other side of it,
	// so a row says the patient, the prescription number and how many items — never which medicine.
	// That is the same line the desk's board draws, for the same reason.
	// =================================================================================================
	public sealed class PharmacyPage : IPageAi
	{
		public const string PageKey = "hospital.pharmacy";

		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public PharmacyPage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		/// THE SAME GATE AS THE SCREEN ITSELF, AND NEVER A STRICTER ONE. This read first asked for
		/// `pharmacy` on the reasoning that a queue of prescriptions is not everybody's business —
		/// but the SCREEN opens on `read`, and the queue is already drawn on it. A stricter
		/// assistant would have refused, in the module's own words, to say aloud what the person
		/// was looking at: not a security gain, just a refusal nobody could make sense of. The
		/// stricter permission belongs where the authority genuinely differs — on the ACTS
		/// (dispense, verify), which carry `pharmacy` on their own.
		public string Action => HospitalActions.Read;
		public AskText Title => AskText.Of("الصيدلية", "Pharmacy");

		/// <summary>Where this screen is in the menu, and the way to it.</summary>
		/// <remarks>
		/// THIRTEEN HOSPITAL SCREENS DECLARED NEITHER OF THESE, and the seven screens outside
		/// the hospital declared both. So every how-to answer about the hospital named no
		/// place and offered no link: the layer worked and had nothing to say. Taken from
		/// MainMenu.Hospital() rather than written from memory — a path somebody cannot find
		/// is worse than no path, because they go looking and blame themselves.
		/// </remarks>
		// DECLARED, NOT COPIED: the path and the URL are read from the menu and the routing
		// table, so a screen that moves takes its own answer with it. See ScreenDirectory.
		private static readonly Screen Me = Screen.At("Hospital", "Pharmacy");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		/// What this screen is about, so a question that names no screen reaches the right one.
		/// The same concepts AnswerAsync tests below - declared once, read by both.
		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.PharmacyQueue };

		internal static HospitalPharmacyService Svc(IServiceProvider sp)
			=> ActivatorUtilities.CreateInstance<HospitalPharmacyService>(sp);

		/// <summary>A prescription's state in words, not the code it is stored as.</summary>
		/// <remarks>
		/// «حالتها Dispensed» is the same leak as showing a column name to a pharmacist, and the
		/// queue was doing exactly that: the row's Detail carried the raw status straight out of
		/// the database into an Arabic sentence. The screen's own pills already translate it, and
		/// so does this — once, here, where the acts read it too rather than keeping a copy.
		/// </remarks>
		internal static AskText Stage(string status) => status switch
		{
			HospitalDispenseStatus.New => AskText.Of("لم تُراجَع بعد", "not reviewed yet"),
			HospitalDispenseStatus.Verified => AskText.Of("روجعت وتنتظر الصرف", "reviewed, waiting to be dispensed"),
			HospitalDispenseStatus.Partial => AskText.Of("صُرف جزء منها والباقي مستحق", "partly dispensed, the rest still owed"),
			HospitalDispenseStatus.Dispensed => AskText.Of("صُرفت بالكامل", "fully dispensed"),
			HospitalDispenseStatus.Rejected => AskText.Of("رفضها الصيدلي", "refused by the pharmacist"),
			_ => AskText.Of(status, status),
		};

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null)
				return PageReport.Refuse(AskRefusal.NoCompany,
					AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request."));

			var svc = Svc(_sp);
			var now = DateTime.UtcNow;
			var dayStart = HospitalNursingService.UtcToWard(now).Date.ToUniversalTime();
			var s = await svc.StatsAsync(ctx, dayStart, now, ct);

			static string N(int v) => v.ToString(CultureInfo.InvariantCulture);
			// The tile carries its own unit — see EmergencyPage: a bare number under a "(minutes)"
			// label is unreadable the moment the number stops being minutes anybody can picture.
			string Min(int? v) => v is int m ? PageSay.WaitText(m) : "—";

			var figures = new List<PageFigure>
			{
				new("waiting", AskText.Of("روشتات تنتظر", "Prescriptions waiting"), N(s.Waiting), s.Waiting > 0),
				new("late", AskText.Of("تأخَّرت", "Late"), N(s.Late), s.Late > 0),
				new("avg", AskText.Of("متوسط الصرف", "Average dispense"), Min(s.AvgDispenseMinutes)),
				new("nearExpiry", AskText.Of($"قاربت الانتهاء ({PageSay.Ar(s.NearExpiryDays, PageSay.Days)})", $"Near expiry ({s.NearExpiryDays} days)"),
					N(s.NearExpiry), s.NearExpiry > 0),
				new("belowReorder", AskText.Of("تحت حد الطلب", "Below reorder level"), N(s.BelowReorder), s.BelowReorder > 0),
				new("interventions", AskText.Of("تدخُّلات صيدلانية", "Pharmacist interventions"), N(s.Interventions)),
			};

			var findings = new List<PageFinding>();
			if (s.Late > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"تجاوزت زمن الصرف المعتاد: {PageSay.Ar(s.Late, PageSay.Prescriptions)}.",
					$"Past the usual dispensing time: {PageSay.En(s.Late, "prescription", "prescriptions")}.")));
			if (s.NearExpiry > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"يقارب انتهاء الصلاحية خلال {PageSay.Ar(s.NearExpiryDays, PageSay.Days)}: {PageSay.Ar(s.NearExpiry, PageSay.Items)} — تُصرف أولًا أو تُسحب.",
					$"{s.NearExpiry} items expire within {s.NearExpiryDays} days — dispense them first or pull them.")));
			if (s.BelowReorder > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"تحت حد الطلب: {PageSay.Ar(s.BelowReorder, PageSay.Items)}؛ قد تُرفض روشتة لعدم التوفر.",
					$"{s.BelowReorder} items are below their reorder level; a prescription may be refused for want of stock.")));
			if (findings.Count == 0)
				findings.Add(new PageFinding(AskText.Of(
					"لا شيء يستدعي تدخُّلًا الآن: لا تأخير، ولا صنف قارب الانتهاء.",
					"Nothing needs a hand right now: nothing late, nothing near expiry."), false));

			return new PageReport
			{
				Answered = true,
				Spoken = AskText.Of(
					$"في الانتظار {PageSay.Ar(s.Waiting, PageSay.Prescriptions)}" + (s.Late > 0 ? $"، منها {PageSay.Ar(s.Late, PageSay.Prescriptions)} متأخرة" : "")
						+ (s.AvgDispenseMinutes is int a1 ? $". متوسط الصرف {PageSay.Wait(a1).Ar}." : "."),
					$"{s.Waiting} prescriptions waiting" + (s.Late > 0 ? $", {s.Late} of them late" : "")
						+ (s.AvgDispenseMinutes is int a2 ? $". Average dispense {PageSay.Wait(a2).En}." : ".")),
				Figures = figures,
				Findings = findings,
				AtUtc = now,
				Provenance = new AskProvenance
				{
					CompanyId = scope.CompanyId,
					Sources = new[] { "HospitalDispenses", "HospitalDispenseLines", "StockBatches" },
					Authority = EntityRegistry.ScopeHospital + ":" + HospitalActions.Read,
				},
			};
		}

		/// <summary>«إيه اللي مستني؟» on this screen means the prescription queue.</summary>
		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			var said = ArabicLexicon.Said(question);
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return null;
			var isAr = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

			// «ما المادة الفعالة في بنادول؟» — what a medicine is, the same lookup the formulary screen and the safety checks use.
			if (await DrugIdentityAnswers.AnswerAsync(_sp, ctx, question, isAr, ct) is PageAnswer drug) return drug;

			// «في حاجة محتاجة مني؟» — the screen's own findings, same as every other page.
			if (AskVocabulary.Of(AskVocabulary.NeedsAttention).Any(p => ArabicLexicon.Weigh(said, p) > 0))
			{
				var report = await ReportAsync(scope, ct);
				if (!report.Answered) return null;
				var needs = report.Findings.Where(f => f.Attention)
					.Select(f => f.Text.ForCulture(CultureInfo.CurrentUICulture)).ToList();
				return new PageAnswer
				{
					Answered = true,
					Spoken = needs.Count == 0
						? AskText.Of("لا شيء يستدعي تدخُّلًا الآن.", "Nothing needs a hand right now.")
						: AskText.Of($"ما يحتاج انتباهك: {PageSay.Ar(needs.Count, PageSay.Things)}.",
							$"Needs your attention: {PageSay.En(needs.Count, "item", "items")}."),
					Facts = needs,
				};
			}

			if (!AskVocabulary.Of(AskVocabulary.PharmacyQueue).Any(p => ArabicLexicon.Weigh(said, p) > 0))
				return null;

			var queue = await Svc(_sp).QueueAsync(ctx, null, ct);
			var now = DateTime.UtcNow;

			var people = queue
				.OrderBy(r => r.PrescribedAt)
				.Select(r => new PagePerson(
					Name: isAr ? r.PatientName : (string.IsNullOrWhiteSpace(r.PatientNameEn) ? r.PatientName : r.PatientNameEn),
					// THE PRESCRIPTION, NOT ITS CONTENTS. How many items, never which medicines:
					// this list is read at a counter with people standing on the other side of it.
					Detail: string.Join(" · ", new[]
					{
						r.RxNo,
						isAr ? PageSay.Ar(r.Items, PageSay.Items) : PageSay.En(r.Items, "item", "items"),
						isAr ? Stage(r.Status).Ar : Stage(r.Status).En,
						r.HasWarning ? (isAr ? "عليها تنبيه" : "has a warning") : null,
						isAr ? $"منذ {PageSay.Wait(Minutes(r.PrescribedAt, now)).Ar}"
							 : PageSay.Wait(Minutes(r.PrescribedAt, now)).En + " ago",
					}.Where(x => !string.IsNullOrWhiteSpace(x))),
					Photo: r.PatientPhoto ?? string.Empty,
					Initials: HospitalUi.Initials(r.PatientName),
					Url: "/Hospital/Pharmacy"))
				.ToList();

			// The derived answers, computed rather than inferred — the same trade the desk makes.
			var facts = new List<string>();
			var oldest = queue.OrderBy(r => r.PrescribedAt).FirstOrDefault();
			if (oldest != null)
				facts.Add(isAr
					? $"أطول انتظار: {oldest.PatientName} — روشتة {oldest.RxNo} منذ {PageSay.Wait(Minutes(oldest.PrescribedAt, now)).Ar}."
					: $"Longest wait: {oldest.PatientName} — prescription {oldest.RxNo}, {PageSay.Wait(Minutes(oldest.PrescribedAt, now)).En}.");
			int flagged = queue.Count(r => r.HasWarning);
			if (flagged > 0)
				facts.Add(isAr
					? $"عليها تنبيه يحتاج مراجعة قبل الصرف: {PageSay.Ar(flagged, PageSay.Prescriptions)}."
					: $"Carrying a warning to review before dispensing: {PageSay.En(flagged, "prescription", "prescriptions")}.");

			return new PageAnswer
			{
				Answered = true,
				Facts = facts,
				Spoken = people.Count == 0
					? AskText.Of("لا توجد روشتات في الانتظار.", "No prescriptions are waiting.")
					: AskText.Of($"في طابور الصيدلية {PageSay.Ar(people.Count, PageSay.Prescriptions)}.",
						$"{PageSay.En(people.Count, "prescription", "prescriptions")} in the pharmacy queue."),
				Notes = AskText.Of(
					"هذا طابور الصرف الحالي. أسماء الأدوية لا تظهر هنا — تُفتح من الروشتة نفسها.",
					"This is the current dispensing queue. Medicine names are not listed here — open the prescription for those."),
				People = people,
			};
		}

		private static int Minutes(DateTime fromUtc, DateTime nowUtc) =>
			Math.Max(0, (int)(nowUtc - DateTime.SpecifyKind(fromUtc, DateTimeKind.Utc)).TotalMinutes);
	}
}
