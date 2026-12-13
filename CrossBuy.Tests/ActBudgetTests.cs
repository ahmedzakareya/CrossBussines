using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Claims;
using CrossBuy.BL.Platform.Ai;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace CrossBuy.Tests
{
	// =================================================================================================
	// THE THREE THINGS A CONFIRM BUTTON CANNOT DO.
	//
	// Every act is shown and confirmed before it runs. That is a check on ONE act, and the failures
	// it does not cover are all about the second one and the four hundredth: the same wrong plan
	// confirmed once and replayed, an agent that would not stop when told, a person four cards into
	// an episode who is no longer reading the fifth.
	//
	// None of the three controls here asks a human anything, which is the whole point of them. So
	// they are tested by making each one FIRE — a test that only ever watched them permit would be
	// green on a build where they had been deleted.
	// =================================================================================================
	public class ActBudgetTests : IDisposable
	{
		private readonly string _root = Path.Combine(Path.GetTempPath(), "cb-budget-" + Guid.NewGuid().ToString("N"));

		public ActBudgetTests() => Directory.CreateDirectory(_root);

		public void Dispose()
		{
			try { Directory.Delete(_root, true); } catch { }
		}

		private (ActBudget Budget, ActBudgetOptions Options) Make(string who = "nurse1")
		{
			var http = new HttpContextAccessor
			{
				HttpContext = new DefaultHttpContext
				{
					User = new ClaimsPrincipal(new ClaimsIdentity(
						new[] { new Claim(ClaimTypes.Name, who) }, "test")),
				},
			};
			var opt = new ActBudgetOptions { PerPersonPerHour = 3, RepeatWindowSeconds = 180 };
			var env = new Env { ContentRootPath = _root };
			return (new ActBudget(opt, new MemoryCache(new MemoryCacheOptions()), http, env), opt);
		}

		private static Dictionary<string, string?> Values(params string[] kv)
		{
			var d = new Dictionary<string, string?>(StringComparer.Ordinal);
			for (var i = 0; i + 1 < kv.Length; i += 2) d[kv[i]] = kv[i + 1];
			return d;
		}

		[Fact]
		public void A_file_on_disk_stops_every_act_without_the_assistant_s_cooperation()
		{
			var (budget, opt) = Make();
			var values = Values("patient", "7", "bay", "4");

			// Nothing is wrong yet.
			Assert.Null(budget.Refuse("er.bay", values));

			// An administrator halts it. No sign-in, no screen, no restart, and nothing inside the
			// assistant is asked whether it agrees — which is the property a stop routed through
			// the thing being stopped does not have.
			var stop = Path.Combine(_root, opt.StopFile.Replace('/', Path.DirectorySeparatorChar));
			Directory.CreateDirectory(Path.GetDirectoryName(stop)!);
			File.WriteAllText(stop, "halted by the test");

			var refused = budget.Refuse("er.bay", values);
			Assert.NotNull(refused);
			Assert.Equal("stopped", refused!.Code);

			// AND IT LETS GO AGAIN. A stop nobody can lift is an outage, not a control.
			File.Delete(stop);
			Assert.Null(budget.Refuse("er.bay", values));
		}

		[Fact]
		public void The_same_act_with_the_same_values_does_not_run_twice_in_a_row()
		{
			var (budget, _) = Make();
			var same = Values("patient", "7", "amount", "20.000");

			Assert.Null(budget.Refuse("billing.collect", same));
			budget.Did("billing.collect", same);

			var again = budget.Refuse("billing.collect", same);
			Assert.NotNull(again);
			Assert.Equal("repeat", again!.Code);

			// A DIFFERENT PATIENT IS DIFFERENT WORK. If this refused too, a desk collecting from a
			// queue of people would be stopped at the second one, and the control would be removed
			// within a day for being useless.
			Assert.Null(budget.Refuse("billing.collect", Values("patient", "8", "amount", "20.000")));

			// So is a different amount for the same patient — a correction, not a repeat.
			Assert.Null(budget.Refuse("billing.collect", Values("patient", "7", "amount", "25.000")));
		}

		[Fact]
		public void One_person_cannot_have_the_assistant_run_more_than_the_ceiling_in_an_hour()
		{
			var (budget, opt) = Make();

			// Distinct work each time, so nothing is stopped by the repeat rule and the CEILING is
			// what is being measured rather than the duplicate check standing in for it.
			for (var i = 0; i < opt.PerPersonPerHour; i++)
			{
				var v = Values("patient", i.ToString());
				Assert.Null(budget.Refuse("frontdesk.arrive", v));
				budget.Did("frontdesk.arrive", v);
			}

			var over = budget.Refuse("frontdesk.arrive", Values("patient", "99"));
			Assert.NotNull(over);
			Assert.Equal("ceiling", over!.Code);

			// IT IS A CEILING ON THE ASSISTANT, NOT ON THE PERSON. Another person at another desk
			// is unaffected — a shared bucket would turn one runaway into a hospital-wide outage.
			var (other, _) = Make("nurse2");
			Assert.Null(other.Refuse("frontdesk.arrive", Values("patient", "99")));
		}

		[Fact]
		public void A_failed_act_does_not_spend_the_hour()
		{
			// THE LOOP THAT RENAMED EVERY FILE WAS A LOOP OF SUCCESSES, but a loop of FAILURES is
			// the cheaper mistake to make in code: counting only what the caller reports as done is
			// what keeps a retry storm from being invisible to the ceiling. PageAssistant calls Did
			// only when done.Ok, and this states that the budget itself counts nothing on its own.
			var (budget, opt) = Make();
			for (var i = 0; i < opt.PerPersonPerHour * 3; i++)
				Assert.Null(budget.Refuse("frontdesk.arrive", Values("patient", i.ToString())));
		}

		[Fact]
		public void Nothing_is_counted_for_a_caller_with_no_signed_in_person()
		{
			// Not a loophole: an unauthenticated caller never reaches an act, because authority is
			// re-derived at run and refuses first. Counting them would put every such request into
			// one shared bucket keyed by nobody, which is the shape that turns a probe into an
			// outage for real people.
			var http = new HttpContextAccessor { HttpContext = new DefaultHttpContext() };
			var budget = new ActBudget(new ActBudgetOptions { PerPersonPerHour = 1 },
				new MemoryCache(new MemoryCacheOptions()), http, new Env { ContentRootPath = _root });

			for (var i = 0; i < 5; i++)
			{
				Assert.Null(budget.Refuse("frontdesk.arrive", Values("patient", "1")));
				budget.Did("frontdesk.arrive", Values("patient", "1"));
			}
		}

		private sealed class Env : IHostEnvironment
		{
			public string ApplicationName { get; set; } = "CrossBuy.Tests";
			public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
			public string ContentRootPath { get; set; } = "";
			public string EnvironmentName { get; set; } = "Test";
		}
	}
}
