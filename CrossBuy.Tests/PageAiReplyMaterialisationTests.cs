using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace CrossBuy.Tests
{
	// =================================================================================================
	// A PROJECTION THAT IS NOT MATERIALISED LOSES THE LANGUAGE IT WAS BUILT IN.
	//
	// ReplyLanguage sets CurrentUICulture so that a reply follows the language the person wrote in.
	// Every word in a reply is chosen by Say(), which reads that culture AT THE MOMENT IT RUNS. A
	// LINQ Select stored in an anonymous object does not run there: the JSON serializer enumerates
	// it after the action has returned, by which time the request's own culture is back.
	//
	// THIS IS NOT A THEORY. «سجل مريض جديد» came back with an Arabic action title — evaluated
	// eagerly — and ENGLISH field labels, evaluated lazily, in the same reply; the values between
	// them were Arabic, because the act had computed those itself. Half a reply in each language,
	// out of one correct culture setting, and nothing in the build said a word about it.
	//
	// So every projection inside a reply shape must end in ToList()/ToArray(), and this is what
	// keeps it that way.
	// =================================================================================================
	public class PageAiReplyMaterialisationTests
	{
		/// LINQ that keeps a sequence lazy: finding one of these means the chain continues.
		private static readonly string[] Chainable =
		{
			"Where", "Select", "SelectMany", "Concat", "OrderBy", "OrderByDescending",
			"ThenBy", "ThenByDescending", "Take", "Skip", "Distinct", "Reverse",
		};

		[Fact]
		public void Every_projection_in_a_reply_is_materialised_before_the_language_can_change()
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CrossBuy.sln"))) dir = dir.Parent;
			Assert.NotNull(dir);

			var path = Path.Combine(dir!.FullName, "CrossBuy", "Controllers", "PageAiEndpoints.cs");
			Assert.True(File.Exists(path), "PageAiEndpoints.cs was not found at " + path);
			var src = File.ReadAllText(path);

			var lazy = new List<string>();
			var found = 0;
			for (var i = src.IndexOf(".Select(", StringComparison.Ordinal); i >= 0;
				 i = src.IndexOf(".Select(", i + 1, StringComparison.Ordinal))
			{
				// string.Join enumerates on the spot, so a Select inside one is already safe.
				var back = Math.Min(160, i);
				if (src.Substring(i - back, back).Contains("string.Join(", StringComparison.Ordinal)) continue;

				var close = Close(src, src.IndexOf('(', i));
				if (close < 0) continue;

				// AN ARGUMENT, NOT A REPLY FIELD. `a.Concat(b.Select(…))` hands this sequence to
				// the call around it; what has to be materialised is that call's own chain, and
				// the Select that starts it is examined in its own right.
				var after = close + 1;
				while (after < src.Length && char.IsWhiteSpace(src[after])) after++;
				if (after < src.Length && src[after] == ')') continue;

				found++;
				if (!Materialised(src, close + 1)) lazy.Add(Line(src, i));
			}

			// A GUARD THAT MATCHED NOTHING WOULD PASS WHILE PROVING NOTHING.
			Assert.True(found > 0, "No reply projection was examined — this guard stopped covering its subject.");

			Assert.True(lazy.Count == 0,
				"A reply projection is left for the serializer to enumerate, after the reply's language is gone: "
				+ string.Join(" | ", lazy));
		}

		/// The index of the parenthesis that closes the one at <paramref name="open"/>.
		private static int Close(string s, int open)
		{
			if (open < 0) return -1;
			var depth = 0;
			for (var i = open; i < s.Length; i++)
			{
				if (s[i] == '(') depth++;
				else if (s[i] == ')') { depth--; if (depth == 0) return i; }
			}
			return -1;
		}

		/// Walks the chain after a Select: more LINQ is fine, ToList/ToArray ends it, and anything
		/// else means the sequence leaves this method still lazy.
		private static bool Materialised(string s, int at)
		{
			while (at < s.Length)
			{
				while (at < s.Length && char.IsWhiteSpace(s[at])) at++;
				if (at >= s.Length || s[at] != '.') return false;

				var k = at + 1;
				while (k < s.Length && (char.IsLetterOrDigit(s[k]) || s[k] == '_')) k++;
				var name = s.Substring(at + 1, k - at - 1);
				if (name == "ToList" || name == "ToArray") return true;
				if (Array.IndexOf(Chainable, name) < 0) return false;

				while (k < s.Length && s[k] != '(') k++;
				var end = Close(s, k);
				if (end < 0) return false;
				at = end + 1;
			}
			return false;
		}

		private static string Line(string s, int at)
		{
			var start = s.LastIndexOf('\n', at) + 1;
			var end = s.IndexOf('\n', at);
			return s.Substring(start, (end < 0 ? s.Length : end) - start).Trim();
		}
	}
}
