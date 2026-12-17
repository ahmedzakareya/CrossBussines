using System;
using System.IO;
using System.Linq;
using CrossBuy.BL.Platform.Ai;
using Xunit;

namespace CrossBuy.Tests
{
	/// A reading that ran past its limit is explained by the service's real state (ReaderReadiness), never by a
	/// standing guess. It used to say «الذاكرة ممتلئة» on every time-out, also with 15 GB free while the reading model
	/// loaded for the first time (2026-12-18). DB-free: strings only, plus the view read from source.
	public class ReaderReadinessTests
	{
		private static readonly ReaderReadiness.State Cold = new("cold", false);
		private static readonly ReaderReadiness.State Answering = new("answering", false);
		private static readonly ReaderReadiness.State Short = new("answering", true);

		[Fact]
		public void A_model_that_was_cold_before_the_read_was_starting()
		{
			Assert.Equal(ReaderReadiness.Starting, ReaderReadiness.TimeoutCode(Cold, Answering));
			Assert.Equal(ReaderReadiness.Starting, ReaderReadiness.TimeoutCode(Cold, null));
		}

		[Fact]
		public void The_memory_sentence_only_when_the_service_says_memory_is_short()
		{
			Assert.Equal(ReaderReadiness.Slow, ReaderReadiness.TimeoutCode(Answering, Short));
			Assert.Equal(ReaderReadiness.Slow, ReaderReadiness.TimeoutCode(Short, null));
			Assert.NotEqual(ReaderReadiness.Slow, ReaderReadiness.TimeoutCode(Answering, Answering));
			Assert.NotEqual(ReaderReadiness.Slow, ReaderReadiness.TimeoutCode(Short, Answering));   // it recovered: no claim
		}

		[Fact]
		public void Otherwise_no_cause_is_claimed()
		{
			Assert.Equal(ReaderReadiness.Late, ReaderReadiness.TimeoutCode(Answering, Answering));
			Assert.Equal(ReaderReadiness.Late, ReaderReadiness.TimeoutCode(null, null));
		}

		[Theory]
		[InlineData("{\"vision\":\"cold\",\"freeMb\":15681,\"visionNeedsMb\":3000,\"slow\":false}", "cold", false)]
		[InlineData("{\"vision\":\"answering\",\"freeMb\":900,\"slow\":true,\"llm\":{\"state\":\"error\"}}", "answering", true)]
		public void The_services_answer_is_read_as_it_is_written(string json, string vision, bool slow)
			=> Assert.Equal(new ReaderReadiness.State(vision, slow), ReaderReadiness.Parse(json));

		[Theory]
		[InlineData(null)]
		[InlineData("")]
		[InlineData("not json")]
		[InlineData("{\"status\":\"ok\"}")]
		[InlineData("[1,2]")]
		public void Anything_else_is_unknown(string? json) => Assert.Null(ReaderReadiness.Parse(json));

		// ---- the screen says each one ---------------------------------------------------------------------

		private static string Source(params string[] parts)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CrossBuy.sln"))) dir = dir.Parent;
			Assert.NotNull(dir);
			return File.ReadAllText(Path.Combine(new[] { dir!.FullName, "CrossBuy" }.Concat(parts).ToArray()));
		}

		[Fact]
		public void The_controller_asks_before_the_read_and_says_the_code_it_works_out()
		{
			var c = Source("Controllers", "AiInvoiceReaderController.cs");
			var before = c.IndexOf("ReaderReadiness.ProbeAsync(", StringComparison.Ordinal);
			var post = c.IndexOf("CommAi.PostAsync(", StringComparison.Ordinal);
			Assert.True(before > 0 && post > before, "the state is read before the reading is sent");
			Assert.Contains("ReaderReadiness.TimeoutCode(before,", c);
			Assert.DoesNotContain("code = slow ? \"slow\"", c);
		}
	}
}
