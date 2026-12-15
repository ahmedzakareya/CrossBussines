using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Platform.Ai.Pages;
using Xunit;

namespace CrossBuy.Tests
{
	// =================================================================================================
	// THE GROUNDING RULE, STATED SO IT CAN FAIL.
	//
	// Layer 4 lets the model read a sentence into the fields an act declared, instead of the act
	// reading it with regular expressions. The engine decodes inside a JSON schema, so the SHAPE of
	// its answer is guaranteed by the decoder and is not interesting to test here — llama.cpp’s
	// grammar is not this build’s code.
	//
	// WHAT IS THIS BUILD’S CODE, AND IS THE ENTIRE SAFETY ARGUMENT:
	//
	//     a value that is not in what the person typed is discarded.
	//
	// A schema cannot say that. {"name":"فاطمة"} is perfectly valid against every schema this
	// file builds, and in a patient file it is a clinical record belonging to somebody who does not
	// exist. So the rule lives in PageReader.Keep, and it is asserted here against the exact thing a
	// model does wrong when it does anything wrong: answering with something plausible.
	//
	// The fake engine below answers whatever a test tells it to, including things no real engine
	// could say, because the point is what THIS code does with an answer — not what the engine is
	// likely to send.
	// =================================================================================================
	public sealed class PageReadingTests
	{
		private static readonly PageField Name =
			new("name", AskText.Of("الاسم", "Name"), AskText.Of("اسم الشخص", "The person\u2019s name"));
		private static readonly PageField Phone =
			new("phone", AskText.Of("الموبايل", "Mobile"), AskText.Of("رقمه", "Their number"), FieldShape.Digits);
		private static readonly PageField Sex =
			new("sex", AskText.Of("النوع", "Sex"), AskText.Of("ذكر أو أنثى", "Male or female"),
				FieldShape.Choice, new[] { "M", "F" });

		private static readonly IReadOnlyList<PageField> Fields = new[] { Name, Phone, Sex };

		// ---- the rule ------------------------------------------------------------------------------

		[Fact]
		public void A_name_nobody_typed_is_thrown_away()
		{
			var read = PageReader.Keep(
				"سجل مريض جديد نورة السالم أنثى", Fields,
				"""{"name":"فاطمة العتيبي","phone":null,"sex":"F"}""");

			Assert.Null(read.Said("name"));
			Assert.Contains(read.Dropped, d => d.StartsWith("name:", StringComparison.Ordinal));

			// AND THE REST OF THE ANSWER SURVIVES. One invented field does not discard a reading
			// that was otherwise correct — the act would then lose a sex it was told.
			Assert.Equal("F", read.Said("sex"));
		}

		[Fact]
		public void The_word_null_written_as_text_is_silence_not_a_dropped_value()
		{
			// MEASURED ON THE AGENT EVALUATION SET (2026-12-11): the 4B model sometimes answers the
			// STRING "null" for a field the sentence does not hold. It is not an invented value to be
			// reported as dropped — it is the model saying nothing, in the wrong type.
			var read = PageReader.Keep(
				"سجل مريض جديد نورة السالم أنثى", Fields,
				"""{"name":"نورة السالم","phone":"null","sex":"F"}""");

			Assert.Null(read.Said("phone"));
			Assert.Empty(read.Dropped);
			Assert.Equal("نورة السالم", read.Said("name"));
		}

		[Fact]
		public void A_name_that_was_typed_is_kept_exactly_as_typed()
		{
			var read = PageReader.Keep(
				"سجل مريض جديد نورة السالم أنثى", Fields,
				"""{"name":"نورة السالم","phone":null,"sex":"F"}""");

			// THE CHARACTERS THE PERSON TYPED, not a folded or normalised version of them. Folding is
			// how the comparison is made; it is not what gets saved, because what gets saved is a
			// person’s name and «نوره» is not how she writes it.
			Assert.Equal("نورة السالم", read.Said("name"));
			Assert.Empty(read.Dropped);
		}

		[Fact]
		public void A_spelling_correction_is_an_invention()
		{
			// THE MOST TEMPTING FAILURE OF ALL, and the reason the rule has no "close enough" in it.
			// The person wrote «محمد العنزي» and the model tidies it to «محمد العنزيّ» — helpful, almost
			// certainly right, and still a name that nobody at that desk typed. It is dropped, and the
			// act falls back to the characters that were actually there.
			var read = PageReader.Keep(
				"سجل محمد الغانم", Fields,
				"""{"name":"محمد القحطاني","phone":null,"sex":null}""");

			Assert.True(read.Silent);
		}

