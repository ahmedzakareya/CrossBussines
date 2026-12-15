using CrossBuy.Models.Context.Hospital;

namespace CrossBuy.BL.Hospital
{
	/// One procedure of the standard dental catalogue.
	public sealed record HospitalStandardDentalProcedure(string Cdt, string Ar, string En, string Category, int Minutes,
		int? Surfaces = null, string? Work = null, bool Tooth = false, bool Lab = false, bool Preauth = false, bool NotCovered = false)
	{
		/// The hospital's own service code for it: DEN- and the CDT digits (DEN-2391), apart from a clinic's own DEN-100 style.
		public string Code => "DEN-" + Cdt[1..];
	}

	/// Dental phase 1c: the standard dental procedure catalogue a new clinic loads in one step (Dentistry › Chair schedule ›
	/// Standard procedures), each with its CDT code, Arabic and English names, dental category, chair time and how it is
	/// done (surfaces, whole-tooth work, one tooth, or the mouth). The clinic ticks what it offers and prices each; nothing
	/// loads without a price, and a procedure the clinic already has (same CDT code or service code) is not loaded twice.
	public static class HospitalDentalCatalogue
	{
		private const string Dx = HospitalDentalCategory.Diagnostic, Pv = HospitalDentalCategory.Preventive, Rs = HospitalDentalCategory.Restorative,
			En = HospitalDentalCategory.Endodontic, Pr = HospitalDentalCategory.Prosthetic, Sg = HospitalDentalCategory.Surgery,
			Im = HospitalDentalCategory.Implant, Cs = HospitalDentalCategory.Cosmetic;

