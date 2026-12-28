using CrossBuy.BL.Reporting;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL D2 (downtime pack) — the downtime census, with no database: the doses due in the next eight hours from the
	// MAR schedule (as-needed, continuous and stopped orders have none; the edges are exact), and the lab and imaging
	// orders still awaiting a result; the dataset declares both columns.
	// ==========================================================================================
	public class HospitalDowntimeCensusD2Tests
	{
		private static readonly DateTime Now = new(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc);
		private static DateTime Same(DateTime t) => t;

		private static HospitalMedOrder Order(string drug, string? hours, bool prn = false, string status = HospitalMedOrderStatus.Active, decimal? rate = null, DateTime? stopped = null)
			=> new() { Drug = drug, Dose = "1 g", Route = "IV", Hours = hours, AsNeeded = prn, Status = status, RateMlH = rate, StartAt = Now.AddDays(-1), StoppedAt = stopped };

		private static IReadOnlyList<(DateTime DueUtc, HospitalMedOrder Order)> Due(params HospitalMedOrder[] o)
			=> HospitalDowntimeCensusRules.DosesDue(o, Now, HospitalDowntimeCensusRules.DueHours, Same, Same);

		[Fact]
		public void Only_the_doses_in_the_next_eight_hours_earliest_first()
		{
			var d = Due(Order("B-drug", "06,14,22"), Order("A-drug", "12,18"));
			Assert.Equal(new[] { Now.Date.AddHours(12), Now.Date.AddHours(14), Now.Date.AddHours(18) }, d.Select(x => x.DueUtc));
			Assert.Equal(new[] { "A-drug", "B-drug", "A-drug" }, d.Select(x => x.Order.Drug));
		}

		[Fact]
		public void A_dose_at_this_minute_is_not_due_and_one_at_the_eighth_hour_is()
		{
			var d = Due(Order("X", "10,18"));
			Assert.Equal(new[] { Now.Date.AddHours(18) }, d.Select(x => x.DueUtc));
		}

		[Fact]
		public void The_window_crosses_midnight()
		{
			var late = new DateTime(2026, 12, 28, 20, 0, 0, DateTimeKind.Utc);
			var o = Order("Y", "02,06");
			o.StartAt = late.AddDays(-1);
			var d = HospitalDowntimeCensusRules.DosesDue(new[] { o }, late, 8, Same, Same);
			Assert.Equal(new[] { late.Date.AddDays(1).AddHours(2) }, d.Select(x => x.DueUtc));
		}

		[Fact]
		public void As_needed_continuous_stopped_and_inactive_orders_have_no_due_dose()
		{
			Assert.Empty(Due(Order("P", null, prn: true)));
			Assert.Empty(Due(Order("I", "12", rate: 50m)));
			Assert.Empty(Due(Order("S", "12", status: HospitalMedOrderStatus.Stopped)));
			Assert.Empty(Due(Order("T", "12,14", stopped: Now.AddHours(1))));
		}

		[Fact]
		public void Pending_means_no_result_yet()
		{
			Assert.Equal(new[] { HospitalLabStatus.Ordered, HospitalLabStatus.Collected, HospitalLabStatus.Received }, HospitalDowntimeCensusRules.LabPending);
			Assert.DoesNotContain(HospitalLabStatus.Resulted, HospitalDowntimeCensusRules.LabPending);
			Assert.DoesNotContain(HospitalRadStatus.Signed, HospitalDowntimeCensusRules.RadPending);
			Assert.Contains(HospitalRadStatus.Reporting, HospitalDowntimeCensusRules.RadPending);
		}

		[Fact]
		public void The_census_declares_both_columns()
		{
			var d = HospitalManagementDatasets.All().Single(r => r.Dataset.DatasetCode == HospitalReportCodes.DowntimeCensus).Dataset;
			var keys = d.Fields.Select(f => f.Key).ToList();
			Assert.True(keys.IndexOf("Medicines") < keys.IndexOf("DosesDue") && keys.IndexOf("DosesDue") < keys.IndexOf("Pending"));
			Assert.Contains("8", d.Fields.Single(f => f.Key == "DosesDue").TitleEn);
		}

		[Fact]
		public void A_restricted_file_prints_its_order_numbers_only()
		{
			var src = Repo("CrossBuy", "BL", "Reporting", "HospitalManagementSources.cs").Replace("\r\n", "\n");
			Assert.Contains("Select(o => hide ? o.AccessionNo : o.AccessionNo + \" \" + P(ar, o.Name, o.NameEn))", src);
		}

		private static string Repo(params string[] parts)
		{
			for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
			{
				var f = Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray());
				if (File.Exists(f)) return File.ReadAllText(f);
			}
			throw new FileNotFoundException(string.Join("/", parts));
		}
	}
}
