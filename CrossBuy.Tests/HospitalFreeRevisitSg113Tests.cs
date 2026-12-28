using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Reporting;
using Xunit;

namespace CrossBuy.Tests
{
	// sg113: a free revisit waives revenue, so management sees what was given away and who opened the window.
	//   A. The "Free revisits register" (Report Studio, Hospital.FreeRevisits): one row per consultation a free revisit did not
	//      charge, with the paid bill it rode on, the doctor and department, the window and the consultation's value at TODAY's
	//      list price - a service keeps no price history, and every row says so. A new report has no company design, so every
	//      column is visible by default and the paper prints all of them.
	//   B. Changing the company's window, the any-doctor choice or a consultation's own window asks for a reason and writes
	//      one dbo.SecurityAuditLog row (ControlChangeAudit, the platform's control-change pattern); the billing settings list
	//      the latest changes in words.
	public class HospitalFreeRevisitSg113Tests
	{
		private static string Repo(params string[] parts)
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return File.ReadAllText(Path.Combine(new[] { d!.FullName }.Concat(parts).ToArray())).Replace("\r\n", "\n");
		}

		// ---------------- B: the audit ----------------

		[Theory]
		[InlineData(null, HospitalFreeRevisitRules.ReasonShort)]
		[InlineData("", HospitalFreeRevisitRules.ReasonShort)]
		[InlineData("  abcd ", HospitalFreeRevisitRules.ReasonShort)]
		[InlineData("abcde", null)]
		public void A_change_needs_a_reason_of_five_characters(string? reason, string? refusal) =>
			Assert.Equal(refusal, HospitalFreeRevisitRules.ReasonRefusal(reason));

		[Fact]
		public void A_reason_over_400_characters_is_refused_as_the_platform_refuses_it()
		{
			Assert.Null(HospitalFreeRevisitRules.ReasonRefusal(new string('x', 400)));
			Assert.Equal(HospitalFreeRevisitRules.ReasonLong, HospitalFreeRevisitRules.ReasonRefusal(new string('x', 401)));
			Assert.NotNull(ControlChangeAudit.ReasonRefusal(new string('x', 401)));
		}

		[Fact]
		public void The_kept_reason_has_no_control_characters_and_at_most_400()
		{
			Assert.Equal("open for the clinic", HospitalFreeRevisitRules.CleanReason("  open\r\n for\t the\u202E clinic\u0000 "));
			Assert.Null(HospitalFreeRevisitRules.CleanReason(null));
			Assert.Equal(400, HospitalFreeRevisitRules.CleanReason(new string('x', 500))!.Length);
			// five letters padded with control characters are still five letters; a line break does not make a reason
			Assert.Null(HospitalFreeRevisitRules.ReasonRefusal("ab\ncde"));
			Assert.Equal(HospitalFreeRevisitRules.ReasonShort, HospitalFreeRevisitRules.ReasonRefusal("ab\n\n\n\n"));
		}

		[Fact]
		public void The_stored_change_reads_back_field_by_field()
		{
			var detail = ControlChangeAudit.Detail(ControlChangeAudit.Diff(
				new(HospitalFreeRevisitRules.FieldDays, "0", "14"),
				new(HospitalFreeRevisitRules.FieldAnyDoctor, "False", "True"),
				new(HospitalFreeRevisitRules.ServiceField("CONS-CARD"), null, "7")));
			Assert.Equal("FreeRevisitDays: 0 -> 14; FreeRevisitAnyDoctor: False -> True; FreeRevisitDays[CONS-CARD]: (none) -> 7", detail);
			var lines = HospitalFreeRevisitRules.ParseChanges(detail);
			Assert.Equal(3, lines.Count);
			Assert.Equal(new HospitalFreeRevisitRules.ChangeLine("FreeRevisitDays", null, "0", "14"), lines[0]);
			Assert.Equal(new HospitalFreeRevisitRules.ChangeLine("FreeRevisitAnyDoctor", null, "False", "True"), lines[1]);
			Assert.Equal(new HospitalFreeRevisitRules.ChangeLine("FreeRevisitDays", "CONS-CARD", null, "7"), lines[2]);
			Assert.Empty(HospitalFreeRevisitRules.ParseChanges(null));
			Assert.Empty(HospitalFreeRevisitRules.ParseChanges("CashLimit: 1 -> 2"));
		}

		[Fact]
		public void A_save_that_changes_no_free_revisit_field_asks_for_nothing()
		{
			Assert.Empty(ControlChangeAudit.Diff(new(HospitalFreeRevisitRules.FieldDays, "14", "14"), new(HospitalFreeRevisitRules.FieldAnyDoctor, "False", "False")));
			var s = Repo("CrossBuy", "BL", "Hospital", "HospitalBillingService.cs");
			Assert.Contains("if (freeChanges.Count > 0 && HospitalFreeRevisitRules.ReasonRefusal(input.FreeRevisitReason) is string why) return HospitalResult.FailAt(\"freeRevisitReason\", why);", s);
			Assert.Contains("if (windowChange.Count > 0 && HospitalFreeRevisitRules.ReasonRefusal(input.FreeRevisitReason) is string why) return HospitalResult.FailAt(\"freeRevisitReason\", why);", s);
		}