		[Fact]
		public void Tashkeel_and_an_alef_spelled_differently_are_the_same_characters()
		{
			// THE RULE IS NOT A STRING COMPARISON, and it must not be: the product folds Arabic
			// everywhere it matches it (ArabicText.Fold), and a reading held to a stricter standard
			// than the rest of the product would drop correct readings for invisible reasons.
			var read = PageReader.Keep(
				"سجل إبراهيم المطيري", Fields,
				"""{"name":"ابراهيم المطيري","phone":null,"sex":null}""");

			Assert.Equal("ابراهيم المطيري", read.Said("name"));
		}

		[Fact]
		public void A_telephone_keyed_in_arabic_digits_is_the_same_telephone()
		{
			var read = PageReader.Keep(
				"رقمه ٠٥٥٥٧٧١٢٣", Fields,
				"""{"name":null,"phone":"055577123","sex":null}""");

			Assert.Equal("055577123", read.Said("phone"));
		}

		[Fact]
		public void A_number_nobody_typed_is_thrown_away()
		{
			var read = PageReader.Keep(
				"رقمه 55577123", Fields,
				"""{"name":null,"phone":"55577124","sex":null}""");

			Assert.Null(read.Said("phone"));
			Assert.Contains(read.Dropped, d => d.Contains("not in the sentence", StringComparison.Ordinal));
		}

		[Fact]
		public void A_closed_list_is_the_one_thing_the_sentence_need_not_contain()
		{
			// «ست» is a woman, and "F" is what this product stores. Those letters are nowhere in the
			// sentence and the value is kept anyway — because it did not come from the model, it came
			// from a list this build declared. That is the whole exception, and it is why Choice is a
			// separate shape rather than a hint.
			var read = PageReader.Keep(
				"سجل ست اسمها هدى العجمي", Fields,
				"""{"name":"هدى العجمي","phone":null,"sex":"F"}""");

			Assert.Equal("F", read.Said("sex"));
		}

		[Fact]
		public void An_answer_outside_the_declared_list_is_refused()
		{
			// The grammar should make this unreachable. It is checked anyway: the engine is a separate
			// program on the other side of a socket, and "should" is not a guarantee about a value
			// that is about to be written into a clinical record.
			var read = PageReader.Keep(
				"سجل مريض جديد", Fields,
				"""{"name":null,"phone":null,"sex":"U"}""");

			Assert.Null(read.Said("sex"));
		}

		[Fact]
		public void A_field_nobody_declared_is_not_read()
		{
			var read = PageReader.Keep(
				"سجل نورة السالم في العناية", Fields,
				"""{"name":"نورة السالم","ward":"العناية","phone":null,"sex":null}""");

			Assert.Equal("نورة السالم", read.Said("name"));
			Assert.Null(read.Said("ward"));
		}

		// ---- failing closed --------------------------------------------------------------------------

		[Fact]
		public async Task With_no_engine_the_reading_is_silent_and_nothing_waits_for_one()
		{
			var reader = new PageReader(chat: null);
			var read = await reader.ReadAsync("سجل نورة السالم", Fields);
			Assert.True(read.Silent);
			Assert.Same(PageReading.Nothing, read);
		}

		[Fact]
		public async Task An_engine_that_throws_does_not_reach_the_act()
		{
			var reader = new PageReader(new AngryEngine());
			var read = await reader.ReadAsync("سجل نورة السالم", Fields);
			Assert.True(read.Silent);
		}

		[Fact]
		public async Task An_act_that_declares_nothing_is_never_read_at_all()
		{
			var engine = new FakeEngine("""{"name":"نورة"}""");
			var reader = new PageReader(engine);
			var read = await reader.ReadAsync("سجل نورة", Array.Empty<PageField>());
			Assert.True(read.Silent);
			Assert.Equal(0, engine.Calls);   // not a slow answer: NO answer was asked for
		}

