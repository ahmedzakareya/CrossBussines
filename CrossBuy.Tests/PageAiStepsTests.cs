using System;
using System.Collections.Generic;
using System.Linq;
using CrossBuy.BL.Platform.Ai;
using Xunit;

namespace CrossBuy.Tests
{
	/// SEVERAL JOBS IN ONE SENTENCE. The cut is proposed by words and kept only where the screen's own
	/// matcher calls the part an act — the same Pick + IsAnInstruction the planner uses.
	public class PageAiStepsTests
	{
		private static Func<string, bool> ActsOf(string page)
		{
			var open = PageAiInstances.All<IPageAction>()
				.Where(a => string.Equals(a.Page, page, StringComparison.OrdinalIgnoreCase)
					|| a.AlsoOn.Contains(page, StringComparer.OrdinalIgnoreCase))
				.Select(a => ActNaming.Candidate.Of(a)).ToList();
			return words => ActNaming.IsAnInstruction(ActNaming.Pick(words, open), words);
		}

		[Theory]
		[InlineData("انقل صفقة غسيل الأطباق إلى التأهيل وسجل مكالمة مع شركة دلتا بكرة", 2)]
		[InlineData("انقل صفقة غسيل الأطباق إلى التأهيل ثم سجل مكالمة مع شركة دلتا بكرة", 2)]
		[InlineData("انقل صفقة غسيل الأطباق إلى التأهيل، سجل مكالمة مع شركة دلتا بكرة", 2)]
		public void Two_crm_jobs_become_two_steps(string q, int want)
		{
			var steps = PageAssistant.SplitSteps(q, ActsOf("crm.opportunities"));
			Assert.NotNull(steps);
			Assert.Equal(want, steps!.Count);
			Assert.StartsWith("انقل", steps[0]);
			Assert.StartsWith("سجل", steps[1]);
			Assert.DoesNotContain("ثم", steps[0]);
		}

		[Theory]
		[InlineData("انقل صفقة غسيل الأطباق إلى التأهيل")]                       // one job
		[InlineData("أنشئ مهمة: اتصل بالمورد ثم أرسل العرض بكرة")]               // «ثم» inside ONE task's title
		[InlineData("ما المهام المتأخرة ثم ما العاجلة")]                          // questions, not jobs
		[InlineData("")]
		public void One_job_or_none_is_not_split(string q)
		{
			Assert.Null(PageAssistant.SplitSteps(q, ActsOf("crm.opportunities")));
			Assert.Null(PageAssistant.SplitSteps(q, ActsOf("tasks.mine")));
		}

		[Fact]
		public void Two_task_jobs_on_the_task_screen()
		{
			var steps = PageAssistant.SplitSteps("أنشئ مهمة مراجعة العقد بكرة وخلصت مهمة تجهيز التقرير", ActsOf("tasks.mine"));
			Assert.NotNull(steps);
			Assert.Equal(2, steps!.Count);
			Assert.StartsWith("خلصت", steps[1]);
		}
	}
}
