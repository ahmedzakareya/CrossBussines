using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace CrossBuy.BL.Hospital
{
	// =================================================================================================
	// p138 — LISTENER HEALTH: is each port a machine connects to open, and has anything come through it?
	//
	//   · The ports are the server's own (Hospital:Mllp:Listeners, Listen mode): where each listens, for which interface,
	//     in which language. The key is shown only as configured, never in any form.
	//   · Whether it opened is set by the listener itself when it starts (HospitalListenState). A port that did not open
	//     says why in plain words (the port is in use, the address is not on this server, no permission), never the
	//     exception.
	//   · The last message and what the device was told come from the interface's message log. A listener quiet longer
	//     than its span (the interface's own alarm hours, else 24 h) says «no message since …» in red.
	//
	// Read-only, no slice. The same read answers the screen and the assistant, under the interfaces screen's own right.
	// A listener whose interface belongs to another company is not shown.
	// =================================================================================================
	public sealed record HospitalListenerLine(string Interface, string Name, string Protocol, string Bind, int Port, bool KeyConfigured,
		bool Listening, string? Problem, DateTime? SinceUtc, DateTime? LastAt, string? LastAck, int QuietHours, bool Quiet, bool DefaultSpan = false);

	public static class HospitalListenerHealth
	{
		public const int DefaultQuietHours = 24;

		/// Quiet: the port is open and nothing came within the span, counted from the last message, else from the opening.
		/// A port that is not open is reported as not listening instead. Pure: exposed for the tests.
		public static bool IsQuiet(bool listening, DateTime? sinceUtc, DateTime? lastAt, int quietHours, DateTime nowUtc) =>
			listening && quietHours > 0 && (lastAt ?? sinceUtc) is DateTime from && nowUtc - from > TimeSpan.FromHours(quietHours);

		/// The span: the interface's own alarm hours where it has them, else 24 h, said on the screen as the default so a
		/// manager knows the interface's «Silence alarm» changes it. Pure: exposed for the tests.
		public static int SpanOf(int? watchHours) => watchHours is int h && h > 0 ? h : DefaultQuietHours;

		/// One line per listening port whose interface is this company's, keyed by the interface code.
		public static async Task<IReadOnlyDictionary<string, HospitalListenerLine>> ReadAsync(CrossDbContext db, IConfiguration? config, int companyId, DateTime nowUtc, CancellationToken ct)
		{
			var result = new Dictionary<string, HospitalListenerLine>(StringComparer.OrdinalIgnoreCase);
			var ports = HospitalMllp.Read(config).Ok.Where(l => !HospitalMllp.IsConnect(l)).ToList();
			if (ports.Count == 0) return result;
			var codes = ports.Select(l => l.Interface.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
			var mine = await db.Set<HospitalInterface>().AsNoTracking().Where(i => i.CompanyId == companyId && codes.Contains(i.Code))
				.Select(i => new { i.ID, i.Code, i.Name }).ToListAsync(ct);
			if (mine.Count == 0) return result;
			var ids = mine.Select(i => i.ID).ToList();
			var watch = await db.Set<HospitalInterfaceWatch>().AsNoTracking().Where(w => w.CompanyId == companyId && ids.Contains(w.InterfaceId))
				.ToDictionaryAsync(w => w.InterfaceId, w => (int?)w.QuietAfterHours, ct);
			foreach (var l in ports)
			{
				var i = mine.FirstOrDefault(x => string.Equals(x.Code, l.Interface.Trim(), StringComparison.OrdinalIgnoreCase));
				if (i == null || result.ContainsKey(i.Code)) continue;
				var last = await db.Set<HospitalInterfaceMessage>().AsNoTracking().Where(m => m.CompanyId == companyId && m.InterfaceId == i.ID)
					.OrderByDescending(m => m.ReceivedAt).ThenByDescending(m => m.ID).Select(m => new { m.ReceivedAt, m.Ack }).FirstOrDefaultAsync(ct);
				var st = HospitalListenState.Of(l.Port);
				bool on = st?.Listening == true;
				int span = SpanOf(watch.GetValueOrDefault(i.ID));
				result[i.Code] = new HospitalListenerLine(i.Code, i.Name, HospitalMllp.ProtocolOf(l), l.Bind, l.Port, !string.IsNullOrWhiteSpace(l.Key),
					on, on ? null : st?.Problem ?? HospitalListenState.NotStarted, st?.SinceUtc, last?.ReceivedAt, last?.Ack, span,
					IsQuiet(on, st?.SinceUtc, last?.ReceivedAt, span, nowUtc), watch.GetValueOrDefault(i.ID) is not (int and > 0));
			}
			return result;
		}
	}
}
