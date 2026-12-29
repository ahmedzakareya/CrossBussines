using System.Globalization;
using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform.Ai;
using Microsoft.AspNetCore.Http;

namespace CrossBuy.Controllers
{
	// ==========================================================================================
	// THE BODY OF THE ASSISTANT'S FIVE ENDPOINTS, ONCE — BUT NOT THE DOOR.
	//
	// Every module that puts the assistant on its screens needs the same five endpoints: the
	// report, the catalogue, the plan, the conversation and the run. The hospital's copy grew to
	// ~270 lines, nearly all of it shaping JSON and deciding whether a sentence was a question or
	// an instruction — none of it hospital. Copied into inventory, sales and the rest, the
	// "whichever says more wins" rule would exist in one of them and the plan-then-ask fallback in
	// another, and the divergence would only show up as a screen that answers less than its
	// neighbour.
	//
	// WHAT IS DELIBERATELY *NOT* HERE: THE AUTHORIZATION. These are plain static methods, not a
	// base controller and not a filter, so they cannot carry an attribute and cannot be mistaken
	// for carrying one. Each module keeps its own five actions, each with its own [Perm] naming
	// its own module's Read/Write action, VISIBLE AT THE DOOR where the analyzer and a reader can
	// both see it — which is the whole of what CORRECTION-004 asks. A shared [Authorize] here
	// would have been one gate for every module, and "the inventory assistant is gated by the
	// hospital's permission" is not a sentence anybody should be able to write.
	//
	// IPageAssistant still re-derives the real authority twice — once to plan, once to run — from
	// the page it finds in the catalogue. That inner gate is what actually protects the data; the
	// outer one exists so the protection can be READ.
	// ==========================================================================================
	public static class PageAiEndpoints
	{
		/// <summary>The body a Run POST carries: which plan the person pressed confirm on.</summary>
		public sealed class RunInput { public string? PlanId { get; set; } }

		/// <summary>The screen asking, or the module's own wide screen when a view names none.</summary>
		/// <remarks>
		/// The key is NOT a permission and nothing here trusts it: PageAssistant looks it up in the
		/// registered catalogue and re-derives the authority from the page it finds, so an invented
		/// key reaches no page and an unauthorised one is refused exactly as a typed question is.
		/// It only decides WHICH screen's figures and acts are offered.
		/// </remarks>
		public static string Key(string? page, string fallback) =>
			string.IsNullOrWhiteSpace(page) ? fallback : page!;

		private static bool Ar => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		private static string Say(AskText? t) => t == null ? "" : t.ForCulture(CultureInfo.CurrentUICulture);

		/// <summary>The language this reply was written in, for the panel to follow.</summary>
		/// <remarks>
		/// The panel has words of its own — "this cannot be saved", "that is something to do" — and they
		/// are part of the reply, not part of the screen. Without this they printed the SCREEN's language,
		/// so an Arabic question on an English desk came back half in each. ReplyLanguage decides this
		/// once, here; the browser is told the answer rather than guessing at it a second time.
		/// </remarks>
		private static string Lang => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;

		/// <summary>Ask's rows, with the letters that stand in for a missing photograph.</summary>
		/// <remarks>
		/// A row about a person carries a photo when there is one, and an empty grey disc when there
		/// is not — which is the glyph the standing rule exists to forbid. The letters are added
		/// HERE rather than in the browser (a second implementation of "the first letter of the
		/// first two words" drifts) and rather than inside the shared Ask surface (whose row shape
		/// belongs to every one of its callers).
		///
		/// It reads them from HospitalUi because that is the ONE implementation that drops an
		/// abbreviation — "د. أحمد" is "أ", not "دأ" — and the function has nothing hospital in it.
		/// A copy here to make the namespace read nicely would be the second copy that defect was
		/// fixed in only one of.
		/// </remarks>
		private static IReadOnlyList<IReadOnlyDictionary<string, object?>> WithInitials(
			IReadOnlyList<IReadOnlyDictionary<string, object?>> rows)
		{
			var outp = new List<IReadOnlyDictionary<string, object?>>(rows.Count);
			foreach (var r in rows)
			{
				if (!r.TryGetValue("name", out var name) || name is not string s || s.Length == 0
					|| r.ContainsKey("initials"))
				{
					outp.Add(r);
					continue;
				}
				outp.Add(new Dictionary<string, object?>(r) { ["initials"] = HospitalUi.Initials(s) });
			}
			return outp;
		}

