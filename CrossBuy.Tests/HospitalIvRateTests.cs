using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// SQL-148 — an infusion order carries its rate as numbers. The pump rate is worked out by the server from the doctor's
	// rate, unit, weight and strength; the pump programme reads it, and the dose text is only the fallback of an order written
	// before. DB-free: the arithmetic, the refusals (each naming its field), and the slice matched to the model.
	// ==========================================================================================
	public class HospitalIvRateTests
	{
		static HospitalIvRateInput In(decimal? rate, string? unit, decimal? kg = null, decimal? amount = null, string? concUnit = null, decimal? vol = null,
			decimal? vtbi = null, int? min = null) => new(rate, unit, kg, amount, concUnit, vol, vtbi, min);

		[Theory]
		[InlineData("80", "mL/h", null, null, null, null, "80")]
		[InlineData("5", "mcg/kg/min", "70", "400", "mg", "250", "13.13")]      // dopamine: 21000 mcg/h over 1600 mcg/mL = 13.125
		[InlineData("5", "mcg/kg/min", "70", "400000", "mcg", "250", "13.13")]  // the same strength written in mcg
		[InlineData("10", "mg/h", null, "250", "mg", "50", "2")]                // furosemide 5 mg/mL
		[InlineData("10", "mg/h", null, "250000", "mcg", "50", "2")]
		[InlineData("4", "units/h", null, "50", "units", "50", "4")]            // insulin 1 unit/mL
		public void The_pump_rate_is_worked_out_in_mL_per_hour(string rate, string unit, string? kg, string? amount, string? concUnit, string? vol, string mlh)
		{
			static decimal? D(string? v) => v == null ? null : decimal.Parse(v, System.Globalization.CultureInfo.InvariantCulture);
			Assert.Equal(D(mlh), HospitalIvRateRules.MlH(D(rate), unit, D(kg), D(amount), concUnit, D(vol)));
		}

		[Fact]
		public void A_rate_that_misses_what_it_needs_works_out_at_nothing()
		{
			Assert.Null(HospitalIvRateRules.MlH(5, HospitalIvRateUnit.McgKgMin, null, 400, "mg", 250));   // no weight
			Assert.Null(HospitalIvRateRules.MlH(10, HospitalIvRateUnit.MgH, null, null, "mg", 50));        // no strength
			Assert.Null(HospitalIvRateRules.MlH(4, HospitalIvRateUnit.UnitsH, null, 50, "mg", 50));        // units against mg
			Assert.Null(HospitalIvRateRules.MlH(0, HospitalIvRateUnit.MlH, null, null, null, null));
		}

		static void Refused(HospitalIvRateInput i, string field, string error, string? route = HospitalMedRoute.Intravenous, bool prn = false)
		{
			var r = HospitalIvRateRules.Refusal(i, route, prn);
			Assert.NotNull(r);
			Assert.Equal(field, r!.Field);
			Assert.Equal(error, r.Error);
		}

		[Fact]
		public void Each_refusal_names_the_field_it_is_about()
		{
			Refused(In(80, "mL/h"), HospitalIvRateRules.FRoute, HospitalIvRateRules.NotIv, route: HospitalMedRoute.Oral);
			Refused(In(80, "mL/h"), HospitalIvRateRules.FRate, HospitalIvRateRules.NotPrn, prn: true);
			Refused(In(null, "mL/h"), HospitalIvRateRules.FRate, HospitalIvRateRules.RateRule);
			Refused(In(0, "mL/h"), HospitalIvRateRules.FRate, HospitalIvRateRules.RateRule);
			Refused(In(80, "drops/min"), HospitalIvRateRules.FUnit, HospitalIvRateRules.UnitRule);
			Refused(In(5, "mcg/kg/min", null, 400, "mg", 250), HospitalIvRateRules.FWeight, HospitalIvRateRules.WeightRule);
			Refused(In(5, "mcg/kg/min", 500, 400, "mg", 250), HospitalIvRateRules.FWeight, HospitalIvRateRules.WeightRule);
			Refused(In(10, "mg/h", null, null, "mg", 50), HospitalIvRateRules.FConcAmount, HospitalIvRateRules.StrengthRule);
			Refused(In(10, "mg/h", null, 250, "mg", null), HospitalIvRateRules.FConcVolume, HospitalIvRateRules.StrengthRule);
			Refused(In(4, "units/h", null, 50, "mg", 50), HospitalIvRateRules.FConcUnit, HospitalIvRateRules.StrengthUnitRule);
			Refused(In(10, "mg/h", null, 250, "units", 50), HospitalIvRateRules.FConcUnit, HospitalIvRateRules.StrengthUnitRule);
			Refused(In(1200, "mL/h"), HospitalIvRateRules.FRate, HospitalIvRateRules.PumpRange);
			Refused(In(0.01m, "mL/h"), HospitalIvRateRules.FRate, HospitalIvRateRules.PumpRange);
			Refused(In(80, "mL/h", vtbi: 6000), HospitalIvRateRules.FVtbi, HospitalIvRateRules.VtbiRule);
			Refused(In(80, "mL/h", min: 0), HospitalIvRateRules.FDuration, HospitalIvRateRules.DurationRule);
			Refused(In(80, "mL/h", vtbi: 1000, min: 600), HospitalIvRateRules.FDuration, HospitalIvRateRules.Disagree);   // 80 mL/h for 10 h is 800 mL
		}

		[Fact]
		public void A_whole_infusion_passes()
		{
			Assert.Null(HospitalIvRateRules.Refusal(In(80, "mL/h", vtbi: 1000, min: 750), HospitalMedRoute.Intravenous, false));
			Assert.Null(HospitalIvRateRules.Refusal(In(80, "mL/h", vtbi: 1000, min: 760), HospitalMedRoute.Intravenous, false));   // within 5%
			Assert.Null(HospitalIvRateRules.Refusal(In(5, "mcg/kg/min", 70, 400, "mg", 250), HospitalMedRoute.Intravenous, false));
			Assert.Null(HospitalIvRateRules.Refusal(In(4, "units/h", null, 50, "units", 50), HospitalMedRoute.Intravenous, false));
		}

		[Fact]
		public void The_pump_reads_the_numbers_and_the_text_only_for_an_older_order()
		{
			var structured = new HospitalMedOrder { Dose = "dopamine 400 mg/250 mL at 99 mL/h", RateValue = 5, RateUnit = HospitalIvRateUnit.McgKgMin, RateMlH = 13.13m };
			Assert.Equal(((decimal?)13.13m, false), HospitalIvRateRules.PumpRate(structured));   // the numbers win over anything in the text
			var older = new HospitalMedOrder { Dose = "80 mL/h" };
			Assert.Equal(((decimal?)80m, true), HospitalIvRateRules.PumpRate(older));
			Assert.Equal(((decimal?)null, true), HospitalIvRateRules.PumpRate(new HospitalMedOrder { Dose = "1 g" }));
			Assert.Equal("5 mcg/kg/min = 13.13 mL/h", HospitalIvRateRules.Describe(structured));
			Assert.Equal("80 mL/h", HospitalIvRateRules.Describe(new HospitalMedOrder { RateValue = 80, RateUnit = HospitalIvRateUnit.MlH, RateMlH = 80 }));
			Assert.Null(HospitalIvRateRules.Describe(older));
			// the dose rate a pump screen shows beside its mL/h: none for an mL/h order or an older one
			Assert.Equal("5 mcg/kg/min", HospitalIvRateRules.DoseRate(structured));
			Assert.Null(HospitalIvRateRules.DoseRate(new HospitalMedOrder { RateValue = 80, RateUnit = HospitalIvRateUnit.MlH, RateMlH = 80 }));
			Assert.Null(HospitalIvRateRules.DoseRate(older));
		}

		[Fact]
		public void The_order_input_has_no_pump_rate_of_its_own()
			=> Assert.Null(typeof(HospitalMedOrderInput).GetProperty("RateMlH"));   // the screen's mL/h is never taken

		private static string Src(string p)
		{
			for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
				if (File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) return File.ReadAllText(Path.Combine(d.FullName, p)).Replace("\r", "");
			throw new InvalidOperationException("repo root not found");
		}

		[Fact]
		public void The_server_works_the_rate_out_and_the_pump_sends_it_with_the_volume()
		{
			var svc = Src("CrossBuy/BL/Hospital/HospitalNursingService.cs");
			Assert.Contains("HospitalIvRateRules.Refusal(iv, input.Route, input.AsNeeded)", svc);
			Assert.Contains("o.RateMlH = HospitalIvRateRules.MlH(o.RateValue, o.RateUnit, o.WeightKg, o.ConcAmount, o.ConcUnit, o.ConcVolumeMl);", svc);
			var pump = Src("CrossBuy/BL/Hospital/HospitalPumpPrograms.cs");
			Assert.Contains("decimal rate = HospitalIvRateRules.PumpRate(order).Rate!.Value;", pump);
			Assert.Contains("decimal? vtbi = order.VtbiMl;", pump);
			Assert.Contains("return HospitalIvRateRules.PumpRate(o).Rate is not decimal r ? NoRate", pump);
		}

		[Fact]
		public void The_slice_adds_what_the_model_reads()
		{
			var sql = Src("deploy/sql/hospital_iv_rate.sql");
			foreach (var (col, type) in new[] { ("RateValue", "decimal(10,3)"), ("RateUnit", "nvarchar(16)"), ("WeightKg", "decimal(6,2)"), ("ConcAmount", "decimal(12,4)"),
				("ConcUnit", "nvarchar(8)"), ("ConcVolumeMl", "decimal(10,2)"), ("RateMlH", "decimal(10,2)"), ("VtbiMl", "decimal(10,2)"), ("DurationMin", "int") })
				Assert.Contains($"ADD {col} {type} NULL;", sql);
			var model = Src("CrossBuy/Models/Context/Hospital/HospitalNursing.cs");
			foreach (var pin in new[] { "x.RateValue).HasPrecision(10, 3)", "x.RateUnit).HasMaxLength(16)", "x.WeightKg).HasPrecision(6, 2)", "x.ConcAmount).HasPrecision(12, 4)",
				"x.ConcUnit).HasMaxLength(8)", "x.ConcVolumeMl).HasPrecision(10, 2)", "x.RateMlH).HasPrecision(10, 2)", "x.VtbiMl).HasPrecision(10, 2)" })
				Assert.Contains(pin, model);
			foreach (var u in HospitalIvRateUnit.All) Assert.Contains("N''" + u + "''", sql);   // the check knows every unit the rules offer
			foreach (var u in HospitalIvConcUnit.All) Assert.Contains("N''" + u + "''", sql);
		}
	}
}
