using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// A TOOTH'S IMAGES, read aloud on the dental chart (the hospital tab's dental P2b, b73d5cbf).
	//
	//   · «أي صور الأشعة تُظهر السن 36 للمريض سامي؟»  → every imaging order of the patient tagged with that tooth, newest
	//     first, each with its files (pictures and DICOM series); or that none is tagged yet, and where teeth are tagged.
	//
	// THE LIST IS HospitalDentalToothImagesService.ForToothAsync's — the same call the tooth panel's «صور هذه السنّ» makes:
	// clinical-read, an exact tooth (HospitalToothImageRules.Shows: 11 is not in "111"), no latest-12 window. The tiles are
	// HospitalRadImageRules.Groups'. The tooth is typed in the facility's notation and read by HospitalToothNotation.Parse.
	// =================================================================================================
	public static class DentalToothImages
	{
		internal static readonly PageSay.ArNoun Orders = new("لا طلبات أشعة", "طلب أشعة واحد", "طلبا أشعة", "طلبات أشعة", "طلب أشعة");
		internal static readonly PageSay.ArNoun Tiles = new("لا ملفات", "ملف واحد", "ملفان", "ملفات", "ملفًا");

		private static bool Any(string? q, Func<string, bool> f) => ArabicText.Words(q).Any(f);

		/// <summary>Is the sentence about the images of a tooth: an image word and a tooth? Exposed for the tests.</summary>
		public static bool AsksImages(string? q)
			=> HospitalToothNotationPage.ToothSaid(q) != null
				&& Any(q, w => w.Contains("صور", StringComparison.Ordinal) || w.Contains("اشع", StringComparison.Ordinal) || w.Contains("راديو", StringComparison.Ordinal)
					|| w is "image" or "images" or "imaging" or "xray" or "xrays" or "x-ray" or "x-rays" or "radiograph" or "radiographs" or "ray" or "rays");

		/// The tooth's orders said: how many, the newest; each order a line with its accession, name, day, stage and files.
		public static (AskText Spoken, List<AskText> Facts) Say(IReadOnlyList<HospitalToothImageOrder> orders, string tooth, string pAr, string pEn)
		{
			var who = AskText.Of($"للسن {tooth} عند المريض {pAr}", $"for tooth {tooth} of {pEn}");
			if (orders.Count == 0)
				return (AskText.Of($"لم تُربط أي صورة أشعة {who.Ar} بعد. تُربط الأسنان بطلب الأشعة من تبويب «الأشعة والصور» في مخطط الأسنان، بزر الربط.",
					$"No imaging is tagged {who.En} yet. Teeth are tagged on an imaging order from the «X-rays & photos» tab of the chart, with the tag button."), new List<AskText>());
			var facts = orders.Select(Line).ToList();
			var newest = orders[0];
			int files = orders.Sum(o => HospitalRadImageRules.Groups(o.Files).Count);
			// Agreement follows the count: «طلب واحد مربوط … فيه», «طلبا أشعة مربوطان … فيهما … أحدثهما», «طلبات مربوطة … فيها … أحدثها».
			var (tied, inIt, newestAr) = orders.Count switch
			{
				1 => ("مربوط", "فيه", $"وهو ⁦{newest.AccessionNo}⁩ بتاريخ ⁦{newest.At:yyyy-MM-dd}⁩"),
				2 => ("مربوطان", "فيهما", $"أحدثهما ⁦{newest.AccessionNo}⁩ بتاريخ ⁦{newest.At:yyyy-MM-dd}⁩"),
				_ => ("مربوطة", "فيها", $"أحدثها ⁦{newest.AccessionNo}⁩ بتاريخ ⁦{newest.At:yyyy-MM-dd}⁩"),
			};
			return (AskText.Of($"صور الأشعة {who.Ar}: {PageSay.Ar(orders.Count, Orders)} {tied} بهذه السن، {inIt} {PageSay.Ar(files, Tiles)}، {newestAr}.",
				$"Imaging {who.En}: {orders.Count} order{(orders.Count == 1 ? "" : "s")} tagged with this tooth, holding {files} file{(files == 1 ? "" : "s")}. The newest is {newest.AccessionNo} of {newest.At:yyyy-MM-dd}."), facts);
		}

		/// One order: accession, the exam, the day, where it stands, and what is attached (a DICOM series counts once).
		public static AskText Line(HospitalToothImageOrder o)
		{
			var groups = HospitalRadImageRules.Groups(o.Files);
			int series = groups.Count(g => g.First.IsDicom), scans = groups.Count(g => g.IsStl), pictures = groups.Count - series - scans;   // dental P2c: a 3D scan is said apart
			var stage = RadiologyPage.Stage(o.Status);
			string name = string.IsNullOrWhiteSpace(o.NameEn) ? o.Name : o.NameEn;
			var attAr = groups.Count == 0 ? "لا ملف مرفق بعد" : string.Join(" و", new[]
			{
				// Plain digits, never an isolate, right after the joining «و»: «و» then «3» in an isolate (U+2066…U+2069) glued in the panel (live 2026-12-16).
				pictures > 0 ? (pictures == 1 ? "صورة واحدة" : pictures == 2 ? "صورتان" : $"{pictures.ToString(CultureInfo.InvariantCulture)} صور") : null,
				series > 0 ? (series == 1 ? "سلسلة ⁦DICOM⁩ واحدة" : series == 2 ? "سلسلتا ⁦DICOM⁩" : $"{series.ToString(CultureInfo.InvariantCulture)} سلاسل ⁦DICOM⁩") : null,
				scans > 0 ? (scans == 1 ? "مسح ثلاثي الأبعاد واحد" : scans == 2 ? "مسحان ثلاثيا الأبعاد" : $"{scans.ToString(CultureInfo.InvariantCulture)} مسوح ثلاثية الأبعاد") : null,
			}.Where(x => x != null));
			var attEn = groups.Count == 0 ? "no file attached yet" : string.Join(" and ", new[]
			{
				pictures > 0 ? $"{pictures} picture{(pictures == 1 ? "" : "s")}" : null,
				series > 0 ? $"{series} DICOM series" : null,
				scans > 0 ? $"{scans} 3D scan{(scans == 1 ? "" : "s")}" : null,
			}.Where(x => x != null));
			return AskText.Of($"⁦{o.AccessionNo}⁩ — {o.Name} — ⁦{o.At:yyyy-MM-dd}⁩ — {stage.Ar} — {attAr}", $"{o.AccessionNo} — {name} — {o.At:yyyy-MM-dd} — {stage.En} — {attEn}");
		}

		private static readonly HashSet<string> Mine = new(StringComparer.Ordinal)
		{
			"صور", "الصور", "صوره", "اشعه", "الاشعه", "تظهر", "يظهر", "تبين", "السن", "سن", "للسن", "الضرس", "ضرس", "هذه", "المريض", "للمريض", "مريض",
			"images", "image", "xray", "xrays", "ray", "rays", "radiograph", "radiographs", "tooth", "show", "shows", "which", "patient", "for", "the", "of",
		};

		/// The dental chart's answer about a tooth's images, or null when the sentence is not about them.
		internal static async Task<PageAnswer?> AnswerAsync(IServiceProvider sp, BusinessContext ctx, string question, CancellationToken ct)
		{
			if (!AsksImages(question)) return null;
			// The patient's radiographs are clinical content: the service asks clinical-read too, and says null without it.
			if (!await sp.GetRequiredService<IHospitalAccessService>().CanAsync(ctx, HospitalActions.ClinicalRead, null, ct))
				return AccSay.Say(AskText.Of("صور أشعة السن من المحتوى السريري لملف المريض، وتحتاج صلاحية القراءة السريرية في المستشفى.",
					"A tooth's radiographs are clinical content of the patient's file and need the hospital clinical-read permission."));
			bool ar = AccSay.IsAr;
			var db = sp.GetRequiredService<CrossDbContext>();
			var notation = await HospitalToothNotation.NotationAsync(db, ctx.CompanyId, ct);
			if (HospitalToothNotation.Parse(HospitalToothNotationPage.ToothSaid(question), notation) is not int fdi)
				return AccSay.Say(AskText.Of($"لم أقرأ رقم سن صالحًا في ترقيم المنشأة ({HospitalToothNotationPage.NameOf(notation).Ar}). اكتب السن كما يظهر في المخطط، مثل «صور السن 36».",
					$"I could not read a valid tooth in this facility's notation ({HospitalToothNotationPage.NameOf(notation).En}). Write the tooth as the chart shows it, e.g. “images of tooth 36”."));
			int co = ctx.CompanyId;
			// The patients who have a tagged imaging order: the ones a tooth's images can be asked of.
			var pids = await db.HospitalRadOrders.AsNoTracking().Where(o => o.CompanyId == co && o.Teeth != null && o.Teeth != "")
				.Select(o => o.PatientId).Distinct().Take(5000).ToListAsync(ct);
			// step 4: a restricted file is found by its number only, and answered under the mask's words
			var mask = await HospitalNameMask.ForAsync(db, sp.GetRequiredService<IHospitalAccessService>(), ctx, ct);
			var people = (await db.HospitalPatients.AsNoTracking().Where(p => p.CompanyId == co && pids.Contains(p.ID))
				.Select(p => new { p.ID, p.Name, p.NameEn, p.Mrn }).ToListAsync(ct))
				.Select(p => new { p.ID, Name = (string?)mask.Name(p.ID, p.Name ?? ""), NameEn = p.NameEn == null ? null : (string?)mask.NameEn(p.ID, p.NameEn), p.Mrn }).ToList();
			string rest = string.Join(" ", (question ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !ArabicText.Words(w).Any(Mine.Contains)));
			var named = DentalPerioStage.Named(rest, people, p => p.Name ?? "", p => p.NameEn ?? "", p => p.Mrn ?? "");
			if (named.Count == 0)
				return AccSay.Say(AskText.Of("لأي مريض؟ اذكر اسمه أو رقم ملفه، مثل «أي صور الأشعة تُظهر السن 36 لـ MRN-100025؟». (يُسأل هنا عن المرضى الذين رُبطت أسنان بطلبات أشعتهم.)",
					"For which patient? Name them or the file number, e.g. “which X-rays show tooth 36 for MRN-100025?”. (Asked of patients whose imaging orders have teeth tagged.)"));
			if (named.Count > 1)
				return new PageAnswer
				{
					Answered = true,
					Spoken = AskText.Of("أي مريض تقصد؟ الاسم يطابق أكثر من مريض:", "Which patient? The name fits more than one patient:"),
					Facts = named.Take(12).Select(p => $"• {(ar ? p.Name : DisplayName.Or(p.NameEn, p.Name))} — {p.Mrn}").ToList(),
				};
			var who = named[0];
			var images = ActivatorUtilities.CreateInstance<HospitalRadImageService>(sp);
			var svc = ActivatorUtilities.CreateInstance<HospitalDentalToothImagesService>(sp, images);
			var orders = await svc.ForToothAsync(ctx, who.ID, fdi, null, ct) ?? Array.Empty<HospitalToothImageOrder>();
			var (spoken, facts) = Say(orders, HospitalToothNotation.Shown(fdi, notation), who.Name ?? "", DisplayName.Or(who.NameEn, who.Name));
			return new PageAnswer
			{
				Answered = true,
				Spoken = spoken,
				Facts = facts.Select(f => ar ? f.Ar : f.En).ToList(),
				Notes = AskText.Of("في مخطط الأسنان واللثة اضغط السن: «صور هذه السنّ» في آخر لوحة السن، وكل صورة أو سلسلة تُفتح في العارض.",
					"On the dental & perio chart, click the tooth: «Images of this tooth» ends the tooth panel, and each picture or series opens in the viewer."),
			};
		}
	}
}
