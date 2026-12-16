using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// THREE ACCOUNTING SCREENS SHIPPED 2026-12-15, read aloud — and the questions people ask on them.
	//
	//   · Settings › Change log      «مين غيّر الحساب 1102»، «ايه اللي اتغير على الأصل FA-0003 الأسبوع ده»
	//   · Settings › Account mapping «حساب العملاء مربوط على أنهي حساب»، «ليه مش قادر أغيّر ربط الموردين»
	//   · Executive dashboard        «ليه DSO فاضي»، «ليه DPO أكبر من 365»
	//
	// READ-ONLY, AND NEVER A SECOND COPY OF THE SCREEN'S LOGIC. Each page asks the very service the screen
	// draws from — AccountingChangeLog, AccountMap, IExecutiveDashboardService — so the assistant cannot
	// say a figure or a reason the screen would not. Nothing here writes; no act, no plan.
	//
	// The labels («Receivables control account», a field's name) are the screen's own SharedResources
	// keys, read in both languages, so the panel and the page use the same words.
	// =================================================================================================
	public static class AccSay
	{
		public static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		public static string N(int v) => v.ToString(CultureInfo.InvariantCulture);
		/// <summary>A balance on its side: «رصيد دائن 638,631.486» rather than a minus sign. Positive is debit, as the ledger stores it.</summary>
		public static AskText Balance(decimal balance) => balance < 0
			? AskText.Of($"رصيد دائن ⁦{Money(-balance)}⁩", $"a credit balance of {Money(-balance)}")
			: balance > 0 ? AskText.Of($"رصيد مدين ⁦{Money(balance)}⁩", $"a debit balance of {Money(balance)}")
			: AskText.Of("رصيد صفري", "a zero balance");

		public static string Money(decimal v) => v.ToString("#,0.###", CultureInfo.InvariantCulture);
		public static PageAnswer Say(AskText t) => new() { Answered = true, Spoken = t };

		/// A SharedResources key said in both languages (the screen's own wording).
		public static AskText Res(IServiceProvider sp, string key) => Res<CrossBuy.SharedResources>(sp, key);

		/// A key of the screen's own resource file (SharedResources, HospitalResources…) said in both languages.
		public static AskText Res<TResource>(IServiceProvider sp, string key)
		{
			var l = sp.GetService<IStringLocalizer<TResource>>();
			if (l == null) return AskText.Of(key, key);
			var was = CultureInfo.CurrentUICulture;
			try
			{
				CultureInfo.CurrentUICulture = new CultureInfo("ar"); var ar = l[key].Value;
				CultureInfo.CurrentUICulture = new CultureInfo("en"); var en = l[key].Value;
				return AskText.Of(ar, en);
			}
			finally { CultureInfo.CurrentUICulture = was; }
		}

		/// True when any folded word of the sentence starts with one of the stems.
		public static bool Has(string[] words, params string[] stems) =>
			words.Any(w => stems.Any(s => w.StartsWith(s, StringComparison.Ordinal)));

		/// A "why can't I…" question, in Arabic (Fusha or spoken) or English.
		public static bool AsksWhyNot(string[] words, string folded) =>
			Has(words, "ليه", "لماذا", "لما", "ليش", "why", "مش", "مو", "cant", "cannot", "can't")
			|| folded.Contains("لا استطيع") || folded.Contains("لا اقدر") || folded.Contains("مش قادر") || folded.Contains("can t")
			|| folded.Contains("ما بقدر") || folded.Contains("مرفوض") || folded.Contains("refus");
	}

	// ---------------------------------------------------------------------------------------------
	// SETTINGS › CHANGE LOG (AccountingController.ChangeLog → AccountingChangeLog)
	// ---------------------------------------------------------------------------------------------
	public sealed class AccChangeLogPage : IPageAi
	{
		public const string PageKey = "acc.changelog";
		private readonly IServiceProvider _sp;
		public AccChangeLogPage(IServiceProvider sp) => _sp = sp ?? throw new ArgumentNullException(nameof(sp));

		/// The words this screen answers about (AskVocabulary), so it keeps first refusal on its own screen.
		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.ChangeLog };
		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeAccounting;
		/// Accounting `read`, the [AccPerm("read")] on the screen.
		public string Action => "read";
		public AskText Title => AskText.Of("سجل التغييرات", "Change log");
		private static Screen Me => Screen.At("Accounting", "ChangeLog");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		private CrossDbContext Db => _sp.GetRequiredService<CrossDbContext>();

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var from = DateTime.Today.AddDays(-6);
			var page = await AccountingChangeLog.PageAsync(Db, scope.CompanyId, new AccountingChangeLog.Filter(null, null, null, from, DateTime.Today, null, 1));
			int people = page.Rows.Where(r => r.ActorEmployeeId != null).Select(r => r.ActorEmployeeId).Distinct().Count();
			return new PageReport
			{
				Answered = true,
				Spoken = page.Total == 0
					? AskText.Of("لا تغييرات مسجّلة في آخر سبعة أيام.", "No changes recorded in the last seven days.")
					: AskText.Of($"التغييرات المسجّلة في آخر سبعة أيام: {AccSay.N(page.Total)}.", $"{AccSay.N(page.Total)} change(s) recorded in the last seven days."),
				Figures = new List<PageFigure>
				{
					new("count", AskText.Of("تغييرات آخر سبعة أيام", "Changes, last seven days"), AccSay.N(page.Total)),
					new("people", AskText.Of("أشخاص في آخر صفحة", "People on the latest page"), AccSay.N(people)),
				},
				Findings = page.Rows.Take(5).Select(r => new PageFinding(Line(page, r))).ToList(),
			};
		}

		// What a record is called in a sentence, mapped to the type the log stores.
		private static readonly (string[] Stems, string Type)[] Kinds =
		{
			(new[] { "اصل", "الاصل", "اصول", "الاصول", "asset" }, nameof(FixedAsset)),
			(new[] { "قيد", "القيد", "قيود", "entry", "journal" }, nameof(JournalEntry)),
			(new[] { "حساب", "الحساب", "حسابات", "account" }, nameof(Account)),
			(new[] { "ضريب", "الضريب", "tax" }, nameof(TaxCode)),
			(new[] { "عمله", "العمله", "عملات", "العملات", "currenc" }, nameof(Currency)),
			(new[] { "مركز", "cost" }, nameof(CostCenter)),
			(new[] { "فتر", "الفتر", "period" }, nameof(FiscalPeriod)),
			(new[] { "ربط", "الربط", "mapping", "posting" }, nameof(PostingRule)),
		};

		/// Questions this screen takes: who changed / what changed. On this screen almost every question is one.
		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			var words = ArabicText.Words(question);
			// claimed only when the words are about a change: who changed, what changed, the history
			if (!AccSay.Has(words, "غير", "تغير", "اتغير", "تغيير", "التغيير", "عدل", "تعديل", "التعديل", "اتعدل", "سجل", "مين", "من", "حذف",
					"who", "chang", "modif", "edit", "histor", "delet")) return null;
			bool ar = AccSay.IsAr;
			var db = Db;

			// the period said, else the last thirty days
			int days = AccSay.Has(words, "اليوم", "النهارده", "today") ? 1
				: AccSay.Has(words, "اسبوع", "الاسبوع", "week") ? 7
				: AccSay.Has(words, "سنه", "السنه", "year") ? 365 : 30;
			var from = DateTime.Today.AddDays(1 - days);
			var per = days switch { 1 => AskText.Of("اليوم", "today"), 7 => AskText.Of("آخر سبعة أيام", "the last seven days"), 365 => AskText.Of("آخر سنة", "the last year"), _ => AskText.Of("آخر ثلاثين يومًا", "the last thirty days") };

			// a record named by its own code: an account code, an asset number, an entry number
			var (type, id, label) = await RecordNamedAsync(db, scope.CompanyId, question, words, ct);
			AccountingChangeLog.Page page;
			if (type != null && id != null)
			{
				page = await AccountingChangeLog.ForRecordAsync(db, scope.CompanyId, type, id.Value,
					type == nameof(JournalEntry) ? await db.JournalEntryLines.AsNoTracking().Where(l => l.JournalEntryId == id).Select(l => l.ID).ToListAsync(ct) : null, 200);
				page = page with { Rows = page.Rows.Where(r => r.OccurredAt >= from.AddDays(-1)).ToList() };
			}
			else
			{
				var kind = Kinds.FirstOrDefault(k => AccSay.Has(words, k.Stems)).Type;
				page = await AccountingChangeLog.PageAsync(db, scope.CompanyId, new AccountingChangeLog.Filter(null, kind, null, from, DateTime.Today, null, 1));
				if (kind != null) label = AccSay.Res(_sp, AccountingChangeLog.EntityKey(kind));
			}

			var what = label ?? AskText.Of("السجلات المحاسبية", "accounting records");
			if (page.Rows.Count == 0)
				return AccSay.Say(AskText.Of($"لا تغييرات مسجّلة على {what.Ar} في {per.Ar}.", $"No changes recorded on {what.En} in {per.En}."));

			var latest = page.Rows[0];
			var who = Person(page, latest.ActorEmployeeId, ar);
			var people = page.Rows.Where(r => r.ActorEmployeeId is int).Select(r => r.ActorEmployeeId!.Value).Distinct()
				.Select(pid => page.People.TryGetValue(pid, out var p) ? new PagePerson(ar ? p.Name : DisplayName.Or(p.NameEn, p.Name), null, CrossBuy.BL.Hr.PersonTile.Photo(p.Photo), null) : null)
				.Where(p => p != null).Select(p => p!).ToList();
			int shown = Math.Min(page.Rows.Count, 15);
			return new PageAnswer
			{
				Answered = true,
				Spoken = AskText.Of(
					$"عدد التغييرات على {what.Ar} في {per.Ar}: {AccSay.N(page.Rows.Count)}{(page.Total > page.Rows.Count && type == null ? $" من أصل {AccSay.N(page.Total)}" : "")}. آخرها {latest.OccurredAt.ToLocalTime():yyyy-MM-dd HH:mm} بواسطة {who.Ar}.",
					$"{AccSay.N(page.Rows.Count)} change(s) on {what.En} in {per.En}{(page.Total > page.Rows.Count && type == null ? $" of {AccSay.N(page.Total)}" : "")}. The latest at {latest.OccurredAt.ToLocalTime():yyyy-MM-dd HH:mm}, by {who.En}."),
				People = people,
				Facts = page.Rows.Take(shown).Select(r => "• " + (ar ? Line(page, r).Ar : Line(page, r).En)).ToList(),
				Notes = AskText.Of("كل سطر حقل واحد تغيّر: قيمته قبل وبعد، ومن غيّره ومتى. السجل يُكتب تلقائيًا عند كل حفظ ولا يُعدَّل.",
					"Each line is one field that changed: its value before and after, who changed it and when. The log is written on every save and is never edited."),
			};
		}

		private AskText Line(AccountingChangeLog.Page page, AccountingFieldAudit r)
		{
			var field = AccSay.Res(_sp, AccountingChangeLog.FieldKey(r.Property));
			var rec = AccSay.Res(_sp, AccountingChangeLog.EntityKey(r.EntityType));
			string V(string? v, bool ar) => AccountingChangeLog.ValueName(page, r, v, ar) ?? (string.IsNullOrEmpty(v) ? (ar ? "فارغ" : "empty") : v);
			var who = Person(page, r.ActorEmployeeId, AccSay.IsAr);
			var at = r.OccurredAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
			string op(bool ar) => r.Operation == AccountingFieldAudit.Deleted ? (ar ? "حُذف" : "deleted")
				: r.OldValue == null ? (ar ? "أُنشئ" : "created") : (ar ? "عُدّل" : "changed");
			return AskText.Of(
				$"⁦{at}⁩ — {who.Ar} — {rec.Ar} ⁦{r.EntityId}⁩ — {field.Ar} {op(true)}: {V(r.OldValue, true)} ← {V(r.NewValue, true)}",
				$"{at} — {who.En} — {rec.En} {r.EntityId} — {field.En} {op(false)}: {V(r.OldValue, false)} → {V(r.NewValue, false)}");
		}

		private static AskText Person(AccountingChangeLog.Page page, int? id, bool _)
			=> id is int pid && page.People.TryGetValue(pid, out var p)
				? AskText.Of(p.Name, DisplayName.Or(p.NameEn, p.Name))
				: AskText.Of("النظام", "the system");

		/// A record the sentence names by its own code — never a guess: exactly one row must carry the code.
		private async Task<(string? Type, int? Id, AskText? Label)> RecordNamedAsync(CrossDbContext db, int companyId, string question, string[] words, CancellationToken ct)
		{
			var tokens = question.Split(new[] { ' ', '،', ',', '؟', '?', '«', '»' }, StringSplitOptions.RemoveEmptyEntries)
				.Where(t => t.Any(char.IsDigit)).Select(t => t.Trim()).ToList();
			foreach (var t in tokens)
			{
				var code = ArabicText.Code(t);
				var assets = await db.FixedAssets.AsNoTracking().Where(a => a.CompanyID == companyId).Select(a => new { a.ID, a.AssetNo, a.Name }).ToListAsync(ct);
				var asset = assets.Where(a => ArabicText.Code(a.AssetNo) == code).ToList();
				if (asset.Count == 1) return (nameof(FixedAsset), asset[0].ID, AskText.Of($"الأصل ⁦{asset[0].AssetNo}⁩ ({asset[0].Name})", $"asset {asset[0].AssetNo} ({asset[0].Name})"));
				var je = await db.JournalEntries.AsNoTracking().Where(j => j.CompanyID == companyId && j.EntryNo == t).Select(j => new { j.ID, j.EntryNo }).ToListAsync(ct);
				if (je.Count == 1) return (nameof(JournalEntry), je[0].ID, AskText.Of($"القيد ⁦{je[0].EntryNo}⁩", $"entry {je[0].EntryNo}"));
				var acc = await db.Accounts.AsNoTracking().Where(a => a.CompanyID == companyId && a.Code == t).Select(a => new { a.ID, a.Code, a.Name, a.NameEn }).ToListAsync(ct);
				if (acc.Count == 1) return (nameof(Account), acc[0].ID, AskText.Of($"الحساب ⁦{acc[0].Code}⁩ — {acc[0].Name}", $"account {acc[0].Code} — {DisplayName.Or(acc[0].NameEn, acc[0].Name)}"));
			}
			return (null, null, null);
		}
	}

	// ---------------------------------------------------------------------------------------------
	// SETTINGS › ACCOUNT MAPPING (AccountingController.AccountMap → AccountMap / AccountMapRule)
	// ---------------------------------------------------------------------------------------------
	public sealed class AccAccountMapPage : IPageAi
	{
		public const string PageKey = "acc.accountmap";
		private readonly IServiceProvider _sp;
		public AccAccountMapPage(IServiceProvider sp) => _sp = sp ?? throw new ArgumentNullException(nameof(sp));

		/// The words this screen answers about (AskVocabulary), so it keeps first refusal on its own screen.
		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.AccountMapping };
		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeAccounting;
		/// Accounting `read`: reading the mapping. Changing it stays on the screen (its own `manage` guard).
		public string Action => "read";
		public AskText Title => AskText.Of("ربط الحسابات", "Account mapping");
		private static Screen Me => Screen.At("Accounting", "AccountMap");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		private Task<List<AccountMap.RoleRow>> RowsAsync(int companyId, CancellationToken ct)
			=> new AccountMap(_sp.GetRequiredService<CrossDbContext>()).RowsAsync(companyId, ct);

		private AskText Label(AccountRoleInfo info) => AccSay.Res(_sp, info.LabelKey);

		/// What a role resolves to today, in words: the account, and whether it is mapped or the default.
		private AskText Resolved(AccountMap.RoleRow r)
		{
			if (r.Resolved.Refusal != null)
				return AskText.Of("الربط معطّل: الحساب المربوط لم يعد يصلح لهذا الدور (محذوف، أو من شركة أخرى، أو غير نشط، أو من صنف آخر، أو حساب رئيسي)", $"broken mapping: {r.Resolved.Refusal}");
			var a = r.Resolved.Mapped ? r.Mapped : r.Default;
			// A role with no default (the lease roles, 0e93a0c7) resolves to nothing until mapped: that is its design, not a missing code.
			if (a == null && !r.Info.HasDefault)
				return AskText.Of("لم تُربط بعد: لا حساب افتراضي لهذا الدور، فيبدأ الحقل فارغًا حتى تختار حسابًا", "not mapped yet: this role has no default account, so the field starts empty until you choose one");
			if (a == null) return AskText.Of($"لا حساب — الرمز الافتراضي ⁦{r.Info.DefaultCode}⁩ غير موجود في الدليل", $"no account — the default code {r.Info.DefaultCode} is not in the chart");
			return r.Resolved.Mapped
				? AskText.Of($"⁦{a.Code}⁩ — {a.Name} (مربوط)", $"{a.Code} — {DisplayName.Or(a.NameEn, a.Name)} (mapped)")
				: AskText.Of($"⁦{a.Code}⁩ — {a.Name} (الافتراضي، بلا ربط)", $"{a.Code} — {DisplayName.Or(a.NameEn, a.Name)} (the default, not mapped)");
		}

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var rows = await RowsAsync(scope.CompanyId, ct);
			int mapped = rows.Count(r => r.Resolved.Mapped && r.Resolved.Refusal == null), broken = rows.Count(r => r.Resolved.Refusal != null);
			return new PageReport
			{
				Answered = true,
				Spoken = broken > 0
					? AskText.Of($"أدوار الحسابات: {AccSay.N(rows.Count)}؛ المربوط منها {AccSay.N(mapped)}، والمعطّل {AccSay.N(broken)} — العملية التي تحتاج دورًا معطّلًا تُرفض حتى يُصحَّح الربط.",
						$"{AccSay.N(rows.Count)} account roles: {AccSay.N(mapped)} mapped, {AccSay.N(broken)} broken — anything that needs a broken role is refused until the mapping is fixed.")
					: AskText.Of($"أدوار الحسابات: {AccSay.N(rows.Count)}؛ المربوط منها {AccSay.N(mapped)}، والباقي على رموزه الافتراضية.",
						$"{AccSay.N(rows.Count)} account roles: {AccSay.N(mapped)} mapped, the rest on their default codes."),
				Figures = new List<PageFigure>
				{
					new("roles", AskText.Of("الأدوار", "Roles"), AccSay.N(rows.Count)),
					new("mapped", AskText.Of("المربوطة", "Mapped"), AccSay.N(mapped)),
					new("broken", AskText.Of("المعطّلة", "Broken"), AccSay.N(broken)),
				},
				Findings = rows.Select(r => { var l = Label(r.Info); var v = Resolved(r); return new PageFinding(AskText.Of($"{l.Ar}: {v.Ar}", $"{l.En}: {v.En}")); }).ToList(),
			};
		}

		// The role a sentence names. Receivables before payables: «عملاء» never means a supplier.
		public static AccountRole? RoleSaid(string[] w)
		{
			if (AccSay.Has(w, "عميل", "عملاء", "العملاء", "العميل", "مدين", "المدين", "receivab", "customer") || w.Contains("ar")) return AccountRole.ArControl;
			if (AccSay.Has(w, "مورد", "الموردين", "المورد", "دائن", "الدائن", "payab", "supplier", "vendor") || w.Contains("ap")) return AccountRole.ApControl;
			if (AccSay.Has(w, "مرحل", "المرحل", "carry")) return AccountRole.VatCarryForward;
			if (AccSay.Has(w, "ضريب", "الضريب", "vat", "tax")) return AccountRole.VatSettlementPayable;
			if (AccSay.Has(w, "محتجز", "المحتجز", "مبقا", "المبقا", "retained")) return AccountRole.RetainedEarnings;
			return null;
		}

		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			var words = ArabicText.Words(question);
			var role = RoleSaid(words);
			bool whyNot = AccSay.AsksWhyNot(words, ArabicText.Fold(question));
			// a MAPPING word is required: «حساب العميل» on the bills screen names a customer's account, not the AR role
			bool aboutMapping = AccSay.Has(words, "ربط", "مربوط", "الربط", "رقاب", "الرقاب", "map", "remap", "control", "role", "دور");
			if (!aboutMapping) return null;

			var rows = await RowsAsync(scope.CompanyId, ct);
			bool ar = AccSay.IsAr;

			if (role == null && !whyNot)   // "show me the mapping": every role and what it resolves to today
				return new PageAnswer
				{
					Answered = true,
					Spoken = AskText.Of("ربط الحسابات الحالي لكل دور:", "The account each role resolves to today:"),
					Facts = rows.Select(r => { var l = Label(r.Info); var v = Resolved(r); return ar ? $"• {l.Ar}: {v.Ar}" : $"• {l.En}: {v.En}"; }).ToList(),
				};
			if (role == null)   // "why can't I remap" with no role named: the rules, then the roles that are blocked now
			{
				var blocked = rows.Where(r => AccountMapRule.BlocksRemap(r.Info, r.Resolved.AccountId, -1, r.Balance)).ToList();
				return new PageAnswer
				{
					Answered = true,
					Spoken = AskText.Of(
						"حساب الرقابة (العملاء، الموردون، ضريبة القيمة المضافة) لا يُنقل ما دام حسابه الحالي يحمل رصيدًا، وإلا توقف الدفتر المساعد عن مطابقة الأستاذ العام. والحساب الجديد يجب أن يكون من دليل هذه الشركة، نشطًا، ومن صنف الدور نفسه، وألا يكون حسابًا رئيسيًا لا يقبل القيود.",
						"A control role (receivables, payables, VAT) cannot move while its current account carries a balance, or the subledger stops matching the ledger. The new account must be this company's, active, of the role's own class, and not a heading account that takes no entries."),
					Facts = blocked.Select(r => { var l = Label(r.Info); var v = Resolved(r); return ar ? $"• {l.Ar}: مقفل الآن — {v.Ar}، عليه {AccSay.Balance(r.Balance).Ar}" : $"• {l.En}: locked now — {v.En}, carrying {AccSay.Balance(r.Balance).En}"; }).ToList(),
				};
			}

			var row = rows.First(r => r.Info.Role == role);
			var lab = Label(row.Info);
			var now = Resolved(row);
			if (!whyNot)
				return new PageAnswer
				{
					Answered = true,
					Spoken = AskText.Of($"{lab.Ar}: {now.Ar}.", $"{lab.En}: {now.En}."),
					Notes = AccSay.Res(_sp, row.Info.HintKey),
				};

			// why can't this role be remapped: the rule that would refuse it, checked on today's figures
			if (row.Resolved.Refusal != null)
				return AccSay.Say(AskText.Of($"{lab.Ar}: {now.Ar}. صحّح الربط باختيار حساب صالح لهذا الدور.", $"{lab.En}: {now.En}. Fix it by choosing an account that fits this role."));
			bool locked = AccountMapRule.BlocksRemap(row.Info, row.Resolved.AccountId, -1, row.Balance);
			var code = (row.Resolved.Mapped ? row.Mapped : row.Default)?.Code ?? row.Info.DefaultCode;
			// no account yet (a role with no default, never mapped): nothing to say about its balance
			var heldAr = string.IsNullOrEmpty(code) ? "لا حساب له بعد" : $"حسابه ⁦{code}⁩ بلا رصيد";
			var heldEn = string.IsNullOrEmpty(code) ? "it has no account yet" : $"its account {code} carries no balance";
			var cashAr = row.Info.NoCash ? "، وليس حساب نقدية أو بنك" : "";
			var cashEn = row.Info.NoCash ? ", not a cash or bank account" : "";
			return AccSay.Say(locked
				? AskText.Of($"لأن {lab.Ar} حساب رقابة، وحسابه الحالي ⁦{code}⁩ عليه {AccSay.Balance(row.Balance).Ar}. نقل الدور الآن يجعل أرصدة الدفتر المساعد لا تطابق الأستاذ العام؛ صفِّر الرصيد أولًا ثم أعد الربط.",
					$"Because {lab.En} is a control role and its current account {code} carries {AccSay.Balance(row.Balance).En}. Moving the role now would leave the subledger out of step with the ledger; clear the balance first, then remap.")
				: AskText.Of($"{lab.Ar} غير مقفل الآن ({heldAr}{(row.Info.IsControl ? "" : "، وهو ليس حساب رقابة")}). إن رُفض الحفظ فالسبب في الحساب المختار: يجب أن يكون من دليل هذه الشركة، نشطًا، من صنف {AccountMapRule.TypeWord(row.Info.TypeCode)}، وليس حسابًا رئيسيًا لا يقبل القيود{cashAr} — والرسالة تظهر تحت الحقل.",
					$"{lab.En} is not locked now ({heldEn}{(row.Info.IsControl ? "" : ", and it is not a control role")}). If the save is refused, the reason is the account chosen: it must be this company's, active, of the {AccountMapRule.TypeWord(row.Info.TypeCode)} class, and not a heading account that takes no entries{cashEn} — the message shows under the field."));
		}
	}

	// ---------------------------------------------------------------------------------------------
	// THE EXECUTIVE DASHBOARD — why DSO / DPO show «—» or «> 365» (ExecutiveDashboardService)
	// ---------------------------------------------------------------------------------------------
	public sealed class AccExecutivePage : IPageAi
	{
		public const string PageKey = "acc.executive";
		private readonly IServiceProvider _sp;
		public AccExecutivePage(IServiceProvider sp) => _sp = sp ?? throw new ArgumentNullException(nameof(sp));

		/// The words this screen answers about (AskVocabulary), so it keeps first refusal on its own screen.
		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.DaysOutstanding };
		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeAccounting;
		public string Action => "read";
		public AskText Title => AskText.Of("لوحة الإدارة التنفيذية", "Executive dashboard");
		private static Screen Me => Screen.At("Accounting", "Executive");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		/// The screen's own rendering of a days figure: «—» when it means nothing, «> 365» past a year.
		public static string Shown(decimal? v) => v is not decimal d ? "—" : d > 365 ? "> 365" : d.ToString("0", CultureInfo.InvariantCulture);

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var d = await _sp.GetRequiredService<IExecutiveDashboardService>().BuildAsync(scope.CompanyId);
			return new PageReport
			{
				Answered = true,
				Spoken = AskText.Of($"صافي الربح هذا العام ⁦{AccSay.Money(d.NetIncome)}⁩ على إيرادات ⁦{AccSay.Money(d.Revenue)}⁩؛ أيام التحصيل ⁦{Shown(d.Dso)}⁩ وأيام السداد ⁦{Shown(d.Dpo)}⁩.",
					$"Net income this year {AccSay.Money(d.NetIncome)} on revenue of {AccSay.Money(d.Revenue)}; DSO {Shown(d.Dso)}, DPO {Shown(d.Dpo)}."),
				Figures = new List<PageFigure>
				{
					new("dso", AskText.Of("أيام التحصيل (DSO)", "DSO (days)"), Shown(d.Dso)),
					new("dpo", AskText.Of("أيام السداد (DPO)", "DPO (days)"), Shown(d.Dpo)),
					new("revenue", AskText.Of("إيرادات العام", "Revenue this year"), AccSay.Money(d.Revenue)),
					new("receivables", AskText.Of("الذمم المدينة", "Receivables"), AccSay.Money(d.Receivables)),
					new("payables", AskText.Of("الذمم الدائنة", "Payables"), AccSay.Money(d.Payables)),
				},
			};
		}

		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			var words = ArabicText.Words(question);
			// «التحصيل» alone is the bills' collections; only DSO/DPO or «أيام التحصيل/السداد» mean the dashboard's figure
			var folded = ArabicText.Fold(question);
			bool dso = AccSay.Has(words, "dso") || folded.Contains("ايام التحصيل") || folded.Contains("days sales");
			bool dpo = AccSay.Has(words, "dpo") || folded.Contains("ايام السداد") || folded.Contains("days payable");
			if (!dso && !dpo) return null;
			var d = await _sp.GetRequiredService<IExecutiveDashboardService>().BuildAsync(scope.CompanyId);
			bool ar = AccSay.IsAr;
			var facts = new List<string>();
			AskText? spoken = null;
			if (dso) { var t = Explain(true, d.Dso, d.Receivables, d.Revenue); spoken = t; facts.Add(ar ? t.Ar : t.En); }
			if (dpo) { var t = Explain(false, d.Dpo, d.Payables, d.Expense); spoken = spoken == null ? t : AskText.Of(spoken.Ar + " " + t.Ar, spoken.En + " " + t.En); }
			return new PageAnswer
			{
				Answered = true,
				Spoken = spoken,
				Notes = AskText.Of("الطريقة: الرصيد ÷ (حركة العام ÷ عدد أيامه حتى اليوم). «—» يعني أن الرقم بلا معنى، و«> 365» أن الرصيد يساوي أكثر من سنة كاملة بوتيرة هذا العام.",
					"Method: balance ÷ (the year's flow ÷ its days so far). «—» means the figure has no meaning; «> 365» that the balance is worth more than a whole year at this year's pace."),
			};
		}

		// Which of the service's own conditions produced what the screen shows (ExecutiveDashboardService.DaysOutstanding).
		public static AskText Explain(bool sales, decimal? days, decimal balance, decimal flow)
		{
			string nAr = sales ? "أيام التحصيل (DSO)" : "أيام السداد (DPO)", nEn = sales ? "DSO" : "DPO";
			string flowAr = sales ? "إيرادات" : "مصروفات", flowEn = sales ? "revenue" : "expenses";
			string balAr = sales ? "ما للشركة على العملاء" : "ما على الشركة للموردين", balEn = sales ? "what customers owe" : "what is owed to suppliers";
			if (days == null && flow <= 0)
				return AskText.Of($"{nAr} تظهر «—» لأنه لا {flowAr} مُرحَّلة هذا العام بعد (⁦{AccSay.Money(flow)}⁩)، فلا وتيرة يومية يُقسم عليها.",
					$"{nEn} shows «—» because no {flowEn} are posted this year yet ({AccSay.Money(flow)}), so there is no daily pace to divide by.");
			if (days == null)
				return AskText.Of($"{nAr} تظهر «—» لأن {balAr} ليس رصيدًا موجبًا (⁦{AccSay.Money(balance)}⁩): {(sales ? "العملاء دائنون للشركة صافيًا" : "الموردون مدينون للشركة صافيًا")}، وعدد أيام سالب لا معنى له.",
					$"{nEn} shows «—» because {balEn} is not a positive balance ({AccSay.Money(balance)}): {(sales ? "customers are net in credit" : "suppliers are net in debit")}, and a negative number of days means nothing.");
			if (days > 365)
				return AskText.Of($"{nAr} تظهر «> 365» لأن الرصيد ⁦{AccSay.Money(balance)}⁩ كبير جدًا قياسًا إلى {flowAr} العام ⁦{AccSay.Money(flow)}⁩ — الحساب يعطي ⁦{AccSay.N((int)Math.Min(days.Value, int.MaxValue))}⁩ يومًا، أي أكثر من سنة كاملة.",
					$"{nEn} shows «> 365» because the balance {AccSay.Money(balance)} is very large against the year's {flowEn} of {AccSay.Money(flow)} — it works out at {AccSay.N((int)Math.Min(days.Value, int.MaxValue))} days, more than a whole year.");
			return AskText.Of($"{nAr}: ⁦{AccSay.N((int)days.Value)}⁩ يومًا — رصيد ⁦{AccSay.Money(balance)}⁩ على {flowAr} عام ⁦{AccSay.Money(flow)}⁩.",
				$"{nEn}: {AccSay.N((int)days.Value)} days — a balance of {AccSay.Money(balance)} on the year's {flowEn} of {AccSay.Money(flow)}.");
		}
	}
}
