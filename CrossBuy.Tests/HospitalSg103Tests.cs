using System;
using System.IO;
using System.Linq;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg102 - the patient file's "Now" bar read "Ward Ward 1 - Medical (male)": the kind word went before a ward name that
	// already starts with it. It now goes only when the name does not (both languages).
	// sg103 - a cardiology study (ECG, echo, Holter) charged nothing: see the tests below.
	// ==========================================================================================
	public class HospitalSg103Tests
	{
		static string Root => TestSourceRoot.Find();
		static string Src(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root, "CrossBuy" }.Concat(p).ToArray()));

		// ---------------- sg102: the ward's label ----------------

		[Theory]
		[InlineData("Ward", "Ward 1 — Medical (male)", "Ward 1 — Medical (male)")]
		[InlineData("Ward", "ward 2", "ward 2")]
		[InlineData("Ward", "Ward", "Ward")]
		[InlineData("Ward", "ICU", "Ward ICU")]
		[InlineData("Ward", "Wardrobe", "Ward Wardrobe")]   // a word that only begins the same is not the label
		[InlineData("Ward", "  ", "Ward")]
		[InlineData("جناح", "جناح ١ — باطنة رجال", "جناح ١ — باطنة رجال")]
		[InlineData("جناح", "العناية المركزة", "جناح العناية المركزة")]
		public void The_kind_word_goes_before_a_name_only_when_the_name_lacks_it(string word, string name, string shown)
			=> Assert.Equal(shown, HospitalWhereRules.Labelled(word, name));

		[Fact]
		public void Both_languages_of_the_ward_bed_use_the_rule()
		{
			var s = Src("BL", "Hospital", "HospitalWhereaboutsService.cs");
			Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(s, @"HospitalWhereRules\.Labelled\(").Count);
			Assert.DoesNotContain("\"Ward \" + En(", s);
		}

		// ---------------- sg103: a cardiology study is charged once, when it is reported ----------------

		static HospitalBillingSettings Set(int? ecg = 25, int? echo = 26, int? holter = null, bool free = false)
			=> new() { CardioEcgServiceId = ecg, CardioEchoServiceId = echo, CardioHolterServiceId = holter, CardioStudiesFree = free };

		[Fact]
		public void Each_kind_is_charged_as_its_own_service()
		{
			var s = Set(ecg: 1, echo: 2, holter: 3);
			Assert.Equal(1, HospitalCardioCharge.ServiceFor(HospitalCardioKind.Ecg, s));
			Assert.Equal(2, HospitalCardioCharge.ServiceFor(HospitalCardioKind.Echo, s));
			Assert.Equal(3, HospitalCardioCharge.ServiceFor(HospitalCardioKind.Holter, s));
			Assert.Null(HospitalCardioCharge.ServiceFor("XRAY", s));
			Assert.Null(HospitalCardioCharge.ServiceFor(HospitalCardioKind.Ecg, null));
		}

		[Fact]
		public void A_study_is_charged_once_and_not_when_the_hospital_chose_so()
		{
			Assert.True(HospitalCardioCharge.Charges(new HospitalCardioStudy { Kind = HospitalCardioKind.Ecg }, Set()));
			Assert.True(HospitalCardioCharge.Charges(new HospitalCardioStudy { Kind = HospitalCardioKind.Ecg }, null));   // no settings row: still charged, so it refuses
			Assert.False(HospitalCardioCharge.Charges(new HospitalCardioStudy { Kind = HospitalCardioKind.Ecg, BillLineId = 9 }, Set()));   // already on a bill
			Assert.False(HospitalCardioCharge.Charges(new HospitalCardioStudy { Kind = HospitalCardioKind.Ecg }, Set(free: true)));
		}

		[Fact]
		public void A_kind_with_no_service_refuses_the_report_unless_studies_are_free()
		{
			var holter = new HospitalCardioStudy { Kind = HospitalCardioKind.Holter };
			Assert.Equal(HospitalCardioCharge.NoService, HospitalCardioCharge.Refusal(holter, Set()));
			Assert.Equal(HospitalCardioCharge.NoService, HospitalCardioCharge.Refusal(holter, null));
			Assert.Null(HospitalCardioCharge.Refusal(holter, Set(free: true)));
			Assert.Null(HospitalCardioCharge.Refusal(holter, Set(holter: 40)));
			Assert.Null(HospitalCardioCharge.Refusal(new HospitalCardioStudy { Kind = HospitalCardioKind.Holter, BillLineId = 3 }, Set()));   // charged before
			Assert.Null(HospitalCardioCharge.Refusal(new HospitalCardioStudy { Kind = HospitalCardioKind.Ecg }, Set()));
		}

		[Fact]
		public void The_study_keeps_the_latest_visit_begun_within_a_day()
		{
			var now = new DateTime(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
			Assert.Equal(7, HospitalCardioCharge.VisitFor(new[] { (5, now.AddHours(-30)), (6, now.AddHours(-5)), (7, now.AddHours(-1)) }, now));
			Assert.Null(HospitalCardioCharge.VisitFor(new[] { (5, now.AddHours(-24)), (6, now.AddHours(-48)) }, now));   // a ward study: no visit
			Assert.Null(HospitalCardioCharge.VisitFor(new[] { (8, now.AddMinutes(5)) }, now));   // not begun yet
			Assert.Equal(9, HospitalCardioCharge.VisitFor(new[] { (4, now.AddHours(-2)), (9, now.AddHours(-2)) }, now));   // a tie: the later row
			Assert.Null(HospitalCardioCharge.VisitFor(Array.Empty<(int, DateTime)>(), now));
		}

		[Fact]
		public void The_report_refuses_before_it_changes_anything_and_charges_through_the_bill_path()
		{
			var s = Src("BL", "Hospital", "HospitalCardiologyService.cs");
			var r = s[s.IndexOf("public async Task<HospitalResult> ReportAsync(", StringComparison.Ordinal)..];
			r = r[..r.IndexOf("public async Task<HospitalEcgImport> ImportAsync(", StringComparison.Ordinal)];
			int refuse = r.IndexOf("HospitalCardioCharge.Refusal(", StringComparison.Ordinal), firstWrite = r.IndexOf("s.HeartRate =", StringComparison.Ordinal);
			Assert.True(refuse > 0 && refuse < firstWrite, "the missing-service refusal must come before the report is written");
			Assert.Contains("_billing.AddServiceChargeAsync(", r);   // the existing charge path, not a line built here
			Assert.Contains("_billing.EncounterBillAsync(", r);
			Assert.Contains("_billing.BillForWardChargeAsync(", r);   // a closed visit bill is never reopened
			Assert.Contains("HospitalCardioCharge.ChargedElsewhere", r);
			Assert.Contains("BeginTransactionAsync(", r);
			Assert.Contains("s.BillLineId = line.ID", r);
			Assert.DoesNotContain("new HospitalBillLine", r);
			Assert.Contains("HospitalCardioCharge.VisitFor(", s[s.IndexOf("public async Task<HospitalResult> RequestAsync(", StringComparison.Ordinal)..]);
		}

		[Fact]
		public void The_slice_adds_the_columns_with_no_backward_charge()
		{
			var q = HospitalSliceParity.Slice("hospital_cardio_charge.sql");
			foreach (var c in new[] { "CardioEcgServiceId", "CardioEchoServiceId", "CardioHolterServiceId", "CardioStudiesFree", "EncounterId", "BillLineId" }) Assert.Contains(c, q);
			Assert.Contains("DF_HospitalBillingSettings_CardioStudiesFree", q);
			Assert.Contains("UX_HospitalCardioStudies_BillLineId", q);
			Assert.Contains("ON dbo.HospitalCardioStudies (BillLineId) WHERE BillLineId IS NOT NULL", q);
			Assert.Contains("THROW 53707", q); Assert.Contains("THROW 53708", q);
			Assert.DoesNotMatch(@"(?i)\b(UPDATE|INSERT\s+INTO|DELETE\s+FROM)\b", q);   // studies reported before sg103 stay uncharged
		}

		[Fact]
		public void The_billing_settings_carry_the_cardiology_choices_and_the_screens_show_them()
		{
			var model = HospitalSliceParity.Model(HospitalBillingModel.Configure);
			var et = model.FindEntityType(typeof(HospitalBillingSettings))!;
			foreach (var p in new[] { nameof(HospitalBillingSettings.CardioEcgServiceId), nameof(HospitalBillingSettings.CardioEchoServiceId), nameof(HospitalBillingSettings.CardioHolterServiceId) })
				Assert.Equal((typeof(int?), true), (et.FindProperty(p)!.ClrType, et.FindProperty(p)!.IsNullable));
			Assert.Equal(typeof(bool), et.FindProperty(nameof(HospitalBillingSettings.CardioStudiesFree))!.ClrType);
			var v = Src("Views", "Hospital", "BillingSettings.cshtml");
			Assert.Contains("data-cardio-charge", v);
			foreach (var k in new[] { "cardioEcgServiceId: n('cardioEcgServiceId')", "cardioEchoServiceId: n('cardioEchoServiceId')", "cardioHolterServiceId: n('cardioHolterServiceId')", "cardioStudiesFree: form.elements.cardioStudiesFree.checked" })
				Assert.Contains(k, v);
			Assert.Contains("'Choose active services of this hospital for the cardiology studies': 'cardioEcgServiceId'", v);   // the refusal sits under its field
			var c = Src("Views", "Hospital", "Cardiology.cshtml");
			Assert.Contains("res.notice", c);
			Assert.Contains("data-cr-notice", c);   // said in the window, not in a toast
			Assert.DoesNotContain("toastr.info(res.notice", c);
			var b = Src("BL", "Hospital", "HospitalBillingService.cs");
			Assert.Contains("Choose active services of this hospital for the cardiology studies", b);
		}
	}
}
