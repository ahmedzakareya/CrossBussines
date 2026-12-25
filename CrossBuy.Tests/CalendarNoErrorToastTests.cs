using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests
{
	// sg65 — a calendar screen says a refusal, or a send that failed, in red on the page (under its field, or in the
	// dialog it came from), never in an error toast or a native alert(). The allow-list is EMPTY.
	public class CalendarNoErrorToastTests
	{
		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return d!.FullName;
		}

		[Fact]
		public void No_calendar_screen_raises_an_error_toast()
		{
			var hits = new List<string>();
			foreach (var f in Directory.EnumerateFiles(Path.Combine(Root(), "CrossBuy", "Views", "Calendar"), "*.cshtml", SearchOption.AllDirectories))
			{
				var n = Regex.Matches(File.ReadAllText(f), @"CB\.toast\.error|toastr\.error|(?<![\w.])alert\(|window\.alert\(").Count;
				if (n > 0) hits.Add($"Calendar/{Path.GetFileName(f)}: {n}");
			}
			Assert.True(hits.Count == 0, "A calendar screen raises an error toast or a native alert; say it in red on the page instead:\n" + string.Join("\n", hits));
		}

		[Fact]
		public void The_server_refusal_codes_are_said_in_words_never_shown_raw()
		{
			// Save answers title_required / not_owner / not_found as codes: the screen maps each to words
			var v = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Views", "Calendar", "Index.cshtml"));
			Assert.Contains("code === 'title_required'", v);
			Assert.Contains("code === 'not_owner' || code === 'not_found'", v);
			// sg66: the form is novalidate, so the page's own check speaks in red rather than the browser's bubble; every
			// field that carries `required` in it (the title) is checked by the submit handler
			Assert.Contains("<form class=\"form\" id=\"kt_modal_add_event_form\" novalidate>", v);
			Assert.Contains("if(!form.querySelector('[name=title]').value.trim()){ cbEvRefuse({ error: 'title_required' }); return; }", v);
		}

		[Fact]
		public void The_two_shared_refusals_read_as_fusha()
		{
			// sg65 (Primary): the hamza, no space before the stop, the passive
			var ar = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Resources", "SharedResources.ar.resx"));
			Assert.Contains("<value>أكمل الحقول المطلوبة.</value>", ar);
			Assert.Contains("<value>حدث خطأ؛ لم تُحفظ البيانات.</value>", ar);
			Assert.DoesNotContain("اكمل الحقول المطلوبة !", ar);
			Assert.DoesNotContain("لم يتم حفظ البيانات !", ar);
		}
	}
}
