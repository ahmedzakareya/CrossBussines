using System;
using System.Collections.Generic;
using System.Linq;
using CrossBuy.Models.Context.Hospital;

namespace CrossBuy.BL.Hospital
{
	/// p123 B2: an order not yet taken by an analyser (Stuck: given up after HospitalOrderDownload.MaxTries).
	public sealed record HospitalDownloadWait(DateTime At, string Interface, int Tries, bool Stuck);

	/// SQL-173 (p123 B2): an analyser that never asks for its orders is sent each one unasked, at the step its interface
	/// names (HospitalInterface.SendsOrdersOn: Collected or Received; NULL never, the default). The order waits in
	/// HospitalInterfaceOutbox, added in the same save as the step, and the analyser's link sends it when the line is
	/// free (HospitalMllpListenerService.ServeAstmAsync), with the same answer an analyser asking for it would get.
	public static class HospitalOrderDownload
	{
		/// The tries before an order stops being sent and shows red on the interface screen.
		public const int MaxTries = 6;
		/// How often an analyser's open link looks for waiting orders (seconds).
		public const int PollSeconds = 10;
		/// The log line's message id: «D-» and the outbox row (a query's is «Q-» and its fingerprint).
		public const string Prefix = "D-";
		/// The log line of an order sent unasked starts with this (a query's with «Asked N: »).
		public const string LinePrefix = "Sent unasked: ";
		public const string NeedsDevice = "Name the analyser whose codes are sent";
		public const string UnknownDevice = "No analyser of that name has codes";
		public const string UnknownStep = "Unknown step";

		public static string MessageId(int outboxId) => Prefix + outboxId;

		/// The rows to add when an order reaches a step: one per active laboratory interface of the order's company that
		/// sends at this step, unless that interface already has the order waiting. Rows of another company never come
		/// out, whatever the reader let through.
		public static List<HospitalInterfaceOutboxRow> Rows(HospitalLabOrder o, string step, IEnumerable<HospitalInterface> interfaces,
			IEnumerable<HospitalInterfaceOutboxRow> waiting, DateTime nowUtc)
		{
			var list = new List<HospitalInterfaceOutboxRow>();
			if (!HospitalOrderDownloadStep.All.Contains(step)) return list;
			var already = waiting.Where(w => w.CompanyId == o.CompanyId && w.LabOrderId == o.ID && w.SentAt == null).Select(w => w.InterfaceId).ToHashSet();
			foreach (var i in interfaces.Where(i => i.CompanyId == o.CompanyId && i.IsActive && i.Kind == HospitalInterfaceKind.LabResults
				&& string.Equals(i.SendsOrdersOn, step, StringComparison.Ordinal)).OrderBy(i => i.ID))
			{
				if (!already.Add(i.ID)) continue;
				list.Add(new HospitalInterfaceOutboxRow { CompanyId = o.CompanyId, InterfaceId = i.ID, LabOrderId = o.ID, AccessionNo = o.AccessionNo, CreatedAt = nowUtc });
			}
			return list;
		}

		/// Still to be sent: not taken and not given up.
		public static bool Waiting(HospitalInterfaceOutboxRow r) => r.SentAt == null && r.Tries < MaxTries;
		/// Given up after MaxTries: the screen shows it red until the hospital looks at it.
		public static bool Stuck(HospitalInterfaceOutboxRow r) => r.SentAt == null && r.Tries >= MaxTries;

		/// The analyser took the order, or there was nothing left to send it (then why, kept as LastError).
		public static void Done(HospitalInterfaceOutboxRow r, DateTime nowUtc, string? why = null)
		{
			r.SentAt = nowUtc; r.LastError = Cut(why);
		}

		/// The analyser did not take it: one more try counted, the reason kept.
		public static void Failed(HospitalInterfaceOutboxRow r, string why)
		{
			r.Tries = Math.Min(r.Tries + 1, MaxTries); r.LastError = Cut(why);
		}

		/// The log line of one order sent unasked (codes and outcomes only, never a name; at most 500).
		public static string LogLine(HospitalAstmQueryAnswer a)
		{
			var s = LinePrefix + string.Join("; ", a.Log);
			return s.Length <= 500 ? s : s[..497] + "...";
		}

		/// The choice on the interface screen: a step (or none) and the analyser whose codes are sent; null when it may be saved.
		public static string? Refusal(string? step, string? device, IEnumerable<string> devicesWithCodes)
		{
			if (string.IsNullOrWhiteSpace(step)) return null;
			if (!HospitalOrderDownloadStep.All.Contains(step)) return UnknownStep;
			if (string.IsNullOrWhiteSpace(device)) return NeedsDevice;
			return devicesWithCodes.Any(d => string.Equals(d, device.Trim(), StringComparison.OrdinalIgnoreCase)) ? null : UnknownDevice;
		}

		private static string? Cut(string? s) => s == null ? null : s.Length <= 200 ? s : s[..197] + "...";
	}
}
