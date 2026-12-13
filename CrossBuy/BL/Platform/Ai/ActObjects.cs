using System;
using System.Collections.Generic;

namespace CrossBuy.BL.Platform.Ai
{
	// =================================================================================================
	// A VERB IS NOT AN ACT. THE THING IT IS DONE TO DECIDES WHICH ACT — OR THAT THERE IS NONE.
	//
	// Found by the agent evaluation set (AiEval/agent-eval.jsonl, area "gap"), which holds staff
	// requests the product has NO act for. The keyword matcher planned three of them:
	//
	//   «أقفل الفترة المحاسبية لشهر نوفمبر»   close the accounting period → closing a PATIENT'S BILL
	//   «أرسل كشف حساب شركة النور بالبريد»     email a statement           → a STOCK TRANSFER
	//   «ابعت ايميل للمورد إن الشحنة اتأخرت»    email the supplier          → a STOCK TRANSFER
	//
	// Each was won by ONE word — «اقفل», «ارسل», «ابعت» — which the act rightly declares, because
	// «اقفل فاتورة سالم» and «ابعت ٢٠ علبة للفرع» are how people say those acts. The verb was never
	// wrong. What the matcher never asked is WHAT is being closed or sent, and the answer was a thing
	// that belongs to another part of the business entirely.
	//
	// SO A ONE-WORD MATCH NOW ALSO LOOKS AT THE OBJECT. If the sentence names a thing that belongs
	// to ANOTHER module, and nothing that belongs to the act's own, it is not this act. Nothing is
	// planned, and the rest of the layer — the how-to, the screens, the Ask layer — gets the
	// sentence, which is where "this is not something I can do" is said.
	//
	// WHAT THIS DOES NOT DO. A two-word phrase («اقفل الفاتورة», "close the bill") already names its
	// object and is untouched. A sentence that names no known object at all — «حول ٢٠ علبة سكر
	// للفرع التاني» says boxes and sugar, neither of which is listed — is untouched too: an item can
	// be called anything, so the absence of a listed noun is not evidence. Only a POSITIVE sign of
	// another module's object refuses.
	//
	// THE LISTS ARE NOUNS THAT BELONG TO ONE MODULE ONLY. A noun two modules share — «عميل» is a CRM
	// contact and the payer on a receipt; «مورد» is paid by accounting and ordered from by purchasing;
	// «فاتورة» is a patient's bill and a supplier's invoice — is deliberately absent, because listing
	// it under either would refuse the other's real acts. A module with no act yet (Communication)
	// is listed for exactly this reason: their nouns are the commonest way a request for
	// something we cannot do arrives.
	// =================================================================================================
	public static class ActObjects
	{
		private static readonly Dictionary<string, string[]> ByModule = new(StringComparer.OrdinalIgnoreCase)
		{
			[EntityRegistry.ScopeAccounting] = new[]
			{
				"الفترة المحاسبية", "فترة محاسبية", "السنة المالية", "قيد يومية", "قيد محاسبي", "كشف حساب",
				"ميزان المراجعة", "دفتر الاستاذ", "مركز تكلفة",
				"accounting period", "fiscal year", "journal entry", "trial balance", "ledger",
				"account statement", "statement of account", "cost center",
			},
			[EntityRegistry.ScopeHr] = new[]
			{
				"الرواتب", "المرتبات", "مسير الرواتب", "payroll", "salaries",
			},
			[EntityRegistry.ScopeCommunication] = new[]
			{
				"ايميل", "الايميل", "البريد", "بريد الكتروني", "واتساب", "رسالة نصية",
				"email", "e-mail", "whatsapp", "sms",
			},
			// NO CALENDAR ENTRY: «اجتماع» / "meeting" is shared — the CRM act logs a meeting with a
			// customer («سجل meeting مع Delta Group»), so listing it here would refuse that act.
			[EntityRegistry.ScopeInventory] = new[]
			{
				"صنف", "اصناف", "علبة", "علب", "كرتونة", "كراتين", "المخزن", "مستودع",
				"item", "items", "stock", "warehouse", "boxes", "cartons",
			},
			[EntityRegistry.ScopeHospital] = new[]
			{
				"مريض", "المريض", "موعد", "ميعاد", "patient", "appointment",
			},
			[EntityRegistry.ScopeCrm] = new[]
			{
				"صفقة", "الصفقة", "عميل محتمل", "deal", "lead", "opportunity",
			},
			// NO TASKS ENTRY, and that was measured: «done مهمة الغيار لسالم» is a WARD act — a
			// dressing task — and listing «مهمة» under Tasks refused it. A task is a noun every
			// module has, so it is shared, and a shared noun is never listed.
		};

		/// <summary>
		/// Does the sentence name the object of ANOTHER module, and none of the act's own?
		/// </summary>
		/// <param name="said">The sentence's stems (ArabicLexicon.Said).</param>
		/// <param name="module">The module of the act the matcher picked; null asks nothing.</param>
		public static bool Foreign(HashSet<string> said, string? module)
		{
			if (said == null || said.Count == 0 || string.IsNullOrWhiteSpace(module)) return false;

			bool own = false, other = false;
			foreach (var (m, nouns) in ByModule)
			{
				bool mine = string.Equals(m, module, StringComparison.OrdinalIgnoreCase);
				foreach (var n in nouns)
				{
					if (ArabicLexicon.Weigh(said, n) == 0) continue;
					if (mine) own = true; else other = true;
					break;
				}
			}
			return other && !own;
		}
	}
}
