using System.Xml.Linq;
using CrossBuy.BL.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// p124b3a: the interface log keeps an analyser's order lines in English, as written; the interfaces screen says
	// them in its reader's language. What must never happen: English left on the Arabic screen for an order's answer
	// or a query's line, a code or specimen turned round inside an Arabic sentence (each is isolated, FSI), the stored
	// line rewritten, or a vital signs line (packed) read any differently than before.
	// ==========================================================================================
	public class HospitalOrderLogSayTests
	{
		private const char Fsi = '\u2068', Pdi = '\u2069';
		private static string Root()
		{
			for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
				if (Directory.Exists(Path.Combine(d.FullName, "CrossBuy", "deploy", "sql"))) return d.FullName;
			throw new InvalidOperationException("the repository root was not found");
		}
		private static string Src(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root(), "CrossBuy" }.Concat(p).ToArray())).Replace("\r\n", "\n");
		private static Dictionary<string, string> Resx(string suffix) =>
			XDocument.Parse(Src("Resources", "HospitalResources" + suffix + ".resx")).Root!.Elements("data")
				.GroupBy(d => (string)d.Attribute("name")!).ToDictionary(g => g.Key, g => (string?)g.First().Element("value") ?? "");
		private static readonly Lazy<Dictionary<string, string>> Ar = new(() => Resx(".ar"));
		private static string Say(string line) => string.Join("; ", HospitalHl7.SayLog(line, k => Ar.Value.TryGetValue(k, out var v) ? v : k));
		private static string I(string s) => Fsi + s + Pdi;

		public static readonly string[] Keys =
		{
			HospitalHl7.NoOrl, HospitalAstmQuery.LostText, HospitalHl7.Took, HospitalHl7.AskedHead, HospitalHl7.UnaskedHead, HospitalHl7.SentTo, HospitalHl7.AskedNone,
			"Refused by the analyser", "No code on the analyser",
			"Only a query for a specimen's orders (QBP^Q11) is answered here", "The query has no QPD segment", "Only the Work Order Step query (WOS) is answered here",
			"The query has no tag (QPD-2)", "The query names no specimen (QPD-3)", "This is not an ASTM message (no header record)", "The message asks for nothing (no Q record)",
		};

		[Fact]
		public void Every_word_the_reader_uses_is_in_all_four_languages()
		{
			foreach (var s in new[] { "", ".en", ".ar", ".fr" })
			{
				var r = Resx(s);
				foreach (var k in Keys.Concat(HospitalAstmQuery.Reasons.Select(x => "aq:" + x))) Assert.True(r.ContainsKey(k), s + ": " + k);
			}
			// a code in an Arabic sentence is isolated; Western digits only
			foreach (var k in new[] { HospitalHl7.NoOrl, HospitalAstmQuery.LostText, HospitalHl7.AskedHead, HospitalHl7.SentTo, "The query has no QPD segment" })
				Assert.Contains(Fsi.ToString(), Ar.Value[k], StringComparison.Ordinal);
			Assert.DoesNotMatch("[\u0660-\u0669]", string.Concat(Keys.Select(k => Ar.Value[k])));
		}

		[Fact]
		public void An_orders_answer_is_said_in_the_readers_language_led_by_its_specimen()
		{
			Assert.Equal(I("LAB-000043") + ": " + Ar.Value[HospitalHl7.NoOrl], Say("LAB-000043: " + HospitalHl7.NoOrl));
			Assert.Equal(Ar.Value[HospitalHl7.NoOrl], Say(HospitalHl7.NoOrl));                       // B2: an order sent unasked
			Assert.Equal(Ar.Value[HospitalAstmQuery.LostText], Say(HospitalAstmQuery.LostText));
			Assert.Equal(Ar.Value[HospitalHl7.Took], Say(HospitalHl7.Took));
			// refused: the codes and the analyser's own words kept as they came, isolated
			Assert.Equal(I("LAB-000046") + ": " + Ar.Value["Refused by the analyser"] + ": " + I("A1C-X (test not on this analyser)"),
				Say("LAB-000046: Refused by the analyser: A1C-X (test not on this analyser)"));
		}

		[Fact]
		public void A_querys_line_says_each_specimens_outcome_with_the_trails_own_words()
		{
			var two = Say("Asked 2: LAB-000043: sent A1C-X; LAB-000046: no information (already sent)");
			Assert.Equal(string.Format(Ar.Value[HospitalHl7.AskedHead], I("2")) + ": " + string.Format(Ar.Value[HospitalHl7.SentTo], I("LAB-000043"), I("A1C-X"))
				+ "; " + I("LAB-000046") + ": " + Ar.Value["aq:already sent"], two);
			var miss = Say("Asked 1: LAB-9: no information (nothing to ask; not mapped: PLT, K)");
			Assert.EndsWith(I("LAB-9") + ": " + Ar.Value["aq:nothing to ask"] + "; " + Ar.Value["No code on the analyser"] + ": " + I("PLT, K"), miss);
			var unasked = Say("Sent unasked: LAB-000020: sent K-X; not mapped: NA");
			Assert.Equal(Ar.Value[HospitalHl7.UnaskedHead] + ": " + string.Format(Ar.Value[HospitalHl7.SentTo], I("LAB-000020"), I("K-X")) + "; " + Ar.Value["No code on the analyser"] + ": " + I("NA"), unasked);
			Assert.Equal(Ar.Value[HospitalHl7.AskedNone], Say(HospitalHl7.AskedNone));
			foreach (var r in HospitalAstmQuery.Reasons) Assert.Contains(Ar.Value["aq:" + r], Say("Asked 1: LAB-1: no information (" + r + ")"), StringComparison.Ordinal);
			// a line cut at 500 characters: its last piece as written, nothing thrown
			Assert.EndsWith(I("LAB-000046: sen..."), Say("Asked 2: LAB-000043: sent A1C-X; LAB-000046: sen..."));
			// no English word of the log left on the Arabic screen
			foreach (var s in new[] { two, miss, unasked }) Assert.DoesNotMatch(@"\b(?:Asked|sent|no information|not mapped|unasked)\b", s.Replace(I("A1C-X"), "").Replace(I("K-X"), ""));
		}

		[Fact]
		public void Any_other_line_reads_as_before()
		{
			Func<string, string> t = k => Ar.Value.TryGetValue(k, out var v) ? v : k;
			foreach (var line in new[] { "The query has no QPD segment", "forbidden", HospitalDeviceVitalRules.Pack(HospitalDeviceVitalRules.LeftUnit, "HR", "bpm") + "; " + HospitalDeviceVitalRules.Pack(HospitalDeviceVitalRules.LeftRange, "SPO2", "140"), "something else" })
				Assert.Equal(HospitalDeviceVitalRules.Said(line, t), HospitalHl7.SayLog(line, t));
			Assert.Equal(Ar.Value["The query has no QPD segment"], Say("The query has no QPD segment"));
			Assert.Empty(HospitalHl7.SayLog(null, t)); Assert.Empty(HospitalHl7.SayLog("", t));
		}

		[Fact]
		public void The_screen_reads_the_log_and_never_rewrites_it()
		{
			var v = Src("Views", "Hospital", "Interfaces.cshtml");
			Assert.Equal(2, v.Split("HospitalHl7.SayLog(h.Problem, k => T[k].Value)").Length - 1);   // the cell and its tooltip
			Assert.DoesNotContain("Said(h.Problem", v, StringComparison.Ordinal);
			// what is written stays English, as before
			var l = Src("BL", "Hospital", "HospitalMllpListener.cs");
			Assert.Contains("specimen + \": \" + (orl == null ? HospitalHl7.NoOrl : HospitalHl7.OrlLine(orl))", l, StringComparison.Ordinal);
			Assert.Equal("The analyser took the order", HospitalHl7.OrlLine(new HospitalHl7.HospitalOrl("AA", "Q-1", Array.Empty<(string, string)>())));
			var hl7 = Src("BL", "Hospital", "HospitalHl7.cs");
			int a = hl7.IndexOf("public static IEnumerable<string> SayLog(", StringComparison.Ordinal);
			var body = hl7[a..hl7.IndexOf("\n\t\t}\n", a, StringComparison.Ordinal)];
			foreach (var w in new[] { "SaveChanges", "_db", "Detail =" }) Assert.DoesNotContain(w, body, StringComparison.Ordinal);
		}
	}
}
