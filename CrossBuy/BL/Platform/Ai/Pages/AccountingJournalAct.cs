using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.Models.Context;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// THE JOURNAL ENTRIES SCREEN, read aloud — and a two-line entry, said instead of typed.
	//
	//   · «اعمل قيد يومية بـ 500 من الصندوق للبنك»  → Dr the bank 500 / Cr the cash 500.
	//   · "create a journal entry moving 500 from cash to bank"
	//
	// Found by the agent evaluation set (gap.staff-02/03): asked for, and the assistant could only refuse.
	//
	// THE SCREEN'S RULES, NOT A SOFTER COPY OF THEM (AccountingController.CreateJournal).
	//   · Authority: Accounting `post`, the [AccPerm("post")] on CreateJournal.
	//   · Writer: IJournalEntryService — CreateAndPostAsync, or CreateDraftAsync when the amount is at or
	//     above the company's approval threshold: exactly the controller's forced draft, which waits for
	//     the chief accountant (separation of duties). Said in the PLAN, so nobody is surprised by a draft.
	//   · Currency: none is chosen, so the service uses the functional currency — the screen's default.
	//
	// NARROWER THAN THE SCREEN, ON PURPOSE. One amount, one account debited, one credited — "from A to B".
	// A many-line entry, a cost centre or a project stays on the screen, where every line is visible.
	//   · An account that requires a cost centre is refused here, not left for the service to refuse.
	//   · A customer's or supplier's control account is refused: an amount posted there by hand is a
	//     balance no customer or supplier ledger explains. Money from a customer is a receipt; to a
	//     supplier, a payment — both acts exist.
	//
	// NOTHING ABOUT MONEY IS GUESSED. No amount, no plan. An account is taken only when exactly one
	// postable account fits the words; otherwise the person picks from the ones that do.
	// =================================================================================================
	public sealed class AccJournalsPage : IPageAi
	{
		public const string PageKey = "acc.journals";
		private readonly IServiceProvider _sp;
		public AccJournalsPage(IServiceProvider sp) => _sp = sp ?? throw new ArgumentNullException(nameof(sp));

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeAccounting;
		/// Accounting `read` — open to every employee of a configured company, as the screen is.
		public string Action => "read";
		public AskText Title => AskText.Of("قيود اليومية", "Journal entries");
		private static Screen Me => Screen.At("Accounting", "Journals");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		private static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		private static string N(int v) => v.ToString(CultureInfo.InvariantCulture);
		private static string Money(decimal v) => v.ToString("#,0.###", CultureInfo.InvariantCulture);

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var since = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
			var db = _sp.GetRequiredService<CrossDbContext>();
			var rows = await db.JournalEntries.AsNoTracking()
				.Where(j => j.CompanyID == scope.CompanyId && j.EntryDate >= since)
				.OrderByDescending(j => j.EntryDate).ThenByDescending(j => j.ID)
				.Select(j => new { j.ID, j.EntryNo, j.EntryDate, j.Status, j.Description, j.DescriptionEn, Total = j.Lines.Sum(l => l.Debit) })
				.ToListAsync(ct);

			int posted = rows.Count(r => r.Status == "Posted"), waiting = rows.Count(r => r.Status is "Draft" or "Submitted"),
				reversed = rows.Count(r => r.Status == "Reversed");
			return new PageReport
			{
				Answered = true,
				Spoken = rows.Count == 0
					? AskText.Of("لا قيود يومية هذا الشهر بعد.", "No journal entries this month yet.")
					// Every status is counted, so the parts add up to the whole: a reversed entry is neither.
					: AskText.Of($"قيود هذا الشهر: {N(rows.Count)}؛ مُرحَّلة {N(posted)}، ومعكوسة {N(reversed)}، ومسودات بانتظار الترحيل {N(waiting)}.",
						$"{N(rows.Count)} journal entr(ies) this month: {N(posted)} posted, {N(reversed)} reversed, {N(waiting)} drafts awaiting posting."),
				Figures = new List<PageFigure>
				{
					new("count", AskText.Of("قيود هذا الشهر", "Entries this month"), N(rows.Count)),
					new("posted", AskText.Of("المُرحَّلة", "Posted"), N(posted)),
					new("reversed", AskText.Of("المعكوسة", "Reversed"), N(reversed)),
					new("waiting", AskText.Of("مسودات بانتظار الترحيل", "Drafts awaiting posting"), N(waiting)),
				},
				Findings = rows.Take(5).Select(r =>
				{
					var no = r.EntryNo ?? (IsAr ? "مسودة" : "Draft");
					var what = IsAr ? (r.Description ?? r.DescriptionEn ?? "") : DisplayName.Or(r.DescriptionEn, r.Description ?? "");
					return new PageFinding(AskText.Of(
						$"⁦{no}⁩ — {what} — ⁦{Money(r.Total)}⁩ (⁦{r.EntryDate:yyyy-MM-dd}⁩)",
						$"{no} — {what} — {Money(r.Total)} ({r.EntryDate:yyyy-MM-dd})"));
				}).ToList(),
			};
		}

		// ---- «ليه مش قادر أعكس القيد JV-2026-004056» --------------------------------------------------------
		// The journal screen refuses a manual reversal of an entry a source document made (ManualReversalGuard):
		// cancelling the DOCUMENT reverses the entry and closes the document together. The answer applies that same
		// rule to the entry named, and points at the document's own screen. Read-only: nothing is reversed here.
		public static readonly IReadOnlyDictionary<string, (string Controller, string Action, string Ar, string En)> DocScreens = new Dictionary<string, (string Controller, string Action, string Ar, string En)>(StringComparer.Ordinal)
		{
			["Receipt"] = ("Accounting", "Receipts", "سند القبض", "receipt"),
			["Payment"] = ("Accounting", "Payments", "سند الدفع", "payment"),
			["SalesInvoice"] = ("Accounting", "SalesInvoices", "فاتورة المبيعات", "sales invoice"),
			["PurchaseInvoice"] = ("Accounting", "PurchaseInvoices", "فاتورة المشتريات", "purchase invoice"),
			["SalesReturn"] = ("Accounting", "SalesReturns", "مرتجع المبيعات", "sales return"),
			["PurchaseReturn"] = ("Accounting", "PurchaseReturns", "مرتجع المشتريات", "purchase return"),
		};

		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			var words = ArabicText.Words(question);
			if (!AccSay.Has(words, "عكس", "اعكس", "يعكس", "العكس", "reverse", "revers"))
				return await AngleAsync(question, scope, ct);
			var db = _sp.GetRequiredService<CrossDbContext>();
			bool ar = IsAr;

			// the entry named by its number, matched as a printed code (JV-2026-004056 = jv 2026 004056 = JV2026004056)
			var named = new List<(int ID, string No, string Status, string? SourceType, int? SourceId, int? ReversedBy)>();
			foreach (var t in question.Split(new[] { ' ', '،', ',', '؟', '?', '«', '»' }, StringSplitOptions.RemoveEmptyEntries).Where(t => t.Any(char.IsDigit)))
			{
				var code = ArabicText.Code(t);
				var tail = new string(t.Reverse().TakeWhile(char.IsDigit).Reverse().ToArray());
				if (tail.Length == 0) continue;
				var hits = (await db.JournalEntries.AsNoTracking()
						.Where(j => j.CompanyID == scope.CompanyId && j.EntryNo != null && j.EntryNo.EndsWith(tail))
						.Select(j => new { j.ID, j.EntryNo, j.Status, j.SourceType, j.SourceId, j.ReversedByEntryId }).Take(50).ToListAsync(ct))
					.Where(j => ArabicText.Code(j.EntryNo) == code).ToList();
				if (hits.Count == 1) { var h = hits[0]; named.Add((h.ID, h.EntryNo!, h.Status, h.SourceType, h.SourceId, h.ReversedByEntryId)); break; }
			}

			var rule = AccSay.Res(_sp, ManualReversalGuard.RefusalKey);
			if (named.Count == 0)
				return new PageAnswer
				{
					Answered = true,
					Spoken = AskText.Of("زر عكس القيد هنا للقيود اليدوية فقط. القيد الذي أنشأه مستند (سند قبض أو دفع، فاتورة، مرتجع، حركة مخزون…) يُلغى من شاشة المستند نفسه: الإلغاء هناك يعكس القيد ويغلق المستند معًا. اذكر رقم القيد لأقول لك أي مستند أنشأه.",
						"The Reverse button here is for hand-written entries only. An entry a document made (a receipt or payment, an invoice, a return, a stock movement…) is cancelled from that document's own screen: the cancel there reverses the entry and closes the document together. Name the entry number and I will say which document made it."),
					Notes = rule,
				};

			var e = named[0];
			if (e.Status == "Reversed")
			{
				var by = e.ReversedBy is int rid ? await db.JournalEntries.AsNoTracking().Where(j => j.ID == rid).Select(j => j.EntryNo).FirstOrDefaultAsync(ct) : null;
				return AccSay.Say(AskText.Of($"القيد ⁦{e.No}⁩ معكوس بالفعل{(by != null ? $" بالقيد ⁦{by}⁩" : "")}، والقيد لا يُعكس مرتين.",
					$"Entry {e.No} is already reversed{(by != null ? $" by {by}" : "")}; an entry is not reversed twice."));
			}
			if (e.Status != "Posted")
				return AccSay.Say(AskText.Of($"القيد ⁦{e.No}⁩ ليس مُرحَّلًا (حالته: {e.Status})، والعكس للقيود المرحّلة فقط. المسودة تُعدَّل أو تُحذف بدل أن تُعكس.",
					$"Entry {e.No} is not posted (status: {e.Status}); only a posted entry is reversed. A draft is edited or deleted instead."));
			if (!ManualReversalGuard.IsDocumentOwned(e.SourceType, e.SourceId))
				return AccSay.Say(AskText.Of($"القيد ⁦{e.No}⁩ قيد يدوي، فيُعكس من هنا بزر «عكس القيد». إن رُفض فالسبب صلاحية الترحيل أو حد الاعتماد، والرسالة تظهر أعلى الشاشة.",
					$"Entry {e.No} is a hand-written entry, so it is reversed here with the Reverse button. If that is refused, the reason is the posting right or the approval threshold, shown at the top of the screen."));

			if (e.SourceType == "Reversal")
				return AccSay.Say(AskText.Of($"القيد ⁦{e.No}⁩ هو نفسه قيد عكس لقيد آخر، ولا يُعكس من هنا.", $"Entry {e.No} is itself the reversal of another entry, and is not reversed from here."));

			if (e.SourceType != null && DocScreens.TryGetValue(e.SourceType, out var doc))
			{
				var where = Screen.At(doc.Controller, doc.Action).Where;
				return new PageAnswer
				{
					Answered = true,
					Spoken = AskText.Of($"القيد ⁦{e.No}⁩ أنشأه {doc.Ar} رقم ⁦{e.SourceId}⁩، فلا يُعكس من هنا. ألغِ {doc.Ar} من شاشته ({where.Ar}): الإلغاء يعكس القيد ويغلق المستند معًا، ولو عُكس القيد وحده لبقي المستند مفتوحًا.",
						$"Entry {e.No} was made by {doc.En} #{e.SourceId}, so it is not reversed here. Cancel the {doc.En} from its own screen ({where.En}): that reverses the entry and closes the document together; reversing the entry alone would leave the document open."),
				};
			}
			return new PageAnswer
			{
				Answered = true,
				Spoken = AskText.Of($"القيد ⁦{e.No}⁩ أنشأه مستند من نوع «{e.SourceType}»، فلا يُعكس من هنا. ألغِ المستند من شاشته: الإلغاء يعكس القيد ويغلق المستند معًا.",
					$"Entry {e.No} was made by a «{e.SourceType}» document, so it is not reversed here. Cancel that document from its own screen: that reverses the entry and closes the document together."),
			};
		}

		// ---- the question's own angle (live eval 2026-12-30) -------------------------------------------------
		// «ما القيود اليومية غير المرحلة؟», «فيه قيود لسه مسودة؟» → the drafts, of any date (a draft from last month
		// still waits); «ما آخر قيد يومية رُحِّل؟» → the latest posted entry; «كم قيد سُجّل الأسبوع الماضي؟» → that
		// period. Anything else returns null and the month's report answers, as before.
		private async Task<PageAnswer?> AngleAsync(string question, AskScope scope, CancellationToken ct)
		{
			// resolved only once a branch reads: a question that claims nothing never touches the database
			CrossDbContext Db() => _sp.GetRequiredService<CrossDbContext>();
			bool ar = IsAr;
			string No(string? no) => no ?? (ar ? "مسودة" : "Draft");
			string What(string? a, string? e) => ar ? (a ?? e ?? "") : DisplayName.Or(e, a ?? "");

			if (PageText.Has(question, "غير المرحل", "غير مرحل", "لم ترحل", "لم يرحل", "ما اترحل", "مارحلت", "مسود", "unposted", "not posted", "draft", "awaiting posting"))
			{
				var drafts = await Db().JournalEntries.AsNoTracking()
					.Where(j => j.CompanyID == scope.CompanyId && (j.Status == "Draft" || j.Status == "Submitted"))
					.OrderByDescending(j => j.EntryDate).ThenByDescending(j => j.ID)
					.Select(j => new { j.EntryNo, j.EntryDate, j.Description, j.DescriptionEn, Total = j.Lines.Sum(l => l.Debit) })
					.Take(50).ToListAsync(ct);
				if (drafts.Count == 0)
					return AccSay.Say(AskText.Of("لا توجد قيود يومية غير مرحّلة؛ كل القيود مرحّلة أو معكوسة.", "There are no unposted journal entries; every entry is posted or reversed."));
				var lines = string.Join("\n", drafts.Take(6).Select(d => ar
						? $"⁦{No(d.EntryNo)}⁩ — {What(d.Description, d.DescriptionEn)} — ⁦{Money(d.Total)}⁩ (⁦{d.EntryDate:yyyy-MM-dd}⁩)"
						: $"{No(d.EntryNo)} — {What(d.Description, d.DescriptionEn)} — {Money(d.Total)} ({d.EntryDate:yyyy-MM-dd})"));
				var oldest = drafts.Min(d => d.EntryDate);
				return new PageAnswer
				{
					Answered = true,
					Spoken = AskText.Of($"قيود غير مرحّلة: {N(drafts.Count)}{(drafts.Count == 50 ? " أو أكثر" : "")}، أقدمها بتاريخ ⁦{oldest:yyyy-MM-dd}⁩.",
						$"{N(drafts.Count)}{(drafts.Count == 50 ? " or more" : "")} unposted journal entr(ies); the oldest is dated {oldest:yyyy-MM-dd}."),
					Notes = AskText.Of(lines, lines),
				};
			}

			if (PageText.Has(question, "اخر قيد", "آخر قيد", "احدث قيد", "أحدث قيد", "last journal", "latest journal", "last entry", "latest entry", "last posted", "latest posted"))
			{
				var last = await Db().JournalEntries.AsNoTracking()
					.Where(j => j.CompanyID == scope.CompanyId && j.Status == "Posted")
					.OrderByDescending(j => j.EntryDate).ThenByDescending(j => j.ID)
					.Select(j => new { j.EntryNo, j.EntryDate, j.Description, j.DescriptionEn, Total = j.Lines.Sum(l => l.Debit) })
					.FirstOrDefaultAsync(ct);
				if (last == null)
					return AccSay.Say(AskText.Of("لا يوجد قيد مرحّل بعد.", "No journal entry is posted yet."));
				return AccSay.Say(AskText.Of($"آخر قيد مرحّل: ⁦{No(last.EntryNo)}⁩ بتاريخ ⁦{last.EntryDate:yyyy-MM-dd}⁩ — {What(last.Description, last.DescriptionEn)} — بمبلغ ⁦{Money(last.Total)}⁩.",
					$"The latest posted entry: {No(last.EntryNo)} dated {last.EntryDate:yyyy-MM-dd} — {What(last.Description, last.DescriptionEn)} — for {Money(last.Total)}."));
			}

			// a period answers only when the sentence names entries (a period alone claims nothing — b406f7f5)
			if (!PageText.Has(question, "قيد", "قيود", "journal", "entries", "entry")) return null;
			var period = AskPeriod.Read(question, DateTime.Today);
			if (period == null) return null;
			DateTime start = period.From, until = period.Until;
			var rows = await Db().JournalEntries.AsNoTracking()
				.Where(j => j.CompanyID == scope.CompanyId && j.EntryDate >= start && j.EntryDate < until)
				.Select(j => j.Status).ToListAsync(ct);
			if (rows.Count == 0)
				return AccSay.Say(AskText.Of($"لا توجد قيود يومية خلال {period.Label.Ar}.", $"No journal entries for {period.Label.En}."));
			int posted = rows.Count(r => r == "Posted"), waiting = rows.Count(r => r is "Draft" or "Submitted"), reversed = rows.Count(r => r == "Reversed");
			return AccSay.Say(AskText.Of($"قيود {period.Label.Ar}: {N(rows.Count)}؛ مُرحَّلة {N(posted)}، ومعكوسة {N(reversed)}، ومسودات بانتظار الترحيل {N(waiting)}.",
				$"{N(rows.Count)} journal entr(ies) for {period.Label.En}: {N(posted)} posted, {N(reversed)} reversed, {N(waiting)} drafts awaiting posting."));
		}
	}

	// «اعمل قيد يومية بـ 500 من الصندوق للبنك»
	public sealed class AccJournalAction : IPageAction, IPageMoneyAct
	{
		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public AccJournalAction(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => AccJournalsPage.PageKey;
		public IReadOnlyCollection<string> AlsoOn => new[] { AccReceiptsPage.PageKey, AccPaymentsPage.PageKey };
		public string Module => EntityRegistry.ScopeAccounting;
		/// The [AccPerm("post")] on CreateJournal.
		public string Action => "post";
		public string Key => "acc.journal";
		/// A posted entry is corrected by its reversal; a draft is edited or deleted on the screen.
		public PageUndo Undo => PageUndo.Correctable;
		public AskText Title => AskText.Of("قيد يومية بين حسابين", "Journal entry between two accounts");
		public AskText Example => AskText.Of("اعمل قيد يومية بـ 500 من الصندوق للبنك", "Create a journal entry moving 500 from cash to bank");

		/// <summary>EVERY PHRASE NAMES THE ENTRY ITSELF — «قيد يومية», "journal entry".</summary>
		/// <remarks>
		/// «قيد» alone is also «قيد الانتظار» (pending) and «مقيد» (registered); «حوّل من … إلى» is also a
		/// stock transfer between warehouses. The matcher weighs words as a set, so only a phrase that
		/// carries the word for a journal entry is safe.
		/// </remarks>
		/// The two accounts, for when «من» / «إلى» did not pin them. PageSubject.Narrow's rule: the reading only
		/// turns none or several matches into one, and is matched exactly like the words the act read itself.
		public IReadOnlyList<PageField> Reads => new[] { FromAccount, ToAccount };
		public const string FromKey = "from_account";
		public const string ToKey = "to_account";
		private static readonly PageField FromAccount = new(
			FromKey,
			AskText.Of("من حساب", "From account"),
			AskText.Of(
				"الحساب الدائن: الذي يخرج منه المبلغ، باسمه أو برقمه كما كتبه الشخص. ليس المبلغ ولا الحساب الآخر.",
				"The account the money comes FROM (credited), by name or code exactly as written. Not the amount, not the other "
				+ "account. Example: in «قيد 500 من الصندوق إلى مصروف الكهرباء» it is «الصندوق»."));
		private static readonly PageField ToAccount = new(
			ToKey,
			AskText.Of("إلى حساب", "To account"),
			AskText.Of(
				"الحساب المدين: الذي يذهب إليه المبلغ، باسمه أو برقمه كما كتبه الشخص. ليس المبلغ ولا الحساب الآخر.",
				"The account the money goes TO (debited), by name or code exactly as written. Not the amount, not the other "
				+ "account. Example: in «قيد 500 من الصندوق إلى مصروف الكهرباء» it is «مصروف الكهرباء»."));

		public IReadOnlyCollection<string> Keywords => new[]
		{
			"قيد يومية", "قيد يوميه", "قيد محاسبي", "قيد تسوية", "قيد تسويه", "اعمل قيد", "سجل قيد", "رحل قيد", "قيد من",
			"journal entry", "journal voucher", "manual journal", "post a journal",
		};

		public IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("اضغط «قيد جديد».", "Press “New Entry”."),
			AskText.Of("اكتب التاريخ والبيان، ثم سطرًا مدينًا وسطرًا دائنًا بالمبلغ نفسه.", "Enter the date and description, then a debit line and a credit line for the same amount."),
			AskText.Of("اضغط «ترحيل» — فوق حد الاعتماد يُحفظ مسودة بانتظار رئيس الحسابات.", "Press “Post” — above the approval threshold it is saved as a draft for the chief accountant."),
		};

		private static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		private static string Money(decimal v) => v.ToString("#,0.###", CultureInfo.InvariantCulture);
		private static string Shown(AccountNode a) => a.Code + " — " + (IsAr ? a.Name : DisplayName.Or(a.NameEn, a.Name));

		private static readonly AskText FFrom = AskText.Of("من حساب (دائن)", "From account (credit)");
		private static readonly AskText FTo = AskText.Of("إلى حساب (مدين)", "To account (debit)");
		private static readonly AskText FAmount = AskText.Of("المبلغ", "Amount");
		private static readonly AskText FDate = AskText.Of("التاريخ", "Date");
		private static readonly AskText FHow = AskText.Of("الحالة بعد الحفظ", "After saving");
		private static readonly AskText NoCompany = AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request.");

		public Task<PagePlan> PlanAsync(string question, AskScope scope, CancellationToken ct = default)
			=> PlanAsync(question, PageReading.Nothing, scope, ct);

		// ---- reading the sentence ----------------------------------------------------------------------

		/// A pressed choice carries `_12` (the account credited) or `__7` (the account debited) — the
		/// money acts' own convention: underscores, so the amount reader never takes an id for money.
		private static int? Pressed(string q, bool to)
		{
			var m = Regex.Match(q, to ? @"(?<!_)__(\d{1,9})\b" : @"(?<!_)_(\d{1,9})\b");
			return m.Success && int.TryParse(m.Groups[1].Value, out var id) ? id : null;
		}

		private static readonly Regex TokenRx = new(@"_+\d+\b", RegexOptions.CultureInvariant);

		/// <summary>The words said for the account credited ("from") and the one debited ("to").</summary>
		/// <remarks>«من الصندوق للبنك», «من الصندوق إلى البنك», «من الخزينة لحساب البنك», "from cash to bank".
		/// «للبنك» is the article with the preposition «ل» before it; a bare «ل» after a «من» side is a
		/// «to» too. Exposed for the tests.</remarks>
		public static (List<string> From, List<string> To) Sides(string? question)
		{
			var from = new List<string>(); var to = new List<string>();
			List<string>? side = null;
			var words = TokenRx.Replace(ArabicText.Fold(question ?? "").ToLowerInvariant(), " ")
				.Split(new[] { ' ', '،', ',', '.', '؟', '?', '!', ':', '«', '»', '"' }, StringSplitOptions.RemoveEmptyEntries);
			foreach (var raw in words)
			{
				var w = raw.Replace("ـ", "");
				if (w is "من" or "from") { side = from; continue; }
				if (w is "الى" or "الي" or "إلى" or "إلي" or "to" or "into" or "ل" or "لل") { side = to; continue; }
				if (w.StartsWith("لل", StringComparison.Ordinal) && w.Length > 3) { side = to; side.Add("ال" + w[2..]); continue; }
				if (w.StartsWith("ل", StringComparison.Ordinal) && w.Length > 2 && ReferenceEquals(side, from) && from.Count > 0)
				{ side = to; side.Add(w[1..]); continue; }
				side?.Add(w);
			}
			return (from, to);
		}

		private static readonly HashSet<string> Filler = new(new[]
		{
			"حساب", "الحساب", "account", "the", "a", "an", "my", "our", "بمبلغ", "مبلغ", "قيد", "يوميه", "يومية",
			"دينار", "جنيه", "ريال", "درهم", "و", "and", "بتاريخ", "اليوم", "today", "please", "لو", "سمحت", "من", "فضلك",
		}.SelectMany(w => ArabicLexicon.NameSafeStems(ArabicText.Fold(w))), StringComparer.Ordinal);

		/// The words that name an account: digits and filler out. A code is kept as a code.
		private static List<string> Naming(IEnumerable<string> words) =>
			words.Select(w => w.Trim()).Where(w => w.Length > 1)
				.Where(w => w.All(char.IsDigit) || (!w.Any(char.IsDigit) && !Filler.Contains(ArabicLexicon.NameSafeStem(w))))
				.ToList();

		/// Cash words and bank words mean the same account kind in either language. NOT «نقدية»: it is an
		/// adjective inside expense names («عجز/زيادة نقدية الدرج», «بدل إجازات (صرف نقدي)»), and with it
		/// «الصندوق» offered both expenses beside the drawers — seen live the first time this ran.
		private static readonly string[][] Kinds =
		{
			new[] { "صندوق", "خزينه", "خزنه", "كاش", "cash", "till" },
			new[] { "بنك", "bank" },
		};

		private static HashSet<string> Stems(AccountNode a)
		{
			var have = ArabicLexicon.NameSafeStems(ArabicText.Fold(a.Name + " " + a.NameEn).ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
			// Only money HELD is cash or bank: an asset. «Cash over/short» says cash and is an expense.
			if (a.TypeCode != "ASSET") return have;
			foreach (var kind in Kinds)
			{
				var stems = kind.Select(k => ArabicLexicon.NameSafeStem(k)).ToArray();
				if (stems.Any(have.Contains)) foreach (var s in stems) have.Add(s);
			}
			return have;
		}

		/// <summary>The postable accounts the words name: a code exactly, or every word in the account's name.</summary>
		public static List<AccountNode> Matching(IReadOnlyList<string> words, IReadOnlyList<AccountNode> accounts)
		{
			var code = words.FirstOrDefault(w => w.All(char.IsDigit));
			if (code != null) return accounts.Where(a => a.Code == code).ToList();
			var want = words.Select(ArabicLexicon.NameSafeStem).Where(s => s.Length > 0).ToList();
			if (want.Count == 0) return new List<AccountNode>();
			// The account's OWN words first: «الخزينة» is the one account called that, not every cash
			// drawer. Only when its own words name none or several does the kind widen the list —
			// «الصندوق» then offers every cash account, and the person picks.
			var literal = accounts.Where(a =>
			{
				var own = ArabicLexicon.NameSafeStems(ArabicText.Fold(a.Name + " " + a.NameEn).ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
				return want.All(own.Contains);
			}).ToList();
			if (literal.Count == 1) return literal;
			return accounts.Where(a => { var have = Stems(a); return want.All(have.Contains); }).ToList();
		}

		private PagePlan Blocked(AskText label, AskText problem, IReadOnlyList<PageChoice>? choices = null, params PagePlanField[] before)
			=> new()
			{
				Page = Page,
				Fields = before.Append(new PagePlanField("blocked", label, null, problem)).ToList(),
				Choices = choices ?? Array.Empty<PageChoice>(),
			};

		private async Task<HashSet<int>> ControlAccountsAsync(int companyId, CancellationToken ct)
		{
			var db = _sp.GetRequiredService<CrossDbContext>();
			var c = await db.Customers.AsNoTracking().Where(x => x.CompanyID == companyId).Select(x => x.ControlAccountId).Distinct().ToListAsync(ct);
			var v = await db.Vendors.AsNoTracking().Where(x => x.CompanyID == companyId).Select(x => x.ControlAccountId).Distinct().ToListAsync(ct);
			return c.Concat(v).Select(x => (int)x).ToHashSet();
		}

		/// <summary>Null when the account may carry this entry; otherwise why not.</summary>
		private static AskText? Unfit(AccountNode a, HashSet<int> control)
		{
			if (control.Contains(a.Id))
				return AskText.Of($"الحساب {a.Code} حساب رقابة لعملاء أو موردين؛ ما يُقبض من عميل يُسجَّل سند قبض، وما يُدفع لمورد سند دفع.",
					$"Account {a.Code} is a customer or supplier control account; money from a customer is a receipt, money to a supplier a payment.");
			if (a.RequireCostCenter)
				return AskText.Of($"الحساب {a.Code} يتطلب مركز تكلفة — سجّل هذا القيد من شاشة القيود حيث يُختار مركز التكلفة.",
					$"Account {a.Code} requires a cost centre — record this entry on the journal screen, where the cost centre is chosen.");
			return null;
		}

		// ---- the plan ----------------------------------------------------------------------------------

		public async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);
			var q = question ?? "";
			var keep = new List<PagePlanField>();

			var accounts = (await _sp.GetRequiredService<IChartOfAccountsService>().GetFlatAsync(scope.CompanyId, postableOnly: true))
				.Where(a => a.IsActive).ToList();
			var control = await ControlAccountsAsync(scope.CompanyId, ct);
			var (fromWords, toWords) = Sides(q);
			fromWords = Naming(fromWords); toWords = Naming(toWords);
			var codes = accounts.Select(a => a.Code).ToHashSet(StringComparer.Ordinal);

			// ---- HOW MUCH — an account code said in the sentence is not money ----
			var forMoney = string.Join(' ', TokenRx.Replace(q, " ").Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Where(w => !codes.Contains(w.Trim())));
			if (BillingActionBase.AmountIn(forMoney) is not decimal amt || amt <= 0)
				return Blocked(FAmount, AskText.Of("كم مبلغ القيد؟ اذكره في الجملة.", "How much is the entry? Say the amount in the sentence."));

			// ---- FROM (credit) and TO (debit) ----
			async Task<(AccountNode? pick, PagePlan? stop)> ResolveAsync(bool to, List<string> words, AskText label)
			{
				if (Pressed(q, to) is int id && accounts.FirstOrDefault(a => a.Id == id) is AccountNode pressed) return (pressed, null);
				var named = (reading ?? PageReading.Nothing).Said(to ? ToKey : FromKey);
				List<string> WordsOf(string f) => Naming(TokenRx.Replace(ArabicText.Fold(f).ToLowerInvariant(), " ").Split(' ', StringSplitOptions.RemoveEmptyEntries));
				if (words.Count == 0 && PageSubject.Words(named) is string only) words = WordsOf(only);
				if (words.Count == 0)
					return (null, Blocked(label, to
						? AskText.Of("إلى أي حساب؟ اذكره بعد «إلى» أو «لـ»، بالاسم أو بالرقم.", "To which account? Name it after “to”, by name or code.")
						: AskText.Of("من أي حساب؟ اذكره بعد «من»، بالاسم أو بالرقم.", "From which account? Name it after “from”, by name or code."),
						null, keep.ToArray()));
				var hits = PageSubject.Narrow(Matching(words, accounts), named, f => f, f => Matching(WordsOf(f), accounts));
				var said = string.Join(' ', words);
				if (hits.Count == 0)
					return (null, Blocked(label, AskText.Of($"لا يوجد حساب قابل للترحيل يطابق «{said}».", $"No postable account matches “{said}”."), null, keep.ToArray()));
				if (hits.Count > 1)
					return (null, Blocked(label, AskText.Of($"أكثر من حساب يطابق «{said}». اختر:", $"More than one account matches “{said}”. Choose:"),
						hits.Take(12).Select(a => new PageChoice(Shown(a), null, null,
							q.Trim() + (to ? " __" : " _") + a.Id.ToString(CultureInfo.InvariantCulture))).ToList(), keep.ToArray()));
				await Task.CompletedTask;
				return (hits[0], null);
			}

			keep.Add(new PagePlanField("amount", FAmount, Money(amt)));
			var (cr, stop1) = await ResolveAsync(false, fromWords, FFrom);
			if (stop1 != null) return stop1;
			if (Unfit(cr!, control) is AskText why1) return Blocked(FFrom, why1, null, keep.ToArray());
			keep.Add(new PagePlanField("from", FFrom, Shown(cr!)));

			var (dr, stop2) = await ResolveAsync(true, toWords, FTo);
			if (stop2 != null) return stop2;
			if (Unfit(dr!, control) is AskText why2) return Blocked(FTo, why2, null, keep.ToArray());
			if (dr!.Id == cr!.Id)
				return Blocked(FTo, AskText.Of("الحسابان واحد؛ القيد يحتاج حسابين مختلفين.", "Both sides are the same account; an entry needs two different accounts."), null, keep.ToArray());
			keep.Add(new PagePlanField("to", FTo, Shown(dr)));

			var today = DateTime.Today;
			keep.Add(new PagePlanField("date", FDate, today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));

			// ---- POSTED, OR A DRAFT FOR THE CHIEF — the controller's own rule ----
			var draft = await NeedsChiefAsync(scope.CompanyId, amt, ct);
			keep.Add(new PagePlanField("how", FHow, draft
				? (IsAr ? "مسودة بانتظار اعتماد رئيس الحسابات (المبلغ فوق حد الاعتماد)" : "A draft awaiting the chief accountant (above the approval threshold)")
				: (IsAr ? "يُرحَّل فورًا" : "Posted at once")));

			var crName = IsAr ? cr.Name : DisplayName.Or(cr.NameEn, cr.Name);
			var drName = IsAr ? dr.Name : DisplayName.Or(dr.NameEn, dr.Name);
			return new PagePlan
			{
				Page = Page,
				Summary = draft
					// Said the way the person said it (from → to), then the two sides by name: the ledger's own
					// «من حـ/ … إلى حـ/ …» puts the debit first and read backwards to «من الصندوق للبنك».
					? AskText.Of($"سيُحفظ قيد بمبلغ {Money(amt)} من «{cr.Name}» إلى «{dr.Name}» ({dr.Name} مدين، و{cr.Name} دائن)، مسودةً بانتظار رئيس الحسابات.",
						$"An entry of {Money(amt)} — Dr {DisplayName.Or(dr.NameEn, dr.Name)} / Cr {DisplayName.Or(cr.NameEn, cr.Name)} — will be saved as a draft for the chief accountant.")
					: AskText.Of($"سيُرحَّل قيد بمبلغ {Money(amt)} من «{cr.Name}» إلى «{dr.Name}» ({dr.Name} مدين، و{cr.Name} دائن).",
						$"An entry of {Money(amt)} — Dr {DisplayName.Or(dr.NameEn, dr.Name)} / Cr {DisplayName.Or(cr.NameEn, cr.Name)} — will be posted."),
				Fields = keep,
				Parameters = new Dictionary<string, string?>
				{
					["amount"] = amt.ToString(CultureInfo.InvariantCulture),
					["cr"] = cr.Id.ToString(CultureInfo.InvariantCulture),
					["dr"] = dr.Id.ToString(CultureInfo.InvariantCulture),
					["crName"] = crName, ["drName"] = drName,
					["crAr"] = cr.Name, ["drAr"] = dr.Name,
					["crEn"] = DisplayName.Or(cr.NameEn, cr.Name), ["drEn"] = DisplayName.Or(dr.NameEn, dr.Name),
					["date"] = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
				},
			};
		}

		/// CreateJournal's rule word for word: a threshold set, and the entry at or above it → a draft.
		/// The chief is NOT exempted there, so is not exempted here.
		private async Task<bool> NeedsChiefAsync(int companyId, decimal amount, CancellationToken ct)
			=> AccountingApproval.NeedsChief(await AccountingApproval.ThresholdAsync(_sp.GetRequiredService<CrossDbContext>(), companyId, ct), amount);

		// ---- the run -----------------------------------------------------------------------------------

		public Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
			=> RunAsync(plan, scope, forceDraft: false, ct);

		// ---- AI-4: the money it moves, and the approval it files into ----------------------------------

		/// The entry's amount, in the functional currency (the act chooses none, so the service uses it).
		public Task<MoneyAmount?> AmountAsync(PagePlan plan, AskScope scope, CancellationToken ct = default) =>
			Task.FromResult(decimal.TryParse(plan.Parameters.GetValueOrDefault("amount"), NumberStyles.Number, CultureInfo.InvariantCulture, out var a) && a > 0
				? new MoneyAmount(a) : null);

		/// Above the assistant's limit the entry is saved as a DRAFT for the chief accountant — the accounting
		/// materiality workflow this act already uses above the company's own threshold.
		public bool Files => true;

		public Task<PageDone> FileAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
			=> RunAsync(plan, scope, forceDraft: true, ct);

		private async Task<PageDone> RunAsync(PagePlan plan, AskScope scope, bool forceDraft, CancellationToken ct)
		{
			var p = plan.Parameters;
			if (!decimal.TryParse(p.GetValueOrDefault("amount"), NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) || amount <= 0
				|| !int.TryParse(p.GetValueOrDefault("cr"), out var cr) || !int.TryParse(p.GetValueOrDefault("dr"), out var dr) || cr == dr
				|| !DateTime.TryParseExact(p.GetValueOrDefault("date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
				return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			// ASKED AGAIN, NOT REMEMBERED: an account can be closed, made a control account or given a
			// cost-centre rule, and the threshold lowered, between the plan and the press.
			var accounts = await _sp.GetRequiredService<IChartOfAccountsService>().GetFlatAsync(scope.CompanyId, postableOnly: true);
			var control = await ControlAccountsAsync(scope.CompanyId, ct);
			foreach (var id in new[] { cr, dr })
			{
				var a = accounts.FirstOrDefault(x => x.Id == id && x.IsActive);
				if (a == null) return new PageDone(false, AskText.Of("أحد الحسابين لم يعد قابلًا للترحيل.", "One of the two accounts is no longer postable."), "account_gone");
				if (Unfit(a, control) is AskText why) return new PageDone(false, why, "account_unfit");
			}
			var draft = forceDraft || await NeedsChiefAsync(scope.CompanyId, amount, ct);

			var input = new JournalEntryInput
			{
				CompanyID = scope.CompanyId,
				EntryDate = date,
				Description = $"قيد يومية: من حـ/ {p.GetValueOrDefault("drAr")} إلى حـ/ {p.GetValueOrDefault("crAr")}",
				DescriptionEn = $"Journal entry: Dr {p.GetValueOrDefault("drEn")} / Cr {p.GetValueOrDefault("crEn")}",
				Lines = new List<JournalLineInput>
				{
					new() { AccountId = dr, Debit = amount, Credit = 0 },
					new() { AccountId = cr, Debit = 0, Credit = amount },
				},
			};
			var journals = _sp.GetRequiredService<IJournalEntryService>();
			var by = _sp.GetRequiredService<IAccountingAccessService>().CurrentEmployeeId();
			var (ok, err, entry) = draft ? await journals.CreateDraftAsync(input, by) : await journals.CreateAndPostAsync(input, by);
			if (!ok) return new PageDone(false, AskText.Of($"لم يُسجَّل القيد: {err}", $"The entry was not recorded: {err}"), err);

			var no = entry?.EntryNo ?? "";
			return new PageDone(true, forceDraft
				? AskText.Of($"المبلغ فوق حدّ المساعد، فحُفظ القيد بمبلغ {Money(amount)} مسودةً بانتظار اعتماد رئيس الحسابات.",
					$"The amount is above the assistant's limit, so the entry of {Money(amount)} is saved as a draft awaiting the chief accountant.")
				: draft
				? AskText.Of($"حُفظ القيد بمبلغ {Money(amount)} مسودةً بانتظار اعتماد رئيس الحسابات.", $"The entry of {Money(amount)} is saved as a draft awaiting the chief accountant.")
				: AskText.Of($"رُحِّل القيد ⁦{no}⁩ بمبلغ {Money(amount)}.", $"Entry {no} of {Money(amount)} is posted."),
				forceDraft ? "filed_for_approval" : null, entry?.ID, "/Accounting/Journals");
		}
	}
}
