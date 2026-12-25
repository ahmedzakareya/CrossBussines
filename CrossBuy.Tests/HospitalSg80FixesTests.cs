using System.Globalization;
using System.IO;
using System.Resources;
using System.Text.RegularExpressions;
using CrossBuy.BL.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg80 — a name typed with Arabic-Indic digits («جناح ١», «أموكسيسيلين ٥٠٠ ملغ») is shown with Latin ones, through
	// HospitalUi.Name. The views read through TestSourceRoot (a staged root in the landing run).
	// ==========================================================================================
	public class HospitalSg80FixesTests
	{
		// Sites that keep DisplayName.Of on purpose: the name goes into a data-* attribute, a script or JSON that a script
		// may send back, so the stored spelling stays. A file may hold at most this many; a new call shows text through Name.
		static readonly Dictionary<string, int> Kept = new()
		{
			["Hospital/Anaesthesia.cshtml"] = 1,
			["Hospital/Appointments.cshtml"] = 3,
			["Hospital/Bill.cshtml"] = 1,
			["Hospital/Biomed.cshtml"] = 1,
			["Hospital/BloodBank.cshtml"] = 7,
			["Hospital/BreakGlassGate.cshtml"] = 1,
			["Hospital/Calls.cshtml"] = 1,
			["Hospital/Capacity.cshtml"] = 1,
			["Hospital/CartFill.cshtml"] = 1,
			["Hospital/ChemoCourse.cshtml"] = 4,
			["Hospital/ClaimBatch.cshtml"] = 3,
			["Hospital/ClinicDisruption.cshtml"] = 1,
			["Hospital/ConsentSign.cshtml"] = 2,
			["Hospital/Consult.cshtml"] = 6,
			["Hospital/Cssd.cshtml"] = 1,
			["Hospital/Denials.cshtml"] = 1,
			["Hospital/Dental.cshtml"] = 2,
			["Hospital/DentalCeph.cshtml"] = 1,
			["Hospital/DentalChart.cshtml"] = 2,
			["Hospital/DentalOrthoPhotos.cshtml"] = 1,
			["Hospital/DentalPlan.cshtml"] = 12,
			["Hospital/DentalRecall.cshtml"] = 3,
			["Hospital/DeviceVitals.cshtml"] = 1,
			["Hospital/DialysisPatient.cshtml"] = 2,
			["Hospital/DialysisSession.cshtml"] = 2,
			["Hospital/Dietary.cshtml"] = 1,
			["Hospital/DischargeSummary.cshtml"] = 2,
			["Hospital/Drg.cshtml"] = 1,
			["Hospital/Estimate.cshtml"] = 1,
			["Hospital/EwsAlerts.cshtml"] = 1,
			["Hospital/ExternalConsult.cshtml"] = 5,
			["Hospital/FhirExchange.cshtml"] = 1,
			["Hospital/Icu.cshtml"] = 1,
			["Hospital/Incidents.cshtml"] = 1,
			["Hospital/Infection.cshtml"] = 2,
			["Hospital/Insurance.cshtml"] = 2,
			["Hospital/IntakeReview.cshtml"] = 2,
			["Hospital/Lab.cshtml"] = 3,
			["Hospital/LabCritical.cshtml"] = 1,
			["Hospital/LabDevices.cshtml"] = 1,
			["Hospital/LabOrder.cshtml"] = 4,
			["Hospital/LabTests.cshtml"] = 1,
			["Hospital/Map.cshtml"] = 2,
			["Hospital/MorgueCase.cshtml"] = 1,
			["Hospital/NerveFunction.cshtml"] = 1,
			["Hospital/Nicu.cshtml"] = 1,
			["Hospital/Nursing.cshtml"] = 15,
			["Hospital/OnCall.cshtml"] = 1,
			["Hospital/OperativeNote.cshtml"] = 1,
			["Hospital/Partograph.cshtml"] = 3,
			["Hospital/Patient.cshtml"] = 1,
			["Hospital/PatientVaccines.cshtml"] = 3,
			["Hospital/Payers.cshtml"] = 3,
			["Hospital/Pharmacy.cshtml"] = 1,
			["Hospital/PortalAccounts.cshtml"] = 2,
			["Hospital/PortalMessages.cshtml"] = 1,
			["Hospital/PortalRequests.cshtml"] = 1,
			["Hospital/PortalWaitlist.cshtml"] = 1,
			["Hospital/Practitioner.cshtml"] = 1,
			["Hospital/Pregnancy.cshtml"] = 2,
			["Hospital/PriceList.cshtml"] = 5,
			["Hospital/RadOrder.cshtml"] = 2,
			["Hospital/Radiology.cshtml"] = 2,
			["Hospital/RehabEpisode.cshtml"] = 4,
			["Hospital/Restraints.cshtml"] = 1,
			["Hospital/Results.cshtml"] = 4,
			["Hospital/Room.cshtml"] = 1,
			["Hospital/Sms.cshtml"] = 1,
			["Hospital/SpecialtyVisit.cshtml"] = 1,
			["Hospital/Staffing.cshtml"] = 1,
			["Hospital/Supply.cshtml"] = 2,
			["Hospital/Theatre.cshtml"] = 4,
			["Hospital/TherapyDevices.cshtml"] = 1,
			["Hospital/_CarePlanPanel.cshtml"] = 1,
			["Hospital/_CdBalanceRows.cshtml"] = 1,
			["Hospital/_CdCountRows.cshtml"] = 1,
			["Hospital/_CompoundingRows.cshtml"] = 1,
			["Hospital/_ConsultRows.cshtml"] = 2,
			["Hospital/_DeskCard.cshtml"] = 1,
			["Hospital/_DeskContact.cshtml"] = 1,
			["Hospital/_DeskRows.cshtml"] = 1,
			["Hospital/_DialysisBoardRows.cshtml"] = 2,
			["Hospital/_ErPathways.cshtml"] = 2,
			["Hospital/_FormularyRequestRows.cshtml"] = 2,
			["Hospital/_HandoffRows.cshtml"] = 1,
			["Hospital/_HospitalDeviceAlarmPanel.cshtml"] = 1,
			["Hospital/_InfectionCaseRows.cshtml"] = 1,
			["Hospital/_ObsPanel.cshtml"] = 4,
			["Hospital/_PreauthReview.cshtml"] = 2,
			["Hospital/_QueueClinics.cshtml"] = 1,
			["Hospital/_RecordsRows.cshtml"] = 1,
			["Shared/_HospitalCalls.cshtml"] = 1,
		};

		static IEnumerable<string> Views(string root)
		{
			var v = Path.Combine(root, "CrossBuy", "Views");
			return Directory.GetFiles(Path.Combine(v, "Hospital"), "*.cshtml", SearchOption.AllDirectories)
				.Concat(Directory.GetFiles(Path.Combine(v, "ConsultPortal"), "*.cshtml", SearchOption.AllDirectories))
				.Concat(Directory.GetFiles(Path.Combine(v, "Shared"), "_Hospital*.cshtml"));
		}

		[Fact]
		public void Hospital_views_show_names_through_HospitalUi_Name()
		{
			var root = TestSourceRoot.Find();
			var over = new List<string>(); int files = 0;
			foreach (var f in Views(root))
			{
				files++;
				var rel = Path.GetRelativePath(Path.Combine(root, "CrossBuy", "Views"), f).Replace('\\', '/');
				var n = Regex.Matches(File.ReadAllText(f), @"DisplayName\.Of\(").Count;
				if (n > Kept.GetValueOrDefault(rel)) over.Add($"{rel}: {n} > {Kept.GetValueOrDefault(rel)}");
			}
			Assert.True(files > 250, "the views were not found");
			Assert.True(over.Count == 0, "show the name through HospitalUi.Name: " + string.Join("; ", over));
		}

		[Theory]
		[InlineData("جناح ١ — باطنة رجال", "Ward 1", "جناح 1 — باطنة رجال")]
		[InlineData("أموكسيسيلين ٥٠٠ ملغ — ٢١ كبسولة", null, "أموكسيسيلين 500 ملغ — 21 كبسولة")]
		[InlineData(null, "Room ۲", "Room 2")]
		public void A_name_is_shown_with_Latin_digits(string? ar, string? en, string shown)
		{
			var was = CultureInfo.CurrentUICulture;
			try { CultureInfo.CurrentUICulture = new CultureInfo("ar"); Assert.Equal(shown, HospitalUi.Name(ar, en)); }
			finally { CultureInfo.CurrentUICulture = was; }
		}

		[Fact]
		public void Zero_minutes_read_as_Arabic_counts_zero()
		{
			// F19: «0 دقائق» on the support desk and the pharmacy queue
			var rm = new ResourceManager("CrossBuy.Resources.HospitalResources", typeof(CrossBuy.HospitalResources).Assembly);
			Assert.Equal("0 دقيقة", HospitalUi.Duration(0, k => rm.GetString(k, new CultureInfo("ar")) ?? k));
			Assert.Equal("سم", rm.GetString("cm", new CultureInfo("ar")));
		}
	}
}
