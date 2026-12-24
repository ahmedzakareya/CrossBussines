using System.Reflection;
using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Controllers;
using CrossBuy.Models;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace CrossBuy.Tests
{
	// SQL-126 — simulated devices for demonstrations (owner 2026-12-22). What a simulated monitor, analyser and ECG cart
	// write must be read by the SAME parsers a real device's message meets, and nothing it writes can pass for a real
	// device's. DATABASE-FREE.
	public sealed class HospitalDeviceSimulatorTests
	{
		private static readonly DateTime Now = new(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc);

		[Fact]
		public void A_simulated_monitor_set_is_read_by_the_monitor_parser_and_stays_in_a_resting_range()
		{
			for (int seed = 0; seed < 200; seed++)
			{
				var raw = HospitalDeviceSimulatorRules.Vitals("SIM-0000ABCD", "MRN-100003", "103-A", Now, new Random(seed));
				var (s, why) = HospitalDeviceVitalRules.Parse(raw);
				Assert.Null(why);
				Assert.Equal(("SIMULATED-MONITOR", "SIM-0000ABCD", "MRN-100003", "103-A"), (s!.Device, s.MessageId, s.Mrn, s.BedCode));
				Assert.InRange(s.HeartRate!.Value, 68, 96); Assert.InRange(s.SpO2!.Value, 95, 99); Assert.InRange(s.RespRate!.Value, 14, 20);
				Assert.InRange(s.SystolicBp!.Value, 112, 134); Assert.InRange(s.DiastolicBp!.Value, 70, 84); Assert.InRange(s.TempC!.Value, 36.6m, 37.4m);
				Assert.Equal(Now, s.TakenAt);   // the time is UTC and says so (+0000)
			}
		}

		[Fact]
		public void A_simulated_analyser_answers_the_order_with_each_analyte_in_its_own_unit_and_range()
		{
			var analytes = new[] { new HospitalSimAnalyte("WBC", "10*9/L", 4.0m, 11.0m, 1), new HospitalSimAnalyte("HGB", "g/dL", 13m, 17m, 1), new HospitalSimAnalyte("PLT", "10*9/L", 150m, 400m, 0) };
			for (int seed = 0; seed < 100; seed++)
			{
				var raw = HospitalDeviceSimulatorRules.Lab("SIM-12345678", "MRN-100003", "LAB-000016", "Complete blood count", analytes, Now, new Random(seed));
				var (m, why) = HospitalHl7.ParseOru(raw);
				Assert.Null(why);
				Assert.Equal(("SIMULATED-ANALYSER", "SIM-12345678", "LAB-000016"), (m!.Device, m.MessageId, m.Placer));
				Assert.Equal(new[] { "WBC", "HGB", "PLT" }, m.Results.Select(r => r.Code));
				Assert.Equal(new[] { "10*9/L", "g/dL", "10*9/L" }, m.Results.Select(r => r.Units));
				Assert.All(m.Results, r => Assert.Equal("F", r.Status));
				for (int i = 0; i < analytes.Length; i++)
				{
					var v = decimal.Parse(m.Results[i].Value, System.Globalization.CultureInfo.InvariantCulture);
					Assert.InRange(v, analytes[i].Low, analytes[i].High);
				}
				Assert.DoesNotContain(".", m.Results[2].Value);   // the platelets keep the laboratory's 0 decimals
			}
		}

		[Fact]
		public void A_range_open_on_one_side_still_gives_a_normal_value_and_keeps_the_laboratorys_wording()
		{
			// CRP "below 5", HDL "above 40": a laboratory often defines only one limit; a test with no limit has nothing to draw from
			Assert.Null(HospitalDeviceSimulatorRules.Analyte("X", null, null, null, 0));
			Assert.Null(HospitalDeviceSimulatorRules.Analyte("X", null, 5m, 5m, 0));
			Assert.Null(HospitalDeviceSimulatorRules.Analyte("X", null, null, 0m, 0));
			var crp = HospitalDeviceSimulatorRules.Analyte("CRP", "mg/L", null, 5m, 1)!;
			var hdl = HospitalDeviceSimulatorRules.Analyte("HDL", "mg/dL", 40m, null, 0)!;
			var wbc = HospitalDeviceSimulatorRules.Analyte("WBC", "10*9/L", 4m, 11m, 1)!;
			Assert.Equal((0m, 5m, "<5.0"), (crp.Low, crp.High, crp.Range));
			Assert.Equal((40m, 60m, ">40"), (hdl.Low, hdl.High, hdl.Range));
			Assert.Equal((4m, 11m, (string?)null), (wbc.Low, wbc.High, wbc.Range));
			var analytes = new[] { crp, hdl, wbc };
			for (int seed = 0; seed < 100; seed++)
			{
				var raw = HospitalDeviceSimulatorRules.Lab("SIM-12345678", "MRN-100003", "LAB-000017", "Mixed", analytes, Now, new Random(seed));
				var (m, why) = HospitalHl7.ParseOru(raw);
				Assert.Null(why);
				for (int i = 0; i < analytes.Length; i++)
					Assert.InRange(decimal.Parse(m!.Results[i].Value, System.Globalization.CultureInfo.InvariantCulture), analytes[i].Low, analytes[i].High);
				Assert.Contains("|mg/L|<5.0|N|", raw); Assert.Contains("|mg/dL|>40|N|", raw); Assert.Contains("|10*9/L|4.0-11.0|N|", raw);
			}
		}

		[Fact]
		public void A_simulated_ecg_is_read_by_the_ecg_import_rule_line_by_line_and_never_sends_a_qtc()
		{
			var raw = HospitalDeviceSimulatorRules.Ecg("SIM-AAAABBBB", "MRN-100003", "ECG-000004", Now, new Random(7));
			var (m, why) = HospitalHl7.ParseOru(raw);
			Assert.Null(why);
			Assert.Equal(("SIMULATED-ECG", "ECG-000004"), (m!.Device, m.Placer));
			var read = m.Results.Select(HospitalEcgImportRules.Read).ToList();
			Assert.All(read, r => Assert.Null(r.Problem));
			Assert.Equal(new[] { "HR", "PR", "QRS", "QT", "AXIS", "TEXT" }, read.Select(r => r.Field));
			Assert.DoesNotContain("QTc", raw, StringComparison.OrdinalIgnoreCase);
			Assert.Contains("(simulated device)", m.Results.Last().Value);
		}

		[Fact]
		public void Nothing_simulated_can_pass_for_a_real_device()
		{
			foreach (var k in HospitalSimulatedKind.All)
			{
				Assert.True(HospitalDeviceSimulatorRules.IsSimulated(HospitalDeviceSimulatorRules.Device(k)));
				// SQL-139: the Holter station sends on the ECG cart's interface, so that interface reads back as the cart
				Assert.Equal(k == HospitalSimulatedKind.Holter ? HospitalSimulatedKind.Ecg : k == HospitalSimulatedKind.Alarm ? HospitalSimulatedKind.Monitor : k, HospitalSimulatedKind.Of(HospitalSimulatedKind.InterfaceKind(k)));
			}
			Assert.False(HospitalDeviceSimulatorRules.IsSimulated("PHILIPS-MX450"));
			Assert.False(HospitalDeviceSimulatorRules.IsSimulated(null));
			Assert.StartsWith("SIM-", HospitalDeviceSimulatorRules.ControlId(new Random(1)));
			// the HL7 delimiters in a name or number cannot break the message open
			var raw = HospitalDeviceSimulatorRules.Vitals("SIM-1", "MRN|1^2", "B&3", Now, new Random(1));
			Assert.Equal(("MRN12", "B3"), (HospitalDeviceVitalRules.Parse(raw).Set!.Mrn, HospitalDeviceVitalRules.Parse(raw).Set!.BedCode));
		}

		[Fact]
		public void Only_a_monitor_an_analyser_an_ecg_cart_an_imaging_device_or_a_pump_and_ventilator_can_be_simulated()
		{
			Assert.Null(HospitalDeviceSimulatorRules.CreateRefusal(true, HospitalInterfaceKind.VitalSigns));
			Assert.Null(HospitalDeviceSimulatorRules.CreateRefusal(true, HospitalInterfaceKind.LabResults));
			Assert.Null(HospitalDeviceSimulatorRules.CreateRefusal(true, HospitalInterfaceKind.CardioResults));
			Assert.Null(HospitalDeviceSimulatorRules.CreateRefusal(true, HospitalInterfaceKind.ImagingWorklist));          // the demonstration archive's scanner
			Assert.Null(HospitalDeviceSimulatorRules.CreateRefusal(true, HospitalInterfaceKind.TherapyDevices));          // SQL-137: the pump and ventilator
			Assert.NotNull(HospitalDeviceSimulatorRules.CreateRefusal(true, HospitalInterfaceKind.NerveResults));
			Assert.Null(HospitalDeviceSimulatorRules.CreateRefusal(false, HospitalInterfaceKind.ImagingWorklist));   // a real device: as before
			Assert.Null(HospitalSimulatedKind.InterfaceKind("printer"));
		}

		[Fact]
		public void A_simulated_study_is_real_DICOM_filed_by_its_series_and_never_passes_for_a_patients()
		{
			var order = new HospitalSimImagingOrder(1, "RAD-000042", "CT", "MRN-100003", "Abdelrahman^Khaled", "Chest CT");
			var ct = HospitalSimulatedImagingRules.Study(order, Now, new Random(3));
			Assert.Equal(HospitalSimulatedImagingRules.Slices, ct.Count);
			var heads = ct.Select(f =>
			{
				Assert.Equal(HospitalRadImageRules.Dicom, HospitalRadImageRules.Sniff(f.Bytes));          // what the upload's sniffing reads
				Assert.True(HospitalSimulatedImagingRules.IsSimulatedFile(f.Name));
				return HospitalRadImageRules.ReadHeader(new MemoryStream(f.Bytes))!;
			}).ToList();
			Assert.Single(heads.Select(h => h.SeriesUid).Distinct());                                    // one series: one tile of slices
			Assert.Equal(Enumerable.Range(1, ct.Count), heads.Select(h => h.Instance!.Value));
			Assert.All(heads, h => Assert.Equal("CT", h.Modality));
			Assert.All(heads, h => Assert.StartsWith("SIMULATED", h.Series));
			var ds = FellowOakDicom.DicomFile.Open(new MemoryStream(ct[0].Bytes)).Dataset;
			Assert.Equal(("RAD-000042", "MRN-100003", HospitalDicomWorklistRules.StudyUid(1, "RAD-000042")),
				(ds.GetString(FellowOakDicom.DicomTag.AccessionNumber), ds.GetString(FellowOakDicom.DicomTag.PatientID), ds.GetString(FellowOakDicom.DicomTag.StudyInstanceUID)));
			Assert.Equal(HospitalSimulatedImagingRules.Comment, ds.GetString(FellowOakDicom.DicomTag.ImageComments));
			Assert.Equal("SIMULATED", ds.GetString(FellowOakDicom.DicomTag.Manufacturer));
			Assert.Equal((long)(512 * 512 * 2), FellowOakDicom.Imaging.DicomPixelData.Create(ds).GetFrame(0).Size);   // the pixels are there, uncompressed
			Assert.Equal("SIMULATED CT - demonstration", ds.GetString(FellowOakDicom.DicomTag.SeriesDescription));   // plain ASCII: every viewer reads it
			var arabic = HospitalSimulatedImagingRules.Study(order with { Modality = "XR", PatientName = "خالد^عبد الرحمن" }, Now, new Random(1));
			Assert.Equal("خالد^عبد الرحمن", FellowOakDicom.DicomFile.Open(new MemoryStream(arabic[0].Bytes)).Dataset.GetString(FellowOakDicom.DicomTag.PatientName));   // UTF-8 declared
			foreach (var (m, want) in new[] { ("XR", "DX"), ("US", "US"), ("MR", "MR") })
			{
				var st = HospitalSimulatedImagingRules.Study(order with { Modality = m }, Now, new Random(1));
				Assert.Equal(m == "MR" ? HospitalSimulatedImagingRules.Slices : 1, st.Count);
				Assert.Equal(want, HospitalRadImageRules.ReadHeader(new MemoryStream(st[0].Bytes))!.Modality);
			}
			Assert.False(HospitalSimulatedImagingRules.IsSimulatedFile("chest.dcm"));
			Assert.Equal(("CT · 12 pictures", "CT · 12 صورة", "صورة واحدة"), (HospitalConsultSessionRules.PicturesLine("CT", 12, true),
				HospitalConsultSessionRules.PicturesLine("CT", 12, false), HospitalConsultSessionRules.PicturesLine(null, 1, false)));
		}

		[Fact]
		public void The_receivers_answer_is_read_from_its_msa_segment()
		{
			Assert.Equal(("AA", (string?)null), HospitalDeviceSimulatorRules.Ack("MSH|^~\\&|A|B|C|D|1||ACK^R01|1|P|2.5\rMSA|AA|SIM-1\r"));
			Assert.Equal(("AR", "No ECG study has this number"), HospitalDeviceSimulatorRules.Ack("MSH|x\rMSA|AR|SIM-1|No ECG study has this number\r"));
			Assert.Equal("AR", HospitalDeviceSimulatorRules.Ack(null).Code);
		}

		[Fact]
		public void An_ecg_reads_in_one_line()
		{
			var s = new HospitalCardioStudy { HeartRate = 72, PrMs = 160, QrsMs = 92, QtMs = 380, QtcMs = 412, Axis = 45, DeviceInterpretation = "Sinus rhythm." };
			Assert.Equal("HR 72 · PR 160 ms · QRS 92 ms · QT 380 ms · QTc 412 ms · Axis 45° — Sinus rhythm.", HospitalConsultSessionRules.EcgLine(s));
			s.Interpretation = "Normal ECG";   // the cardiologist's word replaces the cart's
			Assert.EndsWith("— Normal ECG", HospitalConsultSessionRules.EcgLine(s));
		}

		[Fact]
		public void The_flag_and_the_channel_match_their_slice()
		{
			var model = HospitalSliceParity.Model(HospitalInterfaceModel.Configure);
			var p = model.FindEntityType(typeof(HospitalInterface))!.FindProperty(nameof(HospitalInterface.IsSimulated))!;
			Assert.Equal(typeof(bool), p.ClrType); Assert.False(p.IsNullable);
			Assert.True(HospitalInterfaceChannel.Simulated.Length <= 5);   // Channel nvarchar(5)
			var s = HospitalSliceParity.Slice("hospital_simulated_devices.sql");
			Assert.Contains("ALTER TABLE dbo.HospitalInterfaces ADD IsSimulated bit NOT NULL CONSTRAINT DF_HospitalInterfaces_IsSimulated DEFAULT (0);", s);
			Assert.Contains("CHECK (Channel IN (''HTTPS'',''MLLP'',''SIM''))", s);
			Assert.Contains("THROW 52711", s);
		}

		[Fact]
		public void Sending_a_simulated_reading_is_the_treating_sides_and_anti_forgery()
		{
			var m = typeof(HospitalController).GetMethod(nameof(HospitalController.ConsultExamSimulate))!;
			Assert.NotNull(m.GetCustomAttribute<HttpPostAttribute>());
			Assert.NotNull(m.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
			Assert.Equal(HospitalActions.Consult, (string)m.GetCustomAttributesData().Single(a => a.AttributeType == typeof(HospitalPermAttribute)).ConstructorArguments[0].Value!);
			Assert.Null(typeof(ConsultPortalController).GetMethod("ExamSimulate"));   // the consultant abroad never makes a device send
		}
	}
}
