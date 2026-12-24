using System.Text.RegularExpressions;
using CrossBuy.BL.Reporting;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL — the restricted-file gate on every paper (no database). /Reports/Viewer printed any hospital document of a
	// restricted patient by id; the file screen was gated, the paper was not. Every hospital report source now asks
	// HospitalDocumentGate for its patient before it builds the header. This class enumerates EVERY hospital source —
	// by reflection and by the registration file, so a new one cannot slip past — and pins that each one calls the gate,
	// or is a named exception with its reason.
	// ==========================================================================================
	public class HospitalDocumentGateTests
	{
		/// Not one patient's paper, so not one file's gate: the ward's downtime sheet (every patient on the ward, printed
		/// so care goes on when the system is down) and the management registers (counts and lists for the managers,
		/// under their own reporting permission).
		private static readonly Dictionary<Type, string> NotOnePatientsPaper = new()
		{
			[typeof(HospitalWardDowntimeSource)] = "the ward's downtime sheet: every patient on the ward, for care during an outage",
		};
		private static bool IsRegister(Type t) => typeof(HospitalRegisterSource).IsAssignableFrom(t);

		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			Assert.NotNull(d);
			return d!.FullName;
		}

		private static IReadOnlyList<Type> HospitalSources() => typeof(IReportDataSource).Assembly.GetTypes()
			.Where(t => typeof(IReportDataSource).IsAssignableFrom(t) && !t.IsAbstract && t.IsClass && t.Name.StartsWith("Hospital", StringComparison.Ordinal))
			.OrderBy(t => t.Name).ToList();

		/// The text of one class: from its declaration to the next top-level type declaration of the folder's files.
		private static readonly Lazy<Dictionary<string, string>> Bodies = new(() =>
		{
			var map = new Dictionary<string, string>(StringComparer.Ordinal);
			var decl = new Regex(@"^\s*(?:public|internal)\s+(?:sealed\s+|abstract\s+|static\s+)*(?:class|record)\s+(\w+)", RegexOptions.Multiline);
			foreach (var f in Directory.GetFiles(Path.Combine(Root(), "CrossBuy", "BL", "Reporting"), "Hospital*.cs"))
			{
				var text = File.ReadAllText(f);
				var ms = decl.Matches(text);
				for (int i = 0; i < ms.Count; i++)
				{
					int end = i + 1 < ms.Count ? ms[i + 1].Index : text.Length;
					map[ms[i].Groups[1].Value] = text[ms[i].Index..end];
				}
			}
			return map;
		});

		// The paper's question (sg24): RefusalAsync asks OpensAsync, logs a refusal and hands back the reader's words.
		private const string Gate = "HospitalDocumentGate.RefusalAsync(";

		/// Does this class ask the gate — itself, through its base class, or through a shared loader that does.
		private static bool Gated(Type t)
		{
			var bodies = Bodies.Value;
			var helpers = bodies.Where(kv => kv.Value.Contains(Gate, StringComparison.Ordinal) && !kv.Value.Contains(": IReportDataSource", StringComparison.Ordinal))
				.Select(kv => kv.Key + ".").ToList();
			for (var c = t; c != null && c != typeof(object); c = c.BaseType)
			{
				if (!bodies.TryGetValue(c.Name, out var body)) continue;
				if (body.Contains(Gate, StringComparison.Ordinal) || helpers.Any(h => body.Contains(h, StringComparison.Ordinal))) return true;
			}
			return false;
		}

		[Fact]
		public void Every_registered_hospital_source_is_one_this_test_sees()
		{
			var reg = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "BL", "Reporting", "ReportingRegistration.cs"));
			var registered = Regex.Matches(reg, @"AddScoped<IReportDataSource,\s*(Hospital\w+)>").Select(m => m.Groups[1].Value).ToHashSet();
			var seen = HospitalSources().Select(t => t.Name).ToHashSet();
			Assert.Empty(registered.Except(seen));
			Assert.Empty(seen.Except(registered));   // a hospital source nobody registered is dead code or a forgotten line
			Assert.True(seen.Count >= 48, $"only {seen.Count} hospital sources found");
		}

		[Fact]
		public void Every_hospital_paper_asks_the_restricted_file_gate()
		{
			var missing = HospitalSources().Where(t => !IsRegister(t) && !NotOnePatientsPaper.ContainsKey(t) && !Gated(t)).Select(t => t.Name).ToList();
			Assert.True(missing.Count == 0, "no restricted-file gate in: " + string.Join(", ", missing));
		}

		[Fact]
		public void The_gate_comes_before_the_header_in_each_source_that_builds_one()
		{
			foreach (var (name, body) in Bodies.Value)
			{
				int header = body.IndexOf("HospitalDocumentRows.HeaderAsync(", StringComparison.Ordinal);
				if (header < 0 || name == "HospitalDocumentRows") continue;
				int gate = body.IndexOf(Gate, StringComparison.Ordinal);
				Assert.True(gate >= 0 && gate < header, $"{name}: the gate must come before the header is built");
			}
		}

		[Fact]
		public void The_exceptions_are_not_one_patients_paper()
		{
			// a register or the downtime sheet that started asking for one patient's id would be a paper, and gated
			foreach (var t in HospitalSources().Where(t => IsRegister(t) || NotOnePatientsPaper.ContainsKey(t)))
			{
				var body = Bodies.Value[t.Name];
				Assert.DoesNotContain("GetInt(\"PatientId\")", body);
				Assert.DoesNotContain("HospitalDocumentRows.HeaderAsync(", body);
			}
		}

		[Fact]
		public void The_registers_and_the_downtime_sheet_print_a_restricted_file_by_its_number_only()
		{
			var bodies = Bodies.Value;
			var reg = bodies["HospitalRegisterSource"];
			Assert.Contains("HospitalDocumentGate.HiddenAsync(Services, Db, ctx, ct)", reg);
			Assert.Contains("hidden.Contains(p.ID) ? Masked(arabic) : P(arabic, p.Name, p.NameEn)", reg);
			// a register reads its patients through PatientsAsync, or masks the join it reads itself
			int own = 0;
			foreach (var t in HospitalSources().Where(IsRegister))
			{
				var b = bodies[t.Name];
				Assert.DoesNotContain("PatientsAsync(c,", b);
				if (!Regex.IsMatch(b, @"\.HospitalPatients\b")) continue;
				own++;
				Assert.Contains("await HiddenAsync(ctx, ct)", b);
			}
			Assert.True(own >= 1, "the census's own join was not found: the scan is broken");
			Assert.Contains("HospitalDocumentGate.HiddenAsync(_services, _db, ctx, ct)", bodies["HospitalWardDowntimeSource"]);
			Assert.Contains("[\"PatientName\"] = hidden.Contains(h.p.ID) ?", bodies["HospitalWardDowntimeSource"]);
			// the caller's own mask when the access service is there; every live restriction hidden when it is not
			var g = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "BL", "Reporting", "HospitalDocumentGate.cs"));
			Assert.Contains("if (access != null) return (await HospitalNameMask.ForAsync(db, access, ctx, ct)).Hidden.ToHashSet();", g);
			Assert.Contains("r.CompanyId == ctx.CompanyId && r.LiftedAt == null).Select(r => r.PatientId)", g);
			// the dashboard reads the registers with the request's services, so it gets the reader's own mask
			var dash = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Controllers", "HospitalController.Dashboard.cs"));
			Assert.DoesNotMatch(new Regex(@"new Hospital\w+Source\(_db\)"), dash);
		}

		/// sg24: no paper asks the bare gate any more - a bare "no" was a silent empty paper and an unlogged refusal.
		[Fact]
		public void No_paper_asks_the_bare_gate()
		{
			var bare = Directory.GetFiles(Path.Combine(Root(), "CrossBuy", "BL", "Reporting"), "Hospital*.cs")
				.Where(f => Path.GetFileName(f) != "HospitalDocumentGate.cs" && File.ReadAllText(f).Contains("HospitalDocumentGate.OpensAsync(", StringComparison.Ordinal))
				.Select(Path.GetFileName).ToList();
			Assert.True(bare.Count == 0, "a paper asks the bare gate (no log, no notice): " + string.Join(", ", bare));
		}

		/// sg24: every refusal a paper receives is handed on as the data set's notice - none is dropped on the way out.
		[Fact]
		public void Every_refused_paper_carries_the_notice()
		{
			var binding = new Regex(@"is \{ \} refused\)|var \(paper, refused\)|var refused =");
			int papers = 0;
			foreach (var (name, body) in Bodies.Value)
			{
				if (name is "HospitalVisitPaper" or "HospitalDocumentGate") continue;
				int bound = binding.Matches(body).Count, carried = Regex.Matches(body, @"\.Build\(totalRowCount: 0, notice: refused\)").Count;
				Assert.True(bound == carried, $"{name}: {bound} refusal(s) received, {carried} carried as the notice");
				if (body.Contains(Gate, StringComparison.Ordinal) || body.Contains("HospitalVisitPaper.LoadAsync(", StringComparison.Ordinal))
				{
					Assert.True(bound > 0, $"{name}: asks the gate but never receives its refusal");
					papers++;
				}
			}
			Assert.True(papers >= 20, $"only {papers} papers found - the scan lost its way");
		}

		/// sg24: a refused paper is a refused open - the same trail line as the screens' guard, its screen the report - and
		/// its words come from the hospital's resources in the reader's language.
		[Fact]
		public void A_refused_paper_is_logged_and_says_why_in_the_readers_language()
		{
			var g = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "BL", "Reporting", "HospitalDocumentGate.cs"));
			int asks = g.IndexOf("if (await OpensAsync(services, db, ctx, patientId, ct)) return null;", StringComparison.Ordinal),
				logs = g.IndexOf("await HospitalAccessTrail.RefusedAsync(db, ctx.CompanyId, ctx.EmployeeId, patientId, PaperKind, patientId, query.Definition?.Code,", StringComparison.Ordinal),
				says = g.IndexOf("return Notice(query.Culture);", StringComparison.Ordinal);
			Assert.True(asks > 0 && logs > asks && says > logs, "ask the gate, then log the refusal, then say it");
			Assert.Equal("لا يمكنك فتح هذا الملف", HospitalDocumentGate.Notice(new System.Globalization.CultureInfo("ar")));
			Assert.Equal("You may not open this file", HospitalDocumentGate.Notice(new System.Globalization.CultureInfo("en")));
			Assert.Equal("Vous ne pouvez pas ouvrir ce dossier", HospitalDocumentGate.Notice(new System.Globalization.CultureInfo("fr")));
			foreach (var f in new[] { "", ".ar", ".en", ".fr" })
				Assert.Single(Regex.Matches(File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Resources", "HospitalResources" + f + ".resx")), "name=\"paper:refused\"", RegexOptions.IgnoreCase));
		}

		[Fact]
		public void The_gate_fails_closed()
		{
			var g = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "BL", "Reporting", "HospitalDocumentGate.cs"));
			Assert.Contains("if (ctx.CompanyId <= 0 || patientId <= 0) return false;", g);
			Assert.Contains("if (access == null) return !await RestrictedAsync(", g);   // nobody to ask: only an unrestricted file opens
			Assert.Contains("HospitalFileAccess.Allows(", g);
			Assert.DoesNotContain("IgnoreQueryFilters", g);
		}
	}
}
