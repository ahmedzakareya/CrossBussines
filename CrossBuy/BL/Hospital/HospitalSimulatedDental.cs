using System.Text;
using FellowOakDicom;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL — THE DENTAL DEVICES OF THE DEMONSTRATION ARCHIVE (the device-linking study: "dental devices: dental X-rays
	// and the intraoral scanner, as DICOM or image and STL files, onto the patient's record"). When the imaging order a
	// simulated device takes is a dental one (its service's CDT code, HospitalDentalImageKind), the device is the one a
	// dental clinic has:
	//   · an intraoral sensor — a periapical, a bitewing pair, an occlusal or a small full-mouth set: DICOM, modality IO
	//     (Digital Intra-Oral X-Ray Image Storage);
	//   · a panoramic unit — one panoramic picture of both arches: DICOM, modality PX;
	//   · an intraoral scanner — a 3D model of the lower arch: a binary STL file, as scanners export it.
	// The pictures are drawn from a phantom, never from a patient, and say so (maker and station SIMULATED, the file name
	// SIMULATED-…, the STL header). They are filed through the same path a radiographer's upload takes. DATABASE-FREE.
	// ==========================================================================================
	public static class HospitalSimulatedDentalRules
	{
		public const string StlHeader = "SIMULATED intraoral scan - demonstration, not a patient";

		/// What the dental device sends for this kind: "IO" intraoral pictures, "PX" a panoramic, "STL" a scan; null when
		/// the kind is not one of them (a CBCT, a cephalogram, a photo: the department's own device simulates it).
		public static string? DeviceOf(string? dentalKind) => dentalKind switch
		{
			HospitalDentalImageKind.Periapical or HospitalDentalImageKind.Bitewing or HospitalDentalImageKind.FullMouth or HospitalDentalImageKind.Occlusal => "IO",
			HospitalDentalImageKind.Panoramic => "PX",
			HospitalDentalImageKind.Scan3D => "STL",
			_ => null,
		};

		/// The pictures an intraoral set holds, in order: P a periapical, B a bitewing.
		public static string Set(string? dentalKind) => dentalKind switch
		{
			HospitalDentalImageKind.Bitewing => "BB",
			HospitalDentalImageKind.FullMouth => "PBBP",
			_ => "P",
		};

		/// The dental study's files, or null when the order is not a dental one this device makes.
		public static IReadOnlyList<(string Name, byte[] Bytes)>? Study(HospitalSimImagingOrder o, DateTime nowUtc, Random rng)
		{
			var device = DeviceOf(o.DentalKind);
			if (device == null) return null;
			string acc = HospitalSimulatedImagingRules.Safe(o.Accession), pre = HospitalSimulatedImagingRules.FilePrefix;
			if (device == "STL") return new[] { ($"{pre}{acc}-scan.stl", Arch(rng)) };
			string study = HospitalDicomWorklistRules.StudyUid(o.CompanyId, o.Accession);
			var series = DicomUIDGenerator.GenerateDerivedFromUUID();
			if (device == "PX")
			{
				var (w, h, px) = Panoramic(rng);
				return new[] { ($"{pre}{acc}-001.dcm", HospitalSimulatedImagingRules.Dicom(o, study, series, 1, "PX", DicomUID.DigitalXRayImageStorageForPresentation, w, h, 16, px, nowUtc)) };
			}
			var files = new List<(string, byte[])>();
			var set = Set(o.DentalKind);
			for (int i = 0; i < set.Length; i++)
			{
				var (w, h, px) = set[i] == 'B' ? Bitewing(rng, i % 2 == 1) : Periapical(rng, i > 0);
				files.Add(($"{pre}{acc}-{i + 1:000}.dcm", HospitalSimulatedImagingRules.Dicom(o, study, series, i + 1, "IO", DicomUID.DigitalIntraOralXRayImageStorageForPresentation, w, h, 16, px, nowUtc)));
			}
			return files;
		}

		// ---------------------------------------------------------------- the pictures (12 bits, bright = dense)
		private const int Air = 300, Soft = 700, Pdl = 950, Pulp = 1450, Dentin = 2500, Enamel = 3450, Filling = 4050;

		/// What a tooth is at (x, y): its crown spans `crownH` from the cemento-enamel junction `cej` toward the biting edge,
		/// its root `rootL` the other way; dir = +1 when the crown is above the junction (a lower tooth), −1 below it.
		private static int Tooth(double x, double y, double cx, double cej, int dir, double cw, double crownH, double rootL, bool filled)
		{
			double t = (cej - y) * dir, dx = Math.Abs(x - cx);   // t > 0 in the crown, < 0 in the root
			if (t >= 0 && t <= crownH)
			{
				double u = dx / cw, v = t / crownH;
				if (Math.Pow(u, 4) + Math.Pow(v, 4) > 1) return 0;
				if (filled && Math.Pow(dx / (cw * 0.45), 2) + Math.Pow((crownH - t) / (crownH * 0.35), 2) <= 1) return Filling;
				if (Math.Pow(dx / (cw * 0.32), 2) + Math.Pow((t - crownH * 0.25) / (crownH * 0.45), 2) <= 1) return Pulp;
				return Math.Pow(dx / (cw - 7), 4) + Math.Pow(t / (crownH - 7), 4) <= 1 ? Dentin : Enamel;
			}
			if (t < 0 && -t <= rootL + 4)
			{
				double r = -t / rootL, half = cw * 0.62 * Math.Pow(Math.Max(0, 1 - r), 0.6) + 2;
				if (dx > half + 4) return 0;
				if (dx > half) return Pdl;                                         // the periodontal ligament: a thin dark line
				if (r < 0.95 && dx < 2 + 3 * (1 - r)) return Pulp;                // the root canal
				return Dentin;
			}
			return 0;
		}

		private static double Bone(double x, double y, Random rng) =>
			1500 + 220 * Math.Sin(x * 0.17) * Math.Sin(y * 0.13) + 120 * Math.Sin(x * 0.05 + y * 0.07) + (rng.NextDouble() - 0.5) * 90;

		private static void Put(byte[] px, int w, int x, int y, double v)
		{
			int s = Math.Clamp((int)Math.Round(v), 0, 4095);
			px[(y * w + x) * 2] = (byte)(s & 0xFF); px[(y * w + x) * 2 + 1] = (byte)(s >> 8);
		}

		/// A periapical: three lower teeth whole, crown to apex, in their bone; one (or none) filled. 400 × 520.
		private static (int, int, byte[]) Periapical(Random rng, bool other)
		{
			const int W = 400, H = 520;
			var px = new byte[W * H * 2];
			double[] cx = { 70, 200, 330 };
			for (int y = 0; y < H; y++)
				for (int x = 0; x < W; x++)
				{
					int k = 0;
					for (int i = 0; i < 3 && k == 0; i++) k = Tooth(x, y, cx[i], 215, +1, 52, 150, 270, i == (other ? 0 : 1));
					double v = k != 0 ? k : y > 235 ? Bone(x, y, rng) : y > 195 ? Soft : Air;
					Put(px, W, x, y, v + (rng.NextDouble() - 0.5) * 70);
				}
			return (W, H, px);
		}

		/// A bitewing: the crowns of the upper and the lower back teeth meeting at the bite, the bone crests above and
		/// below. 520 × 400.
		private static (int, int, byte[]) Bitewing(Random rng, bool other)
		{
			const int W = 520, H = 400;
			var px = new byte[W * H * 2];
			double[] cx = { 90, 260, 430 };
			for (int y = 0; y < H; y++)
				for (int x = 0; x < W; x++)
				{
					int k = 0;
					for (int i = 0; i < 3 && k == 0; i++)
					{
						k = Tooth(x, y, cx[i], 85, -1, 78, 112, 160, other && i == 2);   // upper: the crown hangs down to the bite
						if (k == 0) k = Tooth(x, y, cx[i] + 18, 315, +1, 78, 112, 160, !other && i == 1);
					}
					double v = k != 0 ? k : y < 70 || y > 330 ? Bone(x, y, rng) : y < 95 || y > 305 ? Soft : Air;
					Put(px, W, x, y, v + (rng.NextDouble() - 0.5) * 70);
				}
			return (W, H, px);
		}

		/// A panoramic: both arches of sixteen teeth on the curve of the bite, the maxilla with its sinuses and the nasal
		/// cavity above, the mandible with its rami and condyles below and at the sides. 1024 × 512.
		private static (int, int, byte[]) Panoramic(Random rng)
		{
			const int W = 1024, H = 512;
			var px = new byte[W * H * 2];
			// the teeth across the arch, from the patient's right molar to the left: their widths (incisors narrow, molars wide)
			double[] widths = { 62, 60, 56, 46, 44, 44, 38, 36, 36, 38, 44, 44, 46, 56, 60, 62 };
			double total = widths.Sum(), scale = 820 / total, x0 = 102;
			var centres = new double[16]; double acc = x0;
			for (int i = 0; i < 16; i++) { centres[i] = acc + widths[i] * scale / 2; acc += widths[i] * scale; }
			int filled = rng.Next(0, 16);
			double Bite(double x) { double u = (x - 512) / 440; return 262 - 38 * u * u; }   // the occlusal plane: a smile
			for (int y = 0; y < H; y++)
				for (int x = 0; x < W; x++)
				{
					double u = (x - 512) / 440.0, bite = Bite(x);
					int k = 0;
					for (int i = 0; i < 16 && k == 0; i++)
					{
						if (Math.Abs(x - centres[i]) > 60) continue;
						double cw = widths[i] * scale * 0.46, b = Bite(centres[i]);
						bool molar = i < 3 || i > 12;
						k = Tooth(x, y, centres[i], b - 52, -1, cw, 46, molar ? 95 : 115, i == filled);
						if (k == 0) k = Tooth(x, y, centres[i], b + 54, +1, cw, 48, molar ? 105 : 130, false);
					}
					double v;
					if (k != 0) v = k;
					else
					{
						double lower = 478 - 36 * u * u;                                  // the lower border of the mandible
						bool ramus = Math.Abs(u) > 0.93 && y > 120 && y < lower;
						bool condyle = Math.Pow((Math.Abs(x - 512) - 445) / 26.0, 2) + Math.Pow((y - 112) / 20.0, 2) <= 1;
						bool sinus = Math.Pow((Math.Abs(x - 512) - 255) / 120.0, 2) + Math.Pow((y - 128) / 52.0, 2) <= 1;
						bool nose = Math.Pow((x - 512) / 70.0, 2) + Math.Pow((y - 105) / 45.0, 2) <= 1;
						if (y > bite + 8 && y < lower) v = Bone(x, y, rng);
						else if (y < bite - 8 && y > 70) v = sinus || nose ? 720 : Bone(x, y, rng) - 150;
						else if (ramus || condyle) v = Bone(x, y, rng) - 100;
						else if (Math.Abs(y - bite) <= 8) v = Air;
						else v = Soft - 150;
						if (ramus && Math.Abs(Math.Abs(u) - 0.93) < 0.01) v += 400;          // the cortex of the ramus
						if (y > lower - 10 && y < lower && Math.Abs(u) < 0.95) v += 500;      // the cortex of the lower border
					}
					Put(px, W, x, y, v + (rng.NextDouble() - 0.5) * 70);
				}
			return (W, H, px);
		}

		// ---------------------------------------------------------------- the intraoral scanner's model (binary STL, mm)
		/// The lower arch as an intraoral scanner exports it: fourteen crowns standing on the gum along the arch, in
		/// millimetres. A binary STL: 80-byte header, the triangle count, 50 bytes a triangle.
		public static byte[] Arch(Random rng)
		{
			var tris = new List<(Vec A, Vec B, Vec C)>();
			const double phiMax = 1.62;
			Vec Arc(double phi) => new(26 * Math.Sin(phi), 34 * (1 - Math.Cos(phi)), 0);   // the arch curve, incisors at the front
			(double Tx, double Ty) Along(double phi) { double tx = 26 * Math.Cos(phi), ty = 34 * Math.Sin(phi), l = Math.Sqrt(tx * tx + ty * ty); return (tx / l, ty / l); }
			// the gum: a half-ellipse swept along the arch
			const int along = 96, around = 14;
			for (int a = 0; a < along; a++)
			{
				double p0 = -phiMax - 0.08 + (2 * phiMax + 0.16) * a / along, p1 = -phiMax - 0.08 + (2 * phiMax + 0.16) * (a + 1) / along;
				for (int r = 0; r < around; r++)
				{
					double q0 = Math.PI * r / around, q1 = Math.PI * (r + 1) / around;
					Vec G(double p, double q)
					{
						var c = Arc(p); var (tx, ty) = Along(p);                         // across the arch: the normal of the curve
						double off = 6.5 * Math.Cos(q);
						return new(c.X - ty * off, c.Y + tx * off, 5.5 * Math.Sin(q));
					}
					Quad(tris, G(p0, q0), G(p1, q0), G(p1, q1), G(p0, q1));
				}
			}
			// the crowns: a domed ellipsoid each, molars widest
			double[] md = { 10.5, 10.8, 7.2, 7.0, 6.8, 5.9, 5.4, 5.4, 5.9, 6.8, 7.0, 7.2, 10.8, 10.5 };
			double sum = md.Sum(), at = -phiMax;
			for (int i = 0; i < md.Length; i++)
			{
				double span = 2 * phiMax * md[i] / sum, phi = at + span / 2; at += span;
				var c = Arc(phi); var (tx, ty) = Along(phi);
				double a = md[i] * 0.47, b = (i is < 2 or > 11 ? 5.2 : i is < 5 or > 8 ? 3.9 : 3.0), h = (i is < 2 or > 11 ? 6.4 : 8.6) + (rng.NextDouble() - 0.5) * 0.6;
				const int lon = 18, lat = 9;
				Vec P(int j, int k)
				{
					double th = 2 * Math.PI * j / lon, ph = Math.PI / 2 * k / lat;   // ph 0 at the gum, π/2 at the top
					double ex = a * Math.Cos(th) * Math.Cos(ph), ey = b * Math.Sin(th) * Math.Cos(ph), ez = 4.5 + h * Math.Sin(ph);
					if (i is < 5 or > 8) ez -= 0.8 * Math.Cos(2 * th) * Math.Sin(ph) * Math.Sin(ph);   // cusps on the back teeth
					return new(c.X + ex * tx - ey * ty, c.Y + ex * ty + ey * tx, ez);   // ex along the arch, ey across it
				}
				for (int j = 0; j < lon; j++)
					for (int k = 0; k < lat; k++)
						if (k == lat - 1) tris.Add((P(j, k), P(j + 1, k), P(j, k + 1)));
						else Quad(tris, P(j, k), P(j + 1, k), P(j + 1, k + 1), P(j, k + 1));
			}
			var ms = new MemoryStream();
			var head = new byte[80]; Encoding.ASCII.GetBytes(StlHeader).CopyTo(head, 0);
			ms.Write(head);
			ms.Write(BitConverter.GetBytes((uint)tris.Count));
			Span<byte> f = stackalloc byte[50];
			foreach (var (A, B, C) in tris)
			{
				var n = (B - A).Cross(C - A).Unit();
				int o = 0;
				foreach (var v in new[] { n, A, B, C }) { BitConverter.TryWriteBytes(f[o..], (float)v.X); BitConverter.TryWriteBytes(f[(o + 4)..], (float)v.Y); BitConverter.TryWriteBytes(f[(o + 8)..], (float)v.Z); o += 12; }
				f[48] = 0; f[49] = 0;
				ms.Write(f);
			}
			return ms.ToArray();
		}

		private static void Quad(List<(Vec, Vec, Vec)> t, Vec a, Vec b, Vec c, Vec d) { t.Add((a, b, c)); t.Add((a, c, d)); }

		private readonly record struct Vec(double X, double Y, double Z)
		{
			public static Vec operator -(Vec a, Vec b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
			public Vec Cross(Vec o) => new(Y * o.Z - Z * o.Y, Z * o.X - X * o.Z, X * o.Y - Y * o.X);
			public Vec Unit() { double l = Math.Sqrt(X * X + Y * Y + Z * Z); return l < 1e-12 ? new(0, 0, 1) : new(X / l, Y / l, Z / l); }
		}
	}
}
