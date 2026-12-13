using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.CrmIdentity;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.Models.Context.Portal;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CrossBuy.BL.Portal
{
	// =============================================================================================
	// THE CLIENT PORTAL'S ASSISTANT — a customer asks, in their own words, for the portal's own work.
	//
	// WHY NOT THE STAFF ASSISTANT (PageAssistant). Its authority is an EMPLOYEE's: every act names a
	// module and an action and is re-derived through IModuleAccessService against the employee
	// session. A customer has no employee row — that absence is the portal's whole boundary — so the
	// staff gate would either refuse every customer or, worse, be bent to let one through. The
	// portal's authority is the PortalUsers row: company, customer, and the capabilities somebody
	// granted this contact. So the portal has its own small gate, built on the same contract.
	//
	// THE SAME CONTRACT, NOT A SECOND COPY OF IT. The plan, field, choice and outcome types are the
	// staff assistant's (PagePlan, PagePlanField, PageChoice, PageDone), the sentence is named by the
	// same matcher (ActNaming), the panel is the same view (_PageAi) and the plan is shaped for it by
	// the same function (PageAiEndpoints.PlanShape). What is portal-only is what MUST be: who is
	// asking, what they may do, and where a plan is kept.
	//
	// THE RULES THAT MAKE IT SAFE TO HAND AN OUTSIDER:
	//   · PLAN → CONFIRM → RUN. Nothing is written on a sentence; the plan is shown field by field and
	//     runs only when confirmed — the owner's standing rule for every save.
	//   · AUTHORITY ON BOTH PHASES. The capability is asked when planning AND again when running, from
	//     a freshly resolved portal context: a grant withdrawn in between stops the act.
	//   · EVERY WRITE GOES THROUGH THE SCREEN'S OWN SERVICE (IPortalDataService, the service desk),
	//     which re-checks identity, capability, ownership and state itself. The assistant decides
	//     only what was asked for; it never decides what is allowed.
	//   · NO MODEL. A customer's sentence never reaches the local model: an external person typing
	//     into a box is exactly the prompt-injection surface the portal must not open. The sentence is
	//     read by fixed rules, and an answer is built from the customer's own rows.
	//   · NO ID FROM THE BROWSER IS AN AUTHORITY. A pressed choice carries a quotation id, and it is
	//     only a filter over the quotations the service already scoped to this customer.
	// =============================================================================================

	/// <summary>One thing a customer can ask the portal to do.</summary>
	public interface IPortalAct
	{
		/// Stable key, e.g. "portal.quotation.accept".
		string Key { get; }

		/// THE CAPABILITY THE SCREEN'S OWN BUTTON NEEDS — never a weaker one. Null only where the screen's
		/// button needs nothing beyond a portal identity (opening a support request).
		string? Capability { get; }

		/// What confirming costs if it was a mistake. Accepting a quotation is contractual: Final.
		PageUndo Undo { get; }

		AskText Title { get; }
		AskText Example { get; }

		/// The phrases that name this act (ActNaming). Each carries a verb and the thing it acts on.
		IReadOnlyCollection<string> Keywords { get; }

		Task<PagePlan> PlanAsync(string question, PortalContext me, CancellationToken ct = default);
		Task<PageDone> ExecuteAsync(PagePlan plan, PortalContext me, CancellationToken ct = default);
	}

	public interface IPortalAssistant
	{
		Task<PageReport> ReportAsync(CancellationToken ct = default);
		Task<IReadOnlyList<IPortalAct>> ActionsAsync(CancellationToken ct = default);
		Task<PagePlan> PlanAsync(string question, CancellationToken ct = default);
		Task<PageDone> RunAsync(string planId, CancellationToken ct = default);

		/// For the conversation box: either the sentence is an act (and the panel plans it), or this is
		/// the reply, built from the customer's own figures.
		Task<(bool IsAct, AskText Reply)> ConverseAsync(string question, CancellationToken ct = default);
	}

	public sealed class PortalAssistant : IPortalAssistant
	{
		/// The page key the panel carries. Not a permission — the portal has one assistant.
		public const string PageKey = "portal.client";

		private static readonly TimeSpan Forget = TimeSpan.FromMinutes(10);

		private readonly IPortalContextAccessor _contexts;
		private readonly IPortalDataService _portal;
		private readonly IEnumerable<IPortalAct> _acts;
		private readonly IMemoryCache _cache;
		private readonly IServiceProvider _sp;
		private readonly ILogger<PortalAssistant>? _log;

		public PortalAssistant(IPortalContextAccessor contexts, IPortalDataService portal, IEnumerable<IPortalAct> acts,
			IMemoryCache cache, IServiceProvider sp, ILogger<PortalAssistant>? log = null)
		{ _contexts = contexts; _portal = portal; _acts = acts; _cache = cache; _sp = sp; _log = log; }

		private static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		private static string Money(decimal v) => v.ToString("#,0.###", CultureInfo.InvariantCulture);

		private static readonly AskText NoIdentity = AskText.Of(
			"لا يمكن التعرّف على حسابك في البوابة الآن؛ سجّل الدخول مرة أخرى.",
			"Your portal account cannot be recognised just now; please sign in again.");
		private static readonly AskText PlanGone = AskText.Of(
			"انتهت صلاحية هذه الخطة أو نُفّذت من قبل؛ اطلبها مرة أخرى.",
			"This plan has expired or was already carried out; ask again.");
		private static readonly AskText NotReady = AskText.Of(
			"لا يمكن تنفيذ هذه الخطة؛ راجع ما هو مُعلَّم فيها.", "This plan cannot be carried out; see what is marked on it.");

		/// The acts this contact may use — the ones whose capability the PortalUsers row grants.
		private IReadOnlyList<IPortalAct> Allowed(PortalContext me)
			=> _acts.Where(a => a.Capability == null || me.Can(a.Capability)).ToList();

		/// Which act a sentence names, among the given ones; null when it names none as an instruction.
		public static IPortalAct? Named(string question, IEnumerable<IPortalAct> acts)
		{
			var list = acts.ToList();
			var named = ActNaming.Pick(question, list.Select(a => new ActNaming.Candidate(a.Key, a.Keywords.ToList(), null, a.Undo == PageUndo.Final)));
			if (!ActNaming.IsAnInstruction(named, question)) return null;
			return list.FirstOrDefault(a => string.Equals(a.Key, named.Key, StringComparison.Ordinal));
		}

		private string Key(int portalUserId, string planId) => "portalplan:" + portalUserId + ":" + planId;

		// ---- the report: where this customer's account stands ----------------------------------
		public async Task<PageReport> ReportAsync(CancellationToken ct = default)
		{
			var me = await _contexts.TryGetCurrentAsync(ct);
			if (me == null) return PageReport.Refuse(AskRefusal.NotPermitted, NoIdentity);
			var home = await _portal.HomeAsync(ct);
			if (home == null) return PageReport.Refuse(AskRefusal.NotPermitted, NoIdentity);

			var figures = new List<PageFigure>();
			var findings = new List<PageFinding>();
			if (me.Can(PortalCapabilities.ViewQuotations))
			{
				figures.Add(new PageFigure("quotes", AskText.Of("عروض أسعار بانتظار ردك", "Quotations awaiting your answer"),
					home.QuotationsAwaitingResponse.ToString(CultureInfo.InvariantCulture), home.QuotationsAwaitingResponse > 0));
				foreach (var q in home.RecentQuotations.Where(q => q.AwaitingResponse))
					findings.Add(new PageFinding(AskText.Of(
						$"عرض السعر {q.Number} بقيمة {Money(q.Total)} بانتظار ردك" + (q.ValidUntil is DateTime v ? $" حتى {v:yyyy-MM-dd}." : "."),
						$"Quotation {q.Number} for {Money(q.Total)} is awaiting your answer" + (q.ValidUntil is DateTime w ? $" until {w:yyyy-MM-dd}." : "."))));
			}
			if (me.Can(PortalCapabilities.ViewInvoices))
			{
				figures.Add(new PageFigure("invoices", AskText.Of("فواتير عليها مبالغ مستحقة", "Invoices with an amount due"),
					home.OutstandingInvoices.ToString(CultureInfo.InvariantCulture)));
				figures.Add(new PageFigure("due", AskText.Of("المبلغ المستحق", "Amount due"), Money(home.OutstandingAmount), home.OutstandingAmount > 0));
			}
			if (me.Can(PortalCapabilities.ViewProjects))
				figures.Add(new PageFigure("projects", AskText.Of("مشاريع جارية", "Active projects"),
					home.ActiveProjects.ToString(CultureInfo.InvariantCulture)));

			// Support requests that wait on the CUSTOMER — the one thing on the desk only they can move.
			var waiting = 0;
			try
			{
				var desk = ActivatorUtilities.CreateInstance<CrmServiceDeskService>(_sp);
				foreach (var t in (await desk.PortalTicketsAsync(me)).Where(t => t.AwaitingYou))
				{
					waiting++;
					findings.Add(new PageFinding(AskText.Of($"طلب الدعم رقم {t.T.ID} ينتظر ردك: {t.T.Subject}",
						$"Support request {t.T.ID} is waiting for your reply: {t.T.Subject}")));
				}
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				// The figures above stand on their own; a desk that cannot be read does not blank the report.
				_log?.LogWarning(ex, "Portal assistant: the support desk could not be read for portal user {User}.", me.PortalUserId);
			}

			var ar = new List<string>();
			var en = new List<string>();
			if (me.Can(PortalCapabilities.ViewQuotations))
			{
				ar.Add(home.QuotationsAwaitingResponse == 0 ? "لا توجد عروض أسعار بانتظار ردك" : $"لديك {home.QuotationsAwaitingResponse} من عروض الأسعار بانتظار ردك");
				en.Add(home.QuotationsAwaitingResponse == 0 ? "no quotation is awaiting your answer" : $"{home.QuotationsAwaitingResponse} quotation(s) await your answer");
			}
			if (me.Can(PortalCapabilities.ViewInvoices))
			{
				ar.Add(home.OutstandingAmount == 0 ? "ولا يوجد مبلغ مستحق عليك" : $"والمستحق عليك {Money(home.OutstandingAmount)} في {home.OutstandingInvoices} فاتورة");
				en.Add(home.OutstandingAmount == 0 ? "nothing is due" : $"{Money(home.OutstandingAmount)} is due on {home.OutstandingInvoices} invoice(s)");
			}
			if (waiting > 0) { ar.Add($"و{waiting} من طلبات الدعم تنتظر ردك"); en.Add($"{waiting} support request(s) wait for your reply"); }

			var spokenEn = string.Join(", ", en);
			return new PageReport
			{
				Answered = true,
				Spoken = ar.Count == 0 ? null : AskText.Of(string.Join("، ", ar) + ".",
					char.ToUpperInvariant(spokenEn[0]) + spokenEn[1..] + "."),
				Figures = figures,
				Findings = findings,
			};
		}

		public async Task<IReadOnlyList<IPortalAct>> ActionsAsync(CancellationToken ct = default)
		{
			var me = await _contexts.TryGetCurrentAsync(ct);
			return me == null ? Array.Empty<IPortalAct>() : Allowed(me);
		}

		// ---- the plan: what it WOULD do, nothing written ------------------------------------------
		public async Task<PagePlan> PlanAsync(string question, CancellationToken ct = default)
		{
			var me = await _contexts.TryGetCurrentAsync(ct);
			if (me == null) return PagePlan.Refuse(PageKey, AskRefusal.NotPermitted, NoIdentity);

			var allowed = Allowed(me);
			var act = Named(question, allowed);
			if (act == null)
			{
				// NAMED, BUT NOT THIS CONTACT'S TO DO. Said plainly rather than "not understood": the
				// customer asked for something real, and the honest answer is who can grant it.
				var withheld = Named(question, _acts.Except(allowed));
				if (withheld != null)
					return PagePlan.Refuse(PageKey, AskRefusal.NotPermitted, AskText.Of(
						$"حسابك في البوابة لا يملك صلاحية «{withheld.Title.Ar}». اطلبها من الشركة التي تتعامل معها.",
						$"Your portal account is not allowed to “{withheld.Title.En}”. Ask the company you deal with to grant it."));

				return PagePlan.Refuse(PageKey, AskRefusal.NotUnderstood, AskText.Of(
						"لم أفهم هذا كطلب أستطيع تنفيذه هنا. هذه أمثلة لما أستطيعه:",
						"I did not understand that as something I can do here. Here is what I can do:"),
					allowed.Select(a => new AskSuggestion { Label = a.Title.ForCulture(CultureInfo.CurrentUICulture), Question = a.Example.ForCulture(CultureInfo.CurrentUICulture) }).ToList());
			}

			var plan = await act.PlanAsync(question, me, ct);
			plan = plan with
			{
				Id = Guid.NewGuid().ToString("N"),
				Page = PageKey,
				ActionKey = act.Key,
				ActionTitle = act.Title,
				Undo = act.Undo,   // stamped from the act's declaration, never chosen by its planner
			};
			if (plan.Ready) _cache.Set(Key(me.PortalUserId, plan.Id), plan, Forget);
			return plan;
		}

		// ---- the run: the only one that writes ----------------------------------------------------
		public async Task<PageDone> RunAsync(string planId, CancellationToken ct = default)
		{
			// RE-RESOLVED, NOT REMEMBERED: the portal row is read again, so a revoked link or a withdrawn
			// capability stops the act here even though the plan was drawn a minute ago.
			var me = await _contexts.TryGetCurrentAsync(ct);
			if (me == null) return Audit(null, null, new PageDone(false, NoIdentity, "not_permitted"));
			if (string.IsNullOrWhiteSpace(planId) || planId.Length > 64) return Audit(me, null, new PageDone(false, PlanGone, "plan_expired"));

			// TAKE, NOT GET — keyed by THIS portal user, so a plan is neither run twice nor run by anyone else.
			var key = Key(me.PortalUserId, planId);
			if (!_cache.TryGetValue(key, out PagePlan? plan) || plan == null) return Audit(me, null, new PageDone(false, PlanGone, "plan_expired"));
			_cache.Remove(key);

			if (!plan.Ready) return Audit(me, plan.ActionKey, new PageDone(false, NotReady, "not_ready"));
			var act = _acts.FirstOrDefault(a => string.Equals(a.Key, plan.ActionKey, StringComparison.Ordinal));
			if (act == null) return Audit(me, plan.ActionKey, new PageDone(false, NotReady, "unknown_action"));
			if (act.Capability != null && !me.Can(act.Capability))
				return Audit(me, act.Key, new PageDone(false, AskText.Of("لم تعد تملك صلاحية هذا الإجراء.", "You no longer hold the right to do this."), "not_permitted"));

			return Audit(me, act.Key, await act.ExecuteAsync(plan, me, ct));
		}

		/// ONE LINE PER ATTEMPT, whatever became of it: the act, the outcome and WHO — the portal user and
		/// their company, never the sentence they typed.
		private PageDone Audit(PortalContext? me, string? act, PageDone done)
		{
			_log?.LogInformation("Portal assistant act {Outcome}: {Act} for portal user {User} of customer {Customer}, company {Company}.",
				done.Ok ? "ran" : (done.Code ?? "refused"), act, me?.PortalUserId, me?.CustomerId, me?.CompanyId);
			return done;
		}

		// ---- the conversation box ----------------------------------------------------------------
		public async Task<(bool IsAct, AskText Reply)> ConverseAsync(string question, CancellationToken ct = default)
		{
			var me = await _contexts.TryGetCurrentAsync(ct);
			if (me == null) return (false, NoIdentity);
			if (Named(question, _acts) != null) return (true, AskText.Of("", ""));   // the plan says the rest, refusal included

			var report = await ReportAsync(ct);
			var can = Allowed(me);
			var ar = (report.Spoken?.Ar ?? "") + (can.Count == 0 ? "" : " أستطيع أيضًا أن أنفّذ لك: " + string.Join("، ", can.Select(a => a.Title.Ar)) + ".");
			var en = (report.Spoken?.En ?? "") + (can.Count == 0 ? "" : " I can also do these for you: " + string.Join(", ", can.Select(a => a.Title.En)) + ".");
			return (false, AskText.Of(ar.Trim(), en.Trim()));
		}

		// ---- reading the sentence: shared by the acts (public static: the tests read them) ---------

		private static readonly Regex Token = new(@"\s_(\d{1,9})\s*$", RegexOptions.CultureInvariant);

		/// The id a pressed choice carries («… _12»). A FILTER over the customer's own rows, never a key.
		public static int? TokenIn(string? question)
		{
			var m = Token.Match(question ?? "");
			return m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
		}

		/// The sentence without a pressed choice's token.
		public static string WithoutToken(string? question) => Token.Replace(question ?? "", "").Trim();

		/// Arabic-Indic and Persian digits as Latin ones.
		public static string LatinDigits(string? s)
		{
			if (string.IsNullOrEmpty(s)) return "";
			var c = s.ToCharArray();
			for (int i = 0; i < c.Length; i++)
			{
				if (c[i] >= '٠' && c[i] <= '٩') c[i] = (char)('0' + (c[i] - '٠'));
				else if (c[i] >= '۰' && c[i] <= '۹') c[i] = (char)('0' + (c[i] - '۰'));
			}
			return new string(c);
		}

		private static readonly Regex DocNo = new(@"(?<![\p{L}\d])([A-Za-z]{1,6}[-/]?)?(\d[\d\-/]*)", RegexOptions.CultureInvariant);

		/// A document number in the sentence — «QT-0012», «0012», «12» — or null.
		public static string? NumberIn(string? question)
		{
			var m = DocNo.Match(LatinDigits(WithoutToken(question)));
			return m.Success ? m.Value.Trim('-', '/') : null;
		}

		/// Whether a stored number is the one said: the same text, or the same trailing figure
		/// («12» is QT-0012, but not QT-0112).
		public static bool SameNumber(string? stored, string? said)
		{
			if (string.IsNullOrWhiteSpace(stored) || string.IsNullOrWhiteSpace(said)) return false;
			if (string.Equals(stored.Trim(), said.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
			static long? Tail(string s)
			{
				var m = Regex.Match(s, @"(\d+)\s*$");
				return m.Success && long.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
			}
			var a = Tail(stored); var b = Tail(said);
			if (a == null || b == null || a != b) return false;
			// A said prefix («QT-12») must agree with the stored one.
			var sp = Regex.Match(said, @"^[A-Za-z]+").Value;
			return sp.Length == 0 || stored.StartsWith(sp, StringComparison.OrdinalIgnoreCase);
		}
	}
}
