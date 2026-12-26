using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL H198 — an analyser's results (HL7 v2 ORU^R01) filed on their order. The rules:
	//   · the order is the one whose accession number the message names (OBR-2, else OBR-3); a verified order is locked;
	//     a specimen never collected is refused; a collected one is received in the lab as the device has it;
	//   · each result is placed on an analyte of the order's test — by the device's code linked on the devices screen,
	//     else by the analyte's own code; a result not final (OBX-11 other than F or C), with an unknown code, or in
	//     other units than the analyte's is not filed and is named in the message's detail;
	//   · what is filed MERGES with what the bench already entered (a partial panel never clears the rest), and goes
	//     through the bench's own entry (flags, critical values): RESULTED, never verified — the specialist verifies;
	//   · every message is kept as it came, once: the same device and control id again is a duplicate and changes nothing.
	// ==========================================================================================
	public sealed record HospitalDeviceReceipt(int MessageId, string Status, int Applied, string? Detail, string Ack);
	public sealed record HospitalDeviceMessageRow(HospitalDeviceMessage Message, string? Patient, string? PatientEn, string? Test, string? TestEn);

	/// p122 B2: an analyte an analyser has no code for, while it has codes for other analytes of the same test.
	public sealed record HospitalMissingCode(string Device, int AnalyteId, string Code, string Name, string NameEn, string Test);

	/// p124e: a device code linked to an analyte, with who linked it and when (the map's own columns).
	public sealed record HospitalDeviceMapRow(int Id, string Device, string Code, string AnalyteCode, string Name, string NameEn, string? By, DateTime At);

	public static class HospitalLabDeviceRules
	{
		/// p122 B2: for each analyser with codes, the active analytes of the tests it has codes in that it has no code for
		/// itself (an analyser asking for that test is never sent them). Only this company's maps and analytes count.
		public static List<(string Device, HospitalLabAnalyte Analyte)> Missing(int companyId, IEnumerable<HospitalDeviceCodeMap> maps, IEnumerable<HospitalLabAnalyte> analytes)
		{
			var mine = analytes.Where(a => a.CompanyId == companyId && a.IsActive).ToList();
			var byId = mine.ToDictionary(a => a.ID);
			var result = new List<(string, HospitalLabAnalyte)>();
			foreach (var d in maps.Where(m => m.CompanyId == companyId && byId.ContainsKey(m.AnalyteId)).GroupBy(m => m.Device, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
			{
				var have = d.Select(m => m.AnalyteId).ToHashSet();
				var tests = have.Select(id => byId[id].ServiceId).ToHashSet();
				foreach (var a in mine.Where(a => tests.Contains(a.ServiceId) && !have.Contains(a.ID)).OrderBy(a => a.ServiceId).ThenBy(a => a.SortOrder).ThenBy(a => a.ID))
					result.Add((d.First().Device, a));
			}
			return result;
		}

		/// p122d: a device message receives a collected specimen in the lab only when it files a result of it; a message
		/// that files nothing (every code unknown, not final, other units) leaves the order as it was.
		public static bool ReceivesSpecimen(string status, int applied) => status == HospitalLabStatus.Collected && applied > 0;

		public static string Status(int applied, int skipped) =>
			applied == 0 ? HospitalDeviceMessageStatus.Refused : skipped == 0 ? HospitalDeviceMessageStatus.Accepted : HospitalDeviceMessageStatus.Partial;

		public static bool SameUnit(string? device, string? analyte) =>
			string.IsNullOrWhiteSpace(device) || string.IsNullOrWhiteSpace(analyte) || Unit(device) == Unit(analyte);

		/// SQL-130: a unit as either hand writes it. The laboratory writes "x10⁹/L", an analyser "10*9/L", "10^9/L" or
		/// "10E9/L": the same unit. Case and spaces never count; a superscript power, "*", "E" and a leading "x" before the
		/// 10 are one notation; µ, μ and "mc" are one micro. Nothing else is equated: 10^3/uL is not taken for 10^9/L, and
		/// mg/dL is not mmol/L (a different quantity stays a different unit; the analyte's unit decides).
		public static string Unit(string unit)
		{
			var sb = new System.Text.StringBuilder(); bool sup = false;
			foreach (var ch in unit.Trim())
			{
				int d = "⁰¹²³⁴⁵⁶⁷⁸⁹".IndexOf(ch);
				if (d >= 0) { if (!sup) sb.Append('^'); sb.Append((char)('0' + d)); sup = true; continue; }
				sup = false;
				if (char.IsWhiteSpace(ch)) continue;
				sb.Append(ch switch { '×' => 'x', 'µ' or 'μ' => 'u', _ => char.ToLowerInvariant(ch) });
			}
			var s = System.Text.RegularExpressions.Regex.Replace(sb.ToString(), @"^x(?=10)", "");
			s = System.Text.RegularExpressions.Regex.Replace(s, @"(?<![0-9])10(?:\*\*|\*|e)(?=[0-9])", "10^");
			return s.Replace("mcl", "ul").Replace("mcg", "ug");
		}
	}

	public sealed class HospitalLabDeviceService
	{
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		private readonly HospitalLabService _lab;
		public HospitalLabDeviceService(CrossDbContext db, IHospitalAccessService access, HospitalLabService lab) { _db = db; _access = access; _lab = lab; }

		private IQueryable<HospitalDeviceMessage> Messages(BusinessContext ctx) => _db.Set<HospitalDeviceMessage>().Where(x => x.CompanyId == ctx.CompanyId);
		private IQueryable<HospitalDeviceCodeMap> Maps(BusinessContext ctx) => _db.Set<HospitalDeviceCodeMap>().Where(x => x.CompanyId == ctx.CompanyId);
		private static string Clip(string? s, int n) => string.IsNullOrEmpty(s) ? "" : s.Length <= n ? s : s[..n];

		/// p124c: patientIds, the patient an OUL^R22 named (PID-3) for a specimen it split off; an ORU^R01 names its own.
		public async Task<HospitalResult> ReceiveAsync(BusinessContext ctx, string? raw, int? employeeId, DateTime nowUtc, CancellationToken ct = default, bool again = false, IReadOnlyList<string>? patientIds = null)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Lab, null, ct)) return HospitalResult.Fail("forbidden");
			var (msg, why) = HospitalHl7.ParseOru(raw);
			var row = new HospitalDeviceMessage { CompanyId = ctx.CompanyId, Raw = raw ?? "", ReceivedAt = nowUtc, ReceivedByEmployeeId = employeeId,
				Device = Clip(msg?.Device ?? "?", 60), MessageId = Clip(msg?.MessageId ?? "?", 60) };
			HospitalResult Done(string status, int applied, string? detail)
			{
				row.Status = status; row.Applied = applied; row.Detail = detail == null ? null : Clip(detail, 500);
				_db.Add(row);
				return HospitalResult.Success(0);
			}
			if (msg == null) { Done(HospitalDeviceMessageStatus.Refused, 0, why); await _db.SaveChangesAsync(ct); return HospitalResult.Success(row.ID); }
			if (!again && await Messages(ctx).AnyAsync(x => x.Device == row.Device && x.MessageId == row.MessageId && x.Status != HospitalDeviceMessageStatus.Refused && x.Status != HospitalDeviceMessageStatus.Duplicate, ct))
			{ Done(HospitalDeviceMessageStatus.Duplicate, 0, "Already received: nothing changed"); await _db.SaveChangesAsync(ct); return HospitalResult.Success(row.ID); }

			var acc = new[] { msg.Placer, msg.Filler }.Where(x => !string.IsNullOrEmpty(x)).ToList();
			var order = await _db.HospitalLabOrders.FirstOrDefaultAsync(o => o.CompanyId == ctx.CompanyId && acc.Contains(o.AccessionNo), ct);
			row.AccessionNo = Clip(msg.Placer ?? msg.Filler, 30); row.LabOrderId = order?.ID;
			// p124c: a message naming a patient (PID-3) other than the order's files nothing, whichever way it came
			var ids = patientIds ?? msg.PatientIds;
			string? mrn = order == null || ids is not { Count: > 0 } ? null
				: await _db.HospitalPatients.AsNoTracking().Where(p => p.CompanyId == ctx.CompanyId && p.ID == order.PatientId).Select(p => p.Mrn).FirstOrDefaultAsync(ct);
			var former = order != null && HospitalHl7.PatientDiffers(ids, mrn) ? await FormerMrnsAsync(ctx.CompanyId, order.PatientId, ct) : null;   // a file merged into this patient: the same person
			string? refuse = order == null ? "No order has this accession number"
				: HospitalHl7.PatientDiffers(ids, mrn, former) ? HospitalHl7.PatientMismatch
				: order.Status == HospitalLabStatus.Verified ? "This result is verified and locked"
				: order.Status == HospitalLabStatus.Ordered ? "The specimen was never collected" : null;
			if (refuse != null) { Done(HospitalDeviceMessageStatus.Refused, 0, refuse); await _db.SaveChangesAsync(ct); return HospitalResult.Success(row.ID); }

			var analytes = await _db.HospitalLabAnalytes.AsNoTracking().Where(a => a.CompanyId == ctx.CompanyId && a.ServiceId == order!.ServiceId && a.IsActive).ToListAsync(ct);
			var maps = await Maps(ctx).AsNoTracking().Where(m => m.Device == row.Device).ToListAsync(ct);
			var existing = await _db.HospitalLabResults.AsNoTracking().Where(r => r.CompanyId == ctx.CompanyId && r.LabOrderId == order.ID).ToListAsync(ct);
			var values = existing.ToDictionary(r => r.AnalyteId, r => (string?)(r.Value is decimal v ? v.ToString(System.Globalization.CultureInfo.InvariantCulture) : r.TextValue));
			var skipped = new List<string>(); int applied = 0;
			foreach (var o in msg.Results)
			{
				var mapped = maps.FirstOrDefault(m => string.Equals(m.DeviceCode, o.Code, StringComparison.OrdinalIgnoreCase))?.AnalyteId;
				var a = analytes.FirstOrDefault(x => x.ID == mapped) ?? analytes.FirstOrDefault(x => string.Equals(x.Code, o.Code, StringComparison.OrdinalIgnoreCase));
				switch (HospitalHl7TesterRules.LabProblem(o, a))   // the interface screen's message tester judges a line through the same rule
				{
					case HospitalObxProblem.NotFinal: skipped.Add(o.Code + " (not final)"); continue;
					case HospitalObxProblem.NotRecognised: skipped.Add(o.Code + " (unknown code)"); continue;
					case HospitalObxProblem.UnitDiffers: skipped.Add(o.Code + " (unit " + o.Units + " → " + a!.Unit + ")"); continue;   // no comma inside: the list is comma-separated
				}
				values[a!.ID] = o.Value; applied++;
			}
			if (applied > 0)
			{
				// p122d: the specimen is received in the lab only with a result filed from it, in one transaction with the
				// results. A refused message changes nothing (live: a message whose every code was unknown marked a collected
				// order «Received», and the analyser's own query then took it as ready).
				HospitalResult? failed = null;
				await using (var tx = await ScopedTx.BeginOrJoinAsync(_db))
				{
					if (HospitalLabDeviceRules.ReceivesSpecimen(order!.Status, applied))
					{
						var rec = await _lab.ReceiveAsync(ctx, order.ID, employeeId, nowUtc, ct);   // the device has the specimen and a result of it: it is in the lab
						if (!rec.Ok) failed = rec;
					}
					if (failed == null)
					{
						var saved = await _lab.SaveResultsAsync(ctx, order.ID, values, order.Comment, employeeId, nowUtc, ct);
						if (!saved.Ok) failed = saved;
					}
					if (failed == null) await tx.CommitAsync(); else await tx.RollbackAsync();
				}
				if (failed != null) { _db.ChangeTracker.Clear(); Done(HospitalDeviceMessageStatus.Refused, 0, failed.Error); await _db.SaveChangesAsync(ct); return HospitalResult.Success(row.ID); }
			}
			Done(HospitalLabDeviceRules.Status(applied, skipped.Count), applied, skipped.Count == 0 ? null : string.Join(", ", skipped));
			await _db.SaveChangesAsync(ct);
			return HospitalResult.Success(row.ID);
		}

		/// p124c: the file numbers merged into a patient, through merges of merges (at most five steps), this company's only.
		private async Task<IReadOnlyList<string>> FormerMrnsAsync(int companyId, int patientId, CancellationToken ct)
		{
			var mrns = new List<string>(); var seen = new HashSet<int> { patientId }; var frontier = new List<int> { patientId };
			try
			{
				for (int step = 0; step < 5 && frontier.Count > 0; step++)
				{
					var rows = await _db.Set<HospitalPatientMerge>().AsNoTracking().Where(m => m.CompanyId == companyId && frontier.Contains(m.SurvivorPatientId))
						.Select(m => new { m.MergedPatientId, m.MergedMrn }).ToListAsync(ct);
					mrns.AddRange(rows.Select(x => x.MergedMrn).Where(x => !string.IsNullOrEmpty(x)));
					frontier = rows.Select(x => x.MergedPatientId).Where(seen.Add).ToList();
				}
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { }   // merges not installed: no former numbers
			return mrns;
		}

		/// A stored message applied again — after its device codes were linked: a new row, the same rules, no duplicate check.
		public async Task<HospitalResult> ApplyAgainAsync(BusinessContext ctx, int id, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			var m = await Messages(ctx).AsNoTracking().FirstOrDefaultAsync(x => x.ID == id, ct);
			if (m == null) return HospitalResult.Fail("not_found");
			if (m.Status is HospitalDeviceMessageStatus.Accepted or HospitalDeviceMessageStatus.Duplicate) return HospitalResult.Fail("This message was applied in full");
			if (m.Detail == HospitalHl7.PatientMismatch) return HospitalResult.Fail(HospitalHl7.PatientMismatch);   // p124c: never filed on another patient by a second try
			return await ReceiveAsync(ctx, m.Raw, employeeId, nowUtc, ct, again: true);
		}

		/// The acknowledgement for a stored message.
		public async Task<HospitalDeviceReceipt?> ReceiptAsync(BusinessContext ctx, int id, DateTime nowUtc, CancellationToken ct = default)
		{
			var m = await Messages(ctx).AsNoTracking().FirstOrDefaultAsync(x => x.ID == id, ct);
			if (m == null) return null;
			string code = m.Status is HospitalDeviceMessageStatus.Accepted or HospitalDeviceMessageStatus.Duplicate ? "AA" : m.Status == HospitalDeviceMessageStatus.Partial ? "AE" : "AR";
			return new HospitalDeviceReceipt(m.ID, m.Status, m.Applied, m.Detail, HospitalHl7.Ack(m.Device, m.MessageId, code, m.Detail, nowUtc));
		}

		/// A device's code linked to an analyte (the bench's or the manager's).
		public async Task<HospitalResult> MapAsync(BusinessContext ctx, string? device, string? code, int analyteId, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Lab, null, ct)) return HospitalResult.Fail("forbidden");
			device = device?.Trim(); code = code?.Trim();
			if (string.IsNullOrEmpty(device) || string.IsNullOrEmpty(code) || device.Length > 60 || code.Length > 40) return HospitalResult.Fail("Name the device and its code");
			if (!await _db.HospitalLabAnalytes.AnyAsync(a => a.ID == analyteId && a.CompanyId == ctx.CompanyId, ct)) return HospitalResult.Fail("not_found");
			var m = await Maps(ctx).FirstOrDefaultAsync(x => x.Device == device && x.DeviceCode == code, ct);
			// p124e: a code is never moved to another analyte in place (a wrong link files wrong results, and a move left no
			// trail): it is unlinked first, with its reason in the security log, then linked again
			if (m != null && m.AnalyteId != analyteId)
			{
				var now = await _db.HospitalLabAnalytes.AsNoTracking().Where(a => a.ID == m.AnalyteId && a.CompanyId == ctx.CompanyId).Select(a => a.Code).FirstOrDefaultAsync(ct);
				return HospitalResult.Fail(MovedRefusal, code, now ?? "?");
			}
			if (m != null) return HospitalResult.Success(m.ID);
			m = new HospitalDeviceCodeMap { CompanyId = ctx.CompanyId, Device = device, DeviceCode = code, AnalyteId = analyteId, CreatedAt = nowUtc, CreatedByEmployeeId = employeeId };
			_db.Add(m);
			await _db.SaveChangesAsync(ct);
			return HospitalResult.Success(m.ID);
		}

		public const string MovedRefusal = "The code {0} is linked to {1}; unlink it first";
		public const string UnlinkReason = "Write why the code is unlinked (5 to 400 characters)";
		public const string UnlinkScope = "HospitalDeviceCodeMap";

		/// p124e: a device code unlinked from its analyte. A code linked to the wrong analyte files wrong results, so the lab
		/// can undo a link; the reason is required and one dbo.SecurityAuditLog row (ControlChangeAudit, append-only) says who,
		/// when, which code from which analyte and why, in the same save. Results already filed stay as they are; the code
		/// is unknown in the messages that come after, until it is linked again.
		public async Task<HospitalResult> UnlinkAsync(BusinessContext ctx, int mapId, string? reason, string? ip, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Lab, null, ct)) return HospitalResult.Fail("forbidden");
			var m = await Maps(ctx).FirstOrDefaultAsync(x => x.ID == mapId, ct);
			if (m == null) return HospitalResult.Fail("not_found");
			if (CrossBuy.BL.Platform.ControlChangeAudit.ReasonRefusal(reason) != null) return HospitalResult.FailAt("reason", UnlinkReason);
			var was = await _db.HospitalLabAnalytes.AsNoTracking().Where(a => a.ID == m.AnalyteId && a.CompanyId == ctx.CompanyId).Select(a => a.Code).FirstOrDefaultAsync(ct);
			_db.Remove(m);
			_db.SecurityAuditLog.Add(CrossBuy.BL.Platform.ControlChangeAudit.Entry(ctx.CompanyId, UnlinkScope, ctx.EmployeeId, null,
				new[] { new CrossBuy.BL.Platform.ControlChangeAudit.Change(m.Device + " " + m.DeviceCode, was ?? "#" + m.AnalyteId, null) }, reason, ip));
			await _db.SaveChangesAsync(ct);
			return HospitalResult.Success(m.ID);
		}

		/// p124e: the codes linked, searched by analyser, code or analyte, a page at a time.
		public async Task<(IReadOnlyList<HospitalDeviceMapRow> Rows, int Total)> MapsAsync(BusinessContext ctx, string? q, int page, int size, CancellationToken ct = default)
		{
			try
			{
				var query = from m in Maps(ctx).AsNoTracking()
							join a in _db.HospitalLabAnalytes.AsNoTracking() on m.AnalyteId equals a.ID
							join e0 in _db.Employee.AsNoTracking() on m.CreatedByEmployeeId equals e0.ID into ee
							from e in ee.DefaultIfEmpty()
							where a.CompanyId == ctx.CompanyId
							select new { m, a, e };
				if (!string.IsNullOrWhiteSpace(q)) { var t = q.Trim(); query = query.Where(x => x.m.Device.Contains(t) || x.m.DeviceCode.Contains(t) || x.a.Code.Contains(t) || x.a.Name.Contains(t) || x.a.NameEn.Contains(t)); }
				int total = await query.CountAsync(ct);
				var rows = await query.OrderBy(x => x.m.Device).ThenBy(x => x.m.DeviceCode).Skip((Math.Max(1, page) - 1) * size).Take(size).ToListAsync(ct);
				return (rows.Select(x => new HospitalDeviceMapRow(x.m.ID, x.m.Device, x.m.DeviceCode, x.a.Code, x.a.Name, x.a.NameEn, x.e == null ? null : EmployeeNames.Of(x.e), x.m.CreatedAt)).ToList(), total);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return (Array.Empty<HospitalDeviceMapRow>(), 0); }
		}

		public async Task<(IReadOnlyList<HospitalDeviceMessageRow> Rows, int Total, bool Ready)> ListAsync(BusinessContext ctx, string? q, string? status, int page, int pageSize, CancellationToken ct = default)
		{
			try
			{
				var query = from m in Messages(ctx).AsNoTracking()
							join o0 in _db.HospitalLabOrders.AsNoTracking() on m.LabOrderId equals o0.ID into oo
							from o in oo.DefaultIfEmpty()
							join p0 in _db.HospitalPatients.AsNoTracking() on o.PatientId equals p0.ID into pp
							from p in pp.DefaultIfEmpty()
							select new { m, o, p };
				// the analyser messages: a restricted file keeps its accession and number, found by its exact MRN
				var mask = await HospitalNameMask.ForAsync(_db, _access, ctx, ct);
				var hidden = mask.Hidden;
				if (!string.IsNullOrWhiteSpace(status)) query = query.Where(x => x.m.Status == status);
				if (!string.IsNullOrWhiteSpace(q)) { var t = q.Trim(); query = query.Where(x => x.m.Device.Contains(t) || x.m.MessageId.Contains(t) || (x.m.AccessionNo != null && x.m.AccessionNo.Contains(t)) || (x.p != null && (hidden.Contains(x.p.ID) ? x.p.Mrn == t : x.p.Name.Contains(t) || x.p.Mrn.Contains(t)))); }
				int total = await query.CountAsync(ct);
				var rows = await query.OrderByDescending(x => x.m.ID).Skip((Math.Max(1, page) - 1) * pageSize).Take(pageSize).ToListAsync(ct);
				return (rows.Select(x => new HospitalDeviceMessageRow(x.m, x.p?.Name == null ? null : mask.Name(x.p.ID, x.p.Name), x.p?.NameEn == null ? null : mask.NameEn(x.p.ID, x.p.NameEn), x.o?.Name, x.o?.NameEn)).ToList(), total, true);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return (Array.Empty<HospitalDeviceMessageRow>(), 0, false); }
		}

		/// p122 B2: what the analysers were told about this specimen when they asked (the interface log, latest first, at
		/// most five), and whether each answer was taken. Codes and outcomes only: the log holds nothing else.
		public async Task<IReadOnlyList<HospitalAstmAsk>> AsksAsync(BusinessContext ctx, string? accession, CancellationToken ct = default)
		{
			if (string.IsNullOrWhiteSpace(accession)) return Array.Empty<HospitalAstmAsk>();
			string key = accession + ": "; int co = ctx.CompanyId;
			try
			{
				var rows = await (from m in _db.Set<HospitalInterfaceMessage>().AsNoTracking()
								  join i in _db.Set<HospitalInterface>().AsNoTracking() on m.InterfaceId equals i.ID
								  where m.CompanyId == co && i.CompanyId == co && m.MessageId != null && m.Detail != null && m.Detail.Contains(key)
									&& ((m.Channel == HospitalInterfaceChannel.Astm && (m.MessageId.StartsWith("Q-") || m.MessageId.StartsWith(HospitalOrderDownload.Prefix)))
										|| (m.Channel == HospitalInterfaceChannel.Mllp && m.MessageId.StartsWith(HospitalOrderDownload.Prefix))   // p124 B2: sent as OML^O33
										|| (m.Channel == HospitalInterfaceChannel.Mllp && m.MessageId.StartsWith("Q-") && !m.Detail.StartsWith(key)))   // p124 B3: asked by QBP^Q11 (its answers' lines, led by the specimen, are read below)
								  orderby m.ID descending
								  select new { m.ID, m.ReceivedAt, m.MessageId, m.Detail, m.Channel, i.Name }).Take(5).ToListAsync(ct);
				if (rows.Count == 0) return Array.Empty<HospitalAstmAsk>();
				var ids = rows.Select(r => r.MessageId).Distinct().ToList(); long from = rows.Min(r => r.ID);
				var after = await _db.Set<HospitalInterfaceMessage>().AsNoTracking().Where(m => m.CompanyId == co && m.ID > from && ids.Contains(m.MessageId))
					.OrderBy(m => m.ID).Select(m => new { m.ID, m.MessageId, m.Detail, m.Ack, m.Channel }).ToListAsync(ct);
				var list = new List<HospitalAstmAsk>();
				foreach (var r in rows)
				{
					var seg = HospitalAstmQuery.Segment(r.Detail, accession);
					if (seg == null) continue;
					// lost: the next line of the same query after this one is the listener's «not taken»
					// p124 B3: one HL7 query may send several orders, each answered on its own: its answer's line is the one led
					// by this specimen (the specimen taken off)
					bool byQuery = r.Channel == HospitalInterfaceChannel.Mllp && r.MessageId!.StartsWith("Q-", StringComparison.Ordinal);
					var hit = after.FirstOrDefault(m => m.ID > r.ID && m.MessageId == r.MessageId && m.Channel == r.Channel && (!byQuery || m.Detail?.StartsWith(key, StringComparison.Ordinal) == true));
					var next = hit == null ? null : new { Detail = byQuery ? hit.Detail![key.Length..] : hit.Detail };
					list.Add(new HospitalAstmAsk(r.ReceivedAt, r.Name, seg.Value.Sent, seg.Value.NotMapped, seg.Value.Reason, next?.Detail is HospitalAstmQuery.LostText or HospitalHl7.NoOrl,
						r.MessageId!.StartsWith(HospitalOrderDownload.Prefix, StringComparison.Ordinal),   // p123 B2: sent unasked
						HospitalHl7.RefusedCodes(next?.Detail)));   // p124c: the tests the analyser refused (ORL AE/AR)
				}
				list.Reverse();   // p122d: the latest five, oldest first, as the specimen trail above them reads
				return list;
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return Array.Empty<HospitalAstmAsk>(); }
		}

		/// p123 B2: the analysers named on the analyser codes screen (the names an interface may send orders with).
		public async Task<IReadOnlyList<string>> DevicesAsync(BusinessContext ctx, CancellationToken ct = default)
		{
			try { return await Maps(ctx).AsNoTracking().Select(m => m.Device).Distinct().OrderBy(d => d).ToListAsync(ct); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return Array.Empty<string>(); }
		}

		/// p123 B2 (SQL-173): this order still waiting to be sent to an analyser unasked, or given up after MaxTries.
		public async Task<IReadOnlyList<HospitalDownloadWait>> DownloadsAsync(BusinessContext ctx, int labOrderId, CancellationToken ct = default)
		{
			int co = ctx.CompanyId; int max = HospitalOrderDownload.MaxTries;
			try
			{
				var rows = await (from w in _db.Set<HospitalInterfaceOutboxRow>().AsNoTracking()
								  join i in _db.Set<HospitalInterface>().AsNoTracking() on w.InterfaceId equals i.ID
								  where w.CompanyId == co && i.CompanyId == co && w.LabOrderId == labOrderId && w.SentAt == null
								  orderby w.ID
								  select new HospitalDownloadWait(w.CreatedAt, i.Name, w.Tries, w.Tries >= max)).ToListAsync(ct);
				return rows;
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return Array.Empty<HospitalDownloadWait>(); }
		}

		/// p122 B2: the analytes the analysers have no code for (HospitalLabDeviceRules.Missing), named with their test.
		public async Task<IReadOnlyList<HospitalMissingCode>> MissingCodesAsync(BusinessContext ctx, CancellationToken ct = default)
		{
			try
			{
				var maps = await Maps(ctx).AsNoTracking().ToListAsync(ct);
				if (maps.Count == 0) return Array.Empty<HospitalMissingCode>();
				var analytes = await _db.HospitalLabAnalytes.AsNoTracking().Where(a => a.CompanyId == ctx.CompanyId && a.IsActive).ToListAsync(ct);
				var svcIds = analytes.Select(a => a.ServiceId).Distinct().ToList();
				var tests = await _db.HospitalServices.AsNoTracking().Where(s => s.CompanyId == ctx.CompanyId && svcIds.Contains(s.ID)).ToDictionaryAsync(s => s.ID, s => s.Code, ct);
				return HospitalLabDeviceRules.Missing(ctx.CompanyId, maps, analytes)
					.Select(x => new HospitalMissingCode(x.Device, x.Analyte.ID, x.Analyte.Code, x.Analyte.Name, x.Analyte.NameEn, tests.GetValueOrDefault(x.Analyte.ServiceId) ?? "")).ToList();
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return Array.Empty<HospitalMissingCode>(); }
		}

		public async Task<IReadOnlyList<(int Id, string Code, string Name, string NameEn, string Test)>> AnalytesAsync(BusinessContext ctx, CancellationToken ct = default) =>
			(await (from a in _db.HospitalLabAnalytes.AsNoTracking() join s in _db.HospitalServices.AsNoTracking() on a.ServiceId equals s.ID
					where a.CompanyId == ctx.CompanyId && a.IsActive orderby s.Code, a.SortOrder
					select new { a.ID, a.Code, a.Name, a.NameEn, TestCode = s.Code }).ToListAsync(ct)).Select(x => (x.ID, x.Code, x.Name, x.NameEn, x.TestCode)).ToList();
	}
}
