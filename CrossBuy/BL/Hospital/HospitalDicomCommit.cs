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
	// HOSPITAL SQL-166 (p115) — AN IMAGING MACHINE ASKS WHETHER ITS PICTURES ARE KEPT (DICOM STORAGE COMMITMENT).
	//
	// A machine sends its pictures to the store port (SQL-146) and keeps its own copies until the receiver says it holds
	// them. On the same port it asks (Storage Commitment Push Model, N-ACTION 1 on the well-known instance
	// 1.2.840.10008.1.20.1.1) naming each picture by SOP Class + SOP Instance UID under one Transaction UID. The N-ACTION
	// is answered at once (Success = «asked», as the standard has it) and the question is queued; the answer - which
	// pictures are kept and which are not - goes back later as an N-EVENT-REPORT (B2's worker).
	//
	// WHO IS ASKING. The store port's rule: only a configured device (calling AE + its own ImagingWorklist interface and
	// key); the key is checked and the interface's company is bound BEFORE anything is recorded.
	//
	// WHAT COUNTS AS KEPT (CheckAsync), every query naming the bound company:
	//   · a picture of THIS company (another company's picture with the same UID is «not kept», and nothing of it is read),
	//     on an imaging order of this company, filed from a device or a person (never an earlier study brought from the
	//     archive: the machine did not send it); when the machine names its exam step (MPPS), on that step's order;
	//   · its file is where the File Manager says (the current version of the picture's document on its own order);
	//   · its size is the size filed (the image row and the document version both);
	//   · its bytes hash to the SHA-256 computed from the very bytes filed (SQL-166); a picture filed before SQL-166 has
	//     no hash and is checked by re-reading its DICOM header instead;
	//   · its header names the SOP Class and SOP Instance UID the machine asked about.
	// Anything else is «not kept», with a short reason kept here (FailReason) and never sent to the machine as text.
	//
	// LIMITS. At most 500 pictures in one question (more: N-ACTION 0x0213 Resource limitation, logged, the question kept
	// as Refused so it is seen). The UIDs must be DICOM UIDs (≤ 64 characters, digits and dots).
	// ==========================================================================================

	/// What a machine asked: its transaction, the pictures (class, instance) in the order asked, the exam step it names.
	public sealed record HospitalCommitAsk(string? TransactionUid, IReadOnlyList<(string SopClass, string SopInstance)> Pictures, string? StepUid);

	public static class HospitalDicomCommitRules
	{
		public const int Cap = 500;
		public const string NotOpen = HospitalDicomStoreRules.NotOpen;
		public const string Failed = "The question could not be recorded";
		public const string NoTransaction = "The request names no Transaction UID";
		public const string NoPictures = "The request names no picture";
		public const string NotUid = "A UID in the request is not a DICOM UID";
		public const string TooMany = "More than 500 pictures in one request: ask again in parts";
		public const string WrongInstance = "Storage Commitment is asked of instance 1.2.840.10008.1.20.1.1";
		public const string WrongAction = "Only action 1 (request storage commitment) is known";

		/// The well-known SOP Instance of the Push Model (PS3.4 J.3.1) and its one action.
		public const string Instance = "1.2.840.10008.1.20.1.1";
		public const ushort RequestAction = 1;

		/// Why a picture was not kept (HospitalRadCommitItems.FailReason, ≤ 16 characters).
		public static class Why
		{
			public const string NotHere = "NotHere";        // no picture of this company with that UID (or an earlier study's)
			public const string OtherOrder = "OtherOrder";  // on another order than the exam step the machine named
			public const string NoFile = "NoFile";          // nothing where the File Manager says
			public const string Size = "Size";              // not the size filed
			public const string Hash = "Hash";              // not the bytes filed
			public const string Header = "Header";          // the file does not read as the picture asked about
			public const string Class = "Class";            // the file is another SOP Class than the one asked about
			public static readonly IReadOnlyList<string> All = new[] { NotHere, OtherOrder, NoFile, Size, Hash, Header, Class };
		}

		/// The DICOM Failure Reason (PS3.3 C.14.1.1) the machine is told for a picture not kept: «no such object» when we
		/// hold no such picture of its company, a class conflict, else a processing failure.
		public static ushort FailureReason(string? why) => why switch
		{
			Why.NotHere or Why.OtherOrder => 0x0112,
			Why.Class => 0x0119,
			_ => 0x0110,
		};

		/// A DICOM UID: 1-64 characters, digit groups separated by single dots.
		public static bool IsUid(string? s) => s is { Length: >= 1 and <= 64 } && s[0] != '.' && s[^1] != '.' && !s.Contains("..") && s.All(c => c is >= '0' and <= '9' or '.');

		/// The N-ACTION itself, before anything is read: the Push Model's well-known instance and its one action.
		public static HospitalMppsOutcome? Asked(string? instance, ushort actionType) =>
			!string.Equals(instance?.Trim(), Instance, StringComparison.Ordinal) ? new(DicomStatus.NoSuchObjectInstance, WrongInstance)
			: actionType != RequestAction ? new(DicomStatus.NoSuchActionType, WrongAction)
			: null;

		public static HospitalCommitAsk Read(DicomDataset? ds)
		{
			var list = new List<(string, string)>();
			if (ds == null) return new(null, list, null);
			string? T(DicomDataset d, DicomTag t) => d.GetSingleValueOrDefault<string?>(t, null)?.Trim();
			if (ds.TryGetSequence(DicomTag.ReferencedSOPSequence, out var seq))
				foreach (var item in seq.Items) list.Add((T(item, DicomTag.ReferencedSOPClassUID) ?? "", T(item, DicomTag.ReferencedSOPInstanceUID) ?? ""));
			string? step = ds.TryGetSequence(DicomTag.ReferencedPerformedProcedureStepSequence, out var ps) && ps.Items.Count > 0
				? T(ps.Items[0], DicomTag.ReferencedSOPInstanceUID) : null;
			return new(T(ds, DicomTag.TransactionUID), list, string.IsNullOrEmpty(step) ? null : step);
		}

		/// Whether a question may be recorded: null = yes; else the N-ACTION status and why. The cap is checked on the
		/// pictures as asked (before duplicates are dropped), so a machine cannot pass it by repeating one picture.
		public static HospitalMppsOutcome? Refusal(HospitalCommitAsk a)
		{
			if (string.IsNullOrEmpty(a.TransactionUid)) return new(DicomStatus.MissingAttribute, NoTransaction);
			if (a.Pictures.Count == 0) return new(DicomStatus.MissingAttribute, NoPictures);
			if (a.Pictures.Count > Cap) return new(DicomStatus.ResourceLimitation, TooMany);
			if (!IsUid(a.TransactionUid) || (a.StepUid != null && !IsUid(a.StepUid)) || a.Pictures.Any(p => !IsUid(p.SopClass) || !IsUid(p.SopInstance)))
				return new(DicomStatus.InvalidAttributeValue, NotUid);
			return null;
		}

		/// The pictures to record: each SOP Instance once, the first time it was named.
		public static List<(string SopClass, string SopInstance)> Distinct(IEnumerable<(string SopClass, string SopInstance)> pictures)
		{
			var seen = new HashSet<string>(StringComparer.Ordinal);
			return pictures.Where(p => seen.Add(p.SopInstance)).ToList();
		}

		/// The proof that a stored file is the picture asked about: null = kept, else why not (Why). bytes: the stored
		/// file as read (null: nothing there); storedSize: the File Manager version's size (null: a picture not yet moved);
		/// filedSize and filedSha: what the picture's row says was filed (filedSha null: filed before SQL-166).
		public static string? Proof(byte[]? bytes, long? storedSize, int filedSize, string? filedSha, string askedClass, string askedInstance)
		{
			if (bytes == null) return Why.NoFile;
			if (bytes.Length != filedSize || (storedSize is long s && s != bytes.Length)) return Why.Size;
			if (filedSha != null && !string.Equals(HospitalRadImageRules.Sha256(bytes), filedSha, StringComparison.Ordinal)) return Why.Hash;
			var head = HospitalRadImageRules.ReadHeader(new MemoryStream(bytes, writable: false));
			if (head == null || !string.Equals(head.SopInstanceUid, askedInstance, StringComparison.Ordinal)) return Why.Header;
			if (!string.Equals(head.SopClassUid, askedClass, StringComparison.Ordinal)) return Why.Class;
			return null;
		}

		/// The interface log's message id: the transaction, cut to the column (60).
		public static string Control(string? tx) => HospitalDicomMppsRules.Clip(string.IsNullOrEmpty(tx) ? "commit" : "commit " + tx, 60)!;
	}

	/// Records a machine's questions and checks its pictures, in the bound company. Every query on the commit tables, the
	/// pictures and the orders names CompanyId.
	public sealed class HospitalRadCommitService
	{
		private readonly CrossDbContext _db;
		private readonly IDocumentStorage _storage;

		public HospitalRadCommitService(CrossDbContext db, IDocumentStorage storage) { _db = db; _storage = storage; }

		/// A question the machine may not ask (the cap): kept as Refused, with no pictures, so it is seen. The same
		/// transaction asked again is not kept twice.
		public async Task RefuseAsync(BusinessContext ctx, string callingAe, HospitalCommitAsk a, string why, DateTime nowUtc, CancellationToken ct)
		{
			int co = ctx.CompanyId; var ae = callingAe.Trim(); var tx = HospitalDicomMppsRules.Clip(a.TransactionUid, 64)!;
			if (await _db.Set<HospitalRadCommitRequest>().AsNoTracking().AnyAsync(x => x.CompanyId == co && x.CallingAe == ae && x.TransactionUid == tx, ct)) return;
			_db.Set<HospitalRadCommitRequest>().Add(new HospitalRadCommitRequest
			{
				CompanyId = co, CallingAe = ae, TransactionUid = tx, RequestedCount = a.Pictures.Count, State = HospitalRadCommitState.Refused,
				Refusal = HospitalDicomMppsRules.Clip(why, 200), CreatedAt = nowUtc, UpdatedAt = nowUtc,
			});
			try { await _db.SaveChangesAsync(ct); }
			catch (DbUpdateException) { _db.ChangeTracker.Clear(); }   // the same question recorded by another association meanwhile
		}

		/// Queues a question (Refusal already passed). Asked again under the same transaction: answered again (queued anew),
		/// never recorded twice.
		public async Task<HospitalMppsOutcome> QueueAsync(BusinessContext ctx, string callingAe, HospitalCommitAsk a, DateTime nowUtc, CancellationToken ct)
		{
			int co = ctx.CompanyId; var ae = callingAe.Trim(); var tx = a.TransactionUid!;
			var again = await _db.Set<HospitalRadCommitRequest>().FirstOrDefaultAsync(x => x.CompanyId == co && x.CallingAe == ae && x.TransactionUid == tx, ct);
			if (again is { State: HospitalRadCommitState.Refused })
			{
				// refused before (too many pictures) and now asked within the limit: the refusal gives way to the question
				_db.Remove(again); await _db.SaveChangesAsync(ct); again = null;
			}
			if (again != null)
			{
				again.State = HospitalRadCommitState.Queued; again.Attempts = 0; again.NextTryAt = nowUtc; again.UpdatedAt = nowUtc;
				await _db.SaveChangesAsync(ct);
				return HospitalMppsOutcome.Success;
			}
			int? order = a.StepUid == null ? null : await _db.Set<HospitalRadPerformedStep>().AsNoTracking()
				.Where(x => x.CompanyId == co && x.SopInstanceUid == a.StepUid).Select(x => (int?)x.RadOrderId).FirstOrDefaultAsync(ct);
			var pictures = HospitalDicomCommitRules.Distinct(a.Pictures);
			var rq = new HospitalRadCommitRequest
			{
				CompanyId = co, RadOrderId = order, CallingAe = ae, TransactionUid = tx, RequestedCount = pictures.Count,
				State = HospitalRadCommitState.Queued, NextTryAt = nowUtc, CreatedAt = nowUtc, UpdatedAt = nowUtc,
			};
			_db.Set<HospitalRadCommitRequest>().Add(rq);
			try
			{
				await _db.SaveChangesAsync(ct);
				foreach (var p in pictures)
					_db.Set<HospitalRadCommitItem>().Add(new HospitalRadCommitItem { CompanyId = co, RequestId = rq.ID, SopClassUid = p.SopClass, SopInstanceUid = p.SopInstance });
				await _db.SaveChangesAsync(ct);
			}
			catch (DbUpdateException)
			{
				_db.ChangeTracker.Clear();
				// the same question recorded by another association meanwhile: that one is answered; a half-written one is removed
				int written = rq.ID;
				if (written > 0) await _db.Set<HospitalRadCommitRequest>().Where(x => x.CompanyId == co && x.ID == written).ExecuteDeleteAsync(ct);
				return await _db.Set<HospitalRadCommitRequest>().AsNoTracking().AnyAsync(x => x.CompanyId == co && x.CallingAe == ae && x.TransactionUid == tx, ct)
					? HospitalMppsOutcome.Success : new(DicomStatus.ProcessingFailure, HospitalDicomCommitRules.Failed);
			}
			return HospitalMppsOutcome.Success;
		}

		/// Checks every picture of one question and records the answers and the counts (B2's worker then sends them).
		/// Null: no such question in this company. The files are read one at a time.
		public async Task<(int Committed, int Failed)?> CheckAsync(BusinessContext ctx, int requestId, CancellationToken ct)
		{
			int co = ctx.CompanyId;
			var rq = await _db.Set<HospitalRadCommitRequest>().FirstOrDefaultAsync(x => x.CompanyId == co && x.ID == requestId, ct);
			if (rq == null) return null;
			var items = await _db.Set<HospitalRadCommitItem>().Where(x => x.CompanyId == co && x.RequestId == rq.ID).OrderBy(x => x.ID).ToListAsync(ct);
			var sops = items.Select(i => i.SopInstanceUid).ToList();
			// this company's own pictures on this company's orders, never an earlier study brought from the archive
			var images = await (from i in _db.Set<HospitalRadImage>().AsNoTracking()
								join o in _db.HospitalRadOrders.AsNoTracking() on i.RadOrderId equals o.ID
								where i.CompanyId == co && o.CompanyId == co && i.PriorStudyId == null && i.DicomSopInstanceUid != null && sops.Contains(i.DicomSopInstanceUid)
								select i).ToListAsync(ct);
			var bySop = images.GroupBy(i => i.DicomSopInstanceUid!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
			foreach (var item in items)
			{
				string? why;
				if (!bySop.TryGetValue(item.SopInstanceUid, out var img)) { why = HospitalDicomCommitRules.Why.NotHere; item.ImageId = null; }
				else
				{
					item.ImageId = img.ID;
					why = rq.RadOrderId is int on && img.RadOrderId != on ? HospitalDicomCommitRules.Why.OtherOrder : await ProveAsync(img, item, ct);
				}
				item.Result = why == null ? HospitalRadCommitResult.Committed : HospitalRadCommitResult.Failed;
				item.FailReason = why;
			}
			int kept = items.Count(i => i.Result == HospitalRadCommitResult.Committed);
			rq.CommittedCount = kept; rq.FailedCount = items.Count - kept;
			// the order the card shows it on: the step's, else the one every kept picture is on
			if (rq.RadOrderId == null)
			{
				var orders = items.Where(i => i.Result == HospitalRadCommitResult.Committed && i.ImageId != null).Select(i => bySop[i.SopInstanceUid].RadOrderId).Distinct().ToList();
				if (orders.Count == 1) rq.RadOrderId = orders[0];
			}
			rq.UpdatedAt = DateTime.UtcNow;
			await _db.SaveChangesAsync(ct);
			return (kept, items.Count - kept);
		}

		private async Task<string?> ProveAsync(HospitalRadImage img, HospitalRadCommitItem item, CancellationToken ct)
		{
			if (await HospitalRadImageService.StoredAsync(_db, img, ct) is not { } f) return HospitalDicomCommitRules.Why.NoFile;
			byte[]? bytes = null;
			try
			{
				await using var s = await _storage.OpenReadAsync(f.Key, ct);
				if (s != null)
				{
					var buffer = new MemoryStream();
					// never more than a picture may be (one byte over is enough to say «not the size filed»)
					var chunk = new byte[81920]; int n;
					while ((n = await s.ReadAsync(chunk, ct)) > 0)
					{
						buffer.Write(chunk, 0, n);
						if (buffer.Length > HospitalRadImageRules.DicomMaxBytes) return HospitalDicomCommitRules.Why.Size;
					}
					bytes = buffer.ToArray();
				}
			}
			catch (IOException) { bytes = null; }
			return HospitalDicomCommitRules.Proof(bytes, f.Size, img.SizeBytes, img.Sha256, item.SopClassUid, item.SopInstanceUid);
		}

		/// The questions about one order's pictures, newest first (B3's card).
		public Task<List<HospitalRadCommitRequest>> OfOrderAsync(int companyId, int orderId, CancellationToken ct) =>
			_db.Set<HospitalRadCommitRequest>().AsNoTracking().Where(x => x.CompanyId == companyId && x.RadOrderId == orderId)
				.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.ID).Take(20).ToListAsync(ct);
	}

	/// How a question is recorded for a device: its own interface and key opened (and its company bound) for every
	/// message, then the service; each message written to the interface's message log (counts only, never the UIDs).
	public static class HospitalDicomCommitFiling
	{
		public static Func<HospitalDicomStoreDevice, DicomDataset?, CancellationToken, Task<HospitalMppsOutcome>> For(IServiceScopeFactory scopes) =>
			async (device, ds, ct) =>
			{
				using var scope = scopes.CreateScope();
				var sp = scope.ServiceProvider;
				var (open, why) = await HospitalInterfaceInbound.OpenWhyAsync(sp, device.Interface, device.Key, new[] { HospitalInterfaceKind.ImagingWorklist }, ct);
				if (open == null) return new(DicomStatus.ProcessingFailure, why ?? HospitalDicomCommitRules.NotOpen);
				var a = HospitalDicomCommitRules.Read(ds);
				var svc = ActivatorUtilities.CreateInstance<HospitalRadCommitService>(sp);
				var refusal = HospitalDicomCommitRules.Refusal(a);
				if (refusal != null && refusal.Status.Code == DicomStatus.ResourceLimitation.Code) await svc.RefuseAsync(open.Value.Ctx, device.CallingAe, a, refusal.Error!, DateTime.UtcNow, ct);
				var r = refusal ?? await svc.QueueAsync(open.Value.Ctx, device.CallingAe, a, DateTime.UtcNow, ct);
				await HospitalInterfaceInbound.LoggedAsync(sp, open.Value.I, HospitalInterfaceChannel.Dicom, HospitalDicomCommitRules.Control(a.TransactionUid),
					r.Ok ? "AA" : "AR", r.Ok ? "Commitment asked for " + a.Pictures.Count + " picture(s)" : r.Error + " (" + a.Pictures.Count + " picture(s))", ct);
				return r;
			};
	}
}
