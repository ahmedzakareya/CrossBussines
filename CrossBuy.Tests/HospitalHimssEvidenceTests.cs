using CrossBuy.BL.Hospital;
using CrossBuy.BL.Reporting;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	/// The HIMSS EMRAM evidence: 95 % or more over the previous four months, for each scan kind and for CPOE, month by
	/// month and for the whole period. DATABASE-FREE: the counting rules and the report's definition.
	public sealed class HospitalHimssEvidenceTests
	{
		private static readonly DateTime From = new(2026, 9, 1), To = new(2027, 1, 1);
		private const string Med = HospitalBedsideScanKind.Medication, Ok = HospitalBedsideScanOutcome.Matched, Skip = HospitalBedsideScanOutcome.Override, Stop = HospitalBedsideScanOutcome.Refused;

		private static IEnumerable<(DateTime, string, string)> Scans(DateTime month, string kind, int matched, int overrides, int refused = 0) =>
			Enumerable.Repeat((month.AddDays(3), kind, Ok), matched).Concat(Enumerable.Repeat((month.AddDays(4), kind, Skip), overrides)).Concat(Enumerable.Repeat((month.AddDays(5), kind, Stop), refused));

		[Fact]
		public void Four_months_give_four_rows_and_a_whole_period_row_for_each_measure()
		{
			var rows = HospitalHimssRules.Build(From, To, Array.Empty<(DateTime, string, string)>(), Array.Empty<(DateTime, bool)>());
			Assert.Equal(HospitalHimssRules.Measures.Count * 5, rows.Count);
			foreach (var m in HospitalHimssRules.Measures)
				Assert.Equal(new DateTime?[] { new(2026, 9, 1), new(2026, 10, 1), new(2026, 11, 1), new(2026, 12, 1), null }, rows.Where(r => r.Measure == m).Select(r => r.Month));
		}

		[Fact]
		public void Nothing_to_count_has_no_rate_and_does_not_meet_the_target()
		{
			var rows = HospitalHimssRules.Build(From, To, Array.Empty<(DateTime, string, string)>(), Array.Empty<(DateTime, bool)>());
			Assert.All(rows, r => { Assert.Null(r.Percent); Assert.False(r.Met); });
		}

		[Fact]
		public void The_rate_is_matched_over_matched_and_overrides_and_a_refused_scan_is_a_near_miss_not_an_administration()
		{
			var scans = Scans(new DateTime(2026, 10, 1), Med, 19, 1, refused: 3).Concat(Scans(new DateTime(2026, 11, 1), Med, 9, 1));
			var rows = HospitalHimssRules.Build(From, To, scans, Array.Empty<(DateTime, bool)>()).Where(r => r.Measure == Med).ToList();
			var oct = rows.Single(r => r.Month == new DateTime(2026, 10, 1));
			Assert.Equal((19, 1, 3, 95.0, true), (oct.Done, oct.Exceptions, oct.Stopped!.Value, oct.Percent!.Value, oct.Met));   // 95 % exactly meets it
			var nov = rows.Single(r => r.Month == new DateTime(2026, 11, 1));
			Assert.Equal((90.0, false), (nov.Percent!.Value, nov.Met));
			var all = rows.Single(r => r.Month == null);
			Assert.Equal((28, 2, 3, 93.3, false), (all.Done, all.Exceptions, all.Stopped!.Value, all.Percent!.Value, all.Met));
		}

		[Fact]
		public void Each_scan_kind_is_counted_on_its_own_row()
		{
			var scans = Scans(new DateTime(2026, 9, 1), HospitalBedsideScanKind.Blood, 4, 0).Concat(Scans(new DateTime(2026, 9, 1), HospitalBedsideScanKind.Specimen, 1, 1));
			var rows = HospitalHimssRules.Build(From, To, scans, Array.Empty<(DateTime, bool)>()).Where(r => r.Month == new DateTime(2026, 9, 1)).ToList();
			Assert.Equal(100.0, rows.Single(r => r.Measure == HospitalBedsideScanKind.Blood).Percent);
			Assert.Equal(50.0, rows.Single(r => r.Measure == HospitalBedsideScanKind.Specimen).Percent);
			Assert.Null(rows.Single(r => r.Measure == Med).Percent);
		}

		[Fact]
		public void Cpoe_is_the_share_of_orders_the_prescriber_entered_and_a_verbal_order_is_the_exception()
		{
			var orders = Enumerable.Repeat((new DateTime(2026, 12, 10), true), 39).Append((new DateTime(2026, 12, 11), false));
			var dec = HospitalHimssRules.Build(From, To, Array.Empty<(DateTime, string, string)>(), orders).Single(r => r.Measure == HospitalHimssRules.Cpoe && r.Month == new DateTime(2026, 12, 1));
			Assert.Equal((39, 1, 97.5, true), (dec.Done, dec.Exceptions, dec.Percent!.Value, dec.Met));
			Assert.Null(dec.Stopped);
		}

		[Fact]
		public void What_falls_outside_the_period_is_not_counted()
		{
			var scans = Scans(new DateTime(2026, 8, 1), Med, 5, 0).Concat(Scans(new DateTime(2027, 1, 1), Med, 5, 0));
			var all = HospitalHimssRules.Build(From, To, scans, Array.Empty<(DateTime, bool)>()).Single(r => r.Measure == Med && r.Month == null);
			Assert.Equal(0, all.Done);
		}

		[Fact]
		public void The_report_opens_on_the_previous_four_months_and_sorts_in_the_rules_order()
		{
			var r = HospitalManagementDatasets.All().Single(x => x.Dataset.DatasetCode == HospitalReportCodes.HimssEvidence);
			Assert.Equal(HospitalReportGroups.Clinical, r.Group);
			Assert.Equal("today-120", r.Dataset.Parameters.Single(p => p.Key == "From").DefaultValue);
			Assert.Equal("Order", r.Sort);
			Assert.False(r.Descending);
		}
	}
}
