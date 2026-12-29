using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context;
using CrossBuy.Models.Platform;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// HOW THIS FACILITY NUMBERS TEETH, read aloud (dental phase 1a, the hospital tab's 75c5afea / 14c65f07).
	//
	//   · «ما نظام ترقيم الأسنان عندنا؟»                 → the facility's notation, with a tooth as an example
	//   · «ما رقم السن 16 في الترقيم الأمريكي؟»          → that tooth in all three notations, saying how it was read
	//   · «كيف أحوّل المخطط إلى الترقيم الأمريكي؟»        → the menu path; the setting is a manager's screen
	//   · «لماذا تُظهر المطالبة 16 والمخطط يقول 3؟»        → claims and the payer always get FDI, by design
	//
	// EVERY LABEL IS HospitalToothNotation's: Label for writing a tooth, Parse for reading one, NotationAsync
	// for the facility's choice. Nothing here converts teeth by its own table. Read-only: the setting itself is
	// changed on Billing settings, with its own save and confirmation, and never from the assistant.
	//
	// ANCHORED ON THE DENTAL CHART, not on Billing settings. The people who ask are the chairside staff who
	// read the chart (hospital `read`); Billing settings is `manage`, and a page anchored there would refuse
	// the question to everyone it is for. The setting's own screen is named in the answer instead.
	// =================================================================================================
	public sealed class HospitalToothNotationPage : IPageAi
	{
		public const string PageKey = "hospital.tooth-numbering";
		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public HospitalToothNotationPage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.ToothNumbering, AskVocabulary.PerioStage, AskVocabulary.ToothImages };
		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		/// Hospital `read`, the [HospitalPerm(HospitalActions.Read)] on the dental chart.
		public string Action => HospitalActions.Read;
		public AskText Title => AskText.Of("ترقيم الأسنان", "Tooth numbering");
		private static readonly Screen Me = Screen.At("Hospital", "DentalChart");
		private static readonly Screen Settings = Screen.At("Hospital", "BillingSettings");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		/// SWITCHING THE NOTATION IS DONE BY HAND, on Billing settings, by a manager — so the how-to layer is told
		/// so here. Without it «كيف أحوّل المخطط إلى الترقيم الأمريكي» was taken by the stock transfer act on
		/// the one word «تحويل», and a dentist was walked through moving coffee between warehouses.
		public IReadOnlyList<PageTask> Tasks => new[]
		{
			new PageTask(
				Key: "hospital.tooth-numbering.switch",
				Title: AskText.Of("تغيير ترقيم الأسنان", "Change the tooth numbering"),
				Where: Settings.Where,
				Url: Settings.Url,
				Module: EntityRegistry.ScopeHospital,
				Action: HospitalActions.Manage,
				Keywords: new[]
				{
					"تغيير ترقيم الاسنان", "احول ترقيم الاسنان", "احول المخطط الى الترقيم الامريكي", "تحويل المخطط الى ترقيم بالمر",
					"الترقيم الامريكي للمخطط", "ترقيم بالمر للمخطط", "change tooth numbering", "switch the chart to universal numbering",
					"switch the chart to american numbering", "switch the chart to palmer",
				},
				Steps: new[]
				{
					AskText.Of("افتح " + Settings.Where.Ar + ".", "Open " + Settings.Where.En + "."),
					AskText.Of("في بطاقة «ترقيم الأسنان» اختر: FDI (الدولي، الافتراضي) أو Universal (الأمريكي) أو Palmer.", "On the «Tooth numbering» card choose FDI (international, the default), Universal (American) or Palmer."),
					AskText.Of("احفظ البطاقة وأكّد الحفظ. المطالبات وما يُرسل إلى الدافع تبقى بترقيم FDI.", "Save the card and confirm. Claims and what goes to the payer stay in FDI."),
				}),

			// The two other screens on this chart (the hospital tab's dental p1d 086cb1c2/205472ff and p1 5604a0d3).
			// Done by hand, each save through its own confirmation; the assistant only says where and how.
			new PageTask(
				Key: "hospital.dental.root-canal",
				Title: AskText.Of("تسجيل علاج قناة الجذر لسن", "Record a root canal treatment on a tooth"),
				Where: Me.Where,
				Url: Me.Url,
				Module: EntityRegistry.ScopeHospital,
				Action: HospitalActions.Consult,
				Keywords: new[]
				{
					"علاج قناه الجذر", "علاج العصب", "سجل علاج قناه الجذر", "قناه الجذر", "طول العمل", "حشو القنوات", "حشو العصب",
					"root canal", "root canal record", "endodontic", "working length", "obturation",
				},
				Steps: new[]
				{
					AskText.Of("افتح " + Me.Where.Ar + "، واختر المريض، ثم اضغط السن وفي لوحته اختر «سجلّ علاج قناة الجذر».",
						"Open " + Me.Where.En + ", choose the patient, click the tooth and on its panel choose «Root canal record»."),
					AskText.Of("افتح العلاج بتشخيص اللبّ وتشخيص ما حول الذروة (مصطلحات AAE). للسن علاج مفتوح واحد فقط في كل مرة.",
						"Open the treatment with a pulp diagnosis and a periapical diagnosis (AAE terms). A tooth has one open treatment at a time."),
					AskText.Of("سجّل كل قناة: اسمها (MB وMB2 وDB وP وM وML وD وDL وB وL وC)، وطول العمل من 5 إلى 35 ملم بدقة 0.1، ونقطة المرجع، وكيف عُرف الطول (جهاز تحديد الذروة أو الأشعة أو كلاهما)، والمبرد الرئيسي ISO مع الاستدقاق، مثل 25/.06.",
						"Record each canal: its name (MB, MB2, DB, P, M, ML, D, DL, B, L, C), working length 5-35 mm to 0.1, reference point, how the length was found (apex locator, radiograph or both), and the ISO master file with taper, e.g. 25/.06."),
					AskText.Of("احشُ القنوات بطريقة الحشو والمادة المانعة للتسرّب، ولا يُقبل الحشو حتى تُقاس كل القناة. أو أوقف العلاج مع ذكر السبب. العلاج المُغلق لا يُعدَّل بعدها.",
						"Fill with a method and a sealer; a fill is refused until every canal is measured. Or stop the treatment with a reason. A closed treatment is no longer edited."),
					AskText.Of("الحشو يعلّم السن في المخطط «علاج قناة جذر – مكتمل»، إلا إذا كان في خطة العلاج سطر لهذا السن، فيعلّمه إكمالُ ذلك السطر. كل حفظ يطلب التأكيد، وأي رفض يظهر بالأحمر تحت الحقل.",
						"Filling marks the chart «root canal – completed», unless a treatment plan line carries the tooth; then completing that line marks it. Every save asks for confirmation, and a refusal shows in red under the field."),
				}),
			new PageTask(
				Key: "hospital.dental.perio-compare",
				Title: AskText.Of("مقارنة فحصين للثة", "Compare two periodontal exams"),
				Where: Me.Where,
				Url: Me.Url,
				Module: EntityRegistry.ScopeHospital,
				Action: HospitalActions.Read,
				Keywords: new[]
				{
					"مقارنه فحوص اللثه", "مقارنه فحص اللثه", "قارن فحص اللثه", "تحسن اللثه", "عمق الجيوب", "فقد الارتباط", "نزف اللثه",
					"compare perio exams", "perio compare", "periodontal comparison", "pocket depth", "attachment loss",
				},
				Steps: new[]
				{
					AskText.Of("افتح " + Me.Where.Ar + "، واختر المريض، ثم تبويب «مخطط اللثة» وبطاقة «مقارنة فحوص اللثة». تظهر للموظفين فقط، لا في بوابة المريض.",
						"Open " + Me.Where.En + ", choose the patient, then the «Periodontal chart» tab and the «Compare perio exams» card. Staff only; the patient portal does not show it."),
					AskText.Of("دون اختيار تُقارن آخر فحص بالذي قبله. لاختيار غيرهما اختر فحصين مختلفين لهذا المريض، الأقدم أولًا.",
						"With no choice it compares the latest exam with the one before. To choose, pick two different exams of this patient, the earlier one first."),
					AskText.Of("لكل فحص: متوسط عمق الجيب، ومتوسط فقد الارتباط (العمق مع انحسار اللثة)، ونسبة النزف، والجيوب 5 ملم فأكثر، والأسنان المتحركة.",
						"For each exam: mean pocket depth, mean attachment loss (depth plus recession), bleeding %, pockets of 5 mm or more, and mobile teeth."),
					AskText.Of("ثم المواضع التي تغيّر عمقها أو فقد ارتباطها 2 ملم أو أكثر (إذا ارتفع مقياس وانخفض الآخر يُحسب الأسوأ)، والأسنان التي فُحصت في أحد الفحصين فقط. الشاشة للقراءة فقط.",
						"Then the sites whose depth or attachment loss moved 2 mm or more (when one rose and the other fell, the worse counts), and teeth probed in only one exam. The screen is read-only."),
				}),
			// The hospital tab's chart compare (e8d626be): the chart as of a past day and what changed since. Read-only.
			new PageTask(
				Key: "hospital.dental.chart-compare",
				// No «منذ» / "since" here: with «تغيّر» they made two words, and «كيف تغيرت ANB منذ البداية؟» on the ceph screen came here.
				Title: AskText.Of("مخطط الأسنان في تاريخ سابق وما تغيّر فيه", "The dental chart on a past day, and what changed on it"),
				Where: Me.Where,
				Url: Me.Url,
				Module: EntityRegistry.ScopeHospital,
				Action: HospitalActions.Read,
				Keywords: new[]
				{
					"ما تغير في المخطط", "المخطط في تاريخ", "المخطط كما كان", "مخطط الاسنان في تاريخ سابق", "تغييرات المخطط", "تاريخ المخطط",
					"what changed on the chart", "chart as of", "chart history", "chart on a past day",
				},
				Steps: new[]
				{
					AskText.Of("افتح " + Me.Where.Ar + "، واختر المريض، ثم في حقل «المخطط في تاريخ» أعلى الشاشة اختر يومًا سابقًا. يُرسم المخطط كما كان في نهاية ذلك اليوم، للقراءة فقط.",
						"Open " + Me.Where.En + ", choose the patient, and in the «Chart as of…» field at the top pick a past day. The chart draws as it stood at the end of that day, read-only."),
					AskText.Of("تحت الشريط بطاقة «ما تغيّر في المخطط من ذلك اليوم إلى اليوم»: لكل سن العلامة (العمل مثل علاج العصب أو التاج، أو الأسطح)، وحالها في ذلك اليوم، وحالها اليوم، والتغيير، وتاريخه.",
						"Under the banner the card «What changed on the chart from that day to today» lists, tooth by tooth, the mark (the work such as a root canal or crown, or the surfaces), its state then, its state today, the change and its date."),
					AskText.Of("التغيير واحد من ثلاثة: «أُضيفت» (سُجّلت بعد ذلك اليوم)، أو «تغيّرت حالها» (مثل مخطّطة أو مكتشفة ثم مكتملة)، أو «أُزيلت من المخطط» (أُلغيت لأنها سُجّلت خطأً).",
						"The change is one of three: «Added» (recorded after that day), «State changed» (e.g. planned or found → completed), or «Taken off the chart» (voided as recorded in error)."),
					AskText.Of("الطرفان يُبنيان بالطريقة نفسها التي يُرسم بها المخطط، فلا يختلفان. العلامة التي سُجّلت ثم أُزيلت بين اليومين لا تظهر. لا يُحفظ شيء في هذه الشاشة.",
						"Both sides are rebuilt the same way the chart is drawn, so they cannot disagree. A mark recorded and taken off between the two days is not listed. Nothing is saved on this screen."),
				}),
		};

		/// The notation's name as staff say it.
		public static AskText NameOf(string notation) => HospitalToothNotation.Of(notation) switch
		{
			HospitalToothNotation.Universal => AskText.Of("الترقيم الأمريكي (Universal)", "Universal (American)"),
			HospitalToothNotation.Palmer => AskText.Of("ترقيم بالمر (Palmer)", "Palmer"),
			_ => AskText.Of("الترقيم الدولي (FDI)", "FDI (international)"),
		};

		/// The notations a sentence names, in the order it names them. Exposed for the tests.
		public static List<string> NotationsSaid(string? question)
		{
			var folded = ArabicText.Fold(question ?? "").ToLowerInvariant();
			var at = new List<(int Pos, string Notation)>();
			void Find(string notation, params string[] words)
			{
				foreach (var w in words)
				{
					var m = Regex.Match(folded, @"(?<![\p{L}])" + Regex.Escape(ArabicText.Fold(w).ToLowerInvariant()));
					if (m.Success) { at.Add((m.Index, notation)); return; }
				}
			}
			Find(HospitalToothNotation.Fdi, "fdi", "الدولي", "دولي", "international", "iso");
			Find(HospitalToothNotation.Universal, "universal", "الامريكي", "امريكي", "الأمريكي", "american", "يونيفرسال");
			Find(HospitalToothNotation.Palmer, "palmer", "بالمر");
			return at.OrderBy(x => x.Pos).Select(x => x.Notation).ToList();
		}

		/// The tooth a sentence writes: a Palmer mark with its place («6┘»), else a one- or two-digit number, else a
		/// lone letter A–T after «سن» / "tooth" (a Universal primary tooth). Exposed for the tests.
		public static string? ToothSaid(string? question)
		{
			var q = HospitalDrugSafetyRules.NormalizeDigits(question ?? "");
			var palmer = Regex.Match(q, @"[┘└┐┌]\s*[1-8A-Ea-e]|[1-8A-Ea-e]\s*[┘└┐┌]");
			if (palmer.Success) return palmer.Value.Replace(" ", "");
			var num = Regex.Match(q, @"(?<!\d)\d{1,2}(?!\d)");
			if (num.Success) return num.Value;
			var letter = Regex.Match(q, @"(?:سن|السن|ضرس|tooth)\s+([A-Ta-t])\b");
			return letter.Success ? letter.Groups[1].Value.ToUpperInvariant() : null;
		}

		/// Which notation a typed tooth is read in, and which one is asked for.
		/// Two notations named: the first is what was typed, the second what is wanted («FDI 16 in Universal»).
		/// One named: that is what is wanted, and the typed number is the facility's own — unless the facility
		/// already uses it, when the number is read as FDI (or as Universal, when FDI is both). Exposed for the tests.
		public static (string From, string? To) Reading(IReadOnlyList<string> said, string facility)
		{
			facility = HospitalToothNotation.Of(facility);
			if (said.Count >= 2) return (said[0], said[1]);
			if (said.Count == 1)
			{
				var to = said[0];
				if (to != facility) return (facility, to);
				return (to == HospitalToothNotation.Fdi ? HospitalToothNotation.Universal : HospitalToothNotation.Fdi, to);
			}
			return (facility, null);
		}

		private static bool Has(IReadOnlyList<string> words, params string[] stems)
			=> words.Any(w => stems.Any(s => w.Contains(s, StringComparison.Ordinal)));
		public static bool AsksToSwitch(string? q)
		{
			var w = ArabicText.Words(q);
			return Has(w, "احول", "تحويل", "اغير", "تغيير", "اغيير", "اخلي", "اجعل", "اضبط", "switch", "change");
		}
		/// <summary>The sentence is about teeth: a notation, a tooth word, or one of this page's own phrases.</summary>
		public static bool AboutTeeth(string? q)
		{
			if (string.IsNullOrWhiteSpace(q)) return false;
			if (NotationsSaid(q).Count > 0) return true;
			var w = ArabicText.Words(q);
			if (w.Any(x => x is "سن" or "السن" or "لسن" or "بالسن")
				|| Has(w, "اسنان", "الاسنان", "ضرس", "ضروس", "الضرس", "tooth", "teeth", "molar", "dental", "fdi", "palmer"))
				return true;
			var said = ArabicLexicon.Said(q);
			return new[] { AskVocabulary.ToothNumbering, AskVocabulary.PerioStage, AskVocabulary.ToothImages }
				.SelectMany(AskVocabulary.Of).Any(p => ArabicLexicon.Weigh(said, p) > 0);
		}

		public static bool AsksAboutClaims(string? q)
		{
			var w = ArabicText.Words(q);
			return Has(w, "مطالب", "التامين", "تامين", "الدافع", "claim", "payer", "insurer", "insurance");
		}

		private async Task<string?> FacilityAsync(CancellationToken ct)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return null;
			return await HospitalToothNotation.NotationAsync(_sp.GetRequiredService<CrossDbContext>(), ctx.CompanyId, ct);
		}

		/// One tooth in all three notations: «FDI 16 = 3 Universal = 6┘ Palmer».
		private static AskText AllThree(int fdi)
		{
			string L(string n) => HospitalToothNotation.Shown(fdi, n);
			return AskText.Of($"FDI {L(HospitalToothNotation.Fdi)} = الأمريكي {L(HospitalToothNotation.Universal)} = بالمر {L(HospitalToothNotation.Palmer)}",
				$"FDI {L(HospitalToothNotation.Fdi)} = Universal {L(HospitalToothNotation.Universal)} = Palmer {L(HospitalToothNotation.Palmer)}");
		}

		private static readonly AskText ClaimsStayFdi = AskText.Of(
			"المطالبات وما يُرسل إلى الدافع تبقى بترقيم FDI دائمًا، وكل سن يُحفظ برقمه في FDI؛ الإعداد يغيّر طريقة العرض والكتابة فقط (المخطط، الخطة، كرسي العلاج، الزراعة، المعمل، صور الأسنان، وقوائم اختيار السن).",
			"Claims and everything sent to the payer always use FDI, and every tooth is stored by its FDI number; the setting only changes how teeth are shown and typed (the chart, the plan, chairside, implants, the lab, image teeth and the tooth pickers).");

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var facility = await FacilityAsync(ct);
			if (facility == null) return new PageReport { Answered = false };
			var name = NameOf(facility);
			return new PageReport
			{
				Answered = true,
				Spoken = AskText.Of($"ترقيم الأسنان في المنشأة: {name.Ar}. مثال: {AllThree(16).Ar}.", $"This facility numbers teeth in {name.En}. Example: {AllThree(16).En}."),
				Figures = new List<PageFigure> { new("notation", AskText.Of("الترقيم", "Notation"), AskSay(name)) },
				Findings = new List<PageFinding> { new(ClaimsStayFdi) },
			};
		}

		private static string AskSay(AskText t) => System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar" ? t.Ar : t.En;

		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			// The suggested periodontitis stage (the hospital tab's e2a3a379), from the patient's latest perio exam.
			if (await _context.TryGetCurrentAsync(ct) is CrossBuy.Models.Platform.BusinessContext ctx0
				&& await DentalPerioStage.AnswerAsync(_sp, ctx0, question, ct) is PageAnswer stage) return stage;
			// A tooth's images (the hospital tab's b73d5cbf): every imaging order of the patient tagged with that tooth.
			if (await _context.TryGetCurrentAsync(ct) is CrossBuy.Models.Platform.BusinessContext ctx1
				&& await DentalToothImages.AnswerAsync(_sp, ctx1, question, ct) is PageAnswer images) return images;
			// ONLY A SENTENCE ABOUT TEETH (owner 2026-12-29). Every branch below ended in an answer, the last
			// one unconditionally, so this page answered «ما رصيد الصندوق؟» and «كم موظف عندنا؟» with how the
			// facility numbers teeth. A sentence that names no notation, no tooth word and none of this page's
			// phrases is not this page's to answer.
			if (!AboutTeeth(question)) return null;
			var facility = await FacilityAsync(ct);
			if (facility == null) return null;
			var mine = NameOf(facility);
			var said = NotationsSaid(question);
			var tooth = ToothSaid(question);

			// HOW TO SWITCH: the path, and who may. Never changed from here.
			if (AsksToSwitch(question))
			{
				var target = said.Count > 0 ? NameOf(said[^1]) : null;
				return AccSay.Say(AskText.Of(
					$"يُغيَّر الترقيم من {Settings.Where.Ar}، بطاقة «ترقيم الأسنان»{(target != null ? $"، باختيار {target.Ar}" : "")}، ثم حفظ البطاقة وتأكيده. يحتاج صلاحية الإدارة في المستشفى، ولا يُغيَّر من المساعد. الترقيم الحالي: {mine.Ar}. {ClaimsStayFdi.Ar}",
					$"The notation is changed on {Settings.Where.En}, the «Tooth numbering» card{(target != null ? $", choosing {target.En}" : "")}, then saving that card and confirming. It needs hospital manage permission, and it is not changed from the assistant. Current notation: {mine.En}. {ClaimsStayFdi.En}"));
			}

			int? fdi = null;
			(string From, string? To) reading = (facility, null);
			if (tooth != null)
			{
				reading = Reading(said, facility);
				fdi = HospitalToothNotation.Parse(tooth, reading.From);
			}

			// WHY THE CLAIM DIFFERS FROM THE CHART.
			if (AsksAboutClaims(question))
			{
				// The number a claim shows is FDI by definition, whatever the facility uses.
				int? onClaim = tooth != null ? HospitalToothNotation.Parse(tooth, HospitalToothNotation.Fdi) : null;
				var tail = onClaim is int f ? AskText.Of($" السن المذكور: {AllThree(f).Ar}.", $" The tooth named: {AllThree(f).En}.") : AskText.Of("", "");
				if (HospitalToothNotation.Of(facility) == HospitalToothNotation.Fdi)
					return AccSay.Say(AskText.Of($"المنشأة تعرض الأسنان الآن بترقيم FDI نفسه الذي تستعمله المطالبات، فالرقمان يتطابقان. يختلفان فقط حين يُضبط العرض على الأمريكي أو بالمر: عندها يظهر في المخطط رقم آخر للسن نفسه، وتبقى المطالبة بـFDI. {ClaimsStayFdi.Ar}{tail.Ar}",
						$"This facility shows teeth in FDI, the same notation claims use, so the numbers match. They differ only when the display is set to Universal or Palmer: the chart then shows another label for the same tooth, while the claim stays in FDI. {ClaimsStayFdi.En}{tail.En}"));
				return AccSay.Say(AskText.Of($"هذا مقصود: المنشأة تعرض الأسنان بـ{mine.Ar}، أما المطالبات فبترقيم FDI. {ClaimsStayFdi.Ar}{tail.Ar}",
					$"That is by design: this facility shows teeth in {mine.En}, while claims use FDI. {ClaimsStayFdi.En}{tail.En}"));
			}

			// ONE TOOTH, IN ALL THREE NOTATIONS, saying how the typed number was read.
			if (tooth != null)
			{
				var from = NameOf(reading.From);
				if (fdi is not int t)
					return AccSay.Say(AskText.Of($"«{tooth}» ليس سنًّا في {from.Ar}. اكتب الرقم كما في المخطط، أو سمِّ الترقيم الذي كتبته به (مثل «FDI 16»).",
						$"«{tooth}» is not a tooth in {from.En}. Write it as the chart does, or name the notation you wrote it in (e.g. “FDI 16”)."));
				var asked = reading.To is string to ? NameOf(to) : null;
				return AccSay.Say(AskText.Of(
					$"{(asked != null ? $"السن {HospitalToothNotation.Shown(t, reading.From)} في {asked.Ar} هو {HospitalToothNotation.Shown(t, reading.To!)}. " : "")}{AllThree(t).Ar}. قرأتُ «{tooth}» بـ{from.Ar}{(reading.From == HospitalToothNotation.Of(facility) ? "، ترقيم المنشأة" : "")}.",
					$"{(asked != null ? $"Tooth {HospitalToothNotation.Label(t, reading.From)} in {asked.En} is {HospitalToothNotation.Label(t, reading.To!)}. " : "")}{AllThree(t).En}. I read «{tooth}» in {from.En}{(reading.From == HospitalToothNotation.Of(facility) ? ", the facility's notation" : "")}."));
			}

			// WHAT WE USE.
			return AccSay.Say(AskText.Of($"المنشأة ترقّم الأسنان بـ{mine.Ar}. مثال: {AllThree(16).Ar}. {ClaimsStayFdi.Ar}",
				$"This facility numbers teeth in {mine.En}. Example: {AllThree(16).En}. {ClaimsStayFdi.En}"));
		}
	}
}
