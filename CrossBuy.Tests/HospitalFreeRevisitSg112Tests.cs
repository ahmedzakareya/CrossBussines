using System;
using System.IO;
using System.Linq;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	/// <summary>
	/// sg112 (case eight): a patient back three hours later for his results was charged the full consultation again.
	/// «مراجعة مجانية خلال N يومًا» - per company and per consultation service, off by default - plus three display fixes
	/// found on the way: the English visit screen named the drugs in Arabic, the billing settings never stamped who saved
	/// them, and the portal asked for a doctor's photo whose file was gone (a 404 and a broken image).
	/// </summary>
	public class HospitalFreeRevisitSg112Tests
	{
		static string Root => TestSourceRoot.Find();
		static string Read(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root }.Concat(p).ToArray()));
		static string Bl(string f) => Read("CrossBuy", "BL", "Hospital", f);
		static string View(params string[] p) => Read(new[] { "CrossBuy", "Views" }.Concat(p).ToArray());
		static string Sql => Read("CrossBuy", "deploy", "sql", "hospital_free_revisit.sql");
		static readonly DateTime Paid = new(2026, 12, 1, 9, 30, 0);

		// ---------------- the rule ----------------

		[Theory]
		[InlineData(0, true)]     // the same day (case eight: three hours later)
		[InlineData(14, true)]    // day N is inside
		[InlineData(15, false)]   // day N + 1 is charged
		[InlineData(-1, false)]   // before the paid visit
		public void The_window_counts_calendar_days_and_includes_day_N(int days, bool free)
			=> Assert.Equal(free, HospitalFreeRevisitRules.Within(Paid, Paid.Date.AddDays(days).AddHours(23).AddMinutes(59), 14));

		[Fact]
		public void Calendar_days_not_hours_a_late_evening_on_day_N_is_still_free_and_an_early_morning_on_N_plus_1_is_not()
		{
			Assert.True(HospitalFreeRevisitRules.Within(new DateTime(2026, 12, 1, 23, 50, 0), new DateTime(2026, 12, 15, 23, 59, 0), 14));
			Assert.False(HospitalFreeRevisitRules.Within(new DateTime(2026, 12, 1, 23, 50, 0), new DateTime(2026, 12, 16, 0, 5, 0), 14));
		}

		[Fact]
		public void Off_by_default_everywhere_so_today_s_bills_do_not_change()
		{
			Assert.Equal(0, new HospitalBillingSettings().FreeRevisitDays);
			Assert.False(new HospitalBillingSettings().FreeRevisitAnyDoctor);
			Assert.Null(new HospitalService().FreeRevisitDays);
			Assert.Null(new HospitalBillLine().FreeRevisitOfBillId);
			Assert.False(HospitalFreeRevisitRules.Within(Paid, Paid, 0));
			Assert.Null(HospitalFreeRevisitRules.Pick(new[] { Cand(1, Paid, 3) }, 3, false, Paid, 0));
		}

		[Theory]
		[InlineData(14, null, 14)]   // the service follows the company
		[InlineData(14, 7, 7)]       // its own window
		[InlineData(14, 0, 0)]       // never free for this service
		[InlineData(0, 10, 10)]      // a service may be free where the company is off
		public void A_consultation_service_may_set_its_own_window(int company, int? service, int window)
			=> Assert.Equal(window, HospitalFreeRevisitRules.Window(company, service));

		[Theory]
		[InlineData(-1, true)]
		[InlineData(366, true)]
		[InlineData(0, false)]
		[InlineData(365, false)]
		public void A_window_is_0_to_365_days(int days, bool refused)
			=> Assert.Equal(refused, HospitalFreeRevisitRules.DaysRefusal(days) != null);

		static HospitalFreeRevisitRules.Candidate Cand(int bill, DateTime signed, int practitionerId, decimal due = 0, bool used = false) => new(bill, "BILL-" + bill.ToString("000000"), signed, practitionerId, due, used);

		[Fact]
		public void Same_doctor_only_unless_the_company_counts_any_doctor()
		{
			var other = new[] { Cand(123, Paid, practitionerId: 9) };
			Assert.Null(HospitalFreeRevisitRules.Pick(other, 3, anyDoctor: false, Paid.AddDays(2), 14));
			Assert.Equal(123, HospitalFreeRevisitRules.Pick(other, 3, anyDoctor: true, Paid.AddDays(2), 14)!.BillId);
		}

		[Fact]
		public void Only_a_paid_visit_that_no_free_revisit_has_used_grants_one()
		{
			Assert.Null(HospitalFreeRevisitRules.Pick(new[] { Cand(1, Paid, 3, due: 25m) }, 3, false, Paid.AddDays(1), 14));       // not paid in full
			Assert.Null(HospitalFreeRevisitRules.Pick(new[] { Cand(1, Paid, 3, used: true) }, 3, false, Paid.AddDays(1), 14));      // once per paid visit
			var pick = HospitalFreeRevisitRules.Pick(new[] { Cand(1, Paid, 3), Cand(2, Paid.AddDays(3), 3, due: 5m), Cand(3, Paid.AddDays(2), 3) }, 3, false, Paid.AddDays(4), 14);
			Assert.Equal("BILL-000003", pick!.BillNo);   // the latest that still qualifies
		}

		// ---------------- the charge ----------------

		[Fact]
		public void The_visit_charge_asks_for_a_free_revisit_never_for_the_emergency_fee_and_names_the_paid_bill()
		{
			var s = Bl("HospitalBillingService.cs");
			Assert.Contains("if (!er && await FreeRevisitOfAsync(ctx, e.PatientId, e.PractitionerId, e.ID, fee, settings, now, ct) is { } paid)", s, StringComparison.Ordinal);
			Assert.Contains("{ feeLine.UnitPrice = 0; feeLine.FreeRevisitOfBillId = paid.BillId; }", s, StringComparison.Ordinal);
			// the candidates: consultation lines charged above 0 (a free one never grants another), same department, a signed visit
			Assert.Contains("&& l.Source == HospitalBillLineSources.Consultation && l.UnitPrice > 0 && l.FreeRevisitOfBillId == null", s, StringComparison.Ordinal);
			Assert.Contains("&& l.DepartmentId == dept && b.PatientId == patientId && v.ID != encounterId", s, StringComparison.Ordinal);
			Assert.Contains("(anyDoctor || v.PractitionerId == practitionerId)", s, StringComparison.Ordinal);
			Assert.Contains("paid?.Totals.Due ?? decimal.MaxValue", s, StringComparison.Ordinal);
			Assert.Contains("return HospitalFreeRevisitRules.Pick(list, practitionerId, anyDoctor, HospitalNursingService.UtcToWard(atUtc), n);", s, StringComparison.Ordinal);
		}

		[Fact]
		public void The_desk_s_cover_sheet_prices_a_free_revisit_at_0_like_the_bill()
		{
			var s = Bl("HospitalVisitCoverageService.cs");
			Assert.Contains("await _billing.FreeRevisitOfAsync(ctx, p.ID, doc.ID, enc?.ID, fee, await _billing.SettingsAsync(ctx, ct), nowUtc, ct)", s, StringComparison.Ordinal);
			Assert.Contains("if (freeOf != null && ReferenceEquals(s, fee)) q = q with { Price = 0 };", s, StringComparison.Ordinal);
		}

		[Fact]
		public void The_bill_its_print_and_the_line_view_name_the_paid_bill()
		{
			Assert.Contains("string? FreeRevisitOf = null);", Bl("HospitalBillingService.cs"), StringComparison.Ordinal);
			Assert.Contains("View(l) with { FreeRevisitOf = l.FreeRevisitOfBillId is int fb ? freeNo.GetValueOrDefault(fb) : null }", Bl("HospitalBillingService.cs"), StringComparison.Ordinal);
			var bill = View("Hospital", "Bill.cshtml");
			Assert.Contains("@if (l.FreeRevisitOf is string paidBill) {<span class=\"badge badge-light-primary fs-8 ms-2\" data-free-revisit-of=\"@paidBill\"><span>@T[\"Free revisit of {0}\"", bill, StringComparison.Ordinal);
			Assert.Contains("[\"Notes\"] = l.FreeRevisitOf is string paidBill ?", Read("CrossBuy", "BL", "Reporting", "HospitalDocumentSources.cs"), StringComparison.Ordinal);
		}

		// ---------------- the settings ----------------

		[Fact]
		public void The_settings_and_the_service_editor_carry_the_window_with_its_refusal_under_the_field()
		{
			var s = Bl("HospitalBillingService.cs");
			Assert.Contains("row.FreeRevisitDays = input.FreeRevisitDays; row.FreeRevisitAnyDoctor = input.FreeRevisitAnyDoctor;", s, StringComparison.Ordinal);
			Assert.Contains("return HospitalResult.FailAt(\"freeRevisitDays\", days);", s, StringComparison.Ordinal);
			Assert.Contains("row.FreeRevisitDays = input.FreeRevisitDays;   // SQL-196 (sg112)", s, StringComparison.Ordinal);
			var v = View("Hospital", "BillingSettings.cshtml");
			Assert.Contains("name=\"freeRevisitDays\" value=\"@Model.FreeRevisitDays\"", v, StringComparison.Ordinal);
			Assert.Contains("name=\"freeRevisitAnyDoctor\"", v, StringComparison.Ordinal);
			Assert.Contains("freeRevisitDays: +(form.elements.freeRevisitDays.value || 0), freeRevisitAnyDoctor: form.elements.freeRevisitAnyDoctor.checked", v, StringComparison.Ordinal);
			Assert.Contains("'The free revisit window is 0 to 365 days': 'freeRevisitDays'", v, StringComparison.Ordinal);
			var sv = View("Hospital", "Services.cshtml");
			Assert.Contains("freeRevisitDays: f.freeRevisitDays.value === '' ? null : +f.freeRevisitDays.value", sv, StringComparison.Ordinal);
		}

		[Fact]
		public void A_saved_setting_records_when_and_by_whom_again()
		{
			var s = Bl("HospitalBillingService.cs");
			Assert.Contains("\n\t\t\trow.UpdatedAt = DateTime.UtcNow; row.UpdatedByEmployeeId = employeeId;\n", s.Replace("\r\n", "\n"), StringComparison.Ordinal);
			Assert.DoesNotContain("// SQL-185 row.UpdatedAt", s, StringComparison.Ordinal);
		}

		// ---------------- the slice ----------------

		[Fact]
		public void The_columns_are_read_in_the_types_the_slice_creates()
		{
			var model = HospitalSliceParity.Model(HospitalBillingModel.Configure);
			(Type, bool) Of(Type t, string p) { var x = model.FindEntityType(t)!.FindProperty(p)!; return (x.ClrType, x.IsNullable); }
			Assert.Equal((typeof(int), false), Of(typeof(HospitalBillingSettings), nameof(HospitalBillingSettings.FreeRevisitDays)));
			Assert.Equal((typeof(bool), false), Of(typeof(HospitalBillingSettings), nameof(HospitalBillingSettings.FreeRevisitAnyDoctor)));
			Assert.Equal((typeof(int?), true), Of(typeof(HospitalService), nameof(HospitalService.FreeRevisitDays)));
			Assert.Equal((typeof(int?), true), Of(typeof(HospitalBillLine), nameof(HospitalBillLine.FreeRevisitOfBillId)));
			Assert.Contains("ADD FreeRevisitDays int NOT NULL CONSTRAINT DF_HospitalBillingSettings_FreeRevisitDays DEFAULT 0", Sql, StringComparison.Ordinal);
			Assert.Contains("ADD FreeRevisitAnyDoctor bit NOT NULL CONSTRAINT DF_HospitalBillingSettings_FreeRevisitAnyDoctor DEFAULT 0", Sql, StringComparison.Ordinal);
			Assert.Contains("ALTER TABLE dbo.HospitalServices ADD FreeRevisitDays int NULL", Sql, StringComparison.Ordinal);
			Assert.Contains("ALTER TABLE dbo.HospitalBillLines ADD FreeRevisitOfBillId int NULL", Sql, StringComparison.Ordinal);
		}

		[Fact]
		public void The_slice_checks_what_it_writes_and_is_registered()
		{
			Assert.Contains("CHECK (FreeRevisitDays BETWEEN 0 AND 365)", Sql, StringComparison.Ordinal);
			Assert.Contains("CHECK (FreeRevisitDays IS NULL OR FreeRevisitDays BETWEEN 0 AND 365)", Sql, StringComparison.Ordinal);
			Assert.Contains("FOREIGN KEY (FreeRevisitOfBillId) REFERENCES dbo.HospitalBills(ID)", Sql, StringComparison.Ordinal);
			Assert.Contains("THROW 54002,", Sql, StringComparison.Ordinal);
			Assert.Contains("THROW 54003, 'hospital_free_revisit.sql did not read back as written.'", Sql, StringComparison.Ordinal);
			Assert.DoesNotContain("CREATE TRIGGER", Sql, StringComparison.OrdinalIgnoreCase);
			var reg = Read("governance", "registry", "sql-slices.json");
			Assert.Contains("\"slice\": \"hospital_free_revisit.sql\"", reg, StringComparison.Ordinal);
		}

		// ---------------- the assistant ----------------

		[Theory]
		[InlineData("لماذا الكشف مجاني؟")]
		[InlineData("ليه الكشف ببلاش في BILL-000124؟")]
		[InlineData("Why is the consultation free?")]
		public void The_assistant_hears_why_is_the_consultation_free(string q)
		{
			var said = CrossBuy.BL.ArabicLexicon.Said(q);
			Assert.Contains(CrossBuy.BL.Platform.Ai.AskVocabulary.Of(CrossBuy.BL.Platform.Ai.AskVocabulary.FreeRevisit), p => CrossBuy.BL.ArabicLexicon.Weigh(said, p) > 0);
		}

		[Fact]
		public void A_bare_free_is_not_the_bills_word_free_beds_belong_elsewhere()
		{
			var said = CrossBuy.BL.ArabicLexicon.Said("how many free beds?");
			Assert.DoesNotContain(CrossBuy.BL.Platform.Ai.AskVocabulary.Of(CrossBuy.BL.Platform.Ai.AskVocabulary.FreeRevisit), p => CrossBuy.BL.ArabicLexicon.Weigh(said, p) > 0);
		}

		[Fact]
		public void The_assistant_answers_from_the_line_the_paid_bill_and_the_window_before_reading_any_bill_list()
		{
			var page = Read("CrossBuy", "BL", "Platform", "Ai", "Pages", "BillingPage.cs");
			int free = page.IndexOf("if (AskVocabulary.Of(AskVocabulary.FreeRevisit).Any(p => ArabicLexicon.Weigh(said, p) > 0))", StringComparison.Ordinal);
			int list = page.IndexOf("var all = await Svc(_sp).BillsAsync(ctx, null, null, DateTime.UtcNow, ct);", StringComparison.Ordinal);
			Assert.True(free > 0 && list > free, "the free-revisit answer must come before the bill list is read");
			Assert.Contains("await Svc(_sp).FreeRevisitsAsync(ctx,", page, StringComparison.Ordinal);
			Assert.Contains("الكشف مجاني لأنه مراجعة خلال {l.WindowDays} يومًا من كشف مدفوع على {l.PaidBillNo}.", page, StringComparison.Ordinal);
			var s = Bl("HospitalBillingService.cs");
			Assert.Contains("public async Task<IReadOnlyList<HospitalFreeRevisitLine>> FreeRevisitsAsync(BusinessContext ctx, string? billNo, int take, CancellationToken ct = default)", s, StringComparison.Ordinal);
			Assert.Contains("HospitalFreeRevisitRules.Window(settings.FreeRevisitDays, r.Days)", s, StringComparison.Ordinal);
		}

		// ---------------- the display fixes ----------------

		[Fact]
		public void A_signed_visit_on_an_English_screen_names_the_drug_in_English()
		{
			var v = View("Hospital", "Consult.cshtml");
			Assert.Contains("Model.Prescription.Select(r => new { drug = r.Drug, drugEn = r.DrugEn,", v, StringComparison.Ordinal);
			Assert.Contains("esc(cbLatinDigits(isAr ? r.drug : (r.drugEn || r.drug)))", v, StringComparison.Ordinal);
		}

		[Theory]
		[InlineData("Appointments.cshtml", 1)]
		[InlineData("Index.cshtml", 1)]
		[InlineData("Medicines.cshtml", 1)]
		[InlineData("Results.cshtml", 3)]
		[InlineData("Book.cshtml", 1)]
		public void The_portal_draws_initials_without_asking_for_a_doctor_photo_whose_file_is_gone(string view, int sites)
		{
			var v = View("PatientPortal", view);
			Assert.Contains("@inject Microsoft.AspNetCore.Hosting.IWebHostEnvironment PhotoRoot", v, StringComparison.Ordinal);
			Assert.Equal(sites, System.Text.RegularExpressions.Regex.Matches(v, @"CrossBuy\.BL\.Platform\.EmployeePhotos\.OnDisk\([^,]+, PhotoRoot\.WebRootPath\)").Count);
			// no doctor photo is asked for on a bare "is there a path"
			Assert.DoesNotMatch(@"(DoctorPhoto|d\.Photo|dentist\.Photo) != null\) \{<img src=""@Url\.Action\(""DoctorPhoto""", v);
		}

		[Fact]
		public void A_photo_is_on_disk_only_under_the_uploads_folder_of_the_web_root()
		{
			var root = Path.Combine(Path.GetTempPath(), "sg112-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(Path.Combine(root, "uploads", "employees"));
			try
			{
				File.WriteAllText(Path.Combine(root, "uploads", "employees", "a.jpg"), "x");
				Assert.True(CrossBuy.BL.Platform.EmployeePhotos.OnDisk("/uploads/employees/a.jpg", root));
				Assert.False(CrossBuy.BL.Platform.EmployeePhotos.OnDisk("/uploads/employees/gone.jpg", root));   // the 404 case
				Assert.False(CrossBuy.BL.Platform.EmployeePhotos.OnDisk("/uploads/../a.jpg", root));
				Assert.False(CrossBuy.BL.Platform.EmployeePhotos.OnDisk("/img/a.jpg", root));
				Assert.False(CrossBuy.BL.Platform.EmployeePhotos.OnDisk(null, root));
			}
			finally { Directory.Delete(root, true); }
		}

		[Theory]
		[InlineData("PatientPortal", "Results.cshtml", "<span dir=\"auto\">@r.Corrections[^1].Reason</span>")]
		[InlineData("Hospital", "LabOrder.cshtml", "<span dir=\"auto\">@first.Reason</span>")]
		[InlineData("Hospital", "LabOrder.cshtml", "<span dir=\"auto\">@n.Note</span>")]
		[InlineData("Hospital", "_HospitalLabResults.cshtml", "<span dir=\"auto\">@fixes[^1].Reason</span>")]
		[InlineData("Shared", "_LabCriticalAlerts.cshtml", "<span dir=\"auto\">' + esc(corr[0].reason) + '</span>")]
		public void A_free_text_reason_or_note_is_its_own_direction_island_on_every_surface(string folder, string view, string island)
			=> Assert.Contains(island, View(folder, view), StringComparison.Ordinal);
	}
}
