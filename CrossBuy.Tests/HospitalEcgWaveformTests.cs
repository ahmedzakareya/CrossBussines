using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using FellowOakDicom;
using Xunit;

namespace CrossBuy.Tests
{
	// The ECG tracing in DICOM (the device-linking study, phase 5). What the simulated ECG cart writes is real 12-lead DICOM
	// and meets the same reader a real cart's file meets; the limb leads obey Einthoven's and Goldberger's laws; a file of
	// another patient or another study is never filed; the paper gets at most 250 samples a second. DATABASE-FREE.
	public sealed class HospitalEcgWaveformTests
	{
		private static readonly DateTime Now = new(2026, 12, 24, 9, 0, 0, DateTimeKind.Utc);
		private static byte[] Cart(int hr = 72, string study = "CARD-000007", string mrn = "MRN-100003") =>
			HospitalEcgWaveformRules.Write(new HospitalEcgOrder(1, study, mrn, "SIMULATED^PATIENT", hr), Now, new Random(7));
		private static HospitalEcgTrace Read(byte[] b)
		{
			var (t, why) = HospitalEcgWaveformRules.Read(new MemoryStream(b));
			Assert.Null(why);
			return t!;
		}
		private static short[] Lead(HospitalEcgTrace t, string n) => t.Leads.Single(l => l.Name == n).MicroVolts;

		[Fact]
		public void The_simulated_cart_writes_twelve_leads_that_read_back()
		{
			var t = Read(Cart());
			Assert.Equal(HospitalEcgWaveformRules.Leads, t.Leads.Select(l => l.Name).ToArray());
			Assert.Equal(500, t.Hz);
			Assert.All(t.Leads, l => Assert.Equal(5000, l.MicroVolts.Length));
			Assert.Equal("CARD-000007", t.Accession);
			Assert.Equal("MRN-100003", t.PatientId);
			Assert.True(t.Simulated);
			Assert.Equal(HospitalEcgWaveformRules.Station, t.Device);
			var ds = DicomFile.Open(new MemoryStream(Cart())).Dataset;
			Assert.Equal(DicomUID.TwelveLeadECGWaveformStorage.UID, ds.GetString(DicomTag.SOPClassUID));
			Assert.Equal("ECG", ds.GetString(DicomTag.Modality));
		}

		[Fact]
		public void The_limb_leads_obey_einthoven_and_goldberger()
		{
			var t = Read(Cart());
			short[] I = Lead(t, "I"), II = Lead(t, "II"), III = Lead(t, "III"), aVR = Lead(t, "aVR"), aVL = Lead(t, "aVL"), aVF = Lead(t, "aVF");
			for (int i = 0; i < I.Length; i++)
			{
				Assert.InRange(III[i] - (II[i] - I[i]), -6, 6);
				Assert.InRange(aVR[i] + (I[i] + II[i]) / 2.0, -6, 6);
				Assert.InRange(aVL[i] - (I[i] - II[i] / 2.0), -6, 6);
				Assert.InRange(aVF[i] - (II[i] - I[i] / 2.0), -6, 6);
			}
			// a normal axis: R tallest in II, aVR negative
			Assert.True(II.Max() > 800 && II.Max() > I.Max());
			Assert.True(aVR.Min() < -400 && aVR.Max() < 300);
		}

		[Theory]
		[InlineData(60)]
		[InlineData(90)]
		[InlineData(120)]
		public void The_tracing_beats_at_the_rate_the_cart_measured(int hr)
		{
			var II = Lead(Read(Cart(hr)), "II");
			int beats = 0;
			for (int i = 1; i < II.Length - 1; i++) if (II[i] > 700 && II[i] >= II[i - 1] && II[i] > II[i + 1]) { beats++; i += 100; }
			Assert.InRange(beats, hr / 6 - 1, hr / 6 + 1);
		}

