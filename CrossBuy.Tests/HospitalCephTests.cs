using CrossBuy.BL.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// DENTAL PHASE 1 — ortho ceph. What must never happen: an angle measured on the wrong side (a proclined incisor
	// reading as retroclined), ANB losing its sign (class III read as class I), a measurement shown from a landmark not
	// placed, or a stored tracing with an unknown landmark or a non-finite coordinate accepted.
	// ==========================================================================================
	public class HospitalCephTests
	{
		private static (double X, double Y) At((double X, double Y) from, double len, double dx, double dy) => (from.X + len * dx, from.Y + len * dy);
		private static double Rad(double d) => d * Math.PI / 180;

		/// A textbook face (image coordinates, y down, the face looking right): SNA 82, SNB 80, the mandibular plane 32° to
		/// SN, Frankfort parallel to SN, the lower incisor at 90° to the mandibular plane, the upper at 103° to SN.
		private static Dictionary<string, (double X, double Y)> Face(double sna = 82, double snb = 80, double impa = 90)
		{
			var p = new Dictionary<string, (double X, double Y)> { ["S"] = (100, 100), ["N"] = (300, 100), ["Po"] = (60, 140), ["Or"] = (260, 140) };
			p["A"] = At(p["N"], 120, -Math.Cos(Rad(sna)), Math.Sin(Rad(sna)));
			p["B"] = At(p["N"], 220, -Math.Cos(Rad(snb)), Math.Sin(Rad(snb)));
			p["Go"] = (120, 300);
			p["Me"] = At(p["Go"], 180, Math.Cos(Rad(32)), Math.Sin(Rad(32)));
			// the lower incisor: its axis (apex→tip) at `impa` degrees from Me→Go, leaning forward as it rises
			double mg = Math.Atan2(-Math.Sin(Rad(32)), -Math.Cos(Rad(32)));   // the direction of Me→Go
			double li = mg + Rad(impa);
			p["L1A"] = (280, 330); p["L1T"] = At(p["L1A"], 40, Math.Cos(li), Math.Sin(li));
			p["U1A"] = (290, 200); p["U1T"] = At(p["U1A"], 45, -Math.Cos(Rad(103)), Math.Sin(Rad(103)));
			return p;
		}

		private static decimal? M(HospitalCephAnalysis a, string code) => a.Measures.Single(m => m.Code == code).Value;

		[Fact]
		public void A_textbook_face_measures_its_textbook_angles()
		{
			var a = HospitalCephRules.Analyse(Face());
			Assert.Equal(82.0m, M(a, "SNA")); Assert.Equal(80.0m, M(a, "SNB")); Assert.Equal(2.0m, M(a, "ANB"));
			Assert.Equal(32.0m, M(a, "SNMP")); Assert.Equal(32.0m, M(a, "FMA"));
			Assert.Equal(90.0m, M(a, "IMPA")); Assert.Equal(103.0m, M(a, "U1SN")); Assert.Equal(135.0m, M(a, "II"));
			Assert.Equal("I", a.SkeletalClass); Assert.Equal("Normal", a.Vertical); Assert.Empty(a.Missing);
			Assert.Equal("Normal", a.Measures.Single(m => m.Code == "SNA").Band);
			Assert.Equal("High", a.Measures.Single(m => m.Code == "FMA").Band);   // 32 against 25 ± 5
		}

		[Fact]
		public void ANB_keeps_its_sign_and_names_the_skeletal_class()
		{
			Assert.Equal("II", HospitalCephRules.Analyse(Face(sna: 84, snb: 78)).SkeletalClass);       // ANB 6
			var three = HospitalCephRules.Analyse(Face(sna: 80, snb: 83));
			Assert.Equal(-3.0m, M(three, "ANB")); Assert.Equal("III", three.SkeletalClass);
			Assert.Equal("I", HospitalCephRules.Analyse(Face(sna: 82, snb: 78)).SkeletalClass);         // ANB 4: still I
		}

		[Fact]
		public void A_proclined_lower_incisor_reads_high_and_a_retroclined_one_low()
		{
			Assert.Equal(102.0m, M(HospitalCephRules.Analyse(Face(impa: 102)), "IMPA"));
			Assert.Equal("High", HospitalCephRules.Analyse(Face(impa: 102)).Measures.Single(m => m.Code == "IMPA").Band);
			Assert.Equal("Low", HospitalCephRules.Analyse(Face(impa: 80)).Measures.Single(m => m.Code == "IMPA").Band);
		}

		[Fact]
		public void A_measurement_waits_for_its_landmarks()
		{
			var p = Face(); p.Remove("B"); p.Remove("Po");
			var a = HospitalCephRules.Analyse(p);
			Assert.Equal(82.0m, M(a, "SNA"));
			Assert.Null(M(a, "SNB")); Assert.Null(M(a, "ANB")); Assert.Null(a.SkeletalClass); Assert.Null(M(a, "FMA"));
			Assert.Null(a.Measures.Single(m => m.Code == "SNB").Band);
			Assert.Equal(new[] { "B", "Po" }, a.Missing);
			Assert.Empty(HospitalCephRules.Analyse(new Dictionary<string, (double, double)>()).Measures.Where(m => m.Value != null));
		}

		[Fact]
		public void A_stored_tracing_reads_back_and_refuses_what_is_not_a_landmark()
		{
			var p = Face();
			var back = HospitalCephRules.Read(HospitalCephRules.Write(p))!;
			Assert.Equal(HospitalCephRules.Landmarks.Length, back.Count);
			Assert.Equal(M(HospitalCephRules.Analyse(p), "SNB"), M(HospitalCephRules.Analyse(back), "SNB"));
			Assert.StartsWith("{\"S\":[100,100],\"N\":[300,100]", HospitalCephRules.Write(p));
			Assert.Empty(HospitalCephRules.Read(null)!);
			Assert.Null(HospitalCephRules.Read("{\"X\":[1,2]}"));          // not a landmark
			Assert.Null(HospitalCephRules.Read("{\"S\":[1]}"));            // not a point
			Assert.Null(HospitalCephRules.Read("{\"S\":[-1,2]}"));         // off the picture
			Assert.Null(HospitalCephRules.Read("not json"));
		}
	}
}