		/// <summary>What a NAMED screen can say — its own answer, or failing that its report.</summary>
		/// <remarks>
		/// A PAGE MAY DECLARE A SUBJECT WITHOUT IMPLEMENTING AN ANSWER. IPageAi.AnswerAsync has a
		/// default that returns null, so a screen can publish figures and claim a subject while
		/// answering no sentence at all — and several do exactly that. Routing a question to such
		/// a screen and then returning nothing is the worst of the three outcomes: the sentence was
		/// understood, the right screen was found, and the person got silence.
		///
		/// Its REPORT is a true and complete statement about that screen under the same permission,
		/// so it is what the screen has to say when it has nothing more specific. Used wherever the
		/// model NAMED a screen, not only where it also called the sentence a question — a screen
		/// that cannot answer cannot answer whatever kind the sentence was.
		/// </remarks>
		private static async Task<object?> FromScreen(IPageAssistant assistant, string pageKey, string q,
			CancellationToken ct)
		{
			// THAT SCREEN, NOT WHICHEVER SCREEN THE KEYWORDS PREFER.
			//
			// This called AnswerAnywhereAsync, which re-routes by the declared vocabularies — and
			// so quietly overruled the model that had just named the screen. «قولي حالة المخزن
			// بشكل عام» routed correctly to inventory.stock and came back "5 patients in the
			// emergency department", because «حالة» is one of the emergency board's words and the
			// keyword layer out-claimed the model underneath it.
			//
			// The model was put in front precisely to replace that matching. Letting the matching
			// have the last word made the whole change invisible: three separate measurements
			// showed identical output and I twice concluded the routing had not worked, when it
			// had worked every time and was being discarded one layer down.
			//
			// So a named screen answers for itself. AnswerAnywhere remains what it always was —
			// the fallback for when NOBODY named a screen, further down this method.
			var own = await assistant.AnswerAsync(pageKey, q, ct);
			if (own is { Answered: true }) return Answer(own);

			// A REPORT ANSWERS "HOW IS THIS SCREEN", AND THE MODEL DECIDES WHETHER THAT WAS ASKED.
			//
			// I put a KEYWORD GATE here an hour ago, after the owner opened the Report Designer,
			// asked for help designing a report, and was handed the warehouse inventory. The gate
			// was the wrong repair twice over.
			//
			// It was wrong because that defect had a REAL cause which I then found and fixed:
			// Views/Reports/Studio renders through the inventory shell, and the shell was telling
			// the assistant it was the stock board. The assistant answered honestly about a screen
			// it had been lied to about. With the lie gone, that screen has no page assistant at
			// all and the question never reaches here.
			//
			// And it was wrong because it put a hand-written vocabulary IN FRONT OF THE MODEL —
			// the exact arrangement this whole layer was rebuilt to get rid of. It immediately
			// produced its own failure: «الدنيا عاملة ايه في المخزن» stopped being answerable,
			// because the sentence says «المخزن» and the screen is titled «المخزون», two related
			// but different words. A gate that refuses a plain question about the store, to guard
			// against a defect already fixed at its source, is a bad trade.
			//
			// So the decision rests where the architecture puts it: the model named this screen
			// and called the sentence a question, and a report is what this screen has to say.
			// AsksAboutScreenAsync remains for the FALLBACK path below, where there is no model
			// and the vocabularies are all there is — which is the one place a keyword gate belongs.
			//
			// I made this fallback an hour ago on the reasoning that silence from the right screen
			// is the worst outcome. That reasoning was half right and the half I got wrong is the
			// one that reached the owner: he opened the REPORT DESIGNER, asked whether it could
			// help him design a report, and was handed the warehouse inventory — thirteen expired
			// cartons, twenty-one items out of stock. The screen was wrong for other reasons, but
			// even on the RIGHT screen that question deserves "I cannot help you with that",
			// not a page of figures nobody asked for.
			//
			// "Always say something" is how an assistant becomes confidently irrelevant, which is
			// the single complaint running through every defect found today. So the report is
			// offered only when the sentence is ABOUT the screen's state — which the vocabulary
			// can tell, because that is exactly what NeedsAttention and the screen's own subjects
			// are for. Anything else gets a plain no, and a plain no is an answer.
			var report = await assistant.ReportAsync(pageKey, ct);
			if (!report.Answered) return null;
			return new
			{
				ok = false,
				lang = Lang,
				kind = "answer",
				// THE SCREEN THAT ANSWERED, named — this shape was the one answer in the layer that
				// did not say where it came from, so a report from the right screen and a report
				// from the nearest one read identically and no test could tell them apart. It
				// matters more now that a LEARNED wording can route a sentence here.
				page = pageKey,
				spoken = Say(report.Spoken),
				understood = "",
				notes = Say(report.Message),
				rows = Array.Empty<object>(),
				facts = report.Figures.Select(f => $"{Say(f.Label)}: {f.Value}")
					.Concat(report.Findings.Where(f => f.Attention).Select(f => Say(f.Text)))
					.ToList(),
				suggestions = Array.Empty<object>(),
			};
		}

		/// <summary>A procedure, shaped the one way the panel knows how to draw one.</summary>
		private static object HowTo(PageProcedureAnswer how) => new
		{
			ok = false,
			lang = Lang,
			kind = "howto",
			// The first way's screen and act. When several ways tie they are genuinely equal
			// readings, and the one reported is the one shown first - same order, no second rule.
			page = how.Ways.Count > 0 ? how.Ways[0].Page : null,
			act = how.Ways.Count > 0 ? how.Ways[0].ActKey : null,
			spoken = Say(how.Spoken),
			notes = Say(how.Notes),
			ways = how.Ways.Select(w => new
			{
				key = w.ActKey,
				page = w.Page,
				// Can the assistant do this one, or only say where it is done? The panel must
				// not offer "say this and I will do it" for a job it cannot carry out.
				performed = w.Performed,
				title = Say(w.Title),
				where = Say(w.Where),
				url = w.Url,
				authority = Say(w.Authority),
				example = Say(w.Example),
				steps = w.Steps.Select(Say).Where(x => x.Length > 0).ToList(),
			}).ToList(),
		};

