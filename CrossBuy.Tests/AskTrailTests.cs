using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CrossBuy.BL.Platform.Ai;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace CrossBuy.Tests
{
	// The question trail (AI development plan, phase 0): every question with how it ended, and a useful / not useful
	// mark that only the same company can attach. Files go to a fresh temp folder per test.
	public class AskTrailTests : IDisposable
	{
		private readonly string _dir = Path.Combine(Path.GetTempPath(), "cb-asktrail-" + Guid.NewGuid().ToString("N"));

		private AskTrail Trail() => new(new ConfigurationBuilder()
			.AddInMemoryCollection(new Dictionary<string, string?> { [AskTrail.DirectoryKey] = _dir }).Build());

		private static AskTrailEntry Q(string q, string outcome, int company = 1, string? chosen = null, string? by = null, string? conv = null) =>
			new() { Door = "chat", Page = "acc.receipts", Question = q, Outcome = outcome, CompanyId = company, Chosen = chosen, AnsweredBy = by, Ms = 1200, ConversationId = conv };

		public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

		[Fact]
		public void A_question_is_recorded_and_only_its_own_company_may_mark_it()
		{
			var trail = Trail();
			var id = trail.Record(Q("كم فاتورة مبيعات اليوم؟", AskTrail.Outcomes.Answered, chosen: "acc.salesinvoices", by: "acc.salesinvoices"));
			Assert.False(string.IsNullOrEmpty(id));

			Assert.False(trail.Rate(id, companyId: 2, vote: -1));        // another tenant: refused
			Assert.False(trail.Rate("000000000000", 1, -1));            // unknown id: refused
			Assert.False(trail.Rate(id, 1, 5));                         // only +1 or -1
			Assert.True(trail.Rate(id, 1, -1));
			Assert.Null(trail.Find(id, 2));                             // the rating door reads the line through the company
			Assert.Equal("acc.receipts", trail.Find(id, 1)?.Page);

			var s = trail.Summarise(1);
			Assert.Equal(1, s.Questions);
			Assert.Equal(1, s.Disliked);
			Assert.Equal("كم فاتورة مبيعات اليوم؟", Assert.Single(s.DislikedLines).Question);
			Assert.Equal(0, trail.Summarise(2).Questions);              // nothing leaks into another company's reading
		}

		[Fact]
		public void The_last_mark_wins_and_outcomes_are_counted()
		{
			var trail = Trail();
			var a = trail.Record(Q("ما رصيد الصندوق؟", AskTrail.Outcomes.NoScreen, chosen: "none"));
			trail.Record(Q("ما رصيد الصندوق", AskTrail.Outcomes.NoScreen, chosen: "none"));
			trail.Record(Q("كم موظف عندنا؟", AskTrail.Outcomes.Answered, chosen: "hr.employees", by: "hr.employees"));
			trail.Rate(a, 1, -1);
			trail.Rate(a, 1, 1);

			var s = trail.Summarise(1);
			Assert.Equal(3, s.Questions);
			Assert.Equal(1, s.Liked);
			Assert.Equal(0, s.Disliked);
			Assert.Equal(2, s.ByOutcome[AskTrail.Outcomes.NoScreen]);
			Assert.Equal(1, s.ByOutcome[AskTrail.Outcomes.Answered]);
			var unanswered = Assert.Single(s.Unanswered);                 // the two wordings fold together
			Assert.Equal(2, unanswered.Count);
			Assert.Equal(1200, s.MedianMs);
		}

		[Fact]
		public void Testing_and_empty_input_are_not_recorded()
		{
			var trail = Trail();
			Assert.Equal("", trail.Record(Q("سؤال تجريبي", AskTrail.Outcomes.Answered, conv: AskRefusalLog.ProbeConversationPrefix + "x")));
			Assert.Equal("", trail.Record(Q("  ", AskTrail.Outcomes.Answered)));
			Assert.Equal("", trail.Record(Q("بلا شركة", AskTrail.Outcomes.Answered, company: 0)));
			Assert.Equal(0, trail.Summarise(1).Questions);
		}

		[Fact]
		public void Who_asked_is_never_written()
		{
			var trail = Trail();
			trail.Record(Q("كم فاتورة اليوم؟", AskTrail.Outcomes.Answered));
			var text = string.Join("\n", Directory.GetFiles(_dir).Select(File.ReadAllText));
			Assert.DoesNotContain("employee", text, StringComparison.OrdinalIgnoreCase);
			Assert.DoesNotContain("user", text, StringComparison.OrdinalIgnoreCase);
			Assert.Contains("\"company\":1", text);
		}
	}
}
