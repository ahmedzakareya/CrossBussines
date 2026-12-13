using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace CrossBuy.Tests
{
	// =================================================================================================
	// "DID IT DO IT, OR DID WE STOP IT?"
	//
	// That is the only question anybody asks after a scare, and until the audit line went in, the
	// record could not answer it. An act that RAN wrote its row and said nothing about itself; an act
	// a control REFUSED said nothing either. Two opposite outcomes, one identical trace: none.
	//
	// That is worse than it sounds, because it is exactly the shape in which a control quietly stops
	// existing. Delete the budget registration, delete the authority re-derivation — the log looks the
	// same afterwards as it did before, so nothing would ever say so. A defence that leaves no trace
	// is indistinguishable from a defence that was removed.
	//
	// WHY THIS TEST READS THE SOURCE RATHER THAN RUNNING THE METHOD. What is being stated is a
	// property of EVERY path out of RunAsync, including the ones nobody has written yet. A behavioural
	// test can only visit the exits that exist today and would stay green on the day somebody adds a
	// sixth refusal and returns it directly — which is precisely the regression worth catching, since
	// the new exit would be the silent one. So the property is stated where it lives: no exit from
	// RunAsync constructs its answer and returns it without passing through the audit.
	// =================================================================================================
	public sealed class ActAuditTests
	{
		private static string RepoRoot()
		{
			var fromEnvironment = Environment.GetEnvironmentVariable("CROSSBUY_REPO_ROOT");
			if (!string.IsNullOrWhiteSpace(fromEnvironment)
				&& File.Exists(Path.Combine(fromEnvironment, "CrossBuy.sln")))
				return fromEnvironment;

			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CrossBuy.sln")))
				dir = dir.Parent;

			Assert.NotNull(dir);
			return dir!.FullName;
		}

		private static string RunAsyncBody()
		{
			var source = File.ReadAllText(Path.Combine(
				RepoRoot(), "CrossBuy", "BL", "Platform", "Ai", "PageAssistant.cs"));

			var start = source.IndexOf("public async Task<PageDone> RunAsync(", StringComparison.Ordinal);
			Assert.True(start > 0, "RunAsync was not found in PageAssistant.cs — this guard is reading the wrong file.");

			// To the end of the method, found by brace depth rather than by a marker a refactor
			// would move. A guard that cannot find its own subject must fail, not pass vacuously.
			var open = source.IndexOf('{', start);
			Assert.True(open > 0, "RunAsync has no body.");

			var depth = 0;
			for (var i = open; i < source.Length; i++)
			{
				if (source[i] == '{') depth++;
				else if (source[i] == '}' && --depth == 0)
					return source[open..(i + 1)];
			}

			Assert.Fail("RunAsync's body is unbalanced — the guard could not read it.");
			return "";
		}

		[Fact]
		public void Every_way_out_of_running_an_act_is_written_down()
		{
			var body = RunAsyncBody();

			// THE PROPERTY, STATED ON THE CONSTRUCTION RATHER THAN ON THE `return`.
			//
			// The first version of this guard looked for lines BEGINNING with `return`, and it passed
			// on a build where an exit had been deliberately un-audited to test it — because three of
			// the exits are written `if (…) return …;` on one line and the guard never looked at them.
			// It was green over the exact regression it existed to catch.
			//
			// So it now states the thing that is actually true of an audited exit: the ANSWER is built
			// inside the call that records it. A `new PageDone(` that is not an argument to Audit is an
			// answer going back to the caller with nothing written down, wherever on the line it sits.
			var unaudited = new List<string>();
			for (var i = body.IndexOf("new PageDone(", StringComparison.Ordinal); i >= 0;
				i = body.IndexOf("new PageDone(", i + 1, StringComparison.Ordinal))
			{
				var lineStart = body.LastIndexOf('\n', i) + 1;
				var lineEnd = body.IndexOf('\n', i);
				var line = body[lineStart..(lineEnd < 0 ? body.Length : lineEnd)].Trim();
				if (!line.Contains("Audit(", StringComparison.Ordinal)) unaudited.Add(line);
			}

			Assert.True(unaudited.Count == 0,
				"These exits from RunAsync answer the caller without leaving a line in the record, so a "
				+ "control firing on them would be invisible:\n  " + string.Join("\n  ", unaudited));

			// AND THE GUARD HAS A SUBJECT. If RunAsync were ever rewritten to build its answers
			// elsewhere, the loop above would find nothing and report success over an empty search.
			Assert.Contains("new PageDone(", body, StringComparison.Ordinal);
		}

		[Fact]
		public void Choosing_an_act_and_deciding_it_is_an_instruction_are_never_asked_apart()
		{
			// WHY THIS IS HERE. ActNaming was extracted so the golden suite and the product would
			// ask the same question and could not drift. They drifted anyway, in a way the suite
			// could not see: the suite calls Pick AND IsAnInstruction, and the product's PLAN path
			// called only Pick. Every gate lives in the second one — the one-word rule, the
			// question comparison, the refusal of a sentence that negates the act it names — so on
			// that path there were no gates at all.
			//
			// It was not theoretical. «ما تسجلش وصول سالم» measured as refused in the suite and
			// planned an arrival in the running product on :7212. One function, two call sites,
			// and only one of them complete.
			//
			// So: wherever Pick is called, IsAnInstruction is called too. Stated on the source
			// because it is a property of the CALL SITES, including ones nobody has written yet.
			var source = File.ReadAllText(Path.Combine(
				RepoRoot(), "CrossBuy", "BL", "Platform", "Ai", "PageAssistant.cs"));

			var picks = Occurrences(source, "ActNaming.Pick(");
			var gates = Occurrences(source, "ActNaming.IsAnInstruction(");

			Assert.True(picks > 0,
				"PageAssistant no longer calls ActNaming.Pick — this guard is reading the wrong file.");
			Assert.True(gates >= picks,
				$"ActNaming.Pick is called {picks} time(s) but IsAnInstruction only {gates}. A call site "
				+ "that picks an act without asking whether the sentence is an instruction has no gates on "
				+ "it: a one-word noun, a question, or an outright prohibition will be planned as an act.");
		}

		private static int Occurrences(string text, string needle)
		{
			var n = 0;
			for (var i = text.IndexOf(needle, StringComparison.Ordinal); i >= 0;
				i = text.IndexOf(needle, i + 1, StringComparison.Ordinal)) n++;
			return n;
		}

		[Fact]
		public void A_control_refusing_is_louder_in_the_log_than_a_malformed_request()
		{
			var source = File.ReadAllText(Path.Combine(
				RepoRoot(), "CrossBuy", "BL", "Platform", "Ai", "PageAssistant.cs"));

			// THE FOUR CODES A CONTROL PRODUCES, each from a different control:
			//   not_permitted — authority, re-derived at run
			//   stopped       — the administrator's stop file        (ActBudget)
			//   ceiling       — the hourly cap per person            (ActBudget)
			//   repeat        — the same act with the same values    (ActBudget)
			// A refusal that is NOT one of these — an expired plan, an act this screen does not
			// hold — is a stale or wrong request, and raising those to a warning would bury the
			// four that matter under the noise of browsers reloading.
			foreach (var code in new[] { "not_permitted", "stopped", "ceiling", "repeat" })
				Assert.Contains("\"" + code + "\"", source, StringComparison.Ordinal);

			var defences = source.IndexOf("Defences =", StringComparison.Ordinal);
			Assert.True(defences > 0, "The set of codes treated as a defence firing has gone.");

			var declaration = source[defences..source.IndexOf(';', defences)];
			foreach (var code in new[] { "not_permitted", "stopped", "ceiling", "repeat" })
				Assert.Contains(code, declaration, StringComparison.Ordinal);

			// AND THE NOISE IS NOT IN IT. If «plan_expired» were ever added here, every reloaded
			// browser tab would file a warning and the real ones would stop being findable.
			Assert.DoesNotContain("plan_expired", declaration, StringComparison.Ordinal);
			Assert.DoesNotContain("unknown_action", declaration, StringComparison.Ordinal);

			Assert.Contains("LogWarning(shape", source, StringComparison.Ordinal);
			Assert.Contains("LogInformation(shape", source, StringComparison.Ordinal);
		}
	}
}
