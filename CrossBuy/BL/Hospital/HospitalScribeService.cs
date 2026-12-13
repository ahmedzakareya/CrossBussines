using System.Text.Json;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	public sealed record HospitalScribeResult(bool Ok, string? Code, string? Transcript, string? Language, HospitalScribeDraft? Draft);

	// ==========================================================================================
	// HOSPITAL H254 — AMBIENT DOCUMENTATION. The doctor records the visit on the consultation screen; the recording is
	// turned into words by the hospital's own speech service (the same internal Whisper and the same egress purpose as a
	// voice message — SpeechTranscription, PersonalData, kept inside the building) and drafted into the SOAP fields by
	// HospitalScribeRules. The recording itself is never stored. What was heard and drafted is logged (who, which visit,
	// when, the transcript) so a note can be traced; the note is saved only by the doctor, as always.
	// ==========================================================================================
	public sealed class HospitalScribeService
	{
		public const int MaxAudioBytes = 1_400_000;   // the speech service takes about a minute and a half per piece
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		private readonly IAiService _ai;
		private readonly IAiEgressPolicy _egress;
		private readonly IAiProviderAuthority _providers;
		private readonly IConfiguration _config;
		public HospitalScribeService(CrossDbContext db, IHospitalAccessService access, IAiService ai, IAiEgressPolicy egress, IAiProviderAuthority providers, IConfiguration config)
		{ _db = db; _access = access; _ai = ai; _egress = egress; _providers = providers; _config = config; }

		public async Task<HospitalScribeResult> TranscribeAsync(BusinessContext ctx, int encounterId, byte[] audio, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Consult, null, ct)) return new(false, "forbidden", null, null, null);
			var e = await _db.Set<HospitalEncounter>().AsNoTracking().FirstOrDefaultAsync(x => x.ID == encounterId && x.CompanyId == ctx.CompanyId, ct);
			if (e == null) return new(false, "not_found", null, null, null);
			if (e.Status != HospitalEncounterStatus.Draft) return new(false, "signed", null, null, null);
			if (audio.Length == 0) return new(false, "empty", null, null, null);
			if (audio.Length > MaxAudioBytes) return new(false, "too_long", null, null, null);

			// The egress approval and the call are LocalSpeech's, shared with voice messages and the page assistant.
			var heard = await LocalSpeech.TranscribeAsync(_ai, _egress, _providers, _config, ctx.CompanyId, audio, null, ct);
			if (heard.TooLong) return new(false, "too_long", null, null, null);
			if (!heard.Ok) return new(false, "not_available", null, null, null);
			string text = heard.Text;
			string? lang = heard.Language;
			var draft = HospitalScribeRules.Draft(text);
			try
			{
				_db.Add(new HospitalScribeLog { CompanyId = ctx.CompanyId, EncounterId = e.ID, PatientId = e.PatientId, Transcript = text.Length > 8000 ? text[..8000] : text, Language = lang, At = nowUtc, ByEmployeeId = ctx.EmployeeId });
				await _db.SaveChangesAsync(ct);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { _db.ChangeTracker.Clear(); }   // the draft still helps; the trail waits for the slice
			return new(true, null, text, lang, draft);
		}
	}
}
