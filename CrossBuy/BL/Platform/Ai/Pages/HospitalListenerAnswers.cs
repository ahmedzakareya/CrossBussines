using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Hospital;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// p138 — «هل جهاز التحاليل متصل؟», read aloud on any hospital screen.
	//
	//   Each port a machine connects to: whether it is open (and if not, why, in plain words), the last message and what
	//   the device was told, and «no message since …» when it has been quiet longer than its span. The SAME read as the
	//   interfaces screen (HospitalListenerHealth), under the same right (hospital manage). The key is never read: only
	//   whether one is configured. This layer writes nothing.
	// =================================================================================================
	public static class HospitalListenerAnswers
	{
		/// <summary>Does the sentence ask whether a device is connected? Pure: exposed for the tests.</summary>
		public static bool AsksConnected(string? q)
		{
			var w = ArabicText.Words(q);
			bool link = w.Any(x => x.Contains("متصل", StringComparison.Ordinal) || x.Contains("يستمع", StringComparison.Ordinal) || x.Contains("اتصال", StringComparison.Ordinal)
				|| x is "connected" or "listening" or "online");
			bool device = w.Any(x => x.Contains("جهاز", StringComparison.Ordinal) || x.Contains("اجهز", StringComparison.Ordinal) || x.Contains("تحاليل", StringComparison.Ordinal)
				|| x.Contains("محلل", StringComparison.Ordinal) || x.Contains("منفذ", StringComparison.Ordinal) || x.Contains("منافذ", StringComparison.Ordinal)
				|| x is "device" or "devices" or "analyser" or "analyzer" or "machine" or "port" or "ports");
			return link && device;
		}

		/// <summary>Why a port is not open, in plain words. Pure: exposed for the tests.</summary>
		public static AskText Why(string? problem) => problem switch
		{
			HospitalListenState.PortInUse => AskText.Of("المنفذ مستخدم", "the port is in use"),
			HospitalListenState.NotOnThisServer => AskText.Of("العنوان غير موجود على هذا الخادم", "the address is not on this server"),
			HospitalListenState.NoPermission => AskText.Of("لا صلاحية لفتح المنفذ", "no permission to open the port"),
			HospitalListenState.Failed => AskText.Of("تعذّر فتح المنفذ", "the port could not be opened"),
			_ => AskText.Of("لم يبدأ الاستماع بعد", "not started yet"),
		};

		/// <summary>One port in words. Pure: exposed for the tests.</summary>
		public static AskText Line(HospitalListenerLine l)
		{
			static string At(DateTime utc) => HospitalNursingService.UtcToWard(utc).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
			string head = $"• {l.Name} (⁦{l.Interface}⁩، {l.Protocol}) على المنفذ ⁦{l.Port}⁩: ", headEn = $"• {l.Name} ({l.Interface}, {l.Protocol}) on port {l.Port}: ";
			if (!l.Listening) { var why = Why(l.Problem); return AskText.Of(head + "لا يستمع — " + why.Ar + ".", headEn + "not listening — " + why.En + "."); }
			string state = l.SinceUtc is DateTime s ? $"يستمع منذ ⁦{At(s)}⁩" : "يستمع", stateEn = l.SinceUtc is DateTime se ? $"listening since {At(se)}" : "listening";
			string last = l.LastAt is DateTime la ? $"، آخر رسالة ⁦{At(la)}⁩ (⁦{l.LastAck}⁩)" : "، لم تصل رسالة بعد", lastEn = l.LastAt is DateTime le ? $", last message {At(le)} ({l.LastAck})" : ", no message yet";
			string quiet = l.Quiet ? $" — لا رسائل منذ أكثر من ⁦{l.QuietHours}⁩ ساعة" + (l.DefaultSpan ? " (المدة الافتراضية، وتُغيَّر من «تنبيه الصمت» للواجهة)" : "") : "",
				quietEn = l.Quiet ? $" — no message for more than {l.QuietHours} h" + (l.DefaultSpan ? " (the default span; the interface's «Silence alarm» changes it)" : "") : "";
			return AskText.Of(head + state + last + quiet + ".", headEn + stateEn + lastEn + quietEn + ".");
		}

		/// The answer about the device ports, or null when the sentence is not about them.
		internal static async Task<PageAnswer?> AnswerAsync(IServiceProvider sp, CrossBuy.Models.Platform.BusinessContext ctx, string question, CancellationToken ct)
		{
			if (!AsksConnected(question)) return null;
			// the interfaces screen's own right
			if (!await sp.GetRequiredService<IHospitalAccessService>().CanAsync(ctx, HospitalActions.Manage, null, ct))
				return AccSay.Say(AskText.Of("حالة منافذ الأجهزة من شاشة «واجهات الأجهزة»، وتحتاج صلاحية الإدارة في المستشفى.",
					"The state of the device ports is on the «Machine interfaces» screen and needs the hospital manage permission."));
			bool ar = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			var db = sp.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>();
			var lines = (await HospitalListenerHealth.ReadAsync(db, sp.GetService<IConfiguration>(), ctx.CompanyId, DateTime.UtcNow, ct)).Values.OrderBy(l => l.Port).ToList();
			if (lines.Count == 0)
				return AccSay.Say(AskText.Of("لا منفذ استماع مضبوط على هذا الخادم لأجهزة هذه المنشأة.", "No listening port is configured on this server for this facility's devices."));
			int on = lines.Count(l => l.Listening), off = lines.Count - on, quiet = lines.Count(l => l.Quiet);
			return new PageAnswer
			{
				Answered = true,
				Spoken = AskText.Of(
					$"منافذ الأجهزة: ⁦{lines.Count}⁩، يستمع منها ⁦{on}⁩" + (off > 0 ? $"، ولا يستمع ⁦{off}⁩" : "") + (quiet > 0 ? $"، وبلا رسائل منذ أكثر من مدتها ⁦{quiet}⁩." : "."),
					$"Device ports: {lines.Count}, {on} listening" + (off > 0 ? $", {off} not listening" : "") + (quiet > 0 ? $", {quiet} with no message for longer than their span." : ".")),
				Facts = lines.Select(l => ar ? Line(l).Ar : Line(l).En).ToList(),
				Notes = AskText.Of("التفاصيل في شاشة «واجهات الأجهزة» تحت اسم كل واجهة. المفتاح لا يُعرض، بل يُذكر أنه مضبوط فقط.",
					"The details are on the «Machine interfaces» screen under each interface's name. The key is never shown, only whether it is configured."),
			};
		}
	}
}
