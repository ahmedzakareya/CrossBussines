using CrossBuy.Models.Context.Hospital;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL H17 — the rules of the long dental cases, with no database: an orthodontic contract's progress,
	// what is due on it and a missed adjustment; an implant's stages, its stability and the survival rate.
	// ==========================================================================================
	public static class HospitalDentalCasesRules
	{
		/// An implant with an ISQ below this is not loaded yet (the healing is extended).

		/// Whole months from the start to today (0 in the first month).
		public static int MonthsElapsed(DateTime start, DateTime today)
		{
			if (today.Date < start.Date) return 0;
			int m = (today.Year - start.Year) * 12 + today.Month - start.Month;
			return today.Day < start.Day ? m - 1 : m;
		}

		public static int Progress(DateTime start, int plannedMonths, DateTime today) =>
			plannedMonths <= 0 ? 100 : Math.Min(100, MonthsElapsed(start, today) * 100 / plannedMonths);

		/// What should have been paid by today: the first instalment on the start day, one more each month, never more
		/// than the contract. With no instalment the contract is paid in full at the start.
		public static decimal ExpectedPaid(decimal total, decimal instalment, DateTime start, DateTime today) =>
			today.Date < start.Date ? 0 : instalment <= 0 ? total : Math.Min(total, instalment * (MonthsElapsed(start, today) + 1));

		public static decimal Due(decimal total, decimal instalment, DateTime start, DateTime today, decimal paid) =>
			Math.Max(0, ExpectedPaid(total, instalment, start, today) - paid);

		public static bool Missed(string status, DateTime? nextVisit, DateTime today) => HospitalOrthoStatus.Open(status) && nextVisit is DateTime n && n.Date < today.Date;

		/// Why an orthodontic contract cannot be opened, or null.
		public static string? CaseRefusal(string appliance, int months, int? stages, decimal total, decimal instalment)
		{
			if (!HospitalOrthoAppliance.All.Contains(appliance)) return "Choose the appliance";
			if (months is < 1 or > 60) return "The treatment is 1 to 60 months";
			if (HospitalOrthoAppliance.Staged(appliance) ? stages is not (>= 1 and <= 99) : stages != null) return "Clear aligners are planned in 1 to 99 stages; other appliances have none";
			if (total < 0 || instalment < 0) return "An amount cannot be negative";
			if (instalment > total) return "The instalment cannot be more than the contract";
			return null;
		}

		public static bool CanMove(string from, string to) => (from, to) switch
		{
			(HospitalImplantStage.Planned, HospitalImplantStage.Healing) => true,
			(HospitalImplantStage.Healing, HospitalImplantStage.Restored) => true,
			(HospitalImplantStage.Healing or HospitalImplantStage.Restored, HospitalImplantStage.Failed) => true,
			_ => false,
		};

		/// Placing a fixture records its lot and day (and its stability when measured).
		public static string? PlaceRefusal(string? lot, DateTime? placedOn, int? isq, DateTime today)
		{
			if (string.IsNullOrWhiteSpace(lot)) return "Record the fixture's lot";
			if (placedOn is not DateTime d || d.Date > today.Date) return "Enter the day it was placed (not in the future)";
			if (isq is < 1 or > 100) return "ISQ is 1 to 100";
			return null;
		}

		/// A restored implant must have reached a loadable stability.
		// H168: there is no one ISQ for every case — the loading decision is the clinic's protocol (HospitalImplantStabilityRules).

		/// Of the implants placed in the last three years, the share not failed.
		public static decimal? SurvivalRate(IEnumerable<(DateTime? Placed, string Stage)> implants, DateTime today)
		{
			var placed = implants.Where(i => i.Placed is DateTime p && p >= today.AddYears(-3)).ToList();
			return placed.Count == 0 ? null : Math.Round(placed.Count(i => i.Stage != HospitalImplantStage.Failed) * 100m / placed.Count, 1);
		}
	}

	/// SQL-169 (sg73): what an implant's label says, read through the one GS1 parser (HospitalGs1).
	public sealed record HospitalImplantLabel(string? Gtin, string? Lot, string? Serial, DateTime? Expiry, string? Udi);

	public static class HospitalImplantUdiRules
	{
		/// Reads the scanned label at placement. Nothing scanned: the typed lot alone, as before. A code that is not GS1 (or
		/// whose check digit is wrong) is refused, never guessed; a typed lot that is not the label's lot is refused, never
		/// overwritten; an implant whose expiry came BEFORE the day it was placed is refused - recording one placed last year
		/// with a label that has expired since is legitimate.
		public static (HospitalImplantLabel? Label, HospitalResult? Refusal) Read(string? scanned, string? typedLot, DateTime placedOn)
		{
			var raw = scanned?.Trim(); var lot = string.IsNullOrWhiteSpace(typedLot) ? null : typedLot.Trim();
			if (string.IsNullOrEmpty(raw)) return (new HospitalImplantLabel(null, lot, null, null, null), null);
			var c = HospitalGs1.Parse(raw);
			if (c == null) return (null, HospitalResult.FailAt("udi", "This label is not a GS1 code: check the GTIN and its check digit"));
			if (lot != null && c.Batch != null && !string.Equals(lot, c.Batch, StringComparison.OrdinalIgnoreCase))
				return (null, HospitalResult.FailAt("lot", "The lot typed ({0}) is not the label's lot ({1})", lot, c.Batch));
			if (c.Expiry is DateTime e && e.Date < placedOn.Date)
				return (null, HospitalResult.FailAt("udi", "This implant expired on {0}, before the day it was placed", e.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)));
			return (new HospitalImplantLabel(c.Gtin, c.Batch ?? lot, c.Serial, c.Expiry, raw.Length > 120 ? raw[..120] : raw), null);
		}
	}
}
