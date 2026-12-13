using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL;
using Microsoft.Extensions.Logging;

namespace CrossBuy.BL.Platform.Ai
{
	// =================================================================================================
	// READING A SENTENCE INTO THE FIELDS AN ACT DECLARED.
	//
	// Owner, when he asked for this: «انا محتاج ai قوي هو ال يشتغل ويتعلم مش انا ال اقوله لان وارد في
	// المستقبل نغير طرق التسجيل او الاجراء نفسه يتغير» — the way a thing is registered will change,
	// and the assistant must not be a transcript of how it was registered on the day I wrote it.
	//
	// WHAT WAS ACTUALLY WRONG WITH THE OLD WAY. Every act read its own sentence with its own regular
	// expressions: a run of Arabic letters is the Arabic name, a run of five-to-twenty digits is a
	// civil id, eight or nine digits is a telephone. Each of those is a guess about SHAPE standing in
	// for a fact about MEANING, and the shapes collide: an id and a phone are both digits, a name and
	// a ward are both Arabic words. They were told apart by length and by position, which is why
	// «رقمه 1055512» went in as a civil id. Worse, the rules lived next to the act, so a new field on
	// the screen meant a new regular expression, and a sentence phrased unusually meant a refusal
	// that no amount of rephrasing by the person could get past.
	//
	// SO THE ACT NOW DECLARES WHAT IT NEEDS, AND SOMETHING ELSE READS IT. An act says "I need the
	// Arabic name, the English name, the sex out of this closed pair, a civil id, a telephone" in
	// words, once. The model is handed that list and the one sentence, and labels the parts.
	//
	// THE WALL: the engine is given a JSON SCHEMA, which llama.cpp turns into a grammar and applies
	// while it decodes — a token that could not continue a valid answer is removed before anything is
	// sampled. It cannot name a field nobody declared, and it cannot answer a closed list off-list.
	// That is a property of the decoder, not an instruction a model may decide to ignore.
	//
	// ---------------------------------------------------------------------------------------------
	// THE GROUNDING RULE, WHICH IS THE WHOLE SAFETY ARGUMENT OF THIS FILE.
	//
	// A grammar constrains the SHAPE of an answer and knows nothing about its TRUTH. {"name":
	// "فاطمة"} satisfies every schema here perfectly when nobody said فاطمة. In a patient file that
	// is not a bad guess, it is a clinical record belonging to a person who does not exist.
	//
	// So: A VALUE THAT IS NOT IN WHAT THE PERSON TYPED IS DISCARDED. Not corrected, not queried —
	// dropped, as though the model had said nothing, and the act falls back to what it could work
	// out for itself. The model is therefore allowed to LABEL the sentence and never to ADD to it.
	// A closed list is the one exception and it is an exception by construction: its answers are
	// declared in this build, so «ست» may be labelled Female without those letters appearing.
	//
	// WHAT THIS DOES NOT CHANGE. The model still never queries the database and never writes. It
	// sees one sentence — the person’s own words, and nothing of anybody else’s — and the plan it
	// contributes to is still shown and confirmed before a row moves. It is, exactly, a better
	// reader of one sentence than a regular expression was.
	// =================================================================================================

	/// <summary>What kind of thing a field is, which decides how its value is checked.</summary>
	public enum FieldShape
	{
		/// Words from the sentence — a name, a reason, a note. Must appear in it.
		Text,
		/// Digits from the sentence — an id, a telephone, a quantity. Must appear in it.
		Digits,
		/// ONE OF A LIST THIS BUILD DECLARED. The only shape not held to the sentence’s characters,
		/// because its whole purpose is to map what a person said onto a value the product stores.
		Choice,
	}

