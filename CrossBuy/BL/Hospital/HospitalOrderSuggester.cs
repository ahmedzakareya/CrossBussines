using System.Text;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.Models.Context.Hospital;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL - local-AI plan, phase 4: the model on this machine reads the doctor's note and suggests laboratory tests
	// and imaging. The same walls as the diagnosis codes (HospitalDiagnosisModelRules): it picks at most three FROM THE
	// HOSPITAL'S OWN CATALOGUE - the JSON schema's enum - each with the words of the note it rests on, and a pick whose
	// words are not in the note is dropped. Only laboratory and imaging services are ever on its list: no medicine, no
	// dose, no procedure.
	// ==========================================================================================
	public sealed record HospitalOrderPick(HospitalService Service, string Evidence);

	public static class HospitalOrderModelRules
	{
		public const int ShortList = 40;
		public static readonly string[] Categories = { HospitalServiceCategories.Lab, HospitalServiceCategories.Radiology };

		/// The list the model picks from: the catalogue's active tests and exams, the ones the hospital orders most first
		/// when there are more than the list holds.
		public static IReadOnlyList<HospitalService> Shortlist(IEnumerable<HospitalService> catalogue, IReadOnlyDictionary<int, int> timesOrdered, int max = ShortList) =>
			catalogue.Where(s => s.IsActive && Categories.Contains(s.Category)).OrderByDescending(s => timesOrdered.GetValueOrDefault(s.ID)).ThenBy(s => s.Code, StringComparer.Ordinal).Take(max).ToList();

		public const string Rules =
			"You help a doctor choose laboratory tests and imaging for a visit. Read the note and the diagnoses, and pick from the " +
			"list the tests a doctor would order now to confirm or follow what the note states. Pick at most three, the most useful " +
			"first. For each pick give the code and copy, character for character, the short phrase of the note that calls for it " +
			"(never your own words, never a translation, never from the diagnoses). Do not pick a test the note says is already " +
			"done. Answer an empty list when nothing the note states calls for a test on the list.";

		public static IReadOnlyList<ChatTurn> Turns(string note, IEnumerable<string> diagnoses, IReadOnlyList<HospitalService> list)
		{
			var sb = new StringBuilder("The doctor's note:\n").Append(note);
			var dx = diagnoses.Where(d => !string.IsNullOrWhiteSpace(d)).ToList();
			if (dx.Count > 0) sb.Append("\n\nDiagnoses: ").Append(string.Join("; ", dx));
			sb.Append("\n\nTests:\n");
			foreach (var s in list) sb.Append(s.Code).Append(" - ").Append(s.NameEn).Append(" / ").Append(s.Name).Append('\n');
			return new[] { new ChatTurn(ChatTurn.System, Rules), new ChatTurn(ChatTurn.User, sb.ToString()) };
		}

		public static IReadOnlyList<HospitalOrderPick> Keep(string? filled, IReadOnlyList<HospitalService> list, string note) =>
			HospitalDiagnosisModelRules.KeepOf(filled, list, s => s.Code, note).Select(k => new HospitalOrderPick(k.Item, k.Evidence)).ToList();

		/// One measured visit: whether a pick is a test the doctor ordered, and how many picks are not. A test the doctor did
		/// not order is not always a wrong one; it is what a doctor would have had to reject.
		public static (bool Hit, int Off) Score(IEnumerable<int> picks, IEnumerable<int> ordered)
		{
			var o = ordered.ToHashSet(); var p = picks.ToList();
			return (p.Any(o.Contains), p.Count(x => !o.Contains(x)));
		}
	}

	/// Asks the engine for tests; never waits for it to load (Starting: ask again shortly).
	public sealed class HospitalOrderSuggester
	{
		private readonly ILocalChat _chat;
		public HospitalOrderSuggester(ILocalChat chat) { _chat = chat; }

		public async Task<(HospitalModelState State, IReadOnlyList<HospitalOrderPick> Picks)> PickAsync(string note, IEnumerable<string> diagnoses, IReadOnlyList<HospitalService> list, CancellationToken ct = default)
		{
			var none = Array.Empty<HospitalOrderPick>();
			if (string.IsNullOrWhiteSpace(note)) return (HospitalModelState.NoNote, none);
			if (list.Count == 0) return (HospitalModelState.NoMatch, none);
			if (!_chat.Ready) { _chat.WarmUp(); return (HospitalModelState.Starting, none); }
			var filled = await _chat.FillAsync(HospitalOrderModelRules.Turns(note, diagnoses, list), HospitalDiagnosisModelRules.Schema(list.Select(s => s.Code)), 400, ct);
			return filled == null ? (HospitalModelState.NoAnswer, none) : (HospitalModelState.Ok, HospitalOrderModelRules.Keep(filled, list, note));
		}
	}

	/// Phase 5: what the hospital's doctors order for a diagnosis.
	public sealed record HospitalHistoryOrder(int ServiceId, string DiagnosisCode, int Ordered, int Visits)
	{
		public int Pct => (int)Math.Round(100.0 * Ordered / Visits, MidpointRounding.AwayFromZero);
	}

	public static class HospitalHistoryRules
	{
		/// The tests ordered in the set share or more of the signed visits with a diagnosis, and only when at least the set
		/// number of those visits exist: below it the source says nothing. A test several diagnoses call for is named once,
		/// by its strongest one.
		public static IReadOnlyList<HospitalHistoryOrder> Of(IReadOnlyDictionary<string, int> visitsByCode, IEnumerable<(string Code, int ServiceId, int Visits)> orders, int minVisits, int sharePct) =>
			orders.Where(o => visitsByCode.TryGetValue(o.Code, out var n) && n >= minVisits && 100 * o.Visits >= sharePct * n)
				.Select(o => new HospitalHistoryOrder(o.ServiceId, o.Code, o.Visits, visitsByCode[o.Code]))
				.GroupBy(o => o.ServiceId).Select(g => g.OrderByDescending(o => (double)o.Ordered / o.Visits).ThenBy(o => o.DiagnosisCode, StringComparer.Ordinal).First())
				.OrderByDescending(o => (double)o.Ordered / o.Visits).ThenBy(o => o.ServiceId).ToList();
	}
}
