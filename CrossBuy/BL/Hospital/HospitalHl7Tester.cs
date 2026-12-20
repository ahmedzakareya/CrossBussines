using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	/// One OBX line as an import would file it: the field it fills and the value, or why it is not taken.
	public sealed record HospitalObxReading(string? Field, decimal? Number, string? Problem);

	public sealed class HospitalHl7TestInput { public string? Raw { get; set; } }

	public static class HospitalObxProblem
	{
		public const string NotRecognised = "Not recognised";
		public const string OutOfRange = "Outside the device's range";
		public const string NotFinal = "Not a final result";
		public const string UnitDiffers = "The unit differs from the test's";
	}

	/// A pasted line as read: the field it would fill (a reading code for nerve and ECG, the test's own name for a lab
	/// analyser) or the reason it would be passed over.
	public sealed record HospitalHl7TestLine(int No, string Code, string Text, string Value, string? Units, string Status, string? Field, string? FieldName, string? Problem);

	/// The whole message as read, nothing saved: who sent it, the test it names and whether that test can take it.
	public sealed record HospitalHl7Test(string? Refusal, string? Device, string? MessageId, string? OrderNo, string? OrderRefusal, IReadOnlyList<HospitalHl7TestLine> Lines)
	{
		public int Read => Lines.Count(l => l.Problem == null);
		public int NotRead => Lines.Count(l => l.Problem != null);
	}

	/// HOSPITAL device linking — the interface screen's message tester. The clinic pastes a device's real message and sees
	/// how each OBX line would be read, through the same per-line rule the import uses, without anything saved.
	public static class HospitalHl7TesterRules
	{
		public const int MaxLength = 20000;

		public static bool Takes(string? kind) =>
			kind is HospitalInterfaceKind.NerveResults or HospitalInterfaceKind.CardioResults or HospitalInterfaceKind.LabResults;

		public static string? RawRefusal(string? raw) =>
			string.IsNullOrWhiteSpace(raw) ? "Paste the device's message" : raw.Length > MaxLength ? "The message is too long" : null;

		/// The lines of a nerve or ECG message, each read by its kind's own import rule.
		public static IReadOnlyList<HospitalHl7TestLine> Lines(string kind, IReadOnlyList<HospitalHl7Obx> results)
		{
			Func<HospitalHl7Obx, HospitalObxReading> read = kind == HospitalInterfaceKind.CardioResults ? HospitalEcgImportRules.Read : HospitalNerveRules.Read;
			return results.Select((o, i) => { var r = read(o); return new HospitalHl7TestLine(i + 1, o.Code, o.Text, o.Value, o.Units, o.Status, r.Field, null, r.Problem); }).ToList();
		}

		/// A lab analyser's line, as the lab import decides it: a final result, a known test (by the device's code map or
		/// the test's own code), and the same unit.
		public static string? LabProblem(HospitalHl7Obx o, HospitalLabAnalyte? a) =>
			!HospitalHl7.Files(o) ? HospitalObxProblem.NotFinal
			: a == null ? HospitalObxProblem.NotRecognised
			: !HospitalLabDeviceRules.SameUnit(o.Units, a.Unit) ? HospitalObxProblem.UnitDiffers
			: null;
	}

	public sealed class HospitalHl7TesterService
	{
		private readonly CrossDbContext _db;
		public HospitalHl7TesterService(CrossDbContext db) { _db = db; }

		/// Reads a pasted message for one of the company's interfaces. Read-only: no row is written, no study is touched.
		public async Task<HospitalHl7Test?> TestAsync(BusinessContext ctx, int interfaceId, string? raw, bool arabic, CancellationToken ct = default)
		{
			var itf = await _db.Set<HospitalInterface>().AsNoTracking().FirstOrDefaultAsync(x => x.ID == interfaceId && x.CompanyId == ctx.CompanyId, ct);
			if (itf == null) return null;
			if (!HospitalHl7TesterRules.Takes(itf.Kind)) return new("This interface does not receive results", null, null, null, null, Array.Empty<HospitalHl7TestLine>());
			if (HospitalHl7TesterRules.RawRefusal(raw) is string empty) return new(empty, null, null, null, null, Array.Empty<HospitalHl7TestLine>());
			var (msg, why) = HospitalHl7.ParseOru(raw);
			if (msg == null) return new(why, null, null, null, null, Array.Empty<HospitalHl7TestLine>());
			int co = ctx.CompanyId;
			var nos = new[] { msg.Placer, msg.Filler }.Where(x => !string.IsNullOrEmpty(x)).Select(x => x!).ToList();
			string? orderNo = msg.Placer ?? msg.Filler;

			if (itf.Kind == HospitalInterfaceKind.NerveResults)
			{
				var s = await _db.Set<HospitalNerveStudy>().AsNoTracking().Where(x => x.CompanyId == co && nos.Contains(x.StudyNo)).Select(x => new { x.StudyNo, x.Status }).FirstOrDefaultAsync(ct);
				string? refuse = s == null ? "No nerve function test has this number" : s.Status != HospitalNerveStatus.Requested ? "This test is already reported" : null;
				return new(null, msg.Device, msg.MessageId, s?.StudyNo ?? orderNo, refuse, HospitalHl7TesterRules.Lines(itf.Kind, msg.Results));
			}
			if (itf.Kind == HospitalInterfaceKind.CardioResults)
			{
				var s = await _db.Set<HospitalCardioStudy>().AsNoTracking().Where(x => x.CompanyId == co && nos.Contains(x.StudyNo)).Select(x => new { x.StudyNo, x.Kind, x.Status }).FirstOrDefaultAsync(ct);
				string? refuse = s == null ? "No ECG study has this number" : s.Kind != HospitalCardioKind.Ecg ? "This study is not an ECG" : s.Status != HospitalCardioStatus.Requested ? "This study is already reported" : null;
				return new(null, msg.Device, msg.MessageId, s?.StudyNo ?? orderNo, refuse, HospitalHl7TesterRules.Lines(itf.Kind, msg.Results));
			}

			// a lab analyser: the order's own tests when the message names one, else every active test of the lab
			var order = await _db.HospitalLabOrders.AsNoTracking().Where(o => o.CompanyId == co && nos.Contains(o.AccessionNo)).Select(o => new { o.AccessionNo, o.Status, o.ServiceId }).FirstOrDefaultAsync(ct);
			string? lab = order == null ? "No order has this accession number"
				: order.Status == HospitalLabStatus.Verified ? "This result is verified and locked"
				: order.Status == HospitalLabStatus.Ordered ? "The specimen was never collected" : null;
			var analytes = await _db.HospitalLabAnalytes.AsNoTracking().Where(a => a.CompanyId == co && a.IsActive && (order == null || a.ServiceId == order.ServiceId)).ToListAsync(ct);
			string device = (msg.Device ?? "").Length <= 60 ? msg.Device ?? "" : msg.Device![..60];   // the import keys the code map on the device name clipped to 60
			var maps = await _db.Set<HospitalDeviceCodeMap>().AsNoTracking().Where(m => m.CompanyId == co && m.Device == device).ToListAsync(ct);
			var lines = msg.Results.Select((o, i) =>
			{
				var mapped = maps.FirstOrDefault(m => string.Equals(m.DeviceCode, o.Code, StringComparison.OrdinalIgnoreCase))?.AnalyteId;
				var a = analytes.FirstOrDefault(x => x.ID == mapped) ?? analytes.FirstOrDefault(x => string.Equals(x.Code, o.Code, StringComparison.OrdinalIgnoreCase));
				var problem = HospitalHl7TesterRules.LabProblem(o, a);
				return new HospitalHl7TestLine(i + 1, o.Code, o.Text, o.Value, o.Units, o.Status, a?.Code, a == null ? null : (arabic ? a.Name : a.NameEn), problem);
			}).ToList();
			return new(null, msg.Device, msg.MessageId, order?.AccessionNo ?? orderNo, lab, lines);
		}
	}
}
