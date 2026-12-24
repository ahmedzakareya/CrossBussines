using System.Reflection;
using System.Text.RegularExpressions;
using CrossBuy.BL.Hospital;
using CrossBuy.Controllers;
using CrossBuy.Hubs;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Authorization;
using Xunit;

namespace CrossBuy.Tests
{
	// The restricted-file inventory's check (2026-12-24): an external consultant opens ONLY the patient of a grant shared
	// with them that is still live; another id - in the address, or in a hub call - is the same not-found.
	// DATABASE-FREE: the liveness rule, the attributes by reflection, and every id's lookup read from the source.
	public class HospitalConsultPortalAccessTests
	{
		static readonly DateTime Now = new(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);
		static HospitalConsultGrant G(DateTime from, DateTime to, DateTime? revoked = null) => new() { ValidFrom = from, ValidTo = to, RevokedAt = revoked };

		[Fact]
		public void A_grant_is_live_only_inside_its_window_and_unrevoked()
		{
			Assert.True(HospitalConsultRules.Live(G(Now.AddHours(-1), Now.AddHours(1)), Now));
			Assert.False(HospitalConsultRules.Live(G(Now.AddHours(1), Now.AddHours(2)), Now));        // not yet
			Assert.False(HospitalConsultRules.Live(G(Now.AddHours(-2), Now), Now));                    // ends at ValidTo, exclusive
			Assert.False(HospitalConsultRules.Live(G(Now.AddHours(-1), Now.AddHours(1), Now.AddMinutes(-5)), Now));   // revoked
		}

		[Fact]
		public void The_portal_is_the_portal_lane_and_the_call_hub_is_staff_only()
		{
			Assert.NotNull(typeof(ConsultPortalController).GetCustomAttribute<PortalAuthorizeAttribute>());
			var hub = typeof(HospitalCallHub).GetCustomAttribute<AuthorizeAttribute>()!;
			var schemes = (hub.AuthenticationSchemes ?? "").Split(',', StringSplitOptions.TrimEntries);
			Assert.Contains("Identity.Application", schemes);
			Assert.DoesNotContain(PortalAuthenticationDefaults.AuthenticationScheme, schemes);   // a consultant's portal cookie never reaches the hub
		}

		static string Src(string p)
		{
			for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
				if (File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) return File.ReadAllText(Path.Combine(d.FullName, p));
			throw new InvalidOperationException("repo root not found");
		}

		static string Action(string src, string signature)
		{
			int a = src.IndexOf(signature, StringComparison.Ordinal);
			Assert.True(a >= 0, signature);
			int b = src.IndexOf("\n\t\t}\n", a, StringComparison.Ordinal);
			return src[a..b].Replace("\r", "");
		}

		[Fact]
		public void Every_id_in_the_portal_is_resolved_through_a_grant_of_theirs_and_is_a_404_otherwise()
		{
			var c = Src("CrossBuy/Controllers/ConsultPortalController.cs").Replace("\r", "");
			// the patient's record, its opinion and its photo: the id is a grant id, looked up as theirs and live
			Assert.Contains("var rec = await Svc.RecordAsync(me, id, Ip, DateTime.UtcNow, ct);\n\t\t\tif (rec == null) return NotFound();", Action(c, "public async Task<IActionResult> Patient(int id,"));
			Assert.Contains("r.Error == \"not_found\" ? NotFound(", Action(c, "public async Task<IActionResult> Opinion(int id,"));
			Assert.Contains("if (pid == null) return NotFound();", Action(c, "public async Task<IActionResult> Photo(int id,"));
			// the exam page names the patient: an ended or revoked access is the same 404
			Assert.Contains("if (room == null || !HospitalConsultRules.Live(room.Grant, now)) return NotFound();", Action(c, "public async Task<IActionResult> Exam(int id,"));
			// every other exam address takes the session through ConsultantRoomAsync and answers 404 without it
			foreach (var sig in new[] { "ExamSignal(int id,", "ExamPoll(int id,", "ExamFeed(int id,", "ExamSnapshot(int id,", "ExamEcg(int id,", "ExamHolter(int id,", "ExamWave(int id," })
			{
				var body = Action(c, "public async Task<IActionResult> " + sig);
				Assert.Contains("await Exams.ConsultantRoomAsync(me, id, ct);", body);
				Assert.Matches(@"if \(room == null[^\n]*\) return NotFound", body);   // one line: Live(...) has its own brackets
			}
			// and the record's parts are only while the access is live
			foreach (var sig in new[] { "ExamFeed(int id,", "ExamSnapshot(int id,", "ExamEcg(int id,", "ExamHolter(int id," })
				Assert.Contains("!HospitalConsultRules.Live(room.Grant, DateTime.UtcNow)", Action(c, "public async Task<IActionResult> " + sig));
			// no action reads a patient id from the request: every {id} is a grant or a session, and only those above take one
			Assert.Equal(11, Regex.Matches(c, @"\[Http(Get|Post)\(""(Patient|Exam)/\{id:int\}").Count);
		}

		[Fact]
		public void The_lookups_behind_them_are_this_consultants_and_their_company()
		{
			var svc = Src("CrossBuy/BL/Hospital/HospitalExternalConsultService.cs").Replace("\r", "");
			var rec = Action(svc, "public async Task<HospitalConsultRecord?> RecordAsync(");
			Assert.Contains("Grants(me.CompanyId).AsNoTracking().FirstOrDefaultAsync(x => x.ID == grantId && x.ConsultantId == me.ID, ct);", rec);
			Assert.Contains("if (g == null || !HospitalConsultRules.Live(g, nowUtc)) return null;", rec);
			Assert.Contains("g.ID == grantId && g.ConsultantId == me.ID && g.RevokedAt == null && g.ValidFrom <= nowUtc && g.ValidTo > nowUtc",
				svc[svc.IndexOf("public async Task<int?> LivePatientOfAsync(", StringComparison.Ordinal)..]);
			Assert.Contains("private IQueryable<HospitalConsultGrant> Grants(int co) => _db.Set<HospitalConsultGrant>().Where(x => x.CompanyId == co);", svc);
			var rooms = Src("CrossBuy/BL/Hospital/HospitalConsultSessionService.cs").Replace("\r", "");
			Assert.Contains("return room != null && room.Grant.ConsultantId == me.ID ? room : null;", rooms);
		}

		[Fact]
		public void The_call_hub_needs_an_employee_and_drops_a_patient_of_another_company()
		{
			var hub = Src("CrossBuy/Hubs/HospitalCallHub.cs").Replace("\r", "");
			var me = Action(hub, "private async Task<(int Emp, int Company)?> MeAsync()");
			Assert.Contains("var row = await _employees.GetEmployeeByUserIdAsync(uid);\n\t\t\tif (row == null) return null;", me);   // a consultant is not an employee
			Assert.Contains("if (patientId is int pid && !await _db.HospitalPatients.AnyAsync(p => p.ID == pid && p.CompanyId == co)) patientId = null;", hub);
		}
	}
}
