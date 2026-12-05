using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CrossBuy.BL.Reporting
{
	// ============================================================================================
	// REPORT STUDIO — THE DESIGN ASSISTANT (owner 2026-12-05: «توفر المساعد اثناء التصميم وليس القوالب فقط»).
	//
	// The author types what they want in their own words — «كبّر العنوان»، «اجعل الصفحة بالعرض»، «حوّله لكشف
	// حساب»، «أضف المبلغ بالحروف»، «راجع التصميم» — and this answers with ONE command from a fixed list. The
	// browser carries the command out on the layout it is editing (undoable like any edit, saved only when the
	// author saves). This class never touches a layout, a dataset or a row.
	//
	// RULES FIRST, MODEL SECOND. Arabic is matched by WORDS after folding (alef/yaa/taa-marbuta forms, the
	// article «ال» stripped from both sides, the و- prefix, bidi marks and odd spaces) — a substring match
	// refused correct sentences and accepted wrong ones. Only a sentence the rules do not recognise goes to the
	// local model (the hospital assistant's engine, 127.0.0.1:8091), and only if it is up NOW: a 0.5 s health
	// check, an 8 s reply cap, and the model sees the sentence and the command list - nothing else. Busy,
	// loading or silent all answer the same way: "I did not understand", with examples. Never a wait.
	// ============================================================================================
	public sealed record StudioAssistReply(string Intent, string? Arg, string ReplyAr, string ReplyEn, string Source);

	public static class ReportStudioAssistant
	{
		// ---- the commands, each with the word sets that name it (ANY set fully present matches) ----------
		private sealed record Cmd(string Intent, string? Arg, string ReplyAr, string ReplyEn, string[][] Words);

		private static readonly Cmd[] Commands =
		{
			// change the whole look
			new("look", "invoice", "سأحوّل التصميم إلى شكل الفاتورة.", "Switching to the invoice look.", new[] { new[] { "فاتوره" }, new[] { "invoice" } }),
			new("look", "receipt", "سأحوّل التصميم إلى إيصال حراري 80 مم.", "Switching to the 80 mm receipt.", new[] { new[] { "ايصال" }, new[] { "حراري" }, new[] { "receipt" } }),
			new("look", "statement", "سأحوّل التصميم إلى كشف حساب.", "Switching to the account statement.", new[] { new[] { "كشف", "حساب" }, new[] { "statement" } }),
			new("look", "grouped", "سأحوّل التصميم إلى قائمة مجمّعة بإجماليات.", "Switching to the grouped list.", new[] { new[] { "مجمعه" }, new[] { "تجميع" }, new[] { "grouped" } }),
			new("look", "summary", "سأحوّل التصميم إلى ملخص الإدارة.", "Switching to the executive summary.", new[] { new[] { "ملخص" }, new[] { "مؤشرات" }, new[] { "summary" } }),
			new("look", "medical", "سأحوّل التصميم إلى مستند طبي.", "Switching to the medical document.", new[] { new[] { "طبي" }, new[] { "مستند", "طبي" }, new[] { "medical" } }),
			new("look", "plain", "سأحوّل التصميم إلى الشكل البسيط.", "Switching to the plain look.", new[] { new[] { "بسيط" }, new[] { "plain" } }),
			// page
			new("landscape", null, "جعلت الصفحة بالعرض.", "The page is now landscape.", new[] { new[] { "بالعرض" }, new[] { "عرضي" }, new[] { "افقي" }, new[] { "landscape" } }),
			new("portrait", null, "جعلت الصفحة بالطول.", "The page is now portrait.", new[] { new[] { "بالطول" }, new[] { "طولي" }, new[] { "راسي" }, new[] { "portrait" } }),
			new("paper", "A5", "جعلت الورق A5.", "Paper set to A5.", new[] { new[] { "a5" } }),
			new("paper", "A4", "جعلت الورق A4.", "Paper set to A4.", new[] { new[] { "a4" } }),
			// title and type
			new("title-bigger", null, "كبّرت العنوان.", "Title enlarged.", new[] { new[] { "كبر", "عنوان" }, new[] { "اكبر", "عنوان" }, new[] { "تكبير", "عنوان" }, new[] { "bigger", "title" } }),
			new("title-smaller", null, "صغّرت العنوان.", "Title made smaller.", new[] { new[] { "صغر", "عنوان" }, new[] { "اصغر", "عنوان" }, new[] { "تصغير", "عنوان" }, new[] { "smaller", "title" } }),
			new("font-bigger", null, "كبّرت الخط في كل الصفحة.", "Text enlarged across the page.", new[] { new[] { "كبر", "خط" }, new[] { "اكبر", "خط" }, new[] { "تكبير", "خط" }, new[] { "bigger", "font" } }),
			new("font-smaller", null, "صغّرت الخط في كل الصفحة.", "Text made smaller across the page.", new[] { new[] { "صغر", "خط" }, new[] { "اصغر", "خط" }, new[] { "تصغير", "خط" }, new[] { "smaller", "font" } }),
			// add things
			new("add-words", null, "أضفت المبلغ بالحروف تحت الإجمالي.", "Added the amount in words.", new[] { new[] { "بالحروف" }, new[] { "تفقيط" }, new[] { "مبلغ", "كتابه" }, new[] { "words" } }),
			new("add-logo", "company", "أضفت شعار الشركة.", "Added the company logo.", new[] { new[] { "اضف", "شعار" }, new[] { "ضع", "شعار" }, new[] { "add", "logo" } }),
			new("add-logo", "branch", "أضفت شعار الفرع.", "Added the branch logo.", new[] { new[] { "اضف", "شعار", "فرع" }, new[] { "شعار", "فرع" }, new[] { "branch", "logo" } }),
			new("add-qr", null, "أضفت رمز QR.", "Added a QR code.", new[] { new[] { "اضف", "qr" }, new[] { "اضف", "رمز" }, new[] { "باركود" }, new[] { "add", "qr" } }),
			new("add-page", null, "أضفت رقم الصفحة في التذييل.", "Added the page number to the footer.", new[] { new[] { "رقم", "صفحه" }, new[] { "ترقيم" }, new[] { "page", "number" } }),
			new("add-date", null, "أضفت تاريخ الطباعة.", "Added the print date.", new[] { new[] { "اضف", "تاريخ" }, new[] { "تاريخ", "طباعه" }, new[] { "add", "date" } }),
			new("add-signature", null, "أضفت مكان التوقيع والختم.", "Added a signature and stamp area.", new[] { new[] { "توقيع" }, new[] { "ختم" }, new[] { "signature" } }),
			new("add-totals", null, "أضفت سطر إجماليات لأعمدة المبالغ في الجدول.", "Added a totals row for the amount columns.", new[] { new[] { "اجمالي", "جدول" }, new[] { "اجماليات" }, new[] { "مجموع", "اعمده" }, new[] { "totals" } }),
			// remove things
			new("remove-logo", null, "حذفت الشعار.", "Removed the logo.", new[] { new[] { "احذف", "شعار" }, new[] { "شيل", "شعار" }, new[] { "ازل", "شعار" }, new[] { "remove", "logo" } }),
			new("remove-qr", null, "حذفت رمز QR.", "Removed the QR code.", new[] { new[] { "احذف", "qr" }, new[] { "شيل", "qr" }, new[] { "احذف", "رمز" }, new[] { "remove", "qr" } }),
			// table look
			new("striped", "on", "جعلت صفوف الجدول متناوبة اللون.", "Table rows now alternate.", new[] { new[] { "متناوبه" }, new[] { "تظليل", "صفوف" }, new[] { "striped" } }),
			new("bilingual", "on", "جعلت العناوين باللغتين.", "Headings now print in both languages.", new[] { new[] { "باللغتين" }, new[] { "لغتين" }, new[] { "عربي", "انجليزي" }, new[] { "bilingual" } }),
			new("bilingual", "off", "جعلت العناوين بلغة واحدة.", "Headings now print in one language.", new[] { new[] { "لغه", "واحده" }, new[] { "بدون", "انجليزي" } }),
			// review and help
			new("review", null, "سأراجع التصميم الآن.", "Reviewing the design now.", new[] { new[] { "راجع" }, new[] { "مراجعه" }, new[] { "افحص" }, new[] { "review" }, new[] { "check" } }),
			new("help", null, "", "", new[] { new[] { "ماذا", "تستطيع" }, new[] { "مساعده" }, new[] { "help" }, new[] { "اوامر" } }),
		};

		public static readonly string[] ExamplesAr =
		{
			"حوّله لكشف حساب", "اجعل الصفحة بالعرض", "كبّر العنوان", "أضف المبلغ بالحروف", "أضف شعار الفرع", "صفوف متناوبة", "أضف رقم الصفحة", "راجع التصميم",
		};

		// ---- folding Arabic so a phone's spelling matches the list's -------------------------------------
		private static readonly Regex Marks = new("[ً-ٰٟـ​-‏‪-‮⁦-⁩]", RegexOptions.Compiled);

		public static List<string> Words(string text)
		{
			var t = Marks.Replace(text ?? "", "").ToLowerInvariant()
				.Replace('أ', 'ا').Replace('إ', 'ا').Replace('آ', 'ا').Replace('ى', 'ي').Replace('ة', 'ه').Replace('ؤ', 'و').Replace('ئ', 'ي');
			var words = Regex.Split(t, @"[^\p{L}\p{N}]+").Where(w => w.Length > 0).ToList();
			var outw = new List<string>();
			foreach (var w0 in words)
			{
				var w = w0;
				if (w.Length > 3 && w.StartsWith("و") && !w.StartsWith("وض")) w = w[1..];   // و- glued on («وكبر»)
				if (w.Length > 4 && (w.StartsWith("بال") || w.StartsWith("لل"))) { outw.Add(w); w = w.StartsWith("بال") ? w[3..] : w[2..]; }
				else if (w.Length >= 4 && (w[0] == 'ل' || w[0] == 'ب' || w[0] == 'ك')) { outw.Add(w); w = w[1..]; }   // «لفاتوره»، «لكشف»
				if (w.Length > 3 && w.StartsWith("ال")) w = w[2..];                         // the article, both sides folded alike
				outw.Add(w);
			}
			return outw;
		}

		private static bool Has(List<string> words, string needle)
		{
			var n = Words(needle).LastOrDefault() ?? needle;
			return words.Any(w => w == n || (n.Length >= 4 && w.StartsWith(n)) || (w.Length >= 4 && n.StartsWith(w) && n.Length - w.Length <= 1));
		}

		/// The rules alone: a command when one is clearly named, null when not.
		public static StudioAssistReply? Match(string text)
		{
			var words = Words(text);
			if (words.Count == 0) return null;
			// a more specific command wins: the one whose matching word set is longest (e.g. «شعار الفرع» over «شعار»)
			Cmd? best = null; int bestLen = 0;
			foreach (var c in Commands)
				foreach (var set in c.Words)
					if (set.All(n => Has(words, n)) && set.Length > bestLen) { best = c; bestLen = set.Length; }
			if (best == null) return null;
			if (best.Intent == "help") return Help("rules");
			return new StudioAssistReply(best.Intent, best.Arg, best.ReplyAr, best.ReplyEn, "rules");
		}

		public static StudioAssistReply Help(string source) => new("help", null,
			"أستطيع تغيير الشكل كله (فاتورة، إيصال، كشف حساب، قائمة مجمّعة، ملخص، مستند طبي)، وتعديل الصفحة والخط والعنوان، وإضافة الشعار أو المبلغ بالحروف أو رمز QR أو رقم الصفحة أو التوقيع، ومراجعة التصميم. جرّب: «" + string.Join("»، «", ExamplesAr.Take(4)) + "».",
			"I can switch the whole look, change the page, font and title, add the logo, the amount in words, a QR code, the page number or a signature, and review the design.", source);

		public static StudioAssistReply NotUnderstood() => new("none", null,
			"لم أفهم الطلب بدقة. جرّب مثلًا: «" + string.Join("»، «", ExamplesAr.Take(5)) + "».",
			"I did not catch that. Try, for example: “make the page landscape”, “add the amount in words”.", "none");

		// ---- the model, only for what the rules did not recognise ---------------------------------------
		private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(9) };
		private const string Engine = "http://127.0.0.1:8091";

		public static async Task<StudioAssistReply> AnswerAsync(string text, CancellationToken ct)
		{
			text = (text ?? "").Trim();
			if (text.Length == 0) return Help("rules");
			if (text.Length > 300) text = text[..300];
			var ruled = Match(text);
			if (ruled != null) return ruled;

			try
			{
				using var hc = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
				using var health = await Http.GetAsync(Engine + "/health", CancellationTokenSource.CreateLinkedTokenSource(ct, hc.Token).Token);
				if (!health.IsSuccessStatusCode) return NotUnderstood();

				var intents = Commands.Select(c => c.Intent + (c.Arg != null ? ":" + c.Arg : "")).Distinct().ToList();
				var prompt = "You map a report designer's request to ONE command. Commands: " + string.Join(", ", intents)
					+ ", none. Reply with the command only, nothing else.\nRequest: " + text;
				using var cc = new CancellationTokenSource(TimeSpan.FromSeconds(8));
				var resp = await Http.PostAsJsonAsync(Engine + "/v1/chat/completions", new
				{
					messages = new[] { new { role = "user", content = prompt } },
					temperature = 0.0, max_tokens = 12, stream = false,
				}, CancellationTokenSource.CreateLinkedTokenSource(ct, cc.Token).Token);
				if (!resp.IsSuccessStatusCode) return NotUnderstood();
				using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
				var answer = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString()?.Trim().Trim('.', '"', '\'', '`').ToLowerInvariant() ?? "";
				// the answer must be ONE of the listed commands, exactly - anything else is "not understood"
				var hit = Commands.FirstOrDefault(c => (c.Intent + (c.Arg != null ? ":" + c.Arg : "")) == answer);
				if (hit == null || hit.Intent == "help") return hit?.Intent == "help" ? Help("model") : NotUnderstood();
				return new StudioAssistReply(hit.Intent, hit.Arg, hit.ReplyAr, hit.ReplyEn, "model");
			}
			catch (Exception) { return NotUnderstood(); }
		}
	}
}
