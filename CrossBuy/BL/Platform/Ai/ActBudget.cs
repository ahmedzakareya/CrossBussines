using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace CrossBuy.BL.Platform.Ai
{
	// =================================================================================================
	// HOW MUCH THE ASSISTANT MAY DO BEFORE SOMEBODY LOOKS — AND HOW TO STOP IT WITHOUT ITS HELP.
	//
	// Every act is planned, shown and confirmed before it runs, and that is the whole of the safety
	// story today. It is a story about ONE act. Nothing in it counts.
	//
	// The failure it does not cover is repetition, and it is a distinct class with its own history:
	// an agent that misread one failed command renamed every file in a directory onto the same name,
	// each write destroying the last, and no single operation ever looked dangerous enough to be
	// worth a prompt — the harm was entirely in the count. Another deleted two hundred emails in a
	// "speed run" and ignored the stop its owner sent from her phone, because the stop needed the
	// agent's cooperation to work. A third platform's agents sent one professor forty unsolicited
	// mails in a week with nobody directing them. In all three the per-action check was present and
	// irrelevant.
	//
	// And a person four cards into an episode is not reading the fifth. Confirmation blindness is
	// measured and it is steep: acceptance of a repeated prompt falls by roughly a third for each
	// extra one in the same encounter. A cap does not depend on anybody reading anything.
	//
	// SO THREE CONTROLS, NONE OF WHICH ASK A HUMAN ANYTHING:
	//
	//   1. A CEILING per person per hour. Not a usage quota — a blast radius. Past it the assistant
	//      stops writing and says so, and the screens all still work: every act here is something a
	//      person can do on its own screen, which is what makes stopping safe rather than a lockout.
	//
	//   2. NEAR-DUPLICATE DETECTION. The same act with the same values twice inside a few minutes is
	//      almost always a double click, a retried request, or the beginning of the loop above. The
	//      plan store already defeats the literal double-submit by removing a plan as it hands it
	//      over; this catches the case where a second plan was drawn for the same thing.
	//
	//   3. A STOP THAT DOES NOT NEED THIS PROCESS TO BE WELL. A file on disk. Create it and every
	//      act refuses, from the next request, with no sign-in, no screen, no restart and no
	//      cooperation from anything the assistant runs. That last property is the point: a stop
	//      routed through the thing being stopped is not a stop, and the EU AI Act asks for one that
	//      brings the system to a halt in a safe state rather than one that asks it nicely.
	//
	// WHAT THIS IS NOT. It is not a defence against a hostile insider — somebody with the authority
	// to run an act can run it on its own screen all day. It is a bound on how far a WRONG idea
	// travels before a person notices, which is the thing per-act confirmation does not bound at all.
	// =================================================================================================

	public interface IActBudget
	{
		/// <summary>Why this act may not run now, or null when it may.</summary>
		ActRefusal? Refuse(string actKey, IReadOnlyDictionary<string, string?>? parameters);

		/// <summary>Record that one ran. Only successes count — a refusal is not work.</summary>
		void Did(string actKey, IReadOnlyDictionary<string, string?>? parameters);
	}

	/// <param name="Code">A machine reason, for the log and the test.</param>
	public sealed record ActRefusal(string Code, AskText Said);

	public sealed class ActBudgetOptions
	{
		/// <summary>Acts one person may have the assistant run in an hour.</summary>
		/// <remarks>
		/// Set so that a full working episode never touches it and a runaway hits it in under a
		/// minute. A busy desk registers, checks in, bills and dispenses — tens of acts in an hour,
		/// not hundreds — so forty is generous for a person and tight for a loop.
		/// </remarks>
		public int PerPersonPerHour { get; set; } = 40;

		/// <summary>How long the same act with the same values is treated as a repeat.</summary>
		public int RepeatWindowSeconds { get; set; } = 180;

		/// <summary>The file whose existence stops every act.</summary>
		/// <remarks>
		/// A PATH, NOT A SETTING, and not a database row either. A setting needs the app to reload
		/// it; a row needs the database to answer; a screen needs somebody to be able to sign in.
		/// A file needs none of those — whoever can reach the server can halt the assistant, and
		/// deleting the file starts it again.
		/// </remarks>
		public string StopFile { get; set; } = "App_Data/ai-stop";
	}

	public sealed class ActBudget : IActBudget
	{
		private readonly ActBudgetOptions _opt;
		private readonly IMemoryCache _cache;
		private readonly IHttpContextAccessor _http;
		private readonly ILogger<ActBudget>? _log;
		private readonly string _stopPath;

		public ActBudget(ActBudgetOptions opt, IMemoryCache cache, IHttpContextAccessor http,
			Microsoft.Extensions.Hosting.IHostEnvironment env, ILogger<ActBudget>? log = null)
		{
			_opt = opt ?? throw new ArgumentNullException(nameof(opt));
			_cache = cache ?? throw new ArgumentNullException(nameof(cache));
			_http = http ?? throw new ArgumentNullException(nameof(http));
			_log = log;
			_stopPath = Path.IsPathRooted(_opt.StopFile)
				? _opt.StopFile
				: Path.Combine(env?.ContentRootPath ?? AppContext.BaseDirectory, _opt.StopFile);
		}

		private static readonly AskText Stopped = AskText.Of(
			"المساعد موقوف الآن بأمر من إدارة النظام. كل شاشة تعمل كالمعتاد، ويمكن إتمام العمل من شاشته.",
			"The assistant has been stopped by an administrator. Every screen still works, and the job"
			+ " can be done on its own screen.");

		private static readonly AskText TooMany = AskText.Of(
			"بلغتَ أقصى عدد من الإجراءات التي ينفّذها المساعد في الساعة. هذا حدٌّ مقصود حتى لا يتكرر"
			+ " خطأ واحد كثيرًا قبل أن يراه أحد. أكمل العمل من شاشته، أو انتظر قليلًا.",
			"You have reached the most the assistant will carry out in an hour. The limit is there so"
			+ " one mistake cannot repeat many times before anybody sees it. Finish the job on its own"
			+ " screen, or wait a little.");

		private static readonly AskText JustDid = AskText.Of(
			"هذا الإجراء نفسه، بالقيم نفسها، نُفِّذ قبل قليل. إن كنت تقصد تكراره فافعله من شاشته حتى"
			+ " ترى ما سُجِّل أولًا.",
			"This same act, with these same values, ran a moment ago. If you do mean to repeat it, do"
			+ " it on its own screen so you can see what was recorded first.");

		public ActRefusal? Refuse(string actKey, IReadOnlyDictionary<string, string?>? parameters)
		{
			// THE STOP IS ASKED FIRST, and it is asked on every act rather than cached: a halt that
			// takes effect in a minute is not a halt. One File.Exists on a local path costs nothing
			// beside the database work an act is about to do.
			if (Stop()) return new ActRefusal("stopped", Stopped);

			var who = Who();
			if (who == null) return null;   // no signed-in person: authority refuses this elsewhere

			if (_cache.TryGetValue(Repeat(who, actKey, parameters), out _))
				return new ActRefusal("repeat", JustDid);

			if (_cache.TryGetValue<int>(Counter(who), out var ran) && ran >= _opt.PerPersonPerHour)
			{
				_log?.LogWarning("The assistant's hourly act ceiling was reached for {Who} at {Count}.",
					who, ran);
				return new ActRefusal("ceiling", TooMany);
			}

			return null;
		}

		public void Did(string actKey, IReadOnlyDictionary<string, string?>? parameters)
		{
			var who = Who();
			if (who == null) return;

			_cache.Set(Repeat(who, actKey, parameters), true,
				TimeSpan.FromSeconds(Math.Max(1, _opt.RepeatWindowSeconds)));

			// A ROLLING HOUR, counted from the first act rather than the last: a sliding window that
			// renews on every act would let a steady loop run for ever without the count ever
			// expiring, which is the one shape this is here to stop.
			var key = Counter(who);
			var now = _cache.TryGetValue<int>(key, out var ran) ? ran : 0;
			if (now == 0) _cache.Set(key, 1, TimeSpan.FromHours(1));
			else _cache.Set(key, now + 1, new MemoryCacheEntryOptions
			{
				AbsoluteExpiration = _cache.TryGetValue<DateTimeOffset>(key + ":until", out var u)
					? u : DateTimeOffset.UtcNow.AddHours(1),
			});
			if (now == 0) _cache.Set(key + ":until", DateTimeOffset.UtcNow.AddHours(1), TimeSpan.FromHours(1));
		}

		/// <summary>Whether an administrator has halted the assistant.</summary>
		public bool Stop()
		{
			try { return File.Exists(_stopPath); }
			catch { return false; }   // an unreadable path must not stop the hospital working
		}

		private string? Who()
		{
			var user = _http.HttpContext?.User;
			if (user?.Identity?.IsAuthenticated != true) return null;
			var name = user.Identity.Name;
			return string.IsNullOrWhiteSpace(name) ? null : name;
		}

		private static string Counter(string who) => "aibudget:" + who;

		/// <summary>One act with one set of values — the thing that must not happen twice over.</summary>
		/// <remarks>
		/// HASHED, because the values are a patient's name, an amount, a lot number. A cache key is
		/// not a place to leave those lying around, and nothing here needs to read them back.
		/// </remarks>
		private static string Repeat(string who, string actKey,
			IReadOnlyDictionary<string, string?>? parameters)
		{
			var sb = new StringBuilder(actKey);
			if (parameters != null)
				foreach (var kv in parameters.OrderBy(k => k.Key, StringComparer.Ordinal))
					sb.Append('\u001f').Append(kv.Key).Append('=').Append(kv.Value ?? "");
			var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
			return "airepeat:" + who + ":" + Convert.ToHexString(hash, 0, 12).ToLowerInvariant();
		}
	}
}
