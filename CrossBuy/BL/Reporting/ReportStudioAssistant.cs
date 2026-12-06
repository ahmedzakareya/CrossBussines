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
	// local model (the hospital assistant's engine, 127.0.0.1:8091), and only if it is up NOW (a 0.5 s health
	// check). The model sees the sentence, the last few turns of THIS conversation and the command list -
	// never a layout, a dataset or a row. It answers with a command OR a reply in its own words (owner
	// 2026-12-06: «الإجابة دائمًا واحدة… يكرر نفس الكلام»): a question about designing gets an answer, a stray
	// question a polite redirection - not one canned sentence forever. Model busy or silent: a fallback that
	// names the commands closest to what was typed, so even the fallback does not repeat itself word for word.
	// ============================================================================================
	public sealed record StudioAssistReply(string Intent, string? Arg, string ReplyAr, string ReplyEn, string Source);
	/// One earlier turn of the panel's conversation: "me" (the author) or "bot".
	public sealed record StudioAssistTurn(string Role, string Text);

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

		// what each command does, in words - for the model's command list and for the closest-command fallback
		private static readonly Dictionary<string, (string Ar, string En)> Said = new()
		{
			["look:invoice"] = ("حوّله لشكل فاتورة", "make it an invoice"), ["look:receipt"] = ("حوّله لإيصال حراري", "make it a thermal receipt"),
			["look:statement"] = ("حوّله لكشف حساب", "make it an account statement"), ["look:grouped"] = ("حوّله لقائمة مجمّعة", "make it a grouped list"),
			["look:summary"] = ("حوّله لملخص الإدارة", "make it an executive summary"), ["look:medical"] = ("حوّله لمستند طبي", "make it a medical document"),
			["look:plain"] = ("حوّله للشكل البسيط", "make it plain"), ["landscape"] = ("اجعل الصفحة بالعرض", "make the page landscape"),
			["portrait"] = ("اجعل الصفحة بالطول", "make the page portrait"), ["paper:A5"] = ("اجعل الورق A5", "A5 paper"), ["paper:A4"] = ("اجعل الورق A4", "A4 paper"),
			["title-bigger"] = ("كبّر العنوان", "bigger title"), ["title-smaller"] = ("صغّر العنوان", "smaller title"),
			["font-bigger"] = ("كبّر الخط", "bigger text"), ["font-smaller"] = ("صغّر الخط", "smaller text"),
			["add-words"] = ("أضف المبلغ بالحروف", "add the amount in words"), ["add-logo:company"] = ("أضف شعار الشركة", "add the company logo"),
			["add-logo:branch"] = ("أضف شعار الفرع", "add the branch logo"), ["add-qr"] = ("أضف رمز QR", "add a QR code"),
			["add-page"] = ("أضف رقم الصفحة", "add the page number"), ["add-date"] = ("أضف تاريخ الطباعة", "add the print date"),
			["add-signature"] = ("أضف مكان التوقيع والختم", "add a signature area"), ["add-totals"] = ("أضف سطر الإجماليات", "add a totals row"),
			["remove-logo"] = ("احذف الشعار", "remove the logo"), ["remove-qr"] = ("احذف رمز QR", "remove the QR code"),
			["striped:on"] = ("صفوف متناوبة", "striped rows"), ["bilingual:on"] = ("عناوين باللغتين", "headings in both languages"),
			["bilingual:off"] = ("عناوين بلغة واحدة", "headings in one language"), ["review"] = ("راجع التصميم", "review the design"),
		};
		private static string Key(Cmd c) => c.Intent + (c.Arg != null ? ":" + c.Arg : "");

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

		/// The fallback when the model cannot answer. It is shaped by the sentence: it names the commands whose words
		/// come closest to what was typed, and the opening varies with the sentence - never one fixed line.
		public static StudioAssistReply NotUnderstood(string? text = null)
		{
			var words = Words(text ?? "");
			var near = Commands.Where(c => c.Intent != "help" && c.Words.Any(set => set.Any(n => Has(words, n))))
				.Select(Key).Distinct().Where(Said.ContainsKey).Take(3).ToList();
			int seed = (text ?? "").Sum(ch => (int)ch);   // stable per sentence, different across sentences
			if (near.Count == 0)
				near = Said.Keys.Skip(seed % (Said.Count - 3)).Take(3).ToList();
			var ar = near.Select(k => Said[k].Ar).ToList(); var en = near.Select(k => Said[k].En).ToList();
			string[] openAr = { "لم أجد أمرًا يطابق طلبك تمامًا.", "هذا ليس شيئًا أستطيع تنفيذه على التصميم كما هو.", "لم يتضح لي ما المطلوب تغييره في التصميم." };
			string[] openEn = { "I found no command that matches that exactly.", "That is not something I can do to the design as it stands.", "I could not tell what to change in the design." };
			int i = seed % openAr.Length;
			return new StudioAssistReply("none", null,
				openAr[i] + " هل تقصد: «" + string.Join("»، أو «", ar) + "»؟",
				openEn[i] + " Did you mean: “" + string.Join("”, or “", en) + "”?", "none");
		}

		// ---- the model, only for what the rules did not recognise ---------------------------------------
		private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };
		private const string Engine = "http://127.0.0.1:8091";
		private static readonly Regex ArabicLetter = new(@"\p{IsArabic}", RegexOptions.Compiled);

		public static Task<StudioAssistReply> AnswerAsync(string text, CancellationToken ct) => AnswerAsync(text, null, true, ct);

		public static async Task<StudioAssistReply> AnswerAsync(string text, IReadOnlyList<StudioAssistTurn>? history, bool ar, CancellationToken ct)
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
				if (!health.IsSuccessStatusCode) return NotUnderstood(text);

				// KEPT SHORT ON PURPOSE: on this card the prompt's length is most of the wait, so the command list is the bare
				// keys (they read as what they do) and the Studio facts are the few the author actually asks about.
				var list = string.Join(", ", Commands.Where(c => c.Intent != "help").Select(Key).Distinct());
				var system =
					"You are the design assistant of a report designer (Report Studio). Commands you can run on the page: " + list + ".\n"
					+ "Facts: the Tools tab has text, field, table, image, logo, signature, QR and line - drag one onto the page. "
					+ "Click an element to see its Properties (font, size, alignment, colour). A table's Properties list its columns with an "
					+ "Add column button; each column picks its field, header, width, alignment, format and total. Fields are in the Data card. "
					+ "Preview shows real data. Undo takes back any step. Nothing is stored until Save.\n"
					+ "Reply as JSON only: {\"command\":\"<a command, or none>\",\"reply\":\"<answer>\"}. Use a command only when clearly asked. "
					+ "Otherwise explain how to do it with the facts above - never name a button or feature not listed; if unsure, say so. "
					+ "Off-topic: one kind sentence that you help with the design, plus one thing they could ask. "
					+ "Never repeat an earlier reply. Two short sentences at most, no double quotes. "
					+ (ar ? "Reply in Modern Standard Arabic (فصحى), never a dialect." : "Reply in English.");
				var msgs = new List<object> { new { role = "system", content = system } };
				var said = new HashSet<string>();
				foreach (var t in (history ?? Array.Empty<StudioAssistTurn>()).TakeLast(4))
				{
					var body = (t.Text ?? "").Trim(); if (body.Length == 0) continue;
					if (body.Length > 300) body = body[..300];
					msgs.Add(new { role = t.Role == "me" ? "user" : "assistant", content = body });
					if (t.Role != "me") said.Add(Squash(body));
				}
				msgs.Add(new { role = "user", content = text });

				using var cc = new CancellationTokenSource(TimeSpan.FromSeconds(25));
				var resp = await Http.PostAsJsonAsync(Engine + "/v1/chat/completions", new
				{
					messages = msgs, temperature = 0.5, max_tokens = 120, stream = false, cache_prompt = true,
				}, CancellationTokenSource.CreateLinkedTokenSource(ct, cc.Token).Token);
				if (!resp.IsSuccessStatusCode) return NotUnderstood(text);
				using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
				var raw = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
				// The small model does not always keep to the JSON: it may answer in plain words, or put an unescaped quote
				// inside the reply. A good answer is not thrown away for its wrapping.
				string command = "none", reply;
				int a = raw.IndexOf('{'), b = raw.LastIndexOf('}');
				if (a < 0 || b <= a) reply = raw.Trim();
				else
				{
					var json = raw[a..(b + 1)];
					try
					{
						using var j = JsonDocument.Parse(json);
						command = (j.RootElement.TryGetProperty("command", out var cmdEl) && cmdEl.ValueKind == JsonValueKind.String ? cmdEl.GetString() : null)?.Trim().ToLowerInvariant() ?? "none";
						reply = (j.RootElement.TryGetProperty("reply", out var repEl) && repEl.ValueKind == JsonValueKind.String ? repEl.GetString() : null)?.Trim() ?? "";
					}
					catch (JsonException)
					{
						var cm = Regex.Match(json, "\"command\"\\s*:\\s*\"([^\"]*)\"");
						if (cm.Success) command = cm.Groups[1].Value.Trim().ToLowerInvariant();
						var rm = Regex.Match(json, "\"reply\"\\s*:\\s*\"(.*)\"\\s*\\}\\s*$", RegexOptions.Singleline);
						reply = rm.Success ? rm.Groups[1].Value.Replace("\\\"", "\"").Trim() : "";
					}
				}
				reply = Regex.Replace(reply, @"[*#`_]+", "").Trim();
				if (reply.Length > 400) reply = reply[..400].TrimEnd() + "…";

				// a command is taken only when it is EXACTLY one of the list, and its confirmation stays ours: the model may
				// not claim a change the canvas did not make
				var hit = Commands.FirstOrDefault(c => c.Intent != "help" && Key(c).ToLowerInvariant() == command);
				if (hit != null) return new StudioAssistReply(hit.Intent, hit.Arg, hit.ReplyAr, hit.ReplyEn, "model");
				// a reply of its own is kept only in the screen's language
				if (reply.Length < 4 || (ar && !ArabicLetter.IsMatch(reply)) || (!ar && ArabicLetter.IsMatch(reply))) return NotUnderstood(text);
				// the same words twice in one conversation is what the owner objected to: point at the commands instead
				if (said.Contains(Squash(reply))) return NotUnderstood(text);
				return new StudioAssistReply("none", null, reply, reply, "model");
			}
			catch (Exception) { return NotUnderstood(text); }
		}

		private static string Squash(string s) => Regex.Replace(Marks.Replace(s, ""), @"[\s\p{P}]+", "");
	}
}
