using CrossBuy.Models.Context.Hospital;

namespace CrossBuy.BL.Hospital
{
	/// Dental phase 1 — plan alternatives. A phase may be an alternative to another phase of the same plan (an implant, or a
	/// bridge, or a partial denture for the same gap): the phases of one group are its options and the patient chooses one.
	/// The group is keyed by its first option (OptionOf null on it; every other option points at it, never at another option).
	///
	/// What counts — in the plan's totals, its insurance quote, its terms, its planned marks on the chart and its state:
	///   · an ordinary phase counts unless declined;
	///   · of a group, the option the patient accepted; until one is accepted, the first option not declined (the dentist's
	///     recommendation, listed first).
	/// Accepting an option declines the group's other pending options in the same save; those are "set aside", not refused
	/// treatment, so the acceptance figures leave them out.
	public static class HospitalDentalOptionRules
	{
		public const int MaxOptions = 4;

		public static int Group(HospitalDentalPlanPhase p) => p.OptionOf ?? p.ID;

		/// The options of p's group (p included), in their order; a single-element list for an ordinary phase.
		public static List<HospitalDentalPlanPhase> GroupOf(HospitalDentalPlanPhase p, IEnumerable<HospitalDentalPlanPhase> planPhases)
		{
			int g = Group(p);
			return planPhases.Where(x => x.PlanId == p.PlanId && Group(x) == g).OrderBy(x => x.OptionOf == null ? 0 : 1).ThenBy(x => x.Seq).ThenBy(x => x.ID).ToList();
		}

		/// The ids of the phases whose work counts (see above), across every plan in the list.
		public static HashSet<int> Counted(IEnumerable<HospitalDentalPlanPhase> phases)
		{
			var set = new HashSet<int>();
			foreach (var g in phases.GroupBy(p => (p.PlanId, Group(p))))
			{
				var ordered = g.OrderBy(x => x.OptionOf == null ? 0 : 1).ThenBy(x => x.Seq).ThenBy(x => x.ID).ToList();
				var accepted = ordered.FirstOrDefault(x => x.Decision == HospitalDentalDecision.Accepted);
				var pick = accepted ?? ordered.FirstOrDefault(x => x.Decision != HospitalDentalDecision.Declined);
				if (ordered.Count == 1) { if (ordered[0].Decision != HospitalDentalDecision.Declined) set.Add(ordered[0].ID); continue; }
				if (pick != null) set.Add(pick.ID);
			}
			return set;
		}

		/// The ids of the phases the plan presented, one per choice: the counted option, or (nothing counted: all declined)
		/// the first option. What "presented value" sums, so a choice of three options is not presented three times.
		public static HashSet<int> Presented(IEnumerable<HospitalDentalPlanPhase> phases)
		{
			var list = phases.ToList(); var counted = Counted(list); var set = new HashSet<int>();
			foreach (var g in list.GroupBy(p => (p.PlanId, Group(p))))
			{
				var c = g.FirstOrDefault(x => counted.Contains(x.ID));
				set.Add((c ?? g.OrderBy(x => x.OptionOf == null ? 0 : 1).ThenBy(x => x.Seq).ThenBy(x => x.ID).First()).ID);
			}
			return set;
		}

		/// Declined only because another option of its group was accepted (set aside, not a refusal of treatment).
		public static bool SetAside(HospitalDentalPlanPhase p, IEnumerable<HospitalDentalPlanPhase> planPhases) =>
			p.Decision == HospitalDentalDecision.Declined && GroupOf(p, planPhases).Any(x => x.ID != p.ID && x.Decision == HospitalDentalDecision.Accepted);

		public const string AlreadyChosen = "The patient has already chosen another option";

		/// Why this option cannot be accepted, or null.
		public static string? AcceptRefusal(HospitalDentalPlanPhase p, IEnumerable<HospitalDentalPlanPhase> planPhases) =>
			GroupOf(p, planPhases).Any(x => x.ID != p.ID && x.Decision == HospitalDentalDecision.Accepted) ? AlreadyChosen : null;

		/// The group's other options still pending: accepting p declines them.
		public static List<HospitalDentalPlanPhase> ToSetAside(HospitalDentalPlanPhase p, IEnumerable<HospitalDentalPlanPhase> planPhases) =>
			GroupOf(p, planPhases).Where(x => x.ID != p.ID && x.Decision == HospitalDentalDecision.Pending).ToList();

		/// Why an alternative cannot be added to the group of `to`, or null; the head is the group's first option.
		public static string? AddRefusal(HospitalDentalPlanPhase to, IEnumerable<HospitalDentalPlanPhase> planPhases)
		{
			var group = GroupOf(to, planPhases);
			if (to.Decision != HospitalDentalDecision.Pending) return "The patient has decided this phase; an alternative is offered before the choice";
			if (group.Any(x => x.Decision == HospitalDentalDecision.Accepted)) return AlreadyChosen;
			if (group.Count >= MaxOptions) return "A choice has at most 4 options";
			return null;
		}

		/// "A", "B"… in the group's order; null for an ordinary phase.
		public static string? Letter(HospitalDentalPlanPhase p, IEnumerable<HospitalDentalPlanPhase> planPhases)
		{
			var g = GroupOf(p, planPhases);
			return g.Count < 2 ? null : ((char)('A' + g.FindIndex(x => x.ID == p.ID))).ToString();
		}

		/// The plan's state over its phases, leaving out the options set aside ("Presented", "Accepted", "Partial", "Declined").
		public static string PlanState(IEnumerable<HospitalDentalPlanPhase> planPhases)
		{
			var list = planPhases.ToList();
			return HospitalDentalRules.PlanState(list.Where(p => !SetAside(p, list)).Select(p => p.Decision));
		}
	}
}
