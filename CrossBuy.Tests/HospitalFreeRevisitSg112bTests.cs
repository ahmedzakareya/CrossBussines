using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CrossBuy.BL;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Platform.Ai.Pages;
using Xunit;

namespace CrossBuy.Tests
{
	// sg112b: two defects the sg112 live proof found.
	//   1. "why is the consultation free on BILL-000125?" was answered by the CONSULTATIONS screen
	//      ("No open consultations…"): billing declared only open and settled bills as its subjects, so
	//      the word "consultation" carried the question to the other screen. Billing now declares the
	//      free revisit, and must outbid every screen on that question, in both languages.
	//   2. The bill's badge read "Free revisit ofBILL-000124": the theme's badge is a flex box, and a flex
	//      box drops the space before the number. The words sit in one inner span.
	public class HospitalFreeRevisitSg112bTests
	{
		private static int Claim(HashSet<string> said, IPageAi page)
		{
			int best = 0;
			foreach (var subject in page.Subjects)
				foreach (var phrase in AskVocabulary.Of(subject))
					best = Math.Max(best, ArabicLexicon.Weigh(said, phrase));
			return best;
		}

		public static IEnumerable<object[]> WhyFree() => new[]
		{
			new object[] { "why is the consultation free on BILL-000125?" },
			new object[] { "why is the consultation free?" },
			new object[] { "لماذا الكشف مجاني في BILL-000125؟" },
			new object[] { "لماذا الكشف مجاني؟" },
		};

		[Theory]
		[MemberData(nameof(WhyFree))]
		public void Billing_outbids_every_screen_on_why_a_consultation_is_free(string question)
		{
			var pages = PageAiInstances.All<IPageAi>();
			var billing = pages.FirstOrDefault(p => string.Equals(p.Page, BillingPage.PageKey, StringComparison.OrdinalIgnoreCase));
			Assert.True(billing != null, "the billing assistant is not registered");
			var said = ArabicLexicon.Said(question);
			int mine = Claim(said, billing!);
			Assert.True(mine > 0, $"billing does not claim «{question}» at all");
			var rivals = pages.Where(p => !string.Equals(p.Page, BillingPage.PageKey, StringComparison.OrdinalIgnoreCase))
				.Select(p => (p.Page, Weight: Claim(said, p))).Where(x => x.Weight >= mine).ToList();
			Assert.True(rivals.Count == 0, $"«{question}» is claimed at {mine} by billing but at least as strongly by: "
				+ string.Join(", ", rivals.Select(r => $"{r.Page}={r.Weight}")));
		}

		[Fact]
		public void Billing_declares_the_free_revisit_it_answers_on()
		{
			var billing = PageAiInstances.All<IPageAi>().First(p => string.Equals(p.Page, BillingPage.PageKey, StringComparison.OrdinalIgnoreCase));
			Assert.Contains(AskVocabulary.FreeRevisit, billing.Subjects);
			Assert.NotEmpty(AskVocabulary.Of(AskVocabulary.FreeRevisit));
		}

		[Fact]
		public void The_free_revisit_badge_keeps_its_words_in_one_span()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			var bill = File.ReadAllText(Path.Combine(d!.FullName, "CrossBuy", "Views", "Hospital", "Bill.cshtml")).Replace("\r\n", "\n");
			Assert.Contains("data-free-revisit-of=\"@paidBill\"><span>@T[\"Free revisit of {0}\"", bill, StringComparison.Ordinal);
			Assert.Contains("+ \"</bdi>\")]</span></span>}", bill, StringComparison.Ordinal);
		}
	}
}