		/// <summary>An order that belongs to another screen, drawn as a how-to with ONE way that CARRIES it.</summary>
		/// <remarks>
		/// The how-to shape, not a new one, so the panel draws it with the code it already has. The way's
		/// link takes the sentence along (`#ai=`); the screen it opens plans it in its own panel, under its
		/// own gate, and nothing is saved until the person confirms there.
		/// </remarks>
		internal static object Elsewhere(PageBelonging away, string sentence)
		{
			var url = away.Url + "#ai=" + Uri.EscapeDataString(sentence.Trim());
			var screenAr = away.Title.Ar; var screenEn = away.Title.En;
			return new
			{
				ok = false,
				lang = Lang,
				kind = "howto",
				page = away.Page,
				act = away.Act,
				spoken = Say(AskText.Of(
					$"هذا يُنفَّذ في شاشة «{screenAr}». افتحها وسأجهّز لك الطلب هناك، ولن يُحفظ شيء قبل أن توافق.",
					$"This is done on the “{screenEn}” screen. Open it and I will prepare it there; nothing is saved until you confirm.")),
				notes = "",
				ways = new[]
				{
					new
					{
						key = away.Act,
						page = away.Page,
						performed = false,
						carry = true,
						title = Say(away.ActTitle),
						where = Say(away.Where),
						url,
						authority = "",
						example = "",
						steps = new List<string>(),
					},
				},
			};
		}

		/// <summary>An answer, shaped the one way the panel knows how to draw one.</summary>
		private static object Answer(PageAnswer a) => new
		{
			ok = false,
			lang = Lang,
			kind = "answer",
			// WHICH SCREEN ANSWERED. Additive: the panel may ignore it and nothing changes.
			// It exists because every reply this layer has ever got wrong was wrong about the
			// SCREEN and right about the words, and the words are all the reply ever carried.
			page = a.Page,
			act = (string?)null,
			spoken = Say(a.Spoken),
			understood = "",
			notes = Say(a.Notes),
			rows = a.People.Select(p => new { name = p.Name, code = p.Detail, photo = p.Photo, initials = p.Initials, href = p.Url }).ToList(),
			// THE WORKED-OUT LINES. «أطول انتظار» and «التالي» are computed exactly by the page and
			// were once dropped on the floor between here and the panel.
			facts = a.Facts,
			suggestions = Array.Empty<object>(),
		};

		// ---- the report: where this screen stands ----------------------------------------------
		public static async Task<object> ReportAsync(IPageAssistant assistant, string? page, string fallback,
			CancellationToken ct = default)
		{
			var r = await assistant.ReportAsync(Key(page, fallback), ct);
			return new
			{
				ok = r.Answered,
				code = r.Refusal.ToString(),
				message = Say(r.Message),
				spoken = Say(r.Spoken),
				figures = r.Figures.Select(f => new { key = f.Key, label = Say(f.Label), value = f.Value, attention = f.Attention }).ToList(),
				findings = r.Findings.Select(f => new { text = Say(f.Text), attention = f.Attention }).ToList(),
				at = r.AtUtc,
				authority = r.Provenance.Authority,
				sources = r.Provenance.Sources,
			};
		}

		// ---- the catalogue: what the assistant can be asked to DO here --------------------------
		public static async Task<object> ActionsAsync(IPageAssistant assistant, string? page, string fallback,
			CancellationToken ct = default)
		{
			var acts = await assistant.ActionsAsync(Key(page, fallback), ct);
			return new { ok = true, lang = Lang, actions = acts.Select(a => new { key = a.Key, title = Say(a.Title), example = Say(a.Example) }).ToList() };
		}

