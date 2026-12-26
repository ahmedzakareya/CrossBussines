using System;
using System.IO;
using System.Linq;
using Microsoft.EntityFrameworkCore;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg101 - a medicine delivery is closed through its own steps, never left behind. A dose given straight from the nursing
	// chart while its delivery was on its way skipped the delivery's bill line, and a discharge left a received delivery open
	// for ever (MR-000018). The chart refuses that dose and names the delivery; a discharge refuses while a delivery is open,
	// or - where the hospital chose so (SQL-183) - cancels it back to the pharmacy; step 5 with no dose due asks for a reason;
	// and a received delivery whose dose the chart already holds is closed on that entry, charged once.
	// ==========================================================================================
	public class HospitalSg101Tests
	{
		static string Root => TestSourceRoot.Find();
		static string Src(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root, "CrossBuy" }.Concat(p).ToArray()));
		static string Sql => HospitalSliceParity.Slice("hospital_med_delivery_close.sql");

		static string Body(string src, string signature)
		{
			int i = src.IndexOf(signature, StringComparison.Ordinal);
			Assert.True(i >= 0, "missing: " + signature);
			int open = src.IndexOf('{', i), depth = 0;
			for (int k = open; k < src.Length; k++)
			{
				if (src[k] == '{') depth++;
				else if (src[k] == '}' && --depth == 0) return src.Substring(open, k - open + 1);
			}
			throw new Xunit.Sdk.XunitException("unbalanced: " + signature);
		}

		static readonly DateTime Received = new(2026, 12, 25, 13, 0, 0, DateTimeKind.Utc);

		// ---------------- the rules ----------------

		[Theory]
		[InlineData(HospitalMedStage.Prescribed, false, true)]
		[InlineData(HospitalMedStage.Received, false, true)]
		[InlineData(HospitalMedStage.Administered, false, false)]
		[InlineData(HospitalMedStage.Received, true, false)]
		public void A_delivery_is_open_until_given_or_cancelled(byte stage, bool cancelled, bool open)
			=> Assert.Equal(open, HospitalMedRoutingRules.Open(stage, cancelled));

		[Fact]
		public void Step_five_gives_a_due_dose_or_one_with_its_reason()
		{
			Assert.True(HospitalMedRoutingRules.MayGiveNow(Received, null));
			Assert.True(HospitalMedRoutingRules.MayGiveNow(null, "Ordered once, given on arrival"));
			Assert.False(HospitalMedRoutingRules.MayGiveNow(null, null));
			Assert.False(HospitalMedRoutingRules.MayGiveNow(null, "   "));
		}

		static string? Link(byte stage = HospitalMedStage.Received, bool cancelled = false, bool receivedSet = true, bool sameOrder = true,
			bool given = true, bool linked = false, int minutesAfter = 30, string? reason = "Given from the ward stock before it arrived")
			=> HospitalMedRoutingRules.ChartLinkRefusal(stage, cancelled, receivedSet ? Received : null, sameOrder, given, linked, Received.AddMinutes(minutesAfter), reason);

		[Fact]
		public void A_received_delivery_closes_on_a_later_dose_of_its_order_with_a_reason()
		{
			Assert.Null(Link());
			Assert.Null(Link(minutesAfter: 0));   // charted the moment it arrived
		}

		[Fact]
		public void Each_wrong_delivery_or_entry_is_refused_with_its_own_reason()
		{
			Assert.Equal("This delivery is already cancelled", Link(cancelled: true));
			Assert.Equal("This dose is already given", Link(stage: HospitalMedStage.Administered));
			Assert.Equal("Only a delivery the ward received is closed on a chart entry", Link(stage: HospitalMedStage.Dispatched));
			Assert.Equal("Only a delivery the ward received is closed on a chart entry", Link(receivedSet: false));
			Assert.Equal("This chart entry is not a dose given of this order", Link(sameOrder: false));
			Assert.Equal("This chart entry is not a dose given of this order", Link(given: false));
			Assert.Equal("This chart entry already closes another delivery", Link(linked: true));
			Assert.Equal("This dose was charted before the delivery reached the ward", Link(minutesAfter: -1));
			Assert.Equal("Write why the dose was charted directly", Link(reason: " "));
		}

		[Fact]
		public void The_refusals_name_the_delivery_and_carry_their_number()
		{
			Assert.Contains("({0})", HospitalMedRoutingRules.OnItsWay);
			Assert.Contains("({0})", HospitalMedRoutingRules.DischargeOpenDelivery);
			Assert.Equal("No dose of this order is due now: give it with its reason", HospitalMedRoutingRules.NoDoseDue);
		}

		// ---------------- the slice ----------------

		[Fact]
		public void The_slice_adds_four_nullable_columns_a_trusted_check_and_a_filtered_unique_index()
		{
			Assert.Contains("ALTER TABLE dbo.HospitalPharmacySettings ADD DischargeReturnsDeliveries bit NULL;", Sql);
			Assert.Contains("ALTER TABLE dbo.HospitalMedDeliveries ADD ChartLinkReason nvarchar(300) NULL;", Sql);
			Assert.Contains("ALTER TABLE dbo.HospitalMedDeliveries ADD ChartLinkedByEmployeeId int NULL;", Sql);
			Assert.Contains("ALTER TABLE dbo.HospitalMedDeliveries ADD ChartLinkedAt datetime2 NULL;", Sql);
			Assert.Contains("WITH CHECK ADD CONSTRAINT CK_HospitalMedDeliveries_ChartLink", Sql);
			Assert.Contains("MarEntryId IS NOT NULL AND Stage = 5", Sql);
			Assert.Contains("CREATE UNIQUE INDEX UX_HospitalMedDeliveries_MarEntryId ON dbo.HospitalMedDeliveries (MarEntryId) WHERE MarEntryId IS NOT NULL", Sql);
			Assert.Contains("THROW 53705", Sql);
			Assert.Contains("THROW 53706", Sql);
			Assert.Equal(HospitalMedStage.Administered, (byte)5);
		}

		// ---------------- the model against its slice ----------------

		static Microsoft.EntityFrameworkCore.Metadata.IModel Model() =>
			HospitalSliceParity.Model(mb => { HospitalMedRoutingModel.Configure(mb); HospitalPharmacyModel.Configure(mb); });

		[Fact]
		public void The_hospital_s_choice_is_a_nullable_bit_off_by_default()
		{
			var p = Model().FindEntityType(typeof(HospitalPharmacySettings))!.FindProperty(nameof(HospitalPharmacySettings.DischargeReturnsDeliveries))!;
			Assert.Equal(typeof(bool?), p.ClrType);
			Assert.Null(new HospitalPharmacySettings().DischargeReturnsDeliveries);
		}

		[Fact]
		public void The_chart_link_is_read_as_the_slice_writes_it_and_one_entry_closes_one_delivery()
		{
			var e = Model().FindEntityType(typeof(HospitalMedDelivery))!;
			Assert.Equal(300, e.FindProperty(nameof(HospitalMedDelivery.ChartLinkReason))!.GetMaxLength());
			Assert.Equal(typeof(int?), e.FindProperty(nameof(HospitalMedDelivery.ChartLinkedByEmployeeId))!.ClrType);
			Assert.Equal(typeof(DateTime?), e.FindProperty(nameof(HospitalMedDelivery.ChartLinkedAt))!.ClrType);
			var ix = e.GetIndexes().Single(i => i.GetDatabaseName() == "UX_HospitalMedDeliveries_MarEntryId");
			Assert.True(ix.IsUnique);
			Assert.Equal("[MarEntryId] IS NOT NULL", ix.GetFilter());
			Assert.Equal(nameof(HospitalMedDelivery.MarEntryId), ix.Properties.Single().Name);
		}

		// ---------------- the doors ----------------

		[Fact]
		public void The_chart_refuses_a_given_dose_whose_delivery_is_on_its_way_but_keeps_the_emergency_door()
		{
			var b = Body(Src("BL", "Hospital", "HospitalNursingService.cs"), "public async Task<HospitalResult> RecordAsync(");
			int guard = b.IndexOf("HospitalMedRoutingRules.OnItsWay", StringComparison.Ordinal);
			Assert.True(guard > 0);
			Assert.Contains("d.CancelledAt == null && d.Stage < HospitalMedStage.Administered", b);
			Assert.Contains("HospitalErMedicationRules.IsEr(og)", b);
			Assert.Contains("!HospitalInfusionRules.IsContinuous(og)", b);
			Assert.True(guard < b.IndexOf("RecordCoreAsync", StringComparison.Ordinal), "the guard runs before the entry is written");
		}

		[Fact]
		public void A_discharge_refuses_while_a_delivery_is_open_unless_the_hospital_returns_it()
		{
			var b = Body(Src("BL", "Hospital", "HospitalAdmissionService.cs"), "public async Task<HospitalResult> DischargeAsync(");
			Assert.Contains("HospitalMedRoutingRules.DischargeOpenDelivery", b);
			Assert.Contains("s.DischargeReturnsDeliveries).FirstOrDefaultAsync(ct) == true", b);
			Assert.Contains("routing.CancelCoreAsync(ctx, d.ID, HospitalMedRoutingRules.ReturnedAtDischarge", b);
			Assert.Contains("await tx.RollbackAsync(ct)", b);
			Assert.True(b.IndexOf("DischargeOpenDelivery", StringComparison.Ordinal) < b.IndexOf("HospitalBedStatus.Cleaning", StringComparison.Ordinal),
				"the refusal comes before the bed is released");
		}

		[Fact]
		public void Step_five_and_the_chart_link_charge_through_one_place()
		{
			var s = Src("BL", "Hospital", "HospitalMedRoutingService.cs");
			Assert.Contains("HospitalMedRoutingRules.MayGiveNow(due, input.LateReason)", s);
			var link = Body(s, "public async Task<HospitalResult> ChartLinkAsync(");
			Assert.Contains("HospitalMedRoutingRules.ChartLinkRefusal(", link);
			Assert.Contains("ChargeAsync(ctx,", link);
			Assert.Contains("DbUpdateException", link);
			Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(s, @"\bChargeAsync\(").Count);   // its definition, step 5, the link
		}

		[Fact]
		public void The_screens_offer_the_link_and_the_setting()
		{
			var v = Src("Views", "Hospital", "MedRouting.cshtml");
			Assert.Contains("data-chart-link=\"@d.ID\"", v);
			Assert.Contains("'/ChartLink'", v);
			Assert.Contains("noDueKey: 'No dose of this order is due now: give it with its reason'", v);
			var p = Src("Views", "Hospital", "Pharmacy.cshtml");
			Assert.Contains("data-k=\"dischargeReturnsDeliveries\"", p);
			Assert.Contains("dischargeReturnsDeliveries: m.querySelector('[data-k=\"dischargeReturnsDeliveries\"]').checked", p);
		}
	}
}
