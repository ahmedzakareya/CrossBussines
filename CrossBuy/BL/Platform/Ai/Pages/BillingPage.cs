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
	// THE BILLS, READ ALOUD — the fourth screen, and the first one where the answer is MONEY.
	//
	// WHY A SEPARATE PAGE AT ALL, when the hospital-wide assistant already covers every screen: the
	// cashier's two questions are "what is still owed" and "which of these can I close", and both
	// are sums over the list rather than a row in it. Nobody adds up a column by eye at a counter,
	// and nobody should have to.
	//
	// EVERY FIGURE IS SUMMED IN C#, NEVER BY THE MODEL. The standing rule on this layer — a 4B at
	// Q4 is unreliable at arithmetic over rows — matters more here than anywhere else: a model that
	// names the wrong longest wait is annoying, and a model that misreports what a patient owes is
	// a complaint at the desk and a loss in the ledger. The totals are computed, stated as
	// sentences, and the model's job is to read them back.
	//
	// THE CURRENCY IS CARRIED, NOT ASSUMED. A bill row brings its own currency (a bill priced on a
	// foreign list keeps it), so an amount is never printed bare — «١٢٠» with no unit beside it is
	// the kind of number that gets paid twice.
	// =================================================================================================
	public sealed class BillingPage : IPageAi
	{
		public const string PageKey = "hospital.billing";

		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public BillingPage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		/// The same gate as the screen: /Hospital/Bills opens on `read`. The stricter `bill`
		/// belongs on the acts, where the authority genuinely differs — taking money and closing
		/// a bill to the ledger are not the same thing as reading the list aloud.
		public string Action => HospitalActions.Read;
		public AskText Title => AskText.Of("الفواتير", "Bills");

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
		private static readonly Screen Me = Screen.At("Hospital", "Bills");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		/// What this screen is about, so a question that names no screen reaches the right one.
		/// The same concepts AnswerAsync tests below - declared once, read by both.
		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.BillsOpen, AskVocabulary.BillsSettled, AskVocabulary.FreeRevisit };   // sg112b: "why is the consultation free?" is billing's, not the consultations screen's

		/// sg112: why a consultation was charged at 0 - each free revisit names the paid bill it came from and the window.
		private async Task<PageAnswer> FreeRevisitAnswerAsync(CrossBuy.Models.Platform.BusinessContext ctx, string question, CancellationToken ct)
		{
			var billNo = System.Text.RegularExpressions.Regex.Match(question ?? "", @"BILL-\d+", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Value;
			var lines = await Svc(_sp).FreeRevisitsAsync(ctx, billNo.Length == 0 ? null : billNo.ToUpperInvariant(), 5, ct);
			if (lines.Count == 0)
				return new PageAnswer { Answered = true, Spoken = AskText.Of("لا توجد مراجعة مجانية على الفواتير" + (billNo.Length == 0 ? "." : " " + billNo.ToUpperInvariant() + "."),
					"No free revisit is on the bills" + (billNo.Length == 0 ? "." : " " + billNo.ToUpperInvariant() + ".")) };
			string Ar(HospitalFreeRevisitLine l) => $"{l.BillNo} ({l.Patient}): الكشف مجاني لأنه مراجعة خلال {l.WindowDays} يومًا من كشف مدفوع على {l.PaidBillNo}.";
			string En(HospitalFreeRevisitLine l) => $"{l.BillNo} ({(string.IsNullOrWhiteSpace(l.PatientEn) ? l.Patient : l.PatientEn)}): the consultation is free - a revisit within {l.WindowDays} days of a paid consultation on {l.PaidBillNo}.";
			bool ar = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			// sg113: and what the free revisits waived over the last 30 days - the register's own read, summed here, priced at
			// today's list price (a service keeps no price history), with its currency (never a bare number)
			var today = HospitalNursingService.UtcToWard(DateTime.UtcNow).Date;
			var (count, waived) = HospitalFreeRevisitRegister.Total(await HospitalFreeRevisitRegister.RowsAsync(
				_sp.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>(), ctx.CompanyId, today.AddDays(-29), today.AddDays(1), ct));
			var currency = await ActivatorUtilities.CreateInstance<HospitalFacilityService>(_sp).CurrencyAsync(ctx, ct);
			string amount = waived.ToString("0.###", CultureInfo.InvariantCulture) + (string.IsNullOrWhiteSpace(currency?.Code) ? "" : " " + currency!.Code);
			string total = ar ? $"آخر 30 يومًا — المراجعات المجانية: {count}، وقيمة كشوفها بسعر القائمة الحالي: {amount}."
				: $"Last 30 days — free revisits: {count}; their consultations at today's list price: {amount}.";
			return new PageAnswer
			{
				Answered = true,
				Spoken = AskText.Of(Ar(lines[0]), En(lines[0])),
				Facts = lines.Select(l => ar ? Ar(l) : En(l)).Append(total).ToList(),
			};
		}

		internal static HospitalBillingService Svc(IServiceProvider sp)
			=> ActivatorUtilities.CreateInstance<HospitalBillingService>(sp);

		/// <summary>An amount with its unit, never a bare number.</summary>
		internal static string Money(decimal v, HospitalPriceCurrency? c)
		{
			var n = v.ToString("0.###", CultureInfo.InvariantCulture);
			return string.IsNullOrWhiteSpace(c?.Code) ? n : n + " " + c!.Code;
		}

		/// What is still owed on a bill: what it came to, less what has been paid against it.
		internal static decimal Due(HospitalBillRow b) => b.Total - b.Paid;

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null)
				return PageReport.Refuse(AskRefusal.NoCompany,
					AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request."));

			var now = DateTime.UtcNow;
			var all = await Svc(_sp).BillsAsync(ctx, null, null, now, ct);
			var open = all.Where(b => b.Status == HospitalBillStatus.Open).ToList();
			var cur = all.Select(b => b.Currency).FirstOrDefault(c => c != null);

			decimal owed = open.Sum(Due);
			var settled = open.Where(b => Due(b) <= 0).ToList();           // paid in full, still open
			var owing = open.Where(b => Due(b) > 0).ToList();
			var inpatient = open.Count(b => b.Inpatient);
			var stale = open.Where(b => (now - DateTime.SpecifyKind(b.OpenedAt, DateTimeKind.Utc)).TotalDays >= 7).ToList();
			int closedToday = all.Count(b => b.Status == HospitalBillStatus.Closed
				&& (now - DateTime.SpecifyKind(b.OpenedAt, DateTimeKind.Utc)).TotalDays < 1);

			static string N(int v) => v.ToString(CultureInfo.InvariantCulture);

			var figures = new List<PageFigure>
			{
				new("open", AskText.Of("فواتير مفتوحة", "Open bills"), N(open.Count)),
				new("owed", AskText.Of("إجمالي المستحق", "Total outstanding"), Money(owed, cur), owed > 0),
				new("owing", AskText.Of("عليها مستحق", "With a balance"), N(owing.Count), owing.Count > 0),
				new("settled", AskText.Of("سُدِّدت ولم تُقفل", "Paid, not yet closed"), N(settled.Count), settled.Count > 0),
				new("inpatient", AskText.Of("فواتير تنويم مفتوحة", "Open inpatient bills"), N(inpatient)),
				new("stale", AskText.Of("مفتوحة أكثر من أسبوع", "Open over a week"), N(stale.Count), stale.Count > 0),
				new("closedToday", AskText.Of("أُقفلت اليوم", "Closed today"), N(closedToday)),
			};

			var findings = new List<PageFinding>();
			if (settled.Count > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"سُدِّدت بالكامل ولم تُقفل بعد: {PageSay.Ar(settled.Count, PageSay.Bills)} — إقفالها يُرحّلها للدفاتر.",
					$"Paid in full and still open: {PageSay.En(settled.Count, "bill", "bills")} — closing them posts them to the books.")));
			if (owing.Count > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"عليها مستحق: {PageSay.Ar(owing.Count, PageSay.Bills)}، مجموعه {Money(owed, cur)}.",
					$"Carrying a balance: {PageSay.En(owing.Count, "bill", "bills")}, totalling {Money(owed, cur)}.")));
			if (stale.Count > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"مفتوحة منذ أكثر من أسبوع: {PageSay.Ar(stale.Count, PageSay.Bills)}؛ أقدمها لـ{stale.OrderBy(b => b.OpenedAt).First().PatientName}.",
					$"Open over a week: {PageSay.En(stale.Count, "bill", "bills")}; the oldest is {NameEn(stale.OrderBy(b => b.OpenedAt).First())}'s.")));
			if (findings.Count == 0)
				findings.Add(new PageFinding(AskText.Of(
					"لا شيء معلّق: لا فاتورة مسدَّدة تنتظر الإقفال، ولا مستحق قائم.",
					"Nothing pending: no paid bill waiting to be closed, and nothing outstanding."), false));

			return new PageReport
			{
				Answered = true,
				Spoken = AskText.Of(
					$"مفتوحة: {PageSay.Ar(open.Count, PageSay.Bills)}، المستحق عليها {Money(owed, cur)}"
						+ (settled.Count > 0 ? $"، منها {PageSay.Ar(settled.Count, PageSay.Bills)} سُدِّدت وتنتظر الإقفال." : "."),
					$"{PageSay.En(open.Count, "open bill", "open bills")}, {Money(owed, cur)} outstanding"
						+ (settled.Count > 0 ? $", {settled.Count} of them paid and waiting to be closed." : ".")),
				Figures = figures,
				Findings = findings,
				AtUtc = now,
				Provenance = new AskProvenance
				{
					CompanyId = scope.CompanyId,
					Sources = new[] { "HospitalBills", "HospitalBillLines", "HospitalPayments" },
					Authority = EntityRegistry.ScopeHospital + ":" + HospitalActions.Read,
				},
			};
		}

		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			var said = ArabicLexicon.Said(question);
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return null;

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
						? AskText.Of("لا شيء معلّق الآن.", "Nothing pending right now.")
						: AskText.Of($"ما يحتاج انتباهك: {PageSay.Ar(needs.Count, PageSay.Things)}.",
							$"Needs your attention: {PageSay.En(needs.Count, "item", "items")}."),
					Facts = needs,
				};
			}

			// THE WORDS ARE CHECKED BEFORE THE DATABASE IS, and that ordering is not a micro-
			// optimisation. Since AnswerAnywhereAsync was added, a question asked on ANY screen is
			// offered to every registered page in turn — so a page that loads its rows first and
			// decides afterwards makes every unanswered question in the hospital pay for a full
			// read of the bills. Nothing is fetched until the sentence is about money.
			// sg112: «لماذا الكشف مجاني؟» - answered from the line: the paid bill it came from and the window. A bill number in
			// the question narrows it to that bill; otherwise the latest free revisits are told.
			if (AskVocabulary.Of(AskVocabulary.FreeRevisit).Any(p => ArabicLexicon.Weigh(said, p) > 0))
				return await FreeRevisitAnswerAsync(ctx, question, ct);

			bool asksBills = AskVocabulary.Of(AskVocabulary.BillsOpen).Any(p => ArabicLexicon.Weigh(said, p) > 0);
			bool wantsSettled = AskVocabulary.Of(AskVocabulary.BillsSettled).Any(p => ArabicLexicon.Weigh(said, p) > 0);
			if (!asksBills && !wantsSettled) return null;

			var all = await Svc(_sp).BillsAsync(ctx, null, null, DateTime.UtcNow, ct);

			// A PERSON NAMED ON THIS SCREEN MEANS THEIR BILL. «فاتورة سالم» is the cashier's most
			// common sentence and it is not the register's "who is سالم" — it is "what does this
			// one owe". Asked before the general list so the specific question wins. A BARE name
			// with no money word is deliberately NOT answered here: that is the reception desk's
			// question, and the desk answers it better.
			var who = Named(question, all);
			if (who.Count > 0) return Rows(who, Subject(question), true);

			// WHICH BILLS. «المسدَّدة» and «المستحقة» are two different piles and a cashier asking
			// for one does not want the other.
			var open = all.Where(b => b.Status == HospitalBillStatus.Open).ToList();
			var pile = wantsSettled ? open.Where(b => Due(b) <= 0).ToList() : open.Where(b => Due(b) > 0).ToList();
			if (pile.Count == 0 && !wantsSettled) pile = open;   // nothing owing: show what is open

			return Rows(pile, null, false, wantsSettled);
		}

		/// <summary>The bills whose patient the sentence names — never a search of the register.</summary>
		/// <remarks>
		/// Only rows this screen already holds are matched, so naming somebody with no bill finds
		/// nothing here and the question falls through to the layer that can answer it. Name-safe
		/// stems on both sides: the ordinary stem takes the first letter off «ليان» and makes it
		/// the same word as «بيان».
		/// </remarks>
		private List<HospitalBillRow> Named(string question, IReadOnlyList<HospitalBillRow> all)
		{
			// A PRINTED NUMBER IS MATCHED AGAINST THE WHOLE SENTENCE, not against what survives the
			// subtraction: «BILL-000015» folds to «bill 000015» and «bill» is itself a money word,
			// so by the time the subject is worked out the number has lost its first half.
			var byCode = all.Where(b => ArabicText.SaysCode(question, b.BillNo)
				|| ArabicText.SaysCode(question, b.Mrn)).ToList();
			if (byCode.Count > 0) return byCode;

			var typed = Subject(question);
			// A bare run of digits is never part of a name — and if it were a file number it was
			// matched above, with its letters still attached.
			var want = ArabicText.Words(typed).Where(w => !w.All(char.IsDigit))
				.Select(ArabicLexicon.NameSafeStem)
				.Where(w => w.Length > 0).ToList();
			if (want.Count == 0) return new List<HospitalBillRow>();
			return all.Where(b =>
			{
				var have = (ArabicText.Fold(b.PatientName) + " " + ArabicText.Fold(b.PatientNameEn ?? ""))
					.Split(' ', StringSplitOptions.RemoveEmptyEntries)
					.Select(ArabicLexicon.NameSafeStem).ToHashSet(StringComparer.Ordinal);
				return want.All(have.Contains);
			}).ToList();
		}

		/// What is left of the sentence once the words that are never a name are taken out.
		private static string Subject(string question)
		{
			var drop = AskVocabulary.NotANameStems(AskVocabulary.BillsOpen, AskVocabulary.BillsSettled);
			var kept = new List<string>();
			foreach (var raw in ArabicText.Fold(question ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
			{
				var stem = ArabicLexicon.NameSafeStem(raw);
				if (stem.Length == 0 || drop.Contains(stem)) continue;
				kept.Add(raw);
			}
			return string.Join(" ", kept).Trim();
		}

		private static string NameEn(HospitalBillRow b) =>
			string.IsNullOrWhiteSpace(b.PatientNameEn) ? b.PatientName : b.PatientNameEn;

		private static PageAnswer Rows(IReadOnlyList<HospitalBillRow> rows, string? typed, bool named, bool settled = false)
		{
			bool isAr = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			var cur = rows.Select(b => b.Currency).FirstOrDefault(c => c != null);
			decimal owed = rows.Sum(Due);

			var people = rows
				.OrderByDescending(Due)
				.ThenBy(b => b.OpenedAt)
				.Take(25)
				.Select(b => new PagePerson(
					Name: isAr ? b.PatientName : NameEn(b),
					Detail: string.Join(" · ", new[]
					{
						b.BillNo,
						b.Mrn,
						isAr ? $"الإجمالي {Money(b.Total, b.Currency)}" : $"total {Money(b.Total, b.Currency)}",
						Due(b) > 0
							? (isAr ? $"المستحق {Money(Due(b), b.Currency)}" : $"due {Money(Due(b), b.Currency)}")
							: (isAr ? "مسدَّدة" : "paid"),
						b.Status == HospitalBillStatus.Closed ? (isAr ? "مقفلة" : "closed") : null,
						b.Inpatient ? (isAr ? "تنويم" : "inpatient") : null,
					}.Where(x => !string.IsNullOrWhiteSpace(x))),
					Photo: b.PatientPhoto ?? string.Empty,
					Initials: HospitalUi.Initials(b.PatientName),
					Url: "/Hospital/Bill/" + b.Id.ToString(CultureInfo.InvariantCulture)))
				.ToList();

			// THE SUM IS STATED, NOT LEFT TO BE ADDED UP. The one line a cashier reads out loud.
			var facts = new List<string>();
			if (rows.Count > 1 && owed > 0)
				facts.Add(isAr
					? $"مجموع المستحق على هذه الفواتير: {Money(owed, cur)}."
					: $"Outstanding across these bills: {Money(owed, cur)}.");
			var biggest = rows.OrderByDescending(Due).FirstOrDefault();
			if (rows.Count > 1 && biggest != null && Due(biggest) > 0)
				facts.Add(isAr
					? $"أكبر مستحق: {biggest.PatientName} — {Money(Due(biggest), biggest.Currency)} على الفاتورة {biggest.BillNo}."
					: $"Largest balance: {NameEn(biggest)} — {Money(Due(biggest), biggest.Currency)} on bill {biggest.BillNo}.");

			// THE COUNT IS THE PILE'S, NOT THE PAGE'S. Only the first 25 rows are shown, and
			// saying "25 bills" above a total summed over 82 of them states something false about
			// money — the one subject on this screen where that is not survivable.
			int shown = people.Count, total = rows.Count;

			AskText spoken;
			if (total == 0)
				spoken = named
					? AskText.Of($"لا توجد فاتورة باسم «{typed}».", $"No bill is under “{typed}”.")
					: settled
						? AskText.Of("لا توجد فاتورة مسدَّدة تنتظر الإقفال.",
							"No paid bill is waiting to be closed.")
						: AskText.Of("لا توجد فواتير مطابقة.", "No bills match.");
			else if (named && total == 1)
			{
				var b = rows[0];
				spoken = Due(b) > 0
					? AskText.Of($"{b.PatientName} — الفاتورة {b.BillNo}، المستحق {Money(Due(b), b.Currency)} من إجمالي {Money(b.Total, b.Currency)}.",
						$"{NameEn(b)} — bill {b.BillNo}, {Money(Due(b), b.Currency)} due of {Money(b.Total, b.Currency)}.")
					: AskText.Of($"{b.PatientName} — الفاتورة {b.BillNo} مسدَّدة بالكامل ({Money(b.Total, b.Currency)}).",
						$"{NameEn(b)} — bill {b.BillNo} is paid in full ({Money(b.Total, b.Currency)}).");
			}
			else if (settled)
				spoken = AskText.Of($"تنتظر الإقفال: {PageSay.Ar(total, PageSay.Bills)} مسدَّدة.",
					$"Waiting to be closed: {PageSay.En(total, "paid bill", "paid bills")}.");
			else
				spoken = AskText.Of($"{PageSay.Ar(total, PageSay.Bills)}، المستحق عليها {Money(owed, cur)}.",
					$"{PageSay.En(total, "bill", "bills")}, {Money(owed, cur)} outstanding.");

			// AND IF THE LIST IS SHORTER THAN THE PILE, SAY SO. A reader who counts the rows and
			// gets a different number than the sentence stops trusting both.
			if (shown < total)
				facts.Add(isAr
					? $"معروض أمامك {PageSay.Ar(shown, PageSay.Bills)} منها، الأكبر مستحقًا أولًا."
					: $"{shown} of them are listed here, largest balance first.");

			return new PageAnswer
			{
				Answered = true,
				Spoken = spoken,
				Facts = facts,
				Notes = AskText.Of(
					"هذه أرصدة الفواتير. بنود كل فاتورة تُفتح من صفحتها.",
					"These are bill balances. Each bill's lines open from its own page."),
				People = people,
			};
		}
	}
}
