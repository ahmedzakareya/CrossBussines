using System.Globalization;
using FellowOakDicom;
using FellowOakDicom.Imaging;
using FellowOakDicom.IO.Buffer;

namespace CrossBuy.BL.Hospital
{
	/// The order a simulated imaging device works on: what a scanner reads from the worklist before it scans.
	/// DentalKind: the dental kind of the order (HospitalDentalImageKind), when its service carries a dental imaging code.
	public sealed record HospitalSimImagingOrder(int CompanyId, string Accession, string Modality, string Mrn, string? PatientName, string? Exam, string? DentalKind = null);

	// ==========================================================================================
	// HOSPITAL — THE DEMONSTRATION IMAGING ARCHIVE (the study's phase 3: "a demo PACS"). A simulated imaging device does
	// what a scanner does with the hospital's worklist: it takes an imaging order (accession number, patient, modality),
	// makes the study and files its pictures on the order, where the built-in viewer reads them and the radiologist
	// reports. The pictures are real DICOM files (uncompressed, the same reader a real file meets), drawn from a phantom,
	// never from a patient: a chest in slices for CT and MR, one chest picture for X-ray, one sector for ultrasound.
	// Nothing they hold can pass for a real study: the maker, the station and the series are SIMULATED, and every file
	// says so in its comments. DATABASE-FREE.
	// ==========================================================================================
	public static class HospitalSimulatedImagingRules
	{
		public const string Maker = "SIMULATED";
		public const string Station = "SIMULATED-IMAGING";
		public const string FilePrefix = "SIMULATED-";
		public const string Comment = "Simulated device: a phantom, not a patient's image";
		public const int Slices = 12;

		public static bool IsSimulatedFile(string? fileName) => fileName != null && fileName.StartsWith(FilePrefix, StringComparison.OrdinalIgnoreCase);

		/// How many pictures a study of this modality holds: slices for a cross-sectional study, one picture otherwise.
		public static int Count(string? modality) => Norm(modality) is "CT" or "MR" ? Slices : 1;

		static string Norm(string? modality) => (modality ?? "").Trim().ToUpperInvariant() switch
		{
			"CT" => "CT", "MR" or "MRI" => "MR", "US" => "US", _ => "XR",
		};

		static DicomUID SopClass(string m) => m switch
		{
			"CT" => DicomUID.CTImageStorage, "MR" => DicomUID.MRImageStorage, "US" => DicomUID.UltrasoundImageStorage, _ => DicomUID.DigitalXRayImageStorageForPresentation,
		};

		/// The study's files, each a DICOM Part 10 file and its name, in their instance order.
		public static IReadOnlyList<(string Name, byte[] Bytes)> Study(HospitalSimImagingOrder o, DateTime nowUtc, Random rng)
		{
			// a dental order: the sensor's intraoral pictures, the panoramic unit's picture, or the intraoral scanner's model
			if (HospitalSimulatedDentalRules.Study(o, nowUtc, rng) is { } dental) return dental;
			string m = Norm(o.Modality), study = HospitalDicomWorklistRules.StudyUid(o.CompanyId, o.Accession);
			var series = DicomUIDGenerator.GenerateDerivedFromUUID();
			int n = Count(m);
			var files = new List<(string, byte[])>(n);
			for (int i = 1; i <= n; i++)
			{
				var (w, h, bits, pixels) = m switch
				{
					"CT" or "MR" => Axial(m, (i - 0.5) / n, rng),
					"US" => Sector(rng),
					_ => Chest(rng),
				};
				files.Add(($"{FilePrefix}{Safe(o.Accession)}-{i:000}.dcm", Dicom(o, study, series, i, m == "XR" ? "DX" : m, SopClass(m), w, h, bits, pixels, nowUtc)));
			}
			return files;
		}

