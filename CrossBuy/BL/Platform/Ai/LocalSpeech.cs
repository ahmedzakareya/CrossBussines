using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.Models.Platform;
using Microsoft.Extensions.Configuration;

namespace CrossBuy.BL.Platform.Ai
{
	// =================================================================================================
	// SPEECH TO TEXT ON THIS MACHINE — the one way a recording becomes words.
	//
	// Whisper runs in the internal AI service (crossbuy_ai /speech/transcribe). Nothing leaves the building:
	// the egress policy approves the purpose (SpeechTranscription, PersonalData) before a byte is sent, and
	// its approval is what the proxy client demands. The owner's rule is absolute — no external AI, ever —
	// so the browser's own recogniser (which streams the voice to a vendor) is never used for this.
	//
	// ONE COPY. The voice-message transcriber, the clinic scribe and the page assistant's microphone each
	// had, or would have had, these same twenty lines; a change to the policy request would then have had
	// to be made three times. Each caller keeps its OWN gate (who may hear this recording) and its own
	// storage; this only turns approved bytes into words, and says honestly when it could not.
	// =================================================================================================
	public static class LocalSpeech
	{
		/// <summary>What the speech service said.</summary>
		/// <param name="Status">The HTTP status of the service's reply; 0 when the egress policy refused,
		/// -1 when the service did not answer at all.</param>
		public sealed record Heard(int Status, string Text, string? Language, string? Model,
			decimal? AudioSeconds, decimal? WorkSeconds, string? Refusal)
		{
			public bool Ok => Status == 200;
			/// Down, refused, or not installed — "try again later", never "your recording was bad".
			public bool Unavailable => Status is 0 or -1 or 401 or 503 || Status >= 500;
			public bool TooLong => Status == 413;
		}

		public static async Task<Heard> TranscribeAsync(IAiService ai, IAiEgressPolicy egress, IAiProviderAuthority providers,
			IConfiguration config, int companyId, byte[] audio, string? language, CancellationToken ct,
			// A SPOKEN COMMAND: small weights, greedy decoding — answered in seconds rather than a minute on a busy box.
			bool quick = false)
		{
			var payload = new { audioBase64 = Convert.ToBase64String(audio), language, quick };
			var scope = OpenAiOptions.FromConfiguration(config).Scope;
			var decision = await egress.EvaluateAsync(new AiEgressRequest
			{
				Purpose = AiEgressPurpose.SpeechTranscription,
				Destination = AiDestinationResolver.Resolve(config, AiEgressPurpose.SpeechTranscription, providers.Assess(DateTime.UtcNow, scope).State),
				ProviderScope = scope,
				// A recording of a person's voice: the policy keeps it inside the building, for this purpose only.
				Classification = AiDataClassification.PersonalData,
				DataCompanyId = companyId,
				PayloadBytes = System.Text.Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(payload)),
			}, ct);
			if (!decision.Allowed || decision.Approval == null)
				return new Heard(0, "", null, null, null, null, decision.Reason?.ToString());

			AiProxyResult r;
			try { r = await ai.PostAsync(decision.Approval, "/speech/transcribe", payload, ct); }
			catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
			{
				return new Heard(-1, "", null, null, null, null, e.GetType().Name);
			}
			if (r.Status != 200) return new Heard(r.Status, "", null, null, null, null, null);

			using var doc = JsonDocument.Parse(r.Json);
			var j = doc.RootElement;
			return new Heard(200,
				j.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "",
				j.TryGetProperty("language", out var l) ? l.GetString() : null,
				j.TryGetProperty("model", out var md) ? md.GetString() : null,
				j.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? (decimal)d.GetDouble() : null,
				j.TryGetProperty("seconds", out var s) && s.ValueKind == JsonValueKind.Number ? (decimal)s.GetDouble() : null,
				null);
		}
	}
}
