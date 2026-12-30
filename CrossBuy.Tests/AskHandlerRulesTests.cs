using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.Models.Context;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests
{
	// WHAT WE OWE IS NOT WHAT WE ARE OWED (live 2026-12-30): «كم الذمم الدائنة علينا؟» was answered with the customers'
	// open balance because both say «الذمم». A handler's NotWhen phrases keep it from being offered at all.
	public class AskHandlerRulesTests
	{
		private static AskOpenReceivablesHandler Receivables() =>
			new(new CrossDbContext(new DbContextOptionsBuilder<CrossDbContext>()
				.UseSqlServer("Server=none.invalid;Database=none;Integrated Security=true").Options));

		[Theory]
		[InlineData("كم الذمم الدائنة علينا؟", true)]
		[InlineData("كم دفعة استلمناها من العملاء امبارح؟", true)]
		[InlineData("how much do we owe suppliers?", true)]
		[InlineData("كم المستحق على العملاء؟", false)]
		[InlineData("مين العملاء اللي عليهم فلوس؟", false)]
		[InlineData("How much do customers owe us?", false)]
		public void The_receivables_handler_is_ruled_out_by_payables_and_received_words(string said, bool ruledOut) =>
			Assert.Equal(ruledOut, AskHandlerRules.RuledOut(Receivables(), said));

		[Fact]
		public async Task The_keyword_resolver_never_sees_a_ruled_out_handler()
		{
			var handlers = new List<IAskHandler> { Receivables() };
			var eligible = handlers.Where(h => !AskHandlerRules.RuledOut(h, "كم الذمم الدائنة علينا؟")).ToList();
			var choice = await new KeywordIntentResolver().ChooseAsync("كم الذمم الدائنة علينا؟", eligible);
			Assert.Null(choice.Intent);
			var kept = await new KeywordIntentResolver().ChooseAsync("كم الذمم على العملاء؟", handlers);
			Assert.Equal(AskOpenReceivablesHandler.IntentId, kept.Intent);
		}
	}
}
