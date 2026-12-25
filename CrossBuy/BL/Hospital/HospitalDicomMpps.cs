using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using FellowOakDicom;
using FellowOakDicom.Network;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL SQL-165 (p114) — AN IMAGING MACHINE REPORTS WHEN AN EXAM STARTS AND ENDS (DICOM MPPS), device linking.
	//
	// The worklist tells the machine what to do (H228) and the store port takes its pictures (SQL-146). On the same port
	// the machine also reports the exam itself, as a Modality Performed Procedure Step:
	//   · N-CREATE "IN PROGRESS" when the radiographer starts it, naming the order by its accession number;
	//   · N-SET "COMPLETED" with the series and pictures it made, or "DISCONTINUED" with a coded reason.
	// Each step is kept on its order (HospitalRadPerformedSteps) and shown there.
	//
	// WHO IS SENDING. Exactly the store port's rule: only a configured device (calling AE + its own ImagingWorklist
	// interface and key, Hospital:Dicom:Store:Devices) is heard; the key is checked and the interface's company is bound
	// to the request BEFORE anything is recorded. The device list is read when the application starts: a new device
	// needs a restart.
	//
	// WHAT MOVES. Nothing, unless the company's radiology settings say so (default: today's behaviour, the radiographer
	// moves the order):
	//   · MppsStartsScan: the machine's start moves the order to Scanning (a scheduled one is marked arrived first), so the
	//     worklist stops offering it to another room; its COMPLETED moves it to Reporting (awaiting the report, NOT
	//     reported). Only a step that moved the order ends it.
	//   · MppsDiscontinuedReturns: a stopped exam returns the order it moved to waiting (Arrived).
	// The moves go through the radiology service's own steps and rights, and are written as the MACHINE (its AE title)
	// in the order's history and in the step's event, with no person as the one who scanned.
	// B1b (review): a machine moves an order only into ITS OWN room (Devices[].Room): a scheduled order arrives there, an
	// order waiting in another room is not moved, and a machine with no room set never moves one. A step that names no
	// patient is kept but never moves the order. The FIRST refusal stays on the step; a later one goes to the log only.
	// An arrival or a return made by the machine leaves a line naming it (HospitalRadOrder.DeviceArrived / DeviceReturned).
	//
	// WHAT IS REFUSED, never moving an order backwards, never creating an order:
	//   · a start for an order already being reported or signed, or for another patient: 0x0110, kept as a Refused step
	//     and shown on the order;
	//   · a start naming no accession or an unknown one: 0x0106 / 0x0110 (no order to show it on: the interface log);
	//   · the same step started twice: 0x0111; an update of an unknown step: 0x0112;
	//   · an update from another machine than the one that started it: 0x0110; of a finished step: 0xA710. Both are kept
	//     on the step (Refusal) and shown on the order.
	// Every message is written to the interface's message log (channel DICOM).
	// ==========================================================================================

	/// What one MPPS message says, read from its data set (missing ⇒ null).
	public sealed record HospitalMppsMessage(string? State, string? Accession, string? PatientId, DateTime? StartedAt, DateTime? EndedAt,
		int? Series, int? Images, string? ReasonCode, string? ReasonText);

	/// The DIMSE status a message is answered with, and the Error Comment (at most 64 characters) when refused.
	public sealed record HospitalMppsOutcome(DicomStatus Status, string? Error)
	{
		public bool Ok => Status.State == DicomState.Success;
		public static readonly HospitalMppsOutcome Success = new(DicomStatus.Success, null);
	}

	/// What a step does to its order.
	public enum HospitalMppsMove { None, Start, End, Return }

	/// The decision for one message: the answer, what is kept (State null: nothing kept as a step state change), and
	/// the move. Refused = kept as a refusal on the order.
	/// Note: why a start that was taken did not move the order (kept on the step like a refusal).
	public sealed record HospitalMppsDecision(HospitalMppsOutcome Answer, string? State, HospitalMppsMove Move, bool KeepRefusal, string? Note = null);

	public static class HospitalDicomMppsRules
	{
		public const string NoAccession = "The step names no accession number";
		public const string NoOrder = "No imaging order has this accession number";
		public const string OtherPatient = "The step's patient is not the order's";
		public const string PastScan = "The order is already being reported or signed";
		public const string NotStarted = "A step is created IN PROGRESS";
		public const string Duplicate = "This step was already started";
		public const string Unknown = "No step has this SOP Instance UID";
		public const string StartRefused = "This step's start was refused";
		public const string OtherDevice = "Only the machine that started the step may update it";
		public const string Final = "The step is finished and may no longer be updated";
		public const string BadState = "The step's status is not IN PROGRESS, COMPLETED or DISCONTINUED";
		public const string Failed = "The step could not be recorded";
		public const string NotOpen = HospitalDicomStoreRules.NotOpen;
		public const string NotMoved = "The order was not moved: ";
		public const string NoPatient = "The step names no patient";
		public const string NoRoom = "The machine has no room set";
		public const string UnknownRoom = "The machine's room is not one of the imaging rooms";
		public const string OtherRoom = "The order is waiting in another room";

		/// 0xA710: Performed Procedure Step Object may no longer be updated (PS3.4 F.7.2.2).
		public static readonly DicomStatus MayNoLongerBeUpdated = new("A710", DicomState.Failure, "Performed Procedure Step Object may no longer be updated");

		/// The step's DICOM status (Performed Procedure Step Status, 0040,0252) as the table keeps it; null when absent or
		/// unknown (an unknown one is refused).
		public static string? State(string? dicom) => (dicom ?? "").Trim().ToUpperInvariant() switch
		{
			"IN PROGRESS" => HospitalRadMppsState.InProgress,
			"COMPLETED" => HospitalRadMppsState.Completed,
			"DISCONTINUED" => HospitalRadMppsState.Discontinued,
			_ => null,
		};

		public static HospitalMppsMessage Read(DicomDataset? ds)
		{
			if (ds == null) return new(null, null, null, null, null, null, null, null, null);
			string? S(DicomDataset d, DicomTag t) { var v = d.GetSingleValueOrDefault<string?>(t, null)?.Trim(); return string.IsNullOrEmpty(v) ? null : v; }
			string? accession = null;
			if (ds.TryGetSequence(DicomTag.ScheduledStepAttributesSequence, out var sched))
				accession = sched.Items.Select(i => S(i, DicomTag.AccessionNumber)).FirstOrDefault(a => a != null);
			accession ??= S(ds, DicomTag.AccessionNumber);
			int? series = null, images = null;
			if (ds.TryGetSequence(DicomTag.PerformedSeriesSequence, out var perf))
			{
				series = perf.Items.Count;
				images = perf.Items.Sum(i => i.TryGetSequence(DicomTag.ReferencedImageSequence, out var r) ? r.Items.Count : 0);
			}
			string? code = null, meaning = null;
			if (ds.TryGetSequence(DicomTag.PerformedProcedureStepDiscontinuationReasonCodeSequence, out var why) && why.Items.Count > 0)
			{ code = S(why.Items[0], DicomTag.CodeValue); meaning = S(why.Items[0], DicomTag.CodeMeaning); }
			return new(S(ds, DicomTag.PerformedProcedureStepStatus), accession, S(ds, DicomTag.PatientID),
				When(S(ds, DicomTag.PerformedProcedureStepStartDate), S(ds, DicomTag.PerformedProcedureStepStartTime)),
				When(S(ds, DicomTag.PerformedProcedureStepEndDate), S(ds, DicomTag.PerformedProcedureStepEndTime)),
				series, images, Clip(code, 16), Clip(meaning, 64));
		}

		/// A DICOM date (yyyyMMdd) and time (HHmmss[.ffffff], or HHmm / HH) in the machine's local time, as UTC.
		public static DateTime? When(string? date, string? time)
		{
			if (date == null || !DateTime.TryParseExact(date, "yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)) return null;
			var t = (time ?? "").Split('.')[0];
			if (t.Length >= 2 && int.TryParse(t[..2], out var h) && h < 24) d = d.AddHours(h);
			if (t.Length >= 4 && int.TryParse(t[2..4], out var m) && m < 60) d = d.AddMinutes(m);
			if (t.Length >= 6 && int.TryParse(t[4..6], out var s) && s < 60) d = d.AddSeconds(s);
			return DateTime.SpecifyKind(d, DateTimeKind.Local).ToUniversalTime();
		}

		/// N-CREATE: the machine starts an exam. orderStatus null = no order has the accession; samePatient null = the
		/// step names no patient (kept, never moves the order); stepExists = this SOP Instance UID is already kept.
		public static HospitalMppsDecision Create(HospitalMppsMessage m, string? orderStatus, bool? samePatient, bool stepExists, bool startsScan)
		{
			if (State(m.State) != HospitalRadMppsState.InProgress) return new(new(DicomStatus.InvalidAttributeValue, NotStarted), null, HospitalMppsMove.None, false);
			if (m.Accession == null) return new(new(DicomStatus.InvalidAttributeValue, NoAccession), null, HospitalMppsMove.None, false);
			if (stepExists) return new(new(DicomStatus.DuplicateSOPInstance, Duplicate), null, HospitalMppsMove.None, false);
			if (orderStatus == null) return new(new(DicomStatus.ProcessingFailure, NoOrder), null, HospitalMppsMove.None, false);
			if (samePatient == false) return new(new(DicomStatus.ProcessingFailure, OtherPatient), HospitalRadMppsState.Refused, HospitalMppsMove.None, true);
			if (orderStatus is HospitalRadStatus.Reporting or HospitalRadStatus.Signed)
				return new(new(DicomStatus.ProcessingFailure, PastScan), HospitalRadMppsState.Refused, HospitalMppsMove.None, true);
			bool may = startsScan && orderStatus is HospitalRadStatus.Scheduled or HospitalRadStatus.Arrived;
			if (samePatient == null) return new(HospitalMppsOutcome.Success, HospitalRadMppsState.InProgress, HospitalMppsMove.None, false, may ? NotMoved + NoPatient : null);
			return new(HospitalMppsOutcome.Success, HospitalRadMppsState.InProgress, may ? HospitalMppsMove.Start : HospitalMppsMove.None, false);
		}

		/// B1b: why a machine's start may not move the order into its room (null: it may). deviceRoom = the room code the
		/// machine is configured with; roomId = that room found among the company's imaging rooms.
		public static string? RoomRefusal(string? deviceRoom, int? roomId, string orderStatus, int? orderRoomId)
		{
			if (deviceRoom == null) return NoRoom;
			if (roomId == null) return UnknownRoom;
			if (orderStatus == HospitalRadStatus.Arrived && orderRoomId != null && orderRoomId != roomId) return OtherRoom;
			return null;
		}

		/// N-SET: the machine updates the step it started. stepState null = no such step.
		public static HospitalMppsDecision Set(HospitalMppsMessage m, string? stepState, string? stepAe, string callingAe, bool movedOrder,
			string orderStatus, bool startsScan, bool discontinuedReturns)
		{
			if (stepState == null) return new(new(DicomStatus.NoSuchObjectInstance, Unknown), null, HospitalMppsMove.None, false);
			if (stepState == HospitalRadMppsState.Refused) return new(new(DicomStatus.ProcessingFailure, StartRefused), null, HospitalMppsMove.None, true);
			if (!string.Equals(stepAe, callingAe?.Trim(), StringComparison.OrdinalIgnoreCase))
				return new(new(DicomStatus.ProcessingFailure, OtherDevice), null, HospitalMppsMove.None, true);
			if (stepState is HospitalRadMppsState.Completed or HospitalRadMppsState.Discontinued)
				return new(new(MayNoLongerBeUpdated, Final), null, HospitalMppsMove.None, true);
			var next = m.State == null ? HospitalRadMppsState.InProgress : State(m.State);
			if (next == null) return new(new(DicomStatus.InvalidAttributeValue, BadState), null, HospitalMppsMove.None, true);
			// only a step that moved the order moves it again, and only forward from Scanning (never from Reporting or Signed)
			var scanning = movedOrder && orderStatus == HospitalRadStatus.Scanning;
			var move = next == HospitalRadMppsState.Completed && scanning && startsScan ? HospitalMppsMove.End
				: next == HospitalRadMppsState.Discontinued && scanning && discontinuedReturns ? HospitalMppsMove.Return
				: HospitalMppsMove.None;
			return new(HospitalMppsOutcome.Success, next, move, false);
		}

		/// The interface log's message id: the accession and the step's SOP Instance UID, cut to the column (60).
		public static string Control(string? accession, string sop) => Clip(string.IsNullOrEmpty(accession) ? sop : accession + " " + sop, 60)!;

		public static string? Clip(string? s, int n) => s == null ? null : s.Length > n ? s[..n] : s;

		/// p114 B2: a kept refusal as the order shows it - a resource key and the value its {0} takes (itself a key, or
		/// a machine's AE title), so a sentence the rules wrote in English reads in the reader's language.
		public static (string Key, string? Arg, bool ArgIsKey) Shown(string refusal)
		{
			if (refusal.StartsWith(NotMoved, StringComparison.Ordinal)) return (NotMovedShown, refusal[NotMoved.Length..].Trim(), true);
			var other = OtherDevice + " (";
			if (refusal.StartsWith(other, StringComparison.Ordinal) && refusal.EndsWith(')')) return (OtherDeviceShown, refusal[other.Length..^1], false);
			return (refusal, null, false);
		}
		public const string NotMovedShown = "The order was not moved: {0}";
		public const string OtherDeviceShown = "Only the machine that started the step may update it ({0})";

		/// p114 B2: how the order card counts pictures - those the machine said it made against those that arrived as
		/// DICOM on the order (null: the machine has not said).
		public static bool Missing(int? reported, int arrived) => reported is int r && arrived < r;
	}

	/// Records the steps a machine reports, in the bound company. Every query on HospitalRadPerformedSteps names CompanyId.
	public sealed class HospitalRadMppsService
	{
		private readonly CrossDbContext _db;
		private readonly HospitalRadiologyService _rad;

		public HospitalRadMppsService(CrossDbContext db, HospitalRadiologyService rad) { _db = db; _rad = rad; }

		private Task<(bool StartsScan, bool Returns)> SettingsAsync(int co, CancellationToken ct) =>
			_db.Set<HospitalPacsSettings>().AsNoTracking().Where(s => s.CompanyId == co)
				.Select(s => new ValueTuple<bool, bool>(s.MppsStartsScan == true, s.MppsDiscontinuedReturns == true)).FirstOrDefaultAsync(ct);

		/// deviceRoom: the room code the machine is configured with (null: it never moves an order).
		public async Task<HospitalMppsOutcome> CreateAsync(BusinessContext ctx, string callingAe, string sop, HospitalMppsMessage m, DateTime nowUtc, CancellationToken ct, string? deviceRoom = null)
		{
			int co = ctx.CompanyId;
			var order = m.Accession == null ? null : await _db.HospitalRadOrders.AsNoTracking().Where(o => o.CompanyId == co && o.AccessionNo == m.Accession)
				.Select(o => new { o.ID, o.Status, o.PatientId, o.RadRoomId }).FirstOrDefaultAsync(ct);
			bool? same = m.PatientId == null ? null : true;   // B1b: no patient named = not checked (never moves the order)
			if (order != null && m.PatientId != null)
			{
				var mrn = await _db.HospitalPatients.AsNoTracking().Where(p => p.CompanyId == co && p.ID == order.PatientId).Select(p => p.Mrn).FirstOrDefaultAsync(ct);
				same = string.Equals(mrn?.Trim(), m.PatientId, StringComparison.OrdinalIgnoreCase);
			}
			bool exists = await _db.Set<HospitalRadPerformedStep>().AsNoTracking().AnyAsync(x => x.CompanyId == co && x.SopInstanceUid == sop, ct);
			var (startsScan, _) = await SettingsAsync(co, ct);
			var d = HospitalDicomMppsRules.Create(m, order?.Status, same, exists, startsScan);
			if (d.State == null || order == null) return d.Answer;

			var step = new HospitalRadPerformedStep
			{
				CompanyId = co, RadOrderId = order.ID, SopInstanceUid = sop, CallingAe = callingAe.Trim(), State = d.State,
				StartedAt = m.StartedAt ?? nowUtc, SeriesCount = m.Series, ImageCount = m.Images,
				Refusal = d.KeepRefusal ? d.Answer.Error : d.Note, RefusedAt = d.KeepRefusal || d.Note != null ? nowUtc : null, CreatedAt = nowUtc, UpdatedAt = nowUtc,
			};
			_db.Set<HospitalRadPerformedStep>().Add(step);
			try { await _db.SaveChangesAsync(ct); }
			catch (DbUpdateException)   // another association kept the same step a moment ago
			{
				_db.Entry(step).State = EntityState.Detached;
				return new(DicomStatus.DuplicateSOPInstance, HospitalDicomMppsRules.Duplicate);
			}
			if (d.Move == HospitalMppsMove.Start)
			{
				// B1b: only into the machine's own room - a scheduled order arrives there; one waiting in another room stays
				int? roomId = deviceRoom == null ? null : await _db.HospitalRadRooms.AsNoTracking()
					.Where(r => r.CompanyId == co && r.Code == deviceRoom).Select(r => (int?)r.ID).FirstOrDefaultAsync(ct);
				var why = HospitalDicomMppsRules.RoomRefusal(deviceRoom, roomId, order.Status, order.RadRoomId);
				var r = why != null ? HospitalResult.Fail(why)
					: order.Status == HospitalRadStatus.Scheduled ? await _rad.ArriveAsync(ctx, order.ID, roomId, null, step.StartedAt ?? nowUtc, ct, device: step.CallingAe, deviceStep: "step-" + step.ID)
					: HospitalResult.Success(order.ID);
				if (r.Ok) r = await _rad.StartScanAsync(ctx, order.ID, null, step.StartedAt ?? nowUtc, ct, device: step.CallingAe);
				await _db.Set<HospitalRadPerformedStep>().Where(x => x.CompanyId == co && x.ID == step.ID).ExecuteUpdateAsync(u => u
					.SetProperty(x => x.MovedOrder, r.Ok)
					.SetProperty(x => x.Refusal, r.Ok ? null : HospitalDicomMppsRules.Clip(HospitalDicomMppsRules.NotMoved + r.Error, 200))
					.SetProperty(x => x.RefusedAt, r.Ok ? null : nowUtc), ct);
			}
			return d.Answer;   // the exam is happening: the start is taken even when the order could not be moved
		}

		public async Task<HospitalMppsOutcome> SetAsync(BusinessContext ctx, string callingAe, string sop, HospitalMppsMessage m, DateTime nowUtc, CancellationToken ct)
		{
			int co = ctx.CompanyId;
			var step = await _db.Set<HospitalRadPerformedStep>().FirstOrDefaultAsync(x => x.CompanyId == co && x.SopInstanceUid == sop, ct);
			var orderStatus = step == null ? "" : await _db.HospitalRadOrders.AsNoTracking().Where(o => o.CompanyId == co && o.ID == step.RadOrderId).Select(o => o.Status).FirstOrDefaultAsync(ct) ?? "";
			var (startsScan, returns) = await SettingsAsync(co, ct);
			var d = HospitalDicomMppsRules.Set(m, step?.State, step?.CallingAe, callingAe, step?.MovedOrder == true, orderStatus, startsScan, returns);
			if (step == null) return d.Answer;
			if (d.KeepRefusal)
			{
				// B1b: the FIRST refusal stays on the step (a later one is in the interface log only)
				if (step.Refusal == null)
				{
					step.Refusal = HospitalDicomMppsRules.Clip(d.Answer.Error + (d.Answer.Error == HospitalDicomMppsRules.OtherDevice ? " (" + callingAe.Trim() + ")" : ""), 200);
					step.RefusedAt = nowUtc; step.UpdatedAt = nowUtc;
					await _db.SaveChangesAsync(ct);
				}
				return d.Answer;
			}
			step.State = d.State!;
			if (m.Series != null) step.SeriesCount = m.Series;
			if (m.Images != null) step.ImageCount = m.Images;
			if (d.State != HospitalRadMppsState.InProgress) step.EndedAt = m.EndedAt ?? nowUtc;
			if (d.State == HospitalRadMppsState.Discontinued) { step.ReasonCode = m.ReasonCode; step.ReasonText = m.ReasonText; }
			step.UpdatedAt = nowUtc;
			await _db.SaveChangesAsync(ct);
			if (d.Move != HospitalMppsMove.None)
			{
				var r = d.Move == HospitalMppsMove.End
					? await _rad.EndScanAsync(ctx, step.RadOrderId, null, step.EndedAt ?? nowUtc, ct, device: step.CallingAe)
					: await _rad.ReturnToWaitingAsync(ctx, step.RadOrderId, step.CallingAe, step.ReasonCode, "step-" + step.ID, step.EndedAt ?? nowUtc, ct);
				if (!r.Ok && step.Refusal == null)   // B1b: the first refusal stays
				{
					step.Refusal = HospitalDicomMppsRules.Clip(HospitalDicomMppsRules.NotMoved + r.Error, 200); step.RefusedAt = nowUtc;
					await _db.SaveChangesAsync(ct);
				}
			}
			return d.Answer;
		}

		/// B2: the times a machine returned this order to waiting (L1's line), oldest first, for the order's trail.
		public async Task<List<CrossBuy.BL.Platform.Orchestration.HospitalRadDevicePayload>> ReturnsAsync(int companyId, int orderId, CancellationToken ct)
		{
			var raw = await _db.BusinessEvents.AsNoTracking()
				.Where(e => e.CompanyID == companyId && e.EntityType == CrossBuy.BL.Platform.EntityRegistry.HospitalRadOrder && e.EntityId == orderId
					&& e.EventType == CrossBuy.BL.Platform.Orchestration.HospitalOrderWorkEvents.RadDeviceReturned)
				.OrderBy(e => e.EventId).Select(e => e.Payload).Take(20).ToListAsync(ct);
			var web = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
			var list = new List<CrossBuy.BL.Platform.Orchestration.HospitalRadDevicePayload>();
			foreach (var p in raw)
			{
				if (string.IsNullOrWhiteSpace(p)) continue;
				try { if (System.Text.Json.JsonSerializer.Deserialize<CrossBuy.BL.Platform.Orchestration.HospitalRadDevicePayload>(p, web) is { } d) list.Add(d); }
				catch (System.Text.Json.JsonException) { }   // a line that does not read is left out of the trail, never shown half
			}
			return list;
		}

		/// The steps machines reported for one order, newest first (the order's card).
		public Task<List<HospitalRadPerformedStep>> OfOrderAsync(int companyId, int orderId, CancellationToken ct) =>
			_db.Set<HospitalRadPerformedStep>().AsNoTracking().Where(x => x.CompanyId == companyId && x.RadOrderId == orderId)
				.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.ID).Take(20).ToListAsync(ct);
	}

	/// How a step is recorded for a device: its own interface and key opened (and its company bound) for every message,
	/// then the service; each message written to the interface's message log.
	public static class HospitalDicomMppsFiling
	{
		public static Func<HospitalDicomStoreDevice, bool, string, DicomDataset?, CancellationToken, Task<HospitalMppsOutcome>> For(IServiceScopeFactory scopes) =>
			async (device, create, sop, ds, ct) =>
			{
				using var scope = scopes.CreateScope();
				var sp = scope.ServiceProvider;
				var (open, why) = await HospitalInterfaceInbound.OpenWhyAsync(sp, device.Interface, device.Key, new[] { HospitalInterfaceKind.ImagingWorklist }, ct);
				if (open == null) return new(DicomStatus.ProcessingFailure, why ?? HospitalDicomMppsRules.NotOpen);
				var m = HospitalDicomMppsRules.Read(ds);
				var svc = ActivatorUtilities.CreateInstance<HospitalRadMppsService>(sp, ActivatorUtilities.CreateInstance<HospitalRadiologyService>(sp));
				var r = create ? await svc.CreateAsync(open.Value.Ctx, device.CallingAe, sop, m, DateTime.UtcNow, ct, device.Room)
					: await svc.SetAsync(open.Value.Ctx, device.CallingAe, sop, m, DateTime.UtcNow, ct);
				await HospitalInterfaceInbound.LoggedAsync(sp, open.Value.I, HospitalInterfaceChannel.Dicom, HospitalDicomMppsRules.Control(m.Accession, sop),
					r.Ok ? "AA" : "AR", r.Ok ? (create ? "Exam started" : "Exam " + (HospitalDicomMppsRules.State(m.State) ?? HospitalRadMppsState.InProgress).ToLowerInvariant()) : r.Error, ct);
				return r;
			};
	}
}
