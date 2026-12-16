using CrossBuy.BL.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL — dental phase 2a, the dental kind of an imaging order, with no database: read from the CDT code of the
	// service's dental profile; a code outside the imaging range is no kind.
	// ==========================================================================================
	public class HospitalDentalImageKindTests
	{
		[Theory]
		[InlineData("D0210", HospitalDentalImageKind.FullMouth)]
		[InlineData("D0220", HospitalDentalImageKind.Periapical)]
		[InlineData("D0230", HospitalDentalImageKind.Periapical)]
		[InlineData("D0240", HospitalDentalImageKind.Occlusal)]
		[InlineData("D0251", HospitalDentalImageKind.Extraoral)]
		[InlineData("D0272", HospitalDentalImageKind.Bitewing)]
		[InlineData("D0277", HospitalDentalImageKind.Bitewing)]
		[InlineData("D0330", HospitalDentalImageKind.Panoramic)]
		[InlineData("D0340", HospitalDentalImageKind.Ceph)]
		[InlineData("D0350", HospitalDentalImageKind.Photo)]
		[InlineData("D0364", HospitalDentalImageKind.Cbct)]
		[InlineData("D0386", HospitalDentalImageKind.Cbct)]
		[InlineData("D0801", HospitalDentalImageKind.Scan3D)]
		[InlineData("d0330", HospitalDentalImageKind.Panoramic)]
		public void An_imaging_CDT_code_names_its_kind(string cdt, string kind) => Assert.Equal(kind, HospitalDentalImageKind.Of(cdt));

		[Theory]
		[InlineData(null)]
		[InlineData("")]
		[InlineData("D2391")]   // a filling, not an image
		[InlineData("D0120")]   // an exam
		[InlineData("D0271")]   // not a CDT bitewing code
		[InlineData("D0363")]
		[InlineData("D0369")]
		[InlineData("D0805")]
		[InlineData("D033")]
		[InlineData("X0330")]
		[InlineData("D03x0")]
		public void Any_other_code_is_no_kind(string? cdt) => Assert.Null(HospitalDentalImageKind.Of(cdt));

		[Fact]
		public void Every_kind_is_listed_once()
		{
			Assert.Equal(HospitalDentalImageKind.All.Count, HospitalDentalImageKind.All.Distinct().Count());
			var seen = Enumerable.Range(0, 1000).Select(n => HospitalDentalImageKind.Of("D" + n.ToString("0000"))).Where(k => k != null).Distinct();
			Assert.All(seen, k => Assert.Contains(k, HospitalDentalImageKind.All));
		}
	}
}
