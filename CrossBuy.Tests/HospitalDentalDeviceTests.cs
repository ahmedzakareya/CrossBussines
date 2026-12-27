using System.Text.RegularExpressions;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using FellowOakDicom;
using Xunit;

namespace CrossBuy.Tests
{
	// Dental devices (the device-linking study). A dental imaging order is taken by the device a dental clinic has: an
	// intraoral sensor (DICOM IO), a panoramic unit (DICOM PX) or an intraoral scanner (a binary STL), each file meeting
	// the same sniffing and reading a real file meets; a station without a DICOM network files its picture on the open
	// order its number names, and a file of another patient or order is refused. DATABASE-FREE.
	public sealed class HospitalDentalDeviceTests
	{
		private static readonly DateTime Now = new(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc);
		private static string Src(string p)
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return File.ReadAllText(Path.Combine(d?.FullName ?? throw new InvalidOperationException("repo root not found"), p));
		}
		private static HospitalSimImagingOrder Order(string? kind, string modality = "XR") => new(1, "RAD-000051", modality, "MRN-100003", "Abdelrahman^Khaled", "Dental", kind);

		[Theory]
		[InlineData(HospitalDentalImageKind.Periapical, 1, 400, 520)]
		[InlineData(HospitalDentalImageKind.Occlusal, 1, 400, 520)]
		[InlineData(HospitalDentalImageKind.Bitewing, 2, 520, 400)]
		[InlineData(HospitalDentalImageKind.FullMouth, 4, 400, 520)]
		public void The_intraoral_sensor_sends_IO_pictures(string kind, int count, int w, int h)
		{
			var files = HospitalSimulatedImagingRules.Study(Order(kind), Now, new Random(5));
			Assert.Equal(count, files.Count);
			var heads = files.Select(f =>
			{
				Assert.Equal(HospitalRadImageRules.Dicom, HospitalRadImageRules.Sniff(f.Bytes));
				Assert.True(HospitalSimulatedImagingRules.IsSimulatedFile(f.Name));
				return HospitalRadImageRules.ReadHeader(new MemoryStream(f.Bytes))!;
			}).ToList();
			Assert.All(heads, x => Assert.Equal("IO", x.Modality));
			Assert.Single(heads.Select(x => x.SeriesUid).Distinct());
			Assert.Equal(Enumerable.Range(1, count), heads.Select(x => x.Instance!.Value));
			var ds = DicomFile.Open(new MemoryStream(files[0].Bytes)).Dataset;
			Assert.Equal(DicomUID.DigitalIntraOralXRayImageStorageForPresentation.UID, ds.GetString(DicomTag.SOPClassUID));
			Assert.Equal((w, h), ((int)ds.GetSingleValue<ushort>(DicomTag.Columns), (int)ds.GetSingleValue<ushort>(DicomTag.Rows)));
			Assert.Equal(("RAD-000051", "MRN-100003", "SIMULATED"), (ds.GetString(DicomTag.AccessionNumber), ds.GetString(DicomTag.PatientID), ds.GetString(DicomTag.Manufacturer)));
		}

		[Fact]
		public void The_panoramic_unit_sends_one_wide_PX_picture_with_teeth_brighter_than_bone()
		{
			var files = HospitalSimulatedImagingRules.Study(Order(HospitalDentalImageKind.Panoramic), Now, new Random(5));
			var f = Assert.Single(files);
			var ds = DicomFile.Open(new MemoryStream(f.Bytes)).Dataset;
			Assert.Equal("PX", ds.GetString(DicomTag.Modality));
			Assert.Equal((1024, 512), ((int)ds.GetSingleValue<ushort>(DicomTag.Columns), (int)ds.GetSingleValue<ushort>(DicomTag.Rows)));
			var px = FellowOakDicom.Imaging.DicomPixelData.Create(ds).GetFrame(0).Data;
			int At(int x, int y) => px[(y * 1024 + x) * 2] | (px[(y * 1024 + x) * 2 + 1] << 8);
			// x 531 is the middle of the left central incisor; the bite runs at y 262 there
			Assert.InRange(At(541, 235), 2300, 3600);   // the upper incisor's crown beside its pulp: dentin
			Assert.InRange(At(531, 262), 0, 450);       // the bite between the arches: air
			Assert.InRange(At(531, 458), 1100, 1950);   // the mandible's bone under the incisor's apex
			Assert.True(At(541, 235) > At(531, 458) && At(531, 458) > At(531, 262));
		}

