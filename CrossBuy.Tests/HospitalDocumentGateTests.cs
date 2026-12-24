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

		private const string Gate = "HospitalDocumentGate.OpensAsync(";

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
