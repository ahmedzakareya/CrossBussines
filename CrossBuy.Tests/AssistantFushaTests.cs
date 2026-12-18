using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests
{
	// THE ASSISTANT SPEAKS FUSHA (owner rule). Live 2026-12-18 the register act answered «اتفتح ملف…», and the
	// walk-in and triage steps said «اختار… بتتحجز… بتاخد… لو… محتاجاه». Every Arabic text an act, a page or a
	// question handler shows is written as AskText.Of("<Arabic>", …); this reads the Arabic half of every one under
	// BL/Platform/Ai and refuses the colloquial forms below. What a PERSON may type (keywords, the vocabulary,
	// examples kept for matching) is not shown, and stays out of this.
	public class AssistantFushaTests
	{
		private static readonly Regex ShownArabic = new(@"AskText\.Of\(\s*\$?@?""((?:[^""\\]|\\.)*)""", RegexOptions.Compiled);

		// Whole words only. Each is colloquial wherever it appears; a Fusha word that merely starts the same way
		// («بتاريخ», «مشروع», «اتصال») is not matched.
		private static readonly string[] Colloquial =
		{
			"إيه", "ايه", "اللي", "عشان", "علشان", "كده", "كدا", "دلوقتي", "ازاي", "إزاي", "مش", "فين", "برضه", "برضو",
			"الجاية", "الجاي", "محتاجاه",
			"اتفتح", "اتفتحش", "اتضاف", "اتضافت", "اتسجل", "اتسجّل", "اتحجز", "اتلغى", "اتلغت",
			"بتتحجز", "بتاخد", "بياخد", "بتظهر", "بيظهر", "بتتسجل", "بتتسجّل", "بيتحرك", "هيتحجز", "هيظهر",
		};

		private static readonly Regex Word = new(@"[\u0621-\u064A\u0670\u0651]+", RegexOptions.Compiled);

		public static IEnumerable<string> ColloquialIn(string text)
			=> Word.Matches(text).Select(m => m.Value).Where(w => Colloquial.Contains(w, StringComparer.Ordinal));

		private static string AiFolder()
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "CrossBuy", "BL", "Platform", "Ai"))) dir = dir.Parent;
			Assert.NotNull(dir);
			return Path.Combine(dir!.FullName, "CrossBuy", "BL", "Platform", "Ai");
		}

		[Fact]
		public void Every_arabic_text_the_assistant_shows_is_fusha()
		{
			var found = new List<string>();
			int read = 0;
			foreach (var file in Directory.EnumerateFiles(AiFolder(), "*.cs", SearchOption.AllDirectories))
			{
				var src = File.ReadAllText(file);
				foreach (Match m in ShownArabic.Matches(src))
				{
					read++;
					foreach (var w in ColloquialIn(m.Groups[1].Value))
						found.Add($"{Path.GetFileName(file)}:{src[..m.Index].Count(c => c == '\n') + 1}: «{w}» in «{m.Groups[1].Value}»");
				}
			}
			// It must have read the acts, or an empty folder would pass.
			Assert.True(read > 500, $"only {read} AskText.Of texts were read");
			Assert.True(found.Count == 0, string.Join("\n", found));
		}

		[Theory]
		[InlineData("اتفتح ملف سلسلة ثانية.", "اتفتح")]
		[InlineData("اختار الطبيب بالاسم — الزيارة الفورية بتتحجز على طبيب بعينه", "بتتحجز")]
		[InlineData("والطبيب لو المرحلة محتاجاه.", "محتاجاه")]
		[InlineData("إيه الأصناف الراكدة؟", "إيه")]
		public void Control_the_scan_does_find_a_colloquial_word(string text, string word)
			=> Assert.Contains(word, ColloquialIn(text));

		[Theory]
		[InlineData("فُتح ملف سلسلة ثانية.")]
		[InlineData("اختر الطبيب بالاسم؛ فالزيارة الفورية تُحجز على طبيب بعينه لأنها تأخذ وقتًا من جدوله.")]
		[InlineData("ستُنشأ الفاتورة بتاريخ اليوم بترتيب الخدمات ومشروع الصيانة عبر الاتصال.")]
		public void Control_fusha_is_not_flagged(string text)
			=> Assert.Empty(ColloquialIn(text));
	}
}
