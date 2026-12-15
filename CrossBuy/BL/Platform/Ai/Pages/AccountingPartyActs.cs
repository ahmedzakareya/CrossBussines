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
	// A NEW CUSTOMER OR SUPPLIER, said instead of typed.
	//
	//   · «أضف عميلًا جديدًا باسم مطاعم الواحة»  → a customer card, receivables account 1102.
	//   · «add a new supplier called Coastal Paper»  → a supplier card, payables account 2101.
	//
	// Found by the agent evaluation set: both were asked for and the assistant could only refuse.
	//
	// THE SCREEN'S RULES, NOT A SOFTER COPY OF THEM.
	//   · Authority: Accounting `post`, the [AccPerm("post")] on SaveCustomer / SaveVendor and the
	//     [ApiPerm(Accounting,"post")] on the two quick-adds. A customer carries a control account and
	//     a supplier is a payee: an unauthorized one is financial master data nobody approved.
	//   · Writer: the quick-add's own service call (ReceivableService.CreateCustomerAsync,
	//     PayableService.CreateVendorAsync) — the same control account, the same event, no second path.
	//   · The control account is checked in the PLAN, so nobody is shown a Save that the service will
	//     refuse; the service still refuses on its own if it disappears in between.
	//
	// NOTHING ABOUT THE NAME IS GUESSED. No name, no plan. A name an active card already carries is
	// refused — a second «شركة النور» is how a receivable ends up split across two ledgers.
	// =================================================================================================
	public abstract class AccountingPartyCreateBase : IPageAction
	{
		protected readonly IServiceProvider Sp;
		protected readonly IBusinessContextAccessor Context;

		protected AccountingPartyCreateBase(IServiceProvider sp, IBusinessContextAccessor context)
		{
			Sp = sp ?? throw new ArgumentNullException(nameof(sp));
			Context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public abstract string Page { get; }
		public abstract IReadOnlyCollection<string> AlsoOn { get; }
		public string Module => EntityRegistry.ScopeAccounting;
		/// SaveCustomer / SaveVendor and both quick-adds.
		public string Action => "post";
		/// A card is edited or deactivated on its own screen; nothing is posted by creating it.
		public PageUndo Undo => PageUndo.Correctable;
		public abstract string Key { get; }
		public abstract AskText Title { get; }
		public abstract AskText Example { get; }
		public abstract IReadOnlyList<AskText> Steps { get; }

		/// <summary>EVERY PHRASE CARRIES THE NOUN AND A NAME MARKER — «عميل … باسم», "customer called".</summary>
		/// <remarks>
		/// The matcher weighs a phrase by its words as a SET, in any order. «مورد جديد» alone was met by
		/// «اعمل أمر شراء جديد لمورد الطاقة» (a purchase order) and «create a supplier» by «create a task
		/// for Ahmed: call the supplier» — measured on the evaluation set the day this was written. A new
		/// card is always given a name, and the marker that introduces the name is the one word a purchase
		/// order, a task or a search for an existing customer does not need in that combination with a
		/// creating verb. So the phrases are the verbs × the nouns × the markers, plus «new …» with a marker.
		/// </remarks>
		/// The new card's name. Used only when NameIn found none — the marker, when there is one, wins.
		public IReadOnlyList<PageField> Reads => new[] { NewName };
		public const string NewNameKey = "name";
		private static readonly PageField NewName = new(
			NewNameKey,
			AskText.Of("الاسم", "Name"),
			AskText.Of(
				"اسم البطاقة الجديدة كما كتبه الشخص بالضبط. ليست كلمة «عميل» ولا «مورد» ولا «جديد»، ولا رقم هاتف ولا مبلغ.",
				"The new card's OWN name, exactly as written. Not the word customer, supplier or new, not a phone number, "
				+ "not an amount. Example: in «add a supplier called Nile Paper» it is «Nile Paper»; in «سجل مؤسسة الأمل عميل جديد» "
				+ "it is «مؤسسة الأمل»."));

		public IReadOnlyCollection<string> Keywords
		{
			get
			{
				var list = new List<string>();
				foreach (var n in NounWords)
					foreach (var m in Markers)
					{
						foreach (var v in Verbs) list.Add($"{v} {n} {m}");
						list.Add($"{n} جديد {m}");
						list.Add($"new {n} {m}");
					}
				return list;
			}
		}

		private protected abstract string[] NounWords { get; }
		private static readonly string[] Verbs = { "اضف", "أضف", "ضيف", "انشئ", "أنشئ", "سجل", "افتح", "add", "create", "register", "open" };
		private static readonly string[] Markers = { "باسم", "اسمه", "اسمها", "called", "named" };

		/// <summary>A CRM lead is not an accounting card. «عميل محتمل» / "lead" / "prospect" is CRM's.</summary>
		public static bool IsLead(string? question)
		{
			var f = ArabicText.Fold(question ?? "").ToLowerInvariant();
			return f.Contains("عميل محتمل") || f.Contains("عملاء محتملين") || f.Contains(" lead") || f.StartsWith("lead")
				|| f.Contains("prospect");
		}

		private protected abstract AskText Noun { get; }
		private protected abstract AccountRole ControlRole { get; }   // item 20: the mapped control role, not a code
		private protected abstract string ScreenUrl { get; }
		private protected abstract Task<List<(int Id, string Name, string? NameEn)>> ActiveAsync(CrossDbContext db, int companyId, CancellationToken ct);
		private protected abstract Task<int> CreateAsync(int companyId, string name, string? nameEn);

		protected static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		private static readonly AskText FName = AskText.Of("الاسم", "Name");
		private static readonly AskText NoCompany = AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request.");

		public Task<PagePlan> PlanAsync(string question, AskScope scope, CancellationToken ct = default)
			=> PlanAsync(question, PageReading.Nothing, scope, ct);

		// «باسم X», «اسمه X», "called X", "named X" — the name is whatever follows the marker.
		private static readonly Regex Marker = new(
			@"(?:\bباسم|\bبإسم|\bاسمه|\bاسمها|\bإسمه|\bتحت اسم|\bcalled|\bnamed|\bname:?)\s+(?<n>.+)$",
			RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

		/// <summary>The name the sentence gives, or null. Exposed for the tests.</summary>
		public string? NameIn(string? question)
		{
			var q = (question ?? "").Trim().TrimEnd('.', '؟', '?', '!', '،', ',');
			var m = Marker.Match(q);
			string raw;
			if (m.Success) raw = m.Groups["n"].Value;
			else
			{
				// No marker: what is left once the act's own words and the filler are taken out.
				var drop = new HashSet<string>(StringComparer.Ordinal);
				foreach (var k in Keywords) foreach (var s in ArabicLexicon.NameSafeStems(k)) drop.Add(s);
				foreach (var w in Filler) foreach (var s in ArabicLexicon.NameSafeStems(w)) drop.Add(s);
				raw = string.Join(" ", q.Split(' ', StringSplitOptions.RemoveEmptyEntries)
					.Where(w => { var s = ArabicLexicon.NameSafeStem(ArabicText.Fold(w)); return s.Length > 0 && !drop.Contains(s); }));
			}
			raw = raw.Trim().Trim('«', '»', '"', '“', '”', '\'');
			return raw.Length >= 2 ? raw : null;
		}

		private static readonly string[] Filler =
		{
			"جديد", "جديدا", "جديدة", "جديده", "عميل", "عميلا", "مورد", "موردا", "اضف", "أضف", "ضيف", "انشئ", "أنشئ", "سجل", "سجّل",
			"اعمل", "افتح", "كارت", "حساب", "لـ", "ل", "a", "an", "the", "new", "customer", "supplier", "vendor", "add", "create", "register",
		};

		private static bool Latin(string s) => s.Any(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z') && !s.Any(c => c is >= '؀' and <= 'ۿ');

		private static string Folded(string? s) => string.Join(' ', ArabicText.Fold(s ?? "").ToLowerInvariant()
			.Split(' ', StringSplitOptions.RemoveEmptyEntries));

		private PagePlan Blocked(AskText problem, params PagePlanField[] before) => new()
		{
			Page = Page,
			Fields = before.Append(new PagePlanField("blocked", FName, null, problem)).ToList(),
		};

		public async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);

			if (IsLead(question))
				return Blocked(AskText.Of("هذا عميل محتمل، ومكانه إدارة علاقات العملاء (العملاء المحتملون)، لا بطاقة عميل في الحسابات.",
					"That is a lead: it belongs in CRM (Leads), not as an accounting customer card."));

			var name = NameIn(question) ?? PageSubject.Words((reading ?? PageReading.Nothing).Said(NewNameKey));
			if (name == null)
				return Blocked(AskText.Of($"ما اسم {Noun.Ar} الجديد؟ اذكره في الجملة، مثل: «باسم …».",
					$"What is the new {Noun.En.ToLowerInvariant()} called? Say it in the sentence, e.g. “called …”."));

			var db = Sp.GetRequiredService<CrossDbContext>();
			var same = (await ActiveAsync(db, scope.CompanyId, ct))
				.FirstOrDefault(p => Folded(p.Name) == Folded(name) || Folded(p.NameEn) == Folded(name));
			if (same.Id != 0)
				return Blocked(AskText.Of($"يوجد {Noun.Ar} نشط بهذا الاسم بالفعل: «{same.Name}». لن يُنشأ ثانٍ.",
					$"An active {Noun.En.ToLowerInvariant()} already has this name: “{DisplayName.Or(same.NameEn, same.Name)}”. A second one is not created."),
					new PagePlanField("name", FName, name));

			// the same resolution the service will use: a mapped account, else the default code; a broken mapping is named
			var map = new AccountMap(db);
			var control = await map.ResolveAsync(scope.CompanyId, ControlRole, ct);
			var controlCode = control.AccountId is int cid ? (await map.CandidateAsync(cid, ct))?.Code : null;
			if (control.Refusal != null)
				return Blocked(AskText.Of("حساب الرقابة المربوط بهذا الدور لا يصلح الآن؛ صحّح الربط من الإعدادات والصلاحيات › ربط الحسابات.", control.Refusal), new PagePlanField("name", FName, name));
			if (controlCode == null)
			{
				var def = AccountRoles.Info(ControlRole).DefaultCode;
				return Blocked(AskText.Of($"لا يوجد حساب الرقابة {def} في دليل الحسابات ولا حساب مربوط — يلزم قبل إنشاء {Noun.Ar}.",
					$"The control account {def} is missing from the chart of accounts and no account is mapped — one is needed before a {Noun.En.ToLowerInvariant()} can be created."),
					new PagePlanField("name", FName, name));
			}

			var nameEn = Latin(name) ? name : null;
			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of($"سيُنشأ {Noun.Ar} جديد باسم «{name}» على حساب الرقابة {controlCode}.",
					$"A new {Noun.En.ToLowerInvariant()} “{name}” will be created on control account {controlCode}."),
				Fields = new List<PagePlanField> { new("name", FName, name) },
				Parameters = new Dictionary<string, string?> { ["name"] = name, ["nameEn"] = nameEn },
			};
		}

		public async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var name = plan.Parameters.GetValueOrDefault("name");
			if (string.IsNullOrWhiteSpace(name)) return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			// ASKED AGAIN, NOT REMEMBERED: somebody may have created it between the plan and the press.
			var db = Sp.GetRequiredService<CrossDbContext>();
			if ((await ActiveAsync(db, scope.CompanyId, ct)).Any(p => Folded(p.Name) == Folded(name) || Folded(p.NameEn) == Folded(name)))
				return new PageDone(false, AskText.Of($"أُنشئ {Noun.Ar} بهذا الاسم للتو؛ لم يُنشأ ثانٍ.", $"A {Noun.En.ToLowerInvariant()} with this name was just created; no second one was made."), "duplicate");

			try
			{
				var id = await CreateAsync(scope.CompanyId, name.Trim(), plan.Parameters.GetValueOrDefault("nameEn"));
				return new PageDone(true, AskText.Of($"أُنشئ {Noun.Ar} «{name}».", $"The {Noun.En.ToLowerInvariant()} “{name}” is created."),
					null, null, ScreenUrl);
			}
			catch (InvalidOperationException ex)
			{
				return new PageDone(false, AskText.Of($"لم يُنشأ: {ex.Message}", $"Not created: {ex.Message}"), "refused");
			}
		}
	}

	// «أضف عميلًا جديدًا باسم مطاعم الواحة»
	public sealed class AccCustomerCreateAction : AccountingPartyCreateBase
	{
		public AccCustomerCreateAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }
		public override string Page => AccReceiptsPage.PageKey;
		public override IReadOnlyCollection<string> AlsoOn => new[] { SellingPage.PageKey };
		public override string Key => "acc.customer.create";
		public override AskText Title => AskText.Of("إضافة عميل جديد", "Add a new customer");
		public override AskText Example => AskText.Of("أضف عميلًا جديدًا باسم مطاعم الواحة", "Add a new customer called Oasis Restaurants");
		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("من قائمة المحاسبة افتح «العملاء».", "From the Accounting menu open “Customers”."),
			AskText.Of("اضغط «عميل جديد» واكتب الاسم، وما تعرفه من الرقم الضريبي والهاتف.", "Press “New customer” and type the name, plus the tax number and phone if known."),
			AskText.Of("اضغط «حفظ».", "Press “Save”."),
		};
		private protected override AskText Noun => AskText.Of("عميل", "Customer");
		private protected override string[] NounWords => new[] { "عميل", "عميلا", "customer", "client" };
		private protected override AccountRole ControlRole => AccountRole.ArControl;
		private protected override string ScreenUrl => "/Accounting/Customers";
		private protected override async Task<List<(int Id, string Name, string? NameEn)>> ActiveAsync(CrossDbContext db, int companyId, CancellationToken ct)
			=> (await db.Customers.AsNoTracking().Where(c => c.CompanyID == companyId && c.IsActive)
				.Select(c => new { c.ID, c.Name, c.NameEn }).ToListAsync(ct)).Select(c => (c.ID, c.Name, c.NameEn)).ToList();
		private protected override async Task<int> CreateAsync(int companyId, string name, string? nameEn)
			=> (await Sp.GetRequiredService<IReceivableService>().CreateCustomerAsync(companyId, name, nameEn, null, null)).ID;
	}

	// «add a new supplier called Coastal Paper»
	public sealed class AccVendorCreateAction : AccountingPartyCreateBase
	{
		public AccVendorCreateAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }
		public override string Page => AccPaymentsPage.PageKey;
		public override IReadOnlyCollection<string> AlsoOn => new[] { PurchasingPage.PageKey };
		public override string Key => "acc.vendor.create";
		public override AskText Title => AskText.Of("إضافة مورد جديد", "Add a new supplier");
		public override AskText Example => AskText.Of("أضف موردًا جديدًا باسم مطبعة الساحل", "Add a new supplier called Coastal Printing");
		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("من قائمة المحاسبة افتح «الموردون».", "From the Accounting menu open “Suppliers”."),
			AskText.Of("اضغط «مورد جديد» واكتب الاسم، وما تعرفه من الرقم الضريبي ومدة السداد.", "Press “New supplier” and type the name, plus the tax number and payment terms if known."),
			AskText.Of("اضغط «حفظ».", "Press “Save”."),
		};
		private protected override AskText Noun => AskText.Of("مورد", "Supplier");
		private protected override string[] NounWords => new[] { "مورد", "موردا", "supplier", "vendor" };
		private protected override AccountRole ControlRole => AccountRole.ApControl;
		private protected override string ScreenUrl => "/Accounting/Vendors";
		private protected override async Task<List<(int Id, string Name, string? NameEn)>> ActiveAsync(CrossDbContext db, int companyId, CancellationToken ct)
			=> (await db.Vendors.AsNoTracking().Where(v => v.CompanyID == companyId && v.IsActive)
				.Select(v => new { v.ID, v.Name, v.NameEn }).ToListAsync(ct)).Select(v => (v.ID, v.Name, v.NameEn)).ToList();
		private protected override async Task<int> CreateAsync(int companyId, string name, string? nameEn)
			=> (await Sp.GetRequiredService<IPayableService>().CreateVendorAsync(companyId, name, nameEn, null)).ID;
	}
}
