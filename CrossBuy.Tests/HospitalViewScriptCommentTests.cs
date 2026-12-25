using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests
{
	// sg78a: a line comment written after code must not swallow the code's closing brace.
	// sg77 ended a line with «r.drug = f ? f.raw : '';   // sg77: ... as stored }». The `}` that closed the `if` sat inside
	// the comment, so the next line's `else` became a SyntaxError and the whole consult script stopped: no diagnosis picker,
	// no prescription editor, no save, no sign. A green build and green tests did not see it, because Razor
	// does not parse the JavaScript it emits.
	// The pin is a pure scan of the hospital's views and the consultant portal's views: code, then whitespace, then `//`,
	// and the comment ends in a closing brace or bracket. That is code which was meant to run and was commented out.
	public class HospitalViewScriptCommentTests
	{
		static readonly Regex CodeThenComment = new(@"[;{})]\s+//(?!/)(?<c>.*)$", RegexOptions.Compiled);
		static readonly Regex EndsInClosingBrace = new(@"[}\]]\s*\)?\s*;?\s*$", RegexOptions.Compiled);

		[Fact]
		public void No_comment_swallows_a_closing_brace_in_a_hospital_view()
		{
			var root = TestSourceRoot.Find();
			var views = new[] { Path.Combine(root, "CrossBuy", "Views", "Hospital"), Path.Combine(root, "CrossBuy", "Views", "ConsultPortal") }
				.Where(Directory.Exists)
				.SelectMany(d => Directory.GetFiles(d, "*.cshtml", SearchOption.AllDirectories))
				.ToList();
			Assert.True(views.Count > 50, "the hospital views were not found under " + root);

			var hits = views.SelectMany(f => File.ReadAllLines(f).Select((line, i) => (f, n: i + 1, line)))
				.Where(x => CodeThenComment.Match(x.line) is { Success: true } m && EndsInClosingBrace.IsMatch(m.Groups["c"].Value))
				.Select(x => Path.GetRelativePath(root, x.f) + ":" + x.n)
				.ToList();
			Assert.True(hits.Count == 0, "a // comment ends in a closing brace, so that brace no longer runs: " + string.Join(", ", hits));
		}

		[Theory]
		[InlineData("r.drug = f ? f.raw : '';   // sg77: the line keeps the item's name as stored }", true)]
		[InlineData("r.drug = f ? f.raw : ''; }   // sg77: the line keeps the item's name as stored", false)]
		[InlineData("var u = 'https://example.org/x'; }", false)]
		[InlineData("// {0} is the patient's name", false)]
		[InlineData("if (a) { go(); }   // done", false)]
		public void The_scan_sees_a_swallowed_brace_and_nothing_else(string line, bool flagged)
		{
			var m = CodeThenComment.Match(line);
			Assert.Equal(flagged, m.Success && EndsInClosingBrace.IsMatch(m.Groups["c"].Value));
		}
	}
}
