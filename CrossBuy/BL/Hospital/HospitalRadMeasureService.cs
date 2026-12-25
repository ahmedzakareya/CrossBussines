using System.Globalization;
using System.Text.RegularExpressions;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL p118 B2 — THE ULTRASOUND MACHINE'S MEASUREMENTS ON THE ORDER. The card on an ultrasound order shows the
	// applied report's measurements per fetus, the machine's gestational age beside the age by the pregnancy's dates and
	// the difference in days (numbers only: no colour judges it), and every report that was kept but not applied with
	// its reason. The radiologist may ADD them to the report's draft:
	//   · only while the report is being written (not signed; not on a cancelled order); the RadReport right, as the
	//     report itself (the POST and the button carry the same right);
	//   · appended to what is saved, never replacing it; the block opens with a header naming the machine's report, so
	//     a second press is refused («already in the report») instead of adding it twice;
	//   · in both languages of the report (the Arabic findings and the English), through the report's own save.
	// ==========================================================================================

	public sealed record HospitalRadMeasurePanel(bool Ready, HospitalRadMeasureReport? Applied, IReadOnlyList<HospitalUsMeasureRead> Measures,
		IReadOnlyList<HospitalRadMeasureReport> Kept, int? GaByDates, bool Inserted, string PatientName);

	public static class HospitalRadMeasureText
	{
		public const int FindingsMax = 4000;
		public const string Already = "The machine's measurements are already in the report";
		public const string NoRoom = "The report has no room left for the measurements (4000 characters)";
		public const string Nothing = "There are no measurements from the machine to insert";
		public const string Cancelled = "This order is cancelled";
		public const string Unsaved = "Save what you wrote in the report first";

		/// The first line of an inserted block: it names the machine's report, so the block is found again.
		public static string Header(int reportId, bool ar) => ar
			? $"قياسات جهاز الموجات فوق الصوتية — تقرير الجهاز رقم {reportId.ToString(CultureInfo.InvariantCulture)}"
			: $"Ultrasound machine measurements — machine report {reportId.ToString(CultureInfo.InvariantCulture)}";

		/// The block added to the findings: the header with the machine and the day, then one line per fetus.
		public static string Block(int reportId, string callingAe, DateTime receivedLocal, IEnumerable<HospitalUsMeasureRead> ms, bool ar)
		{
			var inv = CultureInfo.InvariantCulture;
			var lines = new List<string> { Header(reportId, ar) + (ar ? $" ({callingAe}، {receivedLocal.ToString("dd/MM/yyyy", inv)}):" : $" ({callingAe}, {receivedLocal.ToString("dd/MM/yyyy", inv)}):") };
			foreach (var g in ms.GroupBy(m => m.Fetus))
				lines.Add((ar ? "الجنين " : "Fetus ") + g.Key + ": " + string.Join(ar ? "، " : ", ", g.Select(m => m.Measure + " " + Value(m))));
			return string.Join("\n", lines);
		}

		/// A measure as written in the report: a length to 0.1 mm, the weight in g, the age in weeks+days.
		public static string Value(HospitalUsMeasureRead m)
		{
			var inv = CultureInfo.InvariantCulture;
			return m.Measure switch
			{
				HospitalRadMeasure.Ga => HospitalAntenatalRules.Ga((int)m.Value),
				HospitalRadMeasure.Efw => ((int)m.Value).ToString(inv) + " g",
				_ => m.Value.ToString("0.0", inv) + " mm",
			};
		}

		/// The findings with the block added after what is there; or why not (already there, or no room). Never replaces.
		public static (string? Text, string? Refusal) Appended(string? existing, string block, string header)
		{
			if (existing != null && existing.Contains(header, StringComparison.Ordinal)) return (null, Already);
			var text = string.IsNullOrWhiteSpace(existing) ? block : existing.TrimEnd() + "\n\n" + block;
			return text.Length > FindingsMax ? (null, NoRoom) : (text, null);
		}

		/// A number of days in Fusha, written in digits: يوم واحد، يومان، 3 أيام … 10 أيام، 11 يومًا … 99 يومًا، 100 يوم،
		/// 101 يوم، 103 أيام، 111 يومًا - the count noun follows the last two digits (00, 01 and 02 take the singular «يوم»).
		public static string DaysAr(int n)
		{
			n = Math.Abs(n);
			if (n == 0) return "لا فرق";
			if (n == 1) return "يوم واحد";
			if (n == 2) return "يومان";
			var s = n.ToString(CultureInfo.InvariantCulture);
			int last2 = n % 100;
			if (last2 is >= 3 and <= 10) return s + " أيام";
			if (last2 is >= 11 and <= 99) return s + " يومًا";
			return s + " يوم";   // 100, 101, 102, 200 …
		}

		public static string DaysEn(int n)
		{
			n = Math.Abs(n);
			return n == 0 ? "no difference" : n == 1 ? "1 day" : n.ToString(CultureInfo.InvariantCulture) + " days";
		}

		public static string DaysFr(int n)
		{
			n = Math.Abs(n);
			return n == 0 ? "aucune différence" : n == 1 ? "1 jour" : n.ToString(CultureInfo.InvariantCulture) + " jours";
		}

		/// The count in the screen's language (ar, fr; else English).
		public static string Days(int n, string lang) => lang == "ar" ? DaysAr(n) : lang == "fr" ? DaysFr(n) : DaysEn(n);

		/// The resx key and arguments of a stored refusal (English, with its numbers): the template it was made from.
		public static (string Key, string[] Args) Shown(string refusal)
		{
			foreach (var t in Templates)
			{
				if (!t.Contains('{')) { if (t == refusal) return (t, Array.Empty<string>()); continue; }
				var rx = "^" + Regex.Replace(Regex.Escape(t), @"\\\{\d\}", "(.+?)") + "$";
				var m = Regex.Match(refusal, rx);
				if (m.Success) return (t, m.Groups.Cast<Group>().Skip(1).Select(g => g.Value).ToArray());
			}
			return (refusal, Array.Empty<string>());
		}

		/// Every refusal a kept report may carry, and every refusal of the insert: each is a resx key in four languages.
		public static readonly IReadOnlyList<string> Templates = new[]
		{
			HospitalDicomMeasureRules.NoUnit, HospitalDicomMeasureRules.UnknownUnit, HospitalDicomMeasureRules.Unreadable, HospitalDicomMeasureRules.OutOfRange,
			HospitalDicomMeasureRules.Several, HospitalDicomMeasureRules.NoFetusId, HospitalDicomMeasureRules.LongFetusId, HospitalDicomMeasureRules.TooManyFetuses,
			HospitalDicomMeasureRules.NoMeasures, HospitalDicomMeasureRules.TooBig, HospitalDicomMeasureRules.Another, HospitalDicomMeasureRules.NotOb,
			Already, NoRoom, Nothing, Cancelled, Unsaved,
		};
	}

	public sealed class HospitalRadMeasureService
	{
		private readonly CrossDbContext _db;
		private readonly HospitalRadiologyService _rad;

		public HospitalRadMeasureService(CrossDbContext db, HospitalRadiologyService rad) { _db = db; _rad = rad; }

		/// The card: the applied report and its measurements, the reports kept and not applied, the age by the dates on the
		/// scan's day (an active pregnancy), and whether the block is already in the report. Not Ready before SQL-168.
		public async Task<HospitalRadMeasurePanel> PanelAsync(BusinessContext ctx, HospitalRadOrder o, string patientName, CancellationToken ct = default)
		{
			try
			{
				var reports = await _db.Set<HospitalRadMeasureReport>().AsNoTracking().Where(x => x.CompanyId == ctx.CompanyId && x.RadOrderId == o.ID)
					.OrderBy(x => x.ReceivedAt).ToListAsync(ct);
				var applied = reports.FirstOrDefault(x => x.Applied);
				var ms = applied == null ? new List<HospitalUsMeasureRead>() : (await _db.Set<HospitalRadMeasurement>().AsNoTracking()
					.Where(x => x.CompanyId == ctx.CompanyId && x.ReportId == applied.ID).ToListAsync(ct))
					.Select(x => new HospitalUsMeasureRead(x.Fetus, x.Measure, x.Value))
					.OrderBy(x => x.Fetus, StringComparer.Ordinal).ThenBy(x => HospitalRadMeasure.All.ToList().IndexOf(x.Measure)).ToList();
				int? byDates = null;
				if (applied != null)
				{
					var pg = await _db.Set<HospitalPregnancy>().AsNoTracking()
						.Where(x => x.CompanyId == ctx.CompanyId && x.PatientId == o.PatientId && x.Status == HospitalPregnancyStatus.Active && (x.Lmp != null || x.UltrasoundEdd != null))
						.OrderByDescending(x => x.ID).FirstOrDefaultAsync(ct);
					if (pg != null) byDates = HospitalAntenatalRules.GaDays(HospitalAntenatalRules.Edd(pg.Lmp, pg.UltrasoundEdd), applied.ReceivedAt.ToLocalTime());
				}
				bool inserted = applied != null && ((o.Findings ?? "").Contains(HospitalRadMeasureText.Header(applied.ID, true), StringComparison.Ordinal)
					|| (o.FindingsEn ?? "").Contains(HospitalRadMeasureText.Header(applied.ID, false), StringComparison.Ordinal));
				return new HospitalRadMeasurePanel(true, applied, ms, reports.Where(x => !x.Applied && x.Refusal != null).ToList(), byDates, inserted, patientName);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208)
			{
				return new HospitalRadMeasurePanel(false, null, Array.Empty<HospitalUsMeasureRead>(), Array.Empty<HospitalRadMeasureReport>(), null, false, patientName);
			}
		}

		/// Adds the applied report's measurements to the report's draft (Arabic and English findings), through the report's
		/// own save (its right, its locks). Refused when signed, cancelled, not being written, already there or too long.
		public async Task<HospitalResult> InsertAsync(BusinessContext ctx, int id, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			var o = await _db.HospitalRadOrders.AsNoTracking().FirstOrDefaultAsync(x => x.ID == id && x.CompanyId == ctx.CompanyId, ct);
			if (o == null) return HospitalResult.Fail("not_found");
			if (o.Status == HospitalRadStatus.Signed) return HospitalResult.Fail("This report is signed and locked");
			if (await _db.Set<HospitalInpatientOrder>().AsNoTracking().AnyAsync(x => x.CompanyId == ctx.CompanyId && x.RadOrderId == id && x.Status == HospitalInpatientOrderStatus.Cancelled, ct))
				return HospitalResult.Fail(HospitalRadMeasureText.Cancelled);
			if (o.Status != HospitalRadStatus.Reporting) return HospitalResult.Fail("End the scan before writing the report");
			var applied = await _db.Set<HospitalRadMeasureReport>().AsNoTracking().FirstOrDefaultAsync(x => x.CompanyId == ctx.CompanyId && x.RadOrderId == id && x.Applied, ct);
			if (applied == null) return HospitalResult.Fail(HospitalRadMeasureText.Nothing);
			var ms = (await _db.Set<HospitalRadMeasurement>().AsNoTracking().Where(x => x.CompanyId == ctx.CompanyId && x.ReportId == applied.ID).ToListAsync(ct))
				.Select(x => new HospitalUsMeasureRead(x.Fetus, x.Measure, x.Value))
				.OrderBy(x => x.Fetus, StringComparer.Ordinal).ThenBy(x => HospitalRadMeasure.All.ToList().IndexOf(x.Measure)).ToList();
			if (ms.Count == 0) return HospitalResult.Fail(HospitalRadMeasureText.Nothing);
			var day = applied.ReceivedAt.ToLocalTime();
			var (ar, whyAr) = HospitalRadMeasureText.Appended(o.Findings, HospitalRadMeasureText.Block(applied.ID, applied.CallingAe, day, ms, true), HospitalRadMeasureText.Header(applied.ID, true));
			var (en, whyEn) = HospitalRadMeasureText.Appended(o.FindingsEn, HospitalRadMeasureText.Block(applied.ID, applied.CallingAe, day, ms, false), HospitalRadMeasureText.Header(applied.ID, false));
			if ((whyAr ?? whyEn) is string why) return HospitalResult.Fail(why);
			return await _rad.SaveReportAsync(ctx, id, new HospitalRadReportInput
			{
				Findings = ar, FindingsEn = en, Impression = o.Impression, ImpressionEn = o.ImpressionEn, Category = o.ImpressionCategory,
			}, employeeId, nowUtc, ct);
		}
	}
}