		[Fact]
		public void Nonsense_instead_of_an_answer_is_silence_not_a_crash()
		{
			Assert.True(PageReader.Keep("سجل نورة", Fields, "sorry, I cannot do that").Silent);
			Assert.True(PageReader.Keep("سجل نورة", Fields, "[1,2,3]").Silent);
			Assert.True(PageReader.Keep("سجل نورة", Fields, "{\"name\":{\"first\":\"نورة\"}}").Silent);
		}

		// ---- the wall ----------------------------------------------------------------------------------

		[Fact]
		public void The_schema_names_every_declared_field_and_no_other()
		{
			using var doc = JsonDocument.Parse(PageReader.Schema(Fields));
			var root = doc.RootElement;

			Assert.Equal("object", root.GetProperty("type").GetString());
			Assert.False(root.GetProperty("additionalProperties").GetBoolean());

			var required = root.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToList();
			Assert.Equal(new[] { "name", "phone", "sex" }, required);

			var props = root.GetProperty("properties");
			Assert.Equal(3, props.EnumerateObject().Count());

			// EVERY FIELD CAN BE NULL. Without this a grammar forces a value out of a sentence that
			// has none — the model would be made to invent, by us, in the name of strictness.
			foreach (var f in new[] { "name", "phone" })
			{
				var kinds = props.GetProperty(f).GetProperty("anyOf").EnumerateArray()
					.Select(e => e.GetProperty("type").GetString()).ToList();
				Assert.Contains("null", kinds);
				Assert.Contains("string", kinds);
			}

			var choices = props.GetProperty("sex").GetProperty("enum").EnumerateArray().ToList();
			Assert.Equal(3, choices.Count);                                   // M, F, and null
			Assert.Contains(choices, e => e.ValueKind == JsonValueKind.Null);
			Assert.Contains(choices, e => e.ValueKind == JsonValueKind.String && e.GetString() == "M");
		}

		[Fact]
		public void Every_act_in_the_product_declares_its_fields_once_and_properly()
		{
			// A GUARD THAT CANNOT BUILD ITS SUBJECT SKIPS IT — so this names what it could not examine
			// and fails on that, rather than reporting green over a subject it chose for itself.
			Assert.Empty(PageAiInstances.Unbuildable<IPageAction>());

			foreach (var act in PageAiInstances.All<IPageAction>())
			{
				var fields = act.Reads;
				Assert.NotNull(fields);
				if (fields.Count == 0) continue;   // declaring nothing is a legitimate answer

				foreach (var f in fields)
				{
					Assert.False(string.IsNullOrWhiteSpace(f.Key), $"{act.Key}: a field with no key");
					Assert.False(string.IsNullOrWhiteSpace(f.Label.Ar), $"{act.Key}/{f.Key}: no Arabic label");
					Assert.False(string.IsNullOrWhiteSpace(f.Label.En), $"{act.Key}/{f.Key}: no English label");

					// THE DESCRIPTION IS NOT DECORATION: it is the only thing the reader is told about
					// this field, so a blank one is a field read by guesswork.
					Assert.False(string.IsNullOrWhiteSpace(f.Means.En), $"{act.Key}/{f.Key}: nothing says what it means");

					// A CLOSED LIST WITH NOTHING IN IT IS NOT CLOSED — it would fall through to a free
					// string and silently stop being a list.
					if (f.Shape == FieldShape.Choice)
						Assert.True(f.Choices is { Count: > 0 }, $"{act.Key}/{f.Key}: a choice with no choices");
				}

				Assert.Equal(fields.Count, fields.Select(f => f.Key).Distinct(StringComparer.Ordinal).Count());

				// AND THE SCHEMA IT PRODUCES IS A SCHEMA. Built here for every act in the product, so
				// a field declared with something unserialisable fails a test instead of failing a
				// person’s question at a desk.
				using var doc = JsonDocument.Parse(PageReader.Schema(fields));
				Assert.Equal(fields.Count, doc.RootElement.GetProperty("properties").EnumerateObject().Count());
			}
		}

		// ---- the sentence that carries the data is the one most likely to be taken ------------------

