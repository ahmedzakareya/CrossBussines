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
	// THE BLOOD BANK — a shelf with a clock on every bag, and a queue that cannot wait for either.
	//
	// THIS SCREEN ANSWERS TWO QUESTIONS THAT ARE ABOUT COMPLETELY DIFFERENT THINGS, and a page that
	// blurs them is useless to both askers:
	//   · THE SHELF — how many units of each group are left, which groups are low, how many have
	//     expired. Asked by the bank, about stock.
	//   · THE QUEUE — which transfusion requests are waiting, which are cross-matching, which were
	//     found incompatible. Asked by a ward, about a patient.
	//
	// EXPIRY IS NOT A STATISTIC HERE. A unit past its date on a shelf is a bag somebody can still
	// reach for, so the count is a finding and not a tile — and it leads, because every other
	// number on this screen is about having enough and that one is about having something wrong.
	//
	// A BLOOD GROUP IS NEVER INFERRED. The service refuses a cross-match when the patient's group
	// is not recorded, and the page repeats that refusal in the bank's own words rather than
	// showing a blank where a group should be.
	// =================================================================================================
	public sealed class BloodBankPage : IPageAi
	{
		public const string PageKey = "hospital.bloodbank";

		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public BloodBankPage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		public string Action => HospitalActions.Read;
		public AskText Title => AskText.Of("بنك الدم", "Blood bank");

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
		private static readonly Screen Me = Screen.At("Hospital", "BloodBank");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		/// What this screen is about, so a question that names no screen reaches the right one.
		/// The same concepts AnswerAsync tests below - declared once, read by both.
		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.BloodRequests, AskVocabulary.BloodShelf };

		internal static HospitalBloodBankService Svc(IServiceProvider sp)
			=> ActivatorUtilities.CreateInstance<HospitalBloodBankService>(sp);

		internal static AskText StepText(string s) => s switch
		{
			HospitalTransfusionStatus.Requested => AskText.Of("مطلوبة ولم يبدأ التطابق", "requested, cross-match not started"),
			HospitalTransfusionStatus.CrossMatching => AskText.Of("تحت فحص التطابق", "cross-matching"),
			HospitalTransfusionStatus.Compatible => AskText.Of("متطابقة والأكياس محجوزة", "compatible, bags reserved"),
			HospitalTransfusionStatus.Incompatible => AskText.Of("غير متطابقة", "incompatible"),
			HospitalTransfusionStatus.Issued => AskText.Of("صُرفت الأكياس", "bags issued"),
			HospitalTransfusionStatus.Cancelled => AskText.Of("أُلغيت", "cancelled"),
			_ => AskText.Of(s, s),
		};

		private static int Mins(DateTime fromUtc, DateTime nowUtc) =>
			Math.Max(0, (int)(nowUtc - DateTime.SpecifyKind(fromUtc, DateTimeKind.Utc)).TotalMinutes);

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null)
				return PageReport.Refuse(AskRefusal.NoCompany,
					AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request."));

			bool isAr = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			var now = DateTime.UtcNow;
			var (board, ready) = await Svc(_sp).BoardAsync(ctx, now, ct);
			if (!ready)
				return PageReport.Refuse(AskRefusal.NotUnderstood, AskText.Of(
					"وحدة بنك الدم غير مثبَّتة على قاعدة البيانات هذه.",
					"The blood bank module is not installed on this database."));

			var open = board.Requests.Where(r => r.Row.Status is HospitalTransfusionStatus.Requested
				or HospitalTransfusionStatus.CrossMatching or HospitalTransfusionStatus.Compatible).ToList();
			var waiting = open.Count(r => r.Row.Status == HospitalTransfusionStatus.Requested);
			var incompatible = board.Requests.Count(r => r.Row.Status == HospitalTransfusionStatus.Incompatible);
			int onShelf = board.Shelf.Values.Sum();
			// SQL-125: the sets around each issued bag, and the bags stopped for a suspected reaction
			var issuedBags = board.Requests.Where(r => r.Bags != null).SelectMany(r => r.Bags!.Select(b => (Row: r, Bag: b))).Where(x => x.Bag.Plan != null).ToList();
			int setsDue = issuedBags.Sum(x => x.Bag.Plan!.Count(p => p.State == HospitalTransfusionState.Due));
			int setsMissed = issuedBags.Sum(x => x.Bag.Plan!.Count(p => p.State == HospitalTransfusionState.Missed));
			var stopped = issuedBags.Where(x => x.Bag.Stopped).ToList();

			static string N(int v) => v.ToString(CultureInfo.InvariantCulture);

			var figures = new List<PageFigure>
			{
				new("expired", AskText.Of("أكياس منتهية على الرف", "Expired bags on the shelf"), N(board.Expired), board.Expired > 0),
				new("low", AskText.Of("فصائل تحت حد الأمان", "Groups below the safety level"), N(board.Low.Count), board.Low.Count > 0),
				new("shelf", AskText.Of("أكياس متاحة", "Bags available"), N(onShelf)),
				new("open", AskText.Of("طلبات مفتوحة", "Open requests"), N(open.Count), open.Count > 0),
				new("waiting", AskText.Of("تنتظر بدء التطابق", "Awaiting cross-match"), N(waiting), waiting > 0),
				new("incompatible", AskText.Of("غير متطابقة", "Incompatible"), N(incompatible), incompatible > 0),
				new("tx_stopped", AskText.Of("أكياس أُوقفت لاشتباه تفاعل", "Bags stopped for a suspected reaction"), N(stopped.Count), stopped.Count > 0),
				new("tx_due", AskText.Of("قراءات نقل مستحقة الآن", "Transfusion observations due now"), N(setsDue), setsDue > 0),
				new("tx_missed", AskText.Of("قراءات نقل فاتت", "Transfusion observations missed"), N(setsMissed), setsMissed > 0),
			};
			// The shelf by group, in the order the bank counts it.
			foreach (var g in board.Shelf.OrderBy(k => k.Key, StringComparer.Ordinal))
				figures.Add(new PageFigure("g_" + g.Key, AskText.Of(g.Key, g.Key), N(g.Value),
					board.Low.Contains(g.Key)));

			var findings = new List<PageFinding>();
			// SQL-125: a bag stopped for a suspected reaction comes before everything else — it is a patient, not a shelf
			foreach (var x in stopped.Take(3))
				findings.Add(new PageFinding(AskText.Of(
					$"أُوقف نقل الكيس {x.Bag.UnitNo} للمريض {x.Row.Patient} لاشتباه تفاعل.",
					$"Bag {x.Bag.UnitNo} for {NameEn(x.Row)} was stopped for a suspected reaction.")));
			if (setsDue > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"قراءات نقل دم مستحقة الآن: {setsDue}.",
					$"Transfusion observations due now: {setsDue}.")));
			// EXPIRY LEADS — see the file header.
			if (board.Expired > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"منتهية الصلاحية وما زالت على الرف: {PageSay.Ar(board.Expired, Bags)} — تُسحب قبل أن تُطلب.",
					$"Expired and still on the shelf: {PageSay.En(board.Expired, "bag", "bags")} — pull them before anybody reaches for one.")));
			if (board.Low.Count > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"تحت حد الأمان: {string.Join("، ", board.Low)}.",
					$"Below the safety level: {string.Join(", ", board.Low)}.")));
			foreach (var r in open.Where(r => r.Row.Status == HospitalTransfusionStatus.Requested)
						.OrderBy(r => r.Row.RequestedAt).Take(2))
				findings.Add(new PageFinding(AskText.Of(
					$"لم يبدأ تطابقها: {r.Patient} ({r.Row.Product}، {PageSay.Ar(r.Row.Units, Bags)}) منذ {PageSay.Wait(Mins(r.Row.RequestedAt, now)).Ar}.",
					$"Cross-match not started: {NameEn(r)} ({r.Row.Product}, {PageSay.En(r.Row.Units, "bag", "bags")}) {PageSay.Wait(Mins(r.Row.RequestedAt, now)).En} ago.")));
			if (incompatible > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"غير متطابقة وتحتاج قرارًا: {PageSay.Ar(incompatible, Requests)}.",
					$"Incompatible and needing a decision: {PageSay.En(incompatible, "request", "requests")}.")));
			if (setsMissed > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"قراءات نقل دم فاتت وقتها: {setsMissed}.",
					$"Transfusion observations that missed their time: {setsMissed}.")));
			if (findings.Count == 0)
				findings.Add(new PageFinding(AskText.Of(
					"البنك منضبط: لا كيس منتهٍ، ولا فصيلة تحت حد الأمان.",
					"The bank is clear: nothing expired and no group below its safety level."), false));

			return new PageReport
			{
				Answered = true,
				Spoken = AskText.Of(
					$"على الرف {PageSay.Ar(onShelf, Bags)}"
						+ (board.Low.Count > 0 ? $"، وتحت حد الأمان: {string.Join("، ", board.Low)}" : "، ولا فصيلة تحت حد الأمان")
						+ (open.Count == 0 ? "، ولا طلبات نقل مفتوحة." : $". مفتوح {PageSay.Ar(open.Count, Requests)}."),
					$"{PageSay.En(onShelf, "bag", "bags")} on the shelf"
						+ (board.Low.Count > 0 ? $", below the safety level: {string.Join(", ", board.Low)}" : ", no group below its safety level")
						+ $". {PageSay.En(open.Count, "open request", "open requests")}."),
				Figures = figures,
				Findings = findings,
				AtUtc = now,
				Provenance = new AskProvenance
				{
					CompanyId = scope.CompanyId,
					Sources = new[] { "HospitalBloodUnits", "HospitalTransfusionRequests", "HospitalPatients" },
					Authority = EntityRegistry.ScopeHospital + ":" + HospitalActions.Read,
				},
			};
		}

		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			var said = ArabicLexicon.Said(question);
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return null;
			bool isAr = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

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

			bool asksShelf = AskVocabulary.Of(AskVocabulary.BloodShelf).Any(p => ArabicLexicon.Weigh(said, p) > 0);
			bool asksQueue = AskVocabulary.Of(AskVocabulary.BloodRequests).Any(p => ArabicLexicon.Weigh(said, p) > 0);
			if (!asksShelf && !asksQueue) return null;

			var now = DateTime.UtcNow;
			var (board, ready) = await Svc(_sp).BoardAsync(ctx, now, ct);
			if (!ready) return null;

			// THE SHELF. Counted by group, with the low ones said out loud rather than left to be
			// spotted among the others.
			if (asksShelf && !asksQueue)
			{
				var rows = board.Shelf.OrderBy(k => k.Key, StringComparer.Ordinal).Select(g => new PagePerson(
					Name: g.Key,
					Detail: string.Join(" · ", new[]
					{
						isAr ? PageSay.Ar(g.Value, Bags) : PageSay.En(g.Value, "bag", "bags"),
						board.Low.Contains(g.Key) ? (isAr ? "تحت حد الأمان" : "below the safety level") : null,
					}.Where(x => !string.IsNullOrWhiteSpace(x))),
					Photo: null,
					Initials: g.Key,
					Url: "/Hospital/BloodBank")).ToList();

				var fs = new List<string>();
				if (board.Low.Count > 0)
					fs.Add(isAr ? $"تحت حد الأمان: {string.Join("، ", board.Low)}."
								: $"Below the safety level: {string.Join(", ", board.Low)}.");
				if (board.Expired > 0)
					fs.Add(isAr ? $"منتهية على الرف: {PageSay.Ar(board.Expired, Bags)} — تُسحب."
								: $"Expired on the shelf: {PageSay.En(board.Expired, "bag", "bags")} — pull them.");

				return new PageAnswer
				{
					Answered = true,
					Facts = fs,
					Spoken = AskText.Of(
						$"على الرف {PageSay.Ar(board.Shelf.Values.Sum(), Bags)} في {PageSay.Ar(rows.Count, Groups)}.",
						$"{PageSay.En(board.Shelf.Values.Sum(), "bag", "bags")} on the shelf across {PageSay.En(rows.Count, "group", "groups")}."),
					Notes = AskText.Of(
						"هذه الأكياس المتاحة فقط — المحجوزة لطلب والمصروفة ليست منها.",
						"These are the available bags only — reserved and issued ones are not counted here."),
					People = rows,
				};
			}

			// THE QUEUE, oldest-waiting first inside each step.
			var open = board.Requests
				.Where(r => r.Row.Status != HospitalTransfusionStatus.Issued && r.Row.Status != HospitalTransfusionStatus.Cancelled)
				.OrderBy(r => r.Row.Status == HospitalTransfusionStatus.Incompatible ? 0
						 : r.Row.Status == HospitalTransfusionStatus.Requested ? 1
						 : r.Row.Status == HospitalTransfusionStatus.CrossMatching ? 2 : 3)
				.ThenBy(r => r.Row.RequestedAt)
				.ToList();

			var people = open.Take(25).Select(r => new PagePerson(
				Name: isAr ? r.Patient : NameEn(r),
				Detail: string.Join(" · ", new[]
				{
					r.Row.Product,
					isAr ? PageSay.Ar(r.Row.Units, Bags) : PageSay.En(r.Row.Units, "bag", "bags"),
					// THE PATIENT'S GROUP, or the fact that nobody has recorded it — which is the
					// thing that will stop the cross-match, said before it stops it.
					string.IsNullOrWhiteSpace(r.BloodGroup)
						? (isAr ? "الفصيلة غير مسجَّلة" : "blood group not recorded")
						: r.BloodGroup,
					isAr ? StepText(r.Row.Status).Ar : StepText(r.Row.Status).En,
					isAr ? r.Place : (r.PlaceEn ?? r.Place),
					r.UnitNos.Count > 0 ? string.Join("، ", r.UnitNos) : null,
					isAr ? $"منذ {PageSay.Wait(Mins(r.Row.RequestedAt, now)).Ar}" : PageSay.Wait(Mins(r.Row.RequestedAt, now)).En + " ago",
				}.Where(x => !string.IsNullOrWhiteSpace(x))),
				Photo: r.Photo ?? string.Empty,
				Initials: HospitalUi.Initials(r.Patient),
				Url: "/Hospital/BloodBank")).ToList();

			var facts = new List<string>();
			int noGroup = open.Count(r => string.IsNullOrWhiteSpace(r.BloodGroup));
			if (noGroup > 0)
				facts.Add(isAr
					? $"فصيلتهم غير مسجَّلة على الملف: {PageSay.Ar(noGroup, Requests)} — لا يبدأ التطابق قبل تسجيلها."
					: $"Blood group not on file: {PageSay.En(noGroup, "request", "requests")} — the cross-match cannot start without it.");
			foreach (var st in new[] { HospitalTransfusionStatus.Incompatible, HospitalTransfusionStatus.Requested,
									   HospitalTransfusionStatus.CrossMatching, HospitalTransfusionStatus.Compatible })
			{
				int n = open.Count(r => r.Row.Status == st);
				if (n > 0) facts.Add(isAr
					? $"{StepText(st).Ar}: {PageSay.Ar(n, Requests)}."
					: $"{StepText(st).En}: {PageSay.En(n, "request", "requests")}.");
			}

			return new PageAnswer
			{
				Answered = true,
				Facts = facts,
				Spoken = open.Count == 0
					? AskText.Of("لا طلبات نقل دم مفتوحة.", "No open transfusion requests.")
					: AskText.Of($"مفتوح في بنك الدم: {PageSay.Ar(open.Count, Requests)}.",
						$"{PageSay.En(open.Count, "open request", "open requests")} in the blood bank."),
				Notes = AskText.Of(
					"نقل الدم نفسه يُسجَّل على السرير بمسح السوار والكيس — لا يُسجَّل من هنا.",
					"The transfusion itself is recorded at the bedside by scanning the wristband and the bag — not from here."),
				People = people,
			};
		}

		internal static string NameEn(HospitalBloodRequestRow r) =>
			string.IsNullOrWhiteSpace(r.PatientEn) ? r.Patient : r.PatientEn;

		internal static readonly PageSay.ArNoun Bags = new("لا أكياس", "كيس واحد", "كيسان", "أكياس", "كيسًا");
		internal static readonly PageSay.ArNoun Requests = new("لا طلبات", "طلب واحد", "طلبان", "طلبات", "طلبًا");
		internal static readonly PageSay.ArNoun Groups = new("لا فصائل", "فصيلة واحدة", "فصيلتان", "فصائل", "فصيلة");
	}
}
