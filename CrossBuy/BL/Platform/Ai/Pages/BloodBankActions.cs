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
	// THE BLOOD BANK'S ONE ACT — and the three it will not have.
	//
	// WHAT IS ABSENT, AND WHY EACH ONE IS ABSENT FOR A DIFFERENT REASON:
	//
	//   · MARKING A REQUEST COMPATIBLE. This is the cross-match result. Saying "compatible"
	//     reserves actual bags for an actual patient, and the only thing that makes it true is a
	//     test performed in the laboratory. A sentence cannot perform it. This is the single most
	//     dangerous button in the hospital and it belongs to the bench that did the work.
	//
	//   · MARKING IT INCOMPATIBLE. The mirror image: a result, not a decision, and it carries a
	//     reason that is a laboratory finding.
	//
	//   · ISSUING THE BAGS. Issue hands physical blood over and bills it. It follows the match and
	//     is done by the person handing the bag across the counter, against the bag in their hand.
	//
	// WHAT IS HERE is the one step in this queue that is nobody's laboratory result and everybody's
	// afternoon: WITHDRAWING a request that is no longer wanted — the patient was discharged,
	// transferred, or did not need it after all. It frees reserved bags back onto the shelf, which
	// is a real and time-sensitive thing, and it is the step most likely to be forgotten.
	//
	// It takes a reason because the service does, and because a request that vanished without one
	// leaves the bank unable to tell a cancelled transfusion from a lost one.
	// =================================================================================================
	public sealed class BloodCancelRequestAction : IPageAction
	{
		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public BloodCancelRequestAction(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => BloodBankPage.PageKey;
		/// ALSO ON THE WARD, because the ward is where the reason appears: the patient it was for
		/// has gone home, and the person who knows that is standing beside the empty bed.
		public IReadOnlyCollection<string> AlsoOn => new[] { WardPage.PageKey };
		public string Module => EntityRegistry.ScopeHospital;
		/// The service lets a cancellation through on `consult` — the clinical permission — where
		/// every other move on this queue needs the laboratory's.
		public string Action => HospitalActions.Consult;
		public string Key => "blood.cancel";

		/// <summary>WHAT THIS ACT ASKS TO HAVE READ: who it is about, and why it is being done.
		/// The reason matters as much as the name — it is written into a record and read later,
		/// and the subtractive reader below can only find one when the person left a dash or
		/// enough spare words after the name.</summary>
		public IReadOnlyList<PageField> Reads => PageSubject.PatientAndReason;


		public IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("من القائمة: المستشفى ← التشخيص ← «بنك الدم».",
				"From the menu: Hospital → Diagnostics → “Blood bank”."),
			AskText.Of("ابحث عن طلب النقل بالاسم أو برقم الطلب.",
				"Find the transfusion request by patient name or request number."),
			AskText.Of("اضغط «سحب الطلب» واكتب السبب. السحب بيبطّل الحجز على الوحدة فترجع متاحة لغيره.",
				"Press “Withdraw” and give the reason. Withdrawing releases the reserved unit so it is available for another patient."),
			AskText.Of("هذا للطلب الذي لم يُنقل بعد. أما الوحدة التي نُقلت فعلًا فلا تُسحب — فهي واقعة سريرية تُسجَّل في ملف المريض.",
				"This is for a request not yet transfused. A unit that has actually been given cannot be withdrawn — that is a clinical event recorded in the patient's file."),
		};
		public AskText Title => AskText.Of("سحب طلب نقل دم", "Withdraw a transfusion request");
		public AskText Example => AskText.Of(
			"اسحب طلب دم سالم — خرج من المستشفى", "Withdraw Salem's blood request — discharged");
		public IReadOnlyCollection<string> Keywords => new[]
		{
			"اسحب طلب الدم", "الغ طلب الدم", "مش محتاجين الدم", "لم يعد يحتاج", "استغنينا عن الدم",
			"withdraw blood request", "cancel transfusion", "cancel blood request", "no longer needed",
		};

		private static readonly AskText NoCompany = AskText.Of(
			"لا يوجد سياق شركة لهذا الطلب.", "No company context for this request.");
		private static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

		/// Issued blood cannot be withdrawn — it has left the bank and is in somebody's arm or bin.
		private static bool Eligible(HospitalBloodRequestRow r) =>
			r.Row.Status is HospitalTransfusionStatus.Requested or HospitalTransfusionStatus.CrossMatching
				or HospitalTransfusionStatus.Compatible or HospitalTransfusionStatus.Incompatible;

		/// <summary>Without a reading — exactly what this act did before the reader existed.</summary>
		public Task<PagePlan> PlanAsync(string question, AskScope scope, CancellationToken ct = default)
			=> PlanAsync(question, PageReading.Nothing, scope, ct);

		public async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);

			var now = DateTime.UtcNow;
			var (board, ready) = await BloodBankPage.Svc(_sp).BoardAsync(ctx, now, ct);
			if (!ready)
				return Blocked(AskText.Of("بنك الدم", "Blood bank"), AskText.Of(
					"وحدة بنك الدم غير مثبَّتة على قاعدة البيانات هذه.",
					"The blood bank module is not installed on this database."));

			var open = board.Requests.Where(Eligible).ToList();

			// A pressed choice carries #id. Two requests for one patient differ only by product and
			// time, so matching a pressed row by its words would reach both.
			var marked = System.Text.RegularExpressions.Regex.Match(question ?? "", @"#(\d{1,9})");
			if (marked.Success && int.TryParse(marked.Groups[1].Value, out var pressed))
			{
				var one = open.FirstOrDefault(r => r.Row.ID == pressed);
				if (one == null)
					return Blocked(AskText.Of("الطلب", "Request"), AskText.Of(
						"هذا الطلب لم يعد قابلًا للسحب.", "That request can no longer be withdrawn."), Offer(open, ""));
				// the reason still has to be there - a pressed row does not supply one
				var why = Reason(question, reading, one);
				if (string.IsNullOrWhiteSpace(why))
					return Blocked(AskText.Of("السبب", "Reason"), AskText.Of(
						"لماذا يُسحب الطلب؟ اكتب السبب بعد شَرطة في نفس الجملة.",
						"Why is it withdrawn? Say the reason after a dash in the same sentence."),
						null, PatientField(one), RequestField(one));
				return PlanFor(one, why);
			}

			reading ??= PageReading.Nothing;

			// A FILE NUMBER NAMES THE PATIENT OUTRIGHT, AND IS READ BEFORE ANY NAME. The board
			// prints it on every request card, so it is what a person has in front of them when
			// they type. Subject() below would drop the digits with the counts and the dates — see
			// PageSubject.Numbered for why this has to be read off the raw sentence instead.
			//
			// Taken only where ONE open request carries it: the same patient with two open requests
			// is not identified by their file number, and ByCode answers null there rather than
			// picking one, so the sentence falls through to the choice below as before.
			if (PageSubject.ByCode(question, open, r => r.Mrn) is HospitalBloodRequestRow byNumber)
			{
				var why = Reason(question, reading, byNumber);
				if (string.IsNullOrWhiteSpace(why))
					return Blocked(AskText.Of("السبب", "Reason"), AskText.Of(
						"لماذا يُسحب الطلب؟ اكتب السبب بعد شَرطة في نفس الجملة.",
						"Why is it withdrawn? Say the reason after a dash in the same sentence."),
						null, PatientField(byNumber), RequestField(byNumber));
				return PlanFor(byNumber, why);
			}

			var typed = Subject(question);

			if (typed.Length < 2)
				return open.Count == 0
					? Blocked(AskText.Of("الطلب", "Request"), AskText.Of(
						"لا توجد طلبات نقل دم مفتوحة.", "No open transfusion requests."))
					: Blocked(AskText.Of("الطلب", "Request"), AskText.Of("أي طلب تقصد؟", "Which request?"),
						Offer(open, question));

			var hits = open.Where(r => NameMatches(typed, r)).ToList();
			// Consulted only where subtraction found none or several — PageSubject.Narrow.
			hits = PageSubject.Narrow(hits, reading.Said(PageSubject.PatientKey), s => Subject(s),
				s => open.Where(r => NameMatches(s, r)).ToList());
			if (hits.Count == 0)
			{
				var elsewhere = board.Requests.Where(r => NameMatches(typed, r)).ToList();
				if (elsewhere.Count > 0)
					return Blocked(AskText.Of("الطلب", "Request"), AskText.Of(
						$"طلب «{typed}» حالته {BloodBankPage.StepText(elsewhere[0].Row.Status).Ar} ولا يُسحب.",
						$"“{typed}”'s request is {BloodBankPage.StepText(elsewhere[0].Row.Status).En} and cannot be withdrawn."));
				return Blocked(AskText.Of("الطلب", "Request"), AskText.Of(
					$"لم أجد طلب دم لـ«{typed}».", $"No blood request for “{typed}”."), Offer(open, question));
			}
			if (hits.Count > 1)
				return Blocked(AskText.Of("الطلب", "Request"), AskText.Of(
					$"أكثر من طلب يطابق «{typed}». اختر الطلب:",
					$"More than one request matches “{typed}”. Choose which:"), Offer(hits, question));

			var row = hits[0];
			var reason = Reason(question, reading, row);
			if (string.IsNullOrWhiteSpace(reason))
				return Blocked(AskText.Of("السبب", "Reason"), AskText.Of(
					"لماذا يُسحب الطلب؟ اكتب السبب في الجملة: «اسحب طلب دم سالم — خرج من المستشفى».",
					"Why is it withdrawn? Say the reason in the sentence: “Withdraw Salem's blood request — discharged”."),
					null, PatientField(row), RequestField(row));

			return PlanFor(row, reason);
		}

		private PagePlan PlanFor(HospitalBloodRequestRow row, string reason)
		{
			var fields = new List<PagePlanField>
			{
				PatientField(row), RequestField(row),
				new("reason", AskText.Of("السبب", "Reason"), reason),
			};
			// RESERVED BAGS GO BACK ON THE SHELF, and saying so is the point of confirming: those
			// bags are the thing somebody else may be waiting for.
			if (row.UnitNos.Count > 0)
				fields.Add(new PagePlanField("bags", AskText.Of("أكياس محجوزة", "Reserved bags"),
					string.Join("، ", row.UnitNos),
					Warning: AskText.Of(
						"هذه الأكياس محجوزة لهذا الطلب وستعود إلى الرف. تأكّد أن المريض فعلًا لم يعد يحتاجها.",
						"These bags are reserved for this request and will go back on the shelf. Be sure the patient truly no longer needs them.")));
			fields.Add(new PagePlanField("act", AskText.Of("ما سيُحفظ", "What will be saved"), IsAr
				? "يصبح الطلب ملغى بسببك ووقتك، وتعود أكياسه المحجوزة متاحة لغيره. لا يمكن التراجع — يُطلب من جديد."
				: "The request becomes Cancelled with your reason and the time, and its reserved bags become available again."
					+ " It cannot be undone — it is requested again instead."));

			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"سيُسحب طلب دم {row.Patient} ({row.Row.Product}، {PageSay.Ar(row.Row.Units, BloodBankPage.Bags)})، بسبب: {reason}.",
					$"{BloodBankPage.NameEn(row)}'s blood request ({row.Row.Product}, {PageSay.En(row.Row.Units, "bag", "bags")}) will be withdrawn, because: {reason}."),
				Fields = fields,
				Parameters = new Dictionary<string, string?>
				{
					["requestId"] = row.Row.ID.ToString(CultureInfo.InvariantCulture),
					["who"] = row.Patient,
					["reason"] = reason,
				},
			};
		}

		public async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");
			if (!int.TryParse(plan.Parameters.GetValueOrDefault("requestId"), out var id))
				return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			var who = plan.Parameters.GetValueOrDefault("who") ?? "";
			var reason = plan.Parameters.GetValueOrDefault("reason");
			var r = await BloodBankPage.Svc(_sp).MoveAsync(ctx, id, HospitalTransfusionStatus.Cancelled,
				reason, ctx.EmployeeId, DateTime.UtcNow, ct);
			return r.Ok
				? new PageDone(true, AskText.Of($"سُحب طلب دم {who}.", $"{who}'s blood request is withdrawn."),
					null, r.Id, "/Hospital/BloodBank")
				: new PageDone(false, AskText.Of($"لم يُسحب الطلب: {r.Error}", $"Not withdrawn: {r.Error}"), r.Error);
		}

		// ---- the usual machinery -----------------------------------------------------------------

		private string Subject(string question)
		{
			var drop = AskVocabulary.NotANameStems(AskVocabulary.BloodShelf, AskVocabulary.BloodRequests);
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

		private static bool NameMatches(string typed, HospitalBloodRequestRow r)
		{
			var want = typed.Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).Where(w => w.Length > 0).ToList();
			if (want.Count == 0) return false;
			var have = (ArabicText.Fold(r.Patient) + " " + ArabicText.Fold(r.PatientEn ?? ""))
				.Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).ToHashSet(StringComparer.Ordinal);
			return want.All(have.Contains);
		}

		/// The words after the dash or colon, verbatim — a reason is a record.
		/// <summary>The reason the sentence gave — the act's own reading first, as always.</summary>
		private string Reason(string question, PageReading? reading, HospitalBloodRequestRow row)
		{
			var mine = Reason(question, row);
			// Only where the act found none: a reason it already read is the person's own words
			// already, and there is nothing a second reader could improve about that.
			return mine.Length > 0 ? mine
				: PageSubject.Words((reading ?? PageReading.Nothing).Said(PageSubject.ReasonKey), 3) ?? "";
		}

		private string Reason(string question, HospitalBloodRequestRow row)
		{
			var text = (question ?? "").Trim();
			int cut = text.IndexOfAny(new[] { '—', '-', ':', '：', '؛' });
			if (cut >= 0 && cut + 1 < text.Length)
			{
				var tail = text[(cut + 1)..].Trim();
				if (tail.Length >= 3) return tail;
			}
			var drop = (ArabicText.Fold(row.Patient) + " " + ArabicText.Fold(row.PatientEn ?? ""))
				.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
			var kept = ArabicText.Words(Subject(question)).Where(w => !drop.Contains(w)).ToList();
			return kept.Count >= 2 ? string.Join(" ", kept) : "";
		}

		private IReadOnlyList<PageChoice> Offer(IEnumerable<HospitalBloodRequestRow> rows, string asked) =>
			rows.OrderBy(r => r.Row.RequestedAt).Take(12).Select(r => new PageChoice(
				Label: IsAr ? r.Patient : BloodBankPage.NameEn(r),
				Detail: r.Row.Product + " · "
					+ (IsAr ? PageSay.Ar(r.Row.Units, BloodBankPage.Bags) : PageSay.En(r.Row.Units, "bag", "bags"))
					+ " · " + (IsAr ? BloodBankPage.StepText(r.Row.Status).Ar : BloodBankPage.StepText(r.Row.Status).En),
				Photo: r.Photo ?? string.Empty,
				Question: (string.IsNullOrWhiteSpace(asked) ? Keywords.First() : asked.Trim())
					+ " #" + r.Row.ID.ToString(CultureInfo.InvariantCulture),
				Initials: HospitalUi.Initials(r.Patient))).ToList();

		private PagePlanField PatientField(HospitalBloodRequestRow r) => new(
			"patient", AskText.Of("المريض", "Patient"), IsAr ? r.Patient : BloodBankPage.NameEn(r),
			Photo: r.Photo ?? string.Empty,
			Detail: string.Join(" · ", new[] { r.Mrn, r.BloodGroup, r.Place }.Where(x => !string.IsNullOrWhiteSpace(x))),
			Initials: HospitalUi.Initials(r.Patient));

		private PagePlanField RequestField(HospitalBloodRequestRow r) => new(
			"request", AskText.Of("الطلب", "Request"),
			r.Row.Product + " · " + (IsAr ? PageSay.Ar(r.Row.Units, BloodBankPage.Bags) : PageSay.En(r.Row.Units, "bag", "bags")),
			Detail: IsAr ? BloodBankPage.StepText(r.Row.Status).Ar : BloodBankPage.StepText(r.Row.Status).En);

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
