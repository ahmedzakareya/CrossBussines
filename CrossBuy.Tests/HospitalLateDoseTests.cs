using Microsoft.EntityFrameworkCore;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	/// SQL-135: a scheduled dose given past the hospital's limit is given with its reason; the limit is a pharmacy setting,
	/// off (NULL) by default so nothing changes until a hospital sets it. DATABASE-FREE: the rule, the model and the slice.
	public sealed class HospitalLateDoseTests
	{
		private static readonly DateTime Due = new(2026, 12, 22, 5, 0, 0, DateTimeKind.Utc);   // 08:00 on the ward

		[Fact]
		public void With_the_setting_off_a_late_dose_is_recorded_as_before()
		{
			Assert.Null(HospitalNursingRules.RecordRefusal(HospitalMarStatus.Given, null, false, 5, null, Due, Due.AddHours(13)));
			Assert.Null(HospitalNursingRules.RecordRefusal(HospitalMarStatus.Given, null, false, 5, null, Due, Due.AddHours(13), null));
		}

		[Fact]
		public void Past_the_limit_a_dose_given_needs_its_reason_and_at_the_limit_it_does_not()
		{
			Assert.Equal(HospitalNursingRules.LateNeedsReason, HospitalNursingRules.RecordRefusal(HospitalMarStatus.Given, null, false, 5, null, Due, Due.AddMinutes(61), 60));
			Assert.Equal(HospitalNursingRules.LateNeedsReason, HospitalNursingRules.RecordRefusal(HospitalMarStatus.Given, "  ", false, 5, null, Due, Due.AddHours(13), 60));
			Assert.Null(HospitalNursingRules.RecordRefusal(HospitalMarStatus.Given, null, false, 5, null, Due, Due.AddMinutes(60), 60));   // control: exactly at the limit
			Assert.Null(HospitalNursingRules.RecordRefusal(HospitalMarStatus.Given, "The patient was in theatre", false, 5, null, Due, Due.AddHours(13), 60));
		}

		[Fact]
		public void An_as_needed_dose_and_a_dose_not_given_are_never_late()
		{
			Assert.Null(HospitalNursingRules.RecordRefusal(HospitalMarStatus.Given, null, false, 5, null, null, Due.AddHours(13), 15));   // as needed: no time
			Assert.False(HospitalNursingRules.IsLate(null, Due.AddDays(1), 15));
			// held or missed carry their own reason, refused for that, not for lateness
			Assert.NotEqual(HospitalNursingRules.LateNeedsReason, HospitalNursingRules.RecordRefusal(HospitalMarStatus.Held, null, false, 5, null, Due, Due.AddHours(13), 15));
			Assert.Null(HospitalNursingRules.RecordRefusal(HospitalMarStatus.Held, "BP 85/50", false, 5, null, Due, Due.AddHours(13), 15));
		}

		[Fact]
		public void The_early_refusal_still_comes_first()
			=> Assert.Equal("This dose is not due yet", HospitalNursingRules.RecordRefusal(HospitalMarStatus.Given, null, false, 5, null, Due, Due.AddMinutes(-90), 15));

		[Theory]
		[InlineData(null, true)]
		[InlineData(14, false)]
		[InlineData(15, true)]
		[InlineData(60, true)]
		[InlineData(1440, true)]
		[InlineData(1441, false)]
		public void The_limit_is_off_or_15_to_1440_minutes(int? minutes, bool ok)
			=> Assert.Equal(ok, HospitalNursingRules.LateMinutesRefusal(minutes) == null);

		[Fact]
		public void The_setting_is_off_by_default()
			=> Assert.Null(new HospitalPharmacySettings().LateReasonMinutes);

		[Fact]
		public void The_delivery_window_carries_the_late_reason_to_the_mar()
		{
			Assert.Equal("In theatre", HospitalMedRoutingRules.MarInput(1, Due, null, "MRN-1", "P1", null, "  In theatre ").Reason);
			Assert.Null(HospitalMedRoutingRules.MarInput(1, Due, null, "MRN-1", "P1", null, "  ").Reason);
			Assert.Null(HospitalMedRoutingRules.MarInput(1, Due, null, "MRN-1", "P1", null).Reason);
		}

		// ---- the model against its slice ----

		private static string Sql => HospitalSliceParity.Slice("hospital_late_dose_reason.sql");   // read when a slice test runs, not when the class loads

		[Fact]
		public void The_slice_adds_the_column_the_model_reads_as_a_nullable_int()
		{
			var model = HospitalSliceParity.Model(mb => HospitalPharmacyModel.Configure(mb));
			var e = model.FindEntityType(typeof(HospitalPharmacySettings))!;
			var p = e.FindProperty(nameof(HospitalPharmacySettings.LateReasonMinutes))!;
			Assert.Equal("HospitalPharmacySettings", e.GetTableName());
			Assert.True(p.IsNullable);
			Assert.Contains($"ALTER TABLE dbo.HospitalPharmacySettings ADD {p.GetColumnName()} int NULL;", Sql);
		}

		[Fact]
		public void The_slice_keeps_the_limit_in_range_and_reads_itself_back()
		{
			Assert.Contains($"CHECK (LateReasonMinutes IS NULL OR LateReasonMinutes BETWEEN {HospitalNursingRules.LateMinutesMin} AND {HospitalNursingRules.LateMinutesMax})", Sql);
			Assert.Contains("THROW 52800", Sql);
			Assert.Contains("THROW 52801", Sql);
			Assert.DoesNotContain("DEFAULT", Sql);   // NULL by default: no company changes behaviour
		}
	}
}