		// ---- the plan: what it WOULD do, nothing written ----------------------------------------
		/// <param name="learning">
		/// WHAT IT LEARNED FROM BEING WRONG — and it is taken HERE, not inside the gate, because
		/// only this method knows what the person actually received. The planner refusing is not a
		/// gap: the how-to layer and the Ask layer both sit behind it and answer most of what gets
		/// that far. A sentence is written down as a gap only on the one path where nothing at all
		/// came back. See AskLearning.
		/// </param>
		public static async Task<object> PlanAsync(IPageAssistant assistant, IAskService ask, string? q, string? page,
			string fallback, IAskLearning? learning = null, CancellationToken ct = default)
		{
			if (string.IsNullOrWhiteSpace(q) || q.Length > 400)
				return new { ok = false, lang = Lang, code = "NotUnderstood", message = Ar ? "اكتب ما تريد تنفيذه في جملة أقصر." : "Say what you want done, in a shorter sentence." };

			// ANSWER IN THE LANGUAGE HE WROTE IN. Before this, an English question on an Arabic
			// screen was answered in Arabic — the owner typed «you wiht me ?» and was told, in
			// Arabic, that he had not been understood. See ReplyLanguage: words follow the writer,
			// figures keep the screen’s own formatting.
			ReplyLanguage.Follow(q);

			var key = Key(page, fallback);

			// ---- SEVERAL JOBS IN ONE SENTENCE --------------------------------------------------------
			//
			// «انقل الصفقة إلى التأهيل وسجّل مكالمة مع دلتا بكرة» is two acts of this screen. Each part is
			// planned on its own — its own authority, its own fields — and drawn as its own card with its
			// own confirm. Nothing is run together and nothing is saved before it is confirmed.
			//
			// IN ORDER, ONE AT A TIME, AND ACROSS SCREENS (AI-5). «افتح ملفًا لسالم ثم سجّل وصوله» is two
			// screens' acts, and the second needs what the first makes. So only the FIRST step is planned
			// now; the rest are listed, and each is planned after the one before it has run — carrying the
			// new file number when the step points back at it. A step that fails stops the rest.
			//
			// A PERSON PICKED ON A STEP'S CARD comes back here as that pick's own sentence. When it was a
			// step of a chain, the steps behind it were held for it, and they are still waiting.
			if (await assistant.ResumeAsync(q, ct) is { Step: { } at } resumed)
				return new
				{
					ok = true,
					lang = Lang,
					kind = "steps",
					spoken = Ar ? "أتابع طلبك من هذه الخطوة." : "I am carrying on with your request from this step.",
					steps = new[] { PlanShape(resumed, at.Number, at.Said) },
					restNote = Ar ? "ثم بعد نجاح ما قبله:" : "Then, once the one before it succeeds:",
					rest = resumed.Then.Select(s => new { step = s.Number, said = s.Said }).ToList(),
				};

			var chain = await assistant.ChainAsync(key, q, ct);
			if (chain != null)
			{
				var later = chain.Skip(1).ToList();
				var first = await assistant.PlanStepAsync(chain[0], later, null, ct);
				return new
				{
					ok = true,
					lang = Lang,
					kind = "steps",
					spoken = Ar
						? $"في طلبك {(chain.Count == 2 ? "عملان" : PageSayCount(chain.Count) + " أعمال")}. سأعرض عليك كل عمل في بطاقته بالترتيب، ولا يُحفظ أي عمل قبل موافقتك، وإن تعذّر عمل توقّفتُ عمّا بعده."
						: $"Your request has {chain.Count} parts. I will show you each one on its own card, in order. Nothing is saved until you confirm it, and if one fails I stop before the rest.",
					steps = new[] { PlanShape(first, 1, chain[0].Said) },
					restNote = Ar ? "ثم بعد نجاح ما قبله:" : "Then, once the one before it succeeds:",
					rest = later.Select(s => new { step = s.Number, said = s.Said }).ToList(),
				};
			}

			// ---- THE MODEL READS THE SENTENCE FIRST ------------------------------------------------
			//
			// Everything below this was a hand-written vocabulary, and every defect the owner found
			// was answered by adding another phrasing to it. He stopped me: a person should be able
			// to ask ANYTHING, not a sentence in a shape somebody anticipated. He was right — a
			// rulebook has no end, because people do not speak from a list.
			//
			// The local model was already here and was being used as a TYPIST: the lists chose the
			// subject, the screen and the act, and the model was handed the result to phrase. Now
			// it reads the sentence and says what KIND it is and what it is about, judged by
			// meaning. The lists stay, behind it, for when the engine is cold.
			//
			// It changes what is UNDERSTOOD and nothing about what is permitted: it picks from the
			// registered catalogue, ids outside it are dropped, every page and act re-derives its
			// own authority afterwards exactly as before, and an act still goes through
			// plan → show → confirm → run.
			var read = await assistant.ReadAsync(key, q, ct);

			// THE MODEL MAY CALL AN ORDER A QUESTION, AND THE COST IS NOT SYMMETRIC.
			//
			// «حوّل 2 من شاش معقم من المخزن الرئيسي الى فرع 2» — a complete instruction, with the
			// quantity, the item and both warehouses — came back classified as "how", so the
			// assistant EXPLAINED HOW TO DO IT instead of doing it. That is the worst possible
			// reply to somebody who just told you to do something.
			//
			// The two mistakes are not equally bad. Treat a how-question as an order and the person
			// gets a plan with a confirm button, reads it, and declines: one wasted press. Treat an
			// order as a how-question and the work does not happen and they are lectured instead.
			//
			// So the model's "how" needs a second opinion that cannot be talked out of it: a
			// how-word has to be PRESENT. «ازاي», «كيف», «خطوات», "how do i" — these are short,
			// unmistakable, and somebody asking how virtually always says one. Without one, the
			// sentence goes to the planner, where the confirm step protects the person anyway.
			// AN EXPLICIT HOW-WORD OUTRANKS THE MODEL'S OPINION ABOUT THE KIND.
			//
			// «ازاي اعمل تسجيل وصول» was asked twice, minutes apart, against the same build and the
			// same engine. The first time it was read as a how-question. The second time the model
			// called it a question, the screen's report answered, and it came back "there are no
			// patients in the queue". Identical sentence, identical everything, two different
			// answers — and the wrong one is the owner's screenshot.
			//
			// The condition used to be "the model said HowTo AND a how-word is present", so the
			// model's guess could veto a signal that is not a guess at all. Somebody who typed
			// «ازاي» or «خطوات» or «الطريقة» has told us what kind of sentence this is; that is
			// evidence, and the model's classification is an opinion about the same thing. Where
			// the two disagree the evidence wins, which is the rule this layer keeps re-learning.
			//
			// It also makes the whole class DETERMINISTIC. A router that answers differently on
			// the second identical ask is not routing, and no amount of measuring the first answer
			// would have found this.
			bool howWord = await assistant.ReadsAsHowToAsync(key, q, ct);
			if (howWord)
			{
				var told = await assistant.HowToAsync(read.ActKey ?? read.PageKey ?? key, q, ct);

				// A REFUSAL IS NOT AN ANSWER, SO IT IS NOT A REASON TO STOP LOOKING.
				//
				// HowToAsync reports Answered for "the product does not do that" as well, because a
				// clear no IS the right reply to a how-question it cannot place. But the model is
				// the one that decided this WAS a how-question, and it can be wrong about the kind
				// as easily as about the subject: «الشراء التلقائي اقترح ايه» — what did
				// auto-purchasing suggest — is a question about an OUTPUT, and it came back as
				// "there is no recorded way to do that".
				//
				// So a how-answer that names at least one way is taken; one that names none is set
				// aside and the sentence is tried as a question, which is what it probably was. The
				// refusal is still there to fall back on if nothing else answers either.
				if (told.Ways.Count > 0) return HowTo(told);

				// A REPORT IS NOT A SECOND OPINION ABOUT A HOW-QUESTION.
				//
				// «لو محتاج اجل مريض ماهي الطريقة» — how do I postpone a patient — was answered
				// with "0 are waiting, 0 are with a doctor". The how-layer had correctly found no
				// way (nothing postpones an appointment from this screen) and said so, and that
				// honest answer was then thrown away in favour of the queue, because the report
				// fallback was tried FIRST and a report always has something to say.
				//
				// Reaching here means a how-word is present — ReadsAsHowToAsync requires one — so
				// the sentence IS a how-question. "The product does not do that from here, and
				// here is what it does" is the right reply to it. The screen's figures are the
				// answer to a question nobody asked, which is this layer's oldest defect.
				//
				// The report fallback stays for the case it was added for: the model calling a
				// question about an OUTPUT a how-question, where the how-layer returns nothing at
				// all rather than a reasoned refusal.
				// A HOW-WORD SAYS "HOW", NOT "HOW DO I".
				//
				// The paragraph above is right that a how-word means a how-question, and wrong that
				// a how-question is always about a PROCEDURE. «كل فريق بيوزع شغله إزاي؟» — how does
				// each team hand its work out — carries «إزاي» and asks nothing of the person: it
				// asks how a thing is CONFIGURED, and the answer is a column on the screen in front
				// of them. It was refused with "there is no recorded way to do that", followed by a
				// list of patient-registration acts, on the task-teams screen.
				//
				// So the screen's OWN answer is allowed to pre-empt the refusal — and only that.
				// The report is still not, which is exactly the distinction the paragraph above
				// draws and the reason the postponed-patient defect it describes stays fixed: a
				// report always has something to say, so it would answer every how-question; a
				// page's AnswerAsync returns null unless the page genuinely handles THIS sentence,
				// so it answers none of the ones that paragraph is protecting. Nothing is reordered
				// for a sentence no page claims, and the refusal below is still what they get.
				// THE SCREEN THEY ARE ON IS ASKED TOO, NOT ONLY THE ONE THE MODEL GUESSED.
				// read.PageKey is the model's opinion about the subject and is frequently another
				// module's screen; asking only that one left the person's own screen unasked about
				// its own column. `key` is where they are standing, which is not an opinion.
				var saidHere = await assistant.AnswerAsync(read.PageKey ?? key, q, ct)
					?? (string.Equals(read.PageKey, key, StringComparison.OrdinalIgnoreCase)
						? null
						: await assistant.AnswerAsync(key, q, ct));
				if (saidHere is { Answered: true }) return Answer(saidHere);

				if (told.Answered) return HowTo(told);

				var asAsk = await FromScreen(assistant, read.PageKey ?? key, q, ct);
				if (asAsk != null) return asAsk;
			}
			// THE MODEL’S OPINION, UNLESS THE CATALOGUE HAS EVIDENCE AGAINST IT.
			//
			// Same rule as the how-word above, now applied to the other half of the classification,
			// because the same defect was sitting here and nothing was measuring it. «افتح ملف
			// لست اسمها هدى العجمي Huda Alajmi الرقم المدني 287051200123 مواليد 3/5/1990»
			// — a reception desk opening a file, with the name, the civil id and the birthday in it
			// — was classified Ask, routed to BILLING, and answered «82 open bills, 20726.31 KWD
			// outstanding». Twice, identically. «افتح ملف» is the register act’s own declared
			// phrase and the question vocabulary scored nothing on that sentence.
			//
			// A declared phrase of a declared act MATCHING is evidence; a classification is an
			// opinion about the same sentence. Where they disagree the evidence wins. Nothing is
			// taken away from the Ask layer: if the planner then fails to produce an act, the
			// NotUnderstood path below asks exactly the same question of exactly the same surfaces.
			if (read.Kind == PageRouteKind.Ask && !await assistant.NamesAnActAsync(key, q, ct))
			{
				// The model named the SCREEN; that screen's own gate and its own answer decide.
				var named = read.PageKey ?? key;

				// UNLESS THE SCREEN IN FRONT OF THE PERSON HOLDS WHAT THEY NAMED.
				//
				// «دكتور احمد زكريا», typed at the reception desk, went to the appointments
				// screen and came back «لا مواعيد اليوم» — true of the day and nothing to do
				// with the man, who was in paediatrics with his clinic open. The desk holds that
				// record and was never asked. The claim is not "I could answer this"; it is "the
				// sentence names a record I hold", checked by looking it up. See IPageAi.ClaimsAsync.
				if (!string.Equals(named, key, StringComparison.OrdinalIgnoreCase)
					&& await assistant.ClaimsAsync(key, q, ct))
					named = key;

				var byModel = await FromScreen(assistant, named, q, ct);
				if (byModel != null) return byModel;
			}

			// A "do" falls through to the planner below, which selects the act by the same
			// catalogue and then plans it — the model's reading does not skip the plan, the
			// confirmation, or either authority check.

			// ---- "HOW DO I DO THAT?" IS ASKED AND ANSWERED BEFORE ANYTHING ELSE --------------------
			//
			// It is a third KIND of sentence, not a weaker question and not a vaguer instruction, so
			// it must leave the ask-versus-act weighing entirely rather than compete in it. Asked
			// «ازاي اسجل فاتورة مشتريات», the weighing saw the whole buying vocabulary and answered
			// "4 orders are open, worth 6,635.00" — true, and not the question. Asked «ايه الشاشات
			// اللي اعدي عليها» it offered "7 things need your attention".
			//
			// Answered from what the acts DECLARE — their screen, their permission, their steps —
			// so it cannot drift away from the product the way a written guide does.
			// (The second how-to check that used to sit here is gone. Once an explicit how-word
			// is enough on its own, every sentence carrying one has already been answered above,
			// and a second identical check would never fire. Dead code that reads as live is how
			// the next person reasons about a path that cannot run.)

			// WHICHEVER SAYS MORE IS TRIED FIRST — and only tried. «مين مجاش؟» reads as a question
			// on two words and as the dialysis unit's absence act on one, so the question goes
			// first; if no screen can answer it, the act still runs below exactly as before.
			// Nothing is taken away from the acts: the order changes, not the catalogue.
			if (await assistant.ReadsAsQuestionAsync(key, q, ct))
			{
				var first = await assistant.AnswerAnywhereAsync(key, q, ct);
				if (first is { Answered: true }) return Answer(first);
			}

			var plan = await assistant.PlanAsync(key, q, ct);

			// NOT AN ACT? THEN IT WAS A QUESTION — ASK IT.
			//
			// The owner typed «قائمة الاطباء» and was told the assistant did not understand. It did
			// not, and it was right not to: that is not an instruction to do something, so no
			// IPageAction could match. But the product ALREADY knew the answer — the Ask layer has a
			// practitioners surface — and the two halves had no door between them. From where the
			// person is standing there is one assistant, and being refused by the half that acts
			// when the half that answers was holding the answer is indefensible.
			//
			// THE SCREEN GETS FIRST REFUSAL ON ITS OWN SUBJECT, then any screen, then the general
			// layer. «قائمة المرضى» at a reception desk means today's board, which the page can
			// answer from the rows already in front of the person; the general layer answers the
			// same words with a COUNT and a caveat — true, and not what anybody at the counter
			// wanted. Each page re-derives its own authority and Ask goes through its own gate, so
			// this widens what may be ASKED and nothing about what may be READ.
			if (plan.Refusal == AskRefusal.NotUnderstood)
			{
				// AN ORDER FOR ANOTHER SCREEN IS STILL AN ORDER. Before the sentence is tried as a question,
				// the acts of every OTHER screen this person may use are asked by the same closed matcher.
				// A hit is not run here: the person is sent to that screen, whose own panel plans, shows and
				// asks for confirmation. See IPageAssistant.ActElsewhereAsync.
				var away = await assistant.ActElsewhereAsync(key, q, ct);
				if (away != null) return Elsewhere(away, q);

				var mine = await assistant.AnswerAnywhereAsync(key, q, ct);
				if (mine is { Answered: true }) return Answer(mine);

				// NAMING A JOB IS NOT ASKING A QUESTION, AND IT IS NOT NONSENSE EITHER.
				//
				// «تسجيل مريض جديد» — the most ordinary sentence anybody says at a reception desk,
				// and word for word what this product's own menu calls the screen — came back as
				// "I did not understand what you want done here." No act matched, because opening
				// a patient file is not something this assistant performs, and that was the end of
				// it.
				//
				// But people name a task far more often than they command one, and the product
				// plainly does this task. So before giving up, ask the procedure layer, which now
				// knows about work done on SCREENS as well as work done by acts. It still refuses
				// unless two distinct words of the sentence are accounted for, so a stray word
				// cannot conjure up a confident set of steps.
				//
				// This runs AFTER AnswerAnywhere on purpose: a real answer about real data beats
				// instructions for getting it yourself.
				var named = await assistant.HowToAsync(key, q, ct);
				if (named.Ways.Count > 0) return HowTo(named);

				var answer = await ask.AskTextAsync(q, "pageai:" + key, ct);
				if (answer.Answered)
					return new
					{
						ok = false,
						lang = Lang,
						kind = "answer",
						// NO SCREEN. This is the general Ask layer, reached only when no page
						// could answer - saying so is the honest report, and a null here in the
						// eval means "nothing claimed it", which is sometimes the right answer.
						page = (string?)null,
						act = (string?)null,
						spoken = Say(answer.Spoken),
						understood = Say(answer.Understood),
						notes = Say(answer.Notes),
						rows = WithInitials(answer.Rows),
						suggestions = answer.Suggestions.Select(s => new { s.Label, s.Question }).ToList(),
					};
			}

			// ---- WHAT IT LEARNED, BEFORE IT GIVES UP ------------------------------------------------
			//
			// Every layer has now failed on this sentence. Before calling it a gap, the assistant
			// asks its own memory: has this wording, or one close to it, been followed by somebody
			// getting their work done on a particular SCREEN, often enough and across enough
			// visits to be evidence?
			//
			// If so that screen answers — through FromScreen, which asks the screen itself and
			// falls back to its report, both under that screen's OWN gate. Learning widens what is
			// UNDERSTOOD and nothing about what is permitted: the screen re-derives its company
			// and its module action here exactly as if it had been opened.
			//
			// AND NOTHING LEARNED REACHES AN ACT THIS WAY. ScreenFor answers with screens only.
			// A wording for something that writes is reachable only after a person approved it,
			// and then only through the ordinary planner, which still plans → shows → confirms.
			var learned = learning?.ScreenFor(q!);
			if (!string.IsNullOrEmpty(learned))
			{
				var fromLearned = await FromScreen(assistant, learned!, q!, ct);
				if (fromLearned != null) return fromLearned;
			}

			// NOTHING CAME BACK. Every layer has now had the sentence — the model, the how-to, this
			// screen's acts, every screen's own answer, the Ask layer, and its own memory — and none
			// of them had anything for the person. THAT is a gap, and the only thing worth learning.
			//
			// It is not a lesson yet. The wording is held for a few minutes, and becomes one only
			// if this same visit then gets that job done. Even then: a wording for a question comes
			// into force by itself, a wording for an act never does. (AskLearning, the red line.)
			if (string.IsNullOrEmpty(plan.ActionKey))
				learning?.Refused(key, q!, plan.Refusal);

			return PlanShape(plan);
		}