		[Fact]
		public void A_file_that_is_not_an_ecg_is_refused()
		{
			Assert.Equal(HospitalEcgWaveformRules.NotDicom, HospitalEcgWaveformRules.Read(new MemoryStream(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 })).Refusal);
			var ds = new DicomDataset(DicomTransferSyntax.ExplicitVRLittleEndian).NotValidated();
			ds.Add(DicomTag.SOPClassUID, DicomUID.CTImageStorage);
			ds.Add(DicomTag.SOPInstanceUID, DicomUIDGenerator.GenerateDerivedFromUUID());
			var ms = new MemoryStream(); new DicomFile(ds).Save(ms); ms.Position = 0;
			Assert.Equal(HospitalEcgWaveformRules.NotEcg, HospitalEcgWaveformRules.Read(ms).Refusal);
		}

		[Theory]
		[InlineData("Lead II", null, "II")]
		[InlineData("aVR", null, "aVR")]
		[InlineData("lead v5", null, "V5")]
		[InlineData("III (Einthoven)", null, "III")]
		[InlineData(null, "131389", "III")]
		[InlineData("Unknown", "5.6.3-9-64", "aVF")]
		[InlineData("Lead X", null, null)]
		[InlineData("Respiration", "151562", null)]
		public void A_channel_is_named_by_its_meaning_or_its_code(string? meaning, string? code, string? lead) =>
			Assert.Equal(lead, HospitalEcgWaveformRules.LeadOf(meaning, code));

		[Fact]
		public void Units_become_microvolts()
		{
			Assert.Equal(1, HospitalEcgWaveformRules.ToMicroVolts("uV"));
			Assert.Equal(1000, HospitalEcgWaveformRules.ToMicroVolts("mV"));
			Assert.Null(HospitalEcgWaveformRules.ToMicroVolts("mmHg"));
		}

		[Fact]
		public void A_file_of_another_patient_or_study_is_never_filed()
		{
			var t = Read(Cart());
			var s = new HospitalCardioStudy { ID = 7, StudyNo = "CARD-000007", Kind = HospitalCardioKind.Ecg, Status = HospitalCardioStatus.Requested };
			Assert.Null(HospitalEcgWaveformRules.FileRefusal(s, "mrn-100003", t));
			Assert.Equal(HospitalEcgWaveformRules.OtherPatient, HospitalEcgWaveformRules.FileRefusal(s, "MRN-100004", t));
			Assert.Equal(HospitalEcgWaveformRules.OtherStudy, HospitalEcgWaveformRules.FileRefusal(new HospitalCardioStudy { StudyNo = "CARD-000008", Kind = HospitalCardioKind.Ecg, Status = HospitalCardioStatus.Requested }, "MRN-100003", t));
			Assert.Equal(HospitalEcgWaveformRules.Reported, HospitalEcgWaveformRules.FileRefusal(new HospitalCardioStudy { StudyNo = "CARD-000007", Kind = HospitalCardioKind.Ecg, Status = HospitalCardioStatus.Reported }, "MRN-100003", t));
			Assert.Equal(HospitalEcgWaveformRules.NotAnEcg, HospitalEcgWaveformRules.FileRefusal(new HospitalCardioStudy { StudyNo = "CARD-000007", Kind = HospitalCardioKind.Echo, Status = HospitalCardioStatus.Requested }, "MRN-100003", t));
		}

		[Fact]
		public void The_paper_gets_250_samples_a_second()
		{
			var j = System.Text.Json.JsonSerializer.Serialize(HospitalEcgWaveformRules.Json(Read(Cart())));
			using var d = System.Text.Json.JsonDocument.Parse(j);
			Assert.Equal(250, d.RootElement.GetProperty("hz").GetDouble());
			Assert.Equal(10, d.RootElement.GetProperty("seconds").GetDouble());
			Assert.Equal(12, d.RootElement.GetProperty("leads").GetArrayLength());
			Assert.Equal(2500, d.RootElement.GetProperty("leads")[0].GetProperty("uv").GetArrayLength());
		}

		[Fact]
		public void The_document_tag_names_its_study()
		{
			Assert.Equal(42, HospitalEcgWaveformRules.StudyOf(HospitalEcgWaveformRules.Metadata(42)));
			Assert.Null(HospitalEcgWaveformRules.StudyOf("{\"hospital\":\"exam-snapshot\",\"session\":1}"));
			Assert.Null(HospitalEcgWaveformRules.StudyOf(null));
			Assert.Null(HospitalEcgWaveformRules.StudyOf(HospitalEcgWaveformRules.Prefix + "x}"));
		}
	}
}