		[Fact]
		public void The_intraoral_scanner_sends_a_binary_STL_the_upload_accepts()
		{
			var f = Assert.Single(HospitalSimulatedImagingRules.Study(Order(HospitalDentalImageKind.Scan3D), Now, new Random(5)));
			Assert.EndsWith(".stl", f.Name);
			Assert.True(HospitalSimulatedImagingRules.IsSimulatedFile(f.Name));
			Assert.Equal(HospitalRadImageRules.Stl, HospitalRadImageRules.SniffStl(f.Bytes));
			Assert.Null(HospitalRadImageRules.UploadRefusal(HospitalRadStatus.Scheduled, f.Bytes.Length, HospitalRadImageRules.Stl));
			Assert.StartsWith(HospitalSimulatedDentalRules.StlHeader, System.Text.Encoding.ASCII.GetString(f.Bytes, 0, 80));
			uint n = BitConverter.ToUInt32(f.Bytes, 80);
			Assert.InRange(n, 3000u, 20000u);
			for (int i = 0; i < n; i++)
				for (int k = 12; k < 48; k += 4)
				{
					float v = BitConverter.ToSingle(f.Bytes, 84 + i * 50 + k);
					Assert.True(float.IsFinite(v) && Math.Abs(v) < 80, $"triangle {i} holds {v}");   // a mouth, in millimetres
				}
		}

		[Fact]
		public void Other_kinds_keep_the_departments_own_device()
		{
			foreach (var k in new[] { HospitalDentalImageKind.Cbct, HospitalDentalImageKind.Ceph, HospitalDentalImageKind.Photo, null })
				Assert.Null(HospitalSimulatedDentalRules.DeviceOf(k));
			var cbct = HospitalSimulatedImagingRules.Study(Order(HospitalDentalImageKind.Cbct, "CT"), Now, new Random(1));
			Assert.Equal(HospitalSimulatedImagingRules.Slices, cbct.Count);
			Assert.Equal("CT", HospitalRadImageRules.ReadHeader(new MemoryStream(cbct[0].Bytes))!.Modality);
		}

		[Fact]
		public void A_file_of_another_patient_or_order_is_refused()
		{
			Assert.Null(HospitalImagingInboundRules.Refusal("MRN-100003", "RAD-000051", null, null));          // a scan or a picture names nothing: the address does
			Assert.Null(HospitalImagingInboundRules.Refusal("MRN-100003", "RAD-000051", "mrn-100003", "rad-000051"));
			Assert.Equal(HospitalImagingInboundRules.OtherPatient, HospitalImagingInboundRules.Refusal("MRN-100003", "RAD-000051", "MRN-100004", null));
			Assert.Equal(HospitalImagingInboundRules.OtherOrder, HospitalImagingInboundRules.Refusal("MRN-100003", "RAD-000051", null, "RAD-000052"));
			var f = HospitalSimulatedImagingRules.Study(Order(HospitalDentalImageKind.Periapical), Now, new Random(5))[0];
			Assert.Equal(("MRN-100003", "RAD-000051"), HospitalImagingInboundRules.DicomIds(new MemoryStream(f.Bytes)));
			Assert.Equal((null, null), HospitalImagingInboundRules.DicomIds(new MemoryStream(new byte[] { 1, 2, 3 })));
		}

		[Fact]
		public void The_device_address_opens_only_an_imaging_interface_and_files_through_the_upload()
		{
			var src = Src("CrossBuy/Controllers/HospitalInterfaceApiController.cs");
			Assert.Matches(@"\[HttpPost\(""\{code\}/images""\)\][\s\S]{0,300}OpenAsync\(code, HospitalInterfaceKind\.ImagingWorklist, ct\)", src);
			var inbound = Src("CrossBuy/BL/Hospital/HospitalImagingInbound.cs");
			Assert.Contains("images.UploadAsync(ctx, order.Id", inbound);                     // the radiographer's own path and rights (p142: the order is a projection with Id since p103)
			Assert.Contains("HospitalImagingInboundRules.Open.Contains(o.Status)", inbound);    // never a signed report
			Assert.DoesNotMatch(new Regex(@"\.Add\(|SaveChanges"), inbound);                      // it writes nothing itself
		}
	}
}
