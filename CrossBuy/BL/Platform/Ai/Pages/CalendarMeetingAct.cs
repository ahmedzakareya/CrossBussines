using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.TasksCalendar;
using CrossBuy.BL.TasksHub;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// THE CALENDAR, read aloud — and a meeting, said instead of typed.
	//
	//   · «احجز اجتماعًا مع فريق المبيعات غدًا الساعة 10»  → an event tomorrow 10:00–11:00, the team invited.
	//   · "schedule a meeting with Mona and Karim on Thursday at 14:30 about the budget"
	//
	// Found by the agent evaluation set (gap.staff-15): asked for, and the assistant could only refuse.
	//
	// THE SCREEN'S RULES, NOT A SOFTER COPY OF THEM (CalendarController.Save).
	//   · Authority: Calendar `create` — CalendarController.Save asks CanAsync(ctx, Create) of a new event,
	//     and the assistant's door (CalendarAiController.AiRun) asks it again.
	//   · Writer: ICalendarService.SaveAsync — the only writer of an event, its attendees and its events.
	//   · What follows a save: ICalendarInvitations — the bell to each attendee, the e-mail invitation with
	//     its .ics, the refetch signal. Moved out of the controller for this, so both use one copy.
	//   · Scope: Personal, the screen's default. A company-wide event stays on the screen.
	//
	// NOTHING IS GUESSED THAT THE PERSON WOULD HAVE TO TYPE. No hour, no plan — «غدًا» alone is not a time.
	// An hour already gone is refused. A name that fits more than one person is offered as a choice.
	// The length, when not said, is the screen's own (an hour; CalendarInvitations reads end = start + 1h),
	// and the plan says it, so nobody finds out from the invitation.
	// =================================================================================================
	public sealed class CalendarPage : IPageAi
	{
		public const string PageKey = "calendar.events";
		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;
		public CalendarPage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeCalendar;
		public string Action => "read";
		public AskText Title => AskText.Of("التقويم", "Calendar");
		private static Screen Me => Screen.At("Calendar", "Index");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		private static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		private static string N(int v) => v.ToString(CultureInfo.InvariantCulture);

		/// The caller's own next seven days, as the calendar screen lists them for them (ICalendarService.ListAsync).
		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx?.EmployeeId is not int me || me <= 0)
				return new PageReport { Answered = true, Spoken = AskText.Of("لا يوجد موظف مرتبط بهذا الحساب.", "No employee is linked to this account.") };
			// §16 0.2: "the next seven days" are the company's days; the window is asked for in UTC and the times
			// read back (the feed sends UTC with a "Z") are told in the company's zone.
			var zone = await CalendarMeetingZone.OfAsync(_sp, scope.CompanyId, ct);
			var from = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone).Date;
			var rows = (await _sp.GetRequiredService<ICalendarService>().ListAsync(scope.CompanyId, me,
					DateTime.SpecifyKind(CrossBuy.BL.TasksCalendar.TaskCalendarTime.LocalWallClockToUtc(from, zone), DateTimeKind.Utc),
					DateTime.SpecifyKind(CrossBuy.BL.TasksCalendar.TaskCalendarTime.LocalWallClockToUtc(from.AddDays(7), zone), DateTimeKind.Utc)))
				.OrderBy(e => e.start).ToList();
			return new PageReport
			{
				Answered = true,
				Spoken = rows.Count == 0
					? AskText.Of("لا مواعيد في تقويمك خلال الأيام السبعة القادمة.", "Nothing on your calendar in the next seven days.")
					: AskText.Of($"في تقويمك خلال الأيام السبعة القادمة: {N(rows.Count)}.", $"{N(rows.Count)} item(s) on your calendar in the next seven days."),
				Figures = new List<PageFigure> { new("next7", AskText.Of("الأيام السبعة القادمة", "Next seven days"), N(rows.Count)) },
				Findings = rows.Take(5).Select(e =>
				{
					var when = e.allDay ? e.start[..Math.Min(10, e.start.Length)] : CalendarMeetingZone.Told(e.start, zone);
					return new PageFinding(AskText.Of($"⁦{when}⁩ — {e.title}", $"{when} — {e.title}"));
				}).ToList(),
			};
		}
	}

	// «احجز اجتماعًا مع فريق المبيعات غدًا الساعة 10»
	/// §16 0.2: the company's calendar zone for the meeting act and its report (CalendarZone's order).
	internal static class CalendarMeetingZone
	{
		public static Task<TimeZoneInfo> OfAsync(IServiceProvider sp, int companyId, CancellationToken ct)
			=> CrossBuy.BL.TasksCalendar.CalendarZone.ForCompanyAsync(sp.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>(),
				sp.GetService<Microsoft.Extensions.Configuration.IConfiguration>(), companyId, null, ct);

		/// A feed time ("…Z") told as "yyyy-MM-dd HH:mm" in the zone; a value it cannot read is shown as sent.
		public static string Told(string iso, TimeZoneInfo zone)
			=> DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var u)
				? TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(u, DateTimeKind.Utc), zone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
				: iso.Replace('T', ' ')[..Math.Min(16, iso.Length)];
	}

	public sealed class CalendarMeetingAction : IPageAction
	{
		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public CalendarMeetingAction(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => CalendarPage.PageKey;
		public IReadOnlyCollection<string> AlsoOn => Array.Empty<string>();
		public string Module => EntityRegistry.ScopeCalendar;
		/// CalendarController.Save asks `create` of a new event.
		public string Action => "create";
		public string Key => "calendar.meeting";
		/// The owner edits or deletes it on the calendar; the attendees are told again when it changes.
		public PageUndo Undo => PageUndo.Reversible;
		public AskText Title => AskText.Of("حجز اجتماع في التقويم", "Book a meeting on the calendar");
		public AskText Example => AskText.Of("احجز اجتماعًا مع فريق المبيعات غدًا الساعة 10", "Schedule a meeting with the sales team tomorrow at 10");

		/// <summary>EVERY PHRASE CARRIES «اجتماع» / "meeting".</summary>
		/// <remarks>«احجز موعد» is a clinic appointment, and «مع» alone is every second sentence.</remarks>
		/// Who and what, for a sentence without «مع» / "with" or «بخصوص» / "about". Used only when the act's own
		/// WhoIn / TopicIn found none; the names still go through the same matching as typed ones.
		public IReadOnlyList<PageField> Reads => new[] { Attendees, Topic };
		public const string AttendeesKey = "attendees";
		public const string TopicKey = "topic";
		private static readonly PageField Attendees = new(
			AttendeesKey,
			AskText.Of("المدعوون", "Attendees"),
			AskText.Of(
				"أسماء الأشخاص أو الفريق المدعوين كما كتبها الشخص. ليس اليوم ولا الساعة ولا موضوع الاجتماع.",
				"The people or the team invited, exactly as written. Not the day, not the hour, not the subject. "
				+ "Example: in «اجتماع لمنى وكريم بكرة الساعة 10» it is «منى وكريم»."));
		private static readonly PageField Topic = new(
			TopicKey,
			AskText.Of("الموضوع", "Subject"),
			AskText.Of(
				"موضوع الاجتماع بكلمات الشخص. ليس أسماء المدعوين ولا الوقت. إن لم يُذكر موضوع فاترك الحقل فارغًا.",
				"What the meeting is about, in the person's own words. Not the names, not the time. If no subject is said, answer null."));

		public IReadOnlyCollection<string> Keywords => new[]
		{
			"احجز اجتماع", "اعمل اجتماع", "حدد اجتماع", "رتب اجتماع", "نظم اجتماع", "سجل اجتماع", "اجتماع مع", "موعد اجتماع",
			"schedule a meeting", "book a meeting", "set up a meeting", "arrange a meeting", "meeting with",
		};

		public IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("اضغط «إضافة حدث».", "Press “Add Event”."),
			AskText.Of("اكتب العنوان والوقت، واختر الحضور.", "Type the title and time, and pick the attendees."),
			AskText.Of("اضغط «حفظ» — يصل كلَّ مدعوٍّ تنبيهٌ ودعوةٌ بالبريد.", "Press “Save” — each attendee gets a notification and an e-mail invitation."),
		};

		private static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		private static string N(int v) => v.ToString(CultureInfo.InvariantCulture);
		private static string Hm(DateTime d) => d.ToString("HH:mm", CultureInfo.InvariantCulture);
		private static readonly AskText FTitle = AskText.Of("العنوان", "Title");
		private static readonly AskText FWhen = AskText.Of("الموعد", "When");
		private static readonly AskText FWho = AskText.Of("الحضور", "Attendees");
		private static readonly AskText FBusy = AskText.Of("تعارض", "Clash");
		private static readonly AskText NoEmployee = AskText.Of("لا يوجد موظف مرتبط بهذا الحساب.", "No employee is linked to this account.");

		public Task<PagePlan> PlanAsync(string question, AskScope scope, CancellationToken ct = default)
			=> PlanAsync(question, PageReading.Nothing, scope, ct);

		// ---- reading the sentence ----------------------------------------------------------------------

		/// <summary>How long, in minutes, when the sentence says it; otherwise the screen's hour.</summary>
		public static int MinutesIn(string? question)
		{
			var f = ArabicText.Fold(question ?? "").ToLowerInvariant();
			if (f.Contains("نص ساعه") || f.Contains("نصف ساعه") || f.Contains("half an hour") || f.Contains("half hour")) return 30;
			if (f.Contains("ساعه ونص") || f.Contains("ساعه ونصف") || f.Contains("hour and a half")) return 90;
			if (f.Contains("ساعتين") || f.Contains("ساعتان")) return 120;
			var m = Regex.Match(f, @"(\d{1,3})\s*(دقيقه|دقائق|دقيقة|minutes?|mins?)\b");
			if (m.Success && int.TryParse(m.Groups[1].Value, out var mins) && mins is > 0 and <= 600) return mins;
			m = Regex.Match(f, @"(\d{1,2})\s*(ساعات|hours?)\b");
			if (m.Success && int.TryParse(m.Groups[1].Value, out var hrs) && hrs is > 0 and <= 10) return hrs * 60;
			return 60;
		}

		private static readonly Regex TopicRx = new(@"(?:\bبخصوص|\bحول|\bلمناقشه|\bلمناقشة|\bعن|\babout|\bto discuss|\bregarding|\bon the subject of)\s+(?<t>.+)$",
			RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

		/// <summary>What the meeting is about, when the sentence says it. Exposed for the tests.</summary>
		public static string? TopicIn(string? question)
		{
			var q = (question ?? "").Trim().TrimEnd('.', '؟', '?', '!', '،', ',');
			var m = TopicRx.Match(q);
			if (!m.Success) return null;
			var t = StripWhen(m.Groups["t"].Value).Trim().Trim('«', '»', '"', '“', '”');
			return t.Length >= 2 ? t : null;
		}

		// The words that end a list of names: the day, the hour, the length, the subject.
		private static readonly Regex WhenRx = new(
			@"\s(?:غدا|غدًا|غداً|بكره|بكرة|بعد|اليوم|يوم|الساعه|الساعة|الساعه|عند|لمده|لمدة|بخصوص|حول|لمناقشه|لمناقشة|عن|الاحد|الأحد|الاثنين|الإثنين|الثلاثاء|الاربعاء|الأربعاء|الخميس|الجمعه|الجمعة|السبت|tomorrow|today|at|on|for|about|to discuss|regarding|next|this)\b.*$",
			RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

		private static string StripWhen(string s) => WhenRx.Replace(" " + s, "").Trim();

		/// <summary>The words after «مع» / "with", up to the day, the hour or the subject. Exposed for the tests.</summary>
		public static string? WhoIn(string? question)
		{
			var m = Regex.Match(question ?? "", @"(?:^|\s)(?:مع|with)\s+(?<w>.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
			if (!m.Success) return null;
			var w = StripWhen(m.Groups["w"].Value).Trim().TrimEnd('.', '؟', '?', '!', '،', ',');
			return w.Length >= 2 ? w : null;
		}

		/// The names in «منى وكريم», «Mona, Karim and Sara». A glued «و» is tried as part of the name first,
		/// because «وليد» is a name; see PeopleIn.
		private static List<string> Names(string who) =>
			Regex.Split(who, @"\s*(?:،|,|\band\b|\s+و\s+)\s*", RegexOptions.IgnoreCase)
				.SelectMany(part => part.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 1 && Regex.IsMatch(part, @"\sو\S")
					? Regex.Split(part, @"\s+(?=و\S)") : new[] { part })
				.Select(s => s.Trim()).Where(s => s.Length > 0).ToList();

		private static readonly HashSet<string> NameFiller = new(new[] { "فريق", "الفريق", "team", "the", "قسم", "ادارة", "إدارة", "department" }
			.SelectMany(w => ArabicLexicon.NameSafeStems(ArabicText.Fold(w).ToLowerInvariant())), StringComparer.Ordinal);

		private static List<string> Stems(string s) =>
			ArabicLexicon.NameSafeStems(ArabicText.Fold(s).ToLowerInvariant()).ToList();

		private static bool AllIn(IReadOnlyList<string> want, string name)
		{
			if (want.Count == 0) return false;
			var have = Stems(name).ToHashSet(StringComparer.Ordinal);
			return want.All(have.Contains);
		}

		private static readonly Regex PressedRx = new(@"@(\d{1,9})", RegexOptions.CultureInvariant);

		private PagePlan Blocked(AskText label, AskText problem, IReadOnlyList<PageChoice>? choices = null, params PagePlanField[] before)
			=> new()
			{
				Page = Page,
				Fields = before.Append(new PagePlanField("blocked", label, null, problem)).ToList(),
				Choices = choices ?? Array.Empty<PageChoice>(),
			};

		// ---- the plan ----------------------------------------------------------------------------------

		public async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx?.EmployeeId is not int me || me <= 0) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoEmployee);
			var q = question ?? "";
			var keep = new List<PagePlanField>();

			// ---- WHEN. The day the appointments desk reads; the hour must be said. ----
			// §16 0.2: "now" and "today" are the company's, never the server clock's (the live host runs UTC+1).
			var now = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, await CalendarMeetingZone.OfAsync(_sp, scope.CompanyId, ct));
			var (day, daySaid) = AppointmentsPage.DayIn(q, now.Date);
			if (ApptRescheduleAction.MinuteIn(q) is not int minute)
				return Blocked(FWhen, AskText.Of($"في أي ساعة {daySaid.Ar}؟ اذكرها، مثل: «الساعة 10» أو «14:30».",
					$"At what time {daySaid.En}? Say it, e.g. “at 10” or “14:30”."));
			var start = day.AddMinutes(minute);
			if (start <= now)
				return Blocked(FWhen, AskText.Of($"الموعد ⁦{start:yyyy-MM-dd HH:mm}⁩ مضى. اذكر يومًا أو ساعة قادمة.",
					$"{start:yyyy-MM-dd HH:mm} has already passed. Say a day or an hour still to come."));
			var length = MinutesIn(q);
			var end = start.AddMinutes(length);
			// The range is isolated left-to-right so an Arabic answer reads start–end (§16 0.2 bidi).
			var whenText = "\u2066" + start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " " + Hm(start) + "–" + Hm(end) + "\u2069";
			keep.Add(new PagePlanField("when", FWhen, whenText, Detail: IsAr ? daySaid.Ar : daySaid.En));

			// ---- WHO. A team by its name, else people by theirs. ----
			var attendees = new List<(int Id, string Name)>();
			string? whoShown = null;
			var who = WhoIn(q) ?? PageSubject.Words((reading ?? PageReading.Nothing).Said(AttendeesKey));
			var pressed = PressedRx.Matches(q).Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToHashSet();
			if (who != null)
			{
				var people = await _sp.GetRequiredService<ITaskService>().ActiveEmployeesAsync(scope.CompanyId);
				var teams = (await _sp.GetRequiredService<ITaskTeamAdminService>().ListAsync(scope.CompanyId, null, 1, 100, ct)).Rows
					.Where(t => t.IsActive).ToList();

				var whoStems = Stems(PressedRx.Replace(who, " "));
				var saysTeam = whoStems.Any(NameFiller.Contains);
				var teamWant = whoStems.Where(s => !NameFiller.Contains(s)).ToList();
				var teamHits = saysTeam && teamWant.Count > 0
					? teams.Where(t => AllIn(teamWant, t.NameAr + " " + t.NameEn)).ToList() : new();
				if (teamHits.Count > 1)
					return Blocked(FWho, AskText.Of($"أكثر من فريق يطابق «{who}». اختر:", $"More than one team matches “{who}”. Choose:"),
						teamHits.Take(12).Select(t => new PageChoice(IsAr ? t.NameAr : DisplayName.Or(t.NameEn, t.NameAr), null, null,
							q.Trim().Replace(who, IsAr ? t.NameAr : DisplayName.Or(t.NameEn, t.NameAr)))).ToList(), keep.ToArray());
				if (teamHits.Count == 1)
				{
					var t = teamHits[0];
					var members = t.Members.Select(p => (p.Id, p.Name)).ToList();
					if (t.Lead != null) members.Add((t.Lead.Id, t.Lead.Name));
					attendees = members.GroupBy(p => p.Id).Select(g => g.First()).ToList();
					if (attendees.Count == 0)
						return Blocked(FWho, AskText.Of($"فريق «{t.NameAr}» بلا أعضاء.", $"The team “{DisplayName.Or(t.NameEn, t.NameAr)}” has no members."), null, keep.ToArray());
					whoShown = IsAr ? t.NameAr : DisplayName.Or(t.NameEn, t.NameAr);
				}
				else if (saysTeam)
					return Blocked(FWho, AskText.Of($"لا يوجد فريق نشط باسم «{who}». الفرق تُعرَّف في المهام ← الفرق.",
						$"No active team is called “{who}”. Teams are set up in Tasks → Teams."), null, keep.ToArray());
				else
				{
					foreach (var name in Names(PressedRx.Replace(who, " ").Trim()))
					{
						var hits = people.Where(p => AllIn(Stems(name), p.Name)).ToList();
						if (hits.Count == 0 && name.StartsWith("و", StringComparison.Ordinal) && name.Length > 2)
							hits = people.Where(p => AllIn(Stems(name[1..]), p.Name)).ToList();
						var chosen = hits.Where(p => pressed.Contains(p.Id)).ToList();
						if (chosen.Count == 1) hits = chosen;
						if (hits.Count == 0)
							return Blocked(FWho, AskText.Of($"لا يوجد موظف نشط باسم «{name}».", $"No active employee is called “{name}”."), null, keep.ToArray());
						if (hits.Count > 1)
							return Blocked(FWho, AskText.Of($"أكثر من موظف يطابق «{name}». اختر:", $"More than one employee matches “{name}”. Choose:"),
								hits.Take(12).Select(p => new PageChoice(p.Name, null, null, q.Trim() + " @" + N(p.Id))).ToList(), keep.ToArray());
						attendees.Add(hits[0]);
					}
					attendees = attendees.GroupBy(p => p.Id).Select(g => g.First()).ToList();
					whoShown = string.Join(IsAr ? "، " : ", ", attendees.Select(a => a.Name));
				}
			}
			attendees = attendees.Where(a => a.Id != me).ToList();   // the owner is not invited to their own meeting
			keep.Add(new PagePlanField("who", FWho, attendees.Count == 0
				? (IsAr ? "لا مدعوّين — اجتماع في تقويمك أنت" : "No one invited — on your own calendar")
				: string.Join(IsAr ? "، " : ", ", attendees.Select(a => a.Name)),
				Detail: attendees.Count == 0 ? null : (IsAr ? $"{N(attendees.Count)} مدعوّ — يصل كلًّا تنبيه ودعوة بالبريد" : $"{N(attendees.Count)} invited — each gets a notification and an e-mail invitation")));

			// ---- WHAT ----
			var topic = TopicIn(q) ?? PageSubject.Words((reading ?? PageReading.Nothing).Said(TopicKey));
			var titleAr = topic ?? (whoShown == null ? "اجتماع" : $"اجتماع مع {whoShown}");
			var titleEn = topic ?? (whoShown == null ? "Meeting" : $"Meeting with {whoShown}");
			keep.Insert(0, new PagePlanField("title", FTitle, IsAr ? titleAr : titleEn));

			// ---- CLASHES — the calendar's own check, said before saving; it does not stop the meeting ----
			var clash = await _sp.GetRequiredService<ICalendarSchedulingService>()
				.DetectConflictsAsync(scope.CompanyId, start, end, attendees.Select(a => a.Id).Append(me).ToList(), Array.Empty<int>(), null, ct);
			var busy = clash.Where(c => c.EmployeeId != null).Select(c => c.EmployeeId!.Value).Distinct().ToList();
			if (busy.Count > 0)
			{
				string NameOf(int id) => id == me ? (IsAr ? "أنت" : "you") : attendees.FirstOrDefault(a => a.Id == id).Name ?? N(id);
				keep.Add(new PagePlanField("busy", FBusy, string.Join(IsAr ? "، " : ", ", busy.Select(NameOf)),
					Detail: IsAr ? "لديهم موعد آخر في هذا الوقت — يمكنك الحفظ أو تغيير الوقت" : "They have something else at that time — you can still save, or change the time"));
			}

			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"سيُضاف إلى تقويمك «{titleAr}» يوم ⁦{start:yyyy-MM-dd}⁩ من ⁦{Hm(start)}⁩ إلى ⁦{Hm(end)}⁩"
						+ (attendees.Count == 0 ? "." : $"، ويُدعى {N(attendees.Count)}."),
					$"“{titleEn}” will be added to your calendar on {start:yyyy-MM-dd} from {Hm(start)} to {Hm(end)}"
						+ (attendees.Count == 0 ? "." : $", with {N(attendees.Count)} invited.")),
				Fields = keep,
				Parameters = new Dictionary<string, string?>
				{
					["titleAr"] = titleAr,
					["titleEn"] = titleEn,
					["start"] = start.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture),
					["end"] = end.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture),
					["attendees"] = string.Join(",", attendees.Select(a => N(a.Id))),
				},
			};
		}

		// ---- the run -----------------------------------------------------------------------------------

		public async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx?.EmployeeId is not int me || me <= 0) return new PageDone(false, NoEmployee, "no_employee");
			var p = plan.Parameters;
			if (string.IsNullOrWhiteSpace(p.GetValueOrDefault("titleAr"))
				|| !DateTime.TryParseExact(p.GetValueOrDefault("start"), "yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
				|| !DateTime.TryParseExact(p.GetValueOrDefault("end"), "yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end)
				|| end <= start)
				return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");
			if (start <= TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, await CalendarMeetingZone.OfAsync(_sp, scope.CompanyId, ct)))
				return new PageDone(false, AskText.Of("مضى موعد الاجتماع قبل الحفظ؛ لم يُحفظ.", "The meeting time passed before it was saved; nothing was saved."), "past");

			var attendees = (p.GetValueOrDefault("attendees") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
				.Select(s => int.TryParse(s, out var n) ? n : 0).Where(n => n > 0).Distinct().ToList();
			var titleAr = p["titleAr"]!;
			var titleEn = p.GetValueOrDefault("titleEn");

			// THE SCREEN'S PATH: the one writer, then the one announcer, then the refetch signal.
			var id = await _sp.GetRequiredService<ICalendarService>().SaveAsync(scope.CompanyId, me, new CalEventInput
			{
				Title = titleAr, TitleEn = titleEn == titleAr ? null : titleEn,
				AllDay = false, StartAt = start, EndAt = end, Scope = "Personal", Attendees = attendees,
			});
			var announcer = _sp.GetRequiredService<ICalendarInvitations>();
			var emailed = await announcer.AnnounceAsync(scope.CompanyId, me, id, titleAr, attendees);
			try { await announcer.ChangedAsync(scope.CompanyId); } catch { /* the screen's rule: a missed refetch never fails a save */ }

			var shownTitle = IsAr ? titleAr : (titleEn ?? titleAr);
			return new PageDone(true, attendees.Count == 0
				? AskText.Of($"أُضيف «{titleAr}» إلى تقويمك يوم ⁦{start:yyyy-MM-dd}⁩ الساعة ⁦{Hm(start)}⁩.",
					$"“{shownTitle}” is on your calendar on {start:yyyy-MM-dd} at {Hm(start)}.")
				: AskText.Of($"أُضيف «{titleAr}» يوم ⁦{start:yyyy-MM-dd}⁩ الساعة ⁦{Hm(start)}⁩، ودُعي {N(attendees.Count)} (أُرسلت {N(emailed)} دعوة بالبريد).",
					$"“{shownTitle}” is booked on {start:yyyy-MM-dd} at {Hm(start)}; {N(attendees.Count)} invited ({N(emailed)} e-mail invitation(s) sent)."),
				null, null, "/Calendar");
		}
	}
}
