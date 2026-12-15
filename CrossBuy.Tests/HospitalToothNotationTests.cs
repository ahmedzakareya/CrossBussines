using CrossBuy.BL.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	/// Dental phase 1a: teeth are stored in FDI and written in the facility's notation. DB-free.
	public class HospitalToothNotationTests
	{
		[Theory]
		// Universal: 1 is the upper right third molar, round the upper arch to 16, then the lower arch from 17 (lower left) to 32
		[InlineData(18, "Universal", "1")]
		[InlineData(11, "Universal", "8")]
		[InlineData(21, "Universal", "9")]
		[InlineData(28, "Universal", "16")]
		[InlineData(38, "Universal", "17")]
		[InlineData(36, "Universal", "19")]
		[InlineData(46, "Universal", "30")]
		[InlineData(48, "Universal", "32")]
		[InlineData(55, "Universal", "A")]
		[InlineData(65, "Universal", "J")]
		[InlineData(75, "Universal", "K")]
		[InlineData(85, "Universal", "T")]
		// Palmer: the place in the quadrant inside the corner that points at the midline
		[InlineData(16, "Palmer", "6┘")]
		[InlineData(21, "Palmer", "└1")]
		[InlineData(48, "Palmer", "8┐")]
		[InlineData(33, "Palmer", "┌3")]
		[InlineData(55, "Palmer", "E┘")]
		[InlineData(71, "Palmer", "┌A")]
		// FDI, and anything unknown, writes the stored number
		[InlineData(16, "FDI", "16")]
		[InlineData(16, null, "16")]
		[InlineData(16, "Klingon", "16")]
		public void A_tooth_is_written_in_the_facility_notation(int fdi, string? notation, string label) =>
			Assert.Equal(label, HospitalToothNotation.Label(fdi, notation));

		[Fact]
		public void Every_tooth_reads_back_to_itself_in_every_notation()
		{
			var teeth = HospitalDentalRules.Upper.Concat(HospitalDentalRules.Lower).Concat(HospitalDentalRules.PrimaryUpper).Concat(HospitalDentalRules.PrimaryLower).ToList();
			Assert.Equal(52, teeth.Distinct().Count());
			foreach (var n in HospitalToothNotation.All)
			{
				var labels = teeth.Select(t => HospitalToothNotation.Label(t, n)).ToList();
				Assert.Equal(teeth.Count, labels.Distinct().Count());   // no two teeth share a label
				foreach (var t in teeth) Assert.Equal(t, HospitalToothNotation.Parse(HospitalToothNotation.Label(t, n), n));
			}
		}

		[Theory]
		[InlineData("16", "Universal", 28)]   // 16 typed in Universal is the upper left third molar, not FDI 16
		[InlineData("١٩", "Universal", 36)]   // Arabic-Indic digits
		[InlineData("k", "Universal", 75)]    // lower case
		[InlineData(" 6┘ ", "Palmer", 16)]
		[InlineData("33", "Universal", null)]
		[InlineData("U", "Universal", null)]
		[InlineData("9┘", "Palmer", null)]
		[InlineData("F┘", "Palmer", null)]
		[InlineData("6", "Palmer", null)]     // a place without its corner is not a tooth
		[InlineData("19", "FDI", null)]
		[InlineData("56", null, null)]
		[InlineData("", "FDI", null)]
		public void A_typed_tooth_is_read_in_the_facility_notation_only(string text, string? notation, int? fdi) =>
			Assert.Equal(fdi, HospitalToothNotation.Parse(text, notation));

		[Theory]
		[InlineData("3, 14", "Universal", "16,26", null)]
		[InlineData("6┘ └6", "Palmer", "16,26", null)]
		[InlineData("16, 17", "Universal", "28,38", null)]   // the same digits are other teeth in Universal
		[InlineData("16", "Palmer", null, "Write the teeth in Palmer, e.g. 6┘, └6")]
		[InlineData("33", "Universal", null, "Write the teeth as Universal numbers, e.g. 3, 14")]
		[InlineData("16, 17", null, "16,17", null)]
		public void An_image_s_teeth_are_typed_in_the_facility_notation_and_kept_in_FDI(string text, string? notation, string? teeth, string? error) =>
			Assert.Equal((teeth, error), HospitalDentalRules.ParseTeeth(text, notation));

		[Fact]
		public void A_number_that_is_not_a_tooth_is_written_as_it_is() =>
			Assert.Equal("99", HospitalToothNotation.Label(99, HospitalToothNotation.Universal));

		// the column's CHECK compares under a case-insensitive collation, so the code must read the stored value the same way
		[Theory]
		[InlineData("universal", "Universal")]
		[InlineData("PALMER", "Palmer")]
		[InlineData("fdi", "FDI")]
		[InlineData("Klingon", "FDI")]
		[InlineData(null, "FDI")]
		public void The_stored_notation_is_read_whatever_its_letter_case(string? stored, string notation) =>
			Assert.Equal(notation, HospitalToothNotation.Of(stored));

		[Fact]
		public void A_tooth_picker_lists_every_tooth_once()
		{
			Assert.Equal(32, HospitalToothNotation.PermanentTeeth.Distinct().Count());
			Assert.All(HospitalToothNotation.PermanentTeeth, n => Assert.True(HospitalDentalRules.IsTooth(n) && !HospitalDentalRules.IsPrimary(n)));
			Assert.Equal(20, HospitalToothNotation.PrimaryTeeth.Distinct().Count());
			Assert.All(HospitalToothNotation.PrimaryTeeth, n => Assert.True(HospitalDentalRules.IsPrimary(n)));
		}

		// TARGET's review of p1a: the screens wrote the notation but some inputs still took a typed FDI number, so a
		// Universal "32" was stored as FDI 32, another tooth that every guard accepts. A dental screen picks a tooth from a
		// labelled list (value FDI) or types it as text the service parses; never a bare number box.
		[Fact]
		public void No_hospital_screen_takes_a_tooth_as_a_typed_number()
		{
			var dir = Path.Combine(Root(), "CrossBuy", "Views", "Hospital");
			var bare = new System.Text.RegularExpressions.Regex(@"<input[^>]*type=""number""[^>]*data-\w+=""(tooth|teeth)""|<input[^>]*data-\w+=""(tooth|teeth)""[^>]*type=""number""");
			// every hospital view and the shared hospital partials, not only the dental ones: a claim is where a wrong tooth costs money
			var files = Directory.GetFiles(dir, "*.cshtml").Concat(Directory.GetFiles(Path.Combine(Root(), "CrossBuy", "Views", "Shared"), "_Hospital*.cshtml")).ToList();
			Assert.True(files.Count > 50, "the scan found the hospital views");
			var hits = files.Where(f => bare.IsMatch(File.ReadAllText(f))).Select(Path.GetFileName).ToList();
			Assert.Empty(hits);
			// and the chart's pickers write the label, not the number
			var chart = File.ReadAllText(Path.Combine(dir, "DentalChart.cshtml"));
			Assert.DoesNotContain("'\">' + n + '</option>'", chart);
		}

		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !Directory.Exists(Path.Combine(d.FullName, "CrossBuy", "deploy"))) d = d.Parent;
			return d!.FullName;
		}
	}
}
