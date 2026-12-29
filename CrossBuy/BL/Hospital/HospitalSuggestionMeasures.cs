using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL - local-AI plan, phase 3: how the suggestions in the visit fare. Each suggestion offered in a period is
	// counted once per visit: accepted, rejected, left (the visit was signed with no decision) or still waiting (the visit
	// is a draft). Per source, per rule and per clinic; counts only - never a patient, never a doctor.
	//   · A rate needs at least 5 decisions; below that only the counts are shown.
	//   · A rule whose decisions are rejections at the manager's share or more is marked for the clinical lead's review.
	//   · A clinic that accepts 95% or more of 20 decisions or more is marked too: accepting by habit needs a look.
	// ==========================================================================================

	/// One suggestion offered in a visit: what it was, the visit's clinic, and what came of it (Decision null = none yet).
	public sealed record HospitalSuggestionFact(string Source, int RefId, string? RuleCode, int? ClinicId, bool Signed, string? Decision, string? RejectReason);

	/// The counts of one source, rule or clinic. Rate is null below MinDecided decisions.
	public sealed record HospitalSuggestionRate(string Source, int RefId, string? RuleCode, int? ClinicId, int Shown, int Accepted, int Rejected, int Left, int Waiting, string? TopReason, bool Review)
	{
		public int Decided => Accepted + Rejected;
		public int? Rate => Decided < HospitalSuggestionMeasureRules.MinDecided ? null : (int)Math.Round(100.0 * Accepted / Decided, MidpointRounding.AwayFromZero);
	}

	/// The period's measures, with the names of the order sets and tests the rules' rows speak of.
	public sealed record HospitalSuggestionMeasures(HospitalSuggestionRate Total, IReadOnlyList<HospitalSuggestionRate> Sources, IReadOnlyList<HospitalSuggestionRate> Rules,
		IReadOnlyList<HospitalSuggestionRate> Clinics, IReadOnlyDictionary<int, (string Name, string NameEn)> Sets, IReadOnlyDictionary<int, (string Name, string NameEn)> Services);

	public static class HospitalSuggestionMeasureRules
	{
		public const int MinDecided = 5, HabitDecided = 20, HabitPct = 95;

		private static HospitalSuggestionRate Of(IReadOnlyCollection<HospitalSuggestionFact> f, string source, int refId, string? rule, int? clinic, Func<int, int, bool> review)
		{
			int yes = f.Count(x => x.Decision == "Accepted"), no = f.Count(x => x.Decision == "Rejected");
			var top = f.Where(x => x.RejectReason != null).GroupBy(x => x.RejectReason).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key).FirstOrDefault();
			return new(source, refId, rule, clinic, f.Count, yes, no, f.Count(x => x.Decision == null && x.Signed), f.Count(x => x.Decision == null && !x.Signed), top, review(yes, no));
		}

		public static (HospitalSuggestionRate Total, IReadOnlyList<HospitalSuggestionRate> Sources, IReadOnlyList<HospitalSuggestionRate> Rules, IReadOnlyList<HospitalSuggestionRate> Clinics)
			Build(IReadOnlyCollection<HospitalSuggestionFact> facts, int reviewRejectPct)
		{
			bool Refused(int yes, int no) => yes + no >= MinDecided && 100 * no >= reviewRejectPct * (yes + no);
			bool Habit(int yes, int no) => yes + no >= HabitDecided && 100 * yes >= HabitPct * (yes + no);
			static bool Never(int yes, int no) => false;
			return (Of(facts, "", 0, null, null, Never),
				facts.GroupBy(f => f.Source).Select(g => Of(g.ToList(), g.Key, 0, null, null, Never)).OrderBy(r => Array.IndexOf(HospitalSuggestionSource.All, r.Source)).ToList(),
				// the model is not a rule: its picks are measured as a source, and on signed visits before it is turned on
				facts.Where(f => !HospitalSuggestionSource.IsModel(f.Source)).GroupBy(f => (f.Source, RefId: f.RuleCode == null ? f.RefId : 0, f.RuleCode))
					.Select(g => Of(g.ToList(), g.Key.Source, g.Key.RefId, g.Key.RuleCode, null, Refused)).OrderByDescending(r => r.Review).ThenByDescending(r => r.Shown).ThenBy(r => r.Source, StringComparer.Ordinal).ThenBy(r => r.RefId).ToList(),
				facts.GroupBy(f => f.ClinicId).Select(g => Of(g.ToList(), "", 0, null, g.Key, Habit)).OrderByDescending(r => r.Shown).ThenBy(r => r.ClinicId).ToList());
		}
	}

	public sealed class HospitalSuggestionMeasureService
	{
		private readonly CrossDbContext _db;
		public HospitalSuggestionMeasureService(CrossDbContext db) { _db = db; }
		private IQueryable<T> Q<T>(BusinessContext ctx) where T : class => _db.Set<T>().AsNoTracking().Where(x => EF.Property<int>(x, "CompanyId") == ctx.CompanyId);

		/// The suggestions offered in [fromUtc, toUtc), by their first showing. A decision from before showings were kept
		/// (SQL-203) counts by its own time: it was offered, or it could not have been decided.
		public async Task<HospitalSuggestionMeasures> ReadAsync(BusinessContext ctx, DateTime fromUtc, DateTime toUtc, int? clinicId, int reviewRejectPct, CancellationToken ct = default)
		{
			var visits = from e in Q<HospitalEncounter>(ctx) join p in Q<HospitalPractitioner>(ctx) on e.PractitionerId equals p.ID
						 where clinicId == null || p.DepartmentId == clinicId
						 select new { e.ID, e.Status, DepartmentId = (int?)p.DepartmentId };
			var shown = await (from s in Q<HospitalSuggestionShown>(ctx).Where(s => s.ShownAt >= fromUtc && s.ShownAt < toUtc)
							   join v in visits on s.EncounterId equals v.ID
							   join d0 in Q<HospitalSuggestionDecision>(ctx) on new { s.EncounterId, s.Source, s.RefId } equals new { d0.EncounterId, d0.Source, d0.RefId } into ds
							   from d in ds.DefaultIfEmpty()
							   select new HospitalSuggestionFact(s.Source, s.RefId, s.RuleCode, v.DepartmentId, v.Status != HospitalEncounterStatus.Draft, d == null ? null : d.Decision, d == null ? null : d.RejectReason)).ToListAsync(ct);
			var kept = Q<HospitalSuggestionShown>(ctx);
			var before = await (from d in Q<HospitalSuggestionDecision>(ctx).Where(d => d.DecidedAt >= fromUtc && d.DecidedAt < toUtc)
								join v in visits on d.EncounterId equals v.ID
								where !kept.Any(s => s.EncounterId == d.EncounterId && s.Source == d.Source && s.RefId == d.RefId)
								select new HospitalSuggestionFact(d.Source, d.RefId, d.RuleCode, v.DepartmentId, v.Status != HospitalEncounterStatus.Draft, d.Decision, d.RejectReason)).ToListAsync(ct);
			var (total, sources, rules, clinics) = HospitalSuggestionMeasureRules.Build(shown.Concat(before).ToList(), reviewRejectPct);
			var setIds = rules.Where(r => r.Source == HospitalSuggestionSource.OrderSet).Select(r => r.RefId).ToList();
			var svcIds = rules.Where(r => r.Source is HospitalSuggestionSource.CareGap or HospitalSuggestionSource.History).Select(r => r.RefId).ToList();
			var sets = await Q<HospitalOrderSet>(ctx).Where(x => setIds.Contains(x.ID)).ToDictionaryAsync(x => x.ID, x => (x.Name, x.NameEn), ct);
			var services = await Q<HospitalService>(ctx).Where(x => svcIds.Contains(x.ID)).ToDictionaryAsync(x => x.ID, x => (x.Name, x.NameEn), ct);
			return new(total, sources, rules, clinics, sets, services);
		}
	}
}
