using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL SQL-145 — supplier implants received by their UDI, with no database. A scanned GS1 code gives the serial,
	// lot and expiry and keeps the GTIN; a serial typed by hand is still a serial. A code is refused rather than guessed:
	// unreadable, no serial, a lot or expiry contradicting what was typed, another product than the item, or expired.
	// A recall names a GTIN and a lot: the search finds them, and a scanned code is searched by its serial.
	// ==========================================================================================
	public class HospitalConsignmentUdiTests
	{
		private static readonly DateTime Today = new(2026, 12, 24);
		private const string Gtin = "09506000134352";
		private static readonly string Scanned = "]d201" + Gtin + "17280630" + "10LOT77" + HospitalGs1.Gs + "21SN-0042";

		private static (List<HospitalImplantLine> Lines, string? Refusal, object[] Args) Read(string[] lines, string? lot = null, DateTime? expiry = null, string? barcode = null) =>
			HospitalConsignmentRules.ReadLines(lines, lot, expiry, barcode, Today);

		[Fact]
		public void A_scanned_udi_gives_serial_lot_expiry_and_keeps_the_gtin()
		{
			var (lines, bad, _) = Read(new[] { Scanned });
			Assert.Null(bad);
			var l = Assert.Single(lines);
			Assert.Equal("SN-0042", l.Serial);
			Assert.Equal("LOT77", l.Lot);
			Assert.Equal(new DateTime(2028, 6, 30), l.Expiry);
			Assert.Equal(Gtin, l.Gtin);
			Assert.Equal("(01)" + Gtin + "(17)280630(10)LOT77(21)SN-0042", l.Udi);
		}

		[Fact]
		public void A_bracketed_udi_and_a_typed_serial_mix_on_one_receipt()
		{
			var (lines, bad, _) = Read(new[] { "(01)" + Gtin + "(17)280600(10)A1(21)S1", "  ", "PLAIN-77" }, lot: "A1", expiry: new DateTime(2028, 6, 30));
			Assert.Null(bad);
			Assert.Equal(2, lines.Count);
			Assert.Equal(new DateTime(2028, 6, 30), lines[0].Expiry);   // DD 00 is the month's last day
			Assert.Equal(("PLAIN-77", (string?)null, "A1"), (lines[1].Serial, lines[1].Gtin, lines[1].Lot));   // a typed serial takes the typed lot
		}

		[Theory]
		[InlineData("12345678")]           // eight digits typed by hand: a serial, not a retail GTIN
		[InlineData("0950600013435")]      // thirteen digits
		[InlineData("SN 2026/0001")]
		public void A_serial_typed_by_hand_stays_a_serial(string serial)
		{
			var (lines, bad, _) = Read(new[] { serial });
			Assert.Null(bad);
			Assert.Equal(serial, Assert.Single(lines).Serial);
			Assert.Null(lines[0].Gtin);
		}

		[Theory]
		[InlineData("(01)09506000134353(21)S1", "Line {0} is not a UDI that can be read: check the GTIN and its check digit")]   // a wrong check digit
		[InlineData("(01)09506000134352(10)L1", "The UDI on line {0} has no serial number (21)")]
		[InlineData("(01)09506000134352(17)261340(21)S1", "Line {0} is not a UDI that can be read: check the GTIN and its check digit")]   // month 13
		public void A_code_that_cannot_be_trusted_is_refused(string code, string why)
		{
			var (_, bad, args) = Read(new[] { "OK-1", code });
			Assert.Equal(why, bad);
			Assert.Equal(2, args[0]);   // the line, counted from 1
		}

		[Fact]
		public void A_code_contradicting_the_form_or_the_item_is_refused()
		{
			Assert.Equal("The UDI on line {0} carries lot {1}, not the lot typed", Read(new[] { Scanned }, lot: "OTHER").Refusal);
			Assert.Null(Read(new[] { Scanned }, lot: "lot77").Refusal);   // the same lot in other letters
			Assert.Equal("The UDI on line {0} carries another expiry than the one typed", Read(new[] { Scanned }, expiry: new DateTime(2028, 7, 1)).Refusal);
			Assert.Equal("The UDI on line {0} is for another product (GTIN {1})", Read(new[] { Scanned }, barcode: "4012345123456").Refusal);   // the item's EAN-13 is another GTIN
			Assert.Null(Read(new[] { Scanned }, barcode: "9506000134352").Refusal);   // the item's EAN-13 is this GTIN
			Assert.Null(Read(new[] { Scanned }, barcode: "IMP-HIP-01").Refusal);      // a house code: nothing to compare
		}

		[Fact]
		public void An_expired_implant_is_not_received()
		{
			var old = "(01)" + Gtin + "(17)261223(21)S9";
			var (_, bad, args) = Read(new[] { old });
			Assert.Equal("The implant on line {0} has expired", bad);
			Assert.Equal(1, args[0]);
			Assert.Null(Read(new[] { "(01)" + Gtin + "(17)261224(21)S9" }).Refusal);   // expiring today is still in date
			Assert.Equal("The implant on line {0} has expired", Read(new[] { "TYPED-1" }, expiry: new DateTime(2026, 12, 1)).Refusal);
		}

		[Fact]
		public void An_item_barcode_is_a_gtin_only_with_a_right_check_digit()
		{
			Assert.Equal(Gtin, HospitalConsignmentRules.ItemGtin("9506000134352"));
			Assert.Null(HospitalConsignmentRules.ItemGtin("9506000134353"));
			Assert.Null(HospitalConsignmentRules.ItemGtin("IMP-01"));
			Assert.Null(HospitalConsignmentRules.ItemGtin(null));
		}

		[Fact]
		public void A_recall_search_reads_a_scanned_code_by_its_serial()
		{
			Assert.Equal("SN-0042", HospitalConsignmentRules.Find(Scanned));
			Assert.Equal("LOT77", HospitalConsignmentRules.Find("(01)" + Gtin + "(10)LOT77"));
			Assert.Equal(Gtin, HospitalConsignmentRules.Find(" " + Gtin + " "));
			Assert.Null(HospitalConsignmentRules.Find("   "));
			Assert.Equal(60, HospitalConsignmentRules.Find(new string('x', 90))!.Length);
		}

		[Fact]
		public void The_slice_adds_the_columns_the_model_reads()
		{
			var s = HospitalSliceParity.Slice("hospital_h38_consignment.sql") + Environment.NewLine + HospitalSliceParity.Slice("hospital_consignment_udi.sql");
			HospitalSliceParity.ColumnsMatch(HospitalSliceParity.Model(HospitalConsignmentModel.Configure), s, typeof(HospitalConsignment), "HospitalConsignments");
			var udi = HospitalSliceParity.Slice("hospital_consignment_udi.sql");
			Assert.Contains("WHERE Gtin IS NOT NULL", udi);
			Assert.Contains("OBJECT_ID('dbo.HospitalConsignments','U') IS NULL", udi);
			Assert.DoesNotContain("NOT NULL;", udi);
		}
	}
}
