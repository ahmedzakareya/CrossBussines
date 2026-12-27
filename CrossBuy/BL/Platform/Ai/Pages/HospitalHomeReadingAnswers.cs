using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// A PATIENT'S LATEST HOME READINGS, read aloud on any hospital screen (p137, home readings stage 3).
	//
	//   · «آخر قراءات المريض المنزلية MRN-100042» → the patient's latest home readings (blood pressure, pulse, blood sugar),
	//     each marked when it is outside the patient's alert limits, and whose limits they are (the patient's own or the
	//     hospital's defaults).
	//
	// THE SAME GATES AS THE TREND: the hospital clinical-read right, and the file's own gate (a restricted file is refused
	// and the refusal logged). A read leaves the file's access line, marked as through the assistant. The patient is
	// named by the file number only, so no name is read here. Home readings are the patient's own, never NEWS2, and this
	// layer writes nothing.
	// =================================================================================================
	public static class HospitalHomeReadingAnswers
	{
		public const string AssistantScreen = HospitalAccessTrailRules.AssistantPrefix + "hospital.homereadings";
		public const int Take = 10;

		/// <summary>Does the sentence ask for home readings? Pure: exposed for the tests.</summary>
		public static bool AsksHome(string? q)
		{
			var w = ArabicText.Words(q);
			bool home = w.Any(x => x.Contains("منزل", StringComparison.Ordinal) || x.Contains("بيت", StringComparison.Ordinal) || x is "home");
			bool reading = w.Any(x => x.Contains("قراء", StringComparison.Ordinal) || x.Contains("قياس", StringComparison.Ordinal) || x.StartsWith("reading", StringComparison.Ordinal));
			return home && reading;
		}

		/// <summary>One reading in words, marked when outside the limits. Pure: exposed for the tests.</summary>
		public static AskText Line(HospitalHomeReading r, IReadOnlyList<string> outside)
		{
			string at = "⁦" + HospitalNursingService.UtcToWard(r.MeasuredAt).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + "⁩";
			string atEn = HospitalNursingService.UtcToWard(r.MeasuredAt).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
			string mark = outside.Count > 0 ? " — خارج حدود التنبيه" : "", markEn = outside.Count > 0 ? " — outside the alert limits" : "";
			if (r.Kind == HospitalHomeReadingKind.BloodPressure)
			{
				string bp = $"{r.Systolic}/{r.Diastolic}";
				string pulseAr = r.Pulse is int p ? $"، النبض ⁦{p}⁩" : "", pulseEn = r.Pulse is int pe ? $", pulse {pe}" : "";
				return AskText.Of($"• {at}: الضغط ⁦{bp}⁩ mmHg{pulseAr}{mark}", $"• {atEn}: blood pressure {bp} mmHg{pulseEn}{markEn}");
			}
			string meal = r.MealTiming ?? "";
			var (mealAr, mealEn) = meal switch
			{
				HospitalHomeMealTiming.Fasting => ("صائم", "fasting"),
				HospitalHomeMealTiming.BeforeMeal => ("قبل الوجبة", "before a meal"),
				HospitalHomeMealTiming.AfterMeal => ("بعد الوجبة", "after a meal"),
				_ => ("في أي وقت", "random"),
			};
			return AskText.Of($"• {at}: السكر ⁦{r.GlucoseMgDl}⁩ mg/dL ({mealAr}){mark}", $"• {atEn}: blood sugar {r.GlucoseMgDl} mg/dL ({mealEn}){markEn}");
		}

		/// <summary>The limits in words. Pure: exposed for the tests.</summary>
		public static AskText Limits(HospitalHomeLimits l) => AskText.Of(
			(l.Own ? "حدود هذا المريض" : "حدود المستشفى الافتراضية") + $": الانقباضي ⁦{l.SysLow}–{l.SysHigh}⁩، الانبساطي ⁦{l.DiaLow}–{l.DiaHigh}⁩، النبض ⁦{l.PulseLow}–{l.PulseHigh}⁩، السكر ⁦{l.GlucoseLow}–{l.GlucoseHigh}⁩ mg/dL.",
			(l.Own ? "This patient's own limits" : "The hospital's default limits") + $": systolic {l.SysLow}–{l.SysHigh}, diastolic {l.DiaLow}–{l.DiaHigh}, pulse {l.PulseLow}–{l.PulseHigh}, blood sugar {l.GlucoseLow}–{l.GlucoseHigh} mg/dL.");

		/// The answer about a patient's home readings, or null when the sentence is not about them.
		internal static async Task<PageAnswer?> AnswerAsync(IServiceProvider sp, CrossBuy.Models.Platform.BusinessContext ctx, string question, CancellationToken ct)
		{
			if (!AsksHome(question)) return null;
			// home readings are clinical content of the file, as on the trend: hospital clinical-read
			if (!await sp.GetRequiredService<IHospitalAccessService>().CanAsync(ctx, HospitalActions.ClinicalRead, null, ct))
				return AccSay.Say(AskText.Of("القراءات المنزلية من المحتوى السريري لملف المريض، وتحتاج صلاحية القراءة السريرية في المستشفى.",
					"Home readings are clinical content of the patient's file and need the hospital clinical-read permission."));
			int co = ctx.CompanyId;
			bool ar = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			var db = sp.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>();
			List<int> withReadings;
			try { withReadings = await db.Set<HospitalHomeReading>().AsNoTracking().Where(r => r.CompanyId == co).Select(r => r.PatientId).Distinct().Take(5000).ToListAsync(ct); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { withReadings = new List<int>(); }   // the slice not applied
			// by the file number only: the number names one file, and no name is read
			var files = await db.HospitalPatients.AsNoTracking().Where(p => p.CompanyId == co && withReadings.Contains(p.ID)).Select(p => new { p.ID, p.Mrn }).ToListAsync(ct);
			var named = files.Where(f => !string.IsNullOrEmpty(f.Mrn) && ArabicText.SaysCode(question, f.Mrn)).ToList();
			if (named.Count != 1)
			{
				// the number may name a file with no home reading
				var any = await db.HospitalPatients.AsNoTracking().Where(p => p.CompanyId == co).Select(p => p.Mrn).Where(m => m != null && question.Contains(m)).FirstOrDefaultAsync(ct);
				return any != null
					? AccSay.Say(AskText.Of($"لا قراءات منزلية في الملف ⁦{any}⁩.", $"File {any} has no home readings."))
					: AccSay.Say(AskText.Of("لأي ملف؟ اذكر رقم ملف المريض، مثل «آخر قراءات المريض المنزلية MRN-100042».",
						"For which file? Give the patient's file number, e.g. “latest home readings MRN-100042”."));
			}
			var who = named[0];
			// the file's own gate: a restricted file is refused and the refusal logged
			if (!await CrossBuy.BL.Reporting.HospitalDocumentGate.OpensAsync(sp, db, ctx, who.ID, ct))
			{
				await HospitalAccessTrail.RefusedAsync(db, co, ctx.EmployeeId, who.ID, HospitalRecordKind.Patient, who.ID, AssistantScreen, DateTime.UtcNow, ct);
				return AccSay.Say(AskText.Of($"الملف ⁦{who.Mrn}⁩ مقيَّد، ولا يُقرأ من هنا.", $"File {who.Mrn} is restricted and is not read from here."));
			}
			await LogReadAsync(db, co, ctx.EmployeeId, who.ID, ct);
			var rows = await HospitalHomeReadingRules.LatestAsync(db, co, who.ID, Take, ct);
			var limits = await HospitalHomeAlertService.LimitsAsync(db, co, who.ID, ct);
			var lines = rows.Select(r => Line(r, limits == null ? Array.Empty<string>() : HospitalHomeAlertRules.Outside(limits, r))).ToList();
			int outCount = limits == null ? 0 : rows.Count(r => HospitalHomeAlertRules.Outside(limits, r).Count > 0);
			var facts = lines.Select(l => ar ? l.Ar : l.En).ToList();
			if (limits != null) facts.Add(ar ? Limits(limits).Ar : Limits(limits).En);
			return new PageAnswer
			{
				Answered = true,
				Spoken = AskText.Of(
					$"آخر قراءات الملف ⁦{who.Mrn}⁩ المنزلية: ⁦{rows.Count}⁩" + (outCount > 0 ? $"، منها ⁦{outCount}⁩ خارج حدود التنبيه." : "، كلها ضمن حدود التنبيه." ) + " أدخلها المريض من جهازه في البيت، ولم يتحقق منها ممرض، ولا تدخل في NEWS2.",
					$"File {who.Mrn}'s latest home readings: {rows.Count}" + (outCount > 0 ? $", {outCount} of them outside the alert limits." : ", all within the alert limits.") + " Entered by the patient from a home device, not checked by a nurse, and never counted in NEWS2."),
				Facts = facts,
				Notes = AskText.Of("الرسم والجدول وحدود التنبيه في ملف المريض، تبويب «العلامات الحيوية».", "The charts, the table and the alert limits are on the patient's file, «Vital signs» tab."),
			};
		}

		/// The file's access line, as an open of the file through the assistant. Never throws: the answer goes on.
		private static async Task LogReadAsync(CrossBuy.Models.Context.CrossDbContext db, int co, int? employeeId, int patientId, CancellationToken ct)
		{
			var row = new HospitalPatientAccessLog { CompanyId = co, PatientId = patientId, EmployeeId = employeeId, Action = HospitalPatientAccessActions.Open, At = DateTime.UtcNow, Screen = AssistantScreen };
			try { db.HospitalPatientAccessLogs.Add(row); await db.SaveChangesAsync(ct); }
			catch (Exception ex) when (ex is not OperationCanceledException) { db.Entry(row).State = EntityState.Detached; }
		}
	}
}