	/// <summary>One thing an act needs read out of a sentence.</summary>
	/// <param name="Key">How the act asks for it afterwards. Unique within the act.</param>
	/// <param name="Label">Shown to the person; also what the model is told the field is called.</param>
	/// <param name="Means">
	/// PLAIN WORDS, AND THE PLACE TO PUT A CAUTION. This is the only description the model gets, so
	/// a field with a rule — "never taken from the name", "the number printed on the card" — says so
	/// here. A rule written in a code comment is a rule the reader never sees.
	/// </param>
	/// <param name="Choices">For <see cref="FieldShape.Choice"/>: every value this build accepts.</param>
	public sealed record PageField(
		string Key,
		AskText Label,
		AskText Means,
		FieldShape Shape = FieldShape.Text,
		IReadOnlyList<string>? Choices = null);

	/// <summary>What was read out of one sentence — and nothing else.</summary>
	/// <remarks>
	/// SILENT IS A FIRST-CLASS ANSWER. No engine, a cold engine, a slow engine, an answer that failed
	/// the grounding rule: all of them arrive here as "nothing was read", and every act is written to
	/// work from nothing. There is no state in which this layer being unavailable makes an act refuse
	/// something it would otherwise have done.
	/// </remarks>
	public sealed class PageReading
	{
		public static readonly PageReading Nothing = new(new Dictionary<string, string>(), Array.Empty<string>());

		private readonly IReadOnlyDictionary<string, string> _said;

		public PageReading(IReadOnlyDictionary<string, string> said, IReadOnlyList<string> dropped)
		{
			_said = said ?? new Dictionary<string, string>();
			Dropped = dropped ?? Array.Empty<string>();
		}

		/// <summary>Fields the model answered that were thrown away, and why. For the log, and tests.</summary>
		public IReadOnlyList<string> Dropped { get; }

		public bool Silent => _said.Count == 0;

		/// <summary>What the sentence said for this field, or null — never a guess, never an empty string.</summary>
		public string? Said(string key) =>
			key != null && _said.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;
	}

	public interface IPageReader
	{
		/// <summary>Labels the parts of one sentence. Never throws; answers <see cref="PageReading.Nothing"/> instead.</summary>
		Task<PageReading> ReadAsync(string question, IReadOnlyList<PageField> fields, CancellationToken ct = default);
	}

	public sealed class PageReader : IPageReader
	{
		/// A sentence has a handful of fields in it; this is room for all of them and not for an essay.
		private const int Budget = 400;

		private readonly ILocalChat? _chat;
		private readonly ILogger<PageReader>? _log;

		public PageReader(ILocalChat? chat = null, ILogger<PageReader>? log = null)
		{
			_chat = chat;
			_log = log;
		}

		public async Task<PageReading> ReadAsync(string question, IReadOnlyList<PageField> fields,
			CancellationToken ct = default)
		{
			if (_chat == null || fields == null || fields.Count == 0 || string.IsNullOrWhiteSpace(question))
				return PageReading.Nothing;

			string? filled;
			try
			{
				filled = await _chat.FillAsync(Turns(question, fields), Schema(fields), Budget, ct);
			}
			catch (Exception e)
			{
				// THE FLOOR NEVER MOVES. Whatever went wrong in there, the act below still has its own
				// reading of the sentence and the person still gets an answer.
				_log?.LogInformation("The sentence was not read by the model ({Why}); the act reads it itself.",
					e.GetType().Name);
				return PageReading.Nothing;
			}

			if (string.IsNullOrWhiteSpace(filled)) return PageReading.Nothing;
			return Keep(question, fields, filled!);
		}

		// ---- the schema, which is the wall ---------------------------------------------------------
		//
		// THE THREE METHODS BELOW ARE PUBLIC AND PURE ON PURPOSE. Schema, Turns' output, Ground and
		// Keep take their inputs and return their answer, touching nothing — so the rules in them can
		// be asserted directly, with no engine, no container and no http. The grounding rule is the
		// whole safety argument of this layer; a rule that can only be exercised through a socket is
		// a rule that gets tested on the day it breaks.