		[Fact]
		public void A_sentence_that_names_an_act_is_not_a_question()
		{
			// THE PREMISE OF PageAssistant.NamesAnActAsync, PINNED.
			//
			// Layer 4 lets an act read a RICH sentence — the name, the civil id, the birthday, all in
			// one line. That is also the sentence most likely to be mistaken for a question, and it
			// was: «افتح ملف لست اسمها هدى العجمي Huda Alajmi الرقم المدني 287051200123
			// مواليد 3/5/1990» was classified Ask by the router and answered with the hospital’s
			// outstanding bills. Twice, identically.
			//
			// The fix lets the catalogue overrule that classification, and it is only sound while the
			// catalogue really does say ACT here. That is what this measures — on the declarations,
			// with no engine, no container and no http — so the day somebody edits those keywords
			// this fails instead of the routing quietly going back to billing.
			const string sentence =
				"افتح ملف لست اسمها هدى العجمي Huda Alajmi الرقم المدني 287051200123 مواليد 3/5/1990";

			var said = CrossBuy.BL.ArabicLexicon.Said(sentence);
			var acts = PageAiInstances.All<IPageAction>()
				.Where(a => a.Page == "hospital.frontdesk" || a.AlsoOn.Contains("hospital.frontdesk"))
				.ToList();
			Assert.NotEmpty(acts);

			var best = acts.SelectMany(a => a.Keywords)
				.Select(k => (k, w: CrossBuy.BL.ArabicLexicon.Weigh(said, k)))
				.OrderByDescending(x => x.w).First();

			Assert.True(best.w > 0, "no act on the front desk claims a sentence that opens a patient file");
			Assert.True(CrossBuy.BL.ArabicLexicon.Stems(best.k).Length >= 2,
				$"«{best.k}» is one word, and one word may not overrule the router");
			Assert.True(AskVocabulary.AskWeight(said) <= best.w,
				"the question vocabulary now out-says the act, so the catalogue must NOT overrule the router");
		}

		// ---- the reply follows the person, not the screen --------------------------------------------

		[Fact]
		public void The_language_of_the_answer_is_the_language_of_the_question()
		{
			// THE OWNER TYPED «you wiht me ?» AND WAS TOLD, IN ARABIC, THAT HE WAS NOT UNDERSTOOD.
			// Which half of an AskText got printed was decided by the screen’s language switch and
			// by nothing else, so an English question on an Arabic desk came back Arabic — and being
			// answered in a language you did not write in reads as not having been understood.
			Assert.Equal("en", ReplyLanguage.Of("you wiht me ?")?.TwoLetterISOLanguageName);
			Assert.Equal("en", ReplyLanguage.Of("how many patients are waiting?")?.TwoLetterISOLanguageName);
			Assert.Equal("ar", ReplyLanguage.Of("كام مريض مستني؟")?.TwoLetterISOLanguageName);
		}

		[Fact]
		public void A_name_in_the_other_script_does_not_change_the_language_of_the_answer()
		{
			// THIS PRODUCT’S SENTENCES ARE MIXED BY DESIGN — a patient file carries both spellings of
			// a name — so a rule that flipped on the first foreign letter would answer the same desk
			// in two languages depending on who walked up to it. The instruction is the longer part.
			Assert.Equal("ar", ReplyLanguage.Of(
				"سجل مريض جديد فهد القلاف Fahad Alqallaf ذكر")?.TwoLetterISOLanguageName);
			Assert.Equal("en", ReplyLanguage.Of(
				"Register a new patient نورة السالم Noura Al Salem female")?.TwoLetterISOLanguageName);
		}

		[Fact]
		public void A_sentence_that_says_nothing_about_language_leaves_the_screen_alone()
		{
			// SILENCE, NOT A GUESS. A file number, a telephone, «ok» — none of these say anything
			// about what a person reads, and guessing from one of them would make a desk answer in
			// two languages by accident. Null means "keep what the screen had", which is exactly the
			// behaviour this layer had before the rule existed.
			Assert.Null(ReplyLanguage.Of("55512345"));
			Assert.Null(ReplyLanguage.Of("MRN-100032"));
			Assert.Null(ReplyLanguage.Of("ok"));
			Assert.Null(ReplyLanguage.Of(""));
			Assert.Null(ReplyLanguage.Of(null));
		}

		// ---- one number cannot be two facts ----------------------------------------------------------