		public static readonly IReadOnlyList<HospitalStandardDentalProcedure> All = new HospitalStandardDentalProcedure[]
		{
			// diagnostic
			new("D0120", "تقييم دوري للفم", "Periodic oral evaluation", Dx, 15),
			new("D0140", "تقييم محدود لمشكلة محددة", "Limited, problem-focused evaluation", Dx, 15),
			new("D0150", "تقييم شامل للفم", "Comprehensive oral evaluation", Dx, 30),
			new("D0180", "تقييم شامل للثة", "Comprehensive periodontal evaluation", Dx, 30),
			new("D0220", "صورة أشعة ذروية", "Periapical radiograph, first image", Dx, 10, Tooth: true),
			new("D0272", "صورتا أشعة مجنحة", "Bitewing radiographs, two images", Dx, 10),
			new("D0274", "أربع صور أشعة مجنحة", "Bitewing radiographs, four images", Dx, 15),
			new("D0330", "صورة أشعة بانورامية", "Panoramic radiograph", Dx, 15),
			new("D0367", "أشعة مقطعية مخروطية للفكين", "Cone-beam CT, both jaws", Dx, 30, Preauth: true),
			// preventive and periodontal
			new("D1110", "تنظيف وقائي للبالغين", "Prophylaxis, adult", Pv, 45),
			new("D1120", "تنظيف وقائي للأطفال", "Prophylaxis, child", Pv, 30),
			new("D1206", "طلاء الفلورايد", "Fluoride varnish", Pv, 10),
			new("D1351", "سادّ الشقوق لسن واحدة", "Sealant, per tooth", Pv, 15, Tooth: true),
			new("D1510", "حافظ مسافة ثابت في جانب واحد", "Space maintainer, fixed, unilateral", Pv, 30, Tooth: true, Lab: true),
			new("D4341", "تقليح الجذور وكشطها لربع فكّ", "Scaling and root planing, per quadrant", Pv, 45, Preauth: true),
			new("D4910", "صيانة اللثة", "Periodontal maintenance", Pv, 45),
			// restorative
			new("D2140", "حشوة أملغم لسطح واحد", "Amalgam, one surface", Rs, 30, Surfaces: 1),
			new("D2150", "حشوة أملغم لسطحين", "Amalgam, two surfaces", Rs, 40, Surfaces: 2),
			new("D2330", "حشوة تجميلية لسطح واحد في سن أمامية", "Resin composite, one surface, anterior", Rs, 30, Surfaces: 1),
			new("D2331", "حشوة تجميلية لسطحين في سن أمامية", "Resin composite, two surfaces, anterior", Rs, 40, Surfaces: 2),
			new("D2391", "حشوة تجميلية لسطح واحد في سن خلفية", "Resin composite, one surface, posterior", Rs, 30, Surfaces: 1),
			new("D2392", "حشوة تجميلية لسطحين في سن خلفية", "Resin composite, two surfaces, posterior", Rs, 40, Surfaces: 2),
			new("D2393", "حشوة تجميلية لثلاثة أسطح في سن خلفية", "Resin composite, three surfaces, posterior", Rs, 45, Surfaces: 3),
			new("D2394", "حشوة تجميلية لأربعة أسطح أو أكثر في سن خلفية", "Resin composite, four or more surfaces, posterior", Rs, 50, Surfaces: 4),
			new("D2950", "بناء قلب السن", "Core buildup, including any pins", Rs, 30, Tooth: true),
			new("D2954", "وتد وقلب جاهزان", "Prefabricated post and core", Rs, 30, Tooth: true),
			// endodontic
			new("D3220", "بتر اللب", "Therapeutic pulpotomy", En, 30, Tooth: true),
			new("D3310", "علاج عصب لسن أمامية", "Root canal, anterior tooth", En, 60, Work: HospitalToothWork.RootCanal, Preauth: true),
			new("D3320", "علاج عصب لضاحك", "Root canal, premolar", En, 75, Work: HospitalToothWork.RootCanal, Preauth: true),
			new("D3330", "علاج عصب لرحى", "Root canal, molar", En, 90, Work: HospitalToothWork.RootCanal, Preauth: true),
			new("D3346", "إعادة علاج العصب لسن أمامية", "Root canal retreatment, anterior", En, 75, Work: HospitalToothWork.RootCanal, Preauth: true),
			// prosthetic
			new("D2740", "تاج خزفي", "Crown, porcelain or ceramic", Pr, 60, Work: HospitalToothWork.Crown, Lab: true, Preauth: true),
			new("D2750", "تاج خزفي على معدن", "Crown, porcelain fused to metal", Pr, 60, Work: HospitalToothWork.Crown, Lab: true, Preauth: true),
			new("D6750", "تاج داعم لجسر، خزف على معدن", "Bridge retainer crown, porcelain fused to metal", Pr, 60, Work: HospitalToothWork.Crown, Lab: true, Preauth: true),
			new("D6240", "سن معلّقة في جسر، خزف على معدن", "Bridge pontic, porcelain fused to metal", Pr, 45, Tooth: true, Lab: true, Preauth: true),
			new("D5110", "طقم أسنان كامل للفك العلوي", "Complete denture, upper", Pr, 45, Lab: true, Preauth: true),
			new("D5120", "طقم أسنان كامل للفك السفلي", "Complete denture, lower", Pr, 45, Lab: true, Preauth: true),
			new("D5213", "طقم جزئي علوي بهيكل معدني", "Partial denture, upper, cast metal framework", Pr, 45, Lab: true, Preauth: true),
			new("D9944", "واقي إطباق صلب لقوس كامل", "Occlusal guard, hard, full arch", Pr, 30, Lab: true),
			// surgery
			new("D7140", "خلع سن بازغة", "Extraction, erupted tooth", Sg, 30, Work: HospitalToothWork.Extraction),
			new("D7210", "خلع جراحي لسن بازغة", "Surgical extraction, erupted tooth", Sg, 45, Work: HospitalToothWork.Extraction),
			new("D7220", "خلع سن منطمرة في النسيج الرخو", "Removal of impacted tooth, soft tissue", Sg, 60, Work: HospitalToothWork.Extraction),
			new("D7240", "خلع سن منطمرة كليًا في العظم", "Removal of impacted tooth, completely bony", Sg, 90, Work: HospitalToothWork.Extraction, Preauth: true),
			new("D7310", "تسوية السنخ مع الخلع لربع فكّ", "Alveoloplasty with extractions, per quadrant", Sg, 45),
			new("D7953", "طعم عظمي لحفظ السنخ", "Bone graft for ridge preservation", Sg, 45, Tooth: true, Preauth: true),
			// implant
			new("D6010", "زرعة سنية (جسم الزرعة)", "Implant body, endosteal", Im, 90, Work: HospitalToothWork.Implant, Preauth: true, NotCovered: true),
			new("D6057", "دعامة مخصصة للزرعة", "Custom implant abutment", Im, 45, Tooth: true, Lab: true, NotCovered: true),
			new("D6065", "تاج خزفي على زرعة", "Implant-supported crown, porcelain or ceramic", Im, 60, Tooth: true, Lab: true, NotCovered: true),
			// cosmetic
			new("D2962", "قشرة خزفية", "Labial veneer, porcelain laminate", Cs, 60, Tooth: true, Lab: true, NotCovered: true),
			new("D9972", "تبييض في العيادة لفك واحد", "External bleaching, in office, per arch", Cs, 60, NotCovered: true),
			new("D9975", "تبييض منزلي لفك واحد", "External bleaching, at home, per arch", Cs, 20, NotCovered: true),
		};

		public static HospitalStandardDentalProcedure? Of(string? cdt) => All.FirstOrDefault(p => p.Cdt == cdt);
	}
}