		/// «ثلاثة» … «خمسة»: the count of jobs is never more than five (StepsAsync caps it).
		private static string PageSayCount(int n) => n switch { 3 => "ثلاثة", 4 => "أربعة", 5 => "خمسة", _ => n.ToString(System.Globalization.CultureInfo.InvariantCulture) };

		/// <summary>ONE shape for a plan, whether it stands alone or is one step of several.</summary>
		internal static object PlanShape(PagePlan plan, int? step = null, string? said = null) => new
		{
			ok = plan.Ready,
			// which step of a several-step sentence, and the words that step was planned from
			step, said,
			lang = Lang,
			// "do" ONLY WHEN AN ACT WAS ACTUALLY SELECTED - and still "do" when that act then
			// refused, because a plan that came back asking for a missing warehouse was read
			// as an order and stopped for a good reason. That case must stay visible.
			//
			// But no act means nothing was understood as an instruction, and claiming "do"
			// with an empty act key would be this layer's own recurring defect wearing a new
			// coat: a confident label over nothing. Say unknown, and name no screen - "I did
			// not understand" is an answer, and a better one than a true sentence about
			// whatever screen happened to be nearest.
			kind = string.IsNullOrEmpty(plan.ActionKey) ? "unknown" : "do",
			page = string.IsNullOrEmpty(plan.ActionKey) ? null : plan.Page,
			act = string.IsNullOrEmpty(plan.ActionKey) ? null : plan.ActionKey,
			// WHAT CONFIRMING THIS COSTS IF IT WAS A MISTAKE: "Reversible", "Correctable",
			// "Final". The panel asks for confirmation in proportion to it, instead of
			// asking the same question for a priority change and a dispensed drug — which
			// is what teaches people to press yes without reading.
			undo = plan.Undo.ToString(),
			planId = plan.Ready ? plan.Id : null,
			code = plan.Refusal.ToString(),
			message = Say(plan.Message),
			action = Say(plan.ActionTitle),
			summary = Say(plan.Summary),
			// Each field carries its OWN problem. The browser renders it beneath that field and
			// nowhere else — never a banner, never a toast (the owner's standing rule for every
			// form in the product, and a plan is a form the assistant filled in).
			// photo: null when the field is not a person; "" when they are one with no picture
			// on file, which the browser draws as their initials rather than a stranger's icon.
			fields = plan.Fields.Select(f => new { key = f.Key, label = Say(f.Label), value = f.Value,
												  problem = Say(f.Problem), warning = Say(f.Warning),
												  photo = f.Photo, detail = f.Detail, initials = f.Initials }).ToList(),
			suggestions = plan.Suggestions.Select(s => new { s.Label, s.Question }).ToList(),
			choices = plan.Choices.Select(c => new { c.Label, c.Detail, c.Photo, c.Question, c.Initials }).ToList(),
		};

