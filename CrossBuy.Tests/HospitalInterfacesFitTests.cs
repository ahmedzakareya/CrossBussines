using Xunit;

namespace CrossBuy.Tests
{
	/// p138c — the interfaces table fits its card at 1366 and 1440 px, in Arabic and English. DATABASE-FREE: read from the
	/// view. The row's actions are one keyboard-usable menu (a Bootstrap dropdown) keeping every button's hook, so each
	/// confirm still runs; the items that stop something read in the theme's danger text; a refusal shows at the menu's button.
	public class HospitalInterfacesFitTests
	{
		private static string View() => File.ReadAllText(Path.Combine(TestSourceRoot.Find(), "CrossBuy", "Views", "Hospital", "Interfaces.cshtml")).Replace("\r\n", "\n");

		[Fact]
		public void The_actions_are_one_keyboard_menu_with_every_hook()
		{
			var v = View();
			Assert.Contains("data-bs-toggle=\"dropdown\" aria-expanded=\"false\" aria-label=\"@T[\"Actions\"]\"", v);
			Assert.Contains("<ul class=\"dropdown-menu dropdown-menu-end", v);
			foreach (var hook in new[] { "data-if-test=", "data-if-gw=", "data-if-pname=", "data-if-orders=", "data-if-rotate=" })
				Assert.Contains("<li><button type=\"button\" class=\"dropdown-item d-flex align-items-center gap-2", v[(v.IndexOf(hook, StringComparison.Ordinal) - 140)..v.IndexOf(hook, StringComparison.Ordinal)]);
			Assert.DoesNotContain("btn btn-sm btn-light-primary text-nowrap\" data-if-", v);
			// the switch stays beside the menu, and every hook is still handled by the page's one click listener
			Assert.Contains("data-if-toggle=\"@i.ID\"", v);
			foreach (var hook in new[] { "closest('[data-if-test]')", "closest('[data-if-gw]')", "closest('[data-if-pname]')", "closest('[data-if-orders]')", "[data-if-rotate]" })
				Assert.Contains(hook, v);
		}

		[Fact]
		public void Stopping_items_read_in_danger_text_and_no_other_colour()
		{
			var v = View();
			Assert.Contains("dropdown-item d-flex align-items-center gap-2 @(i.SendsPatientName != false ? \"text-danger\" : \"\")\" data-if-pname=", v);
			Assert.Contains("dropdown-item d-flex align-items-center gap-2 text-danger\" data-if-rotate=", v);
			Assert.DoesNotContain("text-warning", v);
			Assert.DoesNotContain("text-success", v);
		}

		[Fact]
		public void A_refusal_from_the_menu_shows_at_its_button()
		{
			Assert.Contains("var dd = btn && btn.closest('.dropdown'); var at = dd ? dd.querySelector('[data-bs-toggle=\"dropdown\"]') : btn;", View());
		}

		[Fact]
		public void The_wide_columns_are_narrower()
		{
			var v = View();
			Assert.Contains("text-danger text-truncate mw-175px", v);
			Assert.DoesNotContain("mw-250px", v);
			Assert.Contains("d-flex flex-wrap align-items-center gap-2 mb-1", v);
			Assert.Contains("data-if-lastused>@HospitalNursingService.UtcToWard(lu).ToString(\"yyyy-MM-dd\", inv)</span><span class=\"hp-num text-nowrap d-block\" dir=\"ltr\">@HospitalNursingService.UtcToWard(lu).ToString(\"HH:mm\", inv)", v);
		}
	}
}
