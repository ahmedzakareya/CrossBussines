using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace CrossBuy.BL.Platform.Ai
{
	/// <summary>
	/// WHAT THE READING SERVICE WAS DOING, so a reading that ran past its limit is explained by the real state.
	/// </summary>
	/// <remarks>
	/// Every time-out used to say «القراءة بطيئة الآن — الذاكرة ممتلئة», also when 15 GB was free and the reading model
	/// was simply loading for the first time (2026-12-18). Now the AI service's open /ready is asked just before the
	/// read and again after a time-out:
	/// <list type="bullet">
	/// <item>the reading model was cold before the read: it was starting, so «القارئ يبدأ الآن، أعد المحاولة بعد لحظات»;</item>
	/// <item>the service says free memory is below what the model needs: the memory sentence, now true;</item>
	/// <item>otherwise: the reading took longer than allowed, with no cause claimed.</item>
	/// </list>
	/// /ready is open and carries no business data, and nothing is sent to it, so this is not an egress (the same
	/// as LocalChat's /health). It never starts the model, and it gives up after three seconds.
	/// </remarks>
	public static class ReaderReadiness
	{
		public sealed record State(string Vision, bool Slow);

		public const string Starting = "starting", Slow = "slow", Late = "late";

		/// <summary>The time-out's code, from the state before the read and the state after it (either may be unknown).</summary>
		public static string TimeoutCode(State? before, State? after)
		{
			if (before?.Vision == "cold") return Starting;
			if (after?.Slow == true || (after == null && before?.Slow == true)) return Slow;
			return Late;
		}

		/// <summary>/ready's answer, or null when it is not the expected shape.</summary>
		public static State? Parse(string? json)
		{
			if (string.IsNullOrWhiteSpace(json)) return null;
			try
			{
				using var doc = JsonDocument.Parse(json);
				var r = doc.RootElement;
				if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("vision", out var v) || v.ValueKind != JsonValueKind.String)
					return null;
				var slow = r.TryGetProperty("slow", out var s) && s.ValueKind == JsonValueKind.True;
				return new State(v.GetString() ?? "", slow);
			}
			catch (JsonException) { return null; }
		}

		/// <summary>Asks the AI service's /ready; null when it does not answer within three seconds.</summary>
		public static async Task<State?> ProbeAsync(IHttpClientFactory factory, IConfiguration config, CancellationToken ct)
		{
			try
			{
				using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
				limit.CancelAfter(TimeSpan.FromSeconds(3));
				var c = factory.CreateClient("reader-ready");
				var root = (config["AiService:BaseUrl"] ?? "http://localhost:8000").TrimEnd('/');
				using var r = await c.GetAsync(root + "/ready", limit.Token);
				return r.IsSuccessStatusCode ? Parse(await r.Content.ReadAsStringAsync(limit.Token)) : null;
			}
			catch (Exception e) when (e is HttpRequestException or TaskCanceledException or OperationCanceledException) { return null; }
		}
	}
}
