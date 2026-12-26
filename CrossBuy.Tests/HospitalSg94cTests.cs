using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg94c (SQL-179) - a test or a scan cancelled before work starts, from a visit as from a stay.
	//   · only before work starts (a test not collected, a scan the patient has not arrived for, no machine report) - the
	//     stay's rules, reused;
	//   · who may cancel is a company setting: null = the ordering doctor (the default), Doctors = any doctor, Clinical =
	//     doctors and nurses - one rule for visits and stays;
	//   · the department's order goes, the visit's line stays marked cancelled and never reaches the bill (nor the queues,
	//     a re-save or the coverage check); a charge already billed comes off an open bill, a closed bill gets a credit note;
	//   · the credit-note block is extracted from the dental correction, which gives the same results through it;
	//   · one dbo.SecurityAuditLog row names the accession number, the MRN, the bill's effect and the reason.
	// Pure rules and source pins; no database.
	// ==========================================================================================
	public class HospitalSg94cTests
	{
		static string Root => TestSourceRoot.Find();
		static string Read(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root }.Concat(p).ToArray()));
		static string Bl(string f) => Read("CrossBuy", "BL", "Hospital", f);
		static string View(string f) => Read("CrossBuy", "Views", "Hospital", f);
		static string Sql => Read("CrossBuy", "deploy", "sql", "hospital_order_cancel.sql");

		/// The text of one method: from its signature to the next member at the same depth.
		static string Method(string source, string signature)
		{
			int a = source.IndexOf(signature, StringComparison.Ordinal);
			Assert.True(a >= 0, "missing: " + signature);
			int open = source.IndexOf('{', a), depth = 0, i = open;
			for (; i < source.Length; i++) { if (source[i] == '{') depth++; else if (source[i] == '}' && --depth == 0) break; }
			return source[a..(i + 1)];
		}

		// ---------------- who may cancel ----------------

		[Theory]
		// the default (null): only the doctor who ordered it
		[InlineData(null, true, true, false, null)]
		[InlineData(null, false, true, false, HospitalOrderCancelRules.OrdererOnly)]   // another doctor
		[InlineData(null, false, false, true, HospitalOrderCancelRules.OrdererOnly)]   // a nurse
		[InlineData(null, true, false, false, HospitalOrderCancelRules.OrdererOnly)]   // ordered by an account that is no longer a doctor
		// Doctors: any doctor (the stay's rule before sg94c)
		[InlineData(HospitalOrderCancelBy.Doctors, false, true, false, null)]
		[InlineData(HospitalOrderCancelBy.Doctors, false, false, true, HospitalOrderCancelRules.DoctorsOnly)]
		// Clinical: doctors and nurses
		[InlineData(HospitalOrderCancelBy.Clinical, false, true, false, null)]
		[InlineData(HospitalOrderCancelBy.Clinical, false, false, true, null)]
		[InlineData(HospitalOrderCancelBy.Clinical, false, false, false, HospitalOrderCancelRules.DoctorOrNurse)]
		// an unknown value is read as the strictest
		[InlineData("Nurses", false, false, true, HospitalOrderCancelRules.OrdererOnly)]
		public void Who_may_cancel_follows_the_setting(string? by, bool orderer, bool consult, bool admit, string? refusal) =>
			Assert.Equal(refusal, HospitalOrderCancelRules.WhoRefusal(by, orderer, consult, admit));

		[Fact]
		public void The_setting_is_off_by_default_and_takes_two_values()
		{
			Assert.Null(new HospitalBillingSettings().OrderCancelBy);
			Assert.Null(HospitalOrderCancelRules.SettingRefusal(null));
			Assert.Null(HospitalOrderCancelRules.SettingRefusal("Doctors"));
			Assert.Null(HospitalOrderCancelRules.SettingRefusal("Clinical"));
			Assert.Equal(HospitalOrderCancelRules.SettingRange, HospitalOrderCancelRules.SettingRefusal("Nurses"));
			Assert.Equal(HospitalOrderCancelRules.SettingRange, HospitalOrderCancelRules.SettingRefusal("doctors"));
			Assert.All(HospitalOrderCancelBy.All, v => Assert.True(v.Length <= 10));
		}

		/// Primary's pin: the doors read (HospitalPerm Read), so the service must refuse a caller with neither Consult nor Admit
		/// under every setting - even one recorded as the orderer - and every route reaches that refusal before anything is written.
		[Theory]
		[InlineData(null, false)]
		[InlineData(null, true)]
		[InlineData(HospitalOrderCancelBy.Doctors, false)]
		[InlineData(HospitalOrderCancelBy.Doctors, true)]
		[InlineData(HospitalOrderCancelBy.Clinical, false)]
		[InlineData(HospitalOrderCancelBy.Clinical, true)]
		public void A_read_only_caller_is_refused_under_every_setting(string? by, bool recordedAsOrderer) =>
			Assert.NotNull(HospitalOrderCancelRules.WhoRefusal(by, recordedAsOrderer, canConsult: false, canAdmit: false));

		[Fact]
		public void All_four_routes_ask_who_before_anything_is_written()
		{
			var c = Read("CrossBuy", "Controllers", "HospitalController.OrderCancel.cs");
			// the routes: lab, radiology, a visit's line (each GET and POST) and a stay's confirm - all through CancelBehindAsync
			foreach (var route in new[] { "\"Lab/{id:int}/Cancel\"", "\"Radiology/{id:int}/Cancel\"", "\"Consult/{id:int}/Orders/{orderId:int}/Cancel\"", "\"Admissions/Diagnostics/{orderId:int}/Cancel\"" })
				Assert.Contains(route, c, StringComparison.Ordinal);
			Assert.Equal(7, Regex.Matches(c, @"return await CancelBehindAsync\(ctx, ").Count);
			var behind = Method(c, "private async Task<IActionResult> CancelBehindAsync(");
			Assert.Contains("OrderCancelSvc.PreviewAsync(ctx, v, ctx.EmployeeId", behind, StringComparison.Ordinal);
			Assert.Contains("OrderCancelSvc.CancelAsync(ctx, v, reason, ctx.EmployeeId", behind, StringComparison.Ordinal);
			Assert.Contains("InpatientOrderSvc.PreviewCancelAsync(ctx, s, ctx.EmployeeId", behind, StringComparison.Ordinal);
			Assert.Contains("InpatientOrderSvc.CancelAsync(ctx, s, reason, ctx.EmployeeId", behind, StringComparison.Ordinal);
			// the fourth route, the stay's POST, is the H75 action - its door reads too, and it calls the same service method
			Assert.Contains("return Result(await InpatientOrderSvc.CancelAsync(ctx, orderId, input.Reason, ctx.EmployeeId,", Read("CrossBuy", "Controllers", "HospitalController.InpatientOrders.cs"), StringComparison.Ordinal);
			// Who is asked with both Consult and Admit read for the caller, from the company's setting
			var svc = Bl("HospitalOrderCancelService.cs");
			var who = Method(svc, "public static async Task<string?> WhoRefusalAsync(");
			Assert.Contains("await access.CanAsync(ctx, HospitalActions.Consult, null, ct), await access.CanAsync(ctx, HospitalActions.Admit, null, ct)", who, StringComparison.Ordinal);
			Assert.Contains("(await billing.SettingsAsync(ctx, ct)).OrderCancelBy", who, StringComparison.Ordinal);
			// a visit's cancel reads (Who inside) before its transaction; a stay's asks Who before any delete or removal
			var visit = Method(svc, "public async Task<HospitalResult> CancelAsync(");
			Assert.True(visit.IndexOf("await ReadAsync(", StringComparison.Ordinal) < visit.IndexOf("ExecuteDeleteAsync", StringComparison.Ordinal));
			Assert.Contains("await WhoRefusalAsync(", Method(svc, "private async Task<(HospitalResult? Refusal, Target? T)> ReadAsync("), StringComparison.Ordinal);
			Assert.Contains("await ReadAsync(", Method(svc, "public async Task<(HospitalResult? Refusal, HospitalOrderCancelPreview? Preview)> PreviewAsync("), StringComparison.Ordinal);
			var ip = Bl("HospitalInpatientOrderService.cs");
			var stay = Method(ip, "public async Task<HospitalResult> CancelAsync(");
			int w = stay.IndexOf("HospitalOrderCancelService.WhoRefusalAsync(", StringComparison.Ordinal);
			Assert.True(w > 0 && w < stay.IndexOf("HospitalBillLines.Remove", StringComparison.Ordinal) && w < stay.IndexOf("HospitalLabOrders.Remove", StringComparison.Ordinal));
			Assert.Contains("HospitalOrderCancelService.WhoRefusalAsync(", Method(ip, "public async Task<(HospitalResult? Refusal, HospitalOrderCancelPreview? Preview)> PreviewCancelAsync("), StringComparison.Ordinal);
		}

		// ---------------- what can be cancelled ----------------

		[Fact]
		public void Only_a_test_or_a_scan_with_the_department_and_not_started()
		{
			Assert.Equal(HospitalOrderCancelRules.Reason, HospitalOrderCancelRules.ReasonRefusal("  "));
			Assert.Null(HospitalOrderCancelRules.ReasonRefusal("Ordered for the wrong patient"));
			Assert.Equal(300, HospitalOrderCancelRules.Clip(new string('x', 400)).Length);
			// with the department: sent early (an ER STAT line) or on a signed note; a draft line is taken off instead
			Assert.True(HospitalOrderCancelRules.Sent(HospitalEncounterStatus.Signed, null));
			Assert.True(HospitalOrderCancelRules.Sent(HospitalEncounterStatus.Draft, DateTime.UtcNow));
			Assert.False(HospitalOrderCancelRules.Sent(HospitalEncounterStatus.Draft, null));
			Assert.Equal(HospitalInpatientOrderKind.Lab, HospitalOrderCancelRules.Kind(HospitalServiceCategories.Lab));
			Assert.Equal(HospitalInpatientOrderKind.Imaging, HospitalOrderCancelRules.Kind(HospitalServiceCategories.Radiology));
			Assert.Null(HospitalOrderCancelRules.Kind(HospitalServiceCategories.Procedure));
			// before work starts - the stay's rule; no department row yet (the queue has not taken it) allows
			Assert.True(HospitalOrderCancelRules.Cancellable(HospitalInpatientOrderKind.Lab, HospitalLabStatus.Ordered));
			Assert.False(HospitalOrderCancelRules.Cancellable(HospitalInpatientOrderKind.Lab, HospitalLabStatus.Collected));
			Assert.True(HospitalOrderCancelRules.Cancellable(HospitalInpatientOrderKind.Imaging, HospitalRadStatus.Scheduled));
			Assert.False(HospitalOrderCancelRules.Cancellable(HospitalInpatientOrderKind.Imaging, HospitalRadStatus.Arrived));
			Assert.True(HospitalOrderCancelRules.Cancellable(HospitalInpatientOrderKind.Lab, null));
		}

		[Fact]
		public void The_audit_row_names_the_order_the_patient_and_the_bill()
		{
			var c = HospitalOrderCancelRules.Changes("LAB-000101", "MRN-100030", "LAB-CBC", "CN-000004 on BILL-000120");
			var detail = CrossBuy.BL.Platform.ControlChangeAudit.Detail(c);
			Assert.Contains("LAB-000101", detail);
			Assert.Contains("MRN-100030", detail);
			Assert.Contains("LAB-CBC", detail);
			Assert.Contains("CN-000004 on BILL-000120", detail);
			Assert.Contains("(not queued)", CrossBuy.BL.Platform.ControlChangeAudit.Detail(HospitalOrderCancelRules.Changes(null, "MRN-100030", "RAD-CXR", "not on a bill")));
		}

		// ---------------- the cancel ----------------

		[Fact]
		public void A_visit_cancel_deletes_only_what_was_read_and_leaves_a_trail()
		{
			var s = Method(Bl("HospitalOrderCancelService.cs"), "public async Task<HospitalResult> CancelAsync(");
			Assert.Contains("x.Status == HospitalLabStatus.Ordered).ExecuteDeleteAsync(ct) != 1", s, StringComparison.Ordinal);
			Assert.Contains("x.Status == HospitalRadStatus.Scheduled).ExecuteDeleteAsync(ct) != 1", s, StringComparison.Ordinal);
			Assert.Contains("o.CancelledAt = nowUtc; o.CancelledByEmployeeId = me; o.CancelReason = said;", s, StringComparison.Ordinal);
			Assert.Contains("_billing.ReverseLineInTxAsync(ctx, plan, HospitalCreditNoteSource.EncounterOrder, o.ID, t.Encounter.PatientId, said, me, nowUtc,", s, StringComparison.Ordinal);
			Assert.Contains("if (after.Totals.Due < 0) { await tx.RollbackAsync(); _db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalOrderCancelRules.Paid); }", s, StringComparison.Ordinal);
			Assert.Contains("_db.SecurityAuditLog.Add(CrossBuy.BL.Platform.ControlChangeAudit.Entry(ctx.CompanyId, HospitalOrderCancelRules.AuditScope, me, null,", s, StringComparison.Ordinal);
			Assert.Contains("HospitalOrderCancelRules.Changes(accession, t.Mrn, o.Code, effect), said, ip));", s, StringComparison.Ordinal);
			// the reads: who first by the setting, then where it stands, then the line it was charged on - exactly one, never a guess
			var r = Method(Bl("HospitalOrderCancelService.cs"), "private async Task<(HospitalResult? Refusal, Target? T)> ReadAsync(");
			Assert.Contains("await WhoRefusalAsync(_access, _billing, ctx, employeeId != null && doctor == employeeId, ct)", r, StringComparison.Ordinal);
			Assert.Contains("HospitalInpatientOrderRules.MachineReported", r, StringComparison.Ordinal);
			Assert.Contains("line = hits.Count == 1 ? hits[0] : null;", r, StringComparison.Ordinal);
			Assert.Contains("HospitalOrderCancelRules.NoCharge", r, StringComparison.Ordinal);
		}

		[Fact]
		public void A_stay_cancel_follows_the_same_setting_and_trail()
		{
			var s = Method(Bl("HospitalInpatientOrderService.cs"), "public async Task<HospitalResult> CancelAsync(");
			Assert.Contains("HospitalOrderCancelService.WhoRefusalAsync(_access, _billing, ctx, employeeId != null && rec.OrderedByEmployeeId == employeeId, ct)", s, StringComparison.Ordinal);
			Assert.DoesNotContain("_access.CanAsync(ctx, HospitalActions.Consult", s, StringComparison.Ordinal);
			Assert.Contains("HospitalOrderCancelRules.Changes(rec.AccessionNo, mrn, rec.Code, effect), rec.CancelReason, ip));", s, StringComparison.Ordinal);
			// the door reads; the service decides who (a nurse reaches it when the setting lets her)
			var c = Read("CrossBuy", "Controllers", "HospitalController.InpatientOrders.cs");
			Assert.Contains("[HttpPost(\"Admissions/Diagnostics/{orderId:int}/Cancel\"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Read)]", c, StringComparison.Ordinal);
		}

		[Fact]
		public void A_cancelled_line_never_comes_back()
		{
			foreach (var f in new[] { "HospitalLabService.cs", "HospitalRadiologyService.cs" })
				Assert.Contains("(e.Status == HospitalEncounterStatus.Signed || o.ReleasedAt != null) && o.CancelledAt == null", Bl(f), StringComparison.Ordinal);
			var w = Bl("HospitalConsultationService.cs");
			Assert.Contains("o.EncounterId == e.ID && o.ReleasedAt != null && o.CancelledAt == null).ToListAsync(ct);", w, StringComparison.Ordinal);
			Assert.Contains("foreach (var (o, l) in charged) o.BillLineId = l.ID;", w, StringComparison.Ordinal);
			Assert.Contains("Where(o => o.CancelledAt == null).Select(o => o.ServiceId).ToList(),", Bl("HospitalSpecialtyVisitService.cs"), StringComparison.Ordinal);
			Assert.Contains("o.EncounterId == enc.ID && o.CancelledAt == null).Select(o => o.ServiceId)", Bl("HospitalVisitCoverageService.cs"), StringComparison.Ordinal);
			Assert.Contains("charged.Add((o, line));", Bl("HospitalBillingService.cs"), StringComparison.Ordinal);
		}

		// ---------------- the credit block, extracted from the dental correction ----------------

		/// Primary's pin: the dental correction gives the same results through the extracted block - the same refusals, the
		/// same removal of an open bill's line, the same credit note (number, amounts, line) and the same postings. These are
		/// the statements that decide them, as they stood in the dental correction before sg94c (names follow the block).
		[Fact]
		public void The_extracted_credit_block_keeps_every_statement_of_the_dental_one()
		{
			var b = Bl("HospitalBillingService.cs");
			var plan = Method(b, "public async Task<(HospitalResult? Refusal, HospitalLineReversal? Plan)> PlanLineReversalAsync(");
			foreach (var line in new[]
			{
				"bool closed = bill.Status != HospitalBillStatus.Open;",
				"if (view.Foreign) return (HospitalResult.Fail(\"The bill was closed in a foreign currency: correct it at billing\"), null);",
				"where cv.CompanyId == ctx.CompanyId && cv.BillId == bill.ID && cl.BillLineId == bl.ID && cl.InsurerAmount > 0",
				"if (insured) return (HospitalResult.Fail(\"The insurer paid part of this work: correct it through the insurance claim\"), null);",
				"var credited = await _db.Set<HospitalCreditNoteLine>().AsNoTracking().Where(c => c.CompanyId == ctx.CompanyId && c.BillLineId == bl.ID).SumAsync(c => (decimal?)c.Quantity, ct) ?? 0;",
				"creditQty = bl.Quantity - credited;",
				"if (books.ReceivableAccountId == null || books.RevenueAccountId == null) return (HospitalResult.Fail(\"Map the receivable and revenue accounts in billing settings\"), null);",
				"if (bl.Taxable && books.VatAccountId == null) return (HospitalResult.Fail(\"Map the output VAT account in billing settings\"), null);",
			}) Assert.Contains(line, plan, StringComparison.Ordinal);
			var rev = Method(b, "public async Task<HospitalResult?> ReverseLineInTxAsync(");
			foreach (var line in new[]
			{
				"record(Math.Round(bl.Quantity * bl.UnitPrice, 4), null);",
				"_db.HospitalBillLines.Remove(bl);",
				"if (plan.CreditQty <= 0) return null;",
				"var (net, vat) = HospitalReturnRules.Money(plan.CreditQty, bl.UnitPrice, bl.Taxable, bl.VatRatePercent);",
				"string Next(IEnumerable<string> issued) { int max = 0; foreach (var x in issued) if (x.StartsWith(\"CN-\") && int.TryParse(x.AsSpan(3), out var v) && v > max) max = v; return \"CN-\" + (max + 1).ToString(\"000000\"); }",
				"CompanyId = ctx.CompanyId, BillId = bill.ID, PatientId = patientId, SourceType = sourceType, SourceId = sourceId,",
				"Net = net, Vat = vat, Total = net + vat, Reason = reason, At = nowUtc, ByEmployeeId = byEmployeeId,",
				"NoteNo = Next(await _db.Set<HospitalCreditNote>().Where(x => x.CompanyId == ctx.CompanyId).Select(x => x.NoteNo).ToListAsync(ct)),",
				"if (note.Total > 0)",
				"var revenue = bl.RevenueAccountId ?? books.RevenueAccountId!.Value;",
				"_db.Add(new HospitalCreditNoteLine { CompanyId = ctx.CompanyId, CreditNoteId = note.ID, BillLineId = bl.ID, Quantity = plan.CreditQty, UnitPrice = bl.UnitPrice, Net = net, Vat = vat, RevenueAccountId = revenue });",
				"if (net > 0) je.Add(new HospitalLedgerLine(revenue, net, 0, note.NoteNo));",
				"if (vat > 0) je.Add(new HospitalLedgerLine(books.VatAccountId!.Value, vat, 0, note.NoteNo));",
				"je.Add(new HospitalLedgerLine(books.ReceivableAccountId!.Value, 0, note.Total, note.NoteNo));",
				"await _ledger.PostAsync(ctx, nowUtc, desc, descEn, \"HospitalCreditNote\", note.ID, je, ct);",
				"if (!ok) return HospitalResult.Fail(\"The ledger refused the posting: {0}\", err ?? \"\");",
				"note.JournalEntryId = jid; record(note.Total, note);",
			}) Assert.Contains(line, rev, StringComparison.Ordinal);

			// the dental correction calls it with its own source, journal words, row fields and paid refusal - and keeps no copy
			var d = Bl("HospitalDentalCorrectionService.cs");
			Assert.Contains("var (refused, rev) = await _billing.PlanLineReversalAsync(ctx, bl, nowUtc, ct);", d, StringComparison.Ordinal);
			Assert.Contains("_billing.ReverseLineInTxAsync(ctx, rev, HospitalCreditNoteSource.DentalCorrection, row.ID, patientId, said, me, nowUtc,", d, StringComparison.Ordinal);
			Assert.Contains("no => (\"إشعار دائن \" + no + \" — تصحيح عمل أسنان على الفاتورة \" + rev.Bill.BillNo, \"Credit note \" + no + \" — dental work taken back on bill \" + rev.Bill.BillNo)", d, StringComparison.Ordinal);
			Assert.Contains("(reversed, note) => { row.Reversed = reversed; if (note != null) row.CreditNoteId = note.ID; }", d, StringComparison.Ordinal);
			Assert.Contains("if (failed != null) { await tx.RollbackAsync(); _db.ChangeTracker.Clear(); return failed; }", d, StringComparison.Ordinal);
			Assert.Contains("if (after.Totals.Due < 0) { await tx.RollbackAsync(); _db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalDentalCorrectionRules.Paid); }", d, StringComparison.Ordinal);
			Assert.DoesNotContain("new HospitalCreditNote", d, StringComparison.Ordinal);
			Assert.DoesNotContain("_ledger.PostAsync", d, StringComparison.Ordinal);
			Assert.Equal(1, Regex.Matches(b, @"string Next\(IEnumerable<string> issued\)").Count);
		}

		// ---------------- the screens ----------------

		[Fact]
		public void Every_place_cancels_through_one_partial()
		{
			var p = View("_OrderCancel.cshtml");
			Assert.Contains("cbPrompt(ask.ask, { kind: 'danger', textarea: true, placeholder: W.why, failed: W.failed, save: function (reason) {", p, StringComparison.Ordinal);
			Assert.Contains("if (!ask.ok) { red(b, ask); return; }", p, StringComparison.Ordinal);
			Assert.Contains("new CustomEvent('cb:order-cancelled'", p, StringComparison.Ordinal);
			foreach (var v in new[] { "Consult.cshtml", "Lab.cshtml", "Radiology.cshtml", "Nursing.cshtml" })
			{
				var t = View(v);
				Assert.Contains("<partial name=\"_OrderCancel\" />", t, StringComparison.Ordinal);
				Assert.Contains("data-order-cancel-url=", t, StringComparison.Ordinal);
				Assert.Contains("cb:order-cancelled", t, StringComparison.Ordinal);
			}
			Assert.DoesNotContain("data-diag-cancel", View("Nursing.cshtml"), StringComparison.Ordinal);
			Assert.Contains("canCancel && r.Status == HospitalLabStatus.Ordered", View("Lab.cshtml"), StringComparison.Ordinal);
			Assert.Contains("canCancel && r.Status == HospitalRadStatus.Scheduled", View("Radiology.cshtml"), StringComparison.Ordinal);
			// the note lists a cancelled line apart, so it is never sent again with the note's orders
			Assert.Contains(".Where(o => o.CancelledAt == null).Select(o => new { id = o.ServiceId, oid = o.ID,", View("Consult.cshtml"), StringComparison.Ordinal);
		}

		[Fact]
		public void The_setting_has_its_card_and_its_red_line()
		{
			var v = View("BillingSettings.cshtml");
			Assert.Contains("<select name=\"orderCancelBy\"", v, StringComparison.Ordinal);
			Assert.Contains("<option value=\"\" selected=\"@(Model.OrderCancelBy == null)\">", v, StringComparison.Ordinal);
			Assert.Contains("'Choose who may cancel a test or a scan': 'orderCancelBy'", v, StringComparison.Ordinal);
			Assert.Contains("orderCancelBy: form.elements.orderCancelBy.value || null", v, StringComparison.Ordinal);
			Assert.DoesNotContain("ki-cross", v, StringComparison.Ordinal);
			var s = Bl("HospitalBillingService.cs");
			Assert.Contains("HospitalOrderCancelRules.SettingRefusal(input.OrderCancelBy)", s, StringComparison.Ordinal);
			Assert.Contains("row.OrderCancelBy = input.OrderCancelBy;", s, StringComparison.Ordinal);
		}

		// ---------------- the slice ----------------

		[Fact]
		public void The_order_lines_and_the_setting_are_read_in_the_types_the_slices_create()
		{
			var model = HospitalSliceParity.Model(HospitalBillingModel.Configure);
			HospitalSliceParity.ColumnsMatch(model, HospitalSliceParity.Slice("hospital_h6_billing.sql") + Environment.NewLine + HospitalSliceParity.Slice("hospital_er_order_priority.sql") + Environment.NewLine + Sql,
				typeof(HospitalEncounterOrder), "HospitalEncounterOrders");
			var et = model.FindEntityType(typeof(HospitalEncounterOrder))!;
			Assert.Equal(300, et.FindProperty(nameof(HospitalEncounterOrder.CancelReason))!.GetMaxLength());
			Assert.Equal(typeof(int?), et.FindProperty(nameof(HospitalEncounterOrder.BillLineId))!.ClrType);
			Assert.Empty(et.GetForeignKeys().Where(k => k.Properties.Any(p => p.Name == nameof(HospitalEncounterOrder.BillLineId))));
			var by = model.FindEntityType(typeof(HospitalBillingSettings))!.FindProperty(nameof(HospitalBillingSettings.OrderCancelBy))!;
			Assert.Equal((typeof(string), true, (int?)10), (by.ClrType, by.IsNullable, by.GetMaxLength()));
			Assert.Contains("ADD OrderCancelBy nvarchar(10) NULL", Sql, StringComparison.Ordinal);
		}

		[Fact]
		public void The_slice_checks_what_it_writes_and_is_registered()
		{
			Assert.Contains("CHECK ((CancelledAt IS NULL AND CancelledByEmployeeId IS NULL AND CancelReason IS NULL) OR (CancelledAt IS NOT NULL AND CancelledByEmployeeId IS NOT NULL AND CancelReason IS NOT NULL))", Sql, StringComparison.Ordinal);
			Assert.Contains("CHECK (OrderCancelBy IS NULL OR OrderCancelBy IN (N''Doctors'', N''Clinical''))", Sql, StringComparison.Ordinal);
			Assert.Contains("THROW 53697,", Sql, StringComparison.Ordinal);
			Assert.Contains("THROW 53698, 'hospital_order_cancel.sql did not read back as written.'", Sql, StringComparison.Ordinal);
			Assert.DoesNotContain("REFERENCES", Sql, StringComparison.Ordinal);
			Assert.DoesNotContain("CREATE TRIGGER", Sql, StringComparison.OrdinalIgnoreCase);
			Assert.True(Sql.All(ch => ch < 128) && !Sql.Contains('\r'), "the slice is ASCII and LF");
			var reg = Read("governance", "registry", "sql-slices.json").Replace("\r\n", "\n");
			Assert.Contains("\"sliceId\": \"SQL-179\",\n      \"slice\": \"hospital_order_cancel.sql\"", reg, StringComparison.Ordinal);
		}

		[Theory]
		[InlineData("HospitalResources.resx")]
		[InlineData("HospitalResources.ar.resx")]
		[InlineData("HospitalResources.en.resx")]
		[InlineData("HospitalResources.fr.resx")]
		public void The_new_sentences_exist_in_every_language(string file)
		{
			var names = Regex.Matches(Read("CrossBuy", "Resources", file), "<data name=\"([^\"]*)\"").Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value)).ToHashSet(StringComparer.Ordinal);
			foreach (var k in new[] { HospitalOrderCancelRules.OrdererOnly, HospitalOrderCancelRules.DoctorsOnly, HospitalOrderCancelRules.DoctorOrNurse, HospitalOrderCancelRules.SettingRange,
				HospitalOrderCancelRules.NotTest, HospitalOrderCancelRules.NotSent, HospitalOrderCancelRules.NoCharge, HospitalOrderCancelRules.Paid, HospitalOrderCancelRules.Reason,
				HospitalOrderCancelRules.Already, HospitalOrderCancelRules.Started, HospitalInpatientOrderRules.MachineReported,
				"Cancel the order", "Cancelled", "the laboratory worklist", "the radiology worklist",
				"Cancel {0} for {1}? It leaves {2}.", "Cancel {0} for {1}? It leaves {2}, and its charge of {3} leaves bill {4}.", "Cancel {0} for {1}? It leaves {2}; bill {4} is closed, so a credit note of {3} is issued.",
				"Cancelling tests and scans", "Who may cancel a test or a scan", "Only the doctor who ordered it", "Any doctor", "Doctors and nurses" })
				Assert.True(names.Contains(k), file + " misses: " + k);
		}
	}
}
