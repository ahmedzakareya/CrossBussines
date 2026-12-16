using CrossBuy.Models.Context.Hospital;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// DENTAL PHASE 1 — NOTE TEMPLATES PER PROCEDURE. The dental clinic gets its clinical notes on the same template engine
	// as every other clinic (H85/H98, laid in like the H268 specialty pack): concepts, then one template per kind of work,
	// published, so each note is versioned and editable in the designer. A dental visit opens with the template of its
	// procedure's category (ForCategory), not with every template the patient was ever seen on.
	//   Restorative  anaesthesia, isolation, caries depth, liner, material, shade, occlusion
	//   Endodontic   the visit's stage, irrigant, medicament between visits, temporary seal
	//   Surgery      the operative note: technique, bone removal, sutures, haemostasis, complications
	//   Perio        scaling and root planing: quadrants, plaque and bleeding scores, local antimicrobial, re-evaluation
	//   Prosthetic   the stage of a crown, bridge or denture: impression, shade, cement, margins, occlusion
	//   Implant      insertion torque and stability (ISQ), graft, healing protocol
	//   Preventive   fluoride varnish, sealants, plaque score, caries risk (CAMBRA)
	// Thresholds are the common clinical cut-offs, to be confirmed by the clinical lead.
	// ==========================================================================================
	public static class HospitalDentalNotePack
	{
		public const string Dept = "DENT";
		private const string L = HospitalCodeSystem.Local;
		private static HospitalPackConcept Choice(string code, string ar, string en, string choices) => new(code, L, HospitalConceptType.Choice, ar, en, Choices: choices);
		private const string YesNo = "Y|نعم|Yes\nN|لا|No";

		public static readonly IReadOnlyList<(string Code, string Ar, string En)> Departments = new[] { (Dept, "طب الأسنان", "Dentistry") };

		public static readonly IReadOnlyList<HospitalPackConcept> Concepts = new HospitalPackConcept[]
		{
			// shared across the notes
			new("72514-3", HospitalCodeSystem.Loinc, HospitalConceptType.Number, "شدة الألم", "Pain severity", "/10", 0, 0, 3),
			Choice("LOCAL-DENT-LA", "التخدير الموضعي", "Local anaesthesia",
				"N|دون تخدير|None\nI|ارتشاحي|Infiltration\nB|إحصار العصب السنخي السفلي|Inferior alveolar nerve block\nP|داخل الرباط اللثوي|Intraligamentary\nT|موضعي سطحي فقط|Topical only"),
			new("LOCAL-DENT-CARP", L, HospitalConceptType.Number, "عدد أمبولات المخدر", "Anaesthetic cartridges", "cartridges", 1, 0, 4),
			Choice("LOCAL-DENT-ISO", "العزل", "Isolation", "R|الحاجز المطاطي|Rubber dam\nC|لفائف القطن وشفط اللعاب|Cotton rolls and suction\nO|دون عزل|None"),
			Choice("LOCAL-DENT-SHADE", "اللون", "Shade",
				"A1|A1|A1\nA2|A2|A2\nA3|A3|A3\nA35|A3.5|A3.5\nB1|B1|B1\nB2|B2|B2\nC2|C2|C2\nBL|مبيّض|Bleach shade"),
			Choice("LOCAL-DENT-OCCL", "فُحص الإطباق وضُبط", "Occlusion checked and adjusted", YesNo),
			Choice("LOCAL-DENT-POSTOP", "شُرحت تعليمات ما بعد الإجراء", "Post-operative instructions given", YesNo),
			Choice("LOCAL-DENT-COMPL", "المضاعفات", "Complications",
				"0|لا مضاعفات|None\nR|بقي طرف جذر|Root tip retained\nOA|اتصال فموي جيبي|Oro-antral communication\nNV|إصابة عصبية محتملة|Possible nerve injury\nH|نزيف مستمر|Prolonged bleeding\nF|كسر في العظم أو السن المجاور|Fracture of bone or a neighbouring tooth"),
			// restorative
			Choice("LOCAL-DENT-CARIES", "عمق التسوس", "Caries depth",
				"E|في المينا|Enamel\nS|عاج سطحي|Shallow dentine\nD|عاج عميق|Deep dentine\nP|قريب من اللب|Near the pulp"),
			Choice("LOCAL-DENT-LINER", "البطانة أو القاعدة", "Liner or base",
				"N|لا شيء|None\nC|هيدروكسيد الكالسيوم|Calcium hydroxide\nG|زجاج أيونومري|Glass ionomer\nM|سيليكات الكالسيوم (MTA)|Calcium silicate (MTA)"),
			Choice("LOCAL-DENT-MAT", "مادة الحشو", "Filling material",
				"CR|راتنج مركّب|Composite resin\nGI|زجاج أيونومري|Glass ionomer\nRM|زجاج أيونومري معدّل بالراتنج|Resin-modified glass ionomer\nAM|أملغم|Amalgam"),
			// endodontic
			Choice("LOCAL-DENT-ENDO-STAGE", "مرحلة الزيارة", "Stage of this visit",
				"A|فتح الحجرة واستخراج اللب|Access and pulp extirpation\nS|تنظيف القنوات وتشكيلها|Cleaning and shaping\nO|حشو القنوات|Obturation\nR|إعادة العلاج|Retreatment"),
			Choice("LOCAL-DENT-IRRIG", "محلول الغسل", "Irrigant",
				"H1|هيبوكلوريت الصوديوم 1%|Sodium hypochlorite 1%\nH3|هيبوكلوريت الصوديوم 3%|Sodium hypochlorite 3%\nH5|هيبوكلوريت الصوديوم 5.25%|Sodium hypochlorite 5.25%\nCH|كلورهيكسيدين 2%|Chlorhexidine 2%\nED|EDTA 17%|EDTA 17%"),
			Choice("LOCAL-DENT-MED", "الدواء بين الزيارتين", "Medicament between visits", "N|لا شيء|None\nC|هيدروكسيد الكالسيوم|Calcium hydroxide\nL|ليديرميكس|Ledermix"),
			Choice("LOCAL-DENT-TEMP", "الحشوة المؤقتة", "Temporary seal", "N|لا شيء|None\nC|كافيت|Cavit\nG|زجاج أيونومري|Glass ionomer\nI|IRM|IRM"),
			// oral surgery
			Choice("LOCAL-DENT-EXO", "طريقة الخلع", "Extraction technique",
				"S|خلع بسيط|Simple (forceps or elevator)\nF|جراحي بشريحة|Surgical with a flap\nX|جراحي مع تقسيم السن|Surgical with sectioning"),
			Choice("LOCAL-DENT-BONE", "إزالة عظم", "Bone removal", YesNo),
			Choice("LOCAL-DENT-SUTURE", "الغرز", "Sutures", "N|لا غرز|None\nR|ممتصة|Resorbable\nP|غير ممتصة: تُزال لاحقًا|Non-resorbable, to be removed"),
			Choice("LOCAL-DENT-HAEM", "إيقاف النزيف", "Haemostasis",
				"P|بالضغط|Pressure\nS|إسفنجة جيلاتين أو مادة مرقئة|Gelatin sponge or haemostatic agent\nN|لم يتوقف بعد: يُتابَع|Not yet achieved: under watch"),
			// periodontal
			new("LOCAL-DENT-QUAD", L, HospitalConceptType.Number, "عدد الأرباع المعالجة", "Quadrants treated", "/4", 0, 1, 4),
			new("LOCAL-DENT-PI", L, HospitalConceptType.Number, "مؤشر اللويحة", "Plaque score", "%", 0, 0, 20),
			new("LOCAL-DENT-BOP", L, HospitalConceptType.Number, "النزف عند السبر", "Bleeding on probing", "%", 0, 0, 10),
			Choice("LOCAL-DENT-LAM", "مضاد ميكروبي موضعي", "Local antimicrobial",
				"N|لا شيء|None\nC|شريحة كلورهيكسيدين|Chlorhexidine chip\nM|ميكروكرات المينوسيكلين|Minocycline microspheres\nD|جل الدوكسيسيكلين|Doxycycline gel"),
			new("LOCAL-DENT-REEVAL", L, HospitalConceptType.Number, "إعادة التقييم بعد", "Re-evaluation after", "weeks", 0, 4, 12),
			Choice("LOCAL-DENT-OHI", "تعليمات نظافة الفم", "Oral hygiene instruction given", YesNo),
			// prosthetic
			Choice("LOCAL-DENT-PROS-STAGE", "مرحلة التركيبة", "Stage of the prosthesis",
				"P|تحضير السن|Tooth preparation\nI|الطبعة|Impression\nT|تجربة|Try-in\nC|تثبيت نهائي|Final cementation\nD1|طقم: الطبعة الأولية|Denture: primary impression\nD2|طقم: تسجيل الإطباق|Denture: bite registration\nD3|طقم: تجربة الأسنان|Denture: wax try-in\nD4|طقم: التسليم|Denture: delivery"),
			Choice("LOCAL-DENT-IMP", "نوع الطبعة", "Impression", "D|مسح رقمي|Digital scan\nP|سيليكون مضاف (PVS)|Addition silicone (PVS)\nA|ألجينات|Alginate"),
			Choice("LOCAL-DENT-CEMENT", "الإسمنت", "Cement",
				"G|زجاج أيونومري|Glass ionomer\nR|راتنجي ذاتي اللصق|Self-adhesive resin\nA|راتنجي لاصق|Adhesive resin\nT|مؤقت|Temporary"),
			Choice("LOCAL-DENT-MARGIN", "الحواف محكمة", "Margins sealed", YesNo),
			// implant
			new("LOCAL-DENT-TORQUE", L, HospitalConceptType.Number, "عزم الإدخال", "Insertion torque", "Ncm", 0, 25, 45),
			new("LOCAL-DENT-ISQ", L, HospitalConceptType.Number, "ثبات الزرعة (ISQ)", "Implant stability (ISQ)", "ISQ", 0, 60, 85),
			Choice("LOCAL-DENT-GRAFT", "تطعيم العظم", "Bone graft", "N|لا|None\nX|طعم صناعي أو حيواني|Xenograft or synthetic\nA|طعم ذاتي|Autograft\nS|رفع الجيب الفكي|Sinus lift"),
			Choice("LOCAL-DENT-HEAL", "طريقة الالتئام", "Healing protocol",
				"S|مغمورة تحت اللثة|Submerged\nH|دعامة التئام|Healing abutment\nI|تحميل فوري|Immediate loading"),
			// preventive
			Choice("LOCAL-DENT-FV", "ورنيش الفلورايد", "Fluoride varnish applied", YesNo),
			new("LOCAL-DENT-SEAL", L, HospitalConceptType.Number, "عدد الأسنان المختومة بالسادّ", "Teeth sealed", "teeth", 0),
			Choice("LOCAL-DENT-CAMBRA", "خطر التسوس (CAMBRA)", "Caries risk (CAMBRA)", "L|منخفض|Low\nM|متوسط|Moderate\nH|مرتفع|High\nE|مرتفع جدًا|Extreme"),
		};

		private static HospitalPackField F(string c, string sar, string sen, bool req = false) => new(c, sar, sen, req);
		private static HospitalPackField[] Anaesthesia() => new[]
		{
			F("LOCAL-DENT-LA", "التخدير", "Anaesthesia", true),
			new HospitalPackField("LOCAL-DENT-CARP", "التخدير", "Anaesthesia", AlertAbove: 7, AlertAr: "أمبولات كثيرة: راجع الجرعة القصوى للمريض", AlertEn: "Many cartridges: check the patient's maximum dose"),
		};

		public static readonly IReadOnlyList<HospitalPackTemplate> Templates = new[]
		{
			new HospitalPackTemplate("DENT-REST", Dept, "ملاحظة الحشوة", "Restoration note", Anaesthesia().Concat(new[]
			{
				F("LOCAL-DENT-ISO", "العمل", "Procedure", true),
				new HospitalPackField("LOCAL-DENT-CARIES", "العمل", "Procedure", true),
				F("LOCAL-DENT-LINER", "العمل", "Procedure"), F("LOCAL-DENT-MAT", "العمل", "Procedure", true), F("LOCAL-DENT-SHADE", "العمل", "Procedure"),
				F("LOCAL-DENT-OCCL", "الإنهاء", "Finish", true), F("LOCAL-DENT-POSTOP", "الإنهاء", "Finish"),
			}).ToArray()),
			new HospitalPackTemplate("DENT-ENDO", Dept, "ملاحظة زيارة علاج العصب", "Root canal visit note", Anaesthesia().Concat(new[]
			{
				F("LOCAL-DENT-ENDO-STAGE", "العمل", "Procedure", true), F("LOCAL-DENT-ISO", "العمل", "Procedure", true),
				F("LOCAL-DENT-IRRIG", "العمل", "Procedure", true), F("LOCAL-DENT-MED", "بين الزيارتين", "Between visits"), F("LOCAL-DENT-TEMP", "بين الزيارتين", "Between visits"),
				new HospitalPackField("72514-3", "الألم", "Pain", AlertAbove: 6, AlertAr: "ألم شديد: فكّر في تفريغ وتسكين قبل المغادرة", AlertEn: "Severe pain: consider drainage and analgesia before the patient leaves"),
			}).ToArray()),
			new HospitalPackTemplate("DENT-SURG", Dept, "الملاحظة الجراحية للفم", "Oral surgery operative note", Anaesthesia().Concat(new[]
			{
				F("LOCAL-DENT-EXO", "العمل", "Procedure", true), F("LOCAL-DENT-BONE", "العمل", "Procedure"), F("LOCAL-DENT-SUTURE", "العمل", "Procedure", true),
				F("LOCAL-DENT-HAEM", "الإنهاء", "Finish", true), F("LOCAL-DENT-COMPL", "الإنهاء", "Finish", true), F("LOCAL-DENT-POSTOP", "الإنهاء", "Finish", true),
				F("72514-3", "الألم", "Pain"),
			}).ToArray()),
			new HospitalPackTemplate("DENT-PERIO", Dept, "ملاحظة التقليح وتسوية الجذور", "Scaling and root planing note", Anaesthesia().Concat(new[]
			{
				F("LOCAL-DENT-QUAD", "العمل", "Procedure", true),
				new HospitalPackField("LOCAL-DENT-PI", "المؤشرات", "Indices", AlertAbove: 40, AlertAr: "لويحة كثيرة: أعد تعليم نظافة الفم", AlertEn: "Heavy plaque: repeat the oral hygiene instruction"),
				new HospitalPackField("LOCAL-DENT-BOP", "المؤشرات", "Indices", true, AlertAbove: 30, AlertAr: "نزف واسع: التهاب لثة نشط", AlertEn: "Widespread bleeding: active gum inflammation"),
				F("LOCAL-DENT-LAM", "العمل", "Procedure"), F("LOCAL-DENT-OHI", "الإنهاء", "Finish", true), F("LOCAL-DENT-REEVAL", "الإنهاء", "Finish", true),
			}).ToArray()),
			new HospitalPackTemplate("DENT-PROS", Dept, "ملاحظة التركيبات", "Prosthodontic note", Anaesthesia().Concat(new[]
			{
				F("LOCAL-DENT-PROS-STAGE", "العمل", "Procedure", true), F("LOCAL-DENT-IMP", "العمل", "Procedure"), F("LOCAL-DENT-SHADE", "العمل", "Procedure"),
				F("LOCAL-DENT-CEMENT", "العمل", "Procedure"), F("LOCAL-DENT-MARGIN", "الإنهاء", "Finish"), F("LOCAL-DENT-OCCL", "الإنهاء", "Finish", true),
			}).ToArray()),
			new HospitalPackTemplate("DENT-IMPL", Dept, "ملاحظة زرع الأسنان", "Implant surgery note", Anaesthesia().Concat(new[]
			{
				new HospitalPackField("LOCAL-DENT-TORQUE", "الزرعة", "Implant", true, AlertBelow: 25, AlertAr: "عزم منخفض: تجنّب التحميل الفوري", AlertEn: "Low torque: avoid immediate loading"),
				new HospitalPackField("LOCAL-DENT-ISQ", "الزرعة", "Implant", AlertBelow: 60, AlertAr: "ثبات منخفض: أطِل مدة الالتئام", AlertEn: "Low stability: allow a longer healing time"),
				F("LOCAL-DENT-GRAFT", "الزرعة", "Implant"), F("LOCAL-DENT-HEAL", "الزرعة", "Implant", true), F("LOCAL-DENT-SUTURE", "الإنهاء", "Finish"),
				F("LOCAL-DENT-COMPL", "الإنهاء", "Finish", true), F("LOCAL-DENT-POSTOP", "الإنهاء", "Finish", true),
			}).ToArray()),
			new HospitalPackTemplate("DENT-PREV", Dept, "ملاحظة الوقاية", "Preventive care note", new[]
			{
				new HospitalPackField("LOCAL-DENT-PI", "المؤشرات", "Indices", AlertAbove: 40, AlertAr: "لويحة كثيرة: أعد تعليم نظافة الفم", AlertEn: "Heavy plaque: repeat the oral hygiene instruction"),
				new HospitalPackField("LOCAL-DENT-CAMBRA", "خطر التسوس", "Caries risk", true),
				F("LOCAL-DENT-FV", "العمل", "Procedure", true), F("LOCAL-DENT-SEAL", "العمل", "Procedure"), F("LOCAL-DENT-OHI", "الإنهاء", "Finish", true),
			}),
		};

		/// The note template of a procedure's category; null when the category has none (an examination is the consultation itself).
		public static string? ForCategory(string? category) => category switch
		{
			HospitalDentalCategory.Restorative or HospitalDentalCategory.Cosmetic => "DENT-REST",
			HospitalDentalCategory.Endodontic => "DENT-ENDO",
			HospitalDentalCategory.Surgery => "DENT-SURG",
			HospitalDentalCategory.Prosthetic => "DENT-PROS",
			HospitalDentalCategory.Implant => "DENT-IMPL",
			HospitalDentalCategory.Preventive => "DENT-PREV",
			_ => null,
		};

		/// The scaling and root planing note has no category of its own (it is Preventive or Surgery by fee schedule): a
		/// procedure whose code is a CDT periodontal code (D4xxx) takes the perio note before its category's.
		public static string? ForProcedure(string? category, string? cdtCode) =>
			cdtCode is { Length: 5 } c && c.StartsWith("D4", StringComparison.Ordinal) ? "DENT-PERIO" : ForCategory(category);

		public static readonly HospitalTemplatePack Pack = new(Departments, Concepts, Templates, "حزمة ملاحظات الأسنان", "Dental note pack");
	}
}
