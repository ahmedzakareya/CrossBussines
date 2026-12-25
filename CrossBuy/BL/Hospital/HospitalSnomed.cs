namespace CrossBuy.BL.Hospital
{
	/// <summary>
	/// SQL-159 — a SNOMED CT concept id as the hospital writes it (Primary 2026-12-25, §4). The database keeps the shape
	/// (digits only, 6 to 18, no leading 0); this keeps the rest, in the order a person checks a number they copied:
	///   · its partition (the two digits before the last) is 00 or 10 — a CONCEPT, not a description or relationship id
	///     copied from the browser by mistake (01/11, 02/12);
	///   · its last digit is the Verhoeff check digit of the others — a wrong or swapped digit is caught before it is saved.
	/// A refusal is written in red under the field that holds the code. The product ships no SNOMED code: the hospital
	/// enters its own, under its own licence.
	/// </summary>
	public static class HospitalSnomed
	{
		public const string BadShape = "A SNOMED CT code is the concept's number: 6 to 18 digits, not starting with 0";
		public const string NotConcept = "This SNOMED CT number is not a concept id (a description or relationship id?): copy the concept's own id";
		public const string BadCheck = "The SNOMED CT code's last digit does not check: a digit is wrong, or two are swapped";

		/// The code as typed, spaces and the like taken out; null when nothing was written.
		public static string? Clean(string? s)
		{
			if (string.IsNullOrWhiteSpace(s)) return null;
			var t = new string(s.Where(c => !char.IsWhiteSpace(c) && c != '\u200f' && c != '\u200e').ToArray());
			return t.Length == 0 ? null : t;
		}

		/// Why the (cleaned) code is refused, or null when it is a well-formed concept id. Null is not checked here: an
		/// empty code is allowed wherever the code is optional.
		public static string? Refusal(string code)
		{
			if (code.Length < 6 || code.Length > 18 || code[0] == '0' || code.Any(c => c < '0' || c > '9')) return BadShape;
			var partition = code.Substring(code.Length - 3, 2);
			if (partition != "00" && partition != "10") return NotConcept;
			return Verhoeff(code) ? null : BadCheck;
		}

		public static bool IsConceptId(string? code) => Clean(code) is string c && Refusal(c) == null;

		// Verhoeff (dihedral group D5): the multiplication, the position permutation; a number with its check digit is valid
		// when the running product comes back to 0.
		private static readonly int[,] D =
		{
			{ 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 }, { 1, 2, 3, 4, 0, 6, 7, 8, 9, 5 }, { 2, 3, 4, 0, 1, 7, 8, 9, 5, 6 }, { 3, 4, 0, 1, 2, 8, 9, 5, 6, 7 },
			{ 4, 0, 1, 2, 3, 9, 5, 6, 7, 8 }, { 5, 9, 8, 7, 6, 0, 4, 3, 2, 1 }, { 6, 5, 9, 8, 7, 1, 0, 4, 3, 2 }, { 7, 6, 5, 9, 8, 2, 1, 0, 4, 3 },
			{ 8, 7, 6, 5, 9, 3, 2, 1, 0, 4 }, { 9, 8, 7, 6, 5, 4, 3, 2, 1, 0 },
		};
		private static readonly int[,] P =
		{
			{ 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 }, { 1, 5, 7, 6, 2, 8, 3, 0, 9, 4 }, { 5, 8, 0, 3, 7, 9, 6, 1, 4, 2 }, { 8, 9, 1, 6, 0, 4, 3, 5, 2, 7 },
			{ 9, 4, 5, 3, 1, 2, 6, 8, 7, 0 }, { 4, 2, 8, 6, 5, 7, 3, 9, 0, 1 }, { 2, 7, 9, 3, 8, 0, 6, 4, 1, 5 }, { 7, 0, 4, 6, 9, 1, 3, 2, 5, 8 },
		};

		/// True when the digits end in their own Verhoeff check digit.
		public static bool Verhoeff(string digits)
		{
			int c = 0;
			for (int i = 0; i < digits.Length; i++) c = D[c, P[i % 8, digits[digits.Length - 1 - i] - '0']];
			return c == 0;
		}
	}
}