		// ---- the conversation: the model writes, streamed, grounded -----------------------------
		//
		// Nothing here saves: when the words name an act the reply is a single line telling the
		// browser to plan it instead, and the plan goes through the confirm step exactly as a typed
		// one does.
		//
		// STREAMED AS SERVER-SENT EVENTS. Measured on this machine the model writes Arabic at 6.4
		// tokens a second, so a paragraph is half a minute. Delivered whole it reads as a hang;
		// delivered as it is written it reads as thinking. The deterministic answer is still the
		// floor underneath — AssistantChat yields it when the engine gives nothing.
		public static async Task ChatAsync(HttpResponse response, IAssistantChat chat, string? q, string? c,
			string? page, string fallback, CancellationToken ct = default)
		{
			response.ContentType = "text/event-stream; charset=utf-8";
			response.Headers["Cache-Control"] = "no-cache";
			response.Headers["X-Accel-Buffering"] = "no";   // a proxy must not hold the pieces back

			async Task Send(string eventName, object payload)
			{
				await response.WriteAsync($"event: {eventName}\ndata: {System.Text.Json.JsonSerializer.Serialize(payload)}\n\n", ct);
				await response.Body.FlushAsync(ct);
			}

			if (string.IsNullOrWhiteSpace(q) || q.Length > 400)
			{
				await Send("done", new { ok = false, message = Ar ? "اكتب سؤالًا أقصر." : "Ask a shorter question." });
				return;
			}

			// THE SAME RULE AT THIS DOOR. The conversation writes prose, so answering it in the
			// wrong language is more jarring here than anywhere — and the model is told which
			// language to write in by the same CurrentUICulture this sets. See ReplyLanguage.
			ReplyLanguage.Follow(q);

			// THE QUESTION TRAIL (development plan, phase 0): every question is recorded with how it ended, and its id
			// goes back with "done" so the panel can offer a useful / not useful mark. Never fails the reply.
			var clock = System.Diagnostics.Stopwatch.StartNew();
			var pageKey = Key(page, fallback);
			async Task<string> Trail(string outcome, string? chosen, string? by)
			{
				try
				{
					var services = response.HttpContext.RequestServices;
					if (services.GetService(typeof(IAskTrail)) is not IAskTrail trail) return "";
					var context = services.GetService(typeof(CrossBuy.BL.Platform.IBusinessContextAccessor)) is CrossBuy.BL.Platform.IBusinessContextAccessor a
						? await a.TryGetCurrentAsync(ct) : null;
					return trail.Record(new AskTrailEntry
					{
						Door = "chat", Page = pageKey, Question = q ?? "", Chosen = chosen, AnsweredBy = by,
						Outcome = outcome, Ms = clock.ElapsedMilliseconds, CompanyId = context?.CompanyId ?? 0, ConversationId = c,
					});
				}
				catch (Exception) { return ""; }
			}

			ChatOpening opening;
			try { opening = await chat.OpenAsync(pageKey, q, ct); }
			catch (OperationCanceledException) { return; }

			// A HOW-QUESTION IS ANSWERED, NOT DISCUSSED AND NOT PLANNED.
			//
			// IT GETS ITS OWN EVENT rather than borrowing the act's. The panel announces an act
			// with «هذا إجراء يُنفَّذ — وهذا ما سيُحفظ» before the plan comes back, and for a
			// how-question nothing will be saved at all, so that line was a promise about the
			// wrong thing. Making the panel retract it afterwards would mean the server knew the
			// kind and let the browser guess anyway — this layer's own recurring defect, moved
			// into the markup.
			//
			// SHAPED BY THE SAME FUNCTION THE PLAN ENDPOINT USES, so the panel draws one kind of
			// procedure however it was reached. The model is not consulted: every word here was
			// read back from what the acts and tasks declare.
			if (opening.Move == ChatMove.HowTo && opening.Elsewhere != null)
			{
				await Send("howto", Elsewhere(opening.Elsewhere, q ?? ""));
				await Send("done", new { ok = true, trail = await Trail(AskTrail.Outcomes.HowTo, opening.Chosen, null) });
				return;
			}
			if (opening.Move == ChatMove.HowTo && opening.Procedure != null)
			{
				await Send("howto", HowTo(opening.Procedure));
				await Send("done", new { ok = true, trail = await Trail(AskTrail.Outcomes.HowTo, opening.Chosen, null) });
				return;
			}

			// An act leaves the conversation and becomes a plan the person confirms.
			if (opening.Move == ChatMove.Act)
			{
				await Send("act", new { question = opening.ActQuestion, lang = Lang });
				await Send("done", new { ok = true, trail = await Trail(AskTrail.Outcomes.Act, opening.Chosen, null) });
				return;
			}

			await Send("start", new { model = chat.ModelReady });
			try
			{
				await foreach (var piece in chat.ReplyAsync(c ?? "default", q, opening, ct))
					await Send("token", new { t = piece });
			}
			catch (OperationCanceledException) { return; }

			// THE ROWS THE WORDS WERE MADE FROM, sent after them and drawn under them.
			//
			// A 4B model's prose is a convenience; the table is the record. Sending the rows is what
			// makes that true rather than said — a clinician who doubts a line in the summary can
			// read the line itself, without leaving the panel and without trusting the paraphrase.
			// It is the only control there is against a summary that quietly drops an allergy or
			// transposes a dose, because that failure writes nothing, triggers no act, and would
			// otherwise leave no trace at all.
			//
			// AFTER the tokens, so the sentence arrives first and the evidence settles under it;
			// the rows are already in hand, so nothing is waited for.
			if (opening.Evidence is { Count: > 0 })
				await Send("evidence", new { rows = WithInitials(opening.Evidence), lang = Lang });

			var ended = string.IsNullOrEmpty(opening.Outcome) ? AskTrail.Outcomes.Model : opening.Outcome;
			await Send("done", new { ok = true, trail = await Trail(ended, opening.Chosen, opening.AnsweredBy) });
		}

