using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CrossBuy.BL;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CrossBuy.BL.Platform.Ai
{
	// =================================================================================================
	// WHAT IT LEARNED FROM BEING WRONG.
	//
	// WHY THIS EXISTS. The owner said it plainly: «انا محتاج ai قوي هو اللي يشتغل ويتعلم مش انا اللي
	// اقوله» — because the way a thing is registered will change, and the procedure itself will
	// change. Every list in this layer is a list somebody has to maintain, and a maintained list is
	// a list that is right on the day it is written and quietly wrong afterwards.
	//
	// The refusal log next door was the first half of the answer: it writes down what could not be
	// answered, so a gap that happens forty times can be told apart from one that happened once. But
	// a log is a request for a person to come and read it. Nothing in it ever closes a gap by itself.
	//
	// THIS IS THE SECOND HALF, AND IT IS ONE SENTENCE LONG: when somebody is refused and then, in the
	// next few minutes, gets that same job done, the sentence that FAILED is evidence about the
	// sentence that WORKED. Not a guess — evidence, produced by the person doing their job, in the
	// words they actually reach for. «اعمللي تحويل مخزني» refused, and two minutes later a stock
	// transfer runs: the first wording meant the second act, and nobody had to add it to a list.
	//
	// ------------------------------------------------------------------------------------------------
	// THE RED LINE, AND IT IS THE WHOLE REASON THIS FILE IS SAFE TO HAVE.
	//
	//     A phrase learned for a QUESTION may come into force on its own.
	//     A phrase learned for an ACT — anything that writes — NEVER does, however often it is seen.
	//
	// The two are not the same risk and must not be governed by the same rule. The worst a wrong
	// read-side phrase can do is answer about the wrong screen, which the answer itself then names
	// and the person can see at once. The worst a wrong write-side phrase can do is put a sentence
	// in front of somebody that plans an act they did not ask for — and although the confirm step
	// still stands behind it (an approved phrase SELECTS an act, it never runs one), a machine that
	// teaches itself new ways to be told to write is a machine whose behaviour nobody authorised.
	//
	// So an act's phrase waits in a queue until a person who COULD RUN THAT ACT THEMSELVES approves
	// it. That is not a rubber stamp: it is the same authority the act needs, asked of the reviewer.
	//
	// The rule lives in ONE expression — MayComeIntoForceWithoutAPerson — so that a test can state
	// it outright instead of hoping it was honoured at each of the places that read this store.
	// ------------------------------------------------------------------------------------------------
	//
	// WHAT IS RECORDED, AND WHAT IS NOT. The same restraint as the refusal log: the wording, the
	// target, the time — never who asked. Pairing needs the two events to be known to belong
	// together, and nothing more, so what is stored is a TRAIL: the session's id put through a
	// keyed hash whose key is made fresh at every start and never written down. Two events on one
	// trail are the same visit; after a restart no trail can be joined to anything, including
	// itself. It is enough to count "two different people said this" and useless for anything else.
	//
	// AN APPROVAL IS THE EXCEPTION AND IS SIGNED. Who approved a phrase for an act is part of the
	// authority record, and an authority record that cannot say who exercised it is not one.
	//
	// IT STAYS INSIDE, and every failure to write is swallowed — a thing that learns must never be
	// able to break the thing it is learning about.
	// =================================================================================================

	/// <summary>What a learned phrase would reach: something that ANSWERS, or something that WRITES.</summary>
	public enum LessonKind
	{
		/// A screen that answers about itself. Read-only, and the answer names the screen it came from.
		Ask,
		/// An act. It plans, it is confirmed, and then it writes. Never auto-promoted. See the red line.
		Act,
	}

	/// <summary>Where one learned phrase stands.</summary>
	public enum LessonState
	{
		/// Seen, but not yet by enough different people to be evidence of anything.
		Learning,
		/// A question's phrase that repeated enough to be trusted. In use now.
		InForce,
		/// An act's phrase. It waits for a person who could run that act. It is NOT in use.
		AwaitingReview,
		/// A person with the act's own authority approved it. In use now.
		Approved,
		/// A person refused it, or took it back. Never in use again, whatever the count says.
		Withdrawn,
	}

	/// <summary>One wording the assistant learned, and everything known about it.</summary>
	public sealed record AskLessonCandidate
	{
		/// The wording as somebody typed it — one real example, for a person to read.
		public string Phrase { get; init; } = "";
		/// The folded form the counting is done on, so near-identical wordings count together.
		public string Normalised { get; init; } = "";
		/// The act key or the page key this wording turned out to mean.
		public string Target { get; init; } = "";
		/// The screen it was said on.
		public string Page { get; init; } = "";
		public LessonKind Kind { get; init; }
		public int Count { get; init; }
		/// How many DIFFERENT visits said it. One person saying a thing three times is one opinion.
		public int Trails { get; init; }
		public DateTime FirstSeen { get; init; }
		public DateTime LastSeen { get; init; }
		public LessonState State { get; init; }
		/// The person, as a person is written — a name, because a row nobody can read is a row
		/// nobody checks.
		public string? DecidedBy { get; init; }
		/// And who they are, exactly. An authority record that cannot be tied to an account is
		/// not a record; the NAME is for the reader, the id is for the audit.
		public string? DecidedById { get; init; }
		public DateTime? DecidedAt { get; init; }
	}

	public interface IAskLearning
	{
		/// <summary>The assistant did not understand something. Remembered for a few minutes only.</summary>
		/// <remarks>
		/// ONLY NotUnderstood. A refusal for want of PERMISSION is a correct refusal, and the person
		/// then going and doing the job by other means teaches nothing about words — it would teach
		/// the assistant to recognise sentences it must still refuse. The filter is here, in the one
		/// place, rather than at each call site where it could be forgotten.
		/// </remarks>
		void Refused(string page, string question, AskRefusal why);

		/// <summary>The job got done. If something was refused minutes ago, that was a lesson.</summary>
		void Did(string page, string target, LessonKind kind);

		/// <summary>The phrases currently in force for one act or page. Hot path: cached.</summary>
		IReadOnlyList<string> PhrasesFor(string target);

		/// <summary>The SCREEN an in-force wording names, or null when none does.</summary>
		/// <remarks>
		/// This is where learning stops being bookkeeping and changes an answer. Without it a
		/// learned wording only reorders the screens that were going to be asked anyway, and a
		/// screen that does not recognise the sentence still says nothing — so the person asks the
		/// same thing a fourth time and gets the same silence, having taught it three times.
		///
		/// ASK SIDE ONLY. There is no counterpart that reaches an act: an act is reached through
		/// PhrasesFor, which hands back nothing until a person approved it.
		/// </remarks>
		string? ScreenFor(string question);

		/// <summary>Everything learned, for the review queue and for anyone deciding what to build.</summary>
		IReadOnlyList<AskLessonCandidate> Candidates(int days = 90);

		/// <summary>A person's verdict on one phrase. Signed, appended, never overwritten.</summary>
		bool Decide(string normalised, string target, bool approve, string by, string? byId = null);
	}

	public sealed class AskLearning : IAskLearning
	{
		public const string DirectoryKey = "AiService:Learning:Directory";
		public const string EnabledKey = "AiService:Learning:Enabled";

		// ---- the thresholds, and why they are these numbers ------------------------------------------
		//
		// A phrase has to be said THREE times by TWO different visits before a question's wording is
		// trusted. Two numbers rather than one because they answer different objections: the count
		// says it was not a typo, and the trails say it was not one person's private habit. One
		// person saying a thing three times in a row is somebody retrying, which is exactly the
		// situation this store is built out of and therefore the last thing that should count as
		// agreement with itself.
		public const int MinSightings = 3;
		public const int MinTrails = 2;

		/// How long a refusal stays pairable. Long enough to find the screen and do the job; short
		/// enough that the next unrelated thing somebody does is not blamed on it.
		public static readonly TimeSpan PairWithin = TimeSpan.FromMinutes(10);

		private const long MaxBytesPerDay = 8L * 1024 * 1024;
		private const int MaxPhraseLength = 200;
		private const int MaxPendingPerTrail = 8;

		private readonly IConfiguration _config;
		private readonly IHttpContextAccessor? _http;
		private readonly ILogger<AskLearning>? _log;
		private static readonly object Gate = new();

		/// Unpaired refusals. DELIBERATELY IN MEMORY AND NOWHERE ELSE: a refusal that was never
		/// followed by anything is not a lesson, and writing it down a second time (the refusal log
		/// already has it) would only be a second copy of the same questions on disk.
		private readonly ConcurrentDictionary<string, List<Pending>> _pending = new(StringComparer.Ordinal);

		private sealed record Pending(string Phrase, string Page, DateTime AtUtc);

		/// The key that turns a session id into a trail. Made fresh at every start, held only here,
		/// never written. See the header: this exists to pair, not to identify.
		private static readonly byte[] TrailKey = RandomNumberGenerator.GetBytes(32);

		private IReadOnlyList<AskLessonCandidate> _cache = Array.Empty<AskLessonCandidate>();
		private Dictionary<string, List<string>> _inForce = new(StringComparer.OrdinalIgnoreCase);
		private DateTime _cacheAt = DateTime.MinValue;
		private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(30);

		public AskLearning(IConfiguration config, IHttpContextAccessor? http = null,
			ILogger<AskLearning>? log = null,
			// A SINGLETON MAY NOT HOLD A SCOPED SERVICE, so the acts are not injected — the factory
			// is, and a scope is made when the catalogue is first read. The catalogue does not
			// change while the process runs, so that happens once. (Platform rule: a hosted or
			// singleton service takes IServiceScopeFactory and creates a scope per use.)
			IServiceScopeFactory? scopes = null)
		{
			_config = config ?? throw new ArgumentNullException(nameof(config));
			_http = http;
			_log = log;
			_scopes = scopes;
		}

		private readonly IServiceScopeFactory? _scopes;
		private IReadOnlyList<HashSet<string>>? _actTriggers;

		/// <summary>The stems of every wording that already selects an act that WRITES.</summary>
		/// <remarks>
		/// WHY THE LEARNING LAYER HAS TO KNOW ABOUT ACTS AT ALL.
		///
		/// A question's wording comes into force on its own once enough different people have used
		/// it — that is the whole point of the Ask half, and it is safe because answering a question
		/// writes nothing. The hole is not in what the phrase DOES; it is in what it MOVES.
		///
		/// A learned phrase is a new way of selecting something. If its words also say what an act
		/// says — «افتح ملف المريض» against the registering act's «افتح ملف» — then bringing it into
		/// force moves the boundary between asking and doing, for everybody, permanently, without
		/// anyone holding that act's authority ever having looked. The act's own red line is intact
		/// and irrelevant: nothing was promoted FOR the act, something was promoted BESIDE it.
		///
		/// This product has already produced that failure once from the other direction — a sentence
		/// that said «افتح ملف…» was read as a question and answered with eighty-two open bills.
		///
		/// So a candidate that says everything an act says does not come into force on a count. It
		/// goes to the same queue an act's own wording goes to, and waits for a person.
		/// </remarks>
		private IReadOnlyList<HashSet<string>> ActTriggers()
		{
			if (_actTriggers != null) return _actTriggers;
			var sets = new List<HashSet<string>>();
			try
			{
				if (_scopes != null)
				{
					using var scope = _scopes.CreateScope();
					foreach (var act in scope.ServiceProvider.GetServices<IPageAction>())
						foreach (var phrase in act.Keywords)
						{
							var stems = ArabicLexicon.Stems(phrase);
							if (stems.Length >= 2) sets.Add(new HashSet<string>(stems, StringComparer.Ordinal));
						}
				}
			}
			catch (Exception e)
			{
				// FAIL CLOSED WOULD BE WORSE HERE. An empty list means nothing is held back, which
				// is exactly the behaviour of every build before this check existed; throwing would
				// take the whole learning layer down over a catalogue it could not read.
				_log?.LogWarning(e, "The act catalogue could not be read; learned wordings are not checked against it.");
			}
			return _actTriggers = sets;
		}

		/// <summary>Whether this wording also says everything some act says.</summary>
		private bool AlsoSelectsAnAct(string normalised)
		{
			var said = ArabicLexicon.Said(normalised);
			if (said.Count == 0) return false;
			foreach (var trigger in ActTriggers())
				if (trigger.Count >= 2 && trigger.IsSubsetOf(said)) return true;
			return false;
		}

		private bool Enabled => _config.GetValue(EnabledKey, true);

		private string Directory()
		{
			var configured = _config[DirectoryKey];
			return string.IsNullOrWhiteSpace(configured)
				? Path.Combine(AppContext.BaseDirectory, "App_Data", "ask-lessons")
				: configured!;
		}

		private string LessonsPath(DateTime dayUtc) =>
			Path.Combine(Directory(), "learned-" + dayUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".jsonl");

		private string DecisionsPath() => Path.Combine(Directory(), "decisions.jsonl");

		// =============================================================================================
		// THE RED LINE, AS ONE EXPRESSION.
		//
		// Everything else in this file is bookkeeping around this line. It is a method rather than an
		// `if` inside the state machine so that a test can call it by name and so that a reader
		// looking for "can it teach itself to write?" finds the answer in one place and finds it to
		// be no.
		// =============================================================================================
		public static bool MayComeIntoForceWithoutAPerson(LessonKind kind) => kind == LessonKind.Ask;

		/// <summary>The clock, so the pairing window can be TESTED rather than described.</summary>
		/// <remarks>
		/// Nothing in the product sets this. It exists because "a refusal stops being pairable after
		/// ten minutes" is a rule, and a rule nothing can fail is a comment. A test moves the clock
		/// forward and asks whether the pair was still made.
		/// </remarks>
		public Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

		/// <summary>This visit, as something that can be counted but not followed.</summary>
		private string Trail()
		{
			string? seed = null;
			var ctx = _http?.HttpContext;
			if (ctx != null)
			{
				// TWO ATTEMPTS, SEPARATELY GUARDED. Asking for the session on a pipeline that has
				// none THROWS, and a single try/catch around both would have thrown away the
				// connection id too — leaving every visit on this machine sharing one trail, which
				// is the one value that would quietly defeat the "two different people" floor.
				try { seed = ctx.Session?.Id; } catch { /* no session on this pipeline */ }
				if (string.IsNullOrEmpty(seed))
					try { seed = ctx.Connection?.Id; } catch { /* nor a connection */ }
			}
			if (string.IsNullOrEmpty(seed)) seed = "local";

			using var mac = new HMACSHA256(TrailKey);
			var hash = mac.ComputeHash(Encoding.UTF8.GetBytes(seed!));
			return Convert.ToHexString(hash, 0, 6);
		}

		public void Refused(string page, string question, AskRefusal why)
		{
			if (!Enabled) return;
			// SEE THE INTERFACE: only a coverage gap is a lesson. A permission refusal is correct and
			// stays correct however the person then gets their work done.
			if (why != AskRefusal.NotUnderstood) return;
			if (string.IsNullOrWhiteSpace(question)) return;
			if (question.Length > MaxPhraseLength) return;

			var now = UtcNow();
			var trail = Trail();
			var list = _pending.GetOrAdd(trail, _ => new List<Pending>());
			lock (list)
			{
				list.RemoveAll(p => now - p.AtUtc > PairWithin);
				list.Add(new Pending(question.Trim(), page ?? "", now));
				while (list.Count > MaxPendingPerTrail) list.RemoveAt(0);
			}

			// Nobody sweeps this dictionary on a timer: a trail with nothing pairable left is emptied
			// the next time it is touched, and an abandoned one holds at most eight short strings.
			if (_pending.Count > 5000) Forget(now);
		}

		private void Forget(DateTime now)
		{
			foreach (var kv in _pending)
			{
				lock (kv.Value)
				{
					kv.Value.RemoveAll(p => now - p.AtUtc > PairWithin);
					if (kv.Value.Count == 0) _pending.TryRemove(kv.Key, out _);
				}
			}
		}

		public void Did(string page, string target, LessonKind kind)
		{
			if (!Enabled || string.IsNullOrWhiteSpace(target)) return;

			var now = UtcNow();
			var trail = Trail();
			if (!_pending.TryGetValue(trail, out var list)) return;

			Pending? learned = null;
			lock (list)
			{
				list.RemoveAll(p => now - p.AtUtc > PairWithin);
				// THE LAST THING SAID BEFORE IT WORKED is the thing they were trying to say. Pairing
				// every unanswered sentence in the window with one success would teach three lessons
				// from one piece of evidence, and two of them would be about something else.
				if (list.Count > 0) learned = list[^1];
				list.Clear();
			}
			if (learned == null) return;

			var normalised = string.Join(' ', AskSearch.Tokens(learned.Phrase));
			if (normalised.Length == 0) return;

			Append(LessonsPath(now), new
			{
				at = now.ToString("O", CultureInfo.InvariantCulture),
				phrase = learned.Phrase,
				n = normalised,
				target,
				kind = kind.ToString(),
				page = string.IsNullOrWhiteSpace(page) ? learned.Page : page,
				trail,
			});
			Invalidate();
		}

		public bool Decide(string normalised, string target, bool approve, string by, string? byId = null)
		{
			if (!Enabled) return false;
			if (string.IsNullOrWhiteSpace(normalised) || string.IsNullOrWhiteSpace(target)) return false;

			// APPENDED, NEVER OVERWRITTEN — the product's own rule for corrections. A reviewer who
			// changes their mind writes a second verdict; the first one stays readable.
			var ok = Append(DecisionsPath(), new
			{
				at = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
				n = normalised,
				target,
				approve,
				by = string.IsNullOrWhiteSpace(by) ? "?" : by,
				byId = byId ?? "",
			});
			Invalidate();
			return ok;
		}

		private bool Append(string path, object row)
		{
			try
			{
				System.IO.Directory.CreateDirectory(Directory());
				lock (Gate)
				{
					var file = new FileInfo(path);
					if (file.Exists && file.Length >= MaxBytesPerDay) return false;
					File.AppendAllText(path, JsonSerializer.Serialize(row) + Environment.NewLine, Encoding.UTF8);
				}
				return true;
			}
			catch (Exception ex)
			{
				_log?.LogDebug(ex, "Could not write a lesson.");
				return false;
			}
		}

		private void Invalidate() { lock (Gate) { _cacheAt = DateTime.MinValue; } }

		public IReadOnlyList<string> PhrasesFor(string target)
		{
			if (string.IsNullOrWhiteSpace(target)) return Array.Empty<string>();
			var map = Refresh().InForce;
			return map.TryGetValue(target, out var phrases) ? phrases : (IReadOnlyList<string>)Array.Empty<string>();
		}

		public string? ScreenFor(string question)
		{
			if (string.IsNullOrWhiteSpace(question)) return null;
			var said = ArabicLexicon.Said(question);
			if (said.Count == 0) return null;

			string? best = null;
			var bestWeight = 0;
			foreach (var c in Refresh().All)
			{
				// Questions only, and only the ones actually in force. An act's wording is not
				// reachable from here at all — see the red line.
				if (c.Kind != LessonKind.Ask) continue;
				if (c.State != LessonState.InForce && c.State != LessonState.Approved) continue;

				// Weighed on the same scale as every other claim in this layer, so a longer
				// learned phrase outranks a shorter one exactly as a declared one would.
				var w = ArabicLexicon.Weigh(said, c.Phrase);
				if (w > bestWeight) { bestWeight = w; best = c.Target; }
			}
			return best;
		}

		public IReadOnlyList<AskLessonCandidate> Candidates(int days = 90)
		{
			var all = Refresh().All;
			if (days >= 90) return all;
			var since = DateTime.UtcNow.AddDays(-Math.Max(1, days));
			return all.Where(c => c.LastSeen >= since).ToList();
		}

		private (IReadOnlyList<AskLessonCandidate> All, Dictionary<string, List<string>> InForce) Refresh()
		{
			lock (Gate)
			{
				if (DateTime.UtcNow - _cacheAt < CacheFor) return (_cache, _inForce);
				try
				{
					var built = Build();
					_cache = built.All;
					_inForce = built.InForce;
				}
				catch (Exception ex)
				{
					_log?.LogDebug(ex, "Could not read what was learned.");
					// The LAST good answer stands rather than an empty one: a transient read failure
					// must not silently unlearn everything for thirty seconds.
				}
				_cacheAt = DateTime.UtcNow;
				return (_cache, _inForce);
			}
		}

		private sealed record Sighting(string Phrase, string Normalised, string Target, LessonKind Kind,
			string Page, string Trail, DateTime At);

		private (IReadOnlyList<AskLessonCandidate> All, Dictionary<string, List<string>> InForce) Build()
		{
			var sightings = new List<Sighting>();
			var dir = Directory();
			if (System.IO.Directory.Exists(dir))
			{
				foreach (var path in System.IO.Directory.EnumerateFiles(dir, "learned-*.jsonl"))
				{
					foreach (var line in File.ReadLines(path))
					{
						if (string.IsNullOrWhiteSpace(line)) continue;
						try
						{
							using var doc = JsonDocument.Parse(line);
							var r = doc.RootElement;
							var phrase = Str(r, "phrase");
							var target = Str(r, "target");
							if (phrase.Length == 0 || target.Length == 0) continue;
							var n = Str(r, "n");
							if (n.Length == 0) n = string.Join(' ', AskSearch.Tokens(phrase));
							sightings.Add(new Sighting(phrase, n, target,
								string.Equals(Str(r, "kind"), nameof(LessonKind.Act), StringComparison.OrdinalIgnoreCase)
									? LessonKind.Act : LessonKind.Ask,
								Str(r, "page"), Str(r, "trail"), When(r)));
						}
						catch (JsonException) { /* a half-written line from a kill mid-append */ }
					}
				}
			}

			// The verdicts, latest wins. Keyed exactly as a candidate is.
			var verdicts = new Dictionary<(string, string), (bool Approve, string By, string ById, DateTime At)>();
			var decisions = DecisionsPath();
			if (File.Exists(decisions))
			{
				foreach (var line in File.ReadLines(decisions))
				{
					if (string.IsNullOrWhiteSpace(line)) continue;
					try
					{
						using var doc = JsonDocument.Parse(line);
						var r = doc.RootElement;
						var key = (Str(r, "n"), Str(r, "target"));
						if (key.Item1.Length == 0 || key.Item2.Length == 0) continue;
						var at = When(r);
						if (verdicts.TryGetValue(key, out var had) && had.At > at) continue;
						verdicts[key] = (r.TryGetProperty("approve", out var a) && a.ValueKind == JsonValueKind.True,
							Str(r, "by"), Str(r, "byId"), at);
					}
					catch (JsonException) { }
				}
			}

			var all = new List<AskLessonCandidate>();
			foreach (var g in sightings.GroupBy(s => (s.Normalised, s.Target)))
			{
				var first = g.First();
				var count = g.Count();
				var trails = g.Select(s => s.Trail).Where(t => t.Length > 0).Distinct(StringComparer.Ordinal).Count();
				// A sighting with no trail still counts as one visit, so a store written by something
				// that cannot see a session is not permanently stuck below the floor.
				if (trails == 0) trails = 1;
				var kind = g.Any(s => s.Kind == LessonKind.Act) ? LessonKind.Act : LessonKind.Ask;

				LessonState state;
				string? by = null, byId = null;
				DateTime? decidedAt = null;
				if (verdicts.TryGetValue((g.Key.Normalised, g.Key.Target), out var verdict))
				{
					state = verdict.Approve ? LessonState.Approved : LessonState.Withdrawn;
					by = verdict.By;
					byId = verdict.ById;
					decidedAt = verdict.At;
				}
				else if (!MayComeIntoForceWithoutAPerson(kind))
				{
					// THE RED LINE. Not "below the threshold" — never, at any count.
					state = LessonState.AwaitingReview;
				}
				else
				{
					state = count >= MinSightings && trails >= MinTrails
						? (AlsoSelectsAnAct(g.Key.Normalised)
							// IT SAYS WHAT AN ACT SAYS. However many people typed it, bringing it
							// into force would move where the line between asking and doing falls.
							// A person decides that, not a count.
							? LessonState.AwaitingReview
							: LessonState.InForce)
						: LessonState.Learning;
				}

				all.Add(new AskLessonCandidate
				{
					Phrase = first.Phrase,
					Normalised = g.Key.Normalised,
					Target = g.Key.Target,
					Page = g.Select(s => s.Page).FirstOrDefault(p => p.Length > 0) ?? "",
					Kind = kind,
					Count = count,
					Trails = trails,
					FirstSeen = g.Min(s => s.At),
					LastSeen = g.Max(s => s.At),
					State = state,
					DecidedBy = by,
					DecidedById = byId,
					DecidedAt = decidedAt,
				});
			}

			var ordered = all
				.OrderByDescending(c => c.State == LessonState.AwaitingReview)
				.ThenByDescending(c => c.Count)
				.ThenByDescending(c => c.LastSeen)
				.ToList();

			var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
			foreach (var c in ordered)
			{
				if (c.State != LessonState.InForce && c.State != LessonState.Approved) continue;
				if (!map.TryGetValue(c.Target, out var list)) map[c.Target] = list = new List<string>();
				if (!list.Contains(c.Phrase, StringComparer.OrdinalIgnoreCase)) list.Add(c.Phrase);
			}

			return (ordered, map);
		}

		private static string Str(JsonElement r, string name) =>
			r.TryGetProperty(name, out var e) ? e.GetString() ?? "" : "";

		private static DateTime When(JsonElement r) =>
			r.TryGetProperty("at", out var e)
			&& DateTime.TryParse(e.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)
				? at : DateTime.UtcNow;
	}
}
