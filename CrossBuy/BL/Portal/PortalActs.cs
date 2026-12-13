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
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Portal
{
	// =============================================================================================
	// THE PORTAL'S ACTS — the three things a customer can already do on the portal's own screens,
	// asked for in a sentence instead:
	//
	//   portal.quotation.accept / .reject   Quotations → «قبول» / «رفض»      IPortalDataService.RespondToQuotationAsync
	//   portal.contact.request              Quotations → «اطلب التواصل»      IPortalDataService.RequestContactAsync
	//   portal.support.open                 Support → «طلب جديد»             CrmServiceDeskService.PortalOpenAsync
	//
	// Each is gated by the capability its screen's button needs, and each WRITES ONLY THROUGH THAT
	// SCREEN'S SERVICE, which re-checks identity, capability, ownership and state on its own. Nothing
	// here is a new way to change a row; it is a new way to ask for an existing one.
	//
	// WHAT IS DELIBERATELY NOT HERE. Paying an invoice (the portal takes no payments), uploading a
	// document (no upload exists on the portal, and PortalConversationUiTests forbids one), and
	// changing what the contact may do (that is the company's decision, on the CRM screen).
	// =============================================================================================

	/// <summary>Accept or reject a quotation. One class, two registrations: the rules are identical.</summary>
	public abstract class PortalQuotationAct : IPortalAct
	{
		private readonly IPortalDataService _portal;
		protected PortalQuotationAct(IPortalDataService portal) { _portal = portal; }

		protected abstract bool Accept { get; }
		public abstract string Key { get; }
		public abstract AskText Title { get; }
		public abstract AskText Example { get; }
		public abstract IReadOnlyCollection<string> Keywords { get; }

		/// The Quotations screen's own «قبول/رفض» needs exactly this, and it is not in the default grant.
		public string? Capability => PortalCapabilities.RespondToQuotations;

		/// A contractual answer. The portal offers no way back from it, and neither does the assistant.
		public PageUndo Undo => PageUndo.Final;

		internal static readonly string[] Nouns = { "عرض السعر", "عرض سعر", "العرض", "عرض الاسعار", "quotation", "quote", "offer" };

		protected static IReadOnlyCollection<string> Phrases(IEnumerable<string> verbs)
		{
			var list = new List<string>();
			foreach (var v in verbs) foreach (var n in Nouns) list.Add(v + " " + n);
			return list;
		}

		private static string Money(decimal v) => v.ToString("#,0.###", CultureInfo.InvariantCulture);
		private static readonly AskText FQuote = AskText.Of("عرض السعر", "Quotation");
		private static readonly AskText FDate = AskText.Of("تاريخه", "Date");
		private static readonly AskText FValid = AskText.Of("صالح حتى", "Valid until");
		private static readonly AskText FTotal = AskText.Of("القيمة", "Total");

		public async Task<PagePlan> PlanAsync(string question, PortalContext me, CancellationToken ct = default)
		{
			var all = await _portal.QuotationsAsync(ct);   // already this customer's, already capability-scoped
			var token = PortalAssistant.TokenIn(question);
			var said = token == null ? PortalAssistant.NumberIn(question) : null;

			var matches = token is int id ? all.Where(q => q.Id == id).ToList()
				: said != null ? all.Where(q => PortalAssistant.SameNumber(q.Number, said)).ToList()
				: all.Where(q => q.AwaitingResponse).ToList();

			if (matches.Count == 0)
				return Blocked(said == null && token == null
					? AskText.Of("لا يوجد عرض سعر بانتظار ردك الآن.", "No quotation is awaiting your answer just now.")
					: AskText.Of("لا أجد عرض سعر بهذا الرقم في حسابك.", "I cannot find a quotation with that number on your account."));

			if (matches.Count > 1)
			{
				// NEVER GUESSED: a contractual answer to the wrong offer is the one mistake this act must not make.
				var verb = Accept ? "أقبل" : "أرفض";
				var verbEn = Accept ? "accept" : "reject";
				var ar = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
				return Blocked(AskText.Of("أي عرض تقصد؟ اختره من الأسفل.", "Which quotation do you mean? Pick it below."),
					matches.OrderByDescending(q => q.Date).Take(8).Select(q => new PageChoice(
						q.Number ?? q.Id.ToString(CultureInfo.InvariantCulture),
						Money(q.Total) + (q.ValidUntil is DateTime v ? (ar ? " · حتى " : " · until ") + v.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : ""),
						null,
						(ar ? $"{verb} عرض السعر {q.Number}" : $"{verbEn} quotation {q.Number}") + " _" + q.Id.ToString(CultureInfo.InvariantCulture),
						Initials(q.Number))).ToList());
			}

			var one = matches[0];
			var fields = new List<PagePlanField>
			{
				new("quote", FQuote, one.Number, Problem: Why(one)),
				new("date", FDate, one.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
				new("valid", FValid, one.ValidUntil?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "—"),
				new("total", FTotal, Money(one.Total)),
			};
			return new PagePlan
			{
				Summary = Accept
					? AskText.Of($"قبول عرض السعر {one.Number} بقيمة {Money(one.Total)}. القبول قرار تعاقدي، ولا يمكن التراجع عنه من البوابة.",
						$"Accept quotation {one.Number} for {Money(one.Total)}. Accepting is a contractual decision and cannot be undone from the portal.")
					: AskText.Of($"رفض عرض السعر {one.Number} بقيمة {Money(one.Total)}. لا يمكن التراجع عن الرفض من البوابة.",
						$"Reject quotation {one.Number} for {Money(one.Total)}. A rejection cannot be undone from the portal."),
				Fields = fields,
				Parameters = new Dictionary<string, string?> { ["id"] = one.Id.ToString(CultureInfo.InvariantCulture) },
			};
		}

		/// What stands on the choice card in place of a photo: the number's letters («QT»), else its last digits.
		private static string Initials(string? number)
		{
			var n = (number ?? "").Trim();
			var letters = new string(n.TakeWhile(char.IsLetter).Take(2).ToArray());
			return letters.Length > 0 ? letters.ToUpperInvariant() : (n.Length > 2 ? n[^2..] : n.Length > 0 ? n : "#");
		}

		/// Why this quotation cannot be answered, under its own field — or null when it can.
		private static AskText? Why(PortalQuotation q)
		{
			if (q.CanRespond) return null;
			return q.Status switch
			{
				"Accepted" or "Rejected" or "Converted" => AskText.Of("تمت الإجابة على هذا العرض من قبل.", "This quotation has already been answered."),
				_ => AskText.Of("انتهت صلاحية هذا العرض؛ اطلب التواصل إن أردت عرضًا جديدًا.", "This quotation has expired; request contact if you want a new one."),
			};
		}

		private static PagePlan Blocked(AskText problem, IReadOnlyList<PageChoice>? choices = null) => new()
		{
			Fields = new[] { new PagePlanField("quote", FQuote, null, problem) },
			Choices = choices ?? Array.Empty<PageChoice>(),
		};

		public async Task<PageDone> ExecuteAsync(PagePlan plan, PortalContext me, CancellationToken ct = default)
		{
			if (!int.TryParse(plan.Parameters.GetValueOrDefault("id"), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
				return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			// The screen's own service decides everything again: identity, capability, ownership, state, date.
			var r = await _portal.RespondToQuotationAsync(id, Accept, ct);
			if (r.Ok)
				return new PageDone(true, Accept
					? AskText.Of("سُجِّل قبولك لعرض السعر، وأُبلغ فريق المبيعات.", "Your acceptance of the quotation is recorded and the sales team has been told.")
					: AskText.Of("سُجِّل رفضك لعرض السعر.", "Your rejection of the quotation is recorded."), "ok", id, "/ClientPortal/Quotations");

			return new PageDone(false, r.Code switch
			{
				PortalDecisionResult.AlreadyDecided => AskText.Of("تمت الإجابة على هذا العرض من قبل.", "This quotation has already been answered."),
				PortalDecisionResult.Expired => AskText.Of("انتهت صلاحية هذا العرض.", "This quotation has expired."),
				PortalDecisionResult.NotPermitted => AskText.Of("حسابك لا يملك صلاحية الرد على عروض الأسعار.", "Your account may not answer quotations."),
				PortalDecisionResult.Unavailable => AskText.Of("الخدمة غير متاحة الآن؛ حاول لاحقًا.", "The service is unavailable just now; try later."),
				_ => AskText.Of("لا أجد هذا العرض في حسابك.", "I cannot find this quotation on your account."),
			}, r.Code);
		}
	}

	public sealed class PortalQuotationAcceptAct : PortalQuotationAct
	{
		public PortalQuotationAcceptAct(IPortalDataService portal) : base(portal) { }
		protected override bool Accept => true;
		public override string Key => "portal.quotation.accept";
		public override AskText Title => AskText.Of("قبول عرض سعر", "Accept a quotation");
		public override AskText Example => AskText.Of("أقبل عرض السعر", "Accept the quotation");
		public override IReadOnlyCollection<string> Keywords { get; } = Phrases(new[]
			{ "اقبل", "أقبل", "قبول", "وافق على", "اوافق على", "أوافق على", "موافق على", "accept", "approve" });
	}

	public sealed class PortalQuotationRejectAct : PortalQuotationAct
	{
		public PortalQuotationRejectAct(IPortalDataService portal) : base(portal) { }
		protected override bool Accept => false;
		public override string Key => "portal.quotation.reject";
		public override AskText Title => AskText.Of("رفض عرض سعر", "Reject a quotation");
		public override AskText Example => AskText.Of("ارفض عرض السعر", "Reject the quotation");
		/// «لا أوافق على العرض» is here as a whole phrase: ActNaming prefers the reading that keeps the
		/// negator, so it lands on REJECT and never on the accept act's «أوافق على العرض».
		public override IReadOnlyCollection<string> Keywords { get; } = Phrases(new[]
			{ "ارفض", "أرفض", "رفض", "لا اوافق على", "لا أوافق على", "مش موافق على", "غير موافق على", "reject", "decline", "refuse" });
	}

	/// <summary>Ask the company to get in touch — optionally about one quotation.</summary>
	public sealed class PortalContactAct : IPortalAct
	{
		private readonly IPortalDataService _portal;
		public PortalContactAct(IPortalDataService portal) { _portal = portal; }

		public string Key => "portal.contact.request";
		/// The Quotations screen's «اطلب التواصل» needs this, and it is not in the default grant.
		public string? Capability => PortalCapabilities.RequestContact;
		/// Staff handle the request and close it; asking to be called changes nothing else.
		public PageUndo Undo => PageUndo.Correctable;
		public AskText Title => AskText.Of("طلب التواصل معي", "Ask to be contacted");
		public AskText Example => AskText.Of("اطلب أن يتواصلوا معي بخصوص عرض السعر", "Ask them to contact me about the quotation");

		public IReadOnlyCollection<string> Keywords { get; } = new[]
		{
			"اطلب التواصل", "أطلب التواصل", "طلب تواصل", "اطلب اتصال", "أطلب اتصال", "يتواصلوا معي", "تواصلوا معي", "يتصلوا بي",
			"اتصلوا بي", "يكلمني حد", "حد يكلمني", "احد يكلمني", "أحد يكلمني", "يتصل بي احد", "كلموني",
			"contact me", "call me", "get in touch with me", "someone to call me", "request contact",
		};

		private static readonly Regex About = new(@"(?:بخصوص|بشأن|حول|عن|about|regarding)\s+(.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

		/// The quotation reference, which the plan already carries in its own field («عرض السعر 2006»).
		private static readonly Regex QuoteRef = new(
			@"(?:عرض\s*(?:ال)?سعر|عروض\s*(?:ال)?اسعار|العرض|quotation|quote|offer)\s*(?:رقم|no\.?|number|#)?\s*(?:[A-Za-z]{1,6}[-/]?)?\d[\d\-/]*",
			RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

		/// The customer's own words after «بخصوص / عن / about», without the quotation reference, or null.
		/// «بخصوص عرض السعر 2006 لتعديل الكمية» leaves «لتعديل الكمية» — staff see the quotation beside it.
		public static string? MessageIn(string? question)
		{
			var m = About.Match(PortalAssistant.LatinDigits(PortalAssistant.WithoutToken(question)));
			if (!m.Success) return null;
			var text = QuoteRef.Replace(m.Groups[1].Value, " ");
			text = Regex.Replace(text, @"\s+", " ").Trim().Trim('.', '؟', '?', '!', '،', ',').Trim();
			return string.IsNullOrWhiteSpace(text) ? null : text;
		}

		private static readonly AskText FAbout = AskText.Of("بخصوص عرض السعر", "About quotation");
		private static readonly AskText FMessage = AskText.Of("رسالتك", "Your message");

		public async Task<PagePlan> PlanAsync(string question, PortalContext me, CancellationToken ct = default)
		{
			var said = PortalAssistant.NumberIn(question);
			PortalQuotation? quote = null;
			AskText? problem = null;
			if (said != null)
			{
				// CHECKED, NOT TRUSTED — against the customer's own visible quotations, as the service will.
				var all = await _portal.QuotationsAsync(ct);
				quote = all.FirstOrDefault(q => PortalAssistant.SameNumber(q.Number, said));
				if (quote == null) problem = AskText.Of("لا أجد عرض سعر بهذا الرقم في حسابك.", "I cannot find a quotation with that number on your account.");
			}

			var message = MessageIn(question);
			var ar = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			var parameters = new Dictionary<string, string?> { ["message"] = message };
			if (quote != null) parameters["quote"] = quote.Id.ToString(CultureInfo.InvariantCulture);
			return new PagePlan
			{
				Summary = AskText.Of(
					"سيصل طلبك إلى فريق الشركة ليتواصلوا معك" + (quote != null ? $" بخصوص عرض السعر {quote.Number}." : "."),
					"Your request will reach the company's team so they get in touch with you" + (quote != null ? $" about quotation {quote.Number}." : ".")),
				Fields = new[]
				{
					new PagePlanField("quote", FAbout, said == null ? (ar ? "لا عرض محدد" : "No particular quotation") : quote?.Number ?? said, problem),
					new PagePlanField("message", FMessage, message ?? (ar ? "بلا رسالة" : "No message")),
				},
				Parameters = parameters,
			};
		}

		public async Task<PageDone> ExecuteAsync(PagePlan plan, PortalContext me, CancellationToken ct = default)
		{
			int? quote = int.TryParse(plan.Parameters.GetValueOrDefault("quote"), NumberStyles.None, CultureInfo.InvariantCulture, out var q) ? q : null;
			var r = await _portal.RequestContactAsync(quote, plan.Parameters.GetValueOrDefault("message"), ct);
			if (r.Ok)
				return new PageDone(true, AskText.Of("وصل طلبك، وسيتواصل معك فريق الشركة.", "Your request has arrived; the company's team will get in touch."), "ok", null, "/ClientPortal/Quotations");
			return new PageDone(false, r.Code switch
			{
				PortalDecisionResult.AlreadyRequested => AskText.Of("لديك طلب تواصل مفتوح بخصوص هذا بالفعل؛ سيتواصل معك الفريق.", "You already have an open request about this; the team will get in touch."),
				PortalDecisionResult.NotPermitted => AskText.Of("حسابك لا يملك صلاحية طلب التواصل.", "Your account may not request contact."),
				_ => AskText.Of("لا أجد عرض السعر هذا في حسابك.", "I cannot find that quotation on your account."),
			}, r.Code);
		}
	}

	/// <summary>Open a support request with the customer's own description.</summary>
	public sealed class PortalSupportAct : IPortalAct
	{
		private readonly IServiceProvider _sp;
		public PortalSupportAct(IServiceProvider sp) { _sp = sp; }

		public string Key => "portal.support.open";
		/// The Support screen's «طلب جديد» needs only a portal identity, so this needs nothing more.
		public string? Capability => null;
		/// Staff answer and close it; the customer can add to it on its page.
		public PageUndo Undo => PageUndo.Correctable;
		public AskText Title => AskText.Of("فتح طلب دعم", "Open a support request");
		public AskText Example => AskText.Of("افتح طلب دعم: الفاتورة الأخيرة فيها خطأ في الكمية", "Open a support request: the last invoice has a wrong quantity");

		public IReadOnlyCollection<string> Keywords { get; } = new[]
		{
			"افتح طلب دعم", "طلب دعم جديد", "افتح تذكرة", "اعمل تذكرة", "افتح بلاغ", "سجل شكوى", "قدم شكوى", "اقدم شكوى", "أقدم شكوى",
			"عندي مشكلة في", "عندي مشكله في", "عندي شكوى", "عندي مشكلة مع", "لدي مشكلة في", "فيه مشكلة في",
			"open a support request", "open a ticket", "raise a ticket", "report a problem", "i have a problem with", "file a complaint",
		};

		private static readonly Regex Lead = new(
			@"^\s*(?:من فضلك\s+|لو سمحت\s+|ممكن\s+|please\s+)?(?:افتح|اعمل|سجل|قدم|اقدم|أقدم|open|raise|file)\s+(?:لي\s+)?(?:طلب دعم(?: جديد)?|تذكرة|بلاغ|شكوى|a support request|a ticket|a complaint)\s*(?:بخصوص|بشأن|عن|about|regarding)?\s*",
			RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

		/// What the customer says is wrong: the words after a colon, else the sentence without its
		/// «افتح طلب دعم» opening. «عندي مشكلة في الفاتورة» is itself the description.
		public static string BodyIn(string? question)
		{
			var s = PortalAssistant.WithoutToken(question).Trim();
			var colon = s.IndexOfAny(new[] { ':', '：' });
			var body = colon >= 0 ? s[(colon + 1)..] : Lead.Replace(s, "");
			return body.Trim().Trim('.', '،', ',', '-', '—').Trim();
		}

		/// A subject a person on the desk can scan: the description's first words, at most 80 characters.
		public static string SubjectOf(string body)
		{
			var words = body.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
			var s = string.Join(" ", words.Take(8));
			return s.Length <= 80 ? s : s[..80].TrimEnd() + "…";
		}

		private static readonly AskText FSubject = AskText.Of("العنوان", "Subject");
		private static readonly AskText FBody = AskText.Of("وصف المشكلة", "Description");

		public Task<PagePlan> PlanAsync(string question, PortalContext me, CancellationToken ct = default)
		{
			var body = BodyIn(question);
			AskText? problem = body.Length < 5
				? AskText.Of("اكتب وصف المشكلة بعد النقطتين، مثل: افتح طلب دعم: الفاتورة الأخيرة فيها خطأ في الكمية.",
					"Write what is wrong after a colon, e.g.: open a support request: the last invoice has a wrong quantity.")
				: null;
			var subject = problem == null ? SubjectOf(body) : null;
			return Task.FromResult(new PagePlan
			{
				Summary = AskText.Of("سيُفتح طلب دعم باسمك ويصل إلى فريق خدمة العملاء، وتتابعه من صفحة الدعم.",
					"A support request will be opened in your name for the customer-service team; follow it on the Support page."),
				Fields = new[]
				{
					new PagePlanField("subject", FSubject, subject),
					new PagePlanField("body", FBody, problem == null ? body : null, problem),
				},
				Parameters = new Dictionary<string, string?> { ["subject"] = subject, ["body"] = body },
			});
		}

		public async Task<PageDone> ExecuteAsync(PagePlan plan, PortalContext me, CancellationToken ct = default)
		{
			// The Support screen's own path (ClientPortalController.OpenRequest builds the desk the same way).
			var desk = ActivatorUtilities.CreateInstance<CrmServiceDeskService>(_sp);
			var (ok, code, id) = await desk.PortalOpenAsync(me, plan.Parameters.GetValueOrDefault("subject"), plan.Parameters.GetValueOrDefault("body"), null);
			if (ok)
				return new PageDone(true, AskText.Of($"فُتح طلب الدعم رقم {id}، وسيرد عليك الفريق في صفحته.", $"Support request {id} is open; the team will answer you on its page."),
					"ok", id, "/ClientPortal/Support/" + id.ToString(CultureInfo.InvariantCulture));
			return new PageDone(false, code switch
			{
				"busy" => AskText.Of("فتحت طلبات كثيرة في وقت قصير؛ انتظر قليلًا ثم حاول.", "You opened many requests in a short time; wait a little and try again."),
				"subject" or "body" => AskText.Of("وصف المشكلة قصير جدًا.", "The description is too short."),
				_ => AskText.Of("تعذّر فتح الطلب الآن؛ حاول لاحقًا.", "The request could not be opened just now; try later."),
			}, code);
		}
	}
}