		[Fact]
		public void Both_saves_write_one_security_log_row_in_the_same_save()
		{
			var s = Repo("CrossBuy", "BL", "Hospital", "HospitalBillingService.cs");
			Assert.Contains("if (freeChanges.Count > 0) _db.SecurityAuditLog.Add(CrossBuy.BL.Platform.ControlChangeAudit.Entry(ctx.CompanyId, HospitalFreeRevisitRules.AuditScope, employeeId, null, freeChanges, HospitalFreeRevisitRules.CleanReason(input.FreeRevisitReason), ip));", s);
			Assert.Contains("if (windowChange.Count > 0) _db.SecurityAuditLog.Add(CrossBuy.BL.Platform.ControlChangeAudit.Entry(ctx.CompanyId, HospitalFreeRevisitRules.AuditScope, employeeId, null, windowChange, HospitalFreeRevisitRules.CleanReason(input.FreeRevisitReason), ip));", s);
			// the reason is checked before the row is touched, and the row is saved once with its audit line
			int check = s.IndexOf("ReasonRefusal(input.FreeRevisitReason) is string why) return HospitalResult.FailAt(\"freeRevisitReason\", why);\n\t\t\tif (row == null)", StringComparison.Ordinal);
			Assert.True(check > 0, "the settings' reason is not checked before the row is created");
			var c = Repo("CrossBuy", "Controllers", "HospitalController.Billing.cs");
			Assert.Equal(2, Regex.Matches(c, @"ctx\.EmployeeId, ct, HttpContext\.Connection\.RemoteIpAddress\?\.ToString\(\)\)\);").Count);
			Assert.Contains("ViewBag.FreeRevisitChanges = await _billing.FreeRevisitChangesAsync(ctx, 10, ct);", c);
		}

		[Fact]
		public void The_changes_are_read_for_those_who_manage_only()
		{
			var s = Repo("CrossBuy", "BL", "Hospital", "HospitalBillingService.cs");
			int at = s.IndexOf("public async Task<IReadOnlyList<HospitalFreeRevisitChange>> FreeRevisitChangesAsync", StringComparison.Ordinal);
			Assert.True(at > 0);
			var body = s.Substring(at, 900);
			Assert.Contains("if (!await Can(ctx, HospitalActions.Manage, ct)) return Array.Empty<HospitalFreeRevisitChange>();", body);
			Assert.Contains("a.CompanyID == ctx.CompanyId && a.Category == CrossBuy.BL.Platform.ControlChangeAudit.Category && a.Scope == HospitalFreeRevisitRules.AuditScope", body);
		}

		[Fact]
		public void The_settings_and_services_ask_for_the_reason_and_show_the_changes()
		{
			var v = Repo("CrossBuy", "Views", "Hospital", "BillingSettings.cshtml");
			Assert.Contains("name=\"freeRevisitReason\"", v);
			Assert.Contains("freeRevisitReason: form.elements.freeRevisitReason.value", v);
			Assert.Contains("'Write the reason for the change (at least five characters); it is kept in the security log': 'freeRevisitReason', 'The reason is longer than 400 characters': 'freeRevisitReason'", v);
			Assert.Contains("data-free-revisit-changes=", v);
			Assert.Contains("data-free-revisit-register href=\"@Url.Action(\"Viewer\", \"Reports\", new { id = CrossBuy.BL.Reporting.HospitalReportCodes.FreeRevisits, run = true })\"", v);
			var sv = Repo("CrossBuy", "Views", "Hospital", "Services.cshtml");
			Assert.Contains("name=\"freeRevisitReason\"", sv);
			Assert.Contains("freeRevisitReason: f.freeRevisitReason.value", sv);
			Assert.Contains("form.elements.freeRevisitReason.value = '';", sv);
		}

		// ---------------- A: the register ----------------

		[Fact]
		public void The_register_is_a_financial_report_with_every_column_visible()
		{
			var r = HospitalManagementDatasets.All().Single(x => x.Dataset.DatasetCode == HospitalReportCodes.FreeRevisits);
			Assert.Equal(HospitalReportGroups.Financial, r.Group);
			Assert.Equal(HospitalReportPermissions.Finance, r.Dataset.RequiredPermissionKey);
			Assert.Equal("AddedAt", r.Sort); Assert.True(r.Descending);
			var keys = r.Dataset.Fields.Select(f => f.Key).ToArray();
			Assert.Equal(new[] { "AddedAt", "BillNo", "Patient", "Mrn", "Doctor", "Department", "Service", "PaidBill", "WindowDays", "ListPrice", "PriceBasis", "BillStatus" }, keys);
			Assert.All(r.Dataset.Fields, f => Assert.True(f.VisibleByDefault, f.Key + " is hidden: the paper would not print it"));
			Assert.All(r.Dataset.Fields, f => { Assert.False(string.IsNullOrWhiteSpace(f.TitleAr)); Assert.False(string.IsNullOrWhiteSpace(f.TitleEn)); });
		}

