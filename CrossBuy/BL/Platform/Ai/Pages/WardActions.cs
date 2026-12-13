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
	// THE WARD'S PAPERWORK — and the line that is not crossed on a drug chart.
	//
	// RECORDING A DOSE IS NOT HERE, AND THIS IS THE SAME RULE AS THE LABORATORY'S.
	// HospitalNursingService.RecordAsync takes a scanned wristband and a scanned pack, and when it
	// cannot have them it takes a written override that counts against the ward's scanning
	// compliance. The scan is the control that stops the right drug reaching the wrong patient. An
	// assistant cannot scan anything, so the only way it could offer «سجّل جرعة البنادول» is by
	// sending that override — turning a safety control into a sentence anybody can type, and
	// quietly spoiling the one number that measures whether the control is being used.
	//
	// PRESCRIBING IS NOT HERE EITHER. A medication order is a doctor's decision with a drug, a
	// dose, a route and a schedule; four fields that have to be read back off a screen, not four
	// guesses pulled out of a sentence.
	//
	// WHAT IS HERE is the work a shift actually writes down: closing a nursing task, and writing
	// the handover note. Both call the ward's own service, so the authority, the already-done
	// guard and the one-note-per-shift rule are the ward's.
	// =================================================================================================

	public abstract class WardActionBase : IPageAction
	{
		protected readonly IServiceProvider Sp;
		protected readonly IBusinessContextAccessor Context;

		protected WardActionBase(IServiceProvider sp, IBusinessContextAccessor context)
		{
			Sp = sp ?? throw new ArgumentNullException(nameof(sp));
			Context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => WardPage.PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		/// The authority the ward's own buttons need. The page reads under `read`.
		public string Action => HospitalActions.Admit;
		public abstract string Key { get; }

		/// <summary>The by-hand path. Empty until the act writes one — and 27 of 30 never did.</summary>
		/// <remarks>
		/// VIRTUAL so an act can fill it in. It is a default interface member on IPageAction,
		/// which a derived class cannot override unless the base restates it — so for the whole
		/// hospital this was silently unfillable, and every how-to answer about it came back
		/// "Here is how:" followed by nothing at all.
		/// </remarks>
		public virtual IReadOnlyList<AskText> Steps => System.Array.Empty<AskText>();

		/// <summary>Final unless an act says otherwise. See EmergencyActionBase for why this
		/// is virtual with a cautious default, and why the default is not a classification.</summary>
		public virtual PageUndo Undo => PageUndo.Final;
		public abstract AskText Title { get; }
		public abstract AskText Example { get; }
		public abstract IReadOnlyCollection<string> Keywords { get; }

		/// <summary>WHAT THESE ACTS ASK TO HAVE READ. Restated here, not inherited: Reads is a
		/// default interface member, so a derived class cannot override one the base never named.</summary>
		public virtual IReadOnlyList<PageField> Reads => PageSubject.PatientOnly;

		/// <summary>Without a reading — exactly what these acts did before the reader existed.</summary>
		public Task<PagePlan> PlanAsync(string question, AskScope scope, CancellationToken ct = default)
			=> PlanAsync(question, PageReading.Nothing, scope, ct);

		public abstract Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default);
		public abstract Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default);

		protected static readonly AskText FieldPatient = AskText.Of("المريض", "Patient");
		protected static readonly AskText FieldTask = AskText.Of("المهمة", "Task");
		protected static readonly AskText FieldWard = AskText.Of("الجناح", "Ward");
		protected static readonly AskText FieldAct = AskText.Of("ما سيُحفظ", "What will be saved");
		protected static readonly AskText NoCompany = AskText.Of(
			"لا يوجد سياق شركة لهذا الطلب.", "No company context for this request.");

		protected static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

		protected async Task<(HospitalWardOption? Ward, HospitalNursingBoard? Board)> BoardAsync(
			BusinessContext ctx, string question, CancellationToken ct)
		{
			var svc = WardPage.Svc(Sp);
			var wards = await svc.WardsAsync(ctx, ct);
			var ward = WardPage.Pick(wards, question);
			if (ward == null) return (null, null);
			return (ward, await svc.BoardAsync(ctx, ward.Id, DateTime.UtcNow, ct));
		}

		protected string Subject(string question, params string[] alsoDrop)
		{
			var drop = AskVocabulary.NotANameStems(
				AskVocabulary.WardDoses, AskVocabulary.WardTasks, AskVocabulary.WardPatients);
			foreach (var k in Keywords)
				foreach (var s in ArabicLexicon.NameSafeStems(k)) drop.Add(s);
			foreach (var w in alsoDrop)
				foreach (var s in ArabicLexicon.NameSafeStems(w)) drop.Add(s);

			var kept = new List<string>();
			foreach (var raw in ArabicText.Fold(question ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
			{
				var stem = ArabicLexicon.NameSafeStem(raw);
				if (stem.Length == 0 || drop.Contains(stem)) continue;
				kept.Add(raw);
			}
			return string.Join(" ", kept).Trim();
		}

		protected PagePlan Blocked(AskText label, AskText problem, IReadOnlyList<PageChoice>? choices = null,
			params PagePlanField[] before)
			=> new()
			{
				Page = Page,
				Fields = before.Append(new PagePlanField("blocked", label, null, problem)).ToList(),
				Choices = choices ?? Array.Empty<PageChoice>(),
			};
	}

	// -------------------------------------------------------------------------------------------------
	// 1. "خلصت تغيير الضماد لسالم" — a nursing task, closed.
	// -------------------------------------------------------------------------------------------------
	public sealed class WardTaskDoneAction : WardActionBase
	{
		public WardTaskDoneAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }

		public override string Key => "ward.task.done";

		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("من القائمة: المستشفى ← التنويم ← «محطة التمريض».",
				"From the menu: Hospital → Inpatient → “Nursing station”."),
			AskText.Of("افتح الجناح وابحث عن المهمة في قائمة مهام الوردية.",
				"Open the ward and find the task in the shift's task list."),
			AskText.Of("نفّذ المهمة أولًا. هذه الخطوة تسجّل أنها نُفِّذت، ولا تنفّذها.",
				"Do the task first. This step records that it was done; it does not do it."),
			AskText.Of("اضغط «تم». يُسجَّل باسمك ووقتك، وتخرج المهمة من قائمة المتأخر.",
				"Press “Done”. It is recorded with your name and the time, and the task leaves the overdue list."),
		};
		public override AskText Title => AskText.Of("إنهاء مهمة تمريضية", "Close a nursing task");
		public override AskText Example => AskText.Of("خلّصت تغيير الضماد لسالم", "Done the dressing change for Salem");
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			"خلصت", "انهيت", "تمت", "تم", "اتعملت", "عملت", "انجزت", "خلص المهمة", "اقفل المهمة",
			"done", "finished", "completed", "close task", "mark done",
		};

		public override async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);

			var (ward, board) = await BoardAsync(ctx, question, ct);
			if (board == null || ward == null)
				return Blocked(FieldWard, AskText.Of("لا يمكن قراءة لوح الجناح.", "The ward's board could not be read."));

			var open = WardPage.OpenTasks(board, DateTime.UtcNow);
			if (open.Count == 0)
				return Blocked(FieldTask, AskText.Of(
					$"لا توجد مهام مفتوحة في {WardPage.WardName(ward, true)}.",
					$"No open tasks in {WardPage.WardName(ward, false)}."));

			// A PRESSED CHOICE COMES BACK AS «#<id>», AND THAT SETTLES IT ON ITS OWN. Two dressing
			// changes on one ward have the same title and the same bed prefix; matching a pressed
			// row by its words would reach both, which is the exact ambiguity pressing was meant to
			// end. The id is read before anything else, and only from this ward's own open tasks —
			// an id from elsewhere finds nothing here rather than reaching another floor's work.
			var marked = System.Text.RegularExpressions.Regex.Match(question ?? "", @"#(\d{1,9})");
			if (marked.Success && int.TryParse(marked.Groups[1].Value, out var pressed))
			{
				var one = open.FirstOrDefault(x => x.T.ID == pressed);
				if (one.T == null)
					return Blocked(FieldTask, AskText.Of(
						"هذه المهمة لم تعد مفتوحة في هذا الجناح.",
						"That task is no longer open on this ward."), Offer(open, ""));
				return PlanFor(ward, one.P, one.T);
			}

			// A FILE NUMBER NAMES THE PATIENT, NOT THE TASK — so here it NARROWS rather than
			// decides. A ward runs several tasks per bed, and «MRN-100006» says which bed, not
			// which task; the choices below then show which of that patient's tasks was meant.
			// Subject() would drop the digits altogether — see PageSubject.Numbered.
			var namedByNumber = false;
			if (PageSubject.Numbered(question) != null)
			{
				var byNumber = open.Where(x => ArabicText.SaysCode(question, x.P.Mrn)).ToList();
				if (byNumber.Count > 0) { open = byNumber; namedByNumber = true; }
			}

			// MATCHED ON THE PATIENT **AND** ON THE TASK'S OWN WORDS. A ward runs several tasks per
			// patient, so «خلّصت لسالم» is not enough on its own — but it is enough to narrow to
			// his, and then the choices show which of them was meant.
			var typed = Subject(question, WardPage.WardName(ward, true), ward.Code, ward.Name, ward.NameEn ?? "");
			var hits = typed.Length < 2 ? open : open.Where(x => Matches(typed, x)).ToList();
			if (hits.Count == 0) hits = open.Where(x => MatchesPatient(typed, x.P)).ToList();

			// Where the number alone narrowed to one patient, the leftover words are the task's —
			// and if none of them matched a task of theirs, every open task of theirs is the answer
			// rather than nothing. The number was not a guess; it named somebody.
			if (hits.Count == 0 && namedByNumber) hits = open;

			// A WARD SENTENCE CARRIES THE TASK AND THE PATIENT AT ONCE, which is why the two matches
			// above run in that order. Where neither settled on one task, the name the sentence
			// actually gave is tried against the patient alone — see PageSubject.Narrow.
			hits = PageSubject.Narrow(hits, (reading ?? PageReading.Nothing).Said(PageSubject.PatientKey),
				s => Subject(s, WardPage.WardName(ward, true), ward.Code, ward.Name, ward.NameEn ?? ""),
				s => open.Where(x => MatchesPatient(s, x.P)).ToList());

			if (hits.Count == 0)
				return Blocked(FieldTask, AskText.Of(
					$"لم أجد مهمة مفتوحة تطابق «{typed}».",
					$"No open task matches “{typed}”."), Offer(open, question));
			if (hits.Count > 1)
				return Blocked(FieldTask, AskText.Of(
					"أي مهمة تقصد؟", "Which task?"), Offer(hits, question));

			return PlanFor(ward, hits[0].P, hits[0].T);
		}

		private PagePlan PlanFor(HospitalWardOption ward, HospitalWardPatient p, HospitalNursingTask t)
		{
			var now = DateTime.UtcNow;
			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"ستُسجَّل «{t.Title}» لـ{p.Name} (سرير {p.Bed}) منجَزةً باسمك.",
					$"“{t.Title}” for {NameEn(p)} (bed {p.Bed}) will be recorded as done, in your name."),
				Fields = new List<PagePlanField>
				{
					new("patient", FieldPatient, IsAr ? p.Name : NameEn(p),
						Photo: p.Photo ?? string.Empty, Detail: (IsAr ? "سرير " : "bed ") + p.Bed,
						Initials: HospitalUi.Initials(p.Name)),
					new("task", FieldTask, t.Title,
						Detail: t.DueAt <= now
							? (IsAr ? $"فات موعدها بـ{PageSay.Wait(Mins(t.DueAt, now)).Ar}" : $"past due by {PageSay.Wait(Mins(t.DueAt, now)).En}")
							: (IsAr ? $"موعدها بعد {PageSay.Wait(Mins(now, t.DueAt)).Ar}" : $"due in {PageSay.Wait(Mins(now, t.DueAt)).En}")),
					new("ward", FieldWard, WardPage.WardName(ward, IsAr)),
					new("act", FieldAct, IsAr
						? "يُسجَّل وقت الإنجاز واسمك، وتخرج المهمة من قائمة المفتوح. لا علاقة لهذا بجرعة دواء."
						: "The time and your name are recorded and the task leaves the open list. This has nothing to do with a dose."),
				},
				Parameters = new Dictionary<string, string?>
				{
					["taskId"] = t.ID.ToString(CultureInfo.InvariantCulture),
					["title"] = t.Title,
				},
			};
		}

		private static bool MatchesPatient(string typed, HospitalWardPatient p)
		{
			var want = ArabicText.Words(typed).Select(ArabicLexicon.NameSafeStem).Where(w => w.Length > 0).ToList();
			if (want.Count == 0) return false;
			var have = (ArabicText.Fold(p.Name) + " " + ArabicText.Fold(p.NameEn ?? ""))
				.Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).ToHashSet(StringComparer.Ordinal);
			return want.All(have.Contains);
		}

		/// <summary>Every word of the sentence is in the patient's name, the task's title, or the bed.</summary>
		private static bool Matches(string typed, (HospitalWardPatient P, HospitalNursingTask T) x)
		{
			var want = ArabicText.Words(typed).Select(ArabicLexicon.NameSafeStem).Where(w => w.Length > 0).ToList();
			if (want.Count == 0) return false;
			var have = string.Join(" ", new[]
			{
				ArabicText.Fold(x.P.Name), ArabicText.Fold(x.P.NameEn ?? ""),
				ArabicText.Fold(x.T.Title), ArabicText.Fold(x.P.Bed),
			}).Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).ToHashSet(StringComparer.Ordinal);
			return want.All(have.Contains);
		}

		/// Each open task as something to press, the overdue ones first, carrying the whole sentence.
		private IReadOnlyList<PageChoice> Offer(
			IReadOnlyList<(HospitalWardPatient P, HospitalNursingTask T)> tasks, string asked) =>
			tasks.OrderBy(x => x.T.DueAt).Take(12).Select(x => new PageChoice(
				Label: IsAr ? x.P.Name : NameEn(x.P),
				Detail: x.T.Title + " · " + (IsAr ? "سرير " : "bed ") + x.P.Bed,
				Photo: x.P.Photo ?? string.Empty,
				// The task's ID rather than its words: two dressing changes on one ward have the
				// same title, and the whole point of pressing one is that it resolves to one row.
				Question: (string.IsNullOrWhiteSpace(asked) ? Keywords.First() : asked.Trim())
					+ " #" + x.T.ID.ToString(CultureInfo.InvariantCulture),
				Initials: HospitalUi.Initials(x.P.Name))).ToList();

		public override async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");
			if (!int.TryParse(plan.Parameters.GetValueOrDefault("taskId"), out var id))
				return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			var title = plan.Parameters.GetValueOrDefault("title") ?? "";
			var r = await WardPage.Svc(Sp).DoneTaskAsync(ctx, id, ctx.EmployeeId, DateTime.UtcNow, ct);
			return r.Ok
				? new PageDone(true, AskText.Of($"سُجِّلت «{title}» منجَزة.", $"“{title}” is recorded as done."),
					null, r.Id, "/Hospital/Nursing")
				: new PageDone(false, AskText.Of($"لم تُسجَّل: {r.Error}", $"Not recorded: {r.Error}"), r.Error);
		}

		private static string NameEn(HospitalWardPatient p) =>
			string.IsNullOrWhiteSpace(p.NameEn) ? p.Name : p.NameEn;

		private static int Mins(DateTime from, DateTime to) =>
			Math.Max(0, (int)(DateTime.SpecifyKind(to, DateTimeKind.Utc) - DateTime.SpecifyKind(from, DateTimeKind.Utc)).TotalMinutes);
	}

	// -------------------------------------------------------------------------------------------------
	// 2. "سجّل التسليم: ..." — the note the next shift reads.
	// -------------------------------------------------------------------------------------------------
	public sealed class WardHandoverAction : WardActionBase
	{
		/// <summary>THIS ACT DECLARES NOTHING, AND THAT IS THE RIGHT ANSWER FOR IT.</summary>
		/// <remarks>
		/// A handover note is not a value to be extracted from a sentence — it IS the sentence, taken
		/// letter for letter from after the colon, because the next shift reads the person's own
		/// words. Asking a model to "read the note out of" a sentence whose whole content is the note
		/// could only ever return it changed, and a changed handover is worse than none. The ward is
		/// named by the board, not by this reader. So: empty, deliberately, not by omission.
		/// </remarks>
		public override IReadOnlyList<PageField> Reads => System.Array.Empty<PageField>();

		public WardHandoverAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }

		public override string Key => "ward.handover";

		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("من القائمة: المستشفى ← التنويم ← «محطة التمريض».",
				"From the menu: Hospital → Inpatient → “Nursing station”."),
			AskText.Of("افتح الجناح واختار «تسليم الوردية».",
				"Open the ward and choose “Shift handover”."),
			AskText.Of("اكتب ما يجب أن تعرفه الوردية القادمة: الحالات غير المستقرة، والمعلّق، وما يحتاج متابعة في وقت معيّن.",
				"Write what the next shift must know: the unstable patients, what is outstanding, and anything that needs following up at a particular time."),
			AskText.Of("احفظ. الملاحظة بتظهر لممرضي الوردية الجاية على نفس الجناح، وبتتسجّل باسمك ووقتك.",
				"Save. The note appears to the next shift's nurses on this ward, recorded with your name and the time."),
		};

		/// <summary>The handover note is written over by the next one.</summary>
		public override PageUndo Undo => PageUndo.Reversible;
		public override AskText Title => AskText.Of("كتابة تسليم الوردية", "Write the shift handover");
		public override AskText Example => AskText.Of(
			"سجّل التسليم: سرير 4 مستقر، سرير 7 يحتاج متابعة",
			"Handover: bed 4 stable, bed 7 needs watching");
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			"سجل التسليم", "التسليم", "تسليم الوردية", "تسليم الشفت", "اكتب التسليم", "ملاحظات التسليم",
			"handover", "hand over", "shift note", "handoff", "sign out note",
		};

		public override async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);

			var (ward, board) = await BoardAsync(ctx, question, ct);
			if (board == null || ward == null)
				return Blocked(FieldWard, AskText.Of("لا يمكن قراءة لوح الجناح.", "The ward's board could not be read."));

			// THE NOTE IS TAKEN VERBATIM FROM AFTER THE COLON, and stemming is not used on it.
			// Everything else in this layer subtracts words to work out what was meant; a handover
			// is the one thing where the person's exact words ARE the record, and the next shift
			// reads them. So only the lead-in is removed and the rest is kept letter for letter.
			var note = NoteIn(question);
			if (string.IsNullOrWhiteSpace(note) || note.Length < 4)
				return Blocked(AskText.Of("نص التسليم", "Handover note"), AskText.Of(
					"اكتب نص التسليم بعد نقطتين، مثل: «سجّل التسليم: سرير 4 مستقر، سرير 7 يحتاج متابعة».",
					"Write the note after a colon, like: “Handover: bed 4 stable, bed 7 needs watching”."),
					null, new PagePlanField("ward", FieldWard, WardPage.WardName(ward, IsAr)));

			var had = board.Handover != null && !string.IsNullOrWhiteSpace(board.Handover.Note);
			var fields = new List<PagePlanField>
			{
				new("ward", FieldWard, WardPage.WardName(ward, IsAr),
					Detail: IsAr ? WardPage.ShiftText(board.Shift).Ar : WardPage.ShiftText(board.Shift).En),
				new("note", AskText.Of("نص التسليم", "Handover note"), note),
				new("act", FieldAct, IsAr
					? "يُحفظ نصًا واحدًا لهذه الوردية في هذا الجناح، باسمك ووقت الكتابة."
					: "It is saved as the single note for this shift on this ward, with your name and the time."),
			};
			// OVERWRITING SOMEBODY'S NOTE IS SAID OUT LOUD, WITH THE NOTE ITSELF SHOWN. One note per
			// shift per ward is the ward's rule; what it means in practice is that saving replaces
			// what is there, and nobody should discover that afterwards.
			if (had)
				fields.Add(new PagePlanField("replaces", AskText.Of("سيحل محل", "Replaces"), null,
					AskText.Of(
						$"يوجد تسليم مكتوب لهذه الوردية وسيُستبدل بالكامل: «{board.Handover!.Note}»",
						$"A handover note already exists for this shift and will be replaced entirely: “{board.Handover!.Note}”")));

			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"سيُحفظ تسليم {WardPage.ShiftText(board.Shift).Ar} في {WardPage.WardName(ward, true)}"
						+ (had ? " بدلًا من المكتوب حاليًا." : "."),
					$"The handover for {WardPage.ShiftText(board.Shift).En} on {WardPage.WardName(ward, false)} will be saved"
						+ (had ? ", replacing the one there now." : ".")),
				Fields = fields,
				Parameters = new Dictionary<string, string?>
				{
					["wardId"] = ward.Id.ToString(CultureInfo.InvariantCulture),
					["note"] = note,
				},
			};
		}

		/// <summary>The words after the colon — or, failing one, after the act's own lead-in.</summary>
		private string NoteIn(string question)
		{
			var text = (question ?? "").Trim();
			int colon = text.IndexOfAny(new[] { ':', '：', '؛' });
			if (colon >= 0 && colon + 1 < text.Length) return text[(colon + 1)..].Trim();

			// No colon: drop the longest leading keyword that the sentence actually starts with,
			// and keep every character after it. Nothing is stemmed, nothing is reordered.
			var folded = ArabicText.Fold(text);
			foreach (var k in Keywords.OrderByDescending(k => k.Length))
			{
				var fk = ArabicText.Fold(k);
				if (fk.Length > 0 && folded.StartsWith(fk, StringComparison.OrdinalIgnoreCase))
				{
					// walk the raw text past as many words as the keyword has
					var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
					int skip = fk.Split(' ').Length;
					return string.Join(" ", words.Skip(skip)).Trim();
				}
			}
			return "";
		}

		public override async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");
			if (!int.TryParse(plan.Parameters.GetValueOrDefault("wardId"), out var wardId))
				return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			var note = plan.Parameters.GetValueOrDefault("note");
			var r = await WardPage.Svc(Sp).SaveHandoverAsync(ctx, wardId, note, ctx.EmployeeId, DateTime.UtcNow, ct);
			return r.Ok
				? new PageDone(true, AskText.Of("حُفِظ تسليم الوردية.", "The shift handover is saved."),
					null, r.Id, "/Hospital/Nursing?ward=" + wardId.ToString(CultureInfo.InvariantCulture))
				: new PageDone(false, AskText.Of($"لم يُحفظ التسليم: {r.Error}", $"Not saved: {r.Error}"), r.Error);
		}
	}
}
