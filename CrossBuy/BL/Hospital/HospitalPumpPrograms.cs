using System.Globalization;
using System.Net;
using System.Text;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// SQL-141 — the pump link both ways (the device-linking evaluation's second gap, IHE PIV):
	//   · the nurse picks a pump that has reported from a patient's bed and one of that patient's intravenous orders, and
	//     confirms. Only a verified order goes: active, given by the vein, not "as needed", a verbal order only once the doctor
	//     signed it, and its rate WRITTEN BY THE DOCTOR in the dose ("80 mL/h"). The nurse types no rate and no dose: what
	//     goes to the pump is the order as written;
	//   · the programme goes to the pump as HL7 v2 RGV^O15 (IHE PCD-03): the drug and the volume in RXG, the rate in RXG
	//     and in an OBX by its IEEE 11073 name, MSH-15/16 AL as the profile asks;
	//   · the pump's acknowledgement decides: AA taken (Accepted), AE/AR refused with its reason (Rejected), nothing or no
	//     connection (Failed). A simulated pump answers itself; a real one is reached through the gateway its interface names;
	//   · the pump's next reading is compared with the programme: the same drug and rate (Verified) or not (Mismatch);
	//   · the pump is never started from here: the nurse checks the programme on the pump and starts it there.
	// ==========================================================================================
	public sealed class HospitalPumpProgramInput
	{
		public string? Device { get; set; }
		public int OrderId { get; set; }
	}
	public sealed record HospitalPumpChoice(string Device, int AdmissionId, int PatientId, string? Bed, string Patient, string? PatientEn, string Mrn, string? Drug, decimal? RateMlH, DateTime At);
	/// An intravenous order of the patient, its rate as the doctor wrote it, and why it cannot go to a pump (null: it can).
	/// FromText (SQL-148): the rate was read from the order's text - an order written before infusions carried their rate as numbers.
	public sealed record HospitalPumpOrderChoice(int Id, string Drug, string Dose, decimal? RateMlH, string? Why, bool FromText = false, decimal? VtbiMl = null, string? DoseRate = null);
	public sealed record HospitalPumpProgramRow(HospitalPumpProgram Program, string? Patient, string? PatientEn, string? Mrn, string? SentBy, string? DoseRate = null);
	/// Mismatches: every programme the pump's reading contradicted, shown above the list until none is left.
	public sealed record HospitalPumpProgramPage(bool Ready, IReadOnlyList<HospitalPumpProgramRow> Rows, int Total, int Mismatches);

	public static class HospitalPumpProgramRules
	{
		public const string NoTables = "The pump programmes table is not created yet (hospital_pump_programs.sql).";
		public const string ChoosePump = "Choose the pump";
		public const string ChooseOrder = "Choose the medication order";
		public const string NoRate = "The order has no infusion rate: the doctor writes it as a continuous infusion, with its rate and unit";
		public const string RateRule = "The order's rate is above 0 and at most 999 mL/h";
		public const string NotSigned = "A verbal order goes to a pump only after the doctor signs it";
		public const string AsNeeded = "An as-needed order does not go to a pump";
		public const string PumpGone = "This pump has not reported from a patient's bed in the last 24 hours";
		public const string OrderGone = "The order is not an active intravenous order of this patient";
		public const string Waiting = "A programme sent to this pump is still waiting for its reading: wait {0} minutes or check the pump";
		public const string NoGateway = "No pump gateway is set: set where the programmes go in Interfaces";
		public const string NoAnswer = "The pump did not answer";
		public const string GatewayRule = "Write the gateway as host:port, for example 10.0.0.5:2575";
		public const string NotPumpInterface = "A gateway is set only for a real pumps and ventilators interface";
		/// p144: the gateway is on the hospital's own network, as a dialled device link is (HospitalMllp.DialAllowed without AllowPublic).
		public const string PrivateGateway = "The pump gateway must be on the hospital's own network: write a private address (10.x, 172.16-31.x, 192.168.x) or a name that resolves to one";
		public const string GatewayNoAddress = "The pump gateway's name has no address: check it in Interfaces";
		/// How long a programme waits for the pump's reading before another may be sent to the same pump.
		public const int WaitMinutes = 15;
		/// A pump that has not reported in this long is not offered.
		public static readonly TimeSpan Seen = TimeSpan.FromHours(24);
		/// The simulated pump's drug library refuses a rate above this.
		public const decimal SimulatedLimit = 500m;

		public static string? Refusal(string? device, int orderId) =>
			string.IsNullOrWhiteSpace(device) ? ChoosePump : orderId <= 0 ? ChooseOrder : null;

		private static readonly System.Text.RegularExpressions.Regex RateText = new(
			@"(\d+(?:[.,]\d+)?)\s*(?:ml|mL|millilitres?|milliliters?|مل|ملل)\s*(?:/|per|في|بال|لكل)\s*(?:h|hr|hrs|hour|hours|ساعة|ساعه|س)(?![\p{L}\p{N}])",
			System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

		/// The rate the doctor wrote in the dose, in mL/h ("80 mL/h", "12.5 ml/hr", "٨٠ مل/ساعة"), or null when none is written.
		/// SQL-148: only the FALLBACK for an order written before infusions carried their rate as numbers (HospitalIvRateRules.PumpRate).
		public static decimal? RateOf(string? dose)
		{
			var m = RateText.Match(HospitalDrugSafetyRules.NormalizeDigits(dose));
			return m.Success ? decimal.Parse(m.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture) : null;
		}

		/// Why this order cannot go to a pump (null: it can): it must be active, intravenous, scheduled (not as needed), signed by the
		/// doctor when it was verbal, and carry its rate within what a pump runs.
		public static string? OrderRefusal(HospitalMedOrder o)
		{
			if (o.Status != HospitalMedOrderStatus.Active || o.StoppedAt != null || o.Route != HospitalMedRoute.Intravenous) return OrderGone;
			if (o.AsNeeded) return AsNeeded;
			if (o.OrderMode != null && o.SignedAt == null) return NotSigned;
			return HospitalIvRateRules.PumpRate(o).Rate is not decimal r ? NoRate : r <= 0 || r > 999 ? RateRule : null;
		}

		/// The gateway a programme may go to: only one of the same company, of an active real pumps-and-ventilators
		/// interface of that company (never a default host).
		public static HospitalPumpGateway? GatewayFor(int companyId, HospitalInterface? i, HospitalPumpGateway? g) =>
			i != null && g != null && i.CompanyId == companyId && g.CompanyId == companyId && g.InterfaceId == i.ID && i.IsActive && !i.IsSimulated
				&& i.Kind == HospitalInterfaceKind.TherapyDevices && !string.IsNullOrWhiteSpace(g.Host) && g.Port is >= 1 and <= 65535 ? g : null;

		static string Ts(DateTime utc) => utc.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + "+0000";
		static string N(decimal v) => v.ToString("0.##", CultureInfo.InvariantCulture);

		/// The programme as IHE PCD-03 writes it: RGV^O15 with the order (ORC), what to give (RXG: the drug, the volume to be
		/// infused in mL, the rate in mL/h) and the same rate and volume as OBX by their IEEE 11073 names, addressed to the pump.
		public static string Build(string control, string device, string mrn, string? bed, int orderId, string drug, string? dose, decimal rate, decimal? vtbi, DateTime nowUtc)
		{
			string e(string? s) => HospitalHl7Out.Esc(s);
			var rxg = new string[17];
			rxg[0] = "RXG"; rxg[1] = "1"; rxg[4] = "^" + e(drug) + (string.IsNullOrEmpty(dose) ? "" : " " + e(dose)) + "^HOSP";
			rxg[5] = vtbi is decimal v ? N(v) : ""; rxg[7] = "mL^mL^UCUM"; rxg[15] = N(rate); rxg[16] = "mL/h^mL/h^UCUM";
			var sb = new StringBuilder();
			sb.Append($"MSH|^~\\&|CROSSBUSINESS|HOSPITAL|{e(device)}|PUMP|{Ts(nowUtc)}||RGV^O15^RGV_O15|{e(control)}|P|2.6|||AL|AL|||||IHE_PCD_RGV_O15^IHE PCD^1.3.6.1.4.1.19376.1.6.1.3.1^ISO\r");
			sb.Append($"PID|||{e(mrn)}^^^HOSP\r");
			sb.Append($"PV1||I|{(bed == null ? "" : "^^" + e(bed))}\r");
			sb.Append($"ORC|RE|{orderId}^HOSPITAL\r");
			sb.Append(string.Join("|", rxg.Select(x => x ?? ""))).Append('\r');
			sb.Append($"OBX|1|NM|157784^MDC_FLOW_FLUID_PUMP^MDC|1.1.1.1|{N(rate)}|265266^MDC_DIM_MILLI_L_PER_HR^MDC|||||F||||||{e(device)}\r");
			if (vtbi is decimal t) sb.Append($"OBX|2|NM|157872^MDC_VOL_FLUID_TBI^MDC|1.1.1.2|{N(t)}|263762^MDC_DIM_MILLI_L^MDC|||||F||||||{e(device)}\r");
			return sb.ToString();
		}

		/// What the pump answered: its MSA-1 code and MSA-3 text (null when the reply is not an acknowledgement).
		public static (string? Code, string? Text) Answer(string? reply)
		{
			if (string.IsNullOrWhiteSpace(reply)) return (null, null);
			foreach (var seg in reply.Trim('\v', '\u001c', '\r', '\n').Split('\r', '\n'))
				if (seg.StartsWith("MSA|", StringComparison.Ordinal))
				{
					var f = seg.Split('|');
					return (f.Length > 1 ? f[1] : null, f.Length > 3 && f[3].Length > 0 ? f[3] : null);
				}
			return (null, null);
		}

		/// The programme's fate from the answer.
		public static string Status(string? code) => code switch { "AA" or "CA" => HospitalPumpProgramStatus.Accepted, null => HospitalPumpProgramStatus.Failed, _ => HospitalPumpProgramStatus.Rejected };

		/// What the nurse is told, from the status the pump's answer gave, read BEFORE the simulated pump's reading is filed:
		/// that reading can already turn a taken programme into a verified one on the same tracked row, and a taken programme
		/// must never be reported as a pump that could not be reached.
		public static HospitalResult Outcome(string status, int id, string? text, string? code, string? detail) => status switch
		{
			HospitalPumpProgramStatus.Accepted or HospitalPumpProgramStatus.Verified => HospitalResult.Success(id),
			HospitalPumpProgramStatus.Rejected => HospitalResult.Fail("The pump refused the programme: {0}", text ?? code ?? "?"),
			_ => HospitalResult.Fail("The pump could not be reached: {0}", detail ?? NoAnswer),
		};

		static string Letters(string? s) => new string((s ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

		/// Whether the pump's reading shows the programme: the drug named in either (letters and digits only, case ignored)
		/// and the rate within 0.05 mL/h. The reason when not, as a key and its values.
		public static string? Mismatch(string programmeDrug, decimal programmeRate, string? readDrug, decimal? readRate)
		{
			if (readRate is not decimal r) return "The pump did not report its rate";
			if (Math.Abs(r - programmeRate) > 0.05m) return "The pump runs at {0} mL/h, the programme says {1} mL/h\t" + N(r) + "\t" + N(programmeRate);
			var a = Letters(programmeDrug); var b = Letters(readDrug);
			if (b.Length == 0) return "The pump did not report the drug";
			string first = Letters((programmeDrug ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault());
			if (!(b.Contains(a) || a.Contains(b) || (first.Length >= 4 && b.Contains(first)))) return "The pump shows {0}, the programme says {1}\t" + readDrug + "\t" + programmeDrug;
			return null;
		}

		/// p144: a gateway written as an address is refused when saved if it is not a private one; a name is checked at each send.
		public static string? AddressRefusal(string host) =>
			IPAddress.TryParse(host.Trim(), out var a) && !HospitalMllp.DialAllowed(a, false) ? PrivateGateway : null;

		/// p144: the address a programme is sent to: the first private one the gateway resolves to (the send connects to that
		/// address, not the name again), or why nothing is sent.
		public static (IPAddress? To, string? Why) Pick(IReadOnlyList<IPAddress> found)
		{
			if (found.Count == 0) return (null, GatewayNoAddress);
			var a = found.FirstOrDefault(x => HospitalMllp.DialAllowed(x, false));
			return a == null ? (null, PrivateGateway) : (a, null);
		}

		/// "host:port" → its parts, or null when it is not one (an empty text clears the gateway).
		public static (string Host, int Port)? Gateway(string? text)
		{
			var t = (text ?? "").Trim();
			int i = t.LastIndexOf(':');
			if (i <= 0 || i == t.Length - 1 || t.Length > 205) return null;
			string host = t[..i].Trim();
			if (!int.TryParse(t[(i + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int port) || port < 1 || port > 65535) return null;
			if (host.Length == 0 || host.Length > 200 || host.Any(c => char.IsWhiteSpace(c) || c is '/' or '\\' or '|')) return null;
			return (host, port);
		}
	}

	public sealed class HospitalPumpProgramService
	{
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		private readonly IServiceProvider _sp;
		public HospitalPumpProgramService(CrossDbContext db, IHospitalAccessService access, IServiceProvider sp) { _db = db; _access = access; _sp = sp; }

		/// The answer of a real pump's gateway to a framed message (tests set it; null: TCP).
		public Func<string, int, byte[], CancellationToken, Task<string>>? Transport { get; set; }

		private IQueryable<HospitalPumpProgram> Programs(BusinessContext ctx) => _db.Set<HospitalPumpProgram>().Where(x => x.CompanyId == ctx.CompanyId);
		private static bool Missing(Microsoft.Data.SqlClient.SqlException e) => e.Number is 207 or 208;
		private static string? Clip(string? s, int n) => s == null ? null : s.Length > n ? s[..n] : s;

		/// The pumps that reported from a patient's bed in the last 24 hours, the newest reading of each.
		public async Task<IReadOnlyList<HospitalPumpChoice>> PumpsAsync(BusinessContext ctx, DateTime nowUtc, CancellationToken ct = default)
		{
			var since = nowUtc - HospitalPumpProgramRules.Seen;
			var rows = await (from r in _db.Set<HospitalTherapyReading>().AsNoTracking()
							  join p in _db.HospitalPatients.AsNoTracking() on r.PatientId equals p.ID
							  join a in _db.HospitalAdmissions.AsNoTracking() on r.AdmissionId equals a.ID
							  where r.CompanyId == ctx.CompanyId && r.DeviceKind == HospitalTherapyDeviceKind.Pump && r.Status == HospitalTherapyReadingStatus.Shown
									&& r.ReceivedAt >= since && a.Status == HospitalAdmissionStatus.Active
							  orderby r.ReceivedAt descending, r.ID descending
							  select new { r.Device, AdmissionId = a.ID, PatientId = p.ID, r.BedCode, p.Name, p.NameEn, p.Mrn, r.Drug, r.RateMlH, r.ReceivedAt }).Take(500).ToListAsync(ct);
			// the pump picker is a staff board: a restricted file keeps its bed and number (the programme sent to the pump stays whole)
			var mask = await HospitalNameMask.ForAsync(_db, _access, ctx, ct);
			return rows.GroupBy(x => x.Device).Select(g => g.First())
				.Select(x => new HospitalPumpChoice(x.Device, x.AdmissionId, x.PatientId, x.BedCode, mask.Name(x.PatientId, x.Name), x.NameEn == null ? null : mask.NameEn(x.PatientId, x.NameEn), x.Mrn, x.Drug, x.RateMlH, x.ReceivedAt)).ToList();
		}

		/// The admission's active intravenous orders, each with the rate the doctor wrote and why it cannot go to a pump.
		public async Task<IReadOnlyList<HospitalPumpOrderChoice>> OrdersAsync(BusinessContext ctx, int admissionId, CancellationToken ct = default) =>
			(await _db.Set<HospitalMedOrder>().AsNoTracking()
				.Where(o => o.CompanyId == ctx.CompanyId && o.AdmissionId == admissionId && o.Status == HospitalMedOrderStatus.Active && o.Route == HospitalMedRoute.Intravenous)
				.OrderBy(o => o.Drug).ToListAsync(ct))
				.Select(o => { var (rate, fromText) = HospitalIvRateRules.PumpRate(o); return new HospitalPumpOrderChoice(o.ID, o.Drug, o.Dose, rate, HospitalPumpProgramRules.OrderRefusal(o), fromText && rate != null, o.VtbiMl, HospitalIvRateRules.DoseRate(o)); }).ToList();

		public async Task<HospitalPumpProgramPage> ListAsync(BusinessContext ctx, string? q, string? status, int page, int size, CancellationToken ct = default)
		{
			try
			{
				var query = from x in Programs(ctx).AsNoTracking()
							join p0 in _db.HospitalPatients.AsNoTracking() on x.PatientId equals p0.ID into pp
							from p in pp.DefaultIfEmpty()
							select new { x, p };
				// the programme card: a restricted file keeps its bed and number, found by its exact MRN, device, drug or bed
				var mask = await HospitalNameMask.ForAsync(_db, _access, ctx, ct);
				var hidden = mask.Hidden;
				if (!string.IsNullOrWhiteSpace(status)) query = query.Where(r => r.x.Status == status);
				if (!string.IsNullOrWhiteSpace(q))
				{
					var t = q.Trim();
					query = query.Where(r => r.x.Device.Contains(t) || r.x.Drug.Contains(t) || (r.x.BedCode != null && r.x.BedCode.Contains(t))
						|| (r.p != null && (hidden.Contains(r.p.ID) ? r.p.Mrn == t : r.p.Name.Contains(t) || r.p.NameEn.Contains(t) || r.p.Mrn.Contains(t))));
				}
				int total = await query.CountAsync(ct);
				int mismatches = await Programs(ctx).CountAsync(x => x.Status == HospitalPumpProgramStatus.Mismatch, ct);
				page = Math.Max(1, page);
				var rows = await query.OrderByDescending(r => r.x.SentAt).ThenByDescending(r => r.x.ID).Skip((page - 1) * size).Take(size).ToListAsync(ct);
				var eids = rows.Select(r => r.x.SentByEmployeeId).OfType<int>().Distinct().ToList();
				var people = await _db.Employee.AsNoTracking().Where(e => eids.Contains(e.ID) && e.EmpCompanyID == ctx.CompanyId)
					.Select(e => new { e.ID, e.FullName, e.FullNameEn }).ToDictionaryAsync(e => e.ID, e => DisplayName.Of(e.FullName ?? "", e.FullNameEn), ct);
				// SQL-148: the dose rate the doctor wrote ("2 mg/h"), read from each programme's order
				var oids = rows.Select(r => r.x.OrderId).Distinct().ToList();
				var doseRates = (await _db.Set<HospitalMedOrder>().AsNoTracking().Where(o => oids.Contains(o.ID) && o.CompanyId == ctx.CompanyId).ToListAsync(ct))
					.ToDictionary(o => o.ID, HospitalIvRateRules.DoseRate);
				return new(true, rows.Select(r => new HospitalPumpProgramRow(r.x, r.p?.Name == null ? null : mask.Name(r.p.ID, r.p.Name), r.p?.NameEn == null ? null : mask.NameEn(r.p.ID, r.p.NameEn), r.p?.Mrn,
					r.x.SentByEmployeeId is int sb && people.TryGetValue(sb, out var n) ? n : null, doseRates.GetValueOrDefault(r.x.OrderId))).ToList(), total, mismatches);
			}
			catch (Microsoft.Data.SqlClient.SqlException e) when (Missing(e)) { _db.ChangeTracker.Clear(); return new(false, Array.Empty<HospitalPumpProgramRow>(), 0, 0); }
		}

		/// The gateways of this company's pump interfaces, by interface.
		public async Task<IReadOnlyDictionary<int, string>> GatewaysAsync(BusinessContext ctx, CancellationToken ct = default)
		{
			try
			{
				return await _db.Set<HospitalPumpGateway>().AsNoTracking().Where(g => g.CompanyId == ctx.CompanyId)
					.ToDictionaryAsync(g => g.InterfaceId, g => g.Host + ":" + g.Port.ToString(CultureInfo.InvariantCulture), ct);
			}
			catch (Microsoft.Data.SqlClient.SqlException e) when (Missing(e)) { _db.ChangeTracker.Clear(); return new Dictionary<int, string>(); }
		}

		/// Where a real pump interface's programmes go; an empty text clears it. `manage`.
		public async Task<HospitalResult> SaveGatewayAsync(BusinessContext ctx, int interfaceId, string? text, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Manage, null, ct)) return HospitalResult.Fail("forbidden");
			var i = await _db.Set<HospitalInterface>().AsNoTracking().FirstOrDefaultAsync(x => x.ID == interfaceId && x.CompanyId == ctx.CompanyId, ct);
			if (i == null) return HospitalResult.Fail("not_found");
			if (i.Kind != HospitalInterfaceKind.TherapyDevices || i.IsSimulated) return HospitalResult.Fail(HospitalPumpProgramRules.NotPumpInterface);
			var clear = string.IsNullOrWhiteSpace(text);
			var g = clear ? null : HospitalPumpProgramRules.Gateway(text);
			if (!clear && g == null) return HospitalResult.Fail(HospitalPumpProgramRules.GatewayRule);
			if (!clear && HospitalPumpProgramRules.AddressRefusal(g!.Value.Host) is string bad) return HospitalResult.Fail(bad);   // p144
			try
			{
				var row = await _db.Set<HospitalPumpGateway>().FirstOrDefaultAsync(x => x.InterfaceId == interfaceId && x.CompanyId == ctx.CompanyId, ct);
				if (clear) { if (row != null) _db.Remove(row); }
				else
				{
					if (row == null) { row = new HospitalPumpGateway { InterfaceId = interfaceId, CompanyId = ctx.CompanyId }; _db.Add(row); }
					row.Host = g!.Value.Host; row.Port = g.Value.Port; row.UpdatedAt = nowUtc; row.UpdatedByEmployeeId = employeeId;
				}
				await _db.SaveChangesAsync(ct);
				return HospitalResult.Success(interfaceId);
			}
			catch (Microsoft.Data.SqlClient.SqlException e) when (Missing(e)) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalPumpProgramRules.NoTables); }
		}

		/// Sends one programme to a pump and keeps what it answered. `admit` (the ward's nursing work).
		public async Task<HospitalResult> SendAsync(BusinessContext ctx, HospitalPumpProgramInput input, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Admit, null, ct)) return HospitalResult.Fail("forbidden");
			var why = HospitalPumpProgramRules.Refusal(input.Device, input.OrderId);
			if (why != null) return HospitalResult.Fail(why);
			string device = input.Device!.Trim();
			try
			{
				var pump = (await PumpsAsync(ctx, nowUtc, ct)).FirstOrDefault(p => p.Device == device);
				if (pump == null) return HospitalResult.Fail(HospitalPumpProgramRules.PumpGone);
				var order = await _db.Set<HospitalMedOrder>().AsNoTracking().FirstOrDefaultAsync(o => o.ID == input.OrderId && o.CompanyId == ctx.CompanyId && o.AdmissionId == pump.AdmissionId, ct);
				if (order == null) return HospitalResult.Fail(HospitalPumpProgramRules.OrderGone);
				if (HospitalPumpProgramRules.OrderRefusal(order) is string notVerified) return HospitalResult.Fail(notVerified);
				decimal rate = HospitalIvRateRules.PumpRate(order).Rate!.Value;   // SQL-148: the order's rate as numbers; the text only for an older order
				decimal? vtbi = order.VtbiMl;   // none named: the pump runs the rate until the nurse stops it
				var waitFrom = nowUtc.AddMinutes(-HospitalPumpProgramRules.WaitMinutes);
				var pending = await Programs(ctx).AsNoTracking().Where(x => x.Device == device && x.Status == HospitalPumpProgramStatus.Accepted && x.SentAt > waitFrom)
					.OrderByDescending(x => x.SentAt).Select(x => (DateTime?)x.SentAt).FirstOrDefaultAsync(ct);
				if (pending is DateTime ps)
					return HospitalResult.Fail(HospitalPumpProgramRules.Waiting, Math.Max(1, (int)Math.Ceiling((ps.AddMinutes(HospitalPumpProgramRules.WaitMinutes) - nowUtc).TotalMinutes)));

				bool simulated = HospitalDeviceSimulatorRules.IsSimulated(device);
				var ifaces = _db.Set<HospitalInterface>().AsNoTracking().Where(i => i.CompanyId == ctx.CompanyId && i.IsActive && i.Kind == HospitalInterfaceKind.TherapyDevices && i.IsSimulated == simulated);
				HospitalInterface? iface; HospitalPumpGateway? gw = null;
				if (simulated) iface = await ifaces.OrderBy(i => i.ID).FirstOrDefaultAsync(ct);
				else
				{
					var hit = await (from i in ifaces join g in _db.Set<HospitalPumpGateway>().AsNoTracking() on i.ID equals g.InterfaceId
									 where g.CompanyId == ctx.CompanyId orderby i.ID select new { i, g }).FirstOrDefaultAsync(ct);
					gw = HospitalPumpProgramRules.GatewayFor(ctx.CompanyId, hit?.i, hit?.g);
					iface = gw == null ? null : hit!.i;
				}
				if (iface == null) return HospitalResult.Fail(HospitalPumpProgramRules.NoGateway);

				string to = "";
				if (!simulated)
				{
					// p144: nothing is sent unless the gateway resolves to a private address; the send goes to that address
					IPAddress[] found;
					try { found = await Dns.GetHostAddressesAsync(gw!.Host.Trim(), ct); }
					catch (System.Net.Sockets.SocketException) { found = Array.Empty<IPAddress>(); }
					var (addr, noSend) = HospitalPumpProgramRules.Pick(found);
					if (addr == null) return HospitalResult.Fail(noSend!);
					to = addr.ToString();
				}

				string control = "PRG" + nowUtc.ToString("yyMMddHHmmss", CultureInfo.InvariantCulture) + Random.Shared.Next(0x1000, 0xFFFF).ToString("X4", CultureInfo.InvariantCulture);
				string raw = HospitalPumpProgramRules.Build(control, device, pump.Mrn, pump.Bed, order.ID, order.Drug, order.Dose, rate, vtbi, nowUtc);
				string? reply, failed = null;
				try
				{
					reply = simulated ? HospitalDeviceSimulatorRules.PumpAnswer(raw, rate, nowUtc)
						: Transport != null ? await Transport(to, gw!.Port, HospitalHl7Out.Frame(raw), ct)
						: await HospitalOutboundService.TcpAsync(to, gw!.Port, HospitalHl7Out.Frame(raw), ct);
				}
				catch (Exception ex) when (ex is System.Net.Sockets.SocketException or IOException or TimeoutException or OperationCanceledException && !ct.IsCancellationRequested)
				{ reply = null; failed = ex.Message; }
				var (code, text) = HospitalPumpProgramRules.Answer(reply);
				var row = new HospitalPumpProgram
				{
					CompanyId = ctx.CompanyId, InterfaceId = iface.ID, Device = device, AdmissionId = pump.AdmissionId, PatientId = pump.PatientId, OrderId = order.ID,
					BedCode = Clip(pump.Bed, 30), Drug = Clip(order.Drug, 200)!, Dose = Clip(order.Dose, 60), RateMlH = rate, VtbiMl = vtbi,
					Status = HospitalPumpProgramRules.Status(code), MessageId = control, Raw = raw, AckCode = Clip(code, 4),
					Detail = Clip(code == null ? (failed ?? HospitalPumpProgramRules.NoAnswer) : code is "AA" or "CA" ? null : text, 500),
					SentAt = nowUtc, SentByEmployeeId = employeeId,
				};
				_db.Add(row);
				await _db.SaveChangesAsync(ct);
				var told = HospitalPumpProgramRules.Outcome(row.Status, row.ID, text, code, row.Detail);
				if (row.Status == HospitalPumpProgramStatus.Accepted && simulated)
				{
					// the simulated pump, once the nurse has checked and started it at the bed, reports what it runs
					var sim = ActivatorUtilities.CreateInstance<HospitalDeviceSimulator>(_sp);
					await sim.PumpRunsAsync(iface, pump.Mrn, pump.Bed, order.Drug + (string.IsNullOrEmpty(order.Dose) ? "" : " " + order.Dose), rate, vtbi, nowUtc, ct);
				}
				return told;
			}
			catch (Microsoft.Data.SqlClient.SqlException e) when (Missing(e)) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalPumpProgramRules.NoTables); }
		}

		/// After a pump's reading is kept: the newest programme of that pump still waiting is compared with the newest
		/// reading the pump sent after it. Nothing to do when none waits (or the table is not created).
		public async Task VerifyAsync(BusinessContext ctx, string device, DateTime nowUtc, CancellationToken ct = default)
		{
			try
			{
				var p = await Programs(ctx).Where(x => x.Device == device && x.Status == HospitalPumpProgramStatus.Accepted).OrderByDescending(x => x.SentAt).FirstOrDefaultAsync(ct);
				if (p == null) return;
				var r = await _db.Set<HospitalTherapyReading>().AsNoTracking()
					.Where(x => x.CompanyId == ctx.CompanyId && x.Device == device && x.DeviceKind == HospitalTherapyDeviceKind.Pump && x.Status == HospitalTherapyReadingStatus.Shown
						&& x.AdmissionId == p.AdmissionId && x.ReceivedAt >= p.SentAt)
					.OrderByDescending(x => x.ReceivedAt).ThenByDescending(x => x.ID).FirstOrDefaultAsync(ct);
				if (r == null) return;
				var why = HospitalPumpProgramRules.Mismatch(p.Drug, p.RateMlH, r.Drug, r.RateMlH);
				p.Status = why == null ? HospitalPumpProgramStatus.Verified : HospitalPumpProgramStatus.Mismatch;
				p.Detail = Clip(why, 500); p.ReadingId = r.ID; p.CheckedAt = nowUtc;
				await _db.SaveChangesAsync(ct);
			}
			catch (Microsoft.Data.SqlClient.SqlException e) when (Missing(e)) { _db.ChangeTracker.Clear(); }
		}
	}
}