		[Fact]
		public void A_number_the_sentence_named_is_not_also_guessed_at()
		{
			// «هويته 1055512», with no telephone in the sentence at all. The length rule had
			// already called that run a telephone — seven digits — before anybody read the word
			// «هويته» in front of it, and the plan card offered the same number as the file’s
			// civil id AND as the patient’s mobile. In a clinical record that is not a cosmetic
			// fault: the reader cannot tell which of the two is the mistake.
			var (id, phone) = PatientRegisterAction.Numbers(
				new[] { "1055512" }, namedId: "1055512", namedPhone: null);
			Assert.Equal("1055512", id);
			Assert.Null(phone);
		}

		[Fact]
		public void A_long_number_the_sentence_called_a_telephone_stays_a_telephone()
		{
			// THE SHAPES ALONE WOULD CALL THIS AN ID — twelve digits — and the sentence says
			// «موبايله». What the words say outranks what the length suggests; that is the whole
			// reason the reading layer exists.
			var (id, phone) = PatientRegisterAction.Numbers(
				new[] { "287051200123" }, namedId: null, namedPhone: "287051200123");
			Assert.Null(id);
			Assert.Equal("287051200123", phone);
		}

		[Fact]
		public void One_run_named_as_both_is_one_unreliable_answer_not_two_facts()
		{
			var (id, phone) = PatientRegisterAction.Numbers(
				new[] { "1055512" }, namedId: "1055512", namedPhone: "1055512");
			Assert.Equal("1055512", id);
			Assert.Null(phone);
		}

		[Fact]
		public void With_nothing_read_the_shapes_decide_exactly_as_they_did_before()
		{
			// THE FLOOR, PINNED. No engine, nothing named: a civil id is 10+ digits here and a local
			// mobile is 8 or 9, and one short number at a desk is a telephone far more often than
			// half an id. If this ever changes, every act that reads a number changes with it.
			Assert.Equal(("287051200123", "99887766"),
				PatientRegisterAction.Numbers(new[] { "287051200123", "99887766" }, null, null));
			Assert.Equal(((string?)null, "1055512"),
				PatientRegisterAction.Numbers(new[] { "1055512" }, null, null));
		}

		// ---- the fakes ---------------------------------------------------------------------------------

		private sealed class FakeEngine : ILocalChat
		{
			private readonly string? _answer;
			public FakeEngine(string? answer) => _answer = answer;
			public int Calls { get; private set; }
			public string? Schema { get; private set; }
			public bool Ready => true;
			public void WarmUp() { }
			public async IAsyncEnumerable<string> StreamAsync(IReadOnlyList<ChatTurn> turns, int maxTokens,
				[System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default,
				bool exact = false)
			{
				await Task.CompletedTask;
				yield break;
			}
			public Task<string?> FillAsync(IReadOnlyList<ChatTurn> turns, string jsonSchema, int maxTokens,
				CancellationToken ct = default)
			{
				Calls++;
				Schema = jsonSchema;
				return Task.FromResult(_answer);
			}
		}

		// =========================================================================================
		// EVERY ACT THE PRODUCT SHIPS DECLARES WHAT IT NEEDS READ — or is named here as not needing it.
		//
		// WHY A LIST OF EXCEPTIONS AND NOT A COUNT. A count passes when a new act is added and
		// declares nothing: the number of acts that DO declare stays where it was, and the guard
		// reports a figure that was true yesterday. Naming the exceptions instead means a new act
		// has to be thought about — it either declares its fields or it is written down here with
		// the reason — and the test fails until somebody does one or the other.
		// =========================================================================================
		private static readonly HashSet<string> DeclareNothingOnPurpose = new(StringComparer.Ordinal)
		{
			// A handover note IS the sentence, taken letter for letter. See WardHandoverAction.
			"ward.handover",
			// A month is twelve words and «الماضي», all read by MonthIn. The only field shape that could add
			// anything is a Choice, and a Choice is the one shape NOT held to the sentence's characters: a
			// model that picked a month the person never said would replace the act's deliberate default —
			// the oldest month still open — on a write that closes a month. See AccountingPeriodCloseAct.
			"acc.period.close",
		};