		/// <summary>The declared fields as a JSON schema the engine decodes inside.</summary>
		/// <remarks>
		/// EVERY FIELD IS REQUIRED AND EVERY FIELD MAY BE NULL, which sounds contradictory and is the
		/// point: required means the answer has a slot for each one, so a field is never missing by
		/// accident; nullable means the honest answer "the sentence does not say" is always available.
		/// Without the null a grammar would force a value out of a sentence that has none — the model
		/// would be MADE to invent, by us, in the name of strictness.
		///
		/// `pattern` is deliberately not used for digits. A regular expression this engine build cannot
		/// compile fails the whole call, and the same check costs nothing here, where a failure drops
		/// one field instead of the sentence.
		/// </remarks>
		public static string Schema(IReadOnlyList<PageField> fields)
		{
			var sb = new StringBuilder();
			sb.Append("{\"type\":\"object\",\"additionalProperties\":false,\"required\":[");
			sb.Append(string.Join(",", fields.Select(f => JsonSerializer.Serialize(f.Key))));
			sb.Append("],\"properties\":{");
			for (var i = 0; i < fields.Count; i++)
			{
				var f = fields[i];
				if (i > 0) sb.Append(',');
				sb.Append(JsonSerializer.Serialize(f.Key)).Append(":{");
				if (f.Shape == FieldShape.Choice && f.Choices is { Count: > 0 })
				{
					sb.Append("\"enum\":[")
						.Append(string.Join(",", f.Choices.Select(c => JsonSerializer.Serialize(c))))
						.Append(",null]");
				}
				else
				{
					sb.Append("\"anyOf\":[{\"type\":\"string\"},{\"type\":\"null\"}]");
				}
				sb.Append('}');
			}
			sb.Append("}}");
			return sb.ToString();
		}

		// ---- what the model is told -----------------------------------------------------------------

		private static IReadOnlyList<ChatTurn> Turns(string question, IReadOnlyList<PageField> fields)
		{
			// IN BOTH LANGUAGES, BECAUSE THE SENTENCE WILL BE IN EITHER. The instruction is English —
			// it is addressed to the model, not to a person, and it is never shown on a screen.
			const string Rules =
				"You are labelling the parts of ONE sentence that a person typed. You are not answering it.\n" +
				"The sentence may be Arabic, English, or both.\n" +
				"RULES:\n" +
				"1. Copy the characters EXACTLY as they appear in the sentence. Never translate, never " +
				"transliterate, never correct a spelling, never reorder words.\n" +
				"2. If the sentence does not say a field, answer null for it. A guess is worse than null, " +
				"and a value you were not given will be thrown away. But when the sentence DOES say it, copy " +
				"it: null is only for a field the sentence truly does not contain.\n" +
				"3. Never work one field out from another. What a person is called does not tell you " +
				"anything else about them.\n" +
				"4. Words that are the instruction are not a value: in \u00abregister a new patient Noura\u00bb, " +
				"the name is \u00abNoura\u00bb.\n" +
				"5. For a field with a list of allowed answers, answer with one of those exact words, or null.";

			var said = new StringBuilder();
			said.Append("THE SENTENCE:\n\u00ab").Append(question.Trim()).Append("\u00bb\n\nTHE FIELDS:\n");
			foreach (var f in fields)
			{
				said.Append("- ").Append(f.Key).Append(" (").Append(f.Label.En).Append(" / ")
					.Append(f.Label.Ar).Append("): ").Append(f.Means.En);
				if (f.Shape == FieldShape.Digits) said.Append(" Digits only.");
				if (f.Shape == FieldShape.Choice && f.Choices is { Count: > 0 })
					said.Append(" One of: ").Append(string.Join(", ", f.Choices)).Append('.');
				said.Append('\n');
			}

			return new[] { new ChatTurn(ChatTurn.System, Rules), new ChatTurn(ChatTurn.User, said.ToString()) };
		}

		// ---- the grounding rule ----------------------------------------------------------------------

