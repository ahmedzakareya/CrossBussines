using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Hospital
{
	/// Phase 4c: a bedside monitor's live waveforms (the ECG leads, the oximeter's pleth, the respiration trace), sent as
	/// HL7 ORU^R01 whose results are number arrays (OBX-2 NA or MA), on the same channel as the monitor's vital signs
	/// (HTTPS .../vitals or a port opened for HL7). A waveform is not a set of readings for a nurse to accept: it is held
	/// in memory for a few seconds, for the screens that watch the patient live (the remote exam room on both sides),
	/// and never written to the record. The numbers in such a message (heart rate, SpO2, respiration) ride with the
	/// traces for display only; the monitor's periodic sets still arrive as their own messages and wait for the nurse.
	public sealed record HospitalWaveStrip(string Lead, int Hz, string Unit, float[] Samples);
	public sealed record HospitalWaveMessage(string Device, string Control, string? Mrn, string? Bed, IReadOnlyList<HospitalWaveStrip> Strips, int? HeartRate, int? SpO2, int? RespRate);
	public sealed record HospitalWaveChunk(long Seq, string Lead, int Hz, string Unit, float[] Samples);
	public sealed record HospitalWaveRead(long Seq, bool Live, string? Device, int? HeartRate, int? SpO2, int? RespRate, IReadOnlyList<HospitalWaveChunk> Chunks);

	public static class HospitalWaveRules
	{
		public const string EcgI = "ECG_I", EcgII = "ECG_II", EcgIII = "ECG_III", Pleth = "PLETH", Resp = "RESP";
		public static readonly IReadOnlyList<string> Leads = new[] { EcgII, EcgI, EcgIII, Pleth, Resp };
		public const int DefaultHz = 125, MinHz = 25, MaxHz = 1000, MaxSamples = 5000;
		public const double MaxSeconds = 10;

		public const string NoTraces = "The message holds no waveform this hospital reads";
		public const string BadSamples = "A waveform holds a value that is not a number";
		public const string Began = "A live waveform began";

		/// The lead a result line carries, by its IEEE 11073 code or name; null for a trace this hospital does not draw.
		public static string? Lead(string code, string text)
		{
			string t = text.ToUpperInvariant();
			if (code == "131329" || t.EndsWith("ECG_ELEC_POTL_I")) return EcgI;
			if (code == "131330" || t.EndsWith("ECG_ELEC_POTL_II")) return EcgII;
			if (code == "131389" || t.EndsWith("ECG_ELEC_POTL_III")) return EcgIII;
			if (code == "150452" || t.EndsWith("PULS_OXIM_PLETH")) return Pleth;
			if (code == "151780" || t.EndsWith("IMPED_TTHOR") || t.EndsWith("RESP_WAVE")) return Resp;
			return null;
		}

		static bool IsRate(string code, string text) => code == "67980" || text.ToUpperInvariant().EndsWith("ATTR_SAMP_RATE");

		static List<string> Segments(string raw) =>
			raw.Trim('\uFEFF', '\u000B', '\u001C').Replace("\r\n", "\r").Replace('\n', '\r').Split('\r', StringSplitOptions.RemoveEmptyEntries)
				.Select(s => s.TrimStart()).Where(s => s.Length > 0).ToList();

		/// A live-stream message: one result line at least is a number array (OBX-2 NA or MA).
		public static bool IsLive(string? raw)
		{
			if (string.IsNullOrWhiteSpace(raw)) return false;
			var segs = Segments(raw);
			var msh = segs.FirstOrDefault();
			if (msh == null || !msh.StartsWith("MSH") || msh.Length < 8) return false;
			char fs = msh[3];
			return segs.Skip(1).Select(s => s.Split(fs)).Any(f => f[0] == "OBX" && f.Length > 2 && f[2].Trim().ToUpperInvariant() is "NA" or "MA");
		}

		/// The traces, who they are about and the numbers that ride with them; or why it cannot be read.
		public static (HospitalWaveMessage? Message, string? Refusal) Parse(string? raw)
		{
			if (string.IsNullOrWhiteSpace(raw)) return (null, "The message is empty");
			var segs = Segments(raw);
			var msh = segs.FirstOrDefault();
			if (msh == null || !msh.StartsWith("MSH") || msh.Length < 8) return (null, "This is not an HL7 message (no MSH segment)");
			char fs = msh[3], cs = msh[4];
			var m = msh.Split(fs);
			string Msh(int n) => m.Length > n - 1 ? m[n - 1] : "";
			string Comp(string field, int n) { var c = field.Split(cs); return c.Length > n - 1 ? c[n - 1].Trim() : ""; }
			if (!(Comp(Msh(9), 1) + "^" + Comp(Msh(9), 2)).StartsWith("ORU^R01", StringComparison.OrdinalIgnoreCase)) return (null, "Only result messages (ORU^R01) are read");
			string device = Comp(Msh(3), 1), control = Msh(10).Trim();
			if (device.Length == 0) return (null, "The message names no sending device (MSH-3)");
			if (control.Length == 0) return (null, "The message has no control id (MSH-10)");

			string? mrn = null, bed = null;
			var strips = new List<(string Lead, int? Hz, string Unit, float[] Samples)>();
			var nums = new Dictionary<string, decimal>();
			foreach (var s in segs.Skip(1))
			{
				var f = s.Split(fs);
				string Fld(int n) => f.Length > n ? f[n] : "";
				switch (f[0])
				{
					case "PID": mrn ??= Comp(Fld(3), 1) is { Length: > 0 } x ? x : null; break;
					case "PV1": { var b = Comp(Fld(3), 3); bed ??= b.Length > 0 ? b : Comp(Fld(3), 1) is { Length: > 0 } y ? y : null; break; }
					case "OBX":
					{
						string type = Fld(2).Trim().ToUpperInvariant(), code = Comp(Fld(3), 1), text = Comp(Fld(3), 2);
						if (type is "NA" or "MA")
						{
							if (Lead(code, text) is not string lead || strips.Any(x => x.Lead == lead)) break;
							var parts = Fld(5).Split(cs, '~');
							if (parts.Length < 2 || parts.Length > MaxSamples) return (null, BadSamples);
							var samples = new float[parts.Length];
							for (int k = 0; k < parts.Length; k++)
								if (!float.TryParse(parts[k].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out samples[k]) || !float.IsFinite(samples[k])) return (null, BadSamples);
							strips.Add((lead, null, Comp(Fld(6), 1), samples));
						}
						else if (IsRate(code, text))
						{
							// the attribute follows its trace (IEEE 11073 / IHE PCD-01 order); in hertz, or per second
							if (strips.Count > 0 && strips[^1].Hz == null && decimal.TryParse(Fld(5).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var hz))
								strips[^1] = strips[^1] with { Hz = (int)Math.Round(hz, MidpointRounding.AwayFromZero) };
						}
						else if (type == "NM")
						{
							var (p, val, problem) = HospitalDeviceVitalRules.Read(new HospitalHl7Obx(code, text, Fld(5), Comp(Fld(6), 1) is { Length: > 0 } u ? u : null, Fld(11).Trim().ToUpperInvariant()));
							if (p != null && problem == null && !nums.ContainsKey(p)) nums[p] = val!.Value;
						}
						break;
					}
				}
			}
			var read = new List<HospitalWaveStrip>();
			foreach (var x in strips)
			{
				int hz = x.Hz ?? DefaultHz;
				if (hz < MinHz || hz > MaxHz || x.Samples.Length > hz * MaxSeconds) continue;   // a trace no monitor draws is left out
				read.Add(new HospitalWaveStrip(x.Lead, hz, x.Unit, x.Samples));
			}
			if (read.Count == 0) return (null, NoTraces);
			int? I(string k) => nums.TryGetValue(k, out var v) ? (int)Math.Round(v, MidpointRounding.AwayFromZero) : null;
			return (new HospitalWaveMessage(device, control, mrn, bed, read, I("HR") ?? I("PR"), I("SPO2"), I("RR")), null);
		}

		static string Ts(DateTime utc) => utc.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + "+0000";

		/// A demonstration monitor's traces for the span [fromUtc, fromUtc + seconds): ECG lead II (µV), the pleth and the
		/// respiration, drawn from the clock so that one span follows the last without a seam.
		public static string Simulated(string control, string mrn, string? bed, DateTime fromUtc, double seconds, int heartRate, int respRate, int spo2, int hz = DefaultHz)
		{
			int n = (int)Math.Round(seconds * hz);
			double t0 = (fromUtc - DateTime.UnixEpoch).TotalSeconds;
			string Row(Func<double, double> f, string fmt) => string.Join("^", Enumerable.Range(0, n).Select(k => f(t0 + (double)k / hz).ToString(fmt, CultureInfo.InvariantCulture)));
			var sb = new StringBuilder($"MSH|^~\\&|{HospitalDeviceSimulatorRules.Device(HospitalSimulatedKind.Monitor)}|SIMULATION|CROSSBUSINESS|HOSPITAL|{Ts(fromUtc)}||ORU^R01^ORU_R01|{control}|P|2.6\r");
			sb.Append($"PID|1||{mrn}^^^HOSP||SIMULATED^PATIENT\r");
			sb.Append($"PV1|1|I|{(bed == null ? "" : "^^" + bed)}\r");
			sb.Append($"OBR|1|||WAVE^Waveforms|||{Ts(fromUtc)}\r");
			sb.Append($"OBX|1|NA|131330^MDC_ECG_ELEC_POTL_II^MDC|1.1.1.1|{Row(t => Ecg(t, heartRate), "0")}|uV|||||F\r");
			sb.Append($"OBX|2|NM|67980^MDC_ATTR_SAMP_RATE^MDC|1.1.1.1.1|{hz}|/s|||||F\r");
			sb.Append($"OBX|3|NA|150452^MDC_PULS_OXIM_PLETH^MDC|1.1.2.1|{Row(t => PlethAt(t, heartRate), "0")}||||||F\r");
			sb.Append($"OBX|4|NM|67980^MDC_ATTR_SAMP_RATE^MDC|1.1.2.1.1|{hz}|/s|||||F\r");
			sb.Append($"OBX|5|NA|151780^MDC_IMPED_TTHOR^MDC|1.1.3.1|{Row(t => 500 * Math.Sin(2 * Math.PI * t * respRate / 60.0), "0")}|mOhm|||||F\r");
			sb.Append($"OBX|6|NM|67980^MDC_ATTR_SAMP_RATE^MDC|1.1.3.1.1|{hz}|/s|||||F\r");
			sb.Append($"OBX|7|NM|147842^MDC_ECG_HEART_RATE^MDC||{heartRate}|/min|||||F\r");
			sb.Append($"OBX|8|NM|150456^MDC_PULS_OXIM_SAT_O2^MDC||{spo2}|%|||||F\r");
			sb.Append($"OBX|9|NM|151562^MDC_RESP_RATE^MDC||{respRate}|/min|||||F\r");
			return sb.ToString();
		}

		static double G(double x, double mu, double sd, double a) => a * Math.Exp(-(x - mu) * (x - mu) / (2 * sd * sd));

		/// One beat of a normal sinus rhythm (P, QRS, T), in µV, at the given rate.
		public static double Ecg(double t, int heartRate)
		{
			double rr = 60.0 / heartRate, x = t % rr / rr;   // where in the beat, 0..1
			return G(x, 0.16, 0.025, 120) - G(x, 0.255, 0.008, 120) + G(x, 0.27, 0.009, 1100) - G(x, 0.29, 0.009, 260) + G(x, 0.55, 0.045, 280);
		}

		static double PlethAt(double t, int heartRate)
		{
			double rr = 60.0 / heartRate, x = (t - 0.2) % rr / rr; if (x < 0) x += 1;
			return 20 + G(x, 0.18, 0.08, 70) + G(x, 0.45, 0.07, 22);
		}
	}

	/// The last seconds of each patient's traces, in memory: the server holds them for the live screens and lets them go.
	/// One per process (the hospital runs one application instance); a restart starts it empty, as a monitor that
	/// reconnects would.
	public sealed class HospitalWaveHub
	{
		public static readonly HospitalWaveHub Shared = new();
		public static readonly TimeSpan Keep = TimeSpan.FromSeconds(12), LiveFor = TimeSpan.FromSeconds(8), Forget = TimeSpan.FromMinutes(5);
		public const int MaxChunks = 120, MaxPatients = 500;

		sealed class Patient
		{
			public long Seq; public DateTime LastUtc; public string? Device; public int? Hr, SpO2, Rr;
			public readonly List<(HospitalWaveChunk Chunk, DateTime AtUtc)> Chunks = new();
		}

		readonly ConcurrentDictionary<(int Company, int Patient), Patient> _patients = new();

		/// Adds a message's traces; true when it begins a stream (nothing live for this patient before it).
		public bool Push(int companyId, int patientId, HospitalWaveMessage m, DateTime nowUtc)
		{
			if (_patients.Count >= MaxPatients) foreach (var k in _patients.Where(x => nowUtc - x.Value.LastUtc > Forget).Select(x => x.Key).ToList()) _patients.TryRemove(k, out _);
			if (_patients.Count >= MaxPatients && !_patients.ContainsKey((companyId, patientId))) return false;
			var p = _patients.GetOrAdd((companyId, patientId), _ => new Patient());
			lock (p)
			{
				bool began = p.Seq == 0 || nowUtc - p.LastUtc > LiveFor;
				foreach (var s in m.Strips) p.Chunks.Add((new HospitalWaveChunk(++p.Seq, s.Lead, s.Hz, s.Unit, s.Samples), nowUtc));
				p.Chunks.RemoveAll(c => nowUtc - c.AtUtc > Keep);
				if (p.Chunks.Count > MaxChunks) p.Chunks.RemoveRange(0, p.Chunks.Count - MaxChunks);
				p.LastUtc = nowUtc; p.Device = m.Device;
				p.Hr = m.HeartRate ?? p.Hr; p.SpO2 = m.SpO2 ?? p.SpO2; p.Rr = m.RespRate ?? p.Rr;
				return began;
			}
		}

		/// What came after the reader's last sequence number (from the start: the last few seconds only).
		public HospitalWaveRead Read(int companyId, int patientId, long after, DateTime nowUtc)
		{
			if (!_patients.TryGetValue((companyId, patientId), out var p)) return new HospitalWaveRead(0, false, null, null, null, null, Array.Empty<HospitalWaveChunk>());
			lock (p)
			{
				bool live = nowUtc - p.LastUtc <= LiveFor;
				var since = after > p.Seq ? 0 : after;   // a restarted server numbers again from one
				var chunks = !live ? new List<HospitalWaveChunk>() : p.Chunks.Where(c => c.Chunk.Seq > since && (since > 0 || nowUtc - c.AtUtc <= TimeSpan.FromSeconds(3))).Select(c => c.Chunk).ToList();
				return new HospitalWaveRead(p.Seq, live, p.Device, live ? p.Hr : null, live ? p.SpO2 : null, live ? p.Rr : null, chunks);
			}
		}
	}

	public static class HospitalWaveInbound
	{
		/// A live-stream message from a monitor: placed on the patient the way its vital signs are (bed and file number,
		/// an active stay), its traces handed to the live screens; nothing is written to the record. The first message of
		/// a stream leaves one line in the interface's log; the rest do not (a monitor streams one message a second).
		public static async Task<string> ReceiveAsync(IServiceProvider sp, HospitalInterface i, BusinessContext ctx, string raw, CancellationToken ct, string channel)
		{
			string control = HospitalInterfaceRules.ControlId(raw) ?? "";
			var (r, began) = await PlaceAsync(sp, ctx, raw, DateTime.UtcNow, ct);
			if (!r.Ok) return await HospitalInterfaceInbound.LoggedAsync(sp, i, channel, control, "AR", r.Error, ct);
			if (began) return await HospitalInterfaceInbound.LoggedAsync(sp, i, channel, control, "AA", null, ct, HospitalWaveRules.Began);
			return HospitalInterfaceRules.Ack(control, "AA", null, DateTime.UtcNow);
		}

		public static async Task<(HospitalResult Result, bool Began)> PlaceAsync(IServiceProvider sp, BusinessContext ctx, string raw, DateTime nowUtc, CancellationToken ct, HospitalWaveHub? hub = null)
		{
			if (!await sp.GetRequiredService<IHospitalAccessService>().CanAsync(ctx, HospitalActions.Admit, null, ct)) return (HospitalResult.Fail("forbidden"), false);
			if (raw.Length > 400_000) return (HospitalResult.Fail("The message is too large"), false);
			var (m, why) = HospitalWaveRules.Parse(raw);
			if (m == null) return (HospitalResult.Fail(why!), false);
			var db = sp.GetRequiredService<CrossDbContext>();
			int co = ctx.CompanyId;
			int? bedAdm = null, mrnAdm = null; bool bedKnown = false, mrnKnown = false;
			if (m.Bed != null)
			{
				var bed = await db.HospitalBeds.AsNoTracking().Where(b => b.CompanyId == co && b.Code == m.Bed).Select(b => (int?)b.ID).FirstOrDefaultAsync(ct);
				bedKnown = bed != null;
				if (bed != null)
					bedAdm = await (from s in db.HospitalBedStays.AsNoTracking()
									join a in db.HospitalAdmissions.AsNoTracking() on s.AdmissionId equals a.ID
									where s.CompanyId == co && s.BedId == bed && s.EndedAt == null && a.Status == HospitalAdmissionStatus.Active
									select (int?)a.ID).FirstOrDefaultAsync(ct);
			}
			if (m.Mrn != null)
			{
				var pid = await db.HospitalPatients.AsNoTracking().Where(p => p.CompanyId == co && p.Mrn == m.Mrn).Select(p => (int?)p.ID).FirstOrDefaultAsync(ct);
				mrnKnown = pid != null;
				if (pid != null)
					mrnAdm = await db.HospitalAdmissions.AsNoTracking().Where(a => a.CompanyId == co && a.PatientId == pid && a.Status == HospitalAdmissionStatus.Active).Select(a => (int?)a.ID).FirstOrDefaultAsync(ct);
			}
			if (HospitalDeviceVitalRules.WhoRefusal(m.Bed, m.Mrn, bedAdm, bedKnown, mrnAdm, mrnKnown) is string who)
				return (HospitalResult.Fail(HospitalDeviceVitalRules.Pack(who, m.Bed ?? "", m.Mrn ?? "")), false);
			int adm = (bedAdm ?? mrnAdm)!.Value;
			int patient = await db.HospitalAdmissions.AsNoTracking().Where(a => a.ID == adm).Select(a => a.PatientId).FirstAsync(ct);
			return (HospitalResult.Success(patient), (hub ?? HospitalWaveHub.Shared).Push(co, patient, m, nowUtc));
		}
	}

	/// The exam room's demonstration monitor: two seconds of this patient's traces from the simulated monitor, through the
	/// real receive path (as a monitor that streams). The rates hold steady for a patient so the picture reads as one.
	public sealed class HospitalWaveSimulator
	{
		public const double Seconds = 2;
		private readonly CrossDbContext _db;
		private readonly IServiceProvider _sp;
		public HospitalWaveSimulator(CrossDbContext db, IServiceProvider sp) { _db = db; _sp = sp; }

		public async Task<HospitalResult> StreamAsync(int companyId, int patientId, DateTime nowUtc, CancellationToken ct = default)
		{
			var i = await _db.Set<HospitalInterface>().AsNoTracking().Where(x => x.CompanyId == companyId && x.IsActive && x.IsSimulated && x.Kind == HospitalInterfaceKind.VitalSigns)
				.OrderBy(x => x.ID).FirstOrDefaultAsync(ct);
			if (i == null) return HospitalResult.Fail(HospitalDeviceSimulator.NoDevice);
			var p = await _db.HospitalPatients.AsNoTracking().Where(x => x.CompanyId == companyId && x.ID == patientId).Select(x => new { x.Mrn }).FirstOrDefaultAsync(ct);
			if (p == null) return HospitalResult.Fail("not_found");
			var bed = await (from a in _db.HospitalAdmissions.AsNoTracking()
							 join s in _db.HospitalBedStays.AsNoTracking() on a.ID equals s.AdmissionId
							 join b in _db.HospitalBeds.AsNoTracking() on s.BedId equals b.ID
							 where a.CompanyId == companyId && a.PatientId == patientId && a.Status == HospitalAdmissionStatus.Active && s.EndedAt == null
							 select b.Code).FirstOrDefaultAsync(ct);
			if (bed == null) return HospitalResult.Fail(HospitalDeviceSimulator.NotAdmitted);
			var ictx = await _sp.GetRequiredService<IBusinessContextFactory>().ForEmployeeAsync(i.ActsAsEmployeeId, null, ct);
			if (ictx == null || ictx.CompanyId != companyId) return HospitalResult.Fail("forbidden");
			var (hr, rr, spo2) = Rates(patientId);
			var (from, seconds) = Span(_ends.TryGetValue((companyId, patientId), out var end) ? end : null, nowUtc);
			_ends[(companyId, patientId)] = from.AddSeconds(seconds);
			string raw = HospitalWaveRules.Simulated(HospitalDeviceSimulatorRules.ControlId(Random.Shared), p.Mrn, bed, from, seconds, hr, rr, spo2);
			var ack = await HospitalInterfaceInbound.VitalsAsync(_sp, i, ictx, raw, ct, HospitalInterfaceChannel.Simulated);
			var (code, text) = HospitalDeviceSimulatorRules.Ack(ack);
			return code == "AR" ? HospitalResult.Fail(text ?? "The receiver refused the message") : HospitalResult.Success(i.ID);
		}

		static readonly System.Collections.Concurrent.ConcurrentDictionary<(int, int), DateTime> _ends = new();

		/// The span to send: from where the last one ended up to now (no seam, no overlap), or the last two seconds when
		/// the stream is new or was paused; never more than five seconds.
		public static (DateTime From, double Seconds) Span(DateTime? lastEnd, DateTime nowUtc)
		{
			if (lastEnd is DateTime e && e <= nowUtc && nowUtc - e <= TimeSpan.FromSeconds(5)) return (e, Math.Max(0.2, (nowUtc - e).TotalSeconds));
			return (nowUtc.AddSeconds(-Seconds), Seconds);
		}

		public static (int Hr, int Rr, int SpO2) Rates(int patientId) => (72 + patientId % 17, 14 + patientId % 5, 96 + patientId % 4);
	}
}