		[Fact]
		public void Every_act_declares_what_it_needs_read_or_is_named_as_not_needing_it()
		{
			var unbuildable = PageAiInstances.Unbuildable<IPageAction>();
			Assert.True(unbuildable.Count == 0,
				"An act could not be built, so this guard would have measured a smaller subject than "
				+ "it reports: " + string.Join(", ", unbuildable));

			var acts = PageAiInstances.All<IPageAction>();
			Assert.NotEmpty(acts);

			var silent = acts
				.Where(a => a.Reads.Count == 0 && !DeclareNothingOnPurpose.Contains(a.Key))
				.Select(a => a.Key).Distinct(StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToList();

			Assert.True(silent.Count == 0,
				"These acts read a sentence by subtraction alone, with nothing declared for the "
				+ "reading layer to label: " + string.Join(", ", silent));

			var stale = DeclareNothingOnPurpose
				.Where(k => !acts.Any(a => string.Equals(a.Key, k, StringComparison.Ordinal)))
				.ToList();
			Assert.True(stale.Count == 0,
				"This exception names an act that no longer ships: " + string.Join(", ", stale));
		}

		// A FIELD IS A CONTRACT WITH A MODEL, so the things that make it legible are checked.
		[Fact]
		public void Every_declared_field_is_usable_by_the_thing_that_has_to_read_it()
		{
			foreach (var act in PageAiInstances.All<IPageAction>())
			{
				var keys = new HashSet<string>(StringComparer.Ordinal);
				foreach (var f in act.Reads)
				{
					Assert.False(string.IsNullOrWhiteSpace(f.Key), $"{act.Key}: a field with no key");
					Assert.True(keys.Add(f.Key),
						$"{act.Key}: two fields called \"{f.Key}\" — the second can never be asked for");
					Assert.False(string.IsNullOrWhiteSpace(f.Label.Ar), $"{act.Key}.{f.Key}: no Arabic label");
					Assert.False(string.IsNullOrWhiteSpace(f.Label.En), $"{act.Key}.{f.Key}: no English label");
					// The meaning is the ONLY thing the model is told about this field. A blank one
					// asks it to guess what the product wanted, which is the whole defect this layer exists to close.
					Assert.False(string.IsNullOrWhiteSpace(f.Means.Ar), $"{act.Key}.{f.Key}: no Arabic meaning");
					Assert.False(string.IsNullOrWhiteSpace(f.Means.En), $"{act.Key}.{f.Key}: no English meaning");
					if (f.Shape == FieldShape.Choice)
						Assert.True(f.Choices is { Count: > 0 },
							$"{act.Key}.{f.Key}: a closed list with nothing in it accepts no answer at all");
				}
			}
		}

		// THE RULE THE WHOLE ROLLOUT RESTS ON: a reading may add an answer, never replace one.
		[Fact]
		public void A_reading_never_disturbs_an_answer_the_act_already_had()
		{
			var one = new List<string> { "the act's own answer" };
			Assert.Equal(one, PageSubject.Narrow(one, "something else", s => s, _ => new List<string> { "a different row" }));
		}

		[Fact]
		public void A_reading_is_taken_only_when_it_lands_on_exactly_one()
		{
			var many = new List<string> { "a", "b" };
			// lands on two -> the act keeps its own
			Assert.Equal(many, PageSubject.Narrow(many, "سالم", s => s, _ => new List<string> { "x", "y" }));
			// lands on none -> the act keeps its own, rather than inheriting a refusal
			Assert.Equal(many, PageSubject.Narrow(many, "سالم", s => s, _ => new List<string>()));
			// lands on one -> taken
			Assert.Single(PageSubject.Narrow(many, "سالم", s => s, _ => new List<string> { "z" }));
			// silent, which is the usual case
			Assert.Equal(many, PageSubject.Narrow(many, null, s => s, _ => new List<string> { "z" }));
			// a reader that throws is a reader that said nothing
			Assert.Equal(many, PageSubject.Narrow(many, "سالم", s => throw new InvalidOperationException(), _ => new List<string> { "z" }));
		}

		private sealed class AngryEngine : ILocalChat
		{
			public bool Ready => true;
			public void WarmUp() { }
			public async IAsyncEnumerable<string> StreamAsync(IReadOnlyList<ChatTurn> turns, int maxTokens,
				[System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default,
				bool exact = false)
			{
				await Task.CompletedTask;
				yield break;
			}
			public Task<string?> FillAsync(IReadOnlyList<ChatTurn> turns, string jsonSchema, int maxTokens,
				CancellationToken ct = default) => throw new InvalidOperationException("the card fell over");
		}
	}
}
