using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests
{
	// sg62 — an accounting screen says a refusal in red where it belongs (under its field, or at the top of its form),
	// never in an error toast that vanishes. The allow-list is EMPTY: a new error toast in these folders is a regression.
	// (37 other views elsewhere still raise one; they are not accounting screens and are not claimed here.)
	public class AccountingNoErrorToastTests
	{
		private static readonly string[] Folders = { "Accounting", "Currency", "Cheques" };
		private static readonly HashSet<string> Allowed = new();   // empty on purpose

		[Fact]
		public void No_accounting_screen_raises_an_error_toast()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			var hits = new List<string>();
			foreach (var folder in Folders)
			{
				var dir = Path.Combine(d!.FullName, "CrossBuy", "Views", folder);
				Assert.True(Directory.Exists(dir), dir);
				foreach (var f in Directory.EnumerateFiles(dir, "*.cshtml", SearchOption.AllDirectories))
				{
					var name = folder + "/" + Path.GetFileName(f);
					if (Allowed.Contains(name)) continue;
					var n = Regex.Matches(File.ReadAllText(f), @"CB\.toast\.error|toastr\.error").Count;
					if (n > 0) hits.Add($"{name}: {n}");
				}
			}
			Assert.True(hits.Count == 0, "An accounting screen raises an error toast; say it in red on the form instead:\n" + string.Join("\n", hits));
		}

		[Fact]
		public void An_unbalanced_journal_is_said_at_the_top_of_its_form()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			var v = File.ReadAllText(Path.Combine(d!.FullName, "CrossBuy", "Views", "Accounting", "CreateJournal.cshtml"));
			Assert.Contains("id=\"jeFormError\"", v);
			Assert.Contains("jeErr.textContent = why; jeErr.classList.remove('d-none');", v);
		}

		[Fact]
		public void A_refused_currency_edit_comes_back_as_an_edit_not_a_new_currency()
		{
			// the shared reopen skips hidden fields; without its id back, saving again would ADD a second currency
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			var v = File.ReadAllText(Path.Combine(d!.FullName, "CrossBuy", "Views", "Currency", "Currencies.cshtml"));
			Assert.Contains("var t=@Html.Raw(rf.TypedJson(\"currency\") ?? \"null\"); if(!t||!t.id||t.id==='0') return;", v);
			Assert.Contains("v('f_id',t.id);", v);
			Assert.Contains("@await Html.PartialAsync(\"_FormRefusalReopen\", (\"currency\", \"mNew\"))", v);
			var c = File.ReadAllText(Path.Combine(d.FullName, "CrossBuy", "Controllers", "CurrencyController.cs"));
			Assert.Contains("var typed = new { id, code, symbol, name, nameEn, decimalPlaces, cashStep };", c);   // sg99: the smallest coin comes back too
		}
	}
}
