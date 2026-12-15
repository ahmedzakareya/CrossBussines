using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	/// Dental phase 1b: CDT codes beside the hospital's own service code. DB-free (no test database: owner's rule).
	public class HospitalDentalCdtTests
	{
		[Theory]
		[InlineData("D2391", "D2391")]
		[InlineData(" d2391 ", "D2391")]
		[InlineData("2391", "D2391")]        // the four digits alone: the D is implied
		[InlineData("D٠١٢٠", "D0120")]       // Arabic-Indic digits
		[InlineData("", null)]
		[InlineData(null, null)]
		public void A_CDT_code_is_written_as_D_and_four_digits(string? typed, string? code) =>
			Assert.Equal((code, (string?)null), HospitalDentalCdt.Normalize(typed));

		[Theory]
		[InlineData("D239")]
		[InlineData("D23910")]
		[InlineData("X2391")]
		[InlineData("D23A1")]
		[InlineData("CPT 99213")]
		public void Anything_else_is_refused_with_the_shape_it_should_have(string typed) =>
			Assert.Equal((null, HospitalDentalCdt.Refusal), HospitalDentalCdt.Normalize(typed));

		[Fact]
		public void The_slice_adds_both_columns_the_model_reads_and_checks_them_case_sensitively()
		{
			var sql = HospitalSliceParity.Slice("hospital_dental_p1b_cdt_codes.sql");
			Assert.Contains("ALTER TABLE dbo.HospitalDentalProcedures ADD CdtCode varchar(5) NULL;", sql);
			Assert.Contains("ALTER TABLE dbo.HospitalClaimLines ADD CdtCode varchar(5) NULL;", sql);
			// the database collation is case-insensitive: without a binary collation 'd2391' would pass the CHECK
			Assert.Equal(4, System.Text.RegularExpressions.Regex.Matches(sql, @"CdtCode COLLATE Latin1_General_BIN LIKE ''D\[0-9\]\[0-9\]\[0-9\]\[0-9\]''").Count);
			Assert.Contains("SET LOCK_TIMEOUT 60000;", sql);
			var dental = HospitalSliceParity.Model(HospitalDentalModel.Configure).FindEntityType(typeof(HospitalDentalProcedure))!.FindProperty(nameof(HospitalDentalProcedure.CdtCode))!;
			var claim = HospitalSliceParity.Model(HospitalInsuranceModel.Configure).FindEntityType(typeof(HospitalClaimLine))!.FindProperty(nameof(HospitalClaimLine.CdtCode))!;
			Assert.Equal((5, false), (dental.GetMaxLength(), dental.IsUnicode()));
			Assert.Equal((5, false), (claim.GetMaxLength(), claim.IsUnicode()));
		}

		[Theory]
		[InlineData("CDT")]
		[InlineData("CDT Code")]
		[InlineData("ADA code")]
		[InlineData("رمز CDT")]
		public void A_payer_sheet_heading_for_CDT_maps_to_the_CDT_column(string heading) =>
			Assert.Equal("CdtCode", HospitalClaimSheets.Guess(heading));

		[Fact]
		public void A_procedure_code_heading_still_means_the_hospital_service_code() =>
			Assert.Equal("ServiceCode", HospitalClaimSheets.Guess("Procedure code"));

		// dental phase 1c: every standard procedure is one the dental card itself would accept
		[Fact]
		public void Every_standard_procedure_passes_the_rules_of_the_dental_card()
		{
			var all = HospitalDentalCatalogue.All;
			Assert.True(all.Count >= 40);
			Assert.Equal(all.Count, all.Select(p => p.Cdt).Distinct().Count());
			Assert.Equal(all.Count, all.Select(p => p.Code).Distinct().Count());
			Assert.All(all, p =>
			{
				Assert.Equal((p.Cdt, (string?)null), HospitalDentalCdt.Normalize(p.Cdt));
				Assert.Contains(p.Category, HospitalDentalCategory.All);
				Assert.InRange(p.Minutes, 5, 480);
				Assert.True(p.Surfaces is null or (>= 1 and <= 5), p.Cdt);
				Assert.True(p.Work == null || HospitalToothWork.Procedures.Contains(p.Work), p.Cdt);
				Assert.False(p.Surfaces != null && p.Work != null, p.Cdt);
				Assert.Equal("DEN-" + p.Cdt[1..], p.Code);   // fits the service code's 40 characters, apart from a clinic's DEN-100 style
				Assert.False(string.IsNullOrWhiteSpace(p.En), p.Cdt);
				Assert.Contains(p.Ar, c => c is >= '\u0600' and <= '\u06FF');   // the Arabic name is Arabic
			});
			// every dental category has something to offer a new clinic
			Assert.All(HospitalDentalCategory.All, c => Assert.Contains(all, p => p.Category == c));
		}

		[Fact]
		public void A_standard_procedure_s_service_code_is_DEN_and_its_CDT_digits() =>
			Assert.Equal("DEN-2391", HospitalDentalCatalogue.Of("D2391")!.Code);
	}
}
