using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg93 — a medicine for an emergency visit, on the ward's own loop (case seven, step g). An order and the pharmacy's
	// delivery of it now belong to an admission OR an emergency visit (CK_..._Owner on both). An emergency order is one
	// dose, given now; it stops with its one answer, and closing the visit stops what was not given. A dose is charged only
	// when given through its delivery, on the visit's bill. Every reader that is the ward's only was found by the audit and
	// filters the admission explicitly. Tenancy here is proven by source pins (the visit and the order are reached only
	// through company-pinned queries); no two-tenant run backs it. DB-free: files through TestSourceRoot.
	// ==========================================================================================
	public class HospitalSg93ErMedicationTests
	{
		static string Root => TestSourceRoot.Find();
		static string Read(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root }.Concat(p).ToArray()));
		static string Bl(string file) => Read("CrossBuy", "BL", "Hospital", file);
		static string ErSvc => Bl("HospitalErMedication.cs");
		static string Nursing => Bl("HospitalNursingService.cs");
		static string Routing => Bl("HospitalMedRoutingService.cs");
		static string Body(string src, string signature)
		{
			int a = src.IndexOf(signature, StringComparison.Ordinal); Assert.True(a >= 0, "missing: " + signature);
			int b = src.IndexOf("\n\t\t}", a, StringComparison.Ordinal); return src[a..(b < 0 ? src.Length : b)];
		}

		[Theory]
		[InlineData(false, false, null, false, null)]
		[InlineData(false, false, "", false, null)]
		[InlineData(true, false, null, false, HospitalErMedicationRules.OneDoseOnly)]
		[InlineData(false, true, null, false, HospitalErMedicationRules.OneDoseOnly)]
		[InlineData(false, false, "08,20", false, HospitalErMedicationRules.OneDoseOnly)]
		[InlineData(false, false, null, true, HospitalErMedicationRules.ControlledNotYet)]
		[InlineData(true, false, null, true, HospitalErMedicationRules.OneDoseOnly)]
		public void An_emergency_order_is_one_dose_now(bool infusion, bool asNeeded, string? hours, bool controlled, string? refusal)
			=> Assert.Equal(refusal, HospitalErMedicationRules.OrderRefusal(infusion, asNeeded, hours, controlled));

		[Fact]
		public void An_order_is_the_wards_or_the_departments()
		{
			Assert.True(HospitalErMedicationRules.IsEr(new HospitalMedOrder { ErVisitId = 1009 }));
			Assert.False(HospitalErMedicationRules.IsEr(new HospitalMedOrder { AdmissionId = 4 }));
			foreach (var model in new[] { Read("CrossBuy", "Models", "Context", "Hospital", "HospitalNursing.cs"), Read("CrossBuy", "Models", "Context", "Hospital", "HospitalMedRouting.cs") })
			{
				Assert.Contains("public int? AdmissionId { get; set; }", model, StringComparison.Ordinal);
				Assert.Contains("public int? ErVisitId { get; set; }", model, StringComparison.Ordinal);
			}
		}

		[Fact]
		public void The_order_is_written_with_its_owner_and_no_schedule()
		{
			var add = Body(Nursing, "public async Task<HospitalResult> AddOrderAsync(");
			Assert.Contains("HospitalErMedicationRules.OrderRefusal(input.Infusion, input.AsNeeded, input.Hours, input.Controlled)", add, StringComparison.Ordinal);
			Assert.Contains("await new HospitalErMedicationService(_db, _access).OpenAsync(ctx, ev, ct)", add, StringComparison.Ordinal);   // open, identified, this company's
			Assert.Contains("AdmissionId = admissionId, ErVisitId = erVisitId", add, StringComparison.Ordinal);
			Assert.Contains("Hours = erVisitId != null ||", add, StringComparison.Ordinal);
			Assert.Contains("AsNeeded = erVisitId == null && input.AsNeeded", add, StringComparison.Ordinal);
		}

		[Fact]
		public void The_department_path_is_pinned_to_the_company()
		{
			var s = ErSvc;
			Assert.Contains("private IQueryable<HospitalErVisit> Visits(BusinessContext ctx) => _db.Set<HospitalErVisit>().Where(v => v.CompanyId == ctx.CompanyId);", s, StringComparison.Ordinal);
			Assert.Equal(1, Regex.Matches(s, @"Set<HospitalErVisit>\(\)").Count);
			Assert.Contains("o.ID == orderId && o.CompanyId == ctx.CompanyId && o.ErVisitId == visitId", Body(s, "public Task<bool> OwnsAsync("), StringComparison.Ordinal);
			Assert.Contains("o.CompanyId == ctx.CompanyId && o.ErVisitId == visitId", Body(s, "public async Task<HospitalErMedPanel?> PanelAsync("), StringComparison.Ordinal);
			Assert.Contains("o.CompanyId == ctx.CompanyId && o.ErVisitId == visitId && o.Status == HospitalMedOrderStatus.Active", Body(s, "public Task<int> StopActiveAsync("), StringComparison.Ordinal);
			// the give door: the order must be the visit's before anything is recorded
			var give = Body(Read("CrossBuy", "Controllers", "HospitalController.Emergency.cs"), "public async Task<IActionResult> ErMedicationGive(");
			Assert.True(give.IndexOf("ErMedSvc.OwnsAsync(ctx, id, orderId, ct)", StringComparison.Ordinal) is int own and > 0
				&& own < give.IndexOf("NursingSvc.RecordAsync(", StringComparison.Ordinal), "ownership is checked first");
			Assert.Contains("input.DueAt = null;", give, StringComparison.Ordinal);
		}

		[Fact]
		public void The_dose_takes_one_answer_and_stops_its_order()
		{
			var core = Body(Nursing, "internal async Task<HospitalResult> RecordCoreAsync(");
			Assert.Contains("if (er && o.Status != HospitalMedOrderStatus.Active) return HospitalResult.Fail(HospitalErMedicationRules.AlreadyGiven);", core, StringComparison.Ordinal);
			Assert.Contains("await using var erTx = er ? await ScopedTx.BeginOrJoinAsync(_db) : null;", core, StringComparison.Ordinal);
			int stop = core.IndexOf("x.Status == HospitalMedOrderStatus.Active).ExecuteUpdateAsync(", StringComparison.Ordinal);
			int entry = core.IndexOf("_db.Set<HospitalMarEntry>().Add(m);", StringComparison.Ordinal);
			Assert.True(stop > 0 && stop < entry, "the conditional stop comes before the entry");
			Assert.Contains("if (stopped != 1) { await erTx!.RollbackAsync(); return HospitalResult.Fail(HospitalErMedicationRules.AlreadyGiven); }", core, StringComparison.Ordinal);
			Assert.True(core.IndexOf("if (erTx != null) await erTx.CommitAsync();", StringComparison.Ordinal) > entry);
			Assert.Contains("else if (o.AdmissionId is not int stay ||", core, StringComparison.Ordinal);   // a ward dose still needs its stay
		}

		[Fact]
		public void A_dose_is_charged_only_through_its_delivery_on_the_visits_bill()
		{
			// the nurse's give: a received delivery is given through the routing step; without one, recorded and not charged
			var rec = Body(Nursing, "public async Task<HospitalResult> RecordAsync(");
			Assert.Contains("d.Stage == HospitalMedStage.Received", rec, StringComparison.Ordinal);
			Assert.Contains("Stage = HospitalMedStage.Administered", rec, StringComparison.Ordinal);
			Assert.DoesNotContain("Bill", Body(Nursing, "internal async Task<HospitalResult> RecordCoreAsync("), StringComparison.Ordinal);
			// the routing step charges the visit's bill through the doctor's note, else refuses in words
			Assert.Contains("EncounterIdAsync(ctx, visit, ct) is not int note) return HospitalResult.Fail(HospitalErMedicationRules.NoNote);", Routing, StringComparison.Ordinal);
			// sg97: through the one opener the signature uses (HospitalSg97ErBillTests pins its fallback when the visit's bill is closed)
			Assert.Contains("if (await _billing.EncounterBillAsync(ctx, noteRow, employeeId, nowUtc, ct) is { } visitBill) bill = visitBill;", Routing, StringComparison.Ordinal);
			Assert.Contains("!HospitalErMedicationRules.IsEr(o)", Routing, StringComparison.Ordinal);   // no due-time schedule for a dose given now
			Assert.Contains("ErVisitId = o.ErVisitId", Routing, StringComparison.Ordinal);               // the delivery carries its owner
			Assert.DoesNotContain("\"طوارئ\"", Routing, StringComparison.Ordinal);                       // the place is named through Resources
		}

		[Fact]
		public void Closing_the_visit_stops_what_was_not_given()
		{
			var close = Body(Bl("HospitalEmergencyService.cs"), "public async Task<HospitalResult> CloseAsync(");
			int stop = close.IndexOf("new HospitalErMedicationService(_db, _access).StopActiveAsync(ctx, id, employeeId, nowUtc, ct)", StringComparison.Ordinal);
			Assert.True(stop > 0 && stop < close.IndexOf("tx.CommitAsync(", StringComparison.Ordinal), "inside the close's transaction");
		}

		[Theory]
		[InlineData("BL/Hospital/HospitalNursingService.cs", "o.AdmissionId != null && admissions.Contains(o.AdmissionId.Value)")]
		[InlineData("BL/Hospital/HospitalCartFillService.cs", "o.AdmissionId != null && admissions.Contains(o.AdmissionId.Value)")]
		[InlineData("BL/Hospital/HospitalDrugNames.cs", "o.AdmissionId != null && admissionIds.Contains(o.AdmissionId.Value)")]
		[InlineData("BL/Hospital/HospitalStewardshipService.cs", "o.AdmissionId != null && o.Status == HospitalMedOrderStatus.Active")]
		[InlineData("BL/Hospital/HospitalStewardshipService.cs", "if (o.AdmissionId is not int stay) return HospitalResult.Fail(HospitalErMedicationRules.WardOnly);")]
		[InlineData("BL/Reporting/HospitalManagementSources.cs", "m.AdmissionId != null && ids.Contains(m.AdmissionId.Value)")]
		[InlineData("BL/Reporting/HospitalWardDowntimeSource.cs", "o.AdmissionId != null && admIds.Contains(o.AdmissionId.Value)")]
		[InlineData("Controllers/HospitalController.Downtime.cs", "o.AdmissionId != null && adm.Contains(o.AdmissionId.Value)")]
		[InlineData("BL/Hospital/HospitalNursingService.cs", "if (o.AdmissionId is not int stay || await AdmissionAsync(ctx, stay, ct) == null) return (null, null, \"The patient is no longer admitted\");")]
		public void Every_ward_reader_filters_the_admission_explicitly(string file, string pin)
			=> Assert.Contains(pin, Read(new[] { "CrossBuy" }.Concat(file.Split('/')).ToArray()), StringComparison.Ordinal);

		[Fact]
		public void The_safety_check_reads_the_visits_own_running_orders()
		{
			var chk = Body(Bl("HospitalDrugSafetyService.cs"), "public async Task<IReadOnlyList<HospitalDrugAlert>> CheckOrderAsync(");
			Assert.Contains("o.CompanyId == ctx.CompanyId && o.ErVisitId == ev", chk, StringComparison.Ordinal);
			var nurse = Body(Read("CrossBuy", "Controllers", "HospitalController.Nursing.cs"), "private async Task<IActionResult> PlaceMedOrderAsync(");
			Assert.Contains("erVisitId: erVisitId", nurse, StringComparison.Ordinal);
			Assert.Contains("NursingSvc.AddOrderAsync(ctx, input, ctx.EmployeeId, DateTime.UtcNow, ct, erVisitId)", nurse, StringComparison.Ordinal);
		}

		[Fact]
		public void The_department_counts_in_antimicrobial_use_but_not_in_the_review_list()
		{
			var s = Bl("HospitalStewardshipService.cs");
			Assert.Contains("sg93: an emergency dose IS antimicrobial use", s, StringComparison.Ordinal);
			Assert.Contains("sg93: the team reviews the ward's orders", s, StringComparison.Ordinal);
			// FHIR names the stay as the Encounter, and never a null one
			var fhir = Bl("HospitalFhirApi.cs");
			Assert.Contains("sg93: the stay is the Encounter", fhir, StringComparison.Ordinal);
			Assert.DoesNotContain("\"Encounter/\" + o.AdmissionId", fhir, StringComparison.Ordinal);
		}

		[Fact]
		public void The_slice_makes_an_order_and_its_delivery_belong_to_exactly_one_owner()
		{
			var sql = Read("CrossBuy", "deploy", "sql", "hospital_er_medication.sql");
			foreach (var t in new[] { "HospitalMedOrders", "HospitalMedDeliveries" })
			{
				Assert.Contains("CONSTRAINT CK_" + t + "_Owner CHECK ((AdmissionId IS NULL AND ErVisitId IS NOT NULL) OR (AdmissionId IS NOT NULL AND ErVisitId IS NULL))", sql, StringComparison.Ordinal);
				Assert.Contains("CONSTRAINT FK_" + t + "_ErVisit FOREIGN KEY (ErVisitId) REFERENCES dbo.HospitalErVisits(ID)", sql, StringComparison.Ordinal);
				Assert.Contains("CONSTRAINT FK_" + t + "_Admission FOREIGN KEY (AdmissionId) REFERENCES dbo.HospitalAdmissions(ID)", sql, StringComparison.Ordinal);   // back, unchanged
				Assert.Contains("ALTER TABLE dbo." + t + " ALTER COLUMN AdmissionId int NULL;", sql, StringComparison.Ordinal);
			}
			Assert.Contains("CREATE INDEX IX_HospitalMedOrders_Admission ON dbo.HospitalMedOrders (CompanyId, AdmissionId, Status);", sql, StringComparison.Ordinal);
			// the schedule check keeps its three ward arms and gains the emergency one
			Assert.Contains("CHECK ((AsNeeded = 1 AND Hours IS NULL) OR (AsNeeded = 0 AND Hours IS NOT NULL AND Hours <> N'''') OR (AsNeeded = 0 AND Hours IS NULL AND RateMlH IS NOT NULL) OR (AsNeeded = 0 AND Hours IS NULL AND RateMlH IS NULL AND ErVisitId IS NOT NULL))", sql, StringComparison.Ordinal);
			Assert.Contains("definition NOT LIKE '%ErVisitId%'", sql, StringComparison.Ordinal);
			Assert.DoesNotContain("CREATE TRIGGER", sql.ToUpperInvariant(), StringComparison.Ordinal);
			Assert.Contains("OR EXISTS (SELECT 1 FROM sys.triggers WHERE parent_id IN (OBJECT_ID('dbo.HospitalMedOrders'), OBJECT_ID('dbo.HospitalMedDeliveries')))", sql, StringComparison.Ordinal);
			Assert.Contains("THROW 53694, 'hospital_er_medication.sql did not read back as written.'", sql, StringComparison.Ordinal);
			Assert.Matches(@"-- Hospital SQL-\d{3} - sg93", sql);
			HospitalSliceParity.CheckedPrerequisites(sql);
		}

		[Theory]
		[InlineData(typeof(HospitalMedOrder), "HospitalMedOrders", "IX_HospitalMedOrders_CompanyId_ErVisitId_Status", "CompanyId,ErVisitId,Status")]
		[InlineData(typeof(HospitalMedDelivery), "HospitalMedDeliveries", "IX_HospitalMedDeliveries_CompanyId_ErVisitId", "CompanyId,ErVisitId")]
		public void The_model_reads_the_owner_columns_the_slice_makes(Type entity, string table, string index, string keys)
		{
			var sql = Read("CrossBuy", "deploy", "sql", "hospital_er_medication.sql");
			var model = HospitalSliceParity.Model(mb => { HospitalNursingModel.Configure(mb); HospitalMedRoutingModel.Configure(mb); });
			var et = model.FindEntityType(entity)!;
			Assert.Equal(table, et.GetTableName());
			var er = et.FindProperty("ErVisitId")!; var adm = et.FindProperty("AdmissionId")!;
			Assert.True(er.IsNullable && adm.IsNullable);
			Assert.Equal(typeof(int?), er.ClrType);
			Assert.Contains($"ALTER TABLE dbo.{table} ADD {er.GetColumnName()} int NULL;", sql, StringComparison.Ordinal);
			Assert.Contains($"ALTER TABLE dbo.{table} ALTER COLUMN {adm.GetColumnName()} int NULL;", sql, StringComparison.Ordinal);
			var ix = et.GetIndexes().Single(i => i.GetDatabaseName() == index);
			Assert.Equal(keys, string.Join(",", ix.Properties.Select(p => p.Name)));
			Assert.Contains($"CREATE INDEX {index} ON dbo.{table} ({keys.Replace(",", ", ")})", sql, StringComparison.Ordinal);
		}

		[Fact]
		public void The_visit_window_orders_and_gives_with_the_shared_parts()
		{
			var view = Read("CrossBuy", "Views", "Hospital", "Emergency.cshtml");
			Assert.Contains("<partial name=\"_HospitalScanPair\" />", view, StringComparison.Ordinal);
			Assert.Contains("id=\"erMedModal\"", view, StringComparison.Ordinal);
			Assert.Contains("hpScanPair(Object.assign({}, SP,", view, StringComparison.Ordinal);
			Assert.Contains("HospOrderAlerts.show(mEl, ", view, StringComparison.Ordinal);   // sg110: the alerts in the form, under the drug
			Assert.Contains("cbConfirm(MW.ask", view, StringComparison.Ordinal);
			Assert.DoesNotContain("alert(", Regex.Replace(view, @"clinical_alert|cbFieldError|\.alerts", ""), StringComparison.Ordinal);
			var panel = Read("CrossBuy", "Views", "Hospital", "_ErMedication.cshtml");
			Assert.Contains("data-m-give=", panel, StringComparison.Ordinal);
			Assert.DoesNotContain("success", panel, StringComparison.Ordinal);
			Assert.DoesNotContain("warning", panel, StringComparison.Ordinal);
		}

		/// sg95: every fixed key the emergency screen and its dose panel ask for is in every language - one was missing
		/// (the close confirm) and showed its English template on the Arabic screen. A key ending in ':' is a prefix the
		/// view completes (route:, mar:, er:...); those are not fixed keys.
		[Theory]
		[InlineData("HospitalResources.resx")]
		[InlineData("HospitalResources.ar.resx")]
		[InlineData("HospitalResources.en.resx")]
		[InlineData("HospitalResources.fr.resx")]
		public void Every_key_the_emergency_screen_asks_for_exists_in_every_language(string file)
		{
			var names = Regex.Matches(Read("CrossBuy", "Resources", file), "<data name=\"([^\"]*)\"").Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value)).ToHashSet(StringComparer.Ordinal);
			var missing = new[] { "Emergency.cshtml", "_ErMedication.cshtml" }
				.SelectMany(v => Regex.Matches(Read("CrossBuy", "Views", "Hospital", v), @"T\[""((?:[^""\\]|\\.)+)""\]").Select(m => m.Groups[1].Value.Replace("\\\"", "\"")))
				.Where(k => !k.EndsWith(':')).Distinct().Where(k => !names.Contains(k)).ToList();
			Assert.True(missing.Count == 0, file + " misses: " + string.Join(" | ", missing));
		}

		[Theory]
		[InlineData("HospitalResources.resx")]
		[InlineData("HospitalResources.ar.resx")]
		[InlineData("HospitalResources.en.resx")]
		[InlineData("HospitalResources.fr.resx")]
		public void The_new_sentences_exist_in_every_language(string file)
		{
			var x = Read("CrossBuy", "Resources", file);
			foreach (var k in new[] { "Order a dose", "erdose:note", "Order {0} for {1} now? It is one dose.", HospitalErMedicationRules.OneDoseOnly, HospitalErMedicationRules.AlreadyGiven,
				HospitalErMedicationRules.NoNote, HospitalErMedicationRules.WardOnly, HospitalErMedicationRules.ControlledNotYet })
				Assert.Contains("<data name=\"" + k + "\"", x, StringComparison.Ordinal);
		}
	}
}