		[Fact]
		public void The_source_fills_every_column_and_masks_the_patient()
		{
			var s = Repo("CrossBuy", "BL", "Reporting", "HospitalManagementSources.cs");
			int at = s.IndexOf("public sealed class HospitalFreeRevisitsSource", StringComparison.Ordinal);
			Assert.True(at > 0);
			var body = s.Substring(at, s.IndexOf("/// sg34: the quality screen's indicators", at, StringComparison.Ordinal) - at);
			var r = HospitalManagementDatasets.All().Single(x => x.Dataset.DatasetCode == HospitalReportCodes.FreeRevisits);
			foreach (var f in r.Dataset.Fields) Assert.Contains("r[\"" + f.Key + "\"] = ", body);
			Assert.Contains("await PatientsAsync(ctx, rows.Select(r => r.PatientId).Distinct(), ar, ct)", body);   // the registers' one masked way
			Assert.Contains("HospitalFreeRevisitRegister.RowsAsync(Db, ctx.CompanyId, from, toEx, ct)", body);
			Assert.Equal(HospitalReportCodes.FreeRevisits, new HospitalFreeRevisitsSource(null!).Key);
			Assert.Contains("services.AddScoped<IReportDataSource, HospitalFreeRevisitsSource>();", Repo("CrossBuy", "BL", "Reporting", "ReportingRegistration.cs"));
		}

		[Fact]
		public void The_price_is_todays_list_price_and_every_row_says_so()
		{
			var g = Repo("CrossBuy", "BL", "Hospital", "HospitalFreeRevisitRegister.cs");
			Assert.Contains("Price = sv == null ? 0m : sv.Price", g);
			Assert.Contains("l.FreeRevisitOfBillId != null && l.AddedAt >= f && l.AddedAt < t", g);
			Assert.Contains("l.CompanyId == companyId && b.CompanyId == companyId && pb.CompanyId == companyId", g);
			Assert.Contains("r[\"PriceBasis\"] = basis;", Repo("CrossBuy", "BL", "Reporting", "HospitalManagementSources.cs"));
			Assert.Equal("Current list price", HospitalFreeRevisitRegister.CurrentListPrice);
			var rows = new[]
			{
				new HospitalFreeRevisitRegister.Row(1, 1, "BILL-1", "Open", 4, "BILL-0", null, null, null, null, "C", "ك", "C", 25m, 14, DateTime.Today),
				new HospitalFreeRevisitRegister.Row(2, 2, "BILL-2", "Closed", 4, "BILL-1", null, null, null, null, "C", "ك", "C", 12.5m, 14, DateTime.Today),
			};
			Assert.Equal((2, 37.5m), HospitalFreeRevisitRegister.Total(rows));
			Assert.Equal((0, 0m), HospitalFreeRevisitRegister.Total(Array.Empty<HospitalFreeRevisitRegister.Row>()));
		}

		[Fact]
		public void The_assistant_adds_the_last_30_days_with_its_currency()
		{
			var p = Repo("CrossBuy", "BL", "Platform", "Ai", "Pages", "BillingPage.cs");
			Assert.Contains("HospitalFreeRevisitRegister.Total(await HospitalFreeRevisitRegister.RowsAsync(", p);
			Assert.Contains("today.AddDays(-29), today.AddDays(1), ct)", p);
			Assert.Contains("(string.IsNullOrWhiteSpace(currency?.Code) ? \"\" : \" \" + currency!.Code)", p);
			Assert.Contains("Facts = lines.Select(l => ar ? Ar(l) : En(l)).Append(total).ToList(),", p);
		}

		[Fact]
		public void Every_new_string_is_in_all_three_languages()
		{
			var keys = new[]
			{
				HospitalFreeRevisitRules.ReasonShort, HospitalFreeRevisitRules.ReasonLong, HospitalFreeRevisitRegister.CurrentListPrice,
				"Reason for changing the free revisit", "Asked only when the days or the any-doctor choice change; kept in the security log.",
				"Asked only when the days change; kept in the security log.", "Changes to the free revisit", "Free revisits register",
				"No change recorded yet.", "Any doctor of the department now counts", "Only the same doctor counts now",
				"The window of {0}: from {1} to {2}", "The window: from {0} to {1} days",
			};
			foreach (var lang in new[] { "ar", "en", "fr" })
			{
				var resx = Repo("CrossBuy", "Resources", "HospitalResources." + lang + ".resx");
				foreach (var k in keys) Assert.Contains("<data name=\"" + System.Net.WebUtility.HtmlEncode(k).Replace("&#39;", "'") + "\"", resx);
			}
		}
	}
}
