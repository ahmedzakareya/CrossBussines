using CrossBuy.BL.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// p124g: an interface's display name can be changed, and only that: its code (what a device sends and a listener
	// matches), what it does and its key are never changed by a rename. The same name rule as when it is added; one
	// append-only security-log row (ControlChangeAudit) says who renamed it from what to what, in the same save. The
	// screen asks in the themed confirm, with both names, before it posts.
	// ==========================================================================================
	public class HospitalInterfaceRenameTests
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
		public void A_rename_checks_the_right_and_the_company_then_the_name_and_writes_the_trail_in_the_same_save()
		{
			var b = Body(Src("BL", "Hospital", "HospitalInterfaceService.cs"), "public async Task<HospitalResult> RenameAsync(");
			int right = At(b, "if (!await _access.CanAsync(ctx, HospitalActions.Manage, null, ct)) return HospitalResult.Fail(\"forbidden\");");
			int found = At(b, "var i = await Interfaces(ctx.CompanyId).FirstOrDefaultAsync(x => x.ID == id, ct);");
			int rule = At(b, "if (n.Length == 0 || n.Length > 100) return HospitalResult.FailAt(\"name\", \"Write the interface's name\");");
			int same = At(b, "if (n == i.Name) return HospitalResult.Success(i.ID);");
			int set = At(b, "i.Name = n;");
			int log = At(b, "_db.SecurityAuditLog.Add(CrossBuy.BL.Platform.ControlChangeAudit.Entry(ctx.CompanyId, RenameScope, ctx.EmployeeId, null,");
			At(b, "new CrossBuy.BL.Platform.ControlChangeAudit.Change(i.Code + \" name\", was, n)");
			int save = At(b, "await _db.SaveChangesAsync(ct);");
			Assert.True(right < found && found < rule && rule < same && same < set && set < log && log < save);
			Assert.Equal(1, b.Split("SaveChangesAsync").Length - 1);
			Assert.True(HospitalInterfaceService.RenameScope.Length <= 40);   // SecurityAuditLog.Scope is clipped at 40
			// the same name rule as when it is added
			Assert.Contains("if (string.IsNullOrWhiteSpace(i.Name) || i.Name.Trim().Length > 100) return \"Write the interface's name\";", Src("BL", "Hospital", "HospitalInterfaceService.cs"), StringComparison.Ordinal);
		}

		[Fact]
		public void A_rename_never_touches_the_code_the_kind_or_the_key()
		{
			var b = Body(Src("BL", "Hospital", "HospitalInterfaceService.cs"), "public async Task<HospitalResult> RenameAsync(");
			foreach (var w in new[] { "i.Code =", "i.Kind =", "i.KeyHash =", "i.KeyHint =", "i.IsActive =", "i.AnalyserDevice =" })
				Assert.DoesNotContain(w, b, StringComparison.Ordinal);
			Assert.DoesNotContain("Code", typeof(HospitalInterfaceRenameInput).GetProperties().Select(p => p.Name));
			Assert.Equal(new[] { "Name" }, typeof(HospitalInterfaceRenameInput).GetProperties().Select(p => p.Name).ToArray());
		}

		[Fact]
		public void The_rename_door_is_a_manager_post_with_the_antiforgery_token()
		{
			var c = Src("Controllers", "HospitalController.Interfaces.cs");
			int a = At(c, "[HttpPost(\"Interfaces/{id:int}/Rename\"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]");
			int m = At(c, "public async Task<IActionResult> InterfaceRename(int id, [FromBody] HospitalInterfaceRenameInput? input, CancellationToken ct = default)");
			Assert.True(a < m && c.IndexOf("[NotAPatientRecord(\"a device interface\")]", a, StringComparison.Ordinal) < m);
			At(c, "IfSvc.RenameAsync(ctx, id, input?.Name, HttpContext.Connection.RemoteIpAddress?.ToString(), ct)");
		}

		[Fact]
		public void The_screen_asks_with_both_names_in_the_themed_confirm_before_it_posts()
		{
			var v = Src("Views", "Hospital", "Interfaces.cshtml");
			At(v, "data-if-rename=\"@i.ID\" data-name=\"@i.Name\"");
			int s = At(v, "var rn = e.target.closest('[data-if-rename]');");
			string h = v[s..v.IndexOf("var pn = e.target.closest('[data-if-pname]');", s, StringComparison.Ordinal)];
			int prompt = At(h, "cbPrompt(W.renameText, { title: W.renameTitle, value: old, check:");
			// p124g2: the resx isolates both names; the script adds none (it did, and Arabic showed two pairs around each)
			int confirm = At(h, "cbConfirm(W.renameAsk.replace('{0}', function () { return old; }).replace('{1}', function () { return v; }))");
			Assert.DoesNotContain("\\u2068", h, StringComparison.Ordinal);
			int post = At(h, "post(root + '/' + rn.getAttribute('data-if-rename') + '/Rename', { name: v })");
			Assert.True(prompt < confirm && confirm < post);
			At(h, "if (!res.ok) { refuse(rn, res); return; }");
			foreach (var (f, ask) in new[] { ("HospitalResources.resx", "Rename \u2068{0}\u2069 to \u2068{1}\u2069?"), ("HospitalResources.en.resx", "Rename \u2068{0}\u2069 to \u2068{1}\u2069?"), ("HospitalResources.ar.resx", "تغيير اسم \u2068{0}\u2069 إلى \u2068{1}\u2069؟"), ("HospitalResources.fr.resx", "Renommer \u2068{0}\u2069 en \u2068{1}\u2069 ?") })
			{
				var r = Src("Resources", f);
				Assert.Contains("<data name=\"Rename {0} to {1}?\" xml:space=\"preserve\"><value>" + ask + "</value></data>", r, StringComparison.Ordinal);
				Assert.Contains("<data name=\"Rename\" xml:space=\"preserve\">", r, StringComparison.Ordinal);
				Assert.Contains("<data name=\"The interface's new name (its code does not change):\" xml:space=\"preserve\">", r, StringComparison.Ordinal);
			}
		}

		[Fact]
		public void Every_key_the_interfaces_screen_uses_is_in_all_four_resx()
		{
			// p124g2: sg86 rewrote the 4 resx from copies older than p124g and the rename keys vanished, with the screen showing
			// raw English keys in Arabic. Every literal T["…"] of Interfaces.cshtml must stay a <data> entry in each file.
			var v = Src("Views", "Hospital", "Interfaces.cshtml");
			var keys = System.Text.RegularExpressions.Regex.Matches(v, "T\\[\"((?:[^\"\\\\]|\\\\.)*)\"(?=\\]|,)").Select(m => m.Groups[1].Value.Replace("\\\"", "\"")).Distinct().ToList();
			Assert.True(keys.Count > 40, "keys found: " + keys.Count);
			Assert.Contains("Rename {0} to {1}?", keys);
			foreach (var f in new[] { "HospitalResources.resx", "HospitalResources.ar.resx", "HospitalResources.en.resx", "HospitalResources.fr.resx" })
			{
				var names = System.Xml.Linq.XDocument.Parse(Src("Resources", f)).Root!.Elements("data").Select(d => (string)d.Attribute("name")!).ToHashSet(StringComparer.Ordinal);
				Assert.Empty(keys.Where(k => !names.Contains(k)).Select(k => f + ": " + k));
			}
		}
	}
}