		/// <summary>Arabic-Indic digits are the same digits. Folded so «٥٥٥٧٧١٢٣» finds «55577123».</summary>
		/// <remarks>
		/// ArabicText.Fold is the product’s one folding for matching and this does NOT replace it — it
		/// runs after it. Fold answers "is this the same word"; a telephone keyed on an Arabic keyboard
		/// and the same telephone in ASCII are the same NUMBER and not the same word, so the digits are
		/// mapped here, where the question being asked is "did the person type this value".
		/// </remarks>
		public static string Ground(string? s)
		{
			var folded = ArabicText.Fold(s);
			if (folded.Length == 0) return folded;
			var sb = new StringBuilder(folded.Length);
			foreach (var ch in folded)
				sb.Append(ch switch
				{
					>= '\u0660' and <= '\u0669' => (char)('0' + (ch - '\u0660')),   // Arabic-Indic
					>= '\u06F0' and <= '\u06F9' => (char)('0' + (ch - '\u06F0')),   // Extended Arabic-Indic
					_ => ch,
				});
			return sb.ToString();
		}

		private static readonly char[] Digit = "0123456789".ToCharArray();

		/// <summary>Takes what survives the rules, drops the rest, and says which was which.</summary>
		public static PageReading Keep(string question, IReadOnlyList<PageField> fields, string filled)
		{
			JsonElement root;
			try
			{
				using var doc = JsonDocument.Parse(filled);
				root = doc.RootElement.Clone();
			}
			catch { return PageReading.Nothing; }
			if (root.ValueKind != JsonValueKind.Object) return PageReading.Nothing;

			var sentence = Ground(question);
			var kept = new Dictionary<string, string>(StringComparer.Ordinal);
			var dropped = new List<string>();

			foreach (var f in fields)
			{
				if (!root.TryGetProperty(f.Key, out var v)) continue;
				if (v.ValueKind != JsonValueKind.String) continue;        // null, and anything else, is silence
				var value = (v.GetString() ?? "").Trim();
				if (value.Length == 0) continue;
				// THE WORD «null» IS SILENCE, NOT A VALUE. A small model sometimes answers the string
				// "null" instead of the JSON null; measured on the evaluation set, 2026-12-11.
				if (value.Equals("null", StringComparison.OrdinalIgnoreCase) || value.Equals("none", StringComparison.OrdinalIgnoreCase)) continue;

				if (f.Shape == FieldShape.Choice)
				{
					// A CLOSED LIST IS CHECKED AGAINST THE LIST, NOT THE SENTENCE. The grammar should
					// already make this impossible; it is checked anyway, because "should" is doing the
					// work of a guarantee there and the engine is a separate program.
					var match = f.Choices?.FirstOrDefault(c => string.Equals(c, value, StringComparison.OrdinalIgnoreCase));
					if (match == null) { dropped.Add($"{f.Key}: not one of the declared answers"); continue; }
					kept[f.Key] = match;
					continue;
				}

				if (f.Shape == FieldShape.Digits)
				{
					var digits = new string(Ground(value).Where(char.IsDigit).ToArray());
					if (digits.Length == 0) { dropped.Add($"{f.Key}: no digits in it"); continue; }
					if (!sentence.Contains(digits, StringComparison.Ordinal))
					{ dropped.Add($"{f.Key}: those digits are not in the sentence"); continue; }
					kept[f.Key] = digits;
					continue;
				}

				// TEXT: the characters must be the person’s own. See the grounding rule at the top.
				var grounded = Ground(value);
				if (grounded.Length == 0) { dropped.Add($"{f.Key}: nothing left after folding"); continue; }
				if (!sentence.Contains(grounded, StringComparison.Ordinal))
				{ dropped.Add($"{f.Key}: not said in the sentence"); continue; }
				kept[f.Key] = value;
			}

			return kept.Count == 0 && dropped.Count == 0
				? PageReading.Nothing
				: new PageReading(kept, dropped);
		}
	}
}
