using System.Globalization;
using System.Linq.Expressions;
using System.Text;
using CrossBuy.Models.Context.Accounting;

namespace CrossBuy.BL
{
	// The names of the receipt / payment method CODES the Receipts and Payments columns store (Cash, Bank, ...).
	// One table for both directions: the lists show the name in the screen's language (Views/Shared/_PaymentMethodName),
	// and their search turns a typed name back into the codes it names, so «نقدا» or "gift" finds Cash or GiftCard rows.
	public static class PaymentMethodNames
	{
		private static readonly (string Code, string Ar, string En)[] Table =
		{
			("Cash", "نقدًا", "Cash"),
			("Bank", "البنك", "Bank"),
			("BankTransfer", "تحويل بنكي", "Bank transfer"),
			("Card", "بطاقة", "Card"),
			("Cheque", "شيك", "Cheque"),
			("GiftCard", "بطاقة هدية", "Gift card"),
			("Points", "نقاط الولاء", "Loyalty points"),
			("AdvanceRecovery", "استرداد دفعة مقدمة", "Advance recovery"),
			("Retention", "محتجزات", "Retention"),
		};

		/// <summary>The name of a stored code in Arabic or English; an unknown code comes back as stored.</summary>
		public static string Name(string? code, bool arabic)
		{
			foreach (var t in Table) if (string.Equals(t.Code, code, StringComparison.Ordinal)) return arabic ? t.Ar : t.En;
			return code ?? "";
		}

		/// <summary>The codes whose Arabic or English name contains the typed term (diacritics, alef forms and case ignored).</summary>
		public static IReadOnlyList<string> CodesMatching(string? term)
		{
			var t = Normalize(term);
			if (t.Length == 0) return Array.Empty<string>();
			return Table.Where(x => Normalize(x.Ar).Contains(t, StringComparison.Ordinal) || Normalize(x.En).Contains(t, StringComparison.Ordinal))
				.Select(x => x.Code).ToList();
		}

		/// <summary>One search term on the receipts list and its export: the voucher number, the stored code, or a method name.</summary>
		public static Expression<Func<Receipt, bool>> ReceiptTerm(string s)
		{
			var codes = CodesMatching(s).ToList();   // a List, so EF sends it as SQL IN
			return r => r.ReceiptNo.Contains(s) || (r.Method != null && (r.Method.Contains(s) || codes.Contains(r.Method)));
		}

		/// <summary>One search term on the payments list and its export: the voucher number, the stored code, or a method name.</summary>
		public static Expression<Func<Payment, bool>> PaymentTerm(string s)
		{
			var codes = CodesMatching(s).ToList();   // a List, so EF sends it as SQL IN
			return p => p.PaymentNo.Contains(s) || (p.Method != null && (p.Method.Contains(s) || codes.Contains(p.Method)));
		}

		/// <summary>Is the current UI language Arabic (for exports, which have no view to ask).</summary>
		public static bool UiIsArabic => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

		// lower-case, Arabic harakat/tanween/tatweel removed, أ إ آ → ا, ى → ي, ة → ه
		internal static string Normalize(string? s)
		{
			if (string.IsNullOrWhiteSpace(s)) return "";
			var sb = new StringBuilder(s.Length);
			foreach (var ch in s.Trim().ToLower(CultureInfo.InvariantCulture))
			{
				if ((ch >= '\u064B' && ch <= '\u0652') || ch == '\u0640' || ch == '\u0670') continue;
				sb.Append(ch switch { 'أ' or 'إ' or 'آ' => 'ا', 'ى' => 'ي', 'ة' => 'ه', _ => ch });
			}
			return sb.ToString();
		}
	}
}
