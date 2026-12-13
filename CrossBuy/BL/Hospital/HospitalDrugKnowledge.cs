using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL GAP-2 — WHERE THE DRUG KNOWLEDGE COMES FROM, and WHAT A MEDICINE IS.
	//
	// The knowledge source. The safety checks never read the knowledge tables themselves; they ask a source. Today the only
	// source is the hospital's own table, kept by the pharmacy. A licensed knowledge base (Lexicomp, First Databank, a
	// national formulary) is an integration that waits for a client. When it comes, it implements this interface and is
	// registered in DI. The checks, the alerts and the override log do not change.
	//
	// What a medicine is. An order is written as a brand ("Panadol 500"), an Arabic item name («باراسيتامول ٥٠٠ مجم»), or
	// a generic. The knowledge is written by active ingredient. Measured on 2026-12-13 against this database: the ward's
	// orders picked from the pharmacy list carry Arabic item names, and the table's words are English generics. So an
	// order of «أوميبرازول» met neither clopidogrel nor any other rule, and the check's silence looked like safety.
	// The order is therefore resolved to its drug-master record:
	//   · by the item it was picked from;
	//   · else by a generic name or a recorded brand name inside its text.
	// It is then read with the record's generic names added (HospitalDrugRules.MatchText, the pharmacy's own rule; one
	// rule, not a second copy).
	// ==========================================================================================

	/// What a knowledge source knows: interacting pairs, dose limits, and the drug master (ingredient, class, risks).
	public sealed record HospitalDrugKnowledge(string Source, IReadOnlyList<HospitalDrugInteraction> Pairs, IReadOnlyList<HospitalDoseLimit> Limits, IReadOnlyList<HospitalDrug> Drugs);

	public interface IHospitalDrugKnowledgeSource
	{
		/// How the source is named to a reader ("Hospital table", a licensed product's name).
		string Name { get; }
		/// Everything the checks need for one company. A source that is not installed returns empty lists and never throws.
		Task<HospitalDrugKnowledge> LoadAsync(int companyId, CancellationToken ct);
	}

	/// The hospital's own tables (H73 pairs and limits, H133 drug master).
	public sealed class HospitalLocalDrugKnowledge : IHospitalDrugKnowledgeSource
	{
		public const string LocalName = "Hospital table";
		private readonly CrossDbContext _db;
		public HospitalLocalDrugKnowledge(CrossDbContext db) { _db = db; }
		public string Name => LocalName;

		public async Task<HospitalDrugKnowledge> LoadAsync(int companyId, CancellationToken ct)
		{
			var (pairs, limits) = await HospitalDrugSafetyService.KbAsync(_db, companyId, ct);
			List<HospitalDrug> drugs;
			try { drugs = await _db.Set<HospitalDrug>().AsNoTracking().Where(d => d.CompanyId == companyId).ToListAsync(ct); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { drugs = new(); }
			return new HospitalDrugKnowledge(LocalName, pairs, limits, drugs);
		}
	}

	/// A medicine as the checks read it: the name the reader sees, the words the rules are matched against, its record.
	public sealed record HospitalNamedDrug(string Display, string Text, HospitalDrug? Master);

	public static class HospitalDrugIdentity
	{
		/// A record's brand names, one per comma (Arabic comma too), trimmed; three letters at least, like every rule word.
		public static IReadOnlyList<string> Brands(string? brandNames) =>
			(brandNames ?? "").Split(new[] { ',', '،', ';', '؛', '\n' }, StringSplitOptions.RemoveEmptyEntries)
				.Select(b => b.Trim()).Where(b => b.Length >= 3).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

		/// The drug-master record an order means: the item it was picked from first, else a generic or a brand name its
		/// text mentions as a whole word (the longest such name wins: "amoxicillin/clavulanate" over "amoxicillin").
		public static HospitalDrug? Resolve(string? text, int? itemId, IEnumerable<HospitalDrug> drugs)
		{
			var list = drugs as IReadOnlyCollection<HospitalDrug> ?? drugs.ToList();
			if (itemId is int id && list.FirstOrDefault(d => d.ItemId == id) is HospitalDrug byItem) return byItem;
			var t = text ?? "";
			if (t.Length == 0) return null;
			return list.SelectMany(d => new[] { d.GenericNameEn, d.GenericName }.Concat(Brands(d.BrandNames)).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => (d, n: n!)))
				.Where(x => HospitalDrugSafetyRules.Mentions(t, x.n))
				.OrderByDescending(x => x.n.Length).Select(x => x.d).FirstOrDefault();
		}

		public static HospitalNamedDrug Of(string display, int? itemId, IEnumerable<HospitalDrug> drugs)
		{
			var m = Resolve(display, itemId, drugs);
			return new HospitalNamedDrug(display, HospitalDrugRules.MatchText(display, m), m);
		}

		/// Two records are the same active ingredient: the same generic name in either language.
		public static bool SameIngredient(HospitalDrug? a, HospitalDrug? b)
		{
			if (a == null || b == null) return false;
			static string K(string? s) => HospitalDrugSafetyRules.Key(s);
			return (K(a.GenericNameEn).Length > 0 && K(a.GenericNameEn) == K(b.GenericNameEn)) || (K(a.GenericName).Length > 0 && K(a.GenericName) == K(b.GenericName));
		}
	}
}
