using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests
{
	// The integrity screen shows each check's name to an accountant, so the name is a sentence, not a formula:
	// «رصيد دفتر الموردين يساوي حساب الموردين في الدفاتر العامة», not «حساب الموردين == دفتر الموردين المساعد».
	// The names are literals inside IntegrityCheckService.RunAsync, which needs a database to run, so this reads
	// them from the source. It also pins how many there are, so a new check cannot arrive unread.
	public class IntegrityCheckNamesTests
	{
		static readonly Regex NamePair = new(@"NameAr\s*=\s*""([^""]*)""\s*,\s*NameEn\s*=\s*""([^""]*)""", RegexOptions.Compiled);

		static (string Ar, string En)[] Names()
		{
			var src = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "BL", "IntegrityCheckService.cs"));
			return NamePair.Matches(src).Select(m => (m.Groups[1].Value, m.Groups[2].Value)).ToArray();
		}

		[Fact]
		public void Every_check_has_a_name_in_both_languages()
		{
			var names = Names();
			Assert.Equal(32, names.Length);
			Assert.All(names, n => { Assert.False(string.IsNullOrWhiteSpace(n.Ar)); Assert.False(string.IsNullOrWhiteSpace(n.En)); });
		}

		[Fact]
		public void No_check_name_is_a_formula_or_a_ticket_code()
		{
			// operators, set symbols, ticket numbers and the developer abbreviations the screen used to print
			var banned = new[] { "==", "=", "≠", "Σ", "HM-", "GRNI", "COGS", "WIP", "ترمينال", "(counted", "(معدود", "معدودة)", ">" };
			foreach (var (ar, en) in Names())
				foreach (var t in new[] { ar, en })
				{
					foreach (var b in banned) Assert.False(t.Contains(b, StringComparison.Ordinal), $"«{b}» in: {t}");
					Assert.False(t.Contains('ـ'), "tatweel in: " + t);
				}
		}

		[Fact]
		public void The_Arabic_name_has_no_Latin_words()
		{
			foreach (var (ar, _) in Names())
				Assert.False(Regex.IsMatch(ar, "[A-Za-z]"), "Latin text in the Arabic name: " + ar);
		}

		static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return d?.FullName ?? throw new InvalidOperationException("repo root not found");
		}
	}
}
