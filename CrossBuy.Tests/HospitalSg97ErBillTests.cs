using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using CrossBuy.BL.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg97 — an emergency dose given before the visit note was signed was charged by BillForDispenseAsync(patient, note): no bill
	// was keyed to the note yet, so it fell back to the patient's own unkeyed bill (BILL-000112, patient 33), and the signature
	// then opened a second bill for the same visit (BILL-000113). Now one opener, HospitalBillingService.EncounterBillAsync,
	// serves the signature and the dose alike: (a) the bill keyed to the visit, while open; (b) an ER note with an active stay:
	// the stay's bill; (c) otherwise a new bill keyed to the visit. The signature charges by line (a fee or an order already on
	// the bill is not charged twice). A dose after the visit's bill was closed still goes to the patient's own open bill (H10),
	// but said aloud: the line names the visit and the nurse reads where it went.
	// ==========================================================================================
	public class HospitalSg97ErBillTests
	{
		static string Root => TestSourceRoot.Find();
		static string Src(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root, "CrossBuy" }.Concat(p).ToArray()));
		static string Billing => Src("BL", "Hospital", "HospitalBillingService.cs");
		static string Routing => Src("BL", "Hospital", "HospitalMedRoutingService.cs");
		static string Has(string s, string x) => s.Contains(x, StringComparison.Ordinal) ? x : throw new Xunit.Sdk.XunitException("missing: " + x);

		static string Body(string src, string signature)
		{
			int i = src.IndexOf(signature, StringComparison.Ordinal);
			Assert.True(i >= 0, "missing: " + signature);
			int open = src.IndexOf('{', i), depth = 0;
			for (int k = open; k < src.Length; k++)
			{
				if (src[k] == '{') depth++;
				else if (src[k] == '}' && --depth == 0) return src.Substring(open, k - open + 1);
			}
			throw new Xunit.Sdk.XunitException("unbalanced: " + signature);
		}

		[Fact]
		public void One_opener_keyed_first_then_the_stay_then_a_new_keyed_bill()
		{
			var b = Body(Billing, "public async Task<HospitalBill?> EncounterBillAsync(");
			int keyed = b.IndexOf("b.EncounterId == e.ID", StringComparison.Ordinal);
			int stay = b.IndexOf("EnsureAdmissionBillAsync", StringComparison.Ordinal);
			int made = b.IndexOf("EncounterId = e.ID, Status = HospitalBillStatus.Open", StringComparison.Ordinal);
			Assert.True(keyed >= 0 && stay > keyed && made > stay, "order: keyed, stay, new");
			// a closed bill keyed to the visit is never reopened nor doubled: it answers null
			Has(b, "return keyed.Status == HospitalBillStatus.Open ? keyed : null;");
			// the stay is the ER note's only
			Assert.True(b.IndexOf("IsErNoteAsync", StringComparison.Ordinal) < stay);
			// a race on the unique key reads the bill the other request made
			Has(b, "catch (DbUpdateException)");
		}

		[Fact]
		public void The_signature_uses_the_opener_and_charges_by_line()
		{
			var b = Body(Billing, "AddEncounterChargesAsync(");
			Has(b, "await EncounterBillAsync(ctx, e, employeeId, now, ct)");
			Assert.DoesNotContain("AnyAsync(b => b.CompanyId == ctx.CompanyId && b.EncounterId == e.ID", b);
			Assert.DoesNotContain("new HospitalBill", b);
			Has(b, "l.Source == HospitalBillLineSources.Consultation");
			Has(b, "if (fee != null && !hasFee)");
			Has(b, "if (o.BillLineId == null && services.TryGetValue(o.ServiceId, out var s))");
		}

		[Fact]
		public void The_emergency_dose_uses_the_same_opener()
		{
			// sg101 moved the charge into ChargeAsync, which both doors call: the bedside step and the chart link. sg110b: the
			// test read AdministerAsync alone and failed from then on, though the charge itself never changed.
			Has(Body(Routing, "private async Task<HospitalResult?> AdministerAsync("), "return await ChargeAsync(ctx, row, o, employeeId, nowUtc, ct);");
			Has(Routing, "if (await ChargeAsync(ctx, row, o, employeeId, nowUtc, ct) is { } refused)");
			var b = Body(Routing, "private async Task<HospitalResult?> ChargeAsync(");
			Has(b, "await _billing.EncounterBillAsync(ctx, noteRow, employeeId, nowUtc, ct)");
			// the old path charged by the note through H10, which fell back to an unkeyed bill before the signature
			Assert.DoesNotMatch(@"BillForDispenseAsync\(ctx, row\.PatientId, note,", b);
			// the H10 fallback stays only for a visit whose bill is closed, and it is said aloud
			Has(b, "BillForDispenseAsync(ctx, row.PatientId, null, employeeId, nowUtc, ct)");
			Has(b, "HospitalMedRoutingRules.NamingVisit(charge.Description, closedVisit)");
			Has(b, "HospitalMedRoutingRules.NamingVisit(charge.DescriptionEn, closedVisit)");
			Has(b, "HospitalMedRoutingRules.ClosedVisitNotice");
		}

		[Fact]
		public void The_notice_reaches_the_screen_from_both_doors()
		{
			Has(Src("BL", "Hospital", "HospitalFacilityService.cs"), "public string? Notice { get; init; }");
			Has(Src("Controllers", "HospitalController.cs"), "notice = r.Notice == null ? null : _t[r.Notice, r.NoticeArgs ?? Array.Empty<object>()].Value");
			Has(Routing, "HospitalResult.Success(id) with { Notice = said.Key, NoticeArgs = said.Args }");
			// the emergency window gives through the nursing service: it keeps the routing's answer, notice included
			Has(Src("BL", "Hospital", "HospitalNursingService.cs"), "return given with { Id = entry ?? sid };");
			// inline, beside what it concerns (house style): a line under the given dose's row once the rows are refreshed, gone at the next refresh
			var routing = Src("Views", "Hospital", "MedRouting.cshtml");
			Has(routing, "<tr data-row=\"@d.ID\">");
			Has(routing, "swap().then(function () { if (res.notice) noteUnder(document.querySelector('tr[data-row=\"' + res.id + '\"]'), res.notice); });");
			var er = Src("Views", "Hospital", "Emergency.cshtml");
			Has(er, "loadMed().then(function () { if (r && given && given.notice) noteUnder(vEl.querySelector('[data-v-med] tr[data-m-row=\"' + orderId + '\"]'), given.notice); });");
			Has(Src("Views", "Hospital", "_ErMedication.cshtml"), "<tr data-m-row=\"@o.ID\">");
			// a neutral line in the theme's info colour: not a refusal (red), not amber, not a toast
			foreach (var v in new[] { routing, er })
			{
				Has(v, "td.className = 'ps-4 pt-0 text-info fs-7 fw-semibold'; td.textContent = m;");
				Assert.DoesNotContain("toastr.info", v);
				Assert.DoesNotMatch(@"noteUnder[^\n]*text-(warning|danger)", v);
			}
		}

		[Fact]
		public void The_notice_is_translated_in_every_language()
		{
			foreach (var lang in new[] { "", ".ar", ".en", ".fr" })
			{
				var resx = Src("Resources", "HospitalResources" + lang + ".resx");
				var m = Regex.Match(resx, "<data name=\"" + Regex.Escape(HospitalMedRoutingRules.ClosedVisitNotice) + "\" xml:space=\"preserve\"><value>([^<]*)</value>");
				Assert.True(m.Success, "missing in HospitalResources" + lang);
				Assert.Equal(1, Regex.Matches(resx, Regex.Escape("name=\"" + HospitalMedRoutingRules.ClosedVisitNotice + "\"")).Count);
				Assert.True(m.Groups[1].Value.Contains("{0}", StringComparison.Ordinal) && m.Groups[1].Value.Contains("{1}", StringComparison.Ordinal));
				if (lang == ".ar") Assert.Matches(@"^[\u0600-\u06FF\s،{}01]+$", m.Groups[1].Value);
			}
		}

		[Theory]
		[InlineData("Paracetamol 500 mg — 24 tablets", "ER-000017", "Paracetamol 500 mg — 24 tablets · ER-000017")]
		[InlineData("", "ER-000001", " · ER-000001")]
		public void A_line_names_its_visit(string description, string visitNo, string expected)
		{
			Assert.Equal(expected, HospitalMedRoutingRules.NamingVisit(description, visitNo));
		}

		[Fact]
		public void A_long_description_is_cut_never_the_visit_number()
		{
			var named = HospitalMedRoutingRules.NamingVisit(new string('x', 400), "ER-000017");
			Assert.Equal(300, named.Length);
			Assert.EndsWith(" · ER-000017", named, StringComparison.Ordinal);
		}
	}
}
