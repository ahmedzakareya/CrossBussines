using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests
{
	// sg68 — the announcements and mail screens say a refusal, or a send that failed, in red on the page (under its field
	// or under the button), never in a toast - error or warning - nor a native alert(). The allow-list is EMPTY. With this
	// the toast sweep covers every module: Tasks, Admin, Calendar, Service, FileManager, Chat, Hospital, Announcements, Comm.
	public class CommNoErrorToastTests
	{
		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return d!.FullName;
		}

		[Theory]
		[InlineData("Announcements")]
		[InlineData("Comm")]
		public void No_screen_raises_a_refusal_toast(string folder)
		{
			var hits = new List<string>();
			foreach (var f in Directory.EnumerateFiles(Path.Combine(Root(), "CrossBuy", "Views", folder), "*.cshtml", SearchOption.AllDirectories))
			{
				var n = Regex.Matches(File.ReadAllText(f), @"CB\.toast\.(error|warning)|toastr\.(error|warning)|toast\('(error|warning)'|(?<![\w.])alert\(|window\.alert\(").Count;
				if (n > 0) hits.Add($"{folder}/{Path.GetFileName(f)}: {n}");
			}
			Assert.True(hits.Count == 0, "A screen raises a refusal toast or a native alert; say it in red on the page instead:\n" + string.Join("\n", hits));
		}

		[Fact]
		public void No_mail_screen_asks_for_two_keys_that_differ_only_by_case()
		{
			// sg70: Compose asked for "New message" and "New Message"; resgen keeps only the first of two keys that differ by
			// case, so the Arabic page showed "New message" in English. One view, one spelling.
			var hits = new List<string>();
			foreach (var f in Directory.EnumerateFiles(Path.Combine(Root(), "CrossBuy", "Views", "Comm"), "*.cshtml"))
			{
				var keys = Regex.Matches(File.ReadAllText(f), @"Localizer\[""([^""]+)""\]").Select(m => m.Groups[1].Value).Distinct().ToList();
				foreach (var g in keys.GroupBy(k => k, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
					hits.Add($"Comm/{Path.GetFileName(f)}: {string.Join(" / ", g)}");
			}
			Assert.True(hits.Count == 0, "A view asks for two keys that differ only by case; one of them is never translated:\n" + string.Join("\n", hits));
		}
	}
}
