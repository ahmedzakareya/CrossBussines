using CrossBuy.BL.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// p124e: a device code linked to the wrong analyte files wrong results, so the laboratory can unlink it. The reason
	// is required and one append-only security-log row (ControlChangeAudit) says who, when, which code from which
	// analyte and why, in the same save; results already filed stay. A code is never moved to another analyte in place:
	// it is unlinked first, so every change of a link leaves its trail.
	// ==========================================================================================
	public class HospitalDeviceMapUnlinkTests
	{
		private static string Root()
		{
			for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
				if (Directory.Exists(Path.Combine(d.FullName, "CrossBuy", "deploy", "sql"))) return d.FullName;
			throw new InvalidOperationException("the repository root was not found");
		}
		private static string Src(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root(), "CrossBuy" }.Concat(p).ToArray())).Replace("\r\n", "\n");
		private static string Body(string src, string head)
		{
			int a = src.IndexOf(head, StringComparison.Ordinal);
			Assert.True(a > 0, head);
			return src[a..src.IndexOf("\n\t\t}\n", a, StringComparison.Ordinal)];
		}
		private static int At(string s, string what) { int i = s.IndexOf(what, StringComparison.Ordinal); Assert.True(i >= 0, what); return i; }

		[Fact]
		public void Unlinking_checks_the_right_and_the_company_then_the_reason_and_writes_the_trail_in_the_same_save()
		{
			var b = Body(Src("BL", "Hospital", "HospitalLabDeviceService.cs"), "public async Task<HospitalResult> UnlinkAsync(");
			int right = At(b, "if (!await _access.CanAsync(ctx, HospitalActions.Lab, null, ct)) return HospitalResult.Fail(\"forbidden\");");
			int found = At(b, "var m = await Maps(ctx).FirstOrDefaultAsync(x => x.ID == mapId, ct);");
			int reason = At(b, "if (CrossBuy.BL.Platform.ControlChangeAudit.ReasonRefusal(reason) != null) return HospitalResult.FailAt(\"reason\", UnlinkReason);");
			int remove = At(b, "_db.Remove(m);");
			int log = At(b, "_db.SecurityAuditLog.Add(CrossBuy.BL.Platform.ControlChangeAudit.Entry(ctx.CompanyId, UnlinkScope, ctx.EmployeeId, null,");
			int save = At(b, "await _db.SaveChangesAsync(ct);");
			Assert.True(right < found && found < reason && reason < remove && remove < log && log < save);
			Assert.Equal(1, b.Split("SaveChangesAsync").Length - 1);   // the unlink and its trail stand or fall together
			Assert.Contains("private IQueryable<HospitalDeviceCodeMap> Maps(BusinessContext ctx) => _db.Set<HospitalDeviceCodeMap>().Where(x => x.CompanyId == ctx.CompanyId);", Src("BL", "Hospital", "HospitalLabDeviceService.cs"), StringComparison.Ordinal);
			Assert.True(HospitalLabDeviceService.UnlinkScope.Length <= 40);   // SecurityAuditLog.Scope is clipped at 40
		}

		[Fact]
		public void A_linked_code_is_never_moved_to_another_analyte_in_place()
		{
			var b = Body(Src("BL", "Hospital", "HospitalLabDeviceService.cs"), "public async Task<HospitalResult> MapAsync(");
			int refuse = At(b, "if (m != null && m.AnalyteId != analyteId)");
			At(b, "return HospitalResult.Fail(MovedRefusal, code, now ?? \"?\");");
			int add = At(b, "_db.Add(m);");
			Assert.True(refuse < add);
			Assert.DoesNotContain("m.AnalyteId = analyteId;", b, StringComparison.Ordinal);
		}

		[Fact]
		public void The_screen_names_the_code_and_the_analyte_and_asks_the_reason_before_it_posts()
		{
			var ld = Src("Views", "Hospital", "LabDevices.cshtml");
			int s = At(ld, "var ul = e.target.closest('[data-map-unlink]');");
			var js = ld[s..ld.IndexOf("var lk = e.target.closest('[data-dv-link]');", s, StringComparison.Ordinal)];
			int ask = At(js, "cbPrompt(W.unlinkAsk.replace('{0}', ul.getAttribute('data-code')).replace('{1}', ul.getAttribute('data-device')).replace('{2}', ul.getAttribute('data-label'))");
			Assert.True(ask < At(js, "post("));
			At(js, "kind: 'danger'"); At(js, "save: function (why)");   // a refusal stays red in the open window
			Assert.Contains("data-map-unlink=\"@x.Id\" data-device=\"@HospitalUi.LatinDigits(x.Device)\" data-code=\"@HospitalUi.LatinDigits(x.Code)\"", ld, StringComparison.Ordinal);
			var c = Src("Controllers", "HospitalController.LabDevices.cs");
			Assert.Contains("[HttpPost(\"Lab/Devices/Map/{id:int}/Unlink\"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Lab)]", c, StringComparison.Ordinal);
		}

		[Fact]
		public void Every_new_word_is_in_the_four_resx_and_the_Arabic_wraps_codes()
		{
			string[] keys = { HospitalLabDeviceService.MovedRefusal, HospitalLabDeviceService.UnlinkReason, "Linked codes", "Codes linked: {0}", "Analyser, code or analyte", "Linked by", "Unlink", "No code linked yet.", "Why is the code unlinked?", "Unlink the code {0} on {1} from {2}? Results already filed stay as they are." };
			foreach (var suf in new[] { "", ".en", ".ar", ".fr" })
			{
				var r = Src("Resources", "HospitalResources" + suf + ".resx");
				foreach (var k in keys) Assert.Contains("<data name=\"" + k + "\" xml:space=\"preserve\">", r, StringComparison.Ordinal);
			}
			var ar = Src("Resources", "HospitalResources.ar.resx");
			Assert.Contains("الرمز \u2066{0}\u2069 مربوط بالمكوّن \u2066{1}\u2069؛ ألغِ ربطه أولًا", ar, StringComparison.Ordinal);
		}
	}
}
