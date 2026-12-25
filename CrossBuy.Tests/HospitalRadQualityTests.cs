using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL H243 — radiology category, follow-up and dose. What must never happen: a BI-RADS 3 with no 6-month
	// follow-up; a benign category given a follow-up; a closed follow-up shown as overdue; a dose for an MRI; an
	// effective dose from the wrong region factor; a high DLP not flagged; a model naming a table its slice lacks.
	// ==========================================================================================
	public class HospitalRadQualityTests
	{
		[Fact]
		public void Each_category_carries_its_follow_up()
		{
			var day = new DateTime(2026, 11, 22);
			Assert.Equal(new DateTime(2027, 5, 22), HospitalRadQualityRules.DueDate(HospitalRadQualityRules.Find("BI-RADS", "3")!, day));
			Assert.Null(HospitalRadQualityRules.DueDate(HospitalRadQualityRules.Find("BI-RADS", "2")!, day));
			Assert.Equal(new DateTime(2027, 2, 22), HospitalRadQualityRules.DueDate(HospitalRadQualityRules.Find("Lung-RADS", "4A")!, day));
			Assert.Equal(new DateTime(2026, 12, 22), HospitalRadQualityRules.DueDate(HospitalRadQualityRules.Find("PI-RADS", "5")!, day));
			Assert.Null(HospitalRadQualityRules.Find("BI-RADS", "7"));
			Assert.Equal(5, HospitalRadQualityRules.Systems.Count);
			Assert.All(HospitalRadQualityRules.Categories, c => Assert.True(c.Code.Length <= 10 && c.System.Length <= 12));
			Assert.All(HospitalRadQualityRules.Categories.Where(c => c.FollowUpMonths != null), c => Assert.False(string.IsNullOrWhiteSpace(c.Recommendation)));
		}

		[Fact]
		public void Only_an_open_follow_up_past_its_day_is_overdue()
		{
			var f = new HospitalRadFollowUp { Status = HospitalRadFollowUpStatus.Open, DueDate = new DateTime(2026, 11, 1) };
			Assert.True(HospitalRadQualityRules.Overdue(f, new DateTime(2026, 11, 2)));
			Assert.False(HospitalRadQualityRules.Overdue(f, new DateTime(2026, 11, 1)));
			f.Status = HospitalRadFollowUpStatus.Done;
			Assert.False(HospitalRadQualityRules.Overdue(f, new DateTime(2027, 1, 1)));
		}

		[Fact]
		public void The_effective_dose_uses_the_regions_factor_and_flags_a_high_dose()
		{
			Assert.Equal(2.1m, HospitalRadQualityRules.EffectiveMsv("Head", 1000m));
			Assert.Equal(7m, HospitalRadQualityRules.EffectiveMsv("Chest", 500m));
			Assert.Null(HospitalRadQualityRules.EffectiveMsv("Other", 500m));
			Assert.Null(HospitalRadQualityRules.EffectiveMsv("Chest", null));
			Assert.True(HospitalRadQualityRules.AboveReference("Chest", 10m, 700m));
			Assert.True(HospitalRadQualityRules.AboveReference("Head", 65m, 800m));
			Assert.False(HospitalRadQualityRules.AboveReference("AbdPelvis", 12m, 800m));
		}

		[Fact]
		public void A_dose_belongs_to_an_ionising_exam_with_its_values()
		{
			Assert.Null(HospitalRadQualityRules.DoseRefusal(HospitalRadModality.CT, "Chest", 8m, 350m, null));
			Assert.Equal("A CT dose needs its DLP", HospitalRadQualityRules.DoseRefusal(HospitalRadModality.CT, "Chest", 8m, null, null));
			Assert.Equal("This exam uses no ionising radiation", HospitalRadQualityRules.DoseRefusal(HospitalRadModality.MRI, "Head", null, 10m, null));
			Assert.Null(HospitalRadQualityRules.DoseRefusal(HospitalRadModality.XRay, "Chest", null, null, 0.12m));
			Assert.NotNull(HospitalRadQualityRules.DoseRefusal(HospitalRadModality.XRay, "Chest", null, null, null));
			Assert.NotNull(HospitalRadQualityRules.DoseRefusal(HospitalRadModality.XRay, "Leg", null, null, 1m));
			Assert.NotNull(HospitalRadQualityRules.DoseRefusal(HospitalRadModality.CT, "Chest", -1m, 10m, null));
		}

		private static Microsoft.EntityFrameworkCore.Metadata.IModel Model() => HospitalSliceParity.Model(HospitalRadQualityModel.Configure);
		private static string Slice() => HospitalSliceParity.Slice("hospital_h243_rad_quality.sql");

		[Theory]
		[InlineData(typeof(HospitalRadFollowUp), "HospitalRadFollowUps")]
		[InlineData(typeof(HospitalRadDose), "HospitalRadDoses")]
		public void Every_column_is_read_in_the_type_its_slice_creates(Type entity, string table)
		{
			HospitalSliceParity.NamesItsTable(Model(), Slice(), entity, table);
			HospitalSliceParity.ColumnsMatch(Model(), Slice() + HospitalSliceParity.Slice("hospital_rad_dose_machine.sql"), entity, table);   // p117 (SQL-167) adds the machine's columns
		}

		// p117 B2: the machine's dose keeps its values; a person chooses only the region
		[Fact]
		public void A_machines_dose_is_locked_to_its_values_and_only_its_region_is_chosen()
		{
			var m = new HospitalRadDose { Source = HospitalRadDoseSource.Machine, SopInstanceUid = "1.2", Region = "Other", CtdiVol = 12.3m, Dlp = 610.0m };
			Assert.True(HospitalRadQualityRules.FromMachine(m));
			Assert.Null(HospitalRadQualityRules.MachineEditRefusal(m, 12.3m, 610m, null));   // the same values (610.0 == 610): the region alone
			Assert.Equal(HospitalRadQualityRules.MachineValues, HospitalRadQualityRules.MachineEditRefusal(m, 12.3m, 600m, null));
			Assert.Equal(HospitalRadQualityRules.MachineValues, HospitalRadQualityRules.MachineEditRefusal(m, 12.3m, 610m, 1m));
			// a refused-only machine row (no values) and a person's own entry are not locked
			Assert.False(HospitalRadQualityRules.FromMachine(new HospitalRadDose { Source = HospitalRadDoseSource.Machine, SopInstanceUid = "1.2", Region = "Other" }));
			Assert.False(HospitalRadQualityRules.FromMachine(new HospitalRadDose { Source = HospitalRadDoseSource.Manual, Dlp = 10m }));
			Assert.False(HospitalRadQualityRules.FromMachine(null));
		}

		[Fact]
		public void The_dose_alert_is_red_only_above_a_set_alert()
		{
			Assert.False(HospitalRadQualityRules.AboveAlert(null, 500m));
			Assert.False(HospitalRadQualityRules.AboveAlert(20m, 20m));
			Assert.True(HospitalRadQualityRules.AboveAlert(20m, 20.01m));
		}

		[Fact]
		public void The_hand_entry_checks_the_machine_lock_before_the_scan_and_both_saves_ask_first()
		{
			var svc = Src("CrossBuy/BL/Hospital/HospitalRadQualityService.cs");
			int body = svc.IndexOf("public async Task<HospitalResult> RecordDoseAsync(", StringComparison.Ordinal);
			int lockAt = svc.IndexOf("HospitalRadQualityRules.FromMachine(d)", body, StringComparison.Ordinal);
			int scanAt = svc.IndexOf("The dose is recorded once the scan has started", body, StringComparison.Ordinal);
			Assert.True(lockAt > body && scanAt > lockAt);
			var view = Src("CrossBuy/Views/Hospital/_RadQuality.cshtml");
			Assert.Contains("cbConfirm(W.saveDose)", view); Assert.Contains("cbConfirm(W.saveCat)", view);
			Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(view, "@\\(machine \\? \"readonly\" : \"\"\\)").Count);
			Assert.DoesNotContain("post('Dose'", view.Replace("if (ok) post('Dose'", ""));   // no dose save without the confirm
		}

		static string Src(string rel)
		{
			var d = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !System.IO.File.Exists(System.IO.Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return System.IO.File.ReadAllText(System.IO.Path.Combine(d!.FullName, rel.Replace('/', System.IO.Path.DirectorySeparatorChar)));
		}
	}
}
