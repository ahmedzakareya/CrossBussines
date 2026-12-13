using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace CrossBuy.BL.Platform.Ai
{
	// =================================================================================================
	// THE SECOND READER: before a plan is shown, a larger model is asked one yes/no question —
	// "does carrying out THIS act do what THIS sentence asks?"
	//
	// WHY. The matcher picks an act by its words, and a request the product cannot do yet shares
	// words with one it can: «اعمل قيد يومية من الصندوق للبنك» names a payment's accounts, so it
	// was planned as a payment. The 4B router could not catch this — as a checker it refused 5 of
	// 11 correct requests, mostly Gulf and Egyptian wording. Measured 2026-12-11 on the agent
	// evaluation set, Qwen3-30B-A3B caught 11 of 11 such inventions and kept 10 of 11 correct
	// requests. So that model, and only a model that good, sits here.
	//
	// WHAT IT MAY DO: say NO, and only NO. It cannot choose, add or change an act; the act it is
	// asked about was already chosen by the deterministic matcher from the person's own screen,
	// and authority was already checked. A "no" turns a plan into "not understood", which hands
	// the sentence to the how-to and Ask layers exactly as a sentence no act matched.
	//
	// WHEN IT IS ABSENT IT IS ABSENT. It is a separate engine on its own port (8093 by default),
	// never started by this app: the weights hold about 16 GB and a laptop next to SQL Server
	// cannot carry them all day. No engine answering, a slow answer or anything unreadable gives
	// null, and null changes nothing: the assistant behaves exactly as it did before this file.
	//
	// IT RUNS ON ITS OWN CONNECTION, NOT LocalChat: LocalChat's slot gate is static, so a second
	// instance would make the check queue behind a written reply on the other engine.
	// =================================================================================================
	public interface IActCheck
	{
		/// true = the act does what was asked; false = it does not; null = no checker this turn.
		Task<bool?> AgreesAsync(string sentence, IPageAction act, CancellationToken ct = default);
	}

	public sealed class ActCheckOptions
	{
		/// 0 turns the check off.
		public int Port { get; set; } = 8093;
		/// A plan is waiting behind this; past it, the plan is shown unchecked.
		public int TimeoutSeconds { get; set; } = 20;
	}

	public sealed class ActCheck : IActCheck
	{
		private readonly ActCheckOptions _opt;
		private readonly IHttpClientFactory _http;
		private readonly ILogger<ActCheck>? _log;

		// A checker that is not running is asked about at most once a minute, not on every plan.
		// Per instance: the app holds one (a singleton), and a test's fake engine must not mark
		// another test's engine down.
		private DateTime _downUntilUtc = DateTime.MinValue;

		public ActCheck(ActCheckOptions opt, IHttpClientFactory http, ILogger<ActCheck>? log = null)
		{
			_opt = opt ?? throw new ArgumentNullException(nameof(opt));
			_http = http ?? throw new ArgumentNullException(nameof(http));
			_log = log;
		}

		/// The rules, in English, with no sentence or name from anywhere: only what an act IS
		/// reaches the model, and the person's own sentence.
		public const string Rules =
			"You check one routing decision in a business system. The user's sentence was matched to an ACTION. " +
			"Answer yes if carrying out that action does what the sentence asks. Answer no if the sentence asks for a " +
			"different kind of thing that this action does not do. The sentence may be formal Arabic, Egyptian or Gulf " +
			"dialect, English or a mix; dialect words and politeness do not matter, only what is asked. " +
			"The example only shows the KIND of request the action handles: a different person, day, number, bed or " +
			"wording is still the same kind. Judge the kind of thing asked, not how closely it matches the example. " +
			"Reply with one word: yes or no.";

		public static string Describe(IPageAction act) =>
			$"{act.Title.En}. One example of this kind of request: «{act.Example.Ar}» / {act.Example.En}";

		public async Task<bool?> AgreesAsync(string sentence, IPageAction act, CancellationToken ct = default)
		{
			if (_opt.Port <= 0 || string.IsNullOrWhiteSpace(sentence) || act == null) return null;
			if (DateTime.UtcNow < _downUntilUtc) return null;

			var root = $"http://127.0.0.1:{_opt.Port}";
			var client = _http.CreateClient("actcheck");
			client.Timeout = TimeSpan.FromSeconds(Math.Max(2, _opt.TimeoutSeconds));
			var sw = Stopwatch.StartNew();
			try
			{
				using (var probe = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
				using (var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, probe.Token))
				{
					using var health = await client.GetAsync(root + "/health", linked.Token);
					if (!health.IsSuccessStatusCode) { _downUntilUtc = DateTime.UtcNow.AddMinutes(1); return null; }
				}

				var body = JsonSerializer.Serialize(new
				{
					messages = new object[]
					{
						new { role = "system", content = Rules },
						new { role = "user", content = $"Sentence: {sentence.Trim()}\nAction: {Describe(act)}" },
					},
					max_tokens = 3,
					temperature = 0.0,
					cache_prompt = true,
					// A grammar, not an instruction: the engine cannot answer anything but these two words.
					grammar = "root ::= \"yes\" | \"no\"",
				});
				using var res = await client.PostAsync(root + "/v1/chat/completions",
					new StringContent(body, Encoding.UTF8, "application/json"), ct);
				if (!res.IsSuccessStatusCode) return null;
				using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
				var said = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content")
					.GetString()?.Trim().ToLowerInvariant();
				bool? verdict = said switch { "yes" => true, "no" => false, _ => null };
				_log?.LogInformation("Act check: {Act} → {Verdict} in {Ms} ms.", act.Key, said ?? "?", sw.ElapsedMilliseconds);
				return verdict;
			}
			catch (OperationCanceledException) when (!ct.IsCancellationRequested)
			{
				_log?.LogInformation("Act check timed out after {Ms} ms; the plan is shown unchecked.", sw.ElapsedMilliseconds);
				return null;
			}
			catch (HttpRequestException)
			{
				_downUntilUtc = DateTime.UtcNow.AddMinutes(1);
				return null;
			}
			catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
			{
				return null;
			}
		}
	}
}
