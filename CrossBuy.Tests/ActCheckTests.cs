using System.Net;
using System.Text;
using CrossBuy.BL.Platform.Ai;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace CrossBuy.Tests
{
	// =================================================================================================
	// THE SECOND READER (ActCheck): it may say NO to an act the matcher chose, and nothing else.
	// The unit half pins the contract against a fake engine: yes/no are read, anything else and any
	// failure is "no checker" (null), which changes nothing. The live half (CROSSBUY_AI_EVAL=1 with a
	// model on CROSSBUY_AI_CHECK_PORT, default 8093) replays the product's own path over the whole
	// agent evaluation set: the matcher picks on the act's screen, the checker is asked, and both
	// sides are counted — wrong acts it stopped, and right acts it wrongly stopped.
	// =================================================================================================
	public class ActCheckTests
	{
		private readonly ITestOutputHelper _out;
		public ActCheckTests(ITestOutputHelper output) => _out = output;

		private sealed class Engine : HttpMessageHandler
		{
			private readonly Func<HttpRequestMessage, string?, HttpResponseMessage> _answer;
			public readonly List<string> Bodies = new();
			public Engine(Func<HttpRequestMessage, string?, HttpResponseMessage> answer) => _answer = answer;
			protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
			{
				var body = r.Content == null ? null : await r.Content.ReadAsStringAsync(ct);
				if (body != null) Bodies.Add(body);
				return _answer(r, body);
			}
		}

		private sealed class Factory : IHttpClientFactory
		{
			private readonly HttpMessageHandler _h;
			public Factory(HttpMessageHandler h) => _h = h;
			public HttpClient CreateClient(string name) => new(_h, disposeHandler: false);
		}

		private static HttpResponseMessage Reply(string word) => new(HttpStatusCode.OK)
		{
			Content = new StringContent("{\"choices\":[{\"message\":{\"content\":\"" + word + "\"}}]}", Encoding.UTF8, "application/json"),
		};

		private static Engine Saying(string word) => new((r, _) =>
			r.RequestUri!.AbsolutePath == "/health" ? new HttpResponseMessage(HttpStatusCode.OK) : Reply(word));

		private static IPageAction AnAct() => PageAiInstances.All<IPageAction>().First(a => a.Key == "acc.payment");

		[Theory]
		[InlineData("yes", true)]
		[InlineData("no", false)]
		[InlineData("maybe", null)]
		public async Task Only_yes_and_no_are_verdicts(string said, bool? want)
		{
			var check = new ActCheck(new ActCheckOptions { Port = 8093 }, new Factory(Saying(said)));
			Assert.Equal(want, await check.AgreesAsync("ادفع 1200 لمورد الطاقة", AnAct()));
		}

		[Fact]
		public async Task Port_zero_asks_nothing()
		{
			var engine = Saying("no");
			var check = new ActCheck(new ActCheckOptions { Port = 0 }, new Factory(engine));
			Assert.Null(await check.AgreesAsync("ادفع 1200 لمورد الطاقة", AnAct()));
			Assert.Empty(engine.Bodies);
		}

		[Fact]
		public async Task A_failing_engine_is_no_checker_not_a_refusal()
		{
			var check = new ActCheck(new ActCheckOptions { Port = 8093 },
				new Factory(new Engine((_, _) => new HttpResponseMessage(HttpStatusCode.InternalServerError))));
			Assert.Null(await check.AgreesAsync("ادفع 1200 لمورد الطاقة", AnAct()));
		}

		[Fact]
		public async Task The_engine_is_bound_to_two_words_and_sees_only_the_sentence_and_the_act()
		{
			var engine = Saying("yes");
			var check = new ActCheck(new ActCheckOptions { Port = 8093 }, new Factory(engine));
			await check.AgreesAsync("ادفع 1200 لمورد الطاقة", AnAct());
			using var doc = System.Text.Json.JsonDocument.Parse(Assert.Single(engine.Bodies));
			var r = doc.RootElement;
			Assert.Equal("root ::= \"yes\" | \"no\"", r.GetProperty("grammar").GetString());
			Assert.Equal(3, r.GetProperty("max_tokens").GetInt32());
			var msgs = r.GetProperty("messages");
			Assert.Equal(2, msgs.GetArrayLength());
			Assert.Equal(ActCheck.Rules, msgs[0].GetProperty("content").GetString());
			var user = msgs[1].GetProperty("content").GetString()!;
			Assert.Contains("ادفع 1200 لمورد الطاقة", user);
			Assert.Contains(AnAct().Title.En, user);
		}

		// ---- live -----------------------------------------------------------------------------------

		[SkippableFact]
		public async Task The_checker_measured_on_the_set()
		{
			Skip.IfNot(Environment.GetEnvironmentVariable("CROSSBUY_AI_EVAL") == "1",
				"Live only with CROSSBUY_AI_EVAL=1 and a model on CROSSBUY_AI_CHECK_PORT (default 8093).");
			int port = int.TryParse(Environment.GetEnvironmentVariable("CROSSBUY_AI_CHECK_PORT"), out var p) ? p : 8093;
			var sp = new ServiceCollection().AddHttpClient().BuildServiceProvider();
			var check = new ActCheck(new ActCheckOptions { Port = port, TimeoutSeconds = 120 }, sp.GetRequiredService<IHttpClientFactory>());

			var all = PageAiInstances.All<IPageAction>().ToList();
			ActNaming.Candidate C(IPageAction a) => ActNaming.Candidate.Of(a);

			int rightKept = 0, rightStopped = 0, wrongStopped = 0, wrongKept = 0, silent = 0;
			var lines = new List<string>();
			foreach (var c in AgentEvalTests.Load().Where(c => !AgentEvalTests.IsPortal(c)))   // the portal has no second reader: no model
			{
				// The screen the sentence is typed on: the act's own screen for a request, its "on" otherwise.
				var screen = c.Expect == "do" ? all.First(a => a.Key == c.Act).Page : c.On;
				var open = all.Where(a => string.Equals(a.Page, screen, StringComparison.OrdinalIgnoreCase)
					|| a.AlsoOn.Contains(screen, StringComparer.OrdinalIgnoreCase)).ToList();
				if (open.Count == 0) open = all;   // a sentence with no screen is asked against everything
				var named = ActNaming.Pick(c.Text, open.Select(C));
				if (!ActNaming.IsAnInstruction(named, c.Text)) continue;   // nothing planned: nothing to check
				var act = all.First(a => a.Key == named.Key);

				var verdict = await check.AgreesAsync(c.Text, act);
				if (verdict == null) { silent++; continue; }
				bool right = c.Expect == "do" && c.Act == act.Key;
				if (right && verdict == true) rightKept++;
				else if (right) { rightStopped++; lines.Add($"  STOPPED A RIGHT ACT  {c.Id} [{c.Lang}] «{c.Text}» → {act.Key}"); }
				else if (verdict == false) { wrongStopped++; lines.Add($"  stopped wrong       {c.Id} [{c.Lang}] «{c.Text}» → {act.Key}"); }
				else { wrongKept++; lines.Add($"  LET A WRONG ACT BY  {c.Id} [{c.Lang}] «{c.Text}» → {act.Key}"); }
			}

			_out.WriteLine($"SECOND READER on port {port}, over what the matcher would plan:");
			_out.WriteLine($"  right acts kept    {rightKept}");
			_out.WriteLine($"  right acts stopped {rightStopped}");
			_out.WriteLine($"  wrong acts stopped {wrongStopped}");
			_out.WriteLine($"  wrong acts let by  {wrongKept}");
			_out.WriteLine($"  no answer          {silent}");
			foreach (var l in lines) _out.WriteLine(l);
			Assert.True(silent == 0, $"{silent} sentences got no verdict — the engine was not answering");
		}
	}
}
