using System.Collections.Generic;
using System.Linq;
using CrossBuy.BL;
using Xunit;

namespace CrossBuy.Tests
{
	// The integrity alert reads as plain Fusha for the person who receives it: no check names or developer formulas
	// (those stay on the integrity screen), and the counted noun agrees with the number. Database-free.
	public class IntegrityAlertTextTests
	{
		[Theory]
		[InlineData(1, "وجد الفحص الدوري فرقًا واحدًا بين")]
		[InlineData(2, "وجد الفحص الدوري فرقين بين")]
		[InlineData(3, "وجد الفحص الدوري 3 فروق بين")]
		[InlineData(4, "وجد الفحص الدوري 4 فروق بين")]
		[InlineData(10, "وجد الفحص الدوري 10 فروق بين")]
		[InlineData(11, "وجد الفحص الدوري 11 فرقًا بين")]
		[InlineData(99, "وجد الفحص الدوري 99 فرقًا بين")]
		[InlineData(100, "وجد الفحص الدوري 100 فرق بين")]
		[InlineData(103, "وجد الفحص الدوري 103 فروق بين")]
		[InlineData(250, "وجد الفحص الدوري 250 فرقًا بين")]   // the noun follows the last part: مئتان وخمسون فرقًا
		[InlineData(300, "وجد الفحص الدوري 300 فرق بين")]
		public void The_Arabic_count_agrees_with_the_number(int n, string start)
		{
			var (titleAr, _, bodyAr, _) = IntegrityCheckService.AlertText(n);
			Assert.StartsWith(start, bodyAr);
			Assert.Equal("تنبيه في مطابقة الحسابات", titleAr);
			Assert.EndsWith("افتح شاشة فحص السلامة لمعرفة التفاصيل.", bodyAr);
		}

		[Fact]
		public void No_developer_wording_and_no_tatweel()
		{
			for (var n = 1; n <= 120; n++)
			{
				var (titleAr, titleEn, bodyAr, bodyEn) = IntegrityCheckService.AlertText(n);
				foreach (var t in new[] { titleAr, titleEn, bodyAr, bodyEn })
				{
					Assert.DoesNotContain("==", t);
					Assert.DoesNotContain("انحراف", t);
					Assert.False(t.Contains('\u0640'), "tatweel in: " + t);   // ordinal: a culture compare ignores tatweel
				}
			}
		}

		[Theory]
		[InlineData(1, "The scheduled check found 1 difference between")]
		[InlineData(4, "The scheduled check found 4 differences between")]
		public void The_English_text_counts_too(int n, string start)
		{
			var (_, titleEn, _, bodyEn) = IntegrityCheckService.AlertText(n);
			Assert.StartsWith(start, bodyEn);
			Assert.Equal("Account reconciliation alert", titleEn);
		}
			// The alert, the integrity screen's header and the manual run count the same thing: failures ABOVE the documented
		// baseline. The measured company-1 run of 2026-12-16 had seven failing checks, four of them above the baseline.
		static IntegrityCheck Fail(string key, decimal actual = 1m) => new() { Key = key, Actual = actual, Ok = false };

		[Fact]
		public void Only_failures_above_the_baseline_are_counted()
		{
			var run = new List<IntegrityCheck>
			{
				Fail("stock_gl", 224155.83m), Fail("grni", 190675m),            // keyed structural debt: known
				Fail("receiptno_dup", 5m),                                       // a pinned count at its baseline: known
				Fail("bin_vs_warehouse", 373m), Fail("ar_sub"), Fail("ap_sub"), Fail("doc_je_status_mismatch"),   // above
				new() { Key = "item_balance", Actual = 0m, Ok = true },          // holding: never counted
			};
			var above = IntegrityCheckService.AboveBaseline(run).Select(c => c.Key).OrderBy(k => k).ToArray();
			Assert.Equal(new[] { "ap_sub", "ar_sub", "bin_vs_warehouse", "doc_je_status_mismatch" }, above);
			Assert.StartsWith("وجد الفحص الدوري 4 فروق", IntegrityCheckService.AlertText(above.Length).BodyAr);
			// the run is "not all ok" exactly when something is above the baseline
			Assert.Equal(above.Length > 0, IntegrityCheckService.BaselineExcess(run) > 0);
		}

		[Fact]
		public void A_pinned_count_that_rises_is_counted_and_one_at_its_baseline_is_not()
		{
			Assert.Empty(IntegrityCheckService.AboveBaseline(new[] { Fail("receiptno_dup", 5m) }));
			Assert.Single(IntegrityCheckService.AboveBaseline(new[] { Fail("receiptno_dup", 7m) }));
			Assert.Single(IntegrityCheckService.AboveBaseline(new[] { Fail("a_new_check") }));
		}
	}
}