		/// One picture as a DICOM Part 10 file: the order's patient and accession, the device marked SIMULATED. m is the
		/// DICOM modality written (DX, CT, MR, US; IO and PX for the dental pictures).
		internal static byte[] Dicom(HospitalSimImagingOrder o, string study, DicomUID series, int i, string m, DicomUID sop, int w, int h, int bits, byte[] pixels, DateTime nowUtc)
		{
			var ds = new DicomDataset(DicomTransferSyntax.ExplicitVRLittleEndian).NotValidated();
			ds.Add(DicomTag.SpecificCharacterSet, "ISO_IR 192");   // UTF-8: a patient's Arabic name and the exam's survive
			ds.Add(DicomTag.SOPClassUID, sop);
			ds.Add(DicomTag.SOPInstanceUID, DicomUIDGenerator.GenerateDerivedFromUUID());
			ds.Add(DicomTag.StudyInstanceUID, study);
			ds.Add(DicomTag.SeriesInstanceUID, series);
			ds.Add(DicomTag.Modality, m);
			ds.Add(DicomTag.AccessionNumber, Clip(o.Accession, 16));
			ds.Add(DicomTag.PatientID, Clip(o.Mrn, 64));
			ds.Add(DicomTag.PatientName, Clip(o.PatientName ?? "", 64));
			ds.Add(DicomTag.StudyDescription, Clip(o.Exam ?? m, 64));
			ds.Add(DicomTag.SeriesDescription, Maker + " " + (m == "DX" ? "XR" : m) + " - demonstration");
			ds.Add(DicomTag.Manufacturer, Maker);
			ds.Add(DicomTag.StationName, Station);
			ds.Add(DicomTag.ImageComments, Comment);
			ds.Add(DicomTag.StudyDate, nowUtc.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
			ds.Add(DicomTag.StudyTime, nowUtc.ToString("HHmmss", CultureInfo.InvariantCulture));
			ds.Add(DicomTag.SeriesNumber, "1");
			ds.Add(DicomTag.InstanceNumber, i.ToString(CultureInfo.InvariantCulture));
			if (m is "CT" or "MR")
			{
				ds.Add(DicomTag.SliceThickness, "5");
				ds.Add(DicomTag.ImagePositionPatient, "-192", "-192", ((i - 1) * 5).ToString(CultureInfo.InvariantCulture));
				ds.Add(DicomTag.ImageOrientationPatient, "1", "0", "0", "0", "1", "0");
				ds.Add(DicomTag.PixelSpacing, "0.75", "0.75");
			}
			if (m == "CT")
			{
				ds.Add(DicomTag.RescaleIntercept, "-1024"); ds.Add(DicomTag.RescaleSlope, "1");
				ds.Add(DicomTag.WindowCenter, "-400"); ds.Add(DicomTag.WindowWidth, "1600");   // lungs and bone both readable
			}
			ds.Add(DicomTag.BitsAllocated, (ushort)bits);
			var px = DicomPixelData.Create(ds, true);
			px.Width = (ushort)w; px.Height = (ushort)h; px.SamplesPerPixel = 1;
			px.BitsStored = (ushort)(bits == 16 ? 12 : 8); px.HighBit = (ushort)(px.BitsStored - 1);
			px.PixelRepresentation = PixelRepresentation.Unsigned; px.PhotometricInterpretation = PhotometricInterpretation.Monochrome2;
			px.AddFrame(new MemoryByteBuffer(pixels));
			var ms = new MemoryStream();
			new DicomFile(ds).Save(ms);
			return ms.ToArray();
		}

		static string Clip(string s, int n) => s.Length <= n ? s : s[..n];
		internal static string Safe(string s) => new string(s.Where(c => char.IsLetterOrDigit(c) || c == '-').ToArray());
		static bool In(double x, double y, double cx, double cy, double a, double b) => (x - cx) * (x - cx) / (a * a) + (y - cy) * (y - cy) / (b * b) <= 1;

		/// One axial slice of a chest phantom at height z (0 the lung bases, 1 the apices), 512 × 512, 12 bits: CT in
		/// Hounsfield units + 1024; MR as tissue brightness (fat bright, lung dark, bone marrow mid). The shapes are drawn
		/// on a 256 grid and sampled every half pixel, so their edges stay smooth.
		static (int, int, int, byte[]) Axial(string m, double z, Random rng)
		{
			const int N = 512;
			var px = new byte[N * N * 2];
			double lung = 0.55 + 0.45 * Math.Sin(Math.PI * Math.Clamp(z * 0.9 + 0.1, 0, 1));   // the lungs widest mid-chest
			double heart = Math.Max(0, 1 - Math.Abs(z - 0.35) * 2.4);                             // the heart sits low
			bool ct = m == "CT";
			for (int py = 0; py < N; py++)
				for (int px0 = 0; px0 < N; px0++)
				{
					double x = px0 / 2.0, y = py / 2.0, v;   // CT: Hounsfield; MR: brightness 0..1000
					if (!In(x, y, 128, 134, 112, 84)) v = ct ? -1000 : 0;
					else if (!In(x, y, 128, 134, 100, 74)) v = ct ? -100 : 900;                       // the fat under the skin
					else
					{
						v = ct ? 40 : 350;                                                              // muscle and soft tissue
						if (In(x, y, 84, 128, 34 * lung, 48 * lung) || In(x, y, 172, 128, 36 * lung, 48 * lung)) v = ct ? -850 : 30;
						if (heart > 0 && In(x, y, 142, 146, 34 * heart + 1, 28 * heart + 1)) v = ct ? 45 : 420;
						if (In(x, y, 116, 104, 9, 9)) v = ct ? 180 : 80;                                // the aorta
						if (In(x, y, 128, 186, 15, 13)) v = ct ? 650 : 500;                             // the vertebral body
						if (In(x, y, 128, 205, 6, 6)) v = ct ? 15 : 700;                                // the spinal canal
						if (In(x, y, 128, 60, 7, 5)) v = ct ? 600 : 450;                                // the sternum
						for (int r = 0; r < 7; r++)                                                     // the ribs, both sides
						{
							double t = Math.PI * (0.18 + r * 0.11), rx = 104 * Math.Cos(t), ry = 77 * Math.Sin(t);
							if (In(x, y, 128 + rx, 134 + ry * (r < 4 ? -1 : 1), 5, 5) || In(x, y, 128 - rx, 134 + ry * (r < 4 ? -1 : 1), 5, 5)) v = ct ? 750 : 500;
						}
					}
					v += (rng.NextDouble() - 0.5) * (ct ? 30 : 40);
					int s = ct ? (int)Math.Round(v + 1024) : (int)Math.Round(v * 4);
					s = Math.Clamp(s, 0, 4095);
					px[(py * N + px0) * 2] = (byte)(s & 0xFF); px[(py * N + px0) * 2 + 1] = (byte)(s >> 8);
				}
			return (N, N, 16, px);
		}

		/// A frontal chest picture, 512 × 512, 12 bits, bright where the X-rays were stopped: bone and the heart.
		static (int, int, int, byte[]) Chest(Random rng)
		{
			const int N = 512;
			var px = new byte[N * N * 2];
			for (int y = 0; y < N; y++)
				for (int x = 0; x < N; x++)
				{
					double v = 300;
					if (In(x, y, 256, 290, 215, 225))
					{
						v = 1900;
						bool lung = In(x, y, 178, 250, 72, 150) || In(x, y, 336, 250, 78, 150);
						if (lung && y < 380) v = 800 + (y - 100) * 1.2;
						if (In(x, y, 282, 335, 88, 78)) v = 2400;                                        // the heart's shadow
						if (Math.Abs(x - 256) < 13 && y > 60) v = 2700;                                    // the spine
						for (int r = 0; r < 9; r++)                                                         // the ribs
						{
							double y0 = 120 + r * 30 + 0.0025 * (x - 256) * (x - 256);
							if (Math.Abs(y - y0) < 5 && Math.Abs(x - 256) > 20 && Math.Abs(x - 256) < 200 && !In(x, y, 282, 335, 88, 78)) v += 380;
						}
						if (y > 95 && y < 108 && Math.Abs(x - 256) > 30 && Math.Abs(x - 256) < 170 && Math.Abs(y - (95 + Math.Abs(x - 256) * 0.06)) < 6) v += 700;   // the clavicles
					}
					v += (rng.NextDouble() - 0.5) * 60;
					int s = Math.Clamp((int)Math.Round(v), 0, 4095);
					px[(y * N + x) * 2] = (byte)(s & 0xFF); px[(y * N + x) * 2 + 1] = (byte)(s >> 8);
				}
			return (N, N, 16, px);
		}

		/// An ultrasound sector, 256 × 256, 8 bits: speckle in a fan, with a dark round structure (a fluid-filled organ).
		static (int, int, int, byte[]) Sector(Random rng)
		{
			const int N = 256;
			var px = new byte[N * N];
			for (int y = 0; y < N; y++)
				for (int x = 0; x < N; x++)
				{
					double dx = x - 128, dy = y - 8, r = Math.Sqrt(dx * dx + dy * dy), a = Math.Atan2(dx, dy);
					if (r > 240 || Math.Abs(a) > 0.62) continue;
					double v = 60 + 90 * rng.NextDouble() * rng.NextDouble() * (1 - r / 400);
					if (In(x, y, 128, 130, 38, 28)) v = 8 + 10 * rng.NextDouble();                    // the fluid: black
					else if (In(x, y, 128, 130, 44, 34)) v += 70;                                     // its bright wall
					px[y * N + x] = (byte)Math.Clamp((int)v, 0, 255);
				}
			return (N, N, 8, px);
		}
	}
}
