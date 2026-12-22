using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	/// SQL-129: verbal and telephone medication orders - the nurse writes the order the doctor gives aloud, reads it
	/// back, and the doctor signs it within the hours the hospital sets. DATABASE-FREE: the rules, the model and the slice.
	public sealed class HospitalVerbalOrderTests
	{
		private const int Nurse = 40, Doctor = 7, OtherDoctor = 9;
		private static readonly DateTime Now = new(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc);

		private static HospitalMedOrder Verbal(string mode = HospitalOrderMode.Verbal) => new()
		{ OrderMode = mode, OrderedByEmployeeId = Doctor, ReceivedByEmployeeId = Nurse, ReadBackAt = Now, CreatedAt = Now, Drug = "Paracetamol", Dose = "1 g" };

		[Fact]
		public void A_verbal_order_needs_the_setting_a_mode_a_doctor_and_the_read_back()
		{
			Assert.Equal(HospitalVerbalOrderRules.NotAllowed, HospitalVerbalOrderRules.Refusal(false, HospitalOrderMode.Verbal, Doctor, true, Nurse, true));
			Assert.Equal(HospitalVerbalOrderRules.ChooseMode, HospitalVerbalOrderRules.Refusal(true, null, Doctor, true, Nurse, true));
			Assert.Equal(HospitalVerbalOrderRules.ChooseMode, HospitalVerbalOrderRules.Refusal(true, "Shout", Doctor, true, Nurse, true));
			Assert.Equal(HospitalVerbalOrderRules.ChoosePrescriber, HospitalVerbalOrderRules.Refusal(true, HospitalOrderMode.Phone, null, false, Nurse, true));
			Assert.Equal(HospitalVerbalOrderRules.ChoosePrescriber, HospitalVerbalOrderRules.Refusal(true, HospitalOrderMode.Phone, 55, false, Nurse, true));   // not a practitioner
			Assert.Equal(HospitalVerbalOrderRules.NeedsReadBack, HospitalVerbalOrderRules.Refusal(true, HospitalOrderMode.Verbal, Doctor, true, Nurse, false));
			Assert.Null(HospitalVerbalOrderRules.Refusal(true, HospitalOrderMode.Verbal, Doctor, true, Nurse, true));
			Assert.Null(HospitalVerbalOrderRules.Refusal(true, HospitalOrderMode.Phone, Doctor, true, Nurse, true));
		}

		[Fact]
		public void The_doctor_does_not_take_their_own_order_verbally()
			=> Assert.Equal(HospitalVerbalOrderRules.OwnOrder, HospitalVerbalOrderRules.Refusal(true, HospitalOrderMode.Verbal, Doctor, true, Doctor, true));

		[Fact]
		public void Only_the_doctor_who_gave_it_signs_it_and_only_once()
		{
			var o = Verbal();
			Assert.Equal(HospitalVerbalOrderRules.NotTheirs, HospitalVerbalOrderRules.SignRefusal(o, Nurse));
			Assert.Equal(HospitalVerbalOrderRules.NotTheirs, HospitalVerbalOrderRules.SignRefusal(o, OtherDoctor));
			Assert.Equal(HospitalVerbalOrderRules.NotTheirs, HospitalVerbalOrderRules.SignRefusal(o, null));
			Assert.Null(HospitalVerbalOrderRules.SignRefusal(o, Doctor));
			o.SignedAt = Now.AddHours(2); o.SignedByEmployeeId = Doctor;
			Assert.Equal(HospitalVerbalOrderRules.AlreadySigned, HospitalVerbalOrderRules.SignRefusal(o, Doctor));
		}

		[Fact]
		public void A_written_order_needs_no_signature()
		{
			var o = new HospitalMedOrder { OrderedByEmployeeId = Doctor, CreatedAt = Now };
			Assert.Equal(HospitalVerbalOrderRules.Written, HospitalVerbalOrderRules.SignRefusal(o, Doctor));
			Assert.False(HospitalVerbalOrderRules.SignLate(o, 24, Now.AddDays(10)));
		}

		[Fact]
		public void An_unsigned_order_is_late_after_the_hospitals_hours_and_a_signed_one_never()
		{
			var o = Verbal(HospitalOrderMode.Phone);
			Assert.Equal(Now.AddHours(24), HospitalVerbalOrderRules.SignDue(o, 24));
			Assert.False(HospitalVerbalOrderRules.SignLate(o, 24, Now.AddHours(24)));
			Assert.True(HospitalVerbalOrderRules.SignLate(o, 24, Now.AddHours(24).AddMinutes(1)));
			Assert.False(HospitalVerbalOrderRules.SignLate(o, 48, Now.AddHours(30)));
			o.SignedAt = Now.AddHours(30);
			Assert.False(HospitalVerbalOrderRules.SignLate(o, 24, Now.AddHours(40)));
		}

		[Theory]
		[InlineData(0, false)]
		[InlineData(1, true)]
		[InlineData(24, true)]
		[InlineData(168, true)]
		[InlineData(169, false)]
		public void The_signing_window_is_1_to_168_hours(int hours, bool ok)
			=> Assert.Equal(ok, HospitalVerbalOrderRules.HoursRefusal(hours) == null);

		[Fact]
		public void The_setting_is_off_by_default_with_24_hours()
		{
			var s = new HospitalPharmacySettings();
			Assert.False(s.VerbalOrders);
			Assert.Equal(24, s.VerbalSignHours);
		}

		// ---- the model against its slice ----

		private static string Sql => HospitalSliceParity.Slice("hospital_verbal_orders.sql");   // read when a slice test runs, not when the class loads

		[Theory]
		[InlineData(typeof(HospitalMedOrder), "HospitalMedOrders", nameof(HospitalMedOrder.OrderMode), "varchar(8)")]
		[InlineData(typeof(HospitalMedOrder), "HospitalMedOrders", nameof(HospitalMedOrder.ReceivedByEmployeeId), "int")]
		[InlineData(typeof(HospitalMedOrder), "HospitalMedOrders", nameof(HospitalMedOrder.ReadBackAt), "datetime2")]
		[InlineData(typeof(HospitalMedOrder), "HospitalMedOrders", nameof(HospitalMedOrder.SignedAt), "datetime2")]
		[InlineData(typeof(HospitalMedOrder), "HospitalMedOrders", nameof(HospitalMedOrder.SignedByEmployeeId), "int")]
		[InlineData(typeof(HospitalPharmacySettings), "HospitalPharmacySettings", nameof(HospitalPharmacySettings.VerbalOrders), "bit")]
		[InlineData(typeof(HospitalPharmacySettings), "HospitalPharmacySettings", nameof(HospitalPharmacySettings.VerbalSignHours), "int")]
		public void The_slice_adds_each_column_the_model_reads(Type entity, string table, string property, string type)
		{
			var model = HospitalSliceParity.Model(mb => { HospitalNursingModel.Configure(mb); HospitalPharmacyModel.Configure(mb); });
			var p = model.FindEntityType(entity)!.FindProperty(property)!;
			Assert.Equal(table, model.FindEntityType(entity)!.GetTableName());
			Assert.Contains($"ALTER TABLE dbo.{table} ADD {p.GetColumnName()} {type} ", Sql);
			if (property == nameof(HospitalMedOrder.OrderMode)) { Assert.Equal(8, p.GetMaxLength()); Assert.False(p.IsUnicode()); }
		}

		[Fact]
		public void The_slice_keeps_the_mode_and_the_hours_in_range_and_reads_itself_back()
		{
			Assert.Contains("CHECK (OrderMode IS NULL OR OrderMode IN (''Verbal'', ''Phone''))", Sql);
			Assert.Contains("CHECK (VerbalSignHours BETWEEN 1 AND 168)", Sql);
			Assert.Contains("DEFAULT 0;", Sql);
			Assert.Contains("DEFAULT 24;", Sql);
			Assert.Contains("THROW 52740", Sql);
			Assert.Contains("THROW 52741", Sql);
			Assert.Equal(HospitalOrderMode.All.Count, Regex.Matches(Sql[Sql.IndexOf("CK_HospitalMedOrders_OrderMode CHECK", StringComparison.Ordinal)..], @"''(Verbal|Phone)''").Count);
		}
	}
}
