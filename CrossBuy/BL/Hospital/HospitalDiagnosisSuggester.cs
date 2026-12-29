using System.Text;
using System.Text.Json;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.Models.Context.Hospital;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL - local-AI plan, phase 2: the model on this machine reads the doctor's note and picks diagnosis codes.
	//   1. A short list (at most 20) of the hospital's own catalogue: the codes whose words the note shares.
	//   2. The model picks at most three codes FROM THAT LIST ONLY - the JSON schema's enum is a wall applied while it
	//      decodes - each with the words of the note it rests on.
	//   3. A pick is dropped when its code is not on the list or its words are not in the note (PageReader.Ground, the
	//      assistant's grounding rule: Arabic folded, Arabic-Indic digits mapped). No drug and no dose, ever.
	// Nothing reaches the visit without the doctor's click (HospitalSuggestionService).
	// ==========================================================================================

	/// One code the model picked and the note's words it rests on.
	public sealed record HospitalDiagnosisPick(HospitalDiagnosisCode Code, string Evidence);

	/// What the model's source can say: Off (the setting), Starting (the engine is loading; ask again shortly),
	/// NoNote / NoMatch (nothing to read, nothing on the list), NoAnswer (the engine failed or was slow), Ok, and
	/// AllSettled (every code it read in the note is already on the visit or decided in it).
	public enum HospitalModelState { Off, Starting, NoNote, NoMatch, NoAnswer, Ok, AllSettled, Full }

	public static class HospitalDiagnosisModelRules
	{
		public const int ShortList = 20, MaxPicks = 3, MinEvidence = 3, MaxEvidence = 200;

		/// The words the doctor wrote that a code may rest on: the complaint, the history and the examination. Not the
		/// plan, and never the diagnoses - the measuring run hides those, and the panel must read what the run read.
		public static string NoteOf(HospitalEncounter e) =>
			string.Join("\n", new[] { e.ChiefComplaint, e.History, e.Examination }.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim()));

		/// The key of a note: two visits whose words are the same once folded have the same note.
		public static string SameNote(params string?[] parts) => PageReader.Ground(string.Join(" ", parts));

		private static IEnumerable<string> Words(string? s) =>
			ArabicText.Fold(s).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Bare).Where(w => w.Length >= 3);

		/// The Arabic article and a joined "و" are not the word: «والسكري» and «سكري» are one word to a reader.
		private static string Bare(string w)
		{
			if (w.StartsWith("وال") && w.Length > 5) w = w[3..];
			else if (w.StartsWith("ال") && w.Length > 4) w = w[2..];
			else if (w.StartsWith("بال") && w.Length > 5) w = w[3..];
			return w;
		}

		/// Two words are the same word when one starts the other and they share at least four letters (a plural, a
		/// suffix): "diabetes"/"diabetic" does not match, "infection"/"infections" does - the list is a net, the model
		/// and the doctor choose.
		private static bool Same(string a, string b) =>
			a == b || (Math.Min(a.Length, b.Length) >= 4 && (a.StartsWith(b, StringComparison.Ordinal) || b.StartsWith(a, StringComparison.Ordinal)));

		private static readonly HashSet<string> Common = new(StringComparer.Ordinal)
		{
			"unspecified", "without", "with", "other", "and", "the", "for", "site", "not", "specified", "type", "acute", "chronic",
			"غير", "محدد", "مع", "بدون", "من", "في", "على", "نوع", "حاد", "مزمن",
		};

		/// The short list: catalogue codes ranked by how many of their words the note shares (a code typed in the note
		/// counts most); at most 20, nothing when no word is shared. It never leaves out a code because of the visit: see StillOpen.
		public static IReadOnlyList<HospitalDiagnosisCode> Shortlist(string note, IEnumerable<HospitalDiagnosisCode> catalogue, int max = ShortList)
		{
			var noteWords = Words(note).Distinct().ToList();
			var upper = (note ?? "").ToUpperInvariant();
			var scored = new List<(HospitalDiagnosisCode Code, int Score)>();
			foreach (var c in catalogue.Where(c => c.IsActive))
			{
				int score = upper.Contains(c.Code.ToUpperInvariant(), StringComparison.Ordinal) ? 10 : 0;
				foreach (var w in Words(c.Name + " " + c.NameEn).Distinct().Where(w => !Common.Contains(w)))
					if (noteWords.Any(n => Same(n, w))) score++;
				if (score > 0) scored.Add((c, score));
			}
			return scored.OrderByDescending(x => x.Score).ThenBy(x => x.Code.Code, StringComparer.Ordinal).Take(max).Select(x => x.Code).ToList();
		}

		/// The wall: an object with "picks", at most three, each a code FROM THE LIST and the words it rests on.
		public static string Schema(IEnumerable<string> codes, int maxEvidence = MaxEvidence) => JsonSerializer.Serialize(new
		{
			type = "object",
			properties = new
			{
				picks = new
				{
					type = "array", maxItems = MaxPicks,
					items = new
					{
						type = "object",
						properties = new { code = new { type = "string", @enum = codes.ToArray() }, evidence = new { type = "string", maxLength = maxEvidence } },
						required = new[] { "code", "evidence" }, additionalProperties = false,
					},
				},
			},
			required = new[] { "picks" }, additionalProperties = false,
		});

		/// Measured on 30 signed visits (2026-12-29, Qwen3-4B): the first wording, with the list before the note, left 15
		/// visits with no pick and found the doctor's code in 9; this one, with the note first and the list called a rough
		/// net, leaves 9 and finds it in 16, with the same 6 picks outside the doctor's categories. Asking for the words
		/// BEFORE the code made the engine run to its length limit on every visit: the code comes first.
		public const string Rules =
			"You help a doctor code a visit. The list is a rough net: most of its codes do not fit. Find the findings the note " +
			"states and, for each, the code on the list that names it. Pick at most three. For each pick give the code and copy, " +
			"character for character, the short phrase of the note it rests on (never your own words, never a translation). " +
			"Answer an empty list only when the note states nothing any code on the list names.";

		public static IReadOnlyList<ChatTurn> Turns(string note, IReadOnlyList<HospitalDiagnosisCode> list)
		{
			var sb = new StringBuilder("The doctor's note:\n").Append(note).Append("\n\nCodes:\n");
			foreach (var c in list) sb.Append(c.Code).Append(" - ").Append(c.NameEn).Append(" / ").Append(c.Name).Append('\n');
			return new[] { new ChatTurn(ChatTurn.System, Rules), new ChatTurn(ChatTurn.User, sb.ToString()) };
		}

		/// True when the words are the note's own: at least three letters, and found in the note once both are folded.
		public static bool Grounded(string? evidence, string note)
		{
			var e = PageReader.Ground(evidence);
			return e.Replace(" ", "").Length >= MinEvidence && PageReader.Ground(note).Contains(e, StringComparison.Ordinal);
		}

		/// Keeps the picks that survive the rules - a code on the list, once, with the note's own words - and drops the rest.
		public static IReadOnlyList<HospitalDiagnosisPick> Keep(string? filled, IReadOnlyList<HospitalDiagnosisCode> list, string note) =>
			KeepOf(filled, list, c => c.Code, note).Select(k => new HospitalDiagnosisPick(k.Item, k.Evidence)).ToList();

		/// The same walls for any list the model picks from (phase 4: the catalogue's tests).
		public static IReadOnlyList<(T Item, string Evidence)> KeepOf<T>(string? filled, IReadOnlyList<T> list, Func<T, string> codeOf, string note) where T : class
		{
			var kept = new List<(T Item, string Evidence)>();
			if (string.IsNullOrWhiteSpace(filled)) return kept;
			try
			{
				using var doc = JsonDocument.Parse(filled);
				if (!doc.RootElement.TryGetProperty("picks", out var picks) || picks.ValueKind != JsonValueKind.Array) return kept;
				foreach (var p in picks.EnumerateArray())
				{
					if (p.ValueKind != JsonValueKind.Object || !p.TryGetProperty("code", out var c) || !p.TryGetProperty("evidence", out var ev)) continue;
					if (c.ValueKind != JsonValueKind.String || ev.ValueKind != JsonValueKind.String) continue;
					var code = list.FirstOrDefault(x => string.Equals(codeOf(x), c.GetString(), StringComparison.OrdinalIgnoreCase));
					var words = (ev.GetString() ?? "").Trim();
					if (code == null || kept.Any(k => ReferenceEquals(k.Item, code)) || !Grounded(words, note)) continue;
					kept.Add((code, words.Length > MaxEvidence ? words[..MaxEvidence] : words));
					if (kept.Count == MaxPicks) break;
				}
			}
			catch (JsonException) { kept.Clear(); }
			return kept;
		}

		/// The picks still to be decided: not a code the visit carries, not one decided in it. They are taken out of the
		/// model's ANSWER and never out of the list it is shown. Taken out of the list, each decision asked a different
		/// question and the model filled the gap with a code that does not fit (2026-12-29: gestational hypertension, once
		/// hypertension was accepted). The question is also the measured one, where nothing is left out.
		public static IReadOnlyList<HospitalDiagnosisPick> StillOpen(IEnumerable<HospitalDiagnosisPick> picks, IEnumerable<string> onVisit, IEnumerable<int> decided)
		{
			var carried = onVisit.Select(x => (x ?? "").Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
			var done = decided.ToHashSet();
			return picks.Where(p => !carried.Contains(p.Code.Code.Trim()) && !done.Contains(p.Code.ID)).ToList();
		}

		/// One measured visit: the picks against the doctor's codes - an exact code, a code of the same category (its
		/// first three characters), and picks outside every category the doctor chose.
		public static (bool Exact, bool Category, int Off) Score(IEnumerable<string> picks, IEnumerable<string> doctor)
		{
			static string Cat(string c) => (c ?? "").Trim().ToUpperInvariant() is var u && u.Length >= 3 ? u[..3] : u;
			var d = doctor.Select(x => (x ?? "").Trim().ToUpperInvariant()).ToHashSet();
			var dc = d.Select(Cat).ToHashSet();
			var p = picks.Select(x => (x ?? "").Trim().ToUpperInvariant()).ToList();
			return (p.Any(d.Contains), p.Any(x => dc.Contains(Cat(x))), p.Count(x => !dc.Contains(Cat(x))));
		}
	}

	/// Asks the engine. Never waits for it to load: a cold engine is started for next time and the answer is Starting.
	public sealed class HospitalDiagnosisSuggester
	{
		private readonly ILocalChat _chat;
		private readonly LocalChatOptions _opt;
		public HospitalDiagnosisSuggester(ILocalChat chat, LocalChatOptions opt) { _chat = chat; _opt = opt; }

		/// The weights' file name: recorded with every decision and every measured visit.
		public string ModelVersion => Path.GetFileNameWithoutExtension(_opt.ModelPath ?? "") is { Length: > 0 } m ? (m.Length > 100 ? m[..100] : m) : "unknown";

		public async Task<(HospitalModelState State, IReadOnlyList<HospitalDiagnosisPick> Picks)> PickAsync(string note, IReadOnlyList<HospitalDiagnosisCode> catalogue,
			CancellationToken ct = default)
		{
			var none = Array.Empty<HospitalDiagnosisPick>();
			if (string.IsNullOrWhiteSpace(note)) return (HospitalModelState.NoNote, none);
			var list = HospitalDiagnosisModelRules.Shortlist(note, catalogue);
			if (list.Count == 0) return (HospitalModelState.NoMatch, none);
			if (!_chat.Ready) { _chat.WarmUp(); return (HospitalModelState.Starting, none); }
			var filled = await _chat.FillAsync(HospitalDiagnosisModelRules.Turns(note, list), HospitalDiagnosisModelRules.Schema(list.Select(c => c.Code)), 400, ct);
			if (filled == null) return (HospitalModelState.NoAnswer, none);
			var kept = HospitalDiagnosisModelRules.Keep(filled, list, note);
			return (HospitalModelState.Ok, kept);
		}
	}
}
