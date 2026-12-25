using System.Text;

namespace CrossBuy.BL.Hospital
{
	/// <summary>
	/// One CSV line, as the hospital's screens read it (sg50b, factored out of HospitalClaimSheets.CsvHeaders so the claim
	/// sheet's template and the SNOMED CT map import split a line the same way):
	///   · the separator is the one the line uses most of TAB, ";" and "," (a tie goes to that order);
	///   · a cell in double quotes may hold the separator, and "" inside it is one quote.
	/// A quoted cell does not run over a line break: each line is read on its own.
	/// </summary>
	public static class HospitalCsv
	{
		/// The separator a line uses most, and the name the claim sheet stores for it.
		public static (char Separator, string Name) SeparatorOf(string line)
			=> new[] { ('\t', "TAB"), (';', ";"), (',', ",") }.OrderByDescending(d => line.Count(c => c == d.Item1)).First();

		/// The line's cells, untrimmed. Unclosed: a quote opened and never closed (the cell runs to the line's end).
		public static List<string> Cells(string line, char separator) => Cells(line, separator, out _);

		public static List<string> Cells(string line, char separator, out bool unclosed)
		{
			var cells = new List<string>(); var cur = new StringBuilder(); bool q = false;
			for (int i = 0; i < line.Length; i++)
			{
				char c = line[i];
				if (q) { if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { cur.Append('"'); i++; } else if (c == '"') q = false; else cur.Append(c); }
				else if (c == '"') q = true;
				else if (c == separator) { cells.Add(cur.ToString()); cur.Clear(); }
				else cur.Append(c);
			}
			cells.Add(cur.ToString());
			unclosed = q;
			return cells;
		}

		/// The text's lines, without a byte-order mark, with CRLF and CR read as one line break.
		public static string[] Lines(string text) => text.TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
	}
}
