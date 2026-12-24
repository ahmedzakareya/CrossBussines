using System.Globalization;
using System.Text;
using CrossBuy.BL.Platform;
using CrossBuy.Models;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Hospital
{
	/// SQL-126: what a simulated device can be — a bedside monitor, a laboratory analyser or an ECG cart — and the
	/// interface kind each one sends as.
	public static class HospitalSimulatedKind
	{
		public const string Monitor = "monitor";
		public const string Lab = "lab";
		public const string Ecg = "ecg";
		/// The demonstration imaging archive: a scanner that takes an imaging order from the worklist and files its study.
		public const string Imaging = "imaging";
		/// SQL-137: an infusion pump and a ventilator at the patient's bed, read only
		public const string Therapy = "therapy";
		/// SQL-139: a Holter analysis station, on the ECG interface: the summary of the requested Holter and its report (PDF)
		public const string Holter = "holter";
		/// SQL-140: the bedside monitor raising an alarm (ORU^R40, IHE PCD-04), on the monitor interface
		public const string Alarm = "alarm";
		public static readonly IReadOnlyList<string> All = new[] { Monitor, Alarm, Lab, Ecg, Holter, Imaging, Therapy };

		public static string? InterfaceKind(string? kind) => kind switch
		{
			Monitor or Alarm => HospitalInterfaceKind.VitalSigns, Lab => HospitalInterfaceKind.LabResults, Ecg or Holter => HospitalInterfaceKind.CardioResults,
			Imaging => HospitalInterfaceKind.ImagingWorklist, Therapy => HospitalInterfaceKind.TherapyDevices, _ => null,
		};
		public static string? Of(string? interfaceKind) => interfaceKind switch
		{
			HospitalInterfaceKind.VitalSigns => Monitor, HospitalInterfaceKind.LabResults => Lab, HospitalInterfaceKind.CardioResults => Ecg,
			HospitalInterfaceKind.ImagingWorklist => Imaging, HospitalInterfaceKind.TherapyDevices => Therapy, _ => null,
		};
	}

	/// The analyte a simulated analyser answers for: its code, unit and the span its value is drawn from; Range is the
	/// reference range as the laboratory wrote it (a one-sided range keeps its own form, "<5" or ">40").
	public sealed record HospitalSimAnalyte(string Code, string? Unit, decimal Low, decimal High, int Decimals, string? Range = null);

	// ==========================================================================================
	// HOSPITAL SQL-126 — SIMULATED DEVICES (owner 2026-12-22: "every demonstration of the system has the device linking
	// in it"). A simulated device writes the message a real one would — HL7 v2 ORU^R01 with the codes real monitors,
	// analysers and ECG carts send — and hands it to the SAME receive path (HospitalInterfaceInbound), through an
	// interface marked as simulated, with the rights of the employee it acts for. So the demonstration proves the real
	// path, and nothing it sends can pass for a real device's: the sending device is always SIMULATED-..., every
	// control id SIM-..., and the interface's message log records the channel SIM.
	// ==========================================================================================
	public static class HospitalDeviceSimulatorRules
	{
		public const string DevicePrefix = "SIMULATED-";
		public const string ControlPrefix = "SIM-";

		public static string Device(string kind) => DevicePrefix + kind switch
		{
			HospitalSimulatedKind.Monitor or HospitalSimulatedKind.Alarm => "MONITOR", HospitalSimulatedKind.Lab => "ANALYSER", HospitalSimulatedKind.Imaging => "IMAGING", HospitalSimulatedKind.Therapy => "PUMP-VENT", HospitalSimulatedKind.Holter => "HOLTER", _ => "ECG",
		};
		public static bool IsSimulated(string? device) => device != null && device.StartsWith(DevicePrefix, StringComparison.OrdinalIgnoreCase);

		/// Only a monitor, an analyser, an ECG cart or an imaging device (a scanner reading the worklist) can be simulated;
		/// a reader of the record sends nothing.
		public const string NotSimulable = "A simulated device can be a monitor, a laboratory analyser, an ECG cart, an imaging device or an infusion pump and ventilator";
		public static string? CreateRefusal(bool simulated, string? interfaceKind) =>
			simulated && HospitalSimulatedKind.Of(interfaceKind) == null ? NotSimulable : null;

		/// The span a simulated value is drawn from, for a reference range the laboratory may have left open on one side:
		/// only an upper limit (CRP below 5) draws from 0 to it, only a lower limit (HDL above 40) from it to half as much
		/// again; no limit at all has nothing a normal value could be drawn from.
		public static HospitalSimAnalyte? Analyte(string code, string? unit, decimal? low, decimal? high, int decimals)
		{
			if (low is decimal l && high is decimal h) return h > l ? new HospitalSimAnalyte(code, unit, l, h, decimals) : null;
			if (high is decimal hi && hi > 0) return new HospitalSimAnalyte(code, unit, 0m, hi, decimals, "<" + N(hi, decimals));
			if (low is decimal lo && lo > 0) return new HospitalSimAnalyte(code, unit, lo, lo * 1.5m, decimals, ">" + N(lo, decimals));
			return null;
		}

		public static string ControlId(Random rng) => ControlPrefix + rng.Next(0x10000000, int.MaxValue).ToString("X8", CultureInfo.InvariantCulture);

		static string Ts(DateTime utc) => utc.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + "+0000";
		static string N(decimal v, int decimals) => Math.Round(v, decimals, MidpointRounding.AwayFromZero).ToString("F" + Math.Clamp(decimals, 0, 4), CultureInfo.InvariantCulture);
		static string Msh(string device, string control, DateTime utc) =>
			$"MSH|^~\\&|{device}|SIMULATION|CROSSBUSINESS|HOSPITAL|{Ts(utc)}||ORU^R01^ORU_R01|{control}|P|2.6\r";
		static string Clean(string s) => new string(s.Where(c => c is not ('|' or '^' or '~' or '\\' or '&' or '\r' or '\n')).ToArray());

		/// A monitor's set: heart rate, SpO2, respiration, blood pressure and temperature, within a healthy adult's
		/// resting range (a demonstration should not raise an alarm by itself).
		public static string Vitals(string control, string mrn, string? bed, DateTime nowUtc, Random rng)
		{
			int hr = rng.Next(68, 97), spo2 = rng.Next(95, 100), rr = rng.Next(14, 21), sbp = rng.Next(112, 135), dbp = rng.Next(70, 85);
			decimal temp = 36.6m + rng.Next(0, 9) / 10m;
			var sb = new StringBuilder(Msh(Device(HospitalSimulatedKind.Monitor), control, nowUtc));
			sb.Append($"PID|1||{Clean(mrn)}^^^HOSP||SIMULATED^PATIENT\r");
			sb.Append($"PV1|1|I|{(bed == null ? "" : "^^" + Clean(bed))}\r");
			sb.Append($"OBR|1|||VITALS^Vital signs|||{Ts(nowUtc)}\r");
			sb.Append($"OBX|1|NM|147842^MDC_ECG_HEART_RATE^MDC||{hr}|/min|||||F|||{Ts(nowUtc)}\r");
			sb.Append($"OBX|2|NM|150456^MDC_PULS_OXIM_SAT_O2^MDC||{spo2}|%|||||F\r");
			sb.Append($"OBX|3|NM|151562^MDC_RESP_RATE^MDC||{rr}|/min|||||F\r");
			sb.Append($"OBX|4|NM|8480-6^Systolic BP^LN||{sbp}|mm[Hg]|||||F\r");
			sb.Append($"OBX|5|NM|8462-4^Diastolic BP^LN||{dbp}|mm[Hg]|||||F\r");
			sb.Append($"OBX|6|NM|8310-5^Body temperature^LN||{N(temp, 1)}|Cel|||||F\r");
			return sb.ToString();
		}

		/// SQL-140: the monitor's alarm, as IHE PCD-04 writes it (ORU^R40): a high-priority low oxygen saturation, the value
		/// that set it off, the phase "start" and the state "active". The alert id is the control id: each press is a new alarm.
		public static string Alarm(string control, string mrn, string? bed, DateTime nowUtc, Random rng)
		{
			int spo2 = rng.Next(82, 88);
			var sb = new StringBuilder($"MSH|^~\\&|{Device(HospitalSimulatedKind.Alarm)}|SIMULATION|CROSSBUSINESS|HOSPITAL|{Ts(nowUtc)}||ORU^R40^ORU_R40|{control}|P|2.6\r");
			sb.Append($"PID|1||{Clean(mrn)}^^^HOSP||SIMULATED^PATIENT\r");
			sb.Append($"PV1|1|I|{(bed == null ? "" : "^^" + Clean(bed))}\r");
			sb.Append($"OBR|1||{control}^{Device(HospitalSimulatedKind.Alarm)}|196616^MDC_EVT_ALARM^MDC|||{Ts(nowUtc)}\r");
			sb.Append($"OBX|1|ST|196616^MDC_EVT_ALARM^MDC|1.0.0.0.1|196648^MDC_EVT_LO^MDC|||PH~SP|||F|||{Ts(nowUtc)}\r");
			sb.Append($"OBX|2|NM|150456^MDC_PULS_OXIM_SAT_O2^MDC|1.0.0.0.2|{spo2}|%^%^UCUM|||||F\r");
			sb.Append("OBX|3|ST|68481^MDC_ATTR_EVENT_PHASE^MDC|1.0.0.0.3|start||||||F\r");
			sb.Append("OBX|4|ST|68482^MDC_ATTR_ALARM_STATE^MDC|1.0.0.0.4|active||||||F\r");
			return sb.ToString();
		}

		/// An infusion pump and a ventilator at the bed, in one message (IHE PCD-01: one OBR group a device): the pump runs a
		/// drug at an ordinary rate, the ventilator a lung-protective setting (a demonstration should not raise an alarm by itself).
		public static string Therapy(string control, string mrn, string? bed, DateTime nowUtc, Random rng)
		{
			string[] drugs = { "Noradrenaline 4 mg/50 mL", "Insulin 50 units/50 mL", "Propofol 1%", "Heparin 25000 units/50 mL", "Normal saline 0.9%" };
			string[] modes = { "SIMV", "PC-AC", "VC-AC", "PSV" };
			decimal rate = 4.5m + rng.Next(0, 76) / 10m, vtbi = 50m, infused = Math.Round(rng.Next(50, 450) / 10m, 1);
			int rr = rng.Next(14, 19), vt = rng.Next(42, 53) * 10, peep = rng.Next(5, 9), fio2 = rng.Next(6, 10) * 5, peak = rng.Next(18, 27);
			var sb = new StringBuilder(Msh(Device(HospitalSimulatedKind.Therapy), control, nowUtc));
			sb.Append($"PID|1||{Clean(mrn)}^^^HOSP||SIMULATED^PATIENT\r");
			sb.Append($"PV1|1|I|{(bed == null ? "" : "^^" + Clean(bed))}\r");
			sb.Append($"OBR|1|||PUMP^Infusion pump|||{Ts(nowUtc)}\r");
			sb.Append($"OBX|1|ST|MDC_DRUG_NAME_TYPE^Drug^MDC||{drugs[rng.Next(drugs.Length)]}||||||F|||{Ts(nowUtc)}\r");
			sb.Append($"OBX|2|NM|MDC_FLOW_FLUID_PUMP^Rate^MDC||{N(rate, 1)}|mL/h^mL/h^UCUM|||||F\r");
			sb.Append($"OBX|3|NM|MDC_VOL_FLUID_DELIV^Volume infused^MDC||{N(infused, 1)}|mL^mL^UCUM|||||F\r");
			sb.Append($"OBX|4|NM|MDC_VOL_FLUID_TBI^Volume to be infused^MDC||{N(vtbi, 1)}|mL^mL^UCUM|||||F\r");
			sb.Append($"OBX|5|ST|MDC_PUMP_STAT^Pump state^MDC||Infusing||||||F\r");
			sb.Append($"OBR|2|||VENT^Ventilator|||{Ts(nowUtc)}\r");
			sb.Append($"OBX|6|ST|MDC_VENT_MODE^Mode^MDC||{modes[rng.Next(modes.Length)]}||||||F|||{Ts(nowUtc)}\r");
			sb.Append($"OBX|7|NM|MDC_VENT_RESP_RATE^Respiratory rate^MDC||{rr}|/min^/min^UCUM|||||F\r");
			sb.Append($"OBX|8|NM|MDC_VOL_AWAY_TIDAL^Tidal volume^MDC||{vt}|mL^mL^UCUM|||||F\r");
			sb.Append($"OBX|9|NM|MDC_PRESS_AWAY_END_EXP_POS^PEEP^MDC||{peep}|cm[H2O]^cmH2O^UCUM|||||F\r");
			sb.Append($"OBX|10|NM|MDC_CONC_AWAY_O2_INSP^FiO2^MDC||{fio2}|%^%^UCUM|||||F\r");
			sb.Append($"OBX|11|NM|MDC_PRESS_AWAY_INSP_PEAK^Peak pressure^MDC||{peak}|cm[H2O]^cmH2O^UCUM|||||F\r");
			return sb.ToString();
		}

		/// SQL-141: the simulated pump's answer to a programme (IHE PCD-03): its drug library takes a rate up to 500 mL/h
		/// (AA) and refuses one above it (AR, with why), as a real pump's library refuses a rate beyond its limit.
		public static string PumpAnswer(string programme, decimal rate, DateTime nowUtc) =>
			rate > HospitalPumpProgramRules.SimulatedLimit
				? HospitalInterfaceRules.Ack(HospitalInterfaceRules.ControlId(programme) ?? "", "AR", "Above the drug library limit (500 mL/h)", nowUtc)
				: HospitalInterfaceRules.Ack(HospitalInterfaceRules.ControlId(programme) ?? "", "AA", null, nowUtc);

		/// SQL-141: the simulated pump, after the nurse started the programme at the bed: one pump-only reading (IHE PCD-01)
		/// with the drug, the rate and the volume to be infused it was sent, nothing infused yet.
		public static string PumpRunning(string control, string mrn, string? bed, string drug, decimal rate, decimal? vtbi, DateTime nowUtc, decimal infused = 0m)
		{
			var sb = new StringBuilder(Msh(Device(HospitalSimulatedKind.Therapy), control, nowUtc));
			sb.Append($"PID|1||{Clean(mrn)}^^^HOSP||SIMULATED^PATIENT\r");
			sb.Append($"PV1|1|I|{(bed == null ? "" : "^^" + Clean(bed))}\r");
			sb.Append($"OBR|1|||PUMP^Infusion pump|||{Ts(nowUtc)}\r");
			sb.Append($"OBX|1|ST|MDC_DRUG_NAME_TYPE^Drug^MDC||{Clean(drug)}||||||F|||{Ts(nowUtc)}\r");
			sb.Append($"OBX|2|NM|MDC_FLOW_FLUID_PUMP^Rate^MDC||{N(rate, 2)}|mL/h^mL/h^UCUM|||||F\r");
			sb.Append($"OBX|3|NM|MDC_VOL_FLUID_DELIV^Volume infused^MDC||{N(infused, 1)}|mL^mL^UCUM|||||F\r");
			if (vtbi is decimal v) sb.Append($"OBX|4|NM|MDC_VOL_FLUID_TBI^Volume to be infused^MDC||{N(v, 1)}|mL^mL^UCUM|||||F\r");
			sb.Append("OBX|5|ST|MDC_PUMP_STAT^Pump state^MDC||Infusing||||||F\r");
			return sb.ToString();
		}

		/// Pump bag reading: what a simulated pump has infused since its programme: its rate over the time since, never past the
		/// volume it was set to infuse.
		public static decimal Infused(decimal rate, decimal? vtbi, DateTime sentUtc, DateTime nowUtc)
		{
			decimal v = Math.Round(Math.Max(0m, rate * (decimal)(nowUtc - sentUtc).TotalHours), 1, MidpointRounding.AwayFromZero);
			return vtbi is decimal t ? Math.Min(v, t) : v;
		}

		/// An analyser's answer for one order: each analyte with a value inside its reference range, in its own unit.
		public static string Lab(string control, string mrn, string accession, string test, IReadOnlyList<HospitalSimAnalyte> analytes, DateTime nowUtc, Random rng)
		{
			var sb = new StringBuilder(Msh(Device(HospitalSimulatedKind.Lab), control, nowUtc));
			sb.Append($"PID|1||{Clean(mrn)}^^^HOSP||SIMULATED^PATIENT\r");
			sb.Append($"OBR|1|{Clean(accession)}||{Clean(test)}|||{Ts(nowUtc)}\r");
			int n = 0;
			foreach (var a in analytes)
			{
				decimal span = a.High - a.Low, v = a.Low + span * (decimal)(0.15 + rng.NextDouble() * 0.7);
				string range = Clean(a.Range ?? N(a.Low, a.Decimals) + "-" + N(a.High, a.Decimals));
				sb.Append($"OBX|{++n}|NM|{Clean(a.Code)}^{Clean(a.Code)}||{N(v, a.Decimals)}|{Clean(a.Unit ?? "")}|{range}|N|||F\r");
			}
			return sb.ToString();
		}

		/// An ECG cart's measurements for one requested study: rate, PR, QRS, QT and axis of a normal sinus rhythm, and
		/// the cart's own statement. QTc is never sent: the system calculates it.
		public static string Ecg(string control, string mrn, string studyNo, DateTime nowUtc, Random rng)
		{
			int hr = rng.Next(62, 89), pr = rng.Next(140, 191), qrs = rng.Next(80, 105), qt = rng.Next(360, 411), axis = rng.Next(10, 71);
			var sb = new StringBuilder(Msh(Device(HospitalSimulatedKind.Ecg), control, nowUtc));
			sb.Append($"PID|1||{Clean(mrn)}^^^HOSP||SIMULATED^PATIENT\r");
			sb.Append($"OBR|1|{Clean(studyNo)}||ECG^12-lead ECG|||{Ts(nowUtc)}\r");
			sb.Append($"OBX|1|NM|8867-4^Heart rate^LN||{hr}|/min|||||F\r");
			sb.Append($"OBX|2|NM|8625-6^PR interval^LN||{pr}|ms|||||F\r");
			sb.Append($"OBX|3|NM|8633-0^QRS duration^LN||{qrs}|ms|||||F\r");
			sb.Append($"OBX|4|NM|8634-8^QT interval^LN||{qt}|ms|||||F\r");
			sb.Append($"OBX|5|NM|8632-2^QRS axis^LN||{axis}|deg|||||F\r");
			sb.Append("OBX|6|ST|18844-1^Interpretation^LN||Sinus rhythm. Normal ECG. (simulated device)||||||F\r");
			return sb.ToString();
		}

		/// SQL-139: a Holter station's summary of a 24-hour recording in sinus rhythm (a few ectopic beats, no long pause),
		/// its statement, and its report as a PDF inside the message (OBX type ED, Base64), as stations send it.
		public static string Holter(string control, string mrn, string studyNo, DateTime nowUtc, Random rng)
		{
			int hrMin = rng.Next(44, 56), hr = rng.Next(66, 79), hrMax = rng.Next(118, 141), ve = rng.Next(40, 400), sve = rng.Next(10, 160), pause = rng.Next(1100, 1900);
			int beats = hr * 60 * 24 + rng.Next(-900, 900);
			var inv = CultureInfo.InvariantCulture;
			const string statement = "Sinus rhythm throughout. Occasional isolated ventricular and supraventricular ectopic beats. No pause of 2 seconds or more. No atrial fibrillation. (simulated device)";
			var pdf = HospitalHolterRules.SimulatedPdf(studyNo, mrn, new[]
			{
				"Recording 24 h, analysed 24 h", "Heart rate: slowest " + hrMin + ", mean " + hr + ", fastest " + hrMax + " /min",
				"Total beats " + beats.ToString("#,0", inv), "Ventricular ectopic beats " + ve + ", supraventricular " + sve,
				"Longest pause " + (pause / 1000m).ToString("0.0", inv) + " s", "Atrial fibrillation 0% of the recording", "", statement,
			}, nowUtc);
			var sb = new StringBuilder(Msh(Device(HospitalSimulatedKind.Holter), control, nowUtc));
			sb.Append($"PID|1||{Clean(mrn)}^^^HOSP||SIMULATED^PATIENT\r");
			sb.Append($"OBR|1|{Clean(studyNo)}||HOLTER^24-hour Holter ECG|||{Ts(nowUtc)}\r");
			sb.Append("OBX|1|NM|HOURS^Recording duration||24|h|||||F\r");
			sb.Append($"OBX|2|NM|BEATS^Total beats||{beats}||||||F\r");
			sb.Append($"OBX|3|NM|HR_MIN^Min HR||{hrMin}|/min|||||F\r");
			sb.Append($"OBX|4|NM|HR_MEAN^Mean HR||{hr}|/min|||||F\r");
			sb.Append($"OBX|5|NM|HR_MAX^Max HR||{hrMax}|/min|||||F\r");
			sb.Append($"OBX|6|NM|VE^VE beats||{ve}||||||F\r");
			sb.Append($"OBX|7|NM|SVE^SVE beats||{sve}||||||F\r");
			sb.Append($"OBX|8|NM|PAUSE^Longest pause||{pause}|ms|||||F\r");
			sb.Append("OBX|9|NM|AF^AF burden||0|%|||||F\r");
			sb.Append("OBX|10|ST|RHYTHM^Dominant rhythm||Sinus rhythm||||||F\r");
			sb.Append($"OBX|11|ST|INTERP^Conclusion||{statement}||||||F\r");
			sb.Append("OBX|12|ED|REPORT^Holter report||SIMULATED-HOLTER^AP^PDF^Base64^" + Convert.ToBase64String(pdf) + "||||||F\r");
			return sb.ToString();
		}

		/// The acknowledgement's code (AA, AE, AR) and text, read from its MSA segment.
		public static (string Code, string? Text) Ack(string? ack)
		{
			var msa = (ack ?? "").Split('\r', '\n').FirstOrDefault(s => s.StartsWith("MSA|", StringComparison.Ordinal));
			if (msa == null) return ("AR", null);
			var f = msa.Split('|');
			return (f.Length > 1 ? f[1] : "AR", f.Length > 3 && f[3].Length > 0 ? f[3] : null);
		}
	}

	public sealed class HospitalDeviceSimulator
	{
		public const string NoDevice = "No simulated device of this kind is switched on: add one in Interfaces";
		public const string NotAdmitted = "A monitor sends only for a patient in a bed: the patient is not admitted";
		public const string NotAdmittedTherapy = "A pump and a ventilator send only for a patient in a bed: the patient is not admitted";
		public const string NoLabOrder = "No laboratory test of this patient waits for its results: order one and collect the specimen";
		public const string NoNumbers = "This test has no numeric results to simulate";
		public const string NoEcg = "No ECG is requested for this patient: request one first";
		public const string NoHolter = HospitalHolterRules.NoHolter;
		public const string NoImaging = "No imaging exam of this patient waits for its pictures: order one first";

		private readonly CrossDbContext _db;
		private readonly IServiceProvider _sp;
		public HospitalDeviceSimulator(CrossDbContext db, IServiceProvider sp) { _db = db; _sp = sp; }

		private IQueryable<HospitalInterface> Simulated(int co) => _db.Set<HospitalInterface>().AsNoTracking().Where(i => i.CompanyId == co && i.IsActive && i.IsSimulated);

		/// The simulated devices switched on in this company, as simulator kinds (none when the slice is not applied).
		public async Task<IReadOnlyList<string>> AvailableAsync(int companyId, CancellationToken ct = default)
		{
			try
			{
				var kinds = await Simulated(companyId).Select(i => i.Kind).Distinct().ToListAsync(ct);
				return HospitalSimulatedKind.All.Where(k => kinds.Contains(HospitalSimulatedKind.InterfaceKind(k)!)).ToList();
			}
			catch (Microsoft.Data.SqlClient.SqlException e) when (e.Number is 207 or 208) { return Array.Empty<string>(); }
		}

		/// One message from a simulated device about this patient, through the real receive path; what the receiver
		/// answered (AA accepted, AE read with problems, AR refused) comes back as the result.
		public async Task<HospitalResult> SendAsync(int companyId, string? kind, int patientId, DateTime nowUtc, CancellationToken ct = default, Random? rng = null)
		{
			rng ??= Random.Shared;
			var ikind = HospitalSimulatedKind.InterfaceKind(kind);
			if (ikind == null) return HospitalResult.Fail("not_found");
			var i = await Simulated(companyId).Where(x => x.Kind == ikind).OrderBy(x => x.ID).FirstOrDefaultAsync(ct);
			if (i == null) return HospitalResult.Fail(NoDevice);
			var p = await _db.HospitalPatients.AsNoTracking().Where(x => x.CompanyId == companyId && x.ID == patientId).Select(x => new { x.Mrn }).FirstOrDefaultAsync(ct);
			if (p == null) return HospitalResult.Fail("not_found");
			string control = HospitalDeviceSimulatorRules.ControlId(rng);
			if (kind == HospitalSimulatedKind.Imaging) return await ImagingAsync(i, companyId, patientId, nowUtc, rng, ct);

			string raw; int? ecgStudy = null;
			if (kind is HospitalSimulatedKind.Monitor or HospitalSimulatedKind.Alarm or HospitalSimulatedKind.Therapy)
			{
				var stay = await (from a in _db.HospitalAdmissions.AsNoTracking()
								 join s in _db.HospitalBedStays.AsNoTracking() on a.ID equals s.AdmissionId
								 join b in _db.HospitalBeds.AsNoTracking() on s.BedId equals b.ID
								 where a.CompanyId == companyId && a.PatientId == patientId && a.Status == HospitalAdmissionStatus.Active && s.EndedAt == null
								 select new { b.Code, AdmissionId = a.ID }).FirstOrDefaultAsync(ct);
				if (stay == null) return HospitalResult.Fail(kind == HospitalSimulatedKind.Therapy ? NotAdmittedTherapy : NotAdmitted);
				string bed = stay.Code;
				// Pump bag reading: a simulated pump programmed for this patient (its newest programme, confirmed) reports that programme
				// running, the volume infused growing with time - not a random drug
				var running = kind != HospitalSimulatedKind.Therapy ? null : await _db.Set<HospitalPumpProgram>().AsNoTracking()
					.Where(x => x.CompanyId == companyId && x.Device == HospitalDeviceSimulatorRules.Device(HospitalSimulatedKind.Therapy)
						&& x.Status != HospitalPumpProgramStatus.Rejected && x.Status != HospitalPumpProgramStatus.Failed)
					.OrderByDescending(x => x.SentAt).Select(x => new { x.AdmissionId, x.Status, x.Drug, x.Dose, x.RateMlH, x.VtbiMl, x.SentAt }).FirstOrDefaultAsync(ct);
				if (running != null && (running.AdmissionId != stay.AdmissionId || running.Status != HospitalPumpProgramStatus.Verified)) running = null;
				raw = running != null ? HospitalDeviceSimulatorRules.PumpRunning(control, p.Mrn, bed, running.Drug + (string.IsNullOrEmpty(running.Dose) ? "" : " " + running.Dose),
						running.RateMlH, running.VtbiMl, nowUtc, HospitalDeviceSimulatorRules.Infused(running.RateMlH, running.VtbiMl, running.SentAt, nowUtc))
					: kind == HospitalSimulatedKind.Therapy ? HospitalDeviceSimulatorRules.Therapy(control, p.Mrn, bed, nowUtc, rng)
					: kind == HospitalSimulatedKind.Alarm ? HospitalDeviceSimulatorRules.Alarm(control, p.Mrn, bed, nowUtc, rng)
					: HospitalDeviceSimulatorRules.Vitals(control, p.Mrn, bed, nowUtc, rng);
			}
			else if (kind == HospitalSimulatedKind.Lab)
			{
				var waiting = new[] { HospitalLabStatus.Collected, HospitalLabStatus.Received, HospitalLabStatus.Resulted };
				var o = await _db.HospitalLabOrders.AsNoTracking().Where(x => x.CompanyId == companyId && x.PatientId == patientId && waiting.Contains(x.Status))
					.OrderByDescending(x => x.OrderedAt).Select(x => new { x.AccessionNo, x.ServiceId, x.NameEn }).FirstOrDefaultAsync(ct);
				if (o == null) return HospitalResult.Fail(NoLabOrder);
				var analytes = (await _db.HospitalLabAnalytes.AsNoTracking().Where(a => a.CompanyId == companyId && a.ServiceId == o.ServiceId && a.IsActive)
					.OrderBy(a => a.SortOrder).Select(a => new { a.Code, a.Unit, a.RefLow, a.RefHigh, a.Decimals }).ToListAsync(ct))
					.Select(a => HospitalDeviceSimulatorRules.Analyte(a.Code, a.Unit, a.RefLow, a.RefHigh, a.Decimals)).OfType<HospitalSimAnalyte>().ToList();
				if (analytes.Count == 0) return HospitalResult.Fail(NoNumbers);
				raw = HospitalDeviceSimulatorRules.Lab(control, p.Mrn, o.AccessionNo, o.NameEn, analytes, nowUtc, rng);
			}
			else if (kind == HospitalSimulatedKind.Holter)
			{
				var study = await _db.Set<HospitalCardioStudy>().AsNoTracking().Where(x => x.CompanyId == companyId && x.PatientId == patientId && x.Kind == HospitalCardioKind.Holter && x.Status == HospitalCardioStatus.Requested)
					.OrderByDescending(x => x.RequestedAt).Select(x => new { x.StudyNo }).FirstOrDefaultAsync(ct);
				if (study == null) return HospitalResult.Fail(NoHolter);
				raw = HospitalDeviceSimulatorRules.Holter(control, p.Mrn, study.StudyNo, nowUtc, rng);
			}
			else
			{
				var study = await _db.Set<HospitalCardioStudy>().AsNoTracking().Where(x => x.CompanyId == companyId && x.PatientId == patientId && x.Kind == HospitalCardioKind.Ecg && x.Status == HospitalCardioStatus.Requested)
					.OrderByDescending(x => x.RequestedAt).Select(x => new { x.ID, x.StudyNo }).FirstOrDefaultAsync(ct);
				if (study == null) return HospitalResult.Fail(NoEcg);
				ecgStudy = study.ID;
				raw = HospitalDeviceSimulatorRules.Ecg(control, p.Mrn, study.StudyNo, nowUtc, rng);
			}

			// as a real device: the interface's employee, that person's rights checked by the receiver
			var ictx = await _sp.GetRequiredService<IBusinessContextFactory>().ForEmployeeAsync(i.ActsAsEmployeeId, null, ct);
			if (ictx == null || ictx.CompanyId != companyId) return HospitalResult.Fail("forbidden");
			string ack = kind switch
			{
				HospitalSimulatedKind.Monitor or HospitalSimulatedKind.Alarm => await HospitalInterfaceInbound.VitalsAsync(_sp, i, ictx, raw, ct, HospitalInterfaceChannel.Simulated),
				HospitalSimulatedKind.Therapy => await HospitalInterfaceInbound.TherapyAsync(_sp, i, ictx, raw, ct, HospitalInterfaceChannel.Simulated),
				HospitalSimulatedKind.Lab => await HospitalInterfaceInbound.LabAsync(_sp, i, ictx, raw, ct, HospitalInterfaceChannel.Simulated),
				_ => await HospitalInterfaceInbound.EcgAsync(_sp, i, ictx, raw, ct, HospitalInterfaceChannel.Simulated),
			};
			var (code, text) = HospitalDeviceSimulatorRules.Ack(ack);
			if (code == "AR") return HospitalResult.Fail(text ?? "The receiver refused the message");
			if (ecgStudy is int sid)
			{
				// the cart's 12-lead tracing follows its measurements, as DICOM, at the rate it measured
				var s = await _db.Set<HospitalCardioStudy>().AsNoTracking().Where(x => x.ID == sid && x.CompanyId == companyId).Select(x => new { x.StudyNo, x.HeartRate }).FirstAsync(ct);
				var bytes = HospitalEcgWaveformRules.Write(new HospitalEcgOrder(companyId, s.StudyNo, p.Mrn, "SIMULATED^PATIENT", s.HeartRate ?? 75), nowUtc, rng);
				var ecg = ActivatorUtilities.CreateInstance<HospitalEcgWaveformService>(_sp);
				var filed = await ecg.FileAsync(ictx, null, new MemoryStream(bytes), bytes.Length, nowUtc, ct);
				if (!filed.Ok) return filed;
			}
			return HospitalResult.Success(i.ID);
		}

		/// SQL-141: the simulated pump reports the programme it now runs, through the real receive path, with the rights of
		/// the employee its interface acts for (the receiver then compares it with the programme).
		public async Task<string> PumpRunsAsync(HospitalInterface i, string mrn, string? bed, string drug, decimal rate, decimal? vtbi, DateTime nowUtc, CancellationToken ct = default)
		{
			var ictx = await _sp.GetRequiredService<IBusinessContextFactory>().ForEmployeeAsync(i.ActsAsEmployeeId, null, ct);
			if (ictx == null || ictx.CompanyId != i.CompanyId) return "forbidden";
			var raw = HospitalDeviceSimulatorRules.PumpRunning(HospitalDeviceSimulatorRules.ControlId(Random.Shared), mrn, bed, drug, rate, vtbi, nowUtc);
			return await HospitalInterfaceInbound.TherapyAsync(_sp, i, ictx, raw, ct, HospitalInterfaceChannel.Simulated);
		}

		/// The demonstration imaging archive: as a scanner, the newest imaging order of the patient still waiting for its
		/// pictures (the worklist's), its study made from a phantom and filed on the order through the same path a
		/// radiographer's upload takes, with the rights of the employee the device acts for.
		private async Task<HospitalResult> ImagingAsync(HospitalInterface i, int companyId, int patientId, DateTime nowUtc, Random rng, CancellationToken ct)
		{
			var open = new[] { HospitalRadStatus.Scheduled, HospitalRadStatus.Arrived, HospitalRadStatus.Scanning, HospitalRadStatus.Reporting };
			var o = await _db.HospitalRadOrders.AsNoTracking().Where(x => x.CompanyId == companyId && x.PatientId == patientId && open.Contains(x.Status))
				.OrderByDescending(x => x.OrderedAt).Select(x => new { x.ID, x.AccessionNo, x.Modality, x.NameEn, x.Name }).FirstOrDefaultAsync(ct);
			if (o == null) return HospitalResult.Fail(NoImaging);
			var p = await _db.HospitalPatients.AsNoTracking().Where(x => x.CompanyId == companyId && x.ID == patientId).Select(x => new { x.Mrn, x.Name, x.NameEn }).FirstAsync(ct);
			var ictx = await _sp.GetRequiredService<IBusinessContextFactory>().ForEmployeeAsync(i.ActsAsEmployeeId, null, ct);
			if (ictx == null || ictx.CompanyId != companyId) return HospitalResult.Fail("forbidden");
			// a dental order (its service's CDT code) is taken by the dental device: the sensor, the panoramic unit or the scanner
			var dental = (await HospitalDentalImageKind.OfOrdersAsync(_db, companyId, new[] { o.ID }, ct)).GetValueOrDefault(o.ID);
			var files = HospitalSimulatedImagingRules.Study(new HospitalSimImagingOrder(companyId, o.AccessionNo, o.Modality,
				p.Mrn, HospitalPacsRules.PersonName(string.IsNullOrWhiteSpace(p.NameEn) ? p.Name : p.NameEn), string.IsNullOrWhiteSpace(o.NameEn) ? o.Name : o.NameEn, dental), nowUtc, rng);
			var images = ActivatorUtilities.CreateInstance<HospitalRadImageService>(_sp);
			foreach (var (name, bytes) in files)
			{
				var r = await images.UploadAsync(ictx, o.ID, new MemoryStream(bytes), bytes.Length, name, null, ictx.EmployeeId, nowUtc, ct);
				if (!r.Ok) return r;
			}
			return HospitalResult.Success(o.ID);
		}
	}
}
