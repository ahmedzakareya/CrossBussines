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
	// AFTER THE TREATMENT, on the plans screen (dental phase 3g, commit f90b9df5) — the care-instructions message.
	//
	//   · «أي جلسات لم تُرسل تعليماتها؟»            → the signed sessions with care instructions and whether the
	//     patient was told by SMS, and if not, whether the message can reach them.
	//   · «أبلغ المريض بتعليمات الجلسة DS-000002» → the act: one AfterCare SMS saying the instructions wait in the
	//     patient portal. The SMS carries NO clinical text (the hospital tab's rule); the plan says so.
	//
	// HospitalDentalAfterCareService.SendAsync decides — authority (book), instructions present, once per session,
	// template switched off, mobile and opt-out — and asks it all again on confirm. This layer reads the same checks
	// into the plan, in the queue's order (DentalRecallPage.OutcomeOf), so a skip is said before the confirm.
	// =================================================================================================
	public static class DentalAfterCare
	{
		internal static HospitalDentalAfterCareService Svc(IServiceProvider sp) => ActivatorUtilities.CreateInstance<HospitalDentalAfterCareService>(sp);

		public sealed record Session(int Id, string SessionNo, int PatientId, string Patient, string PatientEn, string Mrn, string? Photo, DateTime At, string Outcome, IReadOnlyList<string> PlanNos)
		{
			public string PatientName(bool ar) => ar ? Patient : DisplayName.Or(PatientEn, Patient);
			/// Older than the portal shows: the message would point at instructions the patient can no longer see there.
			public bool PastPortal(DateTime nowUtc) => At < nowUtc.AddDays(-HospitalDentalAfterCareRules.PortalDays);
		}

		/// The signed sessions of the last 60 days that carry care instructions, newest first, each with what its message would do.
		internal static async Task<IReadOnlyList<Session>> SessionsAsync(IServiceProvider sp, BusinessContext ctx, DateTime nowUtc, CancellationToken ct)
		{
			var db = sp.GetRequiredService<CrossDbContext>();
			try
			{
				var since = nowUtc.AddDays(-60);
				var rows = await (from s in db.Set<HospitalDentalSession>().AsNoTracking()
								  join p in db.HospitalPatients.AsNoTracking() on s.PatientId equals p.ID
								  where s.CompanyId == ctx.CompanyId && s.SessionAt >= since && s.PostOpInstructions != null && s.PostOpInstructions != ""
								  orderby s.SessionAt descending
								  select new { s.ID, s.SessionNo, s.PatientId, p.Name, p.NameEn, p.Mrn, p.PhotoPath, p.Phone, s.SessionAt }).Take(200).ToListAsync(ct);
				if (rows.Count == 0) return Array.Empty<Session>();
				// step 4: the after-care list the assistant reads - a restricted file by its number only (its phone still decides whether a text can go)
				var mask = await HospitalNameMask.ForAsync(db, sp.GetRequiredService<IHospitalAccessService>(), ctx, ct);
				var sent = await Svc(sp).SentAsync(ctx, rows.Select(r => r.ID).ToList(), ct);
				var ids = rows.Select(r => r.PatientId).Distinct().ToList();
				var opted = (await db.Set<HospitalSmsOptOut>().AsNoTracking().Where(o => o.CompanyId == ctx.CompanyId && ids.Contains(o.PatientId)).Select(o => o.PatientId).ToListAsync(ct)).ToHashSet();
				bool off = await db.Set<HospitalSmsTemplate>().AsNoTracking().AnyAsync(t => t.CompanyId == ctx.CompanyId && t.Kind == HospitalSmsKind.AfterCare && !t.IsActive, ct);
				// The patient's plans, so a sentence may name the plan instead of the session.
				var plans = await db.Set<HospitalDentalPlan>().AsNoTracking().Where(x => x.CompanyId == ctx.CompanyId && ids.Contains(x.PatientId))
					.Select(x => new { x.PatientId, x.PlanNo }).ToListAsync(ct);
				return rows.Select(r => new Session(r.ID, r.SessionNo, r.PatientId, mask.Name(r.PatientId, r.Name), r.NameEn == null ? null! : mask.NameEn(r.PatientId, r.NameEn), r.Mrn, mask.Detail(r.PatientId, r.PhotoPath), r.SessionAt,
					DentalRecallPage.OutcomeOf(sent.Contains(r.ID), off, opted.Contains(r.PatientId), r.Phone),
					plans.Where(x => x.PatientId == r.PatientId).Select(x => x.PlanNo).ToList())).ToList();
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return Array.Empty<Session>(); }
		}

		/// <summary>Does the sentence speak of the care instructions? Exposed for the tests.</summary>
		public static bool AsksAfterCare(string? question)
			=> ArabicText.Words(question).Any(w => w.Contains("تعليمات", StringComparison.Ordinal) || w.Contains("ارشادات", StringComparison.Ordinal)
				|| w is "aftercare" or "after-care" or "instructions" or "postop" or "post-op");

		/// <summary>The sessions a sentence names: the session number, else the patient's file number, else a plan of theirs. Exposed for the tests.</summary>
		public static IReadOnlyList<Session> Named(string? question, IReadOnlyList<Session> sessions)
		{
			var bySession = sessions.Where(s => ArabicText.SaysCode(question, s.SessionNo)).ToList();
			if (bySession.Count > 0) return bySession;
			var byMrn = sessions.Where(s => ArabicText.SaysCode(question, s.Mrn)).ToList();
			if (byMrn.Count > 0) return byMrn;
			return sessions.Where(s => s.PlanNos.Any(no => ArabicText.SaysCode(question, no))).ToList();
		}

		internal static AskText Refusal(HospitalResult r) => r.Error switch
		{
			HospitalDentalAfterCareRules.NoInstructions => AskText.Of("لا تعليمات رعاية في هذه الجلسة", "this session has no care instructions"),
			HospitalDentalAfterCareRules.Already => AskText.Of("كُتبت رسالة التعليمات لهذه الجلسة من قبل", "the instructions message for this session was already written"),
			HospitalDentalAfterCareRules.Off => AskText.Of("رسالة التعليمات موقوفة من شاشة الرسائل القصيرة", "the instructions message is turned off on the SMS screen"),
			_ => DentalRecallPage.Refusal(r),
		};

		internal static AskText Why(string outcome) => outcome switch
		{
			DentalRecallPage.Already => AskText.Of("كُتبت رسالة التعليمات من قبل", "the instructions message was already written"),
			DentalRecallPage.Off => AskText.Of("رسالة التعليمات موقوفة من شاشة الرسائل القصيرة", "the instructions message is turned off on the SMS screen"),
			_ => DentalRecallPage.Why(outcome),
		};

		/// The plans-screen answer about the care instructions, or null when the sentence is not about them.
		internal static async Task<PageAnswer?> AnswerAsync(IServiceProvider sp, BusinessContext ctx, string question, bool ar, CancellationToken ct)
		{
			if (!AsksAfterCare(question)) return null;
			var all = await SessionsAsync(sp, ctx, DateTime.UtcNow, ct);
			var named = Named(question, all);
			var list = named.Count > 0 ? named : all;
			if (list.Count == 0)
				return new PageAnswer { Answered = true, Spoken = AskText.Of("لا جلسة موقّعة فيها تعليمات رعاية في آخر 60 يومًا.", "No signed session with care instructions in the last 60 days.") };
			int waiting = list.Count(s => s.Outcome == DentalRecallPage.Ready);
			return new PageAnswer
			{
				Answered = true,
				Spoken = AskText.Of(
					$"جلسات فيها تعليمات رعاية: {list.Count}؛ لم يُبلَّغ مريضها برسالة ويمكن إبلاغه: {waiting}.",
					$"Sessions with care instructions: {list.Count}; not yet told by SMS and reachable: {waiting}."),
				Facts = list.Take(15).Select(s => ar
					? $"• ⁦{s.SessionNo}⁩ — {s.Patient} ({s.Mrn}) — ⁦{s.At.ToLocalTime():yyyy-MM-dd}⁩ — {Why(s.Outcome).Ar}"
					: $"• {s.SessionNo} — {s.PatientName(false)} ({s.Mrn}) — {s.At.ToLocalTime():yyyy-MM-dd} — {Why(s.Outcome).En}").ToList(),
				Notes = AskText.Of($"الرسالة لا تحمل نصًا طبيًا: تقول فقط إن التعليمات في بوابة المريض، والبوابة تعرض جلسات آخر {HospitalDentalAfterCareRules.PortalDays} يومًا.",
					$"The message carries no clinical text: it only says the instructions wait in the patient portal, which shows the sessions of the last {HospitalDentalAfterCareRules.PortalDays} days."),
			};
		}
	}

	public sealed class DentalAfterCareSendAction : IPageAction
	{
		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public DentalAfterCareSendAction(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => DentalPlansPage.PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		/// SendAsync asks `book`, the same as the session card's button.
		public string Action => HospitalActions.Book;
		public string Key => "dental.aftercare.send";
		/// A queued message can be cancelled on the SMS screen until the provider sends it.
		public PageUndo Undo => PageUndo.Correctable;
		public AskText Title => AskText.Of("إبلاغ المريض بتعليمات ما بعد العلاج", "Tell the patient about the care instructions");
		public AskText Example => AskText.Of("أبلغ المريض بتعليمات الجلسة DS-000002", "Text the patient the care instructions for session DS-000002");

		/// <summary>EVERY PHRASE SAYS A VERB OF TELLING WITH «التعليمات» OR "instructions".</summary>
		/// The patient, for a sentence that names them instead of the session or file number. Narrow's rule.
		public IReadOnlyList<PageField> Reads => PageSubject.PatientOnly;

		public IReadOnlyCollection<string> Keywords => new[]
		{
			"ابلغ المريض بالتعليمات", "ابلغ المريض بتعليمات", "ارسل رساله التعليمات", "ارسل التعليمات", "ابعت رساله التعليمات", "ابعت التعليمات", "ابعتله التعليمات",
			"بلغ المريض بالتعليمات", "ارسل تعليمات ما بعد العلاج",
			"send the care instructions", "text the care instructions", "send the aftercare message", "send the instructions message", "tell the patient by sms",
		};

		public IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("افتح «خطط العلاج» ثم الخطة، ثم بطاقة «جلسات العلاج».", "Open “Treatment plans”, then the plan, then the “Treatment sessions” card."),
			AskText.Of("بجوار كل جلسة فيها تعليمات زر «إبلاغ المريض برسالة نصية».", "Each session with instructions has a “Tell the patient by SMS” button."),
		};

		private static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		private static readonly AskText FSession = AskText.Of("الجلسة", "Session");
		private static readonly AskText FMsg = AskText.Of("الرسالة", "Message");
		private static readonly AskText NoCompany = AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request.");

		private PagePlan Blocked(AskText label, AskText problem, IReadOnlyList<PageChoice>? choices = null, params PagePlanField[] before)
			=> new()
			{
				Page = Page,
				Fields = before.Append(new PagePlanField("blocked", label, null, problem)).ToList(),
				Choices = choices ?? Array.Empty<PageChoice>(),
			};

		private static int? Pressed(string q)
		{
			var m = Regex.Match(q, @"_p(\d{1,9})\b");
			return m.Success && int.TryParse(m.Groups[1].Value, out var id) ? id : null;
		}

		public Task<PagePlan> PlanAsync(string question, AskScope scope, CancellationToken ct = default)
			=> PlanAsync(question, PageReading.Nothing, scope, ct);

		public async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);
			var q = question ?? "";
			bool ar = IsAr;
			var now = DateTime.UtcNow;
			var all = await DentalAfterCare.SessionsAsync(_sp, ctx, now, ct);
			if (all.Count == 0)
				return Blocked(FSession, AskText.Of("لا جلسة موقّعة فيها تعليمات رعاية في آخر 60 يومًا.", "No signed session with care instructions in the last 60 days."));

			DentalAfterCare.Session? one = null;
			IReadOnlyList<DentalAfterCare.Session> offer = all.Where(s => s.Outcome == DentalRecallPage.Ready).ToList();
			if (Pressed(q) is int id) one = all.FirstOrDefault(s => s.Id == id);
			else
			{
				var named = PageSubject.Narrow(DentalAfterCare.Named(q, all).ToList(), (reading ?? PageReading.Nothing).Said(PageSubject.PatientKey),
					f => f, f => all.Where(s => PageSubject.NameIs(f, s.Patient, s.PatientEn)).ToList());
				if (named.Count == 1) one = named[0];
				else if (named.Count > 1) offer = named;
			}

			if (one == null)
			{
				if (offer.Count == 0)
					return Blocked(FSession, AskText.Of("كل جلسة فيها تعليمات أُبلغ مريضها، أو لا تصله رسالة.", "Every session with instructions has been told, or its patient cannot get a message."));
				return Blocked(FSession, AskText.Of("أي جلسة؟ هذه جلسات فيها تعليمات رعاية:", "Which session? These have care instructions:"),
					offer.Take(12).Select(s => new PageChoice(
						Label: s.SessionNo + " · " + s.PatientName(ar),
						Detail: s.Mrn + " · " + s.At.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " · " + (ar ? DentalAfterCare.Why(s.Outcome).Ar : DentalAfterCare.Why(s.Outcome).En),
						Photo: s.Photo ?? string.Empty,
						Question: q.Trim() + " _p" + s.Id.ToString(CultureInfo.InvariantCulture),
						Initials: HospitalUi.Initials(s.Patient))).ToList());
			}

			var keep = new List<PagePlanField>
			{
				new("session", FSession, one.SessionNo, Detail: one.At.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
				new("patient", AskText.Of("المريض", "Patient"), one.PatientName(ar), Detail: one.Mrn),
			};
			if (one.Outcome != DentalRecallPage.Ready)
				return Blocked(FMsg, AskText.Of(DentalAfterCare.Why(one.Outcome).Ar + ".", DentalAfterCare.Why(one.Outcome).En + "."), null, keep.ToArray());
			if (one.PastPortal(now))
				keep.Add(new PagePlanField("portal", AskText.Of("تنبيه", "Note"), ar
					? $"الجلسة أقدم من {HospitalDentalAfterCareRules.PortalDays} يومًا، والبوابة لا تعرض تعليماتها بعد ذلك."
					: $"The session is older than {HospitalDentalAfterCareRules.PortalDays} days; the portal no longer shows its instructions."));
			keep.Add(new PagePlanField("entry", AskText.Of("ما سيُحفظ", "What will be saved"), ar
				? "رسالة قصيرة في الطابور تقول إن تعليمات العلاج في بوابة المريض — بلا أي نص طبي. مرة واحدة لكل جلسة."
				: "One SMS in the queue saying the treatment instructions wait in the patient portal — with no clinical text. Once per session."));
			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"ستُرسل رسالة التعليمات إلى {one.Patient} عن الجلسة ⁦{one.SessionNo}⁩. تُلغى من شاشة الرسائل القصيرة ما دامت في الطابور.",
					$"The instructions message will go to {one.PatientName(false)} for session {one.SessionNo}. It can be cancelled on the SMS screen while queued."),
				Fields = keep,
				Parameters = new Dictionary<string, string?> { ["session"] = one.Id.ToString(CultureInfo.InvariantCulture), ["no"] = one.SessionNo },
			};
		}

		public async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			if (!int.TryParse(plan.Parameters.GetValueOrDefault("session"), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
				return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");
			var no = plan.Parameters.GetValueOrDefault("no") ?? "";
			// The service asks everything again — authority, instructions, once per session, template, mobile, opt-out.
			var r = await DentalAfterCare.Svc(_sp).SendAsync(ctx, id, ctx.EmployeeId, DateTime.UtcNow, ct);
			if (!r.Ok)
			{
				var why = DentalAfterCare.Refusal(r);
				return new PageDone(false, AskText.Of($"لم تُرسل رسالة التعليمات ({no}): {why.Ar}.", $"The instructions message was not sent ({no}): {why.En}."), r.Error);
			}
			return new PageDone(true, AskText.Of($"دخلت رسالة التعليمات الطابور ({no}).", $"The instructions message is queued ({no})."), null, r.Id, null);
		}
	}
}