		// ---- the run: the only one of the five that writes --------------------------------------
		public static async Task<object> RunAsync(IPageAssistant assistant, string? planId, CancellationToken ct = default)
		{
			var done = await assistant.RunAsync(planId ?? "", ct);

			// ONE STEP OF SEVERAL (AI-5): the next is planned only now, after this one RAN; any other
			// outcome stops the chain, and the steps that will not happen are named, not dropped.
			object? next = null;
			string? stopNote = null;
			IReadOnlyList<PageStep> stopped = Array.Empty<PageStep>();
			IReadOnlyList<PageStep> waiting = Array.Empty<PageStep>();
			if (done.Then.Count > 0)
			{
				if (done.Ok)
				{
					var step = done.Then[0];
					var planned = await assistant.PlanStepAsync(step, done.Then.Skip(1).ToList(), done, ct);
					next = PlanShape(planned, step.Number, step.Said);
					if (!planned.Ready && done.Then.Count > 1)
					{
						// Waiting on a pick, the steps behind it wait too (held by PlanStepAsync); anything else stops them.
						var after = done.Then.Skip(1).ToList();
						if (planned.Choices.Count > 0 && planned.Then.Count > 0)
						{
							waiting = after;
							stopNote = Ar ? "اختر الشخص في هذه الخطوة، وتبقى الأعمال التالية تنتظر دورها:" : "Pick the person in this step; the ones after it stay waiting:";
						}
						else
						{
							stopped = after;
							stopNote = Ar ? "هذه الخطوة تحتاج تصحيحًا، فلم أخطّط لما بعدها:" : "This step needs correcting, so I have not planned the ones after it:";
						}
					}
				}
				else
				{
					stopped = done.Then;
					stopNote = Ar ? "توقّفتُ هنا، فلم يُنفَّذ ما بعد هذا العمل:" : "I stopped here, so these were not done:";
				}
			}

			return new
			{
				ok = done.Ok, lang = Lang, code = done.Code, message = Say(done.Message), id = done.Id, url = done.Url,
				next, stopNote,
				stopped = stopped.Select(s => new { step = s.Number, said = s.Said }).ToList(),
				waiting = waiting.Select(s => new { step = s.Number, said = s.Said }).ToList(),
			};
		}
	}
}
