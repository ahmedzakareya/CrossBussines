using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CrossBuy.BL.Platform.Ai
{
	// =================================================================================================
	// "HOW DO I DO THAT?" — THE THIRD KIND OF SENTENCE.
	//
	// The assistant knew two: a QUESTION about a figure, and an INSTRUCTION to carry work out. It
	// did not know a third, and the result was not a refusal but a confident wrong answer. Asked
	// «ازاي اسجل فاتورة مشتريات» — how do I record a purchase invoice — it replied "4 orders are
	// open, worth 6,635.00". Every word of that is true. None of it was the question. Asked «ايه
	// الشاشات اللي اعدي عليها» it offered "7 things need your attention".
	//
	// That is the same defect the owner first complained about, in a third place: a true sentence
	// about a different subject reads as an answer and gets believed.
	//
	// WHERE THE ANSWER COMES FROM, AND WHY IT CANNOT GO STALE QUIETLY.
	//
	// Nothing here is written documentation. Every part is READ BACK from a declaration the running
	// system already depends on:
	//   · the SCREEN and the way to it   — IPageAi.Where / IPageAi.Url
	//   · the AUTHORITY you need          — IPageAction.Module + .Action, the same pair the gate checks
	//   · what to SAY instead             — IPageAction.Example, the same chip the panel offers
	//   · the by-hand path                — IPageAction.Steps
	//
	// So a screen that moves, an act that changes its permission, or one that is withdrawn takes
	// this answer with it. Documentation written beside the code would have kept saying the old
	// thing in a confident voice, which is the failure mode this whole layer exists to avoid.
	//
	// IT REFUSES RATHER THAN IMPROVISES. If no registered act matches, the honest answer is "the
	// product does not do that from here, and here is what it does do" — never a figure, and never
	// a plausible-sounding set of steps nobody implemented.
	//
	// AUTHORITY STILL DECIDES WHAT IS NAMED. The acts offered are only ones this caller may run:
	// telling somebody the exact path to a screen they will be refused at is a small cruelty, and
	// listing acts by name is itself a disclosure about how the business is organised.
	// =================================================================================================

	/// <summary>WORK THE PRODUCT DOES ON A SCREEN, WHICH THE ASSISTANT DOES NOT DO ITSELF.</summary>
	/// <remarks>
	/// The owner asked «تسجيل مريض جديد» — register a new patient — and was told the assistant did
	/// not understand. It did not, and it was right: opening a patient file is not one of the three
	/// things the front desk assistant can do. It happens on its own screen, behind its own
	/// permission, with a duplicate check that runs while you type because two files for one person
	/// is a serious and painful mistake.
	///
	/// THE EASY FIX WOULD HAVE BEEN THE WRONG ONE. Pointing «تسجيل مريض» at the walk-in act would
	/// have stopped the refusal and produced this layer's signature defect instead: a confident
	/// answer about a different subject. Booking a visit is not opening a file.
	///
	/// So the honest answer — "I do not do that one myself; it is done here, this is the authority
	/// you need and these are the steps" — needed somewhere to come FROM. A task is that: the same
	/// shape as an act for the purpose of being described, and no ability to run.
	///
	/// It carries its own Module/Action so the SAME gate decides whether to name it. Telling
	/// somebody the exact path to a screen that will refuse them is a small cruelty, and the list
	/// of tasks is itself a disclosure about how the business is organised.
	/// </remarks>
	public sealed record PageTask(
		string Key,
		AskText Title,
		/// <summary>The task's OWN screen and route — not the screen that declares it.</summary>
		/// <remarks>
		/// The first version borrowed both from the declaring page, and the answer then told
		/// somebody to register a patient at «مكتب الاستقبال» while its own steps said to go to
		/// «تسجيل مريض». A link and an instruction contradicting each other in the same answer is
		/// worse than either alone: it is the reader who gets blamed for not following it.
		/// </remarks>
		AskText Where,
		string Url,
		/// The authority, checked before this task is so much as named.
		string Module,
		string Action,
		IReadOnlyCollection<string> Keywords,
		IReadOnlyList<AskText> Steps);

	/// <summary>One way of doing one thing, assembled from what the act already declares.</summary>
	public sealed record PageProcedure(
		string ActKey,
		/// <summary>The screen this way lives on. Reported so an answer can be CHECKED.</summary>
		/// <remarks>
		/// Every defect in this layer was a true sentence about the wrong screen, and not one of
		/// them was catchable from the reply: the reply said what it had found, never where it had
		/// found it. A test could read the words and not the routing, so it passed while the owner
		/// was looking at the wrong department's queue. Saying which screen answered is what turns
		/// "it said something plausible" into a question with a right answer.
		/// </remarks>
		string Page,
		AskText Title,
		AskText Where,
		string Url,
		AskText Authority,
		AskText Example,
		IReadOnlyList<AskText> Steps,
		/// <summary>Can the assistant DO this, or only say where it is done?</summary>
		/// <remarks>
		/// The difference matters to the person reading. "Say this and I will do it" and "go to
		/// this screen and do it yourself" are different offers, and rendering them identically
		/// would promise work the assistant cannot carry out — which is worse than not offering.
		/// An act is performed; a task is described.
		/// </remarks>
		bool Performed);

	public sealed class PageProcedureAnswer
	{
		public bool Answered { get; init; }
		public AskText? Spoken { get; init; }
		public AskText? Notes { get; init; }
		public IReadOnlyList<PageProcedure> Ways { get; init; } = Array.Empty<PageProcedure>();
	}

	public static class PageProcedureText
	{
		private static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

		/// <summary>The permission sentence, said the way a person would ask for it.</summary>
		/// <remarks>
		/// "Inventory:doc" is what the gate checks and is unreadable to the person who has to go
		/// and ask somebody for it. The module and the action are named plainly, and the raw pair
		/// is kept beside them so whoever grants it can find it.
		/// </remarks>
		public static AskText Authority(string module, string action)
		{
			// a self-service act needs nothing to be granted: it is the employee acting for themselves
			if (PageAuthority.IsSelf(action, out var bare))
				return AskText.Of(
					$"يكفي أن تكون موظفًا مرتبطًا بحسابك؛ الطلب يُقدَّم باسمك أنت فقط ({module}:{bare}).",
					$"Being an employee linked to your account is enough; the request is made for you only ({module}:{bare}).");
			return AskText.Of(
				$"تحتاج صلاحية «{ActionAr(action)}» في {ModuleAr(module)} ({module}:{action}).",
				$"You need the “{ActionEn(action)}” permission in {module} ({module}:{action}).");
		}

		private static string ModuleAr(string m) => m switch
		{
			"Inventory" => "المخزون",
			"Hospital" => "المستشفى",
			"Accounting" => "الحسابات",
			"Pos" => "نقاط البيع",
			"Hr" => "الموارد البشرية",
			"Tasks" => "المهام",
			_ => m,
		};

		private static string ActionAr(string a) => a switch
		{
			"read" => "الاطلاع",
			"doc" => "تحرير المستندات",
			"purchase" => "الشراء",
			"manage" => "الإدارة",
			"book" => "الحجز",
			"consult" => "الكشف",
			"register" => "تسجيل المرضى",
			"admit" => "التنويم",
			"bill" => "الفوترة",
			"lab" => "المختبر",
			"lab-verify" => "اعتماد نتائج المختبر",
			"clinical-read" => "الاطلاع السريري",
			"confidential-view" => "الاطلاع على السجلات السرية",
			"post" => "الترحيل",
			"approve" => "الاعتماد",
			_ => a,
		};

		private static string ActionEn(string a) => a switch
		{
			"read" => "read",
			"doc" => "documents",
			"purchase" => "purchasing",
			"manage" => "manage",
			"book" => "book",
			"consult" => "consult",
			"register" => "patient registration",
			"admit" => "admit",
			"bill" => "billing",
			"lab" => "laboratory",
			"lab-verify" => "verify lab results",
			"clinical-read" => "clinical read",
			"confidential-view" => "view confidential records",
			_ => a,
		};

		/// <summary>The one line that opens the answer.</summary>
		/// <remarks>
		/// COUNTED THE WAY ARABIC COUNTS. This said «هناك 2 طرق لذلك» — a digit against a broken
		/// plural, which is the one shape that cannot be right for two of anything, and it is the
		/// first line of the answer. Arabic has a dual: two ways is «طريقتان», and the number is
		/// not said at all. PageSay already holds this for ten other nouns; this line was simply
		/// never routed through it.
		/// </remarks>
		public static AskText Opening(int ways) => ways == 1
			? AskText.Of("إليك الطريق:", "Here is how:")
			: AskText.Of($"هناك {PageSay.Ar(ways, PageSay.Ways)} لذلك:", $"There are {ways} ways to do that:");

		/// <summary>What is said when the product genuinely does not do the thing asked.</summary>
		/// <remarks>
		/// NAMES WHAT IT DOES DO, because "I cannot" with nothing after it sends somebody looking
		/// for a screen that does not exist. The list is already filtered by authority.
		///
		/// IT DOES NOT SAY «من هنا», AND THAT WORDING WAS A REAL DEFECT. The list this receives is
		/// every act and skill the CALLER may perform anywhere in the product — that is the point of
		/// the how-to path, which answers "how do I raise a purchase order" from whatever screen you
		/// happen to be standing on. Calling it "from here" turned a product-wide list into a claim
		/// about the current screen: asked on the task-teams screen, it offered «تسجيل وصول مريض»
		/// and «استلام عينة في المختبر» as things to do "from here". Nothing was wrong with the
		/// list; the sentence around it was false, and a false sentence sends somebody hunting for a
		/// button that is on another module's screen. The same for the empty case, which blamed
		/// "this screen" for a search that was never limited to it.
		/// </remarks>
		public static AskText NotHere(IReadOnlyList<AskText> offered)
		{
			if (offered.Count == 0)
				return AskText.Of(
					"لا يوجد إجراء مسجَّل لذلك، ولا إجراء آخر متاح لك بصلاحيتك الحالية.",
					"There is no recorded way to do that, and no other action your current permissions allow.");

			var ar = string.Join("، ", offered.Take(6).Select(x => "«" + x.Ar + "»"));
			var en = string.Join(", ", offered.Take(6).Select(x => "“" + x.En + "”"));
			return AskText.Of(
				$"لا يوجد إجراء مسجَّل لذلك. ما يمكنك تنفيذه بصلاحيتك: {ar}.",
				$"There is no recorded way to do that. What your permissions let you do: {en}.");
		}

		/// <summary>The caveat that travels with every procedure.</summary>
		public static AskText Caveat => AskText.Of(
			"هذه الخطوات مقروءة من الإجراء نفسه — الشاشة والصلاحية ممّا يفحصه النظام فعلًا، لا من دليل مكتوب بجانبه.",
			"These steps are read from the action itself — the screen and the permission are what the system actually checks, not a guide written beside it.");

		/// <summary>The note under an answer that includes a SKILL, whose steps ARE written guidance.</summary>
		/// <remarks>
		/// The ordinary caveat says the steps are not a written guide — true of an act, false of a
		/// skill, and it was shown under one on the first live run. Saying it there would be the
		/// confident wrong sentence this layer keeps having to remove.
		/// </remarks>
		public static AskText SkillCaveat => AskText.Of(
			"خطوات المهارة مكتوبة في ملفها، أمّا الشاشة والصلاحية فيقرؤهما النظام بنفسه. وكل جملة «قل» تمرّ بالخطة والتأكيد قبل أن يُنفَّذ شيء.",
			"A skill's steps are written in its file; the screen and the permission are read by the system itself. Every “say” sentence still goes through the plan and your confirmation before anything is done.");
	}

	/// <summary>HOW A "HOW DO I…" SENTENCE IS MATCHED TO A JOB. Pure, so the rule is tested without a database.</summary>
	/// <remarks>
	/// PageAssistant.HowToAsync scores every act, screen task and skill with this. It was a local function there;
	/// it moved here unchanged except for one rule, ObjectNamed, added after «كيف أحوّل المخطط إلى الترقيم
	/// الأمريكي» on the dental chart was answered with the stock transfer act's steps. That act accounted for
	/// two words of the sentence — «حول» and «تحويل», two forms of ONE verb — and two words is the threshold.
	/// Nothing in the sentence was a warehouse, a stock item or anything the act moves.
	/// </remarks>
	public static class HowToMatch
	{
		/// The sentence in both stemmings — see the comment in HowToAsync on why both are needed.
		public static HashSet<string> Said(string? question)
		{
			var said = ArabicLexicon.SaidOrAsked(question ?? "");
			foreach (var w in ArabicLexicon.NameSafeStems(question ?? "")) said.Add(w);
			return said;
		}

		/// The how-to words themselves, which say nothing about WHICH job is meant.
		public static HashSet<string> HowWords()
		{
			var how = new HashSet<string>(StringComparer.Ordinal);
			foreach (var form in AskVocabulary.Of(AskVocabulary.HowTo))
				foreach (var w in ArabicLexicon.NameSafeStems(form)) how.Add(w);
			return how;
		}

		/// The best single phrase weight, and every word of the job's vocabulary the sentence contains.
		public static (int Best, HashSet<string> Accounted) Measure(HashSet<string> said, HashSet<string> howWords, IEnumerable<string> vocabulary)
		{
			int best = 0;
			var accounted = new HashSet<string>(StringComparer.Ordinal);
			foreach (var k in vocabulary)
			{
				var stems = ArabicLexicon.NameSafeStems(k);
				if (stems.Length == 0) continue;
				if (stems.All(howWords.Contains)) continue;
				best = Math.Max(best, ArabicLexicon.Weigh(said, k));
				foreach (var w in stems)
					if (!howWords.Contains(w) && said.Contains(w)) accounted.Add(w);
			}
			return (best, accounted);
		}

		/// Words in a title that join rather than name: «تحويل بين المخازن» names its object with «المخازن», not «بين».
		private static readonly HashSet<string> Joiners = new(new[]
		{
			"بين", "من", "الى", "إلى", "الي", "في", "على", "علي", "عن", "مع", "او", "أو", "و", "لـ", "ل",
			"between", "from", "to", "into", "in", "on", "of", "for", "with", "the", "a", "an", "and", "or", "by",
		}.SelectMany(w => ArabicLexicon.NameSafeStems(ArabicText.Fold(w))), StringComparer.Ordinal);

		/// <summary>THE JOB'S OBJECT IS IN THE SENTENCE: a word of its title after the first (the verb).</summary>
		/// <remarks>
		/// Asked of a job from ANOTHER module than the page it is asked on. On its own page a verb is enough — on
		/// the stock screen «كيف أحوّل؟» means a transfer. Elsewhere the verb belongs to everybody: a chart is
		/// «converted», a patient «transferred», a call «forwarded». A title with nothing after its verb has no
		/// object to look for, and is held to one more distinct word instead.
		/// </remarks>
		public static bool ObjectNamed(HashSet<string> said, HashSet<string> howWords, AskText title, int accounted)
		{
			var objects = new HashSet<string>(StringComparer.Ordinal);
			foreach (var t in new[] { title.Ar, title.En })
			{
				var words = (t ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
				// Both stemmings: «المخازن» in a title must meet «مخزن» in a sentence, and only Stems maps a
				// broken plural to its singular (NameSafeStems leaves it, because names share that shape).
				foreach (var w in words.Skip(1))
					foreach (var st in ArabicLexicon.NameSafeStems(w).Concat(ArabicLexicon.Stems(w)))
						if (!Joiners.Contains(st) && !howWords.Contains(st)) objects.Add(st);
			}
			if (objects.Count == 0) return accounted > 2;
			return objects.Any(said.Contains);
		}
	}
}
