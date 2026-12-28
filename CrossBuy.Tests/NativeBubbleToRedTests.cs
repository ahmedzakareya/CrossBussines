using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests
{
	// sg69 — a form that posts to the server keeps the browser's own check (required, min, max, step, pattern, minlength,
	// email, url), but the browser's grey bubble, written in the BROWSER's language, never shows: crossbuy-field-errors.js
	// catches the `invalid` event on a form marked data-cb-native and says it in red under the field, in the PAGE's language.
	public class NativeBubbleToRedTests
	{
		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return d!.FullName;
		}

		private static readonly Regex PickerRequired = new(@"<partial name=""_FilePick""[^>]*\bRequired: true\b");
		private static readonly Regex Constraint = new(@"(?<![\w-])(required(?=[\s>/=])|min=""|max=""|pattern=""|minlength=""|type=""email""|type=""url"")");

		[Fact]
		public void Every_checked_post_form_in_tasks_and_hr_says_the_check_in_red()
		{
			var missing = new List<string>(); var marked = 0;
			foreach (var dir in new[] { "Tasks", "Admin" })
				foreach (var f in Directory.EnumerateFiles(Path.Combine(Root(), "CrossBuy", "Views", dir), "*.cshtml", SearchOption.AllDirectories))
				{
					var t = File.ReadAllText(f);
					foreach (Match m in Regex.Matches(t, @"<form\b[^>]*>"))
					{
						var tag = m.Value;
						if (tag.Contains("novalidate") || !Regex.IsMatch(tag, @"method=""post""", RegexOptions.IgnoreCase)) continue;
						var end = t.IndexOf("</form>", m.Index + m.Length, StringComparison.Ordinal);
						if (end < 0) continue;
						// a label's class="required" is the red asterisk, not a check
						var body = Regex.Replace(t.Substring(m.Index + m.Length, end - m.Index - m.Length), @"class=""[^""]*""", "");
						// p127: a required file is the shared picker (_FilePick, Required: true); file-pick.js stops the submit and
						// writes the refusal in red itself, so a marked form whose only check is the picker still counts as marked
						if (!Constraint.IsMatch(body) && !(tag.Contains("data-cb-native") && PickerRequired.IsMatch(body))) continue;
						if (tag.Contains("data-cb-native")) marked++;
						else missing.Add($"{dir}/{Path.GetFileName(f)}:{t[..m.Index].Count(c => c == '\n') + 1}");
					}
				}
			Assert.True(missing.Count == 0, "A post form with a browser check would show the browser's grey bubble; add data-cb-native:\n" + string.Join("\n", missing));
			Assert.True(marked >= 27, $"Only {marked} marked forms found; sg69 marked 27");
		}

		[Fact]
		public void The_helper_says_each_check_in_the_page_language_and_the_browser_words_are_only_the_last_fallback()
		{
			var js = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "wwwroot", "Backend-assets", "js", "crossbuy-field-errors.js"));
			Assert.Contains("document.addEventListener('invalid', function (e) {", js);
			Assert.Contains("if (!form || !form.hasAttribute('data-cb-native')) return;", js);
			Assert.Contains("e.preventDefault();", js);
			Assert.Contains("/^ar/i.test(document.documentElement.lang || '')", js);
			Assert.Contains("missing: 'هذا الحقل مطلوب.'", js);
			Assert.Contains("missing: 'This field is required.'", js);
			foreach (var key in new[] { "missingFile:", "missingChoice:", "missingCheck:", "email:", "url:", "bad:", "under:", "over:", "whole:", "step:", "short:", "long:", "pattern:" })
				Assert.Equal(2, Regex.Matches(js, @"\b" + Regex.Escape(key)).Count);
			foreach (var v in new[] { "valueMissing", "badInput", "typeMismatch", "rangeUnderflow", "rangeOverflow", "stepMismatch", "tooShort", "tooLong", "patternMismatch" })
				Assert.Contains("v." + v, js);
			Assert.Contains("fill(w.under, el.getAttribute('min'))", js);
			Assert.Contains("fill(w.over, el.getAttribute('max'))", js);
			Assert.Contains("return el.title || w.pattern;", js);
			// the browser's own words only after every known check
			Assert.True(js.IndexOf("el.validationMessage", StringComparison.Ordinal) > js.IndexOf("v.patternMismatch", StringComparison.Ordinal));
			Assert.Equal(1, Regex.Matches(js, @"el\.validationMessage").Count);
		}
	}
}
