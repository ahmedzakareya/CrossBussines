using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace CrossBuy.BL.Platform.Ai
{
	// =================================================================================================
	// THE MODEL ON THIS MACHINE, AND NOWHERE ELSE.
	//
	// Owner, 2026-12-03: «ممنوع تستخدم اي شئ خارجي». Absolute, and the reason is the data: this
	// assistant phrases rows about patients — who is waiting, for which clinic, with what allergy.
	// A sentence composed off-premises is that data off-premises, whatever a provider's contract
	// says. So there is one engine, it is llama.cpp's own server, and it is bound to loopback.
	//
	// WHY .NET TALKS TO IT DIRECTLY instead of through the Python service next door. That service's
	// written contract is that NO ROWS cross to it — "the question, the surface code, its column
	// names and labels. No rows, no figures, no identity." That rule is worth keeping, and this
	// needs the opposite: the rows ARE what the model must be given to write from. So the rows go
	// from .NET to a local process over 127.0.0.1 and never enter the service that promised not to
	// hold them. One fewer hop, and one contract left intact.
	//
	// IT STREAMS, AND THAT IS NOT A FLOURISH. Measured on this machine (Intel Arc 140T, Qwen3-4B
	// Q4_K_M, Vulkan): a two-line Arabic reply is 46 tokens in 7.2 seconds — 6.4 tokens a second.
	// Waiting seven seconds at a blank box reads as broken; the same seven seconds with words
	// appearing reads as thinking. On this hardware streaming is the difference between a feature
	// and a complaint.
	//
	// THE FLOOR NEVER MOVES. Every caller of this has a deterministic answer already in hand. If
	// the engine is missing, busy, slow or wrong, the caller shows that answer. A faster path must
	// never be the reason the assistant stops answering.
	// =================================================================================================

	/// One turn of a conversation, in the shape the engine expects.
	public sealed record ChatTurn(string Role, string Content)
	{
		public const string System = "system", User = "user", Assistant = "assistant";
	}

	public interface ILocalChat
	{
		/// True when the engine is up NOW. Asked without starting it: a request path must never
		/// block on a model loading onto the card, which takes the better part of a minute.
		bool Ready { get; }

		/// Starts the engine in the background if it is not up. Returns immediately.
		void WarmUp();

		/// <summary>The reply, token by token. Ends silently on any failure — the caller falls back.</summary>
		/// <param name="exact">
		/// TRUE WHEN THE ANSWER IS A CHOICE, NOT PROSE.
		///
		/// Routing picks one id from a closed list, and there is nothing creative about it: the
		/// same sentence must give the same answer every time, or the same question answers
		/// differently on Tuesday. Prose is the opposite — a little variation reads as natural.
		/// So a routing call asks for temperature 0, and a written reply keeps its warmth.
		/// </param>
		IAsyncEnumerable<string> StreamAsync(IReadOnlyList<ChatTurn> turns, int maxTokens,
			CancellationToken ct = default, bool exact = false);

		/// <summary>ONE ANSWER, IN A SHAPE THE ENGINE IS NOT ABLE TO LEAVE.</summary>
		/// <remarks>
		/// WHY THIS IS NOT "ASK IT FOR JSON AND HOPE". llama.cpp converts a JSON schema into a
		/// grammar and applies it WHILE DECODING: at every token, the tokens that could not
		/// continue a valid document are removed before anything is sampled. So a field that was
		/// never declared cannot appear, a closed list cannot be answered off-list, and there is
		/// no "the model forgot the closing brace" case to parse around. The schema is a wall,
		/// not an instruction — and an instruction is the one thing a model may quietly ignore.
		///
		/// WHAT IT STILL DOES NOT GUARANTEE, and why the caller checks afterwards anyway: a
		/// grammar constrains the SHAPE of the answer and says nothing about its TRUTH. "name":
		/// "Fatima" is perfectly valid against the schema when nobody said Fatima. That is the
		/// reader's rule to enforce, not the engine's — see PageReader and the grounding rule.
		///
		/// Returns null for every failure: not configured, cold, slow, non-200, unparseable.
		/// Null means the caller keeps the answer it already had.
		/// </remarks>
		Task<string?> FillAsync(IReadOnlyList<ChatTurn> turns, string jsonSchema, int maxTokens,
			CancellationToken ct = default);
	}

	public sealed class LocalChatOptions
	{
		/// The llama.cpp server binary. "off" keeps the assistant on its deterministic answers.
		public string Executable { get; set; } = @"C:\CrossBuy\engines\llama-b12211-vulkan\llama-server.exe";
		/// <summary>The weights. The engine is started on these by the app itself.</summary>
		/// <remarks>
		/// UD-Q8_K_XL, NOT Q4_K_M, AND THE REASON IS NOT WHAT IT LOOKS LIKE.
		///
		/// It was swapped because the owner asked for the better weights, and it stays because it is
		/// not worse. It should be said plainly that it was not measurably BETTER either. Both quants
		/// were run through the same eight Arabic questions on the live screen, before and after a
		/// prompt fix, and they scored the same on both things that could be scored: prose that
		/// contradicts its own rows, and colloquial echoed into a reply that must be Fusha. The
		/// defects were in the PROMPT — Fusha was asked for in a sentence about tone while the
		/// numbered binding rules said nothing about language, and a 4B model follows the numbered
		/// list. Fixing that took the false disclaimers from 1 in 7 to 0 and halved the dialect echo,
		/// on BOTH quantisations equally. See AssistantChat.SystemPrompt.
		///
		/// No speed claim is made in either direction. The same eight questions on the same weights
		/// with the same prompt took 37s, 56s and 112s across runs — warm-up, the circuit breaker
		/// re-opening after an engine restart, and a shared-memory GPU swamp any difference between
		/// the two files. A number that moves by 3x between runs cannot settle a 20% question.
		///
		/// The Q4_K_M file is still on disk beside this one. Reverting is this line.
		/// </remarks>
		public string ModelPath { get; set; } = @"C:\CrossBuy\wt-pb-cycle-01\crossbuy_ai\models\Qwen3-4B-Instruct-2507-UD-Q8_K_XL.gguf";
		public int Port { get; set; } = 8091;
		/// Layers on the card. 99 means "all of them"; 0 would be the CPU.
		public int GpuLayers { get; set; } = 99;
		public int Context { get; set; } = 8192;
		/// How long one reply may take before the caller gives up and shows the deterministic one.
		public int ReplyTimeoutSeconds { get; set; } = 90;

		/// <summary>How long READING ONE SENTENCE may take before its answer is abandoned.</summary>
		/// <remarks>
		/// Far shorter than a written reply, and for a different reason. A reply is read as it
		/// arrives, so ninety seconds of words is ninety seconds of something happening. Reading
		/// the fields out of a sentence shows NOTHING until it finishes — the person is looking at
		/// a spinner — and there is a complete deterministic answer waiting behind it. Past this,
		/// that answer is worth more than a better one.
		/// </remarks>
		public int ReadTimeoutSeconds { get; set; } = 25;

		/// <summary>How many requests the engine may work on at once — its slots, and ours.</summary>
		/// <remarks>
		/// ONE NUMBER FOR BOTH SIDES, because two would drift and the drift is invisible. This is
		/// passed to llama-server as --parallel AND used to size the gate in front of it, so the
		/// queue this process allows can never be longer than the engine can serve.
		/// </remarks>
		public int Slots { get; set; } = 1;

		/// <summary>The engine's host-memory prompt cache, in MiB (llama-server --cache-ram). 0 turns it off.</summary>
		/// <remarks>
		/// OFF BY DEFAULT, MEASURED 2026-12-30. On this machine the card shares system memory, and before every request
		/// the engine copied the slot's ~420 MiB state into that cache: about 3 s a request, more than the 1.4 s the
		/// answer itself took. Each slot already keeps its own prompt, which is all the screen chooser needs.
		/// </remarks>
		public int CacheRamMiB { get; set; } = 0;

		/// <summary>How long a caller may wait for a slot before giving up on the model.</summary>
		/// <remarks>
		/// WHY THERE IS A LIMIT AT ALL. llama-server cannot say "busy": its deferred queue is an
		/// unconditional push_back with no cap, no 429 and no 503, and a queued request's
		/// connection is held open with nothing written to it. With one slot, the tenth person to
		/// ask a question waits for nine full replies while looking at a spinner that is
		/// indistinguishable from a hang — and then the client's own timeout fires while the engine
		/// carries on working on something nobody is waiting for any more.
		///
		/// So the wait is bounded HERE, where there is somewhere better to go: every path that
		/// calls the model has a written, deterministic answer behind it. Past this many seconds
		/// that answer is worth more than a better one that is still queued.
		/// </remarks>
		public int QueueWaitSeconds { get; set; } = 20;
	}

	public sealed class LocalChat : ILocalChat, IDisposable
	{
		private readonly LocalChatOptions _opt;
		private readonly IHttpClientFactory _http;
		private readonly ILogger<LocalChat> _log;

		private static readonly object Gate = new();
		private static Process? _engine;

		// ---- THE QUEUE THIS PROCESS IS WILLING TO FORM ------------------------------------------------
		//
		// llama-server has no admission control of any kind: its deferred queue is an unconditional
		// push_back, there is no cap, no 429, no 503 and no Retry-After, and the server's own read
		// timeout is an hour. Give it a thousand requests against one slot and it will take all of
		// them, hold every connection open with nothing written, and keep computing replies long
		// after the browsers that asked for them have given up. Goodput collapses while the card
		// stays pinned at 100%, and every health check reports a cheerful 200 the whole time.
		//
		// Nobody owned that. This is where it is owned: the gate is sized to the engine's own slot
		// count, a caller waits a bounded time for a place, and past that the turn is answered by
		// the deterministic sentence that was always waiting behind it. A slightly plainer answer
		// now beats a better one that is still in a queue nobody can see the length of.
		//
		// STATIC, because the engine is: one process on one card, however many scopes this class
		// is resolved in.
		private static SemaphoreSlim? _slots;
		private static int _slotCount;

		private static SemaphoreSlim SlotsFor(int count)
		{
			if (_slots is { } s && _slotCount == count) return s;
			lock (Gate)
			{
				if (_slots is { } again && _slotCount == count) return again;
				_slotCount = Math.Max(1, count);
				return _slots = new SemaphoreSlim(_slotCount, _slotCount);
			}
		}

		/// <summary>A place at the engine, or null when the wait was longer than it is worth.</summary>
		private async Task<IDisposable?> TakeSlotAsync(int waitSeconds, CancellationToken ct)
		{
			var gate = SlotsFor(_opt.Slots);
			if (await gate.WaitAsync(TimeSpan.FromSeconds(Math.Max(1, waitSeconds)), ct).ConfigureAwait(false))
				return new Slot(gate);

			// NOT AN ERROR, AND NOT SILENT. The caller has a written answer; this is the line that
			// says the model was skipped because it was busy rather than because it was broken,
			// which are the two things a quiet fallback makes indistinguishable.
			_log?.LogInformation("The local model was busy for {Wait}s; this turn is answered without it.", waitSeconds);
			return null;
		}

		private sealed class Slot : IDisposable
		{
			private SemaphoreSlim? _held;
			public Slot(SemaphoreSlim held) => _held = held;
			public void Dispose() { System.Threading.Interlocked.Exchange(ref _held, null)?.Release(); }
		}
		private static DateTime _failedAtUtc = DateTime.MinValue;
		/// After a failure, do not try again on every request — a card that cannot load the weights
		/// would otherwise cost every caller the full start-up wait.
		private static readonly TimeSpan Cool = TimeSpan.FromMinutes(5);

		public LocalChat(LocalChatOptions opt, IHttpClientFactory http, ILogger<LocalChat> log)
		{
			_opt = opt ?? throw new ArgumentNullException(nameof(opt));
			_http = http ?? throw new ArgumentNullException(nameof(http));
			_log = log;
		}

		private bool Enabled => !string.Equals(_opt.Executable, "off", StringComparison.OrdinalIgnoreCase)
			&& File.Exists(_opt.Executable) && File.Exists(_opt.ModelPath);

		private string Root => $"http://127.0.0.1:{_opt.Port}";

		public bool Ready
		{
			get
			{
				if (!Enabled) return false;
				try
				{
					var c = _http.CreateClient("localchat");
					c.Timeout = TimeSpan.FromSeconds(2);
					using var r = c.GetAsync(Root + "/health").GetAwaiter().GetResult();
					return r.IsSuccessStatusCode;
				}
				catch { return false; }
			}
		}

		public void WarmUp()
		{
			if (!Enabled || Ready) return;
			if (DateTime.UtcNow - _failedAtUtc < Cool) return;
			_ = Task.Run(Start);
		}

		/// <summary>Starts the engine and waits for the weights, at most once at a time.</summary>
		/// <remarks>
		/// ONE INSTANCE. A second llama-server on the same card would fight the first for memory and
		/// both would be slower than either alone, so the port is the lock: if something is already
		/// answering on it — this process's child, or the Python service's — it is used as it is.
		/// </remarks>
		private bool Start()
		{
			lock (Gate)
			{
				if (Ready) return true;
				if (DateTime.UtcNow - _failedAtUtc < Cool) return false;

				try
				{
					var psi = new ProcessStartInfo(_opt.Executable)
					{
						UseShellExecute = false,
						CreateNoWindow = true,
						RedirectStandardOutput = true,
						RedirectStandardError = true,
					};
					foreach (var a in new[]
					{
						"-m", _opt.ModelPath, "--host", "127.0.0.1", "--port", _opt.Port.ToString(),
						"-ngl", _opt.GpuLayers.ToString(), "-c", _opt.Context.ToString(),
						"--parallel", _opt.Slots.ToString(), "--cache-ram", _opt.CacheRamMiB.ToString(), "--no-webui",
					}) psi.ArgumentList.Add(a);

					_engine = Process.Start(psi);
				}
				catch (Exception e)
				{
					_log?.LogWarning(e, "The local model could not be started; the assistant stays on its written answers.");
					_failedAtUtc = DateTime.UtcNow;
					return false;
				}

				var until = DateTime.UtcNow.AddSeconds(180);
				while (DateTime.UtcNow < until)
				{
					if (_engine is { HasExited: true }) break;
					if (Ready) { _log?.LogInformation("The local model is loaded on the card (port {Port}).", _opt.Port); return true; }
					Thread.Sleep(1500);
				}
				_log?.LogWarning("The local model did not become ready; the assistant stays on its written answers.");
				_failedAtUtc = DateTime.UtcNow;
				return false;
			}
		}

		public async IAsyncEnumerable<string> StreamAsync(IReadOnlyList<ChatTurn> turns, int maxTokens,
			[EnumeratorCancellation] CancellationToken ct = default, bool exact = false)
		{
			if (!Enabled || turns == null || turns.Count == 0) yield break;
			if (!Ready)
			{
				// Start it, but do NOT make this caller wait: they have a written answer to show.
				WarmUp();
				yield break;
			}

			// A PLACE AT THE ENGINE, OR THE WRITTEN ANSWER. Yielding nothing is already how every
			// caller of this method says "no model this turn" — AssistantChat falls back to the
			// page's own sentence — so a busy engine takes the same road a missing one does,
			// instead of parking the person in front of a spinner for as long as the queue is.
			using var slot = await TakeSlotAsync(_opt.QueueWaitSeconds, ct).ConfigureAwait(false);
			if (slot == null) yield break;

			var body = JsonSerializer.Serialize(new
			{
				messages = turns.Select(t => new { role = t.Role, content = t.Content }),

				// ZERO FOR A CHOICE, WARM FOR PROSE. See ILocalChat.StreamAsync(exact).
				temperature = exact ? 0.0 : 0.3,

				// KEEP THE PART THAT DID NOT CHANGE. The routing prompt is a catalogue of screens
				// and actions that is identical between one question and the next; only the last
				// line differs. Without this the engine re-reads the whole catalogue every time,
				// which is most of the 8.9 seconds a plan was taking. llama.cpp reuses the shared
				// prefix of the previous request when asked to, and asking costs nothing: a prompt
				// that genuinely changed is simply not reused.
				cache_prompt = true,

				max_tokens = maxTokens,
				stream = true,
			});

			var client = _http.CreateClient("localchat");
			client.Timeout = TimeSpan.FromSeconds(_opt.ReplyTimeoutSeconds);

			HttpResponseMessage? response = null;
			Stream? stream = null;
			StreamReader? reader = null;
			try
			{
				using var req = new HttpRequestMessage(HttpMethod.Post, Root + "/v1/chat/completions")
				{
					Content = new StringContent(body, Encoding.UTF8, "application/json"),
				};
				response = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
				if (!response.IsSuccessStatusCode) yield break;
				stream = await response.Content.ReadAsStreamAsync(ct);
				reader = new StreamReader(stream, Encoding.UTF8);
			}
			catch (Exception e)
			{
				_log?.LogInformation("The local model did not answer ({Why}); the written answer is used.", e.GetType().Name);
				response?.Dispose();
				yield break;
			}

			try
			{
				// Server-sent events: "data: {json}" per line, "data: [DONE]" at the end.
				while (!reader.EndOfStream)
				{
					ct.ThrowIfCancellationRequested();
					string? line;
					try { line = await reader.ReadLineAsync(ct); }
					catch { break; }
					if (line == null) break;
					if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
					var payload = line[5..].Trim();
					if (payload.Length == 0 || payload == "[DONE]") continue;

					string? piece = null;
					try
					{
						using var doc = JsonDocument.Parse(payload);
						if (doc.RootElement.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0
							&& choices[0].TryGetProperty("delta", out var delta)
							&& delta.TryGetProperty("content", out var content))
							piece = content.GetString();
					}
					catch { /* a malformed frame is skipped, never fatal */ }

					if (!string.IsNullOrEmpty(piece)) yield return piece!;
				}
			}
			finally
			{
				reader?.Dispose();
				stream?.Dispose();
				response?.Dispose();
			}
		}

		public async Task<string?> FillAsync(IReadOnlyList<ChatTurn> turns, string jsonSchema, int maxTokens,
			CancellationToken ct = default)
		{
			if (!Enabled || turns == null || turns.Count == 0 || string.IsNullOrWhiteSpace(jsonSchema)) return null;
			if (!Ready)
			{
				// Same bargain as a written reply: start it for NEXT time, answer this time from
				// the deterministic path. Nobody waits for weights to load onto a card.
				WarmUp();
				return null;
			}

			// A SHORTER WAIT THAN A REPLY'S, and for the reason the read timeout is shorter too:
			// reading fields out of a sentence shows the person nothing at all until it finishes,
			// so every second queued is a second of blank spinner, and there is a complete
			// deterministic reading waiting behind it.
			using var slot = await TakeSlotAsync(Math.Max(1, _opt.QueueWaitSeconds / 4), ct).ConfigureAwait(false);
			if (slot == null) return null;

			JsonElement schema;
			try { schema = JsonDocument.Parse(jsonSchema).RootElement.Clone(); }
			catch (Exception e)
			{
				// OURS, NOT THE MODEL'S. A schema this code built and cannot parse is a defect in
				// this build, so it is logged loudly rather than swallowed as "the engine again".
				_log?.LogWarning(e, "A field schema could not be parsed; the deterministic reading is used.");
				return null;
			}

			var body = JsonSerializer.Serialize(new
			{
				messages = turns.Select(t => new { role = t.Role, content = t.Content }),

				// ZERO, ALWAYS. This is not prose: the same sentence must yield the same fields
				// every time, or a plan the person confirmed on Tuesday is a different plan today.
				temperature = 0.0,
				cache_prompt = true,
				max_tokens = maxTokens,
				stream = false,

				// THE WALL. llama.cpp compiles this to a grammar and applies it during decoding.
				response_format = new
				{
					type = "json_schema",
					json_schema = new { name = "fields", strict = true, schema },
				},
			});

			var client = _http.CreateClient("localchat");
			client.Timeout = TimeSpan.FromSeconds(_opt.ReadTimeoutSeconds);

			try
			{
				using var req = new HttpRequestMessage(HttpMethod.Post, Root + "/v1/chat/completions")
				{
					Content = new StringContent(body, Encoding.UTF8, "application/json"),
				};
				using var response = await client.SendAsync(req, ct);
				if (!response.IsSuccessStatusCode)
				{
					// AN OLDER ENGINE REFUSES response_format RATHER THAN IGNORING IT, which is the
					// behaviour we want: a build that cannot hold the wall must not answer as
					// though it had one. The caller falls back; nothing is read half-constrained.
					_log?.LogInformation("The local model refused a field schema ({Code}); the deterministic reading is used.",
						(int)response.StatusCode);
					return null;
				}

				var text = await response.Content.ReadAsStringAsync(ct);
				using var doc = JsonDocument.Parse(text);
				if (!doc.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0) return null;
				if (!choices[0].TryGetProperty("message", out var message)) return null;
				if (!message.TryGetProperty("content", out var content)) return null;
				var filled = content.GetString();
				return string.IsNullOrWhiteSpace(filled) ? null : filled;
			}
			catch (Exception e)
			{
				_log?.LogInformation("The local model did not read the sentence ({Why}); the deterministic reading is used.",
					e.GetType().Name);
				return null;
			}
		}

		public void Dispose()
		{
			// The engine is deliberately NOT killed here: it is shared, expensive to load, and
			// outlives any one scope. It ends with the machine, or when something else stops it.
		}
	}
}
