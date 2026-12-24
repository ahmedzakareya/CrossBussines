using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg33 — the escalation chain an unanswered device alarm or early warning climbs (no database): with an attending
	// doctor, then the on-call doctor; with none, straight to the on-call doctor of the company's fallback department;
	// with nobody at all, nothing is claimed and the list says so in red. The attending doctor is named on the file.
	// ==========================================================================================
	public class HospitalEscalationChainTests
	{
		private static readonly DateTime T0 = new(2026, 12, 25, 8, 0, 0, DateTimeKind.Utc);

		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			Assert.NotNull(d);
			return d!.FullName;
		}
		private static string Src(string rel) => File.ReadAllText(Path.Combine(Root(), rel));

		[Fact]
		public void With_an_attending_doctor_the_attending_is_told_first_then_the_on_call_doctor()
		{
			Assert.Equal(new HospitalEscalationPlan(70, null, false), HospitalEscalationChain.Plan(true, false, 70, 90));
			Assert.Equal(new HospitalEscalationPlan(null, 90, false), HospitalEscalationChain.Plan(false, true, 70, 90));
			Assert.Equal(new HospitalEscalationPlan(70, 90, false), HospitalEscalationChain.Plan(true, true, 70, 90));
			// the attending was told: no on-call doctor on the rota is not "nobody"
			Assert.Equal(new HospitalEscalationPlan(null, null, false), HospitalEscalationChain.Plan(false, true, 70, null));
			Assert.Equal(new HospitalEscalationPlan(null, null, false), HospitalEscalationChain.Plan(false, false, 70, 90));
		}

		[Fact]
		public void With_no_attending_doctor_the_on_call_doctor_is_told_at_the_attending_step()
		{
			Assert.Equal(new HospitalEscalationPlan(null, 90, false), HospitalEscalationChain.Plan(true, false, null, 90));
			Assert.Equal(new HospitalEscalationPlan(null, 90, false), HospitalEscalationChain.Plan(false, true, null, 90));
			Assert.Equal(new HospitalEscalationPlan(null, null, false), HospitalEscalationChain.Plan(false, false, null, 90));
		}

		[Fact]
		public void With_nobody_at_all_nothing_is_claimed_and_the_row_is_red()
		{
			Assert.Equal(new HospitalEscalationPlan(null, null, true), HospitalEscalationChain.Plan(true, false, null, null));
			Assert.Equal(new HospitalEscalationPlan(null, null, true), HospitalEscalationChain.Plan(false, true, null, null));

			var a = new HospitalEwsAlert { RaisedAt = T0, ResponseDueAt = T0.AddMinutes(15) };
			Assert.False(HospitalEwsRules.NobodyToTell(a, T0.AddMinutes(14), true));    // not due yet
			Assert.True(HospitalEwsRules.NobodyToTell(a, T0.AddMinutes(15), true));     // due, and no step was claimed
			Assert.False(HospitalEwsRules.NobodyToTell(a, T0.AddMinutes(15), false));   // tracking off: nothing is sent by design
			a.OnCallAt = T0.AddMinutes(15); a.OnCallEmployeeId = 90; a.EscalatedAt = T0.AddMinutes(15);
			Assert.False(HospitalEwsRules.NobodyToTell(a, T0.AddMinutes(20), true));
			Assert.True(HospitalEwsRules.WentStraightToOnCall(a));                       // no attending: EscalatedTo stays empty
			a.EscalatedToEmployeeId = 70;
			Assert.False(HospitalEwsRules.WentStraightToOnCall(a));
			var answered = new HospitalEwsAlert { RaisedAt = T0, ResponseDueAt = T0, AnsweredAt = T0 };
			Assert.False(HospitalEwsRules.NobodyToTell(answered, T0.AddHours(1), true));
		}

		[Fact]
		public void A_step_that_found_no_one_waits_aside_until_something_changes_or_the_retry_time_passes()
		{
			// what counts as waiting: nobody at all, or an on-call step with no one on the rota
			Assert.True(HospitalEscalationChain.Waits(new(null, null, true), false));
			Assert.True(HospitalEscalationChain.Waits(new(null, null, false), true));
			Assert.False(HospitalEscalationChain.Waits(new(70, null, false), false));   // the attending was told, on-call not due yet
			Assert.False(HospitalEscalationChain.Waits(new(null, 90, false), true));

			var b = new HospitalEscalationBackoff();   // its own instance: the shared one is the app's
			b.Waiting("ews", 1, 3, T0); b.Waiting("ews", 1, 4, T0); b.Waiting("alarm", 1, 3, T0); b.Waiting("ews", 2, 5, T0);
			Assert.Equal(new[] { 3, 4 }, b.SetAside("ews", 1, T0.AddMinutes(1)).OrderBy(x => x));   // per kind and company
			Assert.Equal(new[] { 3 }, b.SetAside("alarm", 1, T0.AddMinutes(1)));
			b.Done("ews", 1, 4);   // told someone: back in the sweep
			Assert.Equal(new[] { 3 }, b.SetAside("ews", 1, T0.AddMinutes(2)));
			// the retry time: a shift may simply have started
			Assert.Empty(b.SetAside("ews", 1, T0.AddMinutes(HospitalEscalationBackoff.RetryMinutes)));
			// a change (attending named, fallback or rota saved) releases everything at once
			b.Waiting("alarm", 1, 3, T0.AddMinutes(5)); b.Waiting("ews", 2, 5, T0.AddMinutes(5));
			b.Changed();
			Assert.Empty(b.SetAside("alarm", 1, T0.AddMinutes(6)));
			Assert.Empty(b.SetAside("ews", 2, T0.AddMinutes(6)));
		}

		[Fact]
		public void The_sweeps_take_the_oldest_first_leave_the_set_aside_out_and_every_change_releases_them()
		{
			var alarms = Src("CrossBuy/BL/Hospital/HospitalDeviceAlarms.cs");
			Assert.Contains("&& !aside.Contains(a.ID)).OrderBy(a => a.ReceivedAt).ThenBy(a => a.ID).Take(50)", alarms);
			Assert.Contains("if (HospitalEscalationChain.Waits(plan, ocDue)) HospitalEscalationBackoff.Shared.Waiting(\"alarm\", ctx.CompanyId, a.ID, nowUtc);", alarms);
			var ews = Src("CrossBuy/BL/Hospital/HospitalEwsResponse.cs");
			Assert.Contains("&& !aside.Contains(a.ID))", ews);
			Assert.Contains(".OrderBy(a => a.ResponseDueAt).ThenBy(a => a.ID).Take(50)", ews);
			Assert.Contains("if (HospitalEscalationChain.Waits(plan, ocDue)) HospitalEscalationBackoff.Shared.Waiting(BackoffKind, ctx.CompanyId, a.ID, nowUtc);", ews);
			Assert.Contains("HospitalEscalationBackoff.Shared.Changed();", ews);   // the fallback department saved
			Assert.Contains("HospitalEscalationBackoff.Shared.Changed();", Src("CrossBuy/BL/Hospital/HospitalAdmissionService.cs"));   // an attending named
			var rota = Src("CrossBuy/BL/Hospital/HospitalOnCallService.cs");
			Assert.Equal(2, rota.Split("HospitalEscalationBackoff.Shared.Changed();").Length - 1);   // a shift planned or cancelled
		}

		[Fact]
		public void Both_sweeps_claim_the_on_call_step_so_a_skipped_attending_step_is_closed_too()
		{
			const string Close = ".SetProperty(x => x.EscalatedAt, x => x.EscalatedAt ?? nowUtc)";
			foreach (var f in new[] { "CrossBuy/BL/Hospital/HospitalDeviceAlarms.cs", "CrossBuy/BL/Hospital/HospitalEwsResponse.cs" })
			{
				var s = Src(f);
				Assert.Contains("HospitalEscalationChain.Plan(attDue, ocDue, adm.AttendingEmployeeId, onCall)", s);
				Assert.Contains(Close, s);
				Assert.Contains("if (plan.TellAttending is int doc", s);
				Assert.Contains("if (plan.TellOnCall is int oc", s);
			}
			// the fallback department is read where the on-call doctor is found, and a missing slice reads as none
			var chain = Src("CrossBuy/BL/Hospital/HospitalEwsResponse.cs");
			Assert.Contains("dept ??= await FallbackDepartmentAsync(db, companyId, ct);", chain);
			Assert.Contains("catch (Microsoft.Data.SqlClient.SqlException e) when (e.Number is 207 or 208) { return null; }", chain);
		}

		[Fact]
		public void The_attending_doctor_is_named_on_the_file_behind_the_same_guard_as_the_transfer()
		{
			var c = Src("CrossBuy/Controllers/HospitalController.Admissions.cs");
			int at = c.IndexOf("[HttpPost(\"Admissions/{id:int}/Attending\")", StringComparison.Ordinal);
			Assert.True(at > 0);
			Assert.Contains("HospitalPerm(HospitalActions.Admit)", c.Substring(at, 140));
			Assert.Contains("[HospitalRecord(HospitalRecordKind.Admission, \"id\")]", c.Substring(at, 260));
			var view = Src("CrossBuy/Views/Hospital/Patient.cshtml");
			Assert.Contains("@if (canAdmit) {<button type=\"button\" class=\"btn btn-icon btn-sm btn-active-light-primary w-25px h-25px ms-1\" data-attending-me=", view);
			Assert.Contains("red(@Json.Serialize(T[HospitalAdmissionService.ChooseAttending].Value))", view);
			Assert.Contains("T[\"Make {1} the attending doctor of {0}?\"]", view);
			var svc = Src("CrossBuy/BL/Hospital/HospitalAdmissionService.cs");
			Assert.Contains("p.CompanyId == ctx.CompanyId && p.ID == pid && p.IsActive && p.EmployeeId != null", svc);
			// the fallback setting is managers' and refuses a department of another company or a closed one
			var e = Src("CrossBuy/Controllers/HospitalController.EwsAlerts.cs");
			Assert.Contains("[HttpPost(\"Wards/EarlyWarning/Escalation\"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]", e);
			Assert.Contains("x.CompanyId == ctx.CompanyId && x.ID == d && x.IsActive", Src("CrossBuy/BL/Hospital/HospitalEwsResponse.cs"));
		}
	}
}
