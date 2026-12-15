namespace CrossBuy.BL.Hospital
{
	/// Dental phase 1b: CDT, the American Dental Association's Code on Dental Procedures, which dental payers ask for. A code
	/// is the letter D and four digits (D0120 periodic exam, D2391 one-surface posterior composite). It is optional beside
	/// the hospital's own service code; the code list itself is the ADA's and is not shipped here, only its shape is checked.
	public static class HospitalDentalCdt
	{
		/// The FHIR code system for CDT.
		public const string System = "http://www.ada.org/cdt";
		public const string Refusal = "A CDT code is the letter D and four digits, e.g. D2391";

		/// "d2391", " D2391 ", "2391", "٢٣٩١" → "D2391"; empty → none; anything else refuses.
		public static (string? Code, string? Error) Normalize(string? text)
		{
			var t = HospitalDrugSafetyRules.NormalizeDigits(text).Trim().ToUpperInvariant();
			if (t.Length == 0) return (null, null);
			if (t.Length == 4 && t.All(char.IsAsciiDigit)) t = "D" + t;
			return t.Length == 5 && t[0] == 'D' && t.Skip(1).All(char.IsAsciiDigit) ? (t, null) : (null, Refusal);
		}
	}
}
