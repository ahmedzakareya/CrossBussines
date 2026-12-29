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
		public const int ShortList = 40, MaxQuote = 80;
		public static readonly string[] Categories = { HospitalServiceCategories.Lab, HospitalServiceCategories.Radiology };

		/// The list the model picks from: the catalogue's active tests and exams, the ones the hospital orders most first
		/// when there are more than the list holds.
		public static IReadOnlyList<HospitalService> Shortlist(IEnumerable<HospitalService> catalogue, IReadOnlyDictionary<int, int> timesOrdered, int max = ShortList) =>
			catalogue.Where(s => s.IsActive && Categories.Contains(s.Category)).OrderByDescending(s => timesOrdered.GetValueOrDefault(s.ID)).ThenBy(s => s.Code, StringComparer.Ordinal).Take(max).ToList();

		/// Measured offline on 21 different notes (2026-12-29, Qwen3-4B), the doctor's orders hidden: the first wording, which
		/// asked for tests only when the note calls for them, picked nothing on 19 and found a doctor's test on 2; this one
		/// finds one on 6 and picks nothing on 7, with 16 of its 23 picks not ordered by the doctor. Weak: the source stays
		/// off until a manager reads the hospital's own run and accepts it.
		public const string Rules =
			"You help a doctor order laboratory tests and imaging. For the note and diagnoses given, pick the one to three tests " +
			"on the list that a doctor would most likely order at this visit: a follow-up of a chronic disease calls for its " +
			"monitoring tests, a new complaint for the tests that find its cause. For each pick give the code and copy from the " +
			"note, character for character, the words that call for it, at most eight words. Never pick a test the note says is " +
			"already done. Answer an empty list only when the visit needs no test.";

		public static IReadOnlyList<ChatTurn> Turns(string note, IEnumerable<string> diagnoses, IReadOnlyList<HospitalService> list)
		{
			// the rules and the catalogue come first and never change between visits, so the engine reads them once and keeps
			// them: with the catalogue after the note every visit re-read all of it and ran past the reading limit
			var all = new StringBuilder(Rules).Append("\n\nThe list:");
			foreach (var s in list) all.Append('\n').Append(s.Code).Append(" - ").Append(s.NameEn);
			var sb = new StringBuilder("Note:\n").Append(note);
			var dx = diagnoses.Where(d => !string.IsNullOrWhiteSpace(d)).ToList();
			if (dx.Count > 0) sb.Append("\n\nDiagnoses: ").Append(string.Join("; ", dx));
			return new[] { new ChatTurn(ChatTurn.System, all.ToString()), new ChatTurn(ChatTurn.User, sb.ToString()) };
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
			var filled = await _chat.FillAsync(HospitalOrderModelRules.Turns(note, diagnoses, list), HospitalDiagnosisModelRules.Schema(list.Select(s => s.Code), HospitalOrderModelRules.MaxQuote), 300, ct);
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
