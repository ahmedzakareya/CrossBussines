using System.Text.RegularExpressions;
using System.Xml.Linq;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// sg110 (SQL-192): a penicillin allergy meeting a cephalosporin. A ceftriaxone order for a patient recorded as allergic to
	// penicillin went through with its caution in a toast after the save, nothing kept, and the pharmacy's screens did not
	// check it. No database here: the setting and what it asks, the routing board's allergy note, the slice, the forms (the
	// alerts in the form, never a toast) and the words in the three languages.
	public class HospitalCrossAllergySg110Tests
	{
		private static HospitalDrugAlert Alert(bool blocks, bool tick = false) =>
			new(HospitalAlertKind.Allergy, HospitalInteractionSeverity.Moderate, blocks, HospitalAllergyMatch.CrossCaution, new[] { "Ceftriaxone", "Penicillin" }, null, null, "allergy-cross Penicillin", Acknowledge: tick);

		// ---- the setting ----

		[Fact]
		public void The_setting_asks_for_the_reason_unless_it_says_caution()
		{
			Assert.Equal(new[] { "reason", "caution" }, HospitalCrossAllergyRule.All);
			Assert.Equal(HospitalCrossAllergyRule.Reason, new HospitalPharmacySettings().CrossAllergy);   // the default: the stop
			Assert.True(HospitalCrossAllergyRule.Stops(null));   // a company with no pharmacy settings row
			Assert.True(HospitalCrossAllergyRule.Stops(HospitalCrossAllergyRule.Reason));
			Assert.False(HospitalCrossAllergyRule.Stops(HospitalCrossAllergyRule.Caution));
		}

		[Fact]
		public void The_order_check_raises_the_cross_caution_by_the_setting()
		{
			var svc = Repo("CrossBuy", "BL", "Hospital", "HospitalDrugSafetyService.cs");
			Assert.Contains("bool crossStops = HospitalCrossAllergyRule.Stops(await _db.HospitalPharmacySettings.AsNoTracking().Where(s => s.CompanyId == ctx.CompanyId).Select(s => s.CrossAllergy).FirstOrDefaultAsync(ct));", svc);
			Assert.Contains("crossStops ? HospitalInteractionSeverity.Major : HospitalInteractionSeverity.Moderate, crossStops, HospitalAllergyMatch.CrossCaution", svc);
			Assert.Contains("\"allergy-cross \" + allergy, Acknowledge: !crossStops));", svc);
		}

		// ---- what an order's alerts still ask before it is saved ----

		[Fact]
		public void A_stop_asks_for_the_reason_and_a_caution_to_be_read_for_the_tick()
		{
			Assert.Null(HospitalDrugSafetyService.Unanswered(Array.Empty<HospitalDrugAlert>(), null, false));
			Assert.Null(HospitalDrugSafetyService.Unanswered(new[] { Alert(false) }, null, false));   // a plain warning asks nothing
			Assert.Equal(HospitalDrugSafetyService.NeedsReason, HospitalDrugSafetyService.Unanswered(new[] { Alert(true) }, " ", false));
			Assert.Null(HospitalDrugSafetyService.Unanswered(new[] { Alert(true) }, "known tolerance", false));
			Assert.Equal(HospitalDrugSafetyService.NeedsTick, HospitalDrugSafetyService.Unanswered(new[] { Alert(false, tick: true) }, null, false));
			Assert.Null(HospitalDrugSafetyService.Unanswered(new[] { Alert(false, tick: true) }, null, true));
			// both: the reason first, then the tick
			var both = new[] { Alert(true), Alert(false, tick: true) };
			Assert.Equal(HospitalDrugSafetyService.NeedsReason, HospitalDrugSafetyService.Unanswered(both, null, true));
			Assert.Equal(HospitalDrugSafetyService.NeedsTick, HospitalDrugSafetyService.Unanswered(both, "known tolerance", false));
			Assert.Null(HospitalDrugSafetyService.Unanswered(both, "known tolerance", true));
			Assert.Equal("clinical_alert", HospitalDrugSafetyService.NeedsReason);   // the code every order form already reads
		}

		[Fact]
		public void Every_order_path_asks_before_the_save_and_keeps_the_tick()
		{
			var ward = Repo("CrossBuy", "Controllers", "HospitalController.Nursing.cs");
			Assert.Contains("if (HospitalDrugSafetyService.Unanswered(alerts, input.OverrideReason, input.Acknowledged) is string asks)", ward);
			Assert.True(ward.IndexOf("Unanswered(alerts", StringComparison.Ordinal) < ward.IndexOf("NursingSvc.AddOrderAsync(", StringComparison.Ordinal));
			Assert.Contains("if (seen) await DrugSafetySvc.RecordAcknowledgedAsync(", ward);
			Assert.Contains("warnings = alerts.Where(a => !a.Blocks && !a.Acknowledge)", ward);
			var set = Repo("CrossBuy", "BL", "Hospital", "HospitalOrderSetService.cs");
			Assert.Contains("if (HospitalDrugSafetyService.Unanswered(alerts.Select(a => a.Alert).ToList(), input.OverrideReason, input.Acknowledged) is string asks)", set);
			Assert.Contains("await safety.RecordAcknowledgedAsync(", set);
			var sets = Repo("CrossBuy", "Controllers", "HospitalController.OrderSets.cs");
			Assert.Contains("r.Error is HospitalOrderSetService.MeetsAlert or HospitalDrugSafetyService.TickRefusal", sets);
			Assert.Contains("acknowledge = a.Acknowledge", Repo("CrossBuy", "Controllers", "HospitalController.DrugSafety.cs"));
		}

		[Fact]
		public void A_ticked_caution_is_kept_without_a_reason_and_is_not_counted_as_gone_past()
		{
			var svc = Repo("CrossBuy", "BL", "Hospital", "HospitalDrugSafetyService.cs");
			Assert.Contains("var seen = alerts.Where(a => a.Acknowledge && !a.Blocks).ToList();", svc);
			Assert.Contains("Reason = \"\", Acknowledged = true, At = nowUtc, ByEmployeeId = employeeId,", svc);
			Assert.Contains("o.CompanyId == ctx.CompanyId && o.At >= from && !o.Acknowledged)", svc);
			Assert.Contains("@if (r.Row.Acknowledged)", Repo("CrossBuy", "Views", "Hospital", "_AlertOverrideRows.cshtml"));
		}

		// ---- the pharmacist's screens ----

		[Fact]
		public void The_routing_board_shows_the_allergy_and_the_doctors_answer()
		{
			const string drug = "Ceftriaxone 1 g — vial", allergy = "البنسلين (طفح جلدي) · Penicillin (rash)";
			var none = Array.Empty<(string, bool)>();
			var a = HospitalMedAllergy.Of(drug, allergy, none)!;
			Assert.Empty(a.Direct);
			Assert.Equal(new[] { "البنسلين", "Penicillin" }, a.Cross);
			Assert.Null(a.Reason); Assert.False(a.Ticked);
			Assert.True(HospitalMedAllergy.Of(drug, allergy, new[] { ("", true) })!.Ticked);
			Assert.Equal("known tolerance", HospitalMedAllergy.Of(drug, allergy, new[] { ("", false), ("known tolerance", false) })!.Reason);
			var amox = HospitalMedAllergy.Of("Amoxicillin 500 mg", "Penicillin (rash)", none)!;
			Assert.Equal(new[] { "Penicillin" }, amox.Direct); Assert.Empty(amox.Cross);
			Assert.Null(HospitalMedAllergy.Of("Paracetamol 1 g", "Penicillin (rash)", none));
			Assert.Null(HospitalMedAllergy.Of(drug, null, none));
			var view = Repo("CrossBuy", "Views", "Hospital", "MedRouting.cshtml");
			Assert.Contains("data-mr-allergy=\"direct\"", view); Assert.Contains("data-mr-allergy=\"cross\"", view);
			Assert.Contains("@T[\"Nothing was recorded from the doctor about this allergy\"]", view);
		}

		[Fact]
		public void The_pharmacy_lines_carry_the_cross_warning()
		{
			var svc = Repo("CrossBuy", "BL", "Hospital", "HospitalPharmacyService.cs");
			Assert.Contains("if (HospitalAllergyMatch.CrossHits(words, p.Allergies).Count > 0) w.Add(WarnAllergyCross);", svc);
			Assert.Contains("|| HospitalAllergyMatch.CrossHits(l.Drug, x.p.Allergies).Count > 0 ||", svc);
			Assert.Contains("HospitalPharmacyService.WarnAllergyCross => T.GetString(HospitalAllergyMatch.CrossCaution,", Repo("CrossBuy", "Views", "Hospital", "Pharmacy.cshtml"));
		}

		[Fact]
		public void The_setting_is_saved_and_refused_under_its_field()
		{
			var svc = Repo("CrossBuy", "BL", "Hospital", "HospitalPharmacyService.cs");
			Assert.Contains("if (crossAllergy != null && !HospitalCrossAllergyRule.All.Contains(crossAllergy)) return HospitalResult.Fail(CrossAllergyRefusal);", svc);
			Assert.Contains("if (crossAllergy != null) s.CrossAllergy = crossAllergy;", svc);
			var view = Repo("CrossBuy", "Views", "Hospital", "Pharmacy.cshtml");
			Assert.Contains("data-k=\"crossAllergy\"", view);
			Assert.Contains("data-err=\"crossAllergy\"", view);
			Assert.Contains("r.key === @Json.Serialize(HospitalPharmacyService.CrossAllergyRefusal)", view);
		}

		// ---- the forms: the alerts in the form under the drug, never a toast ----

		[Theory]
		[InlineData("Nursing.cshtml")]
		[InlineData("Emergency.cshtml")]
		public void The_order_forms_show_the_alerts_in_the_form(string file)
		{
			var view = Repo("CrossBuy", "Views", "Hospital", file);
			Assert.Contains("<partial name=\"_OrderAlerts\" />", view);
			Assert.Contains("HospOrderAlerts.show(", view);
			Assert.Contains("HospOrderAlerts.take(", view);
			Assert.Contains("HospOrderAlerts.saved(", view);
			Assert.DoesNotMatch(@"warnings[^;]*\.forEach\(function \(a\) \{ toast", view);
			Assert.DoesNotContain("cbPrompt(list", view);
			Assert.DoesNotMatch(@"contrast[^;]*\.forEach\(function \(c\) \{ toast", view);   // the contrast note too (Nursing's tests and exams)
		}

		[Fact]
		public void The_alert_script_uses_the_theme_colours_only()
		{
			var js = Repo("CrossBuy", "wwwroot", "js", "hospital", "hospital-order-alerts.js");
			Assert.Contains("bg-light-danger", js); Assert.Contains("bg-light-primary", js);
			Assert.DoesNotContain("toast", js);
			Assert.DoesNotMatch(@"-(warning|success|info)\b", js);
			Assert.Contains("body.acknowledged = true", js); Assert.Contains("body.overrideReason = ", js);
			var words = Repo("CrossBuy", "Views", "Hospital", "_OrderAlerts.cshtml");
			Assert.Contains("T[CrossBuy.BL.Hospital.HospitalDrugSafetyService.TickRefusal]", words);
		}

		// ---- the slice ----

		[Fact]
		public void The_slice_adds_the_two_columns_the_model_reads()
		{
			var sql = HospitalSliceParity.Slice("hospital_cross_allergy_rule.sql");
			Assert.Contains("ALTER TABLE dbo.HospitalPharmacySettings ADD CrossAllergy varchar(7) NOT NULL", sql);
			Assert.Contains("CHECK (CrossAllergy IN ('reason', 'caution'))", sql);
			Assert.Contains("DEFAULT 'reason'", sql);
			Assert.Contains("ALTER TABLE dbo.HospitalAlertOverrides ADD Acknowledged bit NOT NULL", sql);
			Assert.Contains("THROW 53900", sql); Assert.Contains("THROW 53901", sql);
			Assert.DoesNotMatch(@"\b(UPDATE|INSERT|DELETE)\b", sql);   // no data written
			foreach (var x in HospitalCrossAllergyRule.All) Assert.Contains("'" + x + "'", sql);
			var model = HospitalSliceParity.Model(mb => { HospitalPharmacyModel.Configure(mb); HospitalDrugSafetyModel.Configure(mb); });
			var p = model.FindEntityType(typeof(HospitalPharmacySettings))!.FindProperty(nameof(HospitalPharmacySettings.CrossAllergy))!;
			Assert.Equal(7, p.GetMaxLength()); Assert.False(p.IsUnicode()); Assert.False(p.IsNullable);
			Assert.False(model.FindEntityType(typeof(HospitalAlertOverride))!.FindProperty(nameof(HospitalAlertOverride.Acknowledged))!.IsNullable);
		}

		// ---- the words, in the three languages ----

		[Fact]
		public void Every_new_word_is_translated()
		{
			var keys = new[]
			{
				HospitalDrugSafetyService.TickRefusal, HospitalPharmacyService.CrossAllergyRefusal, HospitalAllergyMatch.CrossCaution,
				"A penicillin allergy and a cephalosporin", "xa:" + HospitalCrossAllergyRule.Reason, "xa:" + HospitalCrossAllergyRule.Caution,
				"Before: the order went and the doctor only saw a short note after it. The tick is that caution, read and recorded before the order goes.",
				"Write the reason before the order goes", "I have read the caution", "The order is saved. Read these before you close the form:",
				"The doctor's reason:", "The doctor ticked that the caution was read", "Nothing was recorded from the doctor about this allergy",
				"Caution read — ticked by the doctor",
			};
			foreach (var lang in new[] { "en", "ar", "fr" })
			{
				var data = XDocument.Parse(Repo("CrossBuy", "Resources", $"HospitalResources.{lang}.resx")).Root!.Elements("data")
					.ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");
				foreach (var k in keys)
				{
					Assert.True(data.TryGetValue(k, out var v) && v.Trim().Length > 0, $"{lang}: «{k}» has no value");
					Assert.Equal(Regex.Matches(k, @"\{\d\}").Count, Regex.Matches(v!, @"\{\d\}").Count);
				}
				if (lang == "ar") Assert.Contains("اطّلعتُ", data["I have read the caution"]);
			}
		}

		private static string Repo(params string[] parts)
		{
			for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
			{
				var f = Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray());
				if (File.Exists(f)) return File.ReadAllText(f);
			}
			throw new FileNotFoundException(string.Join("/", parts));
		}
	}
}
