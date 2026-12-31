using System.Globalization;
using System.Text.RegularExpressions;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL H73 — drug interactions and dose limits. The pure rules match a medicine's name against the knowledge
	// base's words, read a written dose ("1 g", "500mg", and since GAP-2 "٥٠٠ مجم" — Arabic digits and Arabic units),
	// and compare it to the limit in the limit's own unit. The service checks an order against the patient's medicines
	// still running, records the alerts a doctor went past, and lets the pharmacy keep the knowledge base.
	// ==========================================================================================

	/// An alert: its kind, how severe, whether it stops the order, and what to say — as a resource key with values
	/// (the screen says it in the reader's language); an interaction carries its effect in both languages.
	/// SQL-143: `Unapproved` = the interaction comes from a pair no pharmacist has approved yet; it warns all the same.
	/// sg110: `Acknowledge` - a caution that does not stop the order but goes only once the doctor ticks that it was read; the
	/// tick is kept (HospitalAlertOverride.Acknowledged). Only the penicillin/cephalosporin caution in the 'caution' setting.
	public sealed record HospitalDrugAlert(string Kind, string Severity, bool Blocks, string Key, IReadOnlyList<string> Args, string? EffectAr, string? EffectEn, string Detail, bool Unapproved = false, bool Acknowledge = false);

	/// SQL-143 (owner's second hospital review, 2026-12-24): the starter list. The most serious and best-known interacting
	/// pairs, so a new hospital's table is not empty. They come in awaiting a pharmacist's approval: they warn and stop an
	/// order as any pair does, and the screen and the alert say that no pharmacist has approved them yet. The pharmacy
	/// adds a pair only if the company has none with the same two medicines; it changes nothing already in the table.
	public static class HospitalInteractionStarter
	{
		private const string C = HospitalInteractionSeverity.Contraindicated, M = HospitalInteractionSeverity.Major, Mo = HospitalInteractionSeverity.Moderate;
		public static readonly IReadOnlyList<(string A, string B, string Severity, string Ar, string En)> Pairs = new[]
		{
			("warfarin", "aspirin", M, "يزيد خطر النزف زيادة كبيرة", "Markedly raises the risk of bleeding"),
			("warfarin", "ibuprofen", M, "يزيد خطر النزف، ولا سيما نزف المعدة", "Raises the risk of bleeding, above all from the stomach"),
			("warfarin", "fluconazole", M, "يرفع أثر الوارفارين ونسبة INR، فيزيد خطر النزف", "Raises warfarin's effect and the INR: risk of bleeding"),
			("warfarin", "metronidazole", M, "يرفع أثر الوارفارين ونسبة INR، فيزيد خطر النزف", "Raises warfarin's effect and the INR: risk of bleeding"),
			("warfarin", "amiodarone", M, "يرفع أثر الوارفارين ونسبة INR أسابيع؛ تُخفَّض الجرعة ويُراقب INR", "Raises warfarin's effect and the INR for weeks: lower the dose and monitor the INR"),
			("sildenafil", "nitroglycerin", C, "هبوط شديد في ضغط الدم قد يكون مميتًا", "Severe, possibly fatal, low blood pressure"),
			("sildenafil", "isosorbide", C, "هبوط شديد في ضغط الدم قد يكون مميتًا", "Severe, possibly fatal, low blood pressure"),
			("simvastatin", "clarithromycin", C, "خطر اعتلال العضلات وانحلال الربيدات", "Risk of myopathy and rhabdomyolysis"),
			("simvastatin", "itraconazole", C, "خطر اعتلال العضلات وانحلال الربيدات", "Risk of myopathy and rhabdomyolysis"),
			("simvastatin", "ketoconazole", C, "خطر اعتلال العضلات وانحلال الربيدات", "Risk of myopathy and rhabdomyolysis"),
			("simvastatin", "amiodarone", M, "خطر اعتلال العضلات؛ لا تزيد جرعة السيمفاستاتين على 20 ملغ يوميًا", "Risk of myopathy: keep simvastatin at 20 mg a day or less"),
			("methotrexate", "trimethoprim", M, "تثبيط نقي العظم", "Bone-marrow suppression"),
			("sertraline", "tramadol", M, "متلازمة السيروتونين وخطر النوبات التشنجية", "Serotonin syndrome and seizure risk"),
			("fluoxetine", "tramadol", M, "متلازمة السيروتونين وخطر النوبات التشنجية", "Serotonin syndrome and seizure risk"),
			("sertraline", "linezolid", M, "متلازمة السيروتونين", "Serotonin syndrome"),
			("lithium", "ibuprofen", M, "يرفع مستوى الليثيوم في الدم إلى حد السمية", "Raises lithium to toxic levels"),
			("lithium", "hydrochlorothiazide", M, "يرفع مستوى الليثيوم في الدم إلى حد السمية", "Raises lithium to toxic levels"),
			("digoxin", "amiodarone", M, "يرفع مستوى الديجوكسين في الدم؛ تُخفَّض جرعته إلى النصف ويُراقب", "Raises digoxin levels: halve its dose and monitor"),
			("azathioprine", "allopurinol", M, "تثبيط شديد لنقي العظم؛ تُخفَّض جرعة الآزاثيوبرين إلى الربع", "Severe bone-marrow suppression: cut azathioprine to a quarter"),
			("colchicine", "clarithromycin", M, "سمية الكولشيسين، وقد تكون مميتة", "Colchicine toxicity, possibly fatal"),
			("tizanidine", "ciprofloxacin", C, "هبوط شديد في ضغط الدم ونعاس مفرط", "Severe low blood pressure and sedation"),
			("theophylline", "ciprofloxacin", M, "يرفع مستوى الثيوفيلين إلى حد السمية والتشنجات", "Raises theophylline to toxic levels and seizures"),
			("carbamazepine", "clarithromycin", M, "يرفع مستوى الكاربامازيبين إلى حد السمية", "Raises carbamazepine to toxic levels"),
			("spironolactone", "potassium", M, "ارتفاع خطير في بوتاسيوم الدم", "Dangerously high blood potassium"),
			("furosemide", "gentamicin", M, "زيادة السمية على السمع والكلى", "More ear and kidney toxicity"),
		};

		/// Owner 2026-12-30: the review list of 2026-12-27 (C:\CrossBuy\reports\drug-interactions-review-2026-12-27.xlsx):
		/// 78 pairs among the formulary's medicines, each from a published source named in that file (product labels, the
		/// ONC high-priority list). Loaded like the pairs above: awaiting a pharmacist's approval. Moderate pairs warn and do
		/// not stop an order. Not a substitute for a licensed knowledge base (IHospitalDrugKnowledgeSource stays ready for one).
		public static readonly IReadOnlyList<(string A, string B, string Severity, string Ar, string En)> Review = new[]
		{
			("fentanyl", "midazolam", M, "تثبيط إضافي للجهاز العصبي المركزي وللتنفس (أفيوني مع بنزوديازيبين). لا يُجمعان إلا عند عدم وجود بديل مناسب، بأقل جرعة وأقصر مدة، مع مراقبة التنفس ودرجة التهدئة وتوفير النالوكسون.", "Additive CNS and respiratory depression (opioid with a benzodiazepine). Use together only when no alternative fits; lowest doses, shortest time; monitor breathing and sedation, naloxone at hand."),
			("midazolam", "morphine", M, "تثبيط إضافي للجهاز العصبي المركزي وللتنفس (أفيوني مع بنزوديازيبين). لا يُجمعان إلا عند عدم وجود بديل مناسب، بأقل جرعة وأقصر مدة، مع مراقبة التنفس ودرجة التهدئة وتوفير النالوكسون.", "Additive CNS and respiratory depression (opioid with a benzodiazepine). Use together only when no alternative fits; lowest doses, shortest time; monitor breathing and sedation, naloxone at hand."),
			("bisoprolol", "insulin", Mo, "حاصر بيتا قد يُخفي علامات انخفاض السكر (الرعشة وسرعة النبض) ويغيّر الحاجة إلى الإنسولين. يُعلَّم المريض أن التعرّق قد يكون العلامة الوحيدة، وتُراقَب نسبة السكر عن قرب.", "A beta-blocker can mask the warning signs of low blood sugar (tremor, fast heartbeat) and change insulin needs. Teach the patient that sweating may be the only sign; monitor blood glucose more closely."),
			("aspirin", "ibuprofen", Mo, "الإيبوبروفين المأخوذ قبل جرعة الأسبرين الصغيرة قد يعطّل أثره المضاد للصفيحات، وكلاهما يزيد نزف المعدة. يُعطى الأسبرين سريع التحرر قبل الإيبوبروفين بثلاثين دقيقة على الأقل أو بعده بثماني ساعات، ويُفضَّل الباراسيتامول للألم.", "Ibuprofen taken before low-dose aspirin can block aspirin's antiplatelet effect; both raise stomach bleeding. Give immediate-release aspirin at least 30 minutes before, or 8 hours after, ibuprofen; prefer paracetamol for pain."),
			("aspirin", "methotrexate", M, "الساليسيلات تقلّل إطراح الميثوتريكسات فتزيد سمّيته على نخاع العظم والكلى، خاصة بالجرعات المضادة للأورام. يُتجنَّب مع الجرعات العالية من الميثوتريكسات، ومع الجرعة الأسبوعية الصغيرة تُراقَب صورة الدم ووظائف الكلى.", "Salicylates reduce methotrexate clearance: marrow and kidney toxicity, above all at anti-cancer doses. Avoid with high-dose methotrexate; at low weekly doses monitor blood count and kidney function."),
			("apixaban", "aspirin", M, "مضاد تخثر مع مضاد صفيحات: يرتفع خطر النزف ارتفاعاً كبيراً. لا يُجمعان إلا لدواعٍ واضحة (كدعامة حديثة)، وتُراجَع الحاجة دورياً مع مراقبة النزف.", "Anticoagulant with an antiplatelet: markedly higher bleeding risk. Combine only with a clear indication (e.g. a recent stent); review the need regularly and watch for bleeding."),
			("aspirin", "rivaroxaban", M, "مضاد تخثر مع مضاد صفيحات: يرتفع خطر النزف ارتفاعاً كبيراً. لا يُجمعان إلا لدواعٍ واضحة، وتُراجَع الحاجة دورياً مع مراقبة النزف.", "Anticoagulant with an antiplatelet: markedly higher bleeding risk. Combine only with a clear indication; review the need regularly and watch for bleeding."),
			("aspirin", "dabigatran", M, "مضاد تخثر مع مضاد صفيحات: يرتفع خطر النزف ارتفاعاً كبيراً. لا يُجمعان إلا لدواعٍ واضحة، وتُراجَع الحاجة دورياً مع مراقبة النزف.", "Anticoagulant with an antiplatelet: markedly higher bleeding risk. Combine only with a clear indication; review the need regularly and watch for bleeding."),
			("aspirin", "enoxaparin", Mo, "مضاد تخثر مع مضاد صفيحات: يزداد خطر النزف، والجمع مقصود غالباً (متلازمة الشريان التاجي الحادة). يُتحقَّق من الداعي، وتُراقَب علامات النزف والصفيحات ووظائف الكلى.", "Anticoagulant with an antiplatelet: higher bleeding risk; often intended (acute coronary syndrome). Confirm the indication; watch for bleeding, platelets and kidney function."),
			("aspirin", "heparin", Mo, "مضاد تخثر مع مضاد صفيحات: يزداد خطر النزف، والجمع مقصود غالباً (متلازمة الشريان التاجي الحادة). يُتحقَّق من الداعي، وتُراقَب علامات النزف وزمن الثرومبوبلاستين الجزئي.", "Anticoagulant with an antiplatelet: higher bleeding risk; often intended (acute coronary syndrome). Confirm the indication; watch for bleeding and the aPTT."),
			("aspirin", "sertraline", Mo, "مثبطات استرداد السيروتونين تُضعف وظيفة الصفيحات فيزيد النزف مع الأسبرين، خاصة من المعدة. تُوازَن الحاجة، ويُنظَر في حماية المعدة لكبار السن، مع مراقبة النزف.", "SSRIs impair platelet serotonin uptake: more bleeding, above all from the stomach, with aspirin. Weigh the need; consider stomach protection in older patients; watch for bleeding."),
			("aspirin", "fluoxetine", Mo, "مثبطات استرداد السيروتونين تُضعف وظيفة الصفيحات فيزيد النزف مع الأسبرين، خاصة من المعدة. تُوازَن الحاجة، ويُنظَر في حماية المعدة لكبار السن، مع مراقبة النزف.", "SSRIs impair platelet serotonin uptake: more bleeding, above all from the stomach, with aspirin. Weigh the need; consider stomach protection in older patients; watch for bleeding."),
			("atorvastatin", "clarithromycin", M, "الكلاريثرومايسين (مثبط قوي لإنزيم CYP3A4) يرفع مستوى الأتورفاستاتين: اعتلال العضلات وانحلالها. لا تتجاوز جرعة الأتورفاستاتين 20 ملغ يومياً، أو يُوقَف خلال مدة العلاج.", "Clarithromycin (strong CYP3A4 inhibitor) raises atorvastatin levels: myopathy and rhabdomyolysis. Keep atorvastatin at 20 mg a day or less, or pause it during the course."),
			("atorvastatin", "itraconazole", M, "الإيتراكونازول (مثبط قوي لإنزيم CYP3A4) يرفع مستوى الأتورفاستاتين: اعتلال العضلات وانحلالها. لا تتجاوز جرعة الأتورفاستاتين 20 ملغ يومياً، أو يُوقَف خلال مدة العلاج.", "Itraconazole (strong CYP3A4 inhibitor) raises atorvastatin levels: myopathy and rhabdomyolysis. Keep atorvastatin at 20 mg a day or less, or pause it during the course."),
			("atorvastatin", "cyclosporine", C, "السيكلوسبورين يرفع مستوى الأتورفاستاتين ارتفاعاً حاداً: خطر كبير لانحلال العضلات. يُتجنَّب الجمع ويُختار خافض دهون آخر.", "Cyclosporine sharply raises atorvastatin levels: high risk of rhabdomyolysis. Avoid the combination; choose another lipid-lowering option."),
			("atorvastatin", "gemfibrozil", M, "الجمفيبروزيل يرفع تعرّض الجسم للستاتين ويضيف سمّيته على العضلات. يُتجنَّب الجمع.", "Gemfibrozil raises statin exposure and adds its own muscle toxicity. Avoid the combination."),
			("atorvastatin", "tipranavir", C, "التيبرانافير مع الريتونافير يرفع مستوى الأتورفاستاتين كثيراً. يُتجنَّب الجمع.", "Tipranavir with ritonavir greatly raises atorvastatin levels. Avoid the combination."),
			("atorvastatin", "colchicine", Mo, "سُجّل اعتلال العضلات، ومنه انحلالها، مع الجمع بينهما. تُوازَن الفائدة، ويُطلَب من المريض الإبلاغ عن ألم العضلات أو ضعفها.", "Myopathy, including rhabdomyolysis, reported with the combination. Weigh the benefit; teach the patient to report muscle pain or weakness."),
			("atorvastatin", "fusidic", M, "حمض الفوسيديك الجهازي مع الستاتين: انحلال العضلات، ومنه حالات مميتة. يُوقَف الأتورفاستاتين طوال العلاج بحمض الفوسيديك الجهازي وسبعة أيام بعد آخر جرعة.", "Systemic fusidic acid with a statin: rhabdomyolysis, including fatal cases. Stop atorvastatin during systemic fusidic acid and for 7 days after the last dose."),
			("bisoprolol", "verapamil", M, "كلاهما يبطئ التوصيل في القلب: بطء القلب، وإحصار القلب، وانخفاض الضغط، وقصور القلب. يُتجنَّب الجمع، وخاصة الفيراباميل الوريدي، وعند الضرورة يُراقَب النبض وتخطيط القلب.", "Both slow conduction in the heart: bradycardia, heart block, low blood pressure, heart failure. Avoid, above all intravenous verapamil; if needed, monitor heart rate and the ECG."),
			("bisoprolol", "diltiazem", M, "كلاهما يبطئ التوصيل في القلب: بطء القلب، وإحصار القلب، وانخفاض الضغط. يُتجنَّب الجمع ما أمكن، وعند الضرورة يُراقَب النبض وتخطيط القلب.", "Both slow conduction in the heart: bradycardia, heart block, low blood pressure. Avoid if possible; if needed, monitor heart rate and the ECG."),
			("bisoprolol", "clonidine", Mo, "إيقاف الكلونيدين أثناء تناول حاصر بيتا قد يسبب ارتداداً في ارتفاع الضغط. يُوقَف البيسوبرولول قبل التدرّج في إيقاف الكلونيدين بعدة أيام.", "Stopping clonidine while on a beta-blocker can cause rebound high blood pressure. Stop bisoprolol several days before tapering clonidine."),
			("amiodarone", "bisoprolol", Mo, "إبطاء إضافي لسرعة القلب والتوصيل فيه. يُراقَب النبض وتخطيط القلب.", "Additive slowing of heart rate and conduction. Monitor heart rate and the ECG."),
			("clarithromycin", "midazolam", M, "تثبيط إنزيم CYP3A4 يرفع مستوى الميدازولام: تهدئة عميقة طويلة وتثبيط للتنفس. يُتجنَّب أو تُخفَّض جرعة الميدازولام، مع مراقبة التنفس ودرجة التهدئة.", "CYP3A4 inhibition raises midazolam levels: deep, prolonged sedation and respiratory depression. Avoid or lower the midazolam dose; monitor breathing and sedation."),
			("itraconazole", "midazolam", M, "التثبيط القوي لإنزيم CYP3A4 يرفع مستوى الميدازولام: تهدئة عميقة طويلة. يُتجنَّب الميدازولام الفموي، ولا يُعطى الوريدي إلا بجرعات أقل ومراقبة دقيقة.", "Strong CYP3A4 inhibition raises midazolam levels: deep, prolonged sedation. Avoid oral midazolam; give intravenous midazolam only with lower doses and close monitoring."),
			("ketoconazole", "midazolam", M, "التثبيط القوي لإنزيم CYP3A4 يرفع مستوى الميدازولام: تهدئة عميقة طويلة. يُتجنَّب الميدازولام الفموي، ولا يُعطى الوريدي إلا بجرعات أقل ومراقبة دقيقة.", "Strong CYP3A4 inhibition raises midazolam levels: deep, prolonged sedation. Avoid oral midazolam; give intravenous midazolam only with lower doses and close monitoring."),
			("midazolam", "ritonavir", M, "التثبيط القوي لإنزيم CYP3A4 يرفع مستوى الميدازولام: تهدئة عميقة طويلة. الميدازولام الفموي ممنوع، والوريدي فقط في مكان مراقَب وبجرعات أقل.", "Strong CYP3A4 inhibition raises midazolam levels: deep, prolonged sedation. Oral midazolam is contraindicated; intravenous only in a monitored setting with lower doses."),
			("clarithromycin", "fentanyl", M, "تثبيط إنزيم CYP3A4 يرفع مستوى الفنتانيل: قد يحدث تثبيط تنفسي مميت. يُتجنَّب، أو تُخفَّض جرعة الفنتانيل مع مراقبة التنفس عن قرب.", "CYP3A4 inhibition raises fentanyl levels: fatal respiratory depression possible. Avoid, or lower the fentanyl dose and monitor breathing closely."),
			("fentanyl", "itraconazole", M, "تثبيط إنزيم CYP3A4 يرفع مستوى الفنتانيل: قد يحدث تثبيط تنفسي مميت. يُتجنَّب، أو تُخفَّض جرعة الفنتانيل مع مراقبة التنفس عن قرب.", "CYP3A4 inhibition raises fentanyl levels: fatal respiratory depression possible. Avoid, or lower the fentanyl dose and monitor breathing closely."),
			("fentanyl", "ketoconazole", M, "تثبيط إنزيم CYP3A4 يرفع مستوى الفنتانيل: قد يحدث تثبيط تنفسي مميت. يُتجنَّب، أو تُخفَّض جرعة الفنتانيل مع مراقبة التنفس عن قرب.", "CYP3A4 inhibition raises fentanyl levels: fatal respiratory depression possible. Avoid, or lower the fentanyl dose and monitor breathing closely."),
			("fentanyl", "ritonavir", M, "تثبيط إنزيم CYP3A4 يرفع مستوى الفنتانيل: قد يحدث تثبيط تنفسي مميت. يُتجنَّب، أو تُخفَّض جرعة الفنتانيل مع مراقبة التنفس عن قرب.", "CYP3A4 inhibition raises fentanyl levels: fatal respiratory depression possible. Avoid, or lower the fentanyl dose and monitor breathing closely."),
			("fentanyl", "linezolid", M, "متلازمة السيروتونين (اللينزوليد مثبط لإنزيم أحادي الأمين المؤكسد). يُتجنَّب ما أمكن، وعند إعطائه يُراقَب الهياج والحمى والرعشة وسرعة النبض.", "Serotonin syndrome (linezolid is a monoamine-oxidase inhibitor). Avoid if possible; if given, watch for agitation, fever, tremor and fast heartbeat."),
			("fentanyl", "sertraline", Mo, "سُجّلت متلازمة السيروتونين مع الأفيونيات والأدوية السيروتونينية. يُراقَب الهياج والحمى والرعشة وسرعة النبض، خاصة عند البدء أو رفع الجرعة.", "Serotonin syndrome reported with opioids and serotonergic medicines. Watch for agitation, fever, tremor and fast heartbeat, above all when starting or raising a dose."),
			("fentanyl", "fluoxetine", Mo, "سُجّلت متلازمة السيروتونين مع الأفيونيات والأدوية السيروتونينية. يُراقَب الهياج والحمى والرعشة وسرعة النبض، خاصة عند البدء أو رفع الجرعة.", "Serotonin syndrome reported with opioids and serotonergic medicines. Watch for agitation, fever, tremor and fast heartbeat, above all when starting or raising a dose."),
			("diazepam", "morphine", M, "تثبيط إضافي للجهاز العصبي المركزي وللتنفس (أفيوني مع بنزوديازيبين). لا يُجمعان إلا عند عدم وجود بديل مناسب، بأقل جرعة وأقصر مدة، مع مراقبة التنفس.", "Additive CNS and respiratory depression (opioid with a benzodiazepine). Use together only when no alternative fits; lowest doses, shortest time; monitor breathing."),
			("lorazepam", "morphine", M, "تثبيط إضافي للجهاز العصبي المركزي وللتنفس (أفيوني مع بنزوديازيبين). لا يُجمعان إلا عند عدم وجود بديل مناسب، بأقل جرعة وأقصر مدة، مع مراقبة التنفس.", "Additive CNS and respiratory depression (opioid with a benzodiazepine). Use together only when no alternative fits; lowest doses, shortest time; monitor breathing."),
			("diazepam", "fentanyl", M, "تثبيط إضافي للجهاز العصبي المركزي وللتنفس (أفيوني مع بنزوديازيبين). لا يُجمعان إلا عند عدم وجود بديل مناسب، بأقل جرعة وأقصر مدة، مع مراقبة التنفس.", "Additive CNS and respiratory depression (opioid with a benzodiazepine). Use together only when no alternative fits; lowest doses, shortest time; monitor breathing."),
			("fentanyl", "lorazepam", M, "تثبيط إضافي للجهاز العصبي المركزي وللتنفس (أفيوني مع بنزوديازيبين). لا يُجمعان إلا عند عدم وجود بديل مناسب، بأقل جرعة وأقصر مدة، مع مراقبة التنفس.", "Additive CNS and respiratory depression (opioid with a benzodiazepine). Use together only when no alternative fits; lowest doses, shortest time; monitor breathing."),
			("gabapentin", "morphine", Mo, "الجابابنتين مع أفيوني: صعوبة تنفس خطيرة، خاصة لدى كبار السن أو مرضى الرئة. يُبدأ بأقل جرعة، مع مراقبة التنفس ودرجة التهدئة.", "Gabapentinoids with an opioid: serious breathing difficulty, above all in the elderly or with lung disease. Start at the lowest dose; monitor breathing and sedation."),
			("morphine", "pregabalin", Mo, "البريجابالين مع أفيوني: صعوبة تنفس خطيرة، خاصة لدى كبار السن أو مرضى الرئة. يُبدأ بأقل جرعة، مع مراقبة التنفس ودرجة التهدئة.", "Gabapentinoids with an opioid: serious breathing difficulty, above all in the elderly or with lung disease. Start at the lowest dose; monitor breathing and sedation."),
			("fentanyl", "gabapentin", Mo, "الجابابنتين مع أفيوني: صعوبة تنفس خطيرة، خاصة لدى كبار السن أو مرضى الرئة. يُبدأ بأقل جرعة، مع مراقبة التنفس ودرجة التهدئة.", "Gabapentinoids with an opioid: serious breathing difficulty, above all in the elderly or with lung disease. Start at the lowest dose; monitor breathing and sedation."),
			("fentanyl", "pregabalin", Mo, "البريجابالين مع أفيوني: صعوبة تنفس خطيرة، خاصة لدى كبار السن أو مرضى الرئة. يُبدأ بأقل جرعة، مع مراقبة التنفس ودرجة التهدئة.", "Gabapentinoids with an opioid: serious breathing difficulty, above all in the elderly or with lung disease. Start at the lowest dose; monitor breathing and sedation."),
			("morphine", "phenelzine", M, "مثبطات أحادي الأمين المؤكسد تقوّي أثر الأفيونيات: تفاعلات شديدة في الجهاز العصبي وضغط الدم. لا يُعطى المورفين خلال 14 يوماً من تناول مثبط أحادي الأمين المؤكسد.", "Monoamine-oxidase inhibitors potentiate opioids: severe CNS and blood-pressure reactions. Do not give morphine within 14 days of an MAOI."),
			("methotrexate", "omeprazole", Mo, "مثبطات مضخة البروتون قد ترفع مستوى الميثوتريكسات، خاصة بالجرعات العالية. يُنظَر في إيقاف الأوميبرازول حول الجرعات العالية من الميثوتريكسات، مع مراقبة مستواه.", "Proton-pump inhibitors may raise methotrexate levels, above all at high doses. Consider pausing omeprazole around high-dose methotrexate; monitor levels."),
			("atazanavir", "omeprazole", C, "الأوميبرازول يقلل حموضة المعدة وامتصاص الأتازانافير: فقدان السيطرة على فيروس نقص المناعة. لا يُجمعان.", "Omeprazole lowers stomach acid and atazanavir absorption: loss of HIV control. Do not combine."),
			("omeprazole", "rilpivirine", C, "الأوميبرازول يقلل امتصاص الريلبيفيرين: فقدان السيطرة على الفيروس وظهور المقاومة. لا يُجمعان.", "Omeprazole lowers rilpivirine absorption: loss of HIV control and resistance. Do not combine."),
			("nelfinavir", "omeprazole", C, "الأوميبرازول يخفض مستوى النلفينافير: فقدان السيطرة على الفيروس. لا يُجمعان.", "Omeprazole lowers nelfinavir levels: loss of HIV control. Do not combine."),
			("omeprazole", "tacrolimus", Mo, "قد يرفع الأوميبرازول مستوى التاكروليموس. يُراقَب أدنى مستوى للتاكروليموس ووظائف الكلى.", "Omeprazole can raise tacrolimus levels. Monitor tacrolimus trough levels and kidney function."),
			("amoxicillin", "methotrexate", M, "البنسلينات تقلل إطراح الميثوتريكسات: سمّية. يُتجنَّب مع الجرعات العالية من الميثوتريكسات، وإلا تُراقَب صورة الدم ووظائف الكلى.", "Penicillins reduce methotrexate excretion: toxicity. Avoid with high-dose methotrexate; otherwise monitor blood count and kidney function."),
			("amoxicillin", "warfarin", Mo, "سُجّل ارتفاع النسبة المعيارية الدولية مع الأموكسيسيلين لدى مرضى مضادات فيتامين ك. تُفحَص النسبة المعيارية الدولية أثناء العلاج وبعد انتهائه.", "INR rises reported with amoxicillin in patients on vitamin-K antagonists. Check the INR during the course and after it ends."),
			("calcium", "ceftriaxone", M, "يترسّب السيفترياكسون مع الكالسيوم، وسُجّلت ترسّبات مميتة في الرئة والكلى لدى حديثي الولادة. حديثو الولادة حتى 28 يوماً: لا يُعطى أبداً مع الكالسيوم الوريدي. وغيرهم: لا يُخلطان في الخط أو الكيس نفسه، ويُغسل الخط بينهما.", "Ceftriaxone precipitates with calcium; fatal lung and kidney deposits reported in newborns. Newborns up to 28 days: never with intravenous calcium. Others: never in the same line or bag; flush between."),
			("paracetamol", "warfarin", Mo, "الباراسيتامول المنتظم (نحو 2 غرام يومياً أو أكثر لعدة أيام) يرفع النسبة المعيارية الدولية. تُفحَص النسبة المعيارية الدولية عند بدء الباراسيتامول المنتظم أو إيقافه.", "Regular paracetamol (about 2 g a day or more for several days) raises the INR. Check the INR when regular paracetamol is started or stopped."),
			("insulin", "pioglitazone", Mo, "احتباس السوائل وقصور القلب مع الجليتازونات والإنسولين. يُراقَب الوزن والتورّم وضيق النفس، ويُوقَف البيوجليتازون إذا ظهر قصور القلب.", "Fluid retention and heart failure with a thiazolidinedione and insulin. Watch weight, swelling and breathlessness; stop pioglitazone if heart failure appears."),
			("ciprofloxacin", "insulin", Mo, "الفلوروكينولونات تسبب انخفاض السكر وارتفاعه، ومنه غيبوبة نقص السكر، مع أدوية السكري. تُراقَب نسبة السكر عن قرب أثناء العلاج.", "Fluoroquinolones cause low and high blood sugar, including hypoglycaemic coma, with diabetes medicines. Monitor blood glucose closely during the course."),
			("insulin", "levofloxacin", Mo, "الفلوروكينولونات تسبب انخفاض السكر وارتفاعه، ومنه غيبوبة نقص السكر، مع أدوية السكري. تُراقَب نسبة السكر عن قرب أثناء العلاج.", "Fluoroquinolones cause low and high blood sugar, including hypoglycaemic coma, with diabetes medicines. Monitor blood glucose closely during the course."),
			("diclofenac", "warfarin", M, "مضاد الالتهاب غير الستيرويدي مع الوارفارين: نزف المعدة وضعف عمل الصفيحات. يُتجنَّب، ويُفضَّل الباراسيتامول، وعند الضرورة تُضاف حماية المعدة وتُفحَص النسبة المعيارية.", "An NSAID with warfarin: stomach bleeding and a weaker platelet defence. Avoid; prefer paracetamol; if needed add stomach protection and check the INR."),
			("naproxen", "warfarin", M, "مضاد الالتهاب غير الستيرويدي مع الوارفارين: نزف المعدة وضعف عمل الصفيحات. يُتجنَّب، ويُفضَّل الباراسيتامول، وعند الضرورة تُضاف حماية المعدة وتُفحَص النسبة المعيارية.", "An NSAID with warfarin: stomach bleeding and a weaker platelet defence. Avoid; prefer paracetamol; if needed add stomach protection and check the INR."),
			("clarithromycin", "warfarin", M, "الماكروليدات ترفع أثر الوارفارين والنسبة المعيارية الدولية. تُفحَص النسبة المعيارية خلال أيام من البدء وتُعدَّل الجرعة.", "Macrolides raise warfarin's effect and the INR. Check the INR within a few days of starting; adjust the dose."),
			("erythromycin", "warfarin", M, "الماكروليدات ترفع أثر الوارفارين والنسبة المعيارية الدولية. تُفحَص النسبة المعيارية خلال أيام من البدء وتُعدَّل الجرعة.", "Macrolides raise warfarin's effect and the INR. Check the INR within a few days of starting; adjust the dose."),
			("miconazole", "warfarin", M, "الميكونازول، ومنه الهلام الفموي، يرفع أثر الوارفارين بقوة: نزف خطير. يُتجنَّب، وعند استعماله تُفحَص النسبة المعيارية عن قرب وتُخفَّض جرعة الوارفارين.", "Miconazole, including the oral gel, strongly raises warfarin's effect: serious bleeding. Avoid; if used, check the INR closely and lower the warfarin dose."),
			("lisinopril", "potassium", Mo, "مثبط الإنزيم المحوّل مع مكمّلات البوتاسيوم: ارتفاع البوتاسيوم في الدم. يُراقَب البوتاسيوم ووظائف الكلى.", "An ACE inhibitor with potassium supplements: high blood potassium. Monitor potassium and kidney function."),
			("losartan", "potassium", Mo, "حاصر مستقبلات الأنجيوتنسين مع مكمّلات البوتاسيوم: ارتفاع البوتاسيوم في الدم. يُراقَب البوتاسيوم ووظائف الكلى.", "An angiotensin-receptor blocker with potassium supplements: high blood potassium. Monitor potassium and kidney function."),
			("losartan", "spironolactone", Mo, "حاصر مستقبلات الأنجيوتنسين مع مدرّ حافظ للبوتاسيوم: ارتفاع البوتاسيوم في الدم. يُراقَب البوتاسيوم ووظائف الكلى.", "An angiotensin-receptor blocker with a potassium-sparing diuretic: high blood potassium. Monitor potassium and kidney function."),
			("enalapril", "spironolactone", Mo, "مثبط الإنزيم المحوّل مع مدرّ حافظ للبوتاسيوم: ارتفاع البوتاسيوم في الدم. يُراقَب البوتاسيوم ووظائف الكلى.", "An ACE inhibitor with a potassium-sparing diuretic: high blood potassium. Monitor potassium and kidney function."),
			("amiodarone", "clarithromycin", M, "دواءان يطيلان فترة QT: خطر اضطراب النظم من نوع torsades de pointes. يُتجنَّب، وعند الضرورة تخطيط قلب قبل العلاج وأثناءه مع تصحيح البوتاسيوم والمغنيسيوم.", "Two QT-prolonging drugs: torsades de pointes. Avoid; if needed, an ECG before and during, and correct potassium and magnesium."),
			("amiodarone", "levofloxacin", M, "دواءان يطيلان فترة QT: خطر اضطراب النظم من نوع torsades de pointes. يُتجنَّب، وعند الضرورة تخطيط قلب قبل العلاج وأثناءه مع تصحيح البوتاسيوم والمغنيسيوم.", "Two QT-prolonging drugs: torsades de pointes. Avoid; if needed, an ECG before and during, and correct potassium and magnesium."),
			("clarithromycin", "tacrolimus", M, "تثبيط إنزيم CYP3A4 يرفع مستوى التاكروليموس: سمّية على الكلى والأعصاب. يُتجنَّب، أو تُخفَّض جرعة التاكروليموس مع مراقبة أدنى مستوى له.", "CYP3A4 inhibition raises tacrolimus levels: kidney and nerve toxicity. Avoid, or lower the tacrolimus dose and monitor trough levels."),
			("ketoconazole", "tacrolimus", M, "التثبيط القوي لإنزيم CYP3A4 يرفع مستوى التاكروليموس: سمّية على الكلى والأعصاب. يُتجنَّب، أو تُخفَّض جرعة التاكروليموس مع مراقبة أدنى مستوى له.", "Strong CYP3A4 inhibition raises tacrolimus levels: kidney and nerve toxicity. Avoid, or lower the tacrolimus dose and monitor trough levels."),
			("clarithromycin", "cyclosporine", M, "تثبيط إنزيم CYP3A4 يرفع مستوى السيكلوسبورين: سمّية على الكلى. يُتجنَّب، أو يُراقَب مستوى السيكلوسبورين ووظائف الكلى عن قرب.", "CYP3A4 inhibition raises cyclosporine levels: kidney toxicity. Avoid, or monitor cyclosporine levels and kidney function closely."),
			("clarithromycin", "lovastatin", C, "التثبيط القوي لإنزيم CYP3A4 يرفع مستوى اللوفاستاتين: انحلال العضلات. لا يُجمعان، ويُوقَف اللوفاستاتين طوال مدة العلاج.", "Strong CYP3A4 inhibition raises lovastatin levels: rhabdomyolysis. Do not combine; pause lovastatin during the course."),
			("fluoxetine", "linezolid", M, "متلازمة السيروتونين (اللينزوليد مثبط لإنزيم أحادي الأمين المؤكسد). يُتجنَّب إلا للضرورة، وعند إعطائه يُوقَف مثبط الاسترداد ما أمكن مع المراقبة الدقيقة.", "Serotonin syndrome (linezolid is a monoamine-oxidase inhibitor). Avoid unless urgent; if given, stop the SSRI where possible and watch closely."),
			("citalopram", "linezolid", M, "متلازمة السيروتونين (اللينزوليد مثبط لإنزيم أحادي الأمين المؤكسد). يُتجنَّب إلا للضرورة، وعند إعطائه يُوقَف مثبط الاسترداد ما أمكن مع المراقبة الدقيقة.", "Serotonin syndrome (linezolid is a monoamine-oxidase inhibitor). Avoid unless urgent; if given, stop the SSRI where possible and watch closely."),
			("ibuprofen", "methotrexate", M, "مضادات الالتهاب غير الستيرويدية تقلل إطراح الميثوتريكسات: سمّية على النخاع والكلى والأمعاء. يُتجنَّب مع الجرعات العالية، ومع الجرعة الأسبوعية الصغيرة تُراقَب صورة الدم ووظائف الكلى.", "NSAIDs reduce methotrexate excretion: marrow, kidney and gut toxicity. Avoid with high-dose methotrexate; at low weekly doses monitor blood count and kidney function."),
			("isosorbide", "tadalafil", C, "نترات مع مثبط PDE5: انخفاض شديد في الضغط قد يكون مميتاً. لا يُجمعان، ولا تُعطى النترات خلال 48 ساعة من التادالافيل.", "Nitrate with a PDE5 inhibitor: severe, possibly fatal, low blood pressure. Do not combine; no nitrate within 48 hours of tadalafil."),
			("nitroglycerin", "tadalafil", C, "نترات مع مثبط PDE5: انخفاض شديد في الضغط قد يكون مميتاً. لا يُجمعان، ولا تُعطى النترات خلال 48 ساعة من التادالافيل.", "Nitrate with a PDE5 inhibitor: severe, possibly fatal, low blood pressure. Do not combine; no nitrate within 48 hours of tadalafil."),
			("clopidogrel", "esomeprazole", Mo, "الإيزوميبرازول (مثبط لإنزيم CYP2C19) يقلل الشكل الفعّال للكلوبيدوجريل وأثره المضاد للصفيحات. يُتجنَّب، وإذا لزمت حماية المعدة يُختار خافض حموضة آخر.", "Esomeprazole (CYP2C19 inhibitor) lowers clopidogrel's active form and its antiplatelet effect. Avoid; if stomach protection is needed, choose another acid-lowering option."),
			("fluvoxamine", "tizanidine", C, "الفلوفوكسامين (مثبط قوي لإنزيم CYP1A2) يرفع مستوى التيزانيدين أضعافاً: انخفاض شديد في الضغط وتهدئة. لا يُجمعان.", "Fluvoxamine (strong CYP1A2 inhibitor) raises tizanidine levels many times: severe low blood pressure and sedation. Do not combine."),
			("fluvoxamine", "ramelteon", C, "الفلوفوكسامين (مثبط قوي لإنزيم CYP1A2) يرفع مستوى الراميلتيون أضعافاً. لا يُجمعان.", "Fluvoxamine (strong CYP1A2 inhibitor) raises ramelteon levels many times. Do not combine."),
		};

		/// Everything the pharmacy can add: the starter pairs, then the review list.
		public static IEnumerable<(string A, string B, string Severity, string Ar, string En)> All => Pairs.Concat(Review);

		/// The starter pairs a company does not have yet, by their two medicines (stored A before B).
		public static IReadOnlyList<(string A, string B, string Severity, string Ar, string En)> Missing(IEnumerable<(string A, string B)> existing)
		{
			var have = existing.Select(p => HospitalDrugSafetyRules.Pair(p.A, p.B)).ToHashSet();
			return All.Where(p => !have.Contains(HospitalDrugSafetyRules.Pair(p.A, p.B))).Select(p => { var (a, b) = HospitalDrugSafetyRules.Pair(p.A, p.B); return (a, b, p.Severity, p.Ar, p.En); }).ToList();
		}
	}

	/// What an alert's values read as on the screen. The values stay as recorded (an allergy as the file wrote it); only
	/// their reading changes: the allergy of an allergy alert (its second value) in the reader's language, as the patient's
	/// allergy chips show it (a substance no list knows stays as written), and any other value through the caller's own
	/// mapping (the route code's word).
	public static class HospitalDrugAlertText
	{
		public static IReadOnlyList<string> Shown(HospitalDrugAlert a, string lang, Func<string, string>? other = null) =>
			a.Args.Select((v, i) => a.Kind == HospitalAlertKind.Allergy && i == 1 ? HospitalAllergyText.Display(v, lang) : other != null ? other(v) : v).ToList();
	}

	public sealed class HospitalInteractionInput
	{
		public int? Id { get; set; }
		public string? DrugA { get; set; }
		public string? DrugB { get; set; }
		public string? Severity { get; set; }
		public string? EffectAr { get; set; }
		public string? EffectEn { get; set; }
		public bool IsActive { get; set; } = true;
	}

	public sealed class HospitalDoseLimitInput
	{
		public int? Id { get; set; }
		public string? Drug { get; set; }
		public string? Route { get; set; }
		public string? Unit { get; set; }
		public decimal? MaxSingle { get; set; }
		public decimal? MaxDaily { get; set; }
		public string? Note { get; set; }
		public bool IsActive { get; set; } = true;
		public decimal? PerKgMg { get; set; }
		public int? EveryHours { get; set; }
		public decimal? StrengthMgPerMl { get; set; }
		public decimal? RenalReviewBelow { get; set; }
		public decimal? RenalStopBelow { get; set; }
		/// GAP-2: the smallest usual single dose, and the age band (years) the limit applies to.
		public decimal? MinSingle { get; set; }
		public decimal? MinAgeYears { get; set; }
		public decimal? MaxAgeYears { get; set; }
	}

	public sealed record HospitalOverrideRow(HospitalAlertOverride Row, string Patient, string PatientEn, string Mrn, string? By);
	/// H236: what the alerts gone past say about the alerts — by kind, the most overridden, and who overrides most.
	public sealed record HospitalOverrideStats(int Days, int Total, IReadOnlyList<(string Kind, int Count)> ByKind, IReadOnlyList<(string Detail, int Count)> TopAlerts,
		IReadOnlyList<(HospitalFace Who, int Count)> TopPrescribers, IReadOnlyList<(string Month, int Count)> ByMonth);

	public static class HospitalDrugSafetyRules
	{
		/// A knowledge-base word: trimmed, lower-case, single spaces.
		public static string Key(string? s) => Regex.Replace((s ?? "").Trim().ToLowerInvariant(), @"\s+", " ");

		/// The pair in the one order it is stored in.
		public static (string A, string B) Pair(string a, string b)
		{
			var (x, y) = (Key(a), Key(b));
			return string.CompareOrdinal(x, y) <= 0 ? (x, y) : (y, x);
		}

		/// A medicine's name mentions a knowledge-base word — as a WHOLE WORD, not anywhere inside one.
		///
		/// This was a bare substring test with a three-letter floor, and the floor is not enough. A
		/// knowledge-base entry written as "met" matches Metoprolol, Metformin AND Methotrexate; one
		/// written as "ace" matches Paracetamol. A pharmacist adding a short generic name would have
		/// armed an alert on every medicine that happens to contain those letters, and alerts that
		/// fire on the wrong drug are how prescribers learn to dismiss them without reading.
		///
		/// Measured before changing it: on this database the two rules agree exactly — all 8 real
		/// matches are whole words and substring finds no extra. So this costs nothing today and
		/// closes the trap for whoever extends the table next.
		///
		/// It does NOT fix the opposite miss: a brand name still matches no generic entry, silently.
		/// That one cannot be fixed by matching — it needs the brand recorded — and it is why
		/// CheckOrderAsync now says out loud which medicines the table has never heard of.
		public static bool Mentions(string drugName, string word)
		{
			if (word == null || word.Length < 3) return false;
			var name = drugName ?? "";
			var from = 0;
			while (true)
			{
				var at = name.IndexOf(word, from, StringComparison.OrdinalIgnoreCase);
				if (at < 0) return false;
				// A letter or digit on either side means this is the middle of a longer name.
				var beforeOk = at == 0 || !char.IsLetterOrDigit(name[at - 1]);
				var afterAt = at + word.Length;
				var afterOk = afterAt >= name.Length || !char.IsLetterOrDigit(name[afterAt]);
				if (beforeOk && afterOk) return true;
				from = at + 1;
			}
		}

		/// WHETHER THE TABLE HAS HEARD OF THIS MEDICINE AT ALL — in either check.
		///
		/// The one question the service could not answer before, and the one a prescriber needs most:
		/// an empty alert list meant "nothing found" and "nothing could be looked for" at the same
		/// time, and those are opposite claims.
		public static bool KnownToPairs(string drug, IEnumerable<HospitalDrugInteraction> kb) =>
			kb.Any(k => k.IsActive && (Mentions(drug, k.DrugA) || Mentions(drug, k.DrugB)));

		public static bool KnownToLimits(string drug, string route, IEnumerable<HospitalDoseLimit> limits) =>
			limits.Any(l => l.IsActive && Mentions(drug, l.Drug) && (l.Route == null || l.Route == route));

		/// The interactions of a medicine with each of the others: (the other medicine, the interaction).
		public static IReadOnlyList<(string Other, HospitalDrugInteraction Hit)> Interactions(string drug, IEnumerable<string> others, IEnumerable<HospitalDrugInteraction> kb)
		{
			var list = new List<(string, HospitalDrugInteraction)>();
			var rules = kb.Where(k => k.IsActive).ToList();
			foreach (var o in others.Where(o => !string.IsNullOrWhiteSpace(o)).Distinct(StringComparer.OrdinalIgnoreCase))
				foreach (var r in rules)
					if ((Mentions(drug, r.DrugA) && Mentions(o, r.DrugB)) || (Mentions(drug, r.DrugB) && Mentions(o, r.DrugA)))
						list.Add((o, r));
			return list.OrderBy(x => Array.IndexOf(HospitalInteractionSeverity.All.ToArray(), x.Item2.Severity)).ToList();
		}

		// A dose written in litres ("1 L", "1.5L", "١ لتر") is read as millilitres; the alternation is longest first, so "ml"
		// and "مل" are never read as "l" and "ل". The words live in their own class, set on its first use, so UnitWords can
		// read them wherever either is written (a field read before its turn is still null).
		private const string Litre = "L";
		internal static string[] LitreWords => LitreSpellings.Words;
		private static class LitreSpellings { internal static readonly string[] Words = { "litres", "liters", "litre", "liter", "l", "لترات", "لتر", "ل" }; }

		// GAP-2: the units as a doctor writes them, in both scripts; the longest spelling first, so "ملجم" is not read as "مل".
		private static readonly (string Unit, string[] Words)[] UnitWords =
		{
			(HospitalDoseUnit.Mcg, new[] { "micrograms", "microgram", "mcg", "µg", "ug", "ميكروجرامات", "ميكروغرامات", "ميكروجرام", "ميكروغرام", "مكجم", "مكغ" }),
			(HospitalDoseUnit.Mg, new[] { "milligrams", "milligram", "mg", "ملليجرامات", "ملليجرام", "ملليغرام", "مليجرام", "مليغرام", "ملغم", "ملجم", "مجم", "ملغ", "مغ" }),
			(HospitalDoseUnit.G, new[] { "grams", "gram", "gm", "g", "جرامات", "غرامات", "جرام", "غرام", "جم", "غ" }),
			(HospitalDoseUnit.Units, new[] { "units", "unit", "iu", "وحدات دولية", "وحدة دولية", "وحده دوليه", "وحدات", "وحدة", "وحده" }),
			(HospitalDoseUnit.Ml, new[] { "millilitres", "milliliters", "ml", "ملليلتر", "مليلتر", "ملل", "مل", "سم3", "سي سي", "cc" }),
			(Litre, LitreWords),
		};

		private static readonly Regex DoseText = new(
			@"^\s*(\d+(?:[.,]\d+)?)\s*(" + string.Join("|", UnitWords.SelectMany(u => u.Words).Distinct().OrderByDescending(w => w.Length).Select(Regex.Escape)) + @")(?![\p{L}\p{N}])",
			RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

		/// GAP-2: Arabic-Indic and Persian digits become ASCII, the Arabic decimal mark a point, the Arabic thousands mark
		/// and the tatweel go; everything else is kept.
		public static string NormalizeDigits(string? text)
		{
			var sb = new System.Text.StringBuilder((text ?? "").Length);
			foreach (var c in text ?? "")
			{
				if (c >= '\u0660' && c <= '\u0669') sb.Append((char)('0' + (c - '\u0660')));
				else if (c >= '\u06F0' && c <= '\u06F9') sb.Append((char)('0' + (c - '\u06F0')));
				else if (c == '\u066B') sb.Append('.');
				else if (c is '\u066C' or '\u0640') { }
				else sb.Append(c);
			}
			return sb.ToString();
		}

		/// A written dose as an amount and a unit ("1 g" → 1 g; "500mg" → 500 mg; "٥٠٠ مجم" → 500 mg; "١٠ وحدات" → 10 units; "1 L" → 1000 ml);
		/// null when it cannot be read.
		public static (decimal Amount, string Unit)? ParseDose(string? dose)
		{
			var m = DoseText.Match(NormalizeDigits(dose));
			if (!m.Success) return null;
			var amount = decimal.Parse(m.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
			var word = m.Groups[2].Value;
			var u = UnitWords.First(x => x.Words.Any(w => string.Equals(w, word, StringComparison.OrdinalIgnoreCase))).Unit;
			return u == Litre ? (amount * 1000m, HospitalDoseUnit.Ml) : (amount, u);
		}

		// ---- GAP-2: the patient's age decides which limits apply ----

		/// The age in years (two decimals) at `nowUtc`; null without a birth date or with one in the future.
		public static decimal? AgeYears(DateTime? birth, DateTime nowUtc)
		{
			if (birth is not DateTime b || b.Date > nowUtc.Date) return null;
			return Math.Round((decimal)(nowUtc.Date - b.Date).TotalDays / 365.25m, 2);
		}

		public static bool HasAgeBand(HospitalDoseLimit l) => l.MinAgeYears != null || l.MaxAgeYears != null;

		/// A limit applies at this age: one without a band always; one with a band only to an age inside it (from ≤ age &lt; to).
		public static bool AppliesAt(HospitalDoseLimit l, decimal? ageYears) =>
			!HasAgeBand(l) || (ageYears is decimal a && (l.MinAgeYears is not decimal lo || a >= lo) && (l.MaxAgeYears is not decimal hi || a < hi));

		public static IReadOnlyList<HospitalDoseLimit> ForAge(IEnumerable<HospitalDoseLimit> limits, decimal? ageYears) => limits.Where(l => AppliesAt(l, ageYears)).ToList();

		/// The medicine has a limit kept by age, and the age is not known: those limits cannot be checked.
		public static bool AgeNeeded(string drug, string route, IEnumerable<HospitalDoseLimit> limits, decimal? ageYears) =>
			ageYears == null && limits.Any(l => l.IsActive && HasAgeBand(l) && Mentions(drug, l.Drug) && (l.Route == null || l.Route == route));

		/// The limits whose usual smallest single dose this dose is under (a warning: a low dose can be deliberate).
		public static IReadOnlyList<(HospitalDoseLimit Limit, decimal Value)> UnderDoses(string drug, string? dose, string route, IEnumerable<HospitalDoseLimit> limits)
		{
			var hits = new List<(HospitalDoseLimit, decimal)>();
			if (ParseDose(dose) is not var (amount, unit)) return hits;
			foreach (var l in limits.Where(l => l.IsActive && l.MinSingle != null && Mentions(drug, l.Drug) && (l.Route == null || l.Route == route)))
				if (Convert(amount, unit, l.Unit) is decimal single && single < l.MinSingle!.Value) hits.Add((l, single));
			return hits;
		}

		/// An amount in another unit: grams, milligrams and micrograms convert among themselves; units and ml only to themselves.
		public static decimal? Convert(decimal amount, string from, string to)
		{
			if (from == to) return amount;
			static decimal? ToMg(decimal a, string u) => u switch { HospitalDoseUnit.G => a * 1000m, HospitalDoseUnit.Mg => a, HospitalDoseUnit.Mcg => a / 1000m, _ => null };
			var mg = ToMg(amount, from);
			if (mg == null) return null;
			return to switch { HospitalDoseUnit.G => mg / 1000m, HospitalDoseUnit.Mg => mg, HospitalDoseUnit.Mcg => mg * 1000m, _ => null };
		}

		/// The limits a dose goes over: its single dose, and its day (single × the doses a day; an as-needed order has no day).
		public static IReadOnlyList<(HospitalDoseLimit Limit, bool Daily, decimal Value)> DoseHits(string drug, string? dose, string route, int? dosesPerDay, IEnumerable<HospitalDoseLimit> limits)
		{
			var hits = new List<(HospitalDoseLimit, bool, decimal)>();
			if (ParseDose(dose) is not var (amount, unit)) return hits;
			foreach (var l in limits.Where(l => l.IsActive && Mentions(drug, l.Drug) && (l.Route == null || l.Route == route)))
			{
				if (Convert(amount, unit, l.Unit) is not decimal single) continue;
				if (l.MaxSingle is decimal ms && single > ms) hits.Add((l, false, single));
				if (l.MaxDaily is decimal md && dosesPerDay is int n && single * n > md) hits.Add((l, true, single * n));
			}
			return hits;
		}

		public static string? InteractionRefusal(HospitalInteractionInput i)
		{
			var (a, b) = (Key(i.DrugA), Key(i.DrugB));
			if (a.Length < 3 || b.Length < 3) return "Write both medicines (three letters at least)";
			if (a == b) return "Write two different medicines";
			if (a.Length > 80 || b.Length > 80) return "The medicine's name is too long";
			if (!HospitalInteractionSeverity.All.Contains(i.Severity ?? "")) return "Choose the severity";
			if (string.IsNullOrWhiteSpace(i.EffectAr) || string.IsNullOrWhiteSpace(i.EffectEn)) return "Write the effect in Arabic and in English";
			return null;
		}

		public static string? LimitRefusal(HospitalDoseLimitInput i)
		{
			if (Key(i.Drug).Length < 3) return "Write the medicine (three letters at least)";
			if (!HospitalDoseUnit.All.Contains(i.Unit ?? "")) return "Choose the unit";
			if (!string.IsNullOrEmpty(i.Route) && !HospitalMedRoute.All.Contains(i.Route)) return "Choose the route";
			// H104: a rule by the kidney alone (metformin) needs no dose limit
			if (i.RenalReviewBelow != null || i.RenalStopBelow != null)
			{
				if (i.RenalReviewBelow is not (null or (>= 5 and <= 120)) || i.RenalStopBelow is not (null or (>= 5 and <= 120))) return "An eGFR threshold is between 5 and 120";
				if (i.RenalReviewBelow is decimal rv && i.RenalStopBelow is decimal st && st >= rv) return "Stopping comes below the review threshold";
			}
			else
			if (i.MaxSingle is null && i.MaxDaily is null && i.MinSingle is null) return "Write a single or a daily limit";
			if (i.MaxSingle is <= 0 || i.MaxDaily is <= 0) return "A limit is above zero";
			if (i.MaxSingle is decimal s && i.MaxDaily is decimal d && d < s) return "The daily limit cannot be below the single one";
			// H95: a child's dose is per kg and every so many hours, in mg, and never above the adult single limit
			if (i.PerKgMg != null || i.EveryHours != null)
			{
				if (i.Unit != HospitalDoseUnit.Mg) return "A dose per kg is written in mg";
				if (i.PerKgMg is not (> 0 and <= 1000) || i.EveryHours is not (>= 1 and <= 72)) return "Write the mg per kg and every how many hours";
				if (i.MaxSingle is null) return "A dose per kg needs the adult single limit as its cap";
			}
			if (i.StrengthMgPerMl is <= 0) return "The strength is above zero";
			// GAP-2: the usual smallest dose and the age band
			if (i.MinSingle is <= 0) return "The smallest dose is above zero";
			if (i.MinSingle is decimal lo && i.MaxSingle is decimal hi && lo > hi) return "The smallest dose cannot be above the single limit";
			if (i.MinAgeYears is < 0 or > 130 || i.MaxAgeYears is <= 0 or > 130) return "An age is between 0 and 130 years";
			if (i.MinAgeYears is decimal a && i.MaxAgeYears is decimal b && b <= a) return "The age band ends after it starts";
			return null;
		}

		/// The form field a refusal belongs under (the reason is shown in red under its own control, never as a toast).
		public static readonly IReadOnlyDictionary<string, string> RefusalField = new Dictionary<string, string>
		{
			["Write both medicines (three letters at least)"] = "drugA", ["Write two different medicines"] = "drugB", ["The medicine's name is too long"] = "drugA",
			["Choose the severity"] = "severity", ["Write the effect in Arabic and in English"] = "effectAr", ["This pair is already in the list"] = "drugB",
			["Write the medicine (three letters at least)"] = "drug", ["Choose the unit"] = "unit", ["Choose the route"] = "route",
			["An eGFR threshold is between 5 and 120"] = "renalReviewBelow", ["Stopping comes below the review threshold"] = "renalStopBelow",
			["Write a single or a daily limit"] = "maxSingle", ["A limit is above zero"] = "maxSingle", ["The daily limit cannot be below the single one"] = "maxDaily",
			["A dose per kg is written in mg"] = "perKgMg", ["Write the mg per kg and every how many hours"] = "perKgMg", ["A dose per kg needs the adult single limit as its cap"] = "maxSingle",
			["The strength is above zero"] = "strengthMgPerMl", ["The smallest dose is above zero"] = "minSingle", ["The smallest dose cannot be above the single limit"] = "minSingle",
			["An age is between 0 and 130 years"] = "minAgeYears", ["The age band ends after it starts"] = "maxAgeYears",
		};

		/// GAP-2: what the prescriber reads first — the alerts that stop the order, then by severity, the notices of what
		/// could not be checked last (they are not findings). Stable within a rank: the order they were found in.
		public static IReadOnlyList<HospitalDrugAlert> Ordered(IEnumerable<HospitalDrugAlert> alerts) =>
			alerts.Select((a, i) => (a, i)).OrderBy(x => x.a.Blocks ? 0 : 1)
				.ThenBy(x => x.a.Kind == HospitalAlertKind.NotChecked ? 9 : x.a.Kind == HospitalAlertKind.Allergy ? -1 : Math.Max(0, Array.IndexOf(HospitalInteractionSeverity.All.ToArray(), x.a.Severity)))
				.ThenBy(x => x.i).Select(x => x.a).ToList();

		public static string Num(decimal d) => d.ToString("0.###", CultureInfo.InvariantCulture);
	}

	public sealed class HospitalDrugSafetyService
	{
		public const string NoTables = "Drug safety is not installed yet (hospital_h73_drug_safety.sql).";
		/// SNOMED step 3: an allergy met by code only (HospitalSnomedAllergyReader); the words alert keeps its own text.
		public const string AllergyByCode = "{0}: the patient is recorded as allergic to {1} (matched by SNOMED CT code)";
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		private readonly IHospitalDrugKnowledgeSource _source;
		/// GAP-2: the knowledge comes from a source. A licensed one is registered in DI; without one, the hospital's own tables.
		public HospitalDrugSafetyService(CrossDbContext db, IHospitalAccessService access, IHospitalDrugKnowledgeSource? source = null)
		{ _db = db; _access = access; _source = source ?? new HospitalLocalDrugKnowledge(db); }
		public string SourceName => _source.Name;
		private static bool Missing(Microsoft.Data.SqlClient.SqlException ex) => ex.Number is 207 or 208;

		/// The active knowledge base — empty when not installed.
		public static async Task<(List<HospitalDrugInteraction> Pairs, List<HospitalDoseLimit> Limits)> KbAsync(CrossDbContext db, int companyId, CancellationToken ct)
		{
			try
			{
				return (await db.Set<HospitalDrugInteraction>().AsNoTracking().Where(k => k.CompanyId == companyId && k.IsActive).ToListAsync(ct),
						await db.Set<HospitalDoseLimit>().AsNoTracking().Where(k => k.CompanyId == companyId && k.IsActive).ToListAsync(ct));
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return (new(), new()); }
		}

		/// What a new hospital order meets: interactions with the admission's medicines still running, and its dose limits.
		/// `alsoRunning`: medicines about to start with this one (the earlier lines of an order set, H74).
		/// `itemId`: the pharmacy item the order was picked from. GAP-2: it names the active ingredient, so a brand or an
		/// Arabic item name is checked as its ingredient.
		/// `erVisitId` (sg93): an emergency visit's order - its running set is the visit's own active orders, its patient the
		/// visit's (admissionId is then not read).
		public async Task<IReadOnlyList<HospitalDrugAlert>> CheckOrderAsync(BusinessContext ctx, int admissionId, string drug, string? dose, string route, string? hours, bool asNeeded, CancellationToken ct = default, IEnumerable<string>? alsoRunning = null, int? itemId = null, int? erVisitId = null)
		{
			var kb = await _source.LoadAsync(ctx.CompanyId, ct);
			var pairs = kb.Pairs; var allLimits = kb.Limits;
			var me = HospitalDrugIdentity.Of(drug, itemId, kb.Drugs);
			var owned = erVisitId is int ev
				? _db.Set<HospitalMedOrder>().AsNoTracking().Where(o => o.CompanyId == ctx.CompanyId && o.ErVisitId == ev)
				: _db.Set<HospitalMedOrder>().AsNoTracking().Where(o => o.CompanyId == ctx.CompanyId && o.AdmissionId == admissionId);
			var runningRows = await owned.Where(o => o.Status == HospitalMedOrderStatus.Active).Select(o => new { o.Drug, o.ItemId }).ToListAsync(ct);
			var running = runningRows.Where(r => !string.IsNullOrWhiteSpace(r.Drug)).Select(r => HospitalDrugIdentity.Of(r.Drug, r.ItemId, kb.Drugs)).ToList();
			if (alsoRunning != null) running.AddRange(alsoRunning.Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => HospitalDrugIdentity.Of(a, null, kb.Drugs)));
			running = running.GroupBy(r => r.Display, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();

			var patientId = erVisitId is int ev2
				? _db.Set<HospitalErVisit>().Where(v => v.ID == ev2 && v.CompanyId == ctx.CompanyId).Select(v => v.PatientId)
				: _db.Set<HospitalAdmission>().Where(a => a.ID == admissionId && a.CompanyId == ctx.CompanyId).Select(a => (int?)a.PatientId);
			var patient = await _db.HospitalPatients.AsNoTracking().Where(p => p.CompanyId == ctx.CompanyId && patientId.Contains((int?)p.ID))
				.Select(p => new { p.ID, p.Allergies, p.BirthDate }).FirstOrDefaultAsync(ct);
			// GAP-2: the limits for this patient's age (a limit with an age band applies inside it only)
			var age = HospitalDrugSafetyRules.AgeYears(patient?.BirthDate, DateTime.UtcNow);
			var limits = HospitalDrugSafetyRules.ForAge(allLimits, age);
			var alerts = new List<HospitalDrugAlert>();
			// H270: the patient's recorded allergies, by drug family (penicillin meets amoxicillin). The kind existed and
			// nothing raised it: an inpatient order for a drug the patient is allergic to went through without a word.
			// It stops the order until the doctor gives a reason, like any other major alert.
			var wordHits = HospitalAllergyMatch.Hits(me.Text, patient?.Allergies);
			foreach (var allergy in wordHits)
				alerts.Add(new(HospitalAlertKind.Allergy, HospitalInteractionSeverity.Major, true, "{0}: the patient is recorded as allergic to {1}", new[] { drug, allergy }, null, null, "allergy " + allergy));
			// SNOMED step 3: the allergies the drug's substance meets BY CODE that the words did not find — the same stop, and the
			// text says it matched by code, so the doctor and the pharmacist see why a name that shares nothing was stopped
			foreach (var allergy in await HospitalSnomedAllergyReader.CodeOnlyHitsAsync(_db, ctx.CompanyId, patient?.ID, me.Master?.SnomedSubstance, wordHits, ct))
				alerts.Add(new(HospitalAlertKind.Allergy, HospitalInteractionSeverity.Major, true, AllergyByCode, new[] { drug, allergy }, null, null, "allergy-code " + allergy));
			// sg110: a cephalosporin for a penicillin allergy. Batch 2a made it a caution shown after the save, and order 1061
			// (ceftriaxone for a patient recorded allergic to penicillin) went through with nothing on record. The pharmacy's
			// setting now says what it asks: 'reason' (the default) stops the order like any major alert; 'caution' lets it go
			// once the doctor ticks that it was read - before the save, and the tick is kept.
			var crossHits = HospitalAllergyMatch.CrossHits(me.Text, patient?.Allergies);
			if (crossHits.Count > 0)
			{
				bool crossStops = HospitalCrossAllergyRule.Stops(await _db.HospitalPharmacySettings.AsNoTracking().Where(s => s.CompanyId == ctx.CompanyId).Select(s => s.CrossAllergy).FirstOrDefaultAsync(ct));
				foreach (var allergy in crossHits)
					alerts.Add(new(HospitalAlertKind.Allergy, crossStops ? HospitalInteractionSeverity.Major : HospitalInteractionSeverity.Moderate, crossStops, HospitalAllergyMatch.CrossCaution, new[] { drug, allergy }, null, null,
						"allergy-cross " + allergy, Acknowledge: !crossStops));
			}
			foreach (var other in running)
				foreach (var (_, hit) in HospitalDrugSafetyRules.Interactions(me.Text, new[] { other.Text }, pairs))
					alerts.Add(new(HospitalAlertKind.Interaction, hit.Severity, HospitalInteractionSeverity.Blocks(hit.Severity), "{0} with {1}", new[] { drug, other.Display }, hit.EffectAr, hit.EffectEn,
						$"{hit.DrugA} + {hit.DrugB} — {hit.Severity}" + (hit.ApprovedAt == null ? " — unapproved" : ""), hit.ApprovedAt == null));
			// SQL-207: the outside list, for two medicines the hospital's own table says nothing about. It has no route, so a
			// medicine put on the skin is not checked against it.
			var outside = route == HospitalMedRoute.Topical ? HospitalPairLookup.None : await HospitalPairLookup.ForAsync(_db, ctx.CompanyId, running.Select(r => r.Text).Prepend(me.Text), ct);
			foreach (var other in running)
				if (outside.Between(me.Text, other.Text) is { } o)
					alerts.Add(new(HospitalAlertKind.Interaction, o.Severity, HospitalInteractionSeverity.Blocks(o.Severity), "{0} with {1}", new[] { drug, other.Display }, HospitalPairReferenceRules.EffectAr, HospitalPairReferenceRules.EffectEn,
						$"{o.DrugA} + {o.DrugB} — {o.Severity} — DDInter"));   // its effect names DDInter: no pharmacist approves that list pair by pair
			int? perDay = asNeeded ? null : HospitalNursingRules.ParseHours(hours)?.Count;
			foreach (var (limit, daily, value) in HospitalDrugSafetyRules.DoseHits(me.Text, dose, route, perDay, limits))
			{
				var max = daily ? limit.MaxDaily!.Value : limit.MaxSingle!.Value;
				alerts.Add(new(HospitalAlertKind.Dose, HospitalInteractionSeverity.Major, true, daily ? "{0}: {1} {2} a day is above the daily limit of {3} {2}" : "{0}: {1} {2} is above the single-dose limit of {3} {2}",
					new[] { drug, HospitalDrugSafetyRules.Num(value), limit.Unit, HospitalDrugSafetyRules.Num(max) }, null, null,
					$"{limit.Drug} {(daily ? "daily" : "single")} {HospitalDrugSafetyRules.Num(value)} > {HospitalDrugSafetyRules.Num(max)} {limit.Unit}"));
			}
			// GAP-2: below the usual smallest dose — a warning, a low dose can be deliberate
			foreach (var (limit, value) in HospitalDrugSafetyRules.UnderDoses(me.Text, dose, route, limits))
				alerts.Add(new(HospitalAlertKind.Dose, HospitalInteractionSeverity.Moderate, false, "{0}: {1} {2} is below the usual smallest dose of {3} {2}",
					new[] { drug, HospitalDrugSafetyRules.Num(value), limit.Unit, HospitalDrugSafetyRules.Num(limit.MinSingle!.Value) }, null, null, $"{limit.Drug} under {HospitalDrugSafetyRules.Num(value)} < {HospitalDrugSafetyRules.Num(limit.MinSingle!.Value)} {limit.Unit}"));
			if (HospitalDrugSafetyRules.AgeNeeded(me.Text, route, allLimits, age))
				alerts.Add(new(HospitalAlertKind.NotChecked, HospitalInteractionSeverity.Unknown, false,
					"{0} has dose limits by age and the patient's birth date is not recorded, so those limits were not checked", new[] { drug }, null, null, "age-unknown"));
			// H104: the kidney — the admission's patient's last stored eGFR against the medicine's thresholds
			if (HospitalRenalRules.Rules(me.Text, route, limits).Any())
			{
				var egfr = await HospitalRenalRules.EgfrAsync(_db, ctx.CompanyId, patient?.ID ?? 0, DateTime.UtcNow, ct);
				if (egfr == null)
					alerts.Add(new(HospitalAlertKind.NotChecked, HospitalInteractionSeverity.Unknown, false,
						"No eGFR in the last year, so the kidney dose of {0} was not checked", new[] { drug }, null, null, "renal-no-egfr"));
				else foreach (var (limit, stop, approaching) in HospitalRenalRules.Hits(me.Text, route, egfr, limits))
					if (stop)
						alerts.Add(new(HospitalAlertKind.Dose, HospitalInteractionSeverity.Major, true, "{0} with eGFR {1}: stop it below {2}",
							new[] { drug, HospitalDrugSafetyRules.Num(egfr.Value), HospitalDrugSafetyRules.Num(limit.RenalStopBelow!.Value) }, null, null, $"{limit.Drug} renal stop {egfr.Value} < {limit.RenalStopBelow}"));
					else if (!approaching)
						alerts.Add(new(HospitalAlertKind.Dose, HospitalInteractionSeverity.Moderate, false, "{0} with eGFR {1}: review the dose below {2}",
							new[] { drug, HospitalDrugSafetyRules.Num(egfr.Value), HospitalDrugSafetyRules.Num(limit.RenalReviewBelow!.Value) }, null, null, $"{limit.Drug} renal review {egfr.Value} < {limit.RenalReviewBelow}"));
			}
			// ---- H234: duplicate therapy, pregnancy / breastfeeding, the dose for the patient's weight ----
			await MoreChecksAsync(ctx, patient?.ID ?? 0, drug, me, dose, route, running, kb.Drugs, limits, alerts, ct);

			// ---- WHAT THIS CHECK COULD NOT CHECK --------------------------------------------------
			//
			// SILENCE USED TO MEAN TWO OPPOSITE THINGS. An empty list came back both when the pair
			// was checked and found safe and when the table had never heard of either medicine, and
			// the prescribing screen rendered the two identically: the order simply went through.
			//
			// This is not a hypothetical. Counted on 2026-11-11 against this database: 12 distinct
			// medicines have been ordered, the table holds 8 interaction pairs and 4 dose limits,
			// and of the 66 pairs those medicines could form it can speak about TWO. Sixty-four
			// pairs — 97% — produced confident silence. Four of the twelve medicines (amoxicillin,
			// atorvastatin, ceftriaxone, insulin glargine) are invisible to both checks, and ten of
			// the twelve have no dose limit at all.
			//
			// The programme chose an internal table on purpose, because a licensed knowledge base
			// counts as an integration and those are deferred. That decision is sound; presenting
			// its coverage as completeness is not. So the gap is now stated rather than closed.
			// (GAP-2: the source is now an interface — IHospitalDrugKnowledgeSource — so the licensed
			// base plugs in without touching this method.)
			//
			// NEVER BLOCKING, AND ONE LINE. A notice on every order that stopped the order, or that
			// listed all 64 unknown pairs, would be read once and ignored afterwards — and alert
			// fatigue would cost more than the silence it replaced.
			if (pairs.Count == 0 && allLimits.Count == 0)
			{
				alerts.Add(new(HospitalAlertKind.NotChecked, HospitalInteractionSeverity.Unknown, false,
					"No drug safety table is installed, so nothing about {0} was checked",
					new[] { drug }, null, null, "kb-empty"));
				return HospitalDrugSafetyRules.Ordered(alerts);
			}

			var unknownWith = running
				.Where(o => !HospitalDrugSafetyRules.KnownToPairs(o.Text, pairs) && !outside.Knows(o.Text))
				.Select(o => o.Display)
				.ToList();

			if (!HospitalDrugSafetyRules.KnownToPairs(me.Text, pairs) && !outside.Knows(me.Text))
				alerts.Add(new(HospitalAlertKind.NotChecked, HospitalInteractionSeverity.Unknown, false,
					"{0} is not in the interaction table, so no interaction was checked for it",
					new[] { drug }, null, null, "pairs-unknown-drug"));
			else if (unknownWith.Count > 0)
				alerts.Add(new(HospitalAlertKind.NotChecked, HospitalInteractionSeverity.Unknown, false,
					"Not in the interaction table, so these were not checked against {0}: {1}",
					new[] { drug, string.Join(", ", unknownWith) }, null, null, "pairs-unknown-others"));

			// THE DOSE IS A SEPARATE SILENCE WITH TWO CAUSES, and the prescriber can act on each:
			// a dose nobody wrote in a readable form, and a medicine with no limit recorded.
			if (!string.IsNullOrWhiteSpace(dose) && HospitalDrugSafetyRules.ParseDose(dose) == null)
				alerts.Add(new(HospitalAlertKind.NotChecked, HospitalInteractionSeverity.Unknown, false,
					"The dose {0} could not be read as an amount, so no dose limit was checked",
					new[] { dose! }, null, null, "dose-unreadable"));
			else if (!HospitalDrugSafetyRules.KnownToLimits(me.Text, route, allLimits))
				alerts.Add(new(HospitalAlertKind.NotChecked, HospitalInteractionSeverity.Unknown, false,
					"No dose limit is recorded for {0} by {1}, so the dose was not checked",
					new[] { drug, route }, null, null, "limits-unknown-drug"));

			return HospitalDrugSafetyRules.Ordered(alerts);
		}

		/// H234: the checks the drug master and the patient's record make possible. A drug master that is not installed
		/// yet simply adds nothing here (the unchecked notices below still speak).
		private async Task MoreChecksAsync(BusinessContext ctx, int patientId, string drug, HospitalNamedDrug me, string? dose, string route, IReadOnlyList<HospitalNamedDrug> running,
			IReadOnlyList<HospitalDrug> drugs, IReadOnlyList<HospitalDoseLimit> ageLimits, List<HospitalDrugAlert> alerts, CancellationToken ct)
		{
			// GAP-2: the same ACTIVE INGREDIENT already running under another name (Panadol running, Adol ordered) — the
			// classic double dose. The subgroup check below leaves the same ingredient out on purpose; this one is for it.
			foreach (var other in running.Where(r => HospitalDrugIdentity.SameIngredient(me.Master, r.Master)))
				alerts.Add(new(HospitalAlertKind.Duplicate, HospitalInteractionSeverity.Major, true, "{0} has the same active ingredient as {1}, which is still running",
					new[] { drug, other.Display }, null, null, $"same ingredient {me.Master!.GenericNameEn ?? me.Master.GenericName}"));
			if (drugs.Count > 0)
			{
				var facts = drugs.Select(d => new HospitalDrugFacts(d.GenericName, d.GenericNameEn, d.Atc, d.PregnancyRisk, d.LactationRisk, d.IsAntimicrobial, d.FormularyStatus)).ToList();
				var byText = running.GroupBy(r => r.Text).ToDictionary(g => g.Key, g => g.First().Display);
				foreach (var otherText in HospitalMedSafetyRules.Duplicates(me.Text, running.Select(r => r.Text), facts))
				{
					var other = byText.GetValueOrDefault(otherText, otherText);
					alerts.Add(new(HospitalAlertKind.Duplicate, HospitalInteractionSeverity.Major, true, "{0} duplicates {1}: the same therapeutic group", new[] { drug, other }, null, null, $"duplicate {drug} / {other}"));
				}

				var mine = HospitalMedSafetyRules.Find(me.Text, facts);
				if (mine != null && (mine.PregnancyRisk != null || mine.LactationRisk != null) && patientId > 0)
				{
					bool pregnant = false; DateTime? lastBirth = null;
					try { pregnant = await _db.Set<HospitalPregnancy>().AsNoTracking().AnyAsync(p => p.CompanyId == ctx.CompanyId && p.PatientId == patientId && p.Status == HospitalPregnancyStatus.Active, ct); }
					catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { }
					try { lastBirth = await _db.Set<HospitalBirth>().AsNoTracking().Where(b => b.CompanyId == ctx.CompanyId && b.MotherPatientId == patientId).MaxAsync(b => (DateTime?)b.BornAt, ct); }
					catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { }
					if (pregnant && mine.PregnancyRisk != null)
						alerts.Add(new(HospitalAlertKind.Pregnancy, mine.PregnancyRisk == HospitalDrugRisk.Avoid ? HospitalInteractionSeverity.Major : HospitalInteractionSeverity.Moderate, mine.PregnancyRisk == HospitalDrugRisk.Avoid,
							mine.PregnancyRisk == HospitalDrugRisk.Avoid ? "{0} is to be avoided in pregnancy, and the patient is pregnant" : "{0} needs caution in pregnancy, and the patient is pregnant", new[] { drug }, null, null, $"pregnancy {mine.PregnancyRisk} {drug}"));
					else if (HospitalMedSafetyRules.Lactating(lastBirth, DateTime.UtcNow) && mine.LactationRisk != null)
						alerts.Add(new(HospitalAlertKind.Pregnancy, mine.LactationRisk == HospitalDrugRisk.Avoid ? HospitalInteractionSeverity.Major : HospitalInteractionSeverity.Moderate, mine.LactationRisk == HospitalDrugRisk.Avoid,
							mine.LactationRisk == HospitalDrugRisk.Avoid ? "{0} is to be avoided in breastfeeding, and the patient gave birth in the last six months" : "{0} needs caution in breastfeeding, and the patient gave birth in the last six months", new[] { drug }, null, null, $"lactation {mine.LactationRisk} {drug}"));
				}
			}

			// the dose for the weight, every age: a per-kg limit for this medicine and route (among the limits for this age)
			var limits = ageLimits.Where(l => l.PerKgMg != null && HospitalDrugSafetyRules.Mentions(me.Text, l.Drug) && (l.Route == null || string.Equals(l.Route, route, StringComparison.OrdinalIgnoreCase))).ToList();
			if (limits.Count == 0 || patientId <= 0) return;
			var parsed = HospitalDrugSafetyRules.ParseDose(dose);
			decimal? mg = parsed is { } p0 ? HospitalDrugSafetyRules.Convert(p0.Amount, p0.Unit, HospitalDoseUnit.Mg) : null;
			// sg77 (F5): the one weight read the dose card and the pharmacist's review use, within the safety window
			var wr = (await HospitalFluidService.LatestWeightReadingsAsync(_db, ctx.CompanyId, new[] { patientId }, ct)).GetValueOrDefault(patientId);
			decimal? kg = wr != null && !wr.IsOld(DateTime.UtcNow) ? wr.Kg : null;
			if (kg is not > 0)
			{
				alerts.Add(new(HospitalAlertKind.NotChecked, HospitalInteractionSeverity.Unknown, false, "{0} is dosed by weight and no weight is recorded in the last 30 days, so the dose for the weight was not checked", new[] { drug }, null, null, "weight-unknown"));
				return;
			}
			foreach (var l in limits)
				if (HospitalMedSafetyRules.PerKg(mg, l.PerKgMg, kg) is { Over: true } hit)
					alerts.Add(new(HospitalAlertKind.Dose, HospitalInteractionSeverity.Major, true, "{0}: {1} mg is above {2} mg for {3} kg ({4} mg/kg)",
						new[] { drug, HospitalDrugSafetyRules.Num(mg!.Value), HospitalDrugSafetyRules.Num(hit.Max), HospitalDrugSafetyRules.Num(kg.Value), HospitalDrugSafetyRules.Num(l.PerKgMg!.Value) }, null, null, $"{l.Drug} per-kg {mg} > {hit.Max}"));
		}

		/// Keeps the stopping alerts a doctor went past with their reason.
		public async Task RecordOverridesAsync(BusinessContext ctx, int patientId, int? admissionId, string sourceType, int sourceId, IEnumerable<HospitalDrugAlert> alerts, string reason, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			try
			{
				foreach (var a in alerts.Where(a => a.Blocks))
					_db.Add(new HospitalAlertOverride
					{
						CompanyId = ctx.CompanyId, PatientId = patientId, AdmissionId = admissionId, SourceType = sourceType, SourceId = sourceId, Kind = a.Kind,
						Detail = Clip(a.Detail, 300)!, Reason = Clip(reason, 500)!, At = nowUtc, ByEmployeeId = employeeId,
					});
				await _db.SaveChangesAsync(ct);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { }
		}

		/// sg110: the cautions the doctor ticked as read before the order went - kept beside the overrides, marked
		/// Acknowledged and with no reason, so the pharmacist and the committee can see that the caution was seen.
		public async Task RecordAcknowledgedAsync(BusinessContext ctx, int patientId, int? admissionId, string sourceType, int sourceId, IEnumerable<HospitalDrugAlert> alerts, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			var seen = alerts.Where(a => a.Acknowledge && !a.Blocks).ToList();
			if (seen.Count == 0) return;
			try
			{
				foreach (var a in seen)
					_db.Add(new HospitalAlertOverride
					{
						CompanyId = ctx.CompanyId, PatientId = patientId, AdmissionId = admissionId, SourceType = sourceType, SourceId = sourceId, Kind = a.Kind,
						Detail = Clip(a.Detail, 300)!, Reason = "", Acknowledged = true, At = nowUtc, ByEmployeeId = employeeId,
					});
				await _db.SaveChangesAsync(ct);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { }
		}

		/// sg110: what an order's alerts still ask before it is saved: a reason for a stopping alert, a tick for a caution
		/// that must be read. Null when the order may go.
		public static string? Unanswered(IReadOnlyCollection<HospitalDrugAlert> alerts, string? overrideReason, bool acknowledged)
			=> alerts.Any(a => a.Blocks) && string.IsNullOrWhiteSpace(overrideReason) ? NeedsReason
				: alerts.Any(a => a.Acknowledge) && !acknowledged ? NeedsTick : null;
		public const string NeedsReason = "clinical_alert", NeedsTick = "clinical_caution";
		/// The words beside a caution that must be read, and the refusal under the tick when it is missing.
		public const string TickRefusal = "Tick that you read the caution before the order goes";

		// ---------------- the knowledge base (the pharmacy keeps it) ----------------

		private Task<bool> CanKeepAsync(BusinessContext ctx, CancellationToken ct) => _access.CanAsync(ctx, HospitalActions.Manage, null, ct);

		public async Task<HospitalResult> SaveInteractionAsync(BusinessContext ctx, HospitalInteractionInput input, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await CanKeepAsync(ctx, ct)) return HospitalResult.Fail("forbidden");
			if (HospitalDrugSafetyRules.InteractionRefusal(input) is string why) return HospitalResult.Fail(why);
			var (a, b) = HospitalDrugSafetyRules.Pair(input.DrugA!, input.DrugB!);
			try
			{
				var set = _db.Set<HospitalDrugInteraction>();
				if (await set.AnyAsync(x => x.CompanyId == ctx.CompanyId && x.DrugA == a && x.DrugB == b && x.ID != input.Id.GetValueOrDefault(), ct)) return HospitalResult.Fail("This pair is already in the list");
				HospitalDrugInteraction? row;
				if (input.Id is int id) { row = await set.FirstOrDefaultAsync(x => x.ID == id && x.CompanyId == ctx.CompanyId, ct); if (row == null) return HospitalResult.Fail("not_found"); }
				else { row = new HospitalDrugInteraction { CompanyId = ctx.CompanyId }; set.Add(row); }
				string effAr = Clip(input.EffectAr, 400)!, effEn = Clip(input.EffectEn, 400)!;
				// SQL-143: a change to what the pair says clears the pharmacist's approval; switching it on or off does not
				if (row.DrugA != a || row.DrugB != b || row.Severity != input.Severity || row.EffectAr != effAr || row.EffectEn != effEn) { row.ApprovedAt = null; row.ApprovedByEmployeeId = null; }
				row.DrugA = a; row.DrugB = b; row.Severity = input.Severity!; row.EffectAr = effAr; row.EffectEn = effEn;
				row.IsActive = input.IsActive; row.UpdatedAt = nowUtc; row.UpdatedByEmployeeId = employeeId;
				await _db.SaveChangesAsync(ct);
				return HospitalResult.Success(row.ID);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return HospitalResult.Fail(NoTables); }
		}

		/// SQL-143: how many starter pairs the company does not have yet (0 when the table is not created).
		public async Task<int> StarterMissingAsync(BusinessContext ctx, CancellationToken ct = default)
		{
			try
			{
				var have = await _db.Set<HospitalDrugInteraction>().AsNoTracking().Where(x => x.CompanyId == ctx.CompanyId).Select(x => new { x.DrugA, x.DrugB }).ToListAsync(ct);
				return HospitalInteractionStarter.Missing(have.Select(x => (x.DrugA, x.DrugB))).Count;
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return 0; }
		}

		/// SQL-143: adds the starter pairs the company does not have, each awaiting a pharmacist's approval. Returns how many.
		public async Task<HospitalResult> AddStarterAsync(BusinessContext ctx, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await CanKeepAsync(ctx, ct)) return HospitalResult.Fail("forbidden");
			try
			{
				var set = _db.Set<HospitalDrugInteraction>();
				var have = await set.AsNoTracking().Where(x => x.CompanyId == ctx.CompanyId).Select(x => new { x.DrugA, x.DrugB }).ToListAsync(ct);
				var add = HospitalInteractionStarter.Missing(have.Select(x => (x.DrugA, x.DrugB)));
				if (add.Count == 0) return HospitalResult.Fail(StarterAllThere);
				foreach (var p in add)
					set.Add(new HospitalDrugInteraction { CompanyId = ctx.CompanyId, DrugA = p.A, DrugB = p.B, Severity = p.Severity, EffectAr = p.Ar, EffectEn = p.En, IsActive = true, UpdatedAt = nowUtc, UpdatedByEmployeeId = employeeId });
				await _db.SaveChangesAsync(ct);
				return HospitalResult.Success(add.Count);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return HospitalResult.Fail(NoTables); }
		}
		public const string StarterAllThere = "Every pair of the starter list is already in the table";
		public const string AlreadyApproved = "A pharmacist has already approved this pair";

		/// SQL-143: a pharmacist approves a pair (the pharmacy permission, not the manager's).
		public async Task<HospitalResult> ApproveInteractionAsync(BusinessContext ctx, int id, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Pharmacy, null, ct)) return HospitalResult.Fail("forbidden");
			try
			{
				var row = await _db.Set<HospitalDrugInteraction>().FirstOrDefaultAsync(x => x.ID == id && x.CompanyId == ctx.CompanyId, ct);
				if (row == null) return HospitalResult.Fail("not_found");
				if (row.ApprovedAt != null) return HospitalResult.Fail(AlreadyApproved);
				row.ApprovedAt = nowUtc; row.ApprovedByEmployeeId = employeeId;
				await _db.SaveChangesAsync(ct);
				return HospitalResult.Success(row.ID);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return HospitalResult.Fail(NoTables); }
		}

		public async Task<HospitalResult> SaveLimitAsync(BusinessContext ctx, HospitalDoseLimitInput input, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await CanKeepAsync(ctx, ct)) return HospitalResult.Fail("forbidden");
			if (HospitalDrugSafetyRules.LimitRefusal(input) is string why) return HospitalResult.Fail(why);
			try
			{
				var set = _db.Set<HospitalDoseLimit>();
				HospitalDoseLimit? row;
				if (input.Id is int id) { row = await set.FirstOrDefaultAsync(x => x.ID == id && x.CompanyId == ctx.CompanyId, ct); if (row == null) return HospitalResult.Fail("not_found"); }
				else { row = new HospitalDoseLimit { CompanyId = ctx.CompanyId }; set.Add(row); }
				row.Drug = HospitalDrugSafetyRules.Key(input.Drug); row.Route = string.IsNullOrEmpty(input.Route) ? null : input.Route; row.Unit = input.Unit!;
				row.MaxSingle = input.MaxSingle; row.MaxDaily = input.MaxDaily; row.Note = Clip(input.Note, 300); row.IsActive = input.IsActive; row.UpdatedAt = nowUtc; row.UpdatedByEmployeeId = employeeId;
				row.PerKgMg = input.PerKgMg; row.EveryHours = input.PerKgMg == null ? null : input.EveryHours; row.StrengthMgPerMl = input.StrengthMgPerMl;
				row.RenalReviewBelow = input.RenalReviewBelow; row.RenalStopBelow = input.RenalStopBelow;
				row.MinSingle = input.MinSingle; row.MinAgeYears = input.MinAgeYears; row.MaxAgeYears = input.MaxAgeYears;   // GAP-2
				await _db.SaveChangesAsync(ct);
				return HospitalResult.Success(row.ID);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return HospitalResult.Fail(NoTables); }
		}

		public async Task<(List<HospitalDrugInteraction> Rows, int Total, bool Ready)> InteractionsAsync(BusinessContext ctx, string? q, string? severity, int page, int pageSize, CancellationToken ct = default, string? approval = null)
		{
			try
			{
				var rows = _db.Set<HospitalDrugInteraction>().AsNoTracking().Where(x => x.CompanyId == ctx.CompanyId);
				if (!string.IsNullOrEmpty(severity)) rows = rows.Where(x => x.Severity == severity);
				if (approval == "pending") rows = rows.Where(x => x.ApprovedAt == null); else if (approval == "approved") rows = rows.Where(x => x.ApprovedAt != null);   // SQL-143
				foreach (var t in (q ?? "").Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries))
				{
					var term = t.Trim();
					rows = rows.Where(x => x.DrugA.Contains(term) || x.DrugB.Contains(term) || x.EffectAr.Contains(term) || x.EffectEn.Contains(term));
				}
				int total = await rows.CountAsync(ct);
				var list = await rows.OrderBy(x => x.DrugA).ThenBy(x => x.DrugB).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
				return (list, total, true);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return (new(), 0, false); }
		}

		public async Task<(List<HospitalDoseLimit> Rows, int Total)> LimitsAsync(BusinessContext ctx, string? q, int page, int pageSize, CancellationToken ct = default)
		{
			try
			{
				var rows = _db.Set<HospitalDoseLimit>().AsNoTracking().Where(x => x.CompanyId == ctx.CompanyId);
				foreach (var t in (q ?? "").Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries)) { var term = t.Trim(); rows = rows.Where(x => x.Drug.Contains(term) || (x.Note != null && x.Note.Contains(term))); }
				int total = await rows.CountAsync(ct);
				return (await rows.OrderBy(x => x.Drug).ThenBy(x => x.Route).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct), total);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return (new(), 0); }
		}

		/// H236: the governance view of overrides. An alert gone past again and again is either needed and ignored, or
		/// noise to tune — the committee reads it here; the reasons stay in the list below.
		public async Task<HospitalOverrideStats?> OverrideStatsAsync(BusinessContext ctx, int days, DateTime nowUtc, CancellationToken ct = default)
		{
			try
			{
				var from = nowUtc.AddDays(-days);
				var rows = await _db.Set<HospitalAlertOverride>().AsNoTracking().Where(o => o.CompanyId == ctx.CompanyId && o.At >= from && !o.Acknowledged)   // sg110: a ticked caution went past nothing
					.Select(o => new { o.Kind, o.Detail, o.ByEmployeeId, o.At }).ToListAsync(ct);
				var byKind = rows.GroupBy(r => r.Kind).Select(g => (g.Key, g.Count())).OrderByDescending(x => x.Item2).ToList();
				var top = rows.GroupBy(r => r.Detail).Select(g => (g.Key, g.Count())).OrderByDescending(x => x.Item2).ThenBy(x => x.Key).Take(8).ToList();
				var who = rows.Where(r => r.ByEmployeeId != null).GroupBy(r => r.ByEmployeeId!.Value).Select(g => (g.Key, g.Count())).OrderByDescending(x => x.Item2).Take(5).ToList();
				var faces = await HospitalFaces.OfEmployeesAsync(_db, ctx.CompanyId, who.Select(w => (int?)w.Key), ct);
				var months = rows.GroupBy(r => r.At.ToLocalTime().ToString("yyyy-MM")).OrderBy(g => g.Key).Select(g => (g.Key, g.Count())).ToList();
				return new HospitalOverrideStats(days, rows.Count, byKind, top, who.Select(w => (faces.GetValueOrDefault(w.Key) ?? new HospitalFace(null, null, null), w.Item2)).ToList(), months);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return null; }
		}

		public async Task<(List<HospitalOverrideRow> Rows, int Total)> OverridesAsync(BusinessContext ctx, string? q, int page, int pageSize, CancellationToken ct = default)
		{
			try
			{
				var rows = from o in _db.Set<HospitalAlertOverride>().AsNoTracking()
						   join p in _db.HospitalPatients.AsNoTracking() on o.PatientId equals p.ID
						   where o.CompanyId == ctx.CompanyId
						   select new { o, PatientId = p.ID, p.Name, p.NameEn, p.Mrn };
				// the override log: a restricted file keeps its number, found by its exact MRN or the override's own words
				var mask = await HospitalNameMask.ForAsync(_db, _access, ctx, ct);
				var hidden = mask.Hidden;
				foreach (var t in (q ?? "").Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries))
				{ var term = t.Trim(); rows = rows.Where(x => (hidden.Contains(x.PatientId) ? x.Mrn == term : x.Name.Contains(term) || x.NameEn.Contains(term) || x.Mrn.Contains(term)) || x.o.Detail.Contains(term) || x.o.Reason.Contains(term)); }
				int total = await rows.CountAsync(ct);
				var list = await rows.OrderByDescending(x => x.o.At).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
				var ids = list.Where(x => x.o.ByEmployeeId != null).Select(x => x.o.ByEmployeeId!.Value).Distinct().ToList();
				var people = await _db.Employee.AsNoTracking().Where(e => ids.Contains(e.ID) && e.EmpCompanyID == ctx.CompanyId)
					.Select(e => new { e.ID, e.FullName, e.FullNameEn }).ToDictionaryAsync(e => e.ID, e => DisplayName.Of(e.FullName ?? "", e.FullNameEn), ct);
				return (list.Select(x => new HospitalOverrideRow(x.o, mask.Name(x.PatientId, x.Name), mask.NameEn(x.PatientId, x.NameEn), x.Mrn, x.o.ByEmployeeId is int b ? people.GetValueOrDefault(b) : null)).ToList(), total);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return (new(), 0); }
		}

		private static string? Clip(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Trim()[..Math.Min(max, s.Trim().Length)];
	}
}
