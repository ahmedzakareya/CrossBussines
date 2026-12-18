using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// OPENING A PATIENT FILE — DONE, NOT POINTED AT.
	//
	// The owner asked «ونفذ عني انت لغيته ليه ؟» — and where is "do it for me", why did you take it
	// away. Nothing was taken away: registration had never been an act. It answered «لم أفهم», and
	// the first repair only taught it to say "that is done on its own screen, here is the way".
	// Pointing somebody at a screen is better than refusing them and it is still not doing the work,
	// and the whole reason this layer exists is to do the work.
	//
	// WHY IT WAS LEFT UNTIL ASKED. A patient file is an identity. Two files for one person splits
	// their history in half, and the half the doctor does not open is the half with the allergy in
	// it. The registration screen runs a duplicate check while you type for exactly that reason. So
	// this act carries the same care across — it does not become careless because the words arrived
	// in a sentence instead of a form.
	//
	// WHAT IT REFUSES TO GUESS, AND WHY EACH ONE IS A REFUSAL RATHER THAN A DEFAULT:
	//   · THE SEX is never inferred from the name. Across Arabic, English and transliteration there
	//     is no rule that does not eventually be wrong about a real person, and being wrong writes a
	//     wrong fact into a clinical record. It is asked.
	//   · THE ENGLISH NAME is never transliterated. The service requires one, and inventing a
	//     spelling puts a name on a file that the person themself does not use.
	//   · THE NAMES ARE SPLIT BY SCRIPT, not by position: Arabic letters are the Arabic name, Latin
	//     letters are the English one. That is a fact about the characters, not a guess about word
	//     order, so it cannot quietly mis-assign.
	//   · A MATCHING CIVIL ID IS A COLLISION, NOT A COINCIDENCE, and it stops. A matching NAME is a
	//     coincidence at a reception desk — two people really are called نورة السالم — so that is
	//     shown as a warning under the field and the person decides.
	//
	// THE WRITE IS THE SCREEN'S OWN. HospitalPatientService.SaveAsync, the same method the Save
	// button calls, so the MRN, the validation, the audit row and the duplicate refusal are the
	// product's and not a second implementation that will drift away from it.
	// =================================================================================================

	public sealed class PatientRegisterAction : IPageAction
	{
		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public PatientRegisterAction(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Key => "hospital.patient.register";
		public string Page => FrontDeskPage.PageKey;

		/// Registration belongs wherever somebody meets a patient who has no file yet.
		public IReadOnlyCollection<string> AlsoOn => new[] { HospitalPage.PageKey };

		public string Module => EntityRegistry.ScopeHospital;

		/// REGISTER, the same permission the screen and its POST are gated by. Not "book": somebody
		/// allowed to move today's queue is not thereby allowed to create an identity.
		public string Action => HospitalActions.Register;

		/// <summary>A file can be corrected afterwards; it cannot be un-created.</summary>
		/// <remarks>
		/// Not Reversible — this product reverses, it does not delete, and there is no "unregister".
		/// Not Final either: every field here is editable on the patient's own screen straight
		/// afterwards. Correctable is the truthful middle, and the panel asks for confirmation in
		/// proportion to it.
		/// </remarks>
		public PageUndo Undo => PageUndo.Correctable;

		public AskText Title => AskText.Of("تسجيل مريض جديد", "Register a new patient");

		public AskText Example => AskText.Of(
			"سجل مريض جديد نورة السالم Noura Al Salem أنثى تليفون 55512345",
			"Register a new patient Noura Al Salem نورة السالم female phone 55512345");

		/// The by-hand path, kept so the how-to answer still shows the screen for anybody who
		/// would rather fill the form in themselves — the assistant doing it is an offer, not a
		/// replacement for the screen.
		public IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("من القائمة: المستشفى ← المرضى والاستقبال ← «تسجيل مريض».",
				"From the menu: Hospital → Patients & front desk → “Register patient”."),
			AskText.Of("اكتب الاسم بالعربية وبالإنجليزية والنوع. يبحث النظام عن ملف شبيه وأنت تكتب — فإن ظهر ملف قديم للشخص نفسه فافتحه بدلاً من فتح ملف ثانٍ.",
				"Enter the Arabic name, the English name and the sex. The system looks for a similar file as you type — if an existing one appears for the same person, open it instead of creating a second."),
			AskText.Of("رقم الهوية والهاتف وتاريخ الميلاد اختيارية هنا، غير أنّ رقم الهوية هو ما يمنع ازدواج الملفات، فالأفضل كتابته.",
				"The ID number, mobile and date of birth are optional here, but the ID number is what prevents duplicate files, so it is best to enter it."),
			AskText.Of("احفظ، يتولّد رقم الملف الطبي تلقائيًا، وبعدها تقدر تحجز له موعد أو زيارة فورية من مكتب الاستقبال.",
				"Save. The medical record number is generated automatically, and you can then book an appointment or a walk-in from the front desk."),
		};

		/// <summary>Every form here can ONLY mean a new file.</summary>
		/// <remarks>
		/// THE VERBAL NOUN AS WELL AS THE IMPERATIVE: people name a task far more often than they
		/// command one, and «تسجيل مريض جديد» — what the menu itself calls this — was the exact
		/// sentence that came back as "I did not understand".
		///
		/// AND IT COST A REGRESSION TO LEARN WHERE THE LINE IS. An earlier version also claimed the
		/// bare «تسجيل مريض» / «سجل مريض» / «اسجل مريض», which is simply what somebody says when
		/// checking a patient IN. So «ازاي اسجل وصول مريض عنده موعد» — a patient who already has a
		/// file and an appointment — was answered with instructions for opening a new one. One
		/// true-answer-about-the-wrong-subject defect replaced by another, in the same hour, by
		/// writing the vocabulary too greedily.
		///
		/// So a form earns its place only if it cannot also mean checking somebody in: «جديد» or
		/// «ملف» carries the whole distinction. The genuinely ambiguous «اسجل مريض» goes to the
		/// check-in act, whose own first step says that a patient on their first visit needs a file
		/// opened here — so the ambiguous case still arrives in the right place, by being told
		/// rather than guessed.
		/// </remarks>
		public IReadOnlyCollection<string> Keywords => new[]
		{
			"تسجيل مريض جديد", "سجل مريض جديد", "تسجيل مرضى جدد", "مريض جديد", "قيد مريض",
			"ملف مريض جديد", "فتح ملف", "افتح ملف", "افتح ملف مريض",
			"ملف جديد", "اعمل ملف", "انشئ ملف مريض", "اضافة مريض",
			"register a new patient", "register patient", "new patient",
			"open a file", "open a patient file", "registration", "create patient", "add patient",
		};

		// «ملف مريض», «ملف المريض» AND "patient file" WERE HERE, AND EACH ONE OPENED A SECOND FILE
		// FOR SOMEBODY WHO ALREADY HAD ONE.
		//
		// The three of them name a patient file without saying anything about CREATING one, so
		// «ملف المريضة نورة» — four words that mean "Noura's file", the way anybody asks to look at
		// a record — weighed as an instruction to register a new patient called Noura. In a hospital
		// that is not a mis-route: it is a duplicate medical record, with her history on one of them
		// and her next result on the other.
		//
		// Everything left in the list carries a creation word: «جديد», «اعمل», «افتح», «انشئ»,
		// «اضافة», "new", "open", "create", "add", "register". That is the distinction the comment
		// above always claimed «ملف» was carrying on its own, and was not.
		//
		// Pinned by «ملف المريضة نورة» in PageAiGoldenRoutingTests.HardNegatives.

		// ---- reading the sentence ----------------------------------------------------------------
		//
		// Each of these answers ONE question about the characters, and says nothing when the
		// characters do not answer it. Nothing here infers a fact from another fact.

		/// A run of Arabic letters: the Arabic name.
		private static readonly Regex ArabicRun = new(@"[ء-ي][ء-ي\s]{2,}", RegexOptions.Compiled);

		/// A run of Latin letters: the English name.
		private static readonly Regex LatinRun = new(@"[A-Za-z][A-Za-z\s]{2,}", RegexOptions.Compiled);

		/// 5 to 20 digits, which is what the service accepts as an ID number.
		private static readonly Regex IdRun = new(@"\b[0-9]{5,20}\b", RegexOptions.Compiled);

		private static readonly Regex DateRun =
			new(@"\b(\d{1,2})[/\-.](\d{1,2})[/\-.](\d{4})\b|\b(\d{4})[/\-.](\d{1,2})[/\-.](\d{1,2})\b", RegexOptions.Compiled);

		/// WORDS THAT ARE NOT THE NAME. The sentence says «سجل مريض جديد اسمه نورة السالم», and
		/// «سجل مريض جديد اسمه» is the instruction, not the person. Stripped before the name is read
		/// so the file is not opened for a patient called "register a new patient named".
		private static readonly string[] NotTheName =
		{
			"سجل مريض جديد", "تسجيل مريض جديد", "سجل مريض", "تسجيل مريض", "مريض جديد", "افتح ملف مريض",
			"انشئ ملف مريض", "ملف مريض جديد", "اضافة مريض", "اعمل ملف", "فتح ملف", "ملف جديد",
			"اسمه", "اسمها", "الاسم", "باسم", "بالعربي", "بالعربية", "بالانجليزي", "بالإنجليزي", "بالانجليزية",
			"تليفون", "تلفون", "موبايل", "الموبايل", "جوال", "رقم", "هوية", "الهوية", "مدني", "المدني", "قومي", "القومي",
			"تاريخ", "ميلاد", "الميلاد", "مواليد", "ذكر", "انثى", "أنثى", "رجل", "امراة", "امرأة", "ست", "سيدة",
		};

		private static readonly string[] NotTheNameEn =
		{
			"register a new patient", "register new patient", "register patient", "open a patient file",
			"create patient", "add patient", "new patient", "register", "patient", "file",
			"name", "named", "phone", "mobile", "tel", "id", "national", "civil", "born", "dob",
			"male", "female", "man", "woman",
		};

		private static string? Sex(string q)
		{
			var s = " " + q.ToLowerInvariant() + " ";
			if (s.Contains(" انثى ") || s.Contains(" أنثى ") || s.Contains(" امراة ") || s.Contains(" امرأة ")
				|| s.Contains(" ست ") || s.Contains(" سيدة ") || s.Contains(" بنت ") || s.Contains(" female ")
				|| s.Contains(" woman ") || s.Contains(" girl "))
				return HospitalPatientSex.Female;
			if (s.Contains(" ذكر ") || s.Contains(" رجل ") || s.Contains(" راجل ") || s.Contains(" ولد ")
				|| s.Contains(" male ") || s.Contains(" man ") || s.Contains(" boy "))
				return HospitalPatientSex.Male;
			return null;
		}

		private static string Strip(string q)
		{
			var s = " " + q + " ";
			foreach (var w in NotTheName) s = s.Replace(" " + w + " ", " ");
			foreach (var w in NotTheNameEn)
				s = Regex.Replace(s, @"(?i)\b" + Regex.Escape(w) + @"\b", " ");
			return Regex.Replace(s, @"\s+", " ").Trim();
		}

		/// <summary>One space between words, and nothing hanging off either end.</summary>
		private static string? Tidy(string? s)
		{
			if (string.IsNullOrWhiteSpace(s)) return null;
			var t = Regex.Replace(s, @"\s+", " ").Trim(' ', ',', '.', '\u060c', '\u061b', ':', '-');
			return t.Length < 2 ? null : t;
		}

		/// <summary>Which digit run is the civil id and which is the telephone.</summary>
		/// <remarks>
		/// SEPARATE AND PURE SO THE RULE CAN BE TESTED, because getting it wrong writes a wrong
		/// number into a clinical record and the card gives the reader no way to tell which of the
		/// two numbers is the mistake.
		///
		/// A RUN THE SENTENCE NAMED IS NO LONGER AVAILABLE TO THE SHAPES, and leaving it available
		/// was a defect I shipped for an hour. «هويته 1055512», no telephone in it: the length
		/// rule had already called that run a telephone — seven digits — before anybody read the
		/// word «هويته» standing in front of it, and the plan offered the SAME number as the
		/// file’s civil id AND as the patient’s mobile.
		///
		/// So both are resolved together, once, in order of evidence: a run the sentence NAMED is a
		/// fact and comes out of the pile; what is left is what the shapes may still guess from.
		/// With nothing read, the pile is untouched and this is exactly the rule the act had before:
		/// a civil id here is 10+ digits, a local mobile is 8 or 9, and somebody giving one short
		/// number at a desk is giving a telephone far more often than half an id.
		/// </remarks>
		public static (string? Id, string? Phone) Numbers(
			IReadOnlyList<string> digits, string? namedId, string? namedPhone)
		{
			// THE MODEL MAY NOT HAVE IT BOTH WAYS. One run named as both is not two facts, it is one
			// unreliable answer, so the id keeps it and the telephone is dropped.
			if (namedId != null && namedId == namedPhone) namedPhone = null;

			var free = digits.Where(d => d != namedId && d != namedPhone).ToList();

			var id = namedId ?? free.FirstOrDefault(d => d.Length >= 10);
			var phone = namedPhone
				?? free.FirstOrDefault(d => d.Length is >= 6 and <= 9 && d != id)
				?? free.FirstOrDefault(d => d != id);
			return (id, phone);
		}

		/// <summary>The value, if it is a run of digits of a length this field accepts.</summary>
		private static string? Fits(string? digits, int least, int most) =>
			digits != null && digits.Length >= least && digits.Length <= most ? digits : null;

		/// <summary>The digits in it and nothing else.</summary>
		private static string? Only(string? s)
		{
			if (s == null) return null;
			var d = new string(s.Where(char.IsDigit).ToArray());
			return d.Length == 0 ? null : d;
		}

		private static string? Longest(Regex r, string s)
		{
			var best = r.Matches(s).Select(m => m.Value.Trim())
				.Where(v => v.Length >= 3).OrderByDescending(v => v.Length).FirstOrDefault();
			return string.IsNullOrWhiteSpace(best) ? null : Regex.Replace(best, @"\s+", " ");
		}

		private static readonly AskText FieldName = AskText.Of("الاسم بالعربي", "Arabic name");
		private static readonly AskText FieldNameEn = AskText.Of("الاسم بالإنجليزي", "English name");
		private static readonly AskText FieldSex = AskText.Of("النوع", "Sex");
		private static readonly AskText FieldId = AskText.Of("رقم الهوية", "ID number");
		private static readonly AskText FieldPhone = AskText.Of("الموبايل", "Mobile");
		private static readonly AskText FieldAct = AskText.Of("ما سيُحفظ", "What will be saved");

		// ---- WHAT THIS ACT ASKS TO HAVE READ OUT OF THE SENTENCE --------------------------------
		//
		// The regular expressions below are still here and still run. These are not a replacement for
		// them, they are a BETTER READER IN FRONT OF THEM: the shapes above can tell an Arabic run
		// from a Latin run and ten digits from eight, and they cannot tell a civil id from a telephone
		// when both are seven digits, or a name from a ward. The words a person wrote say which is
		// which, and that is what gets read here.
		//
		// EVERY CAUTION THIS ACT HAS IS WRITTEN INTO THE DECLARATION, not left in a comment: a rule
		// the reader never sees is a rule that does not apply to it. And every value still has to be
		// in what the person typed before it reaches this method — see the grounding rule in
		// PageReading. The sex is the one closed list, so it maps «ست» onto F without those
		// letters appearing; everything else is the person's own characters or nothing.
		public IReadOnlyList<PageField> Reads => new[]
		{
			new PageField("name", FieldName, AskText.Of(
				"اسم المريض بالحروف العربية، كما كتبه بالضبط.",
				"The patient's own name in Arabic letters, exactly as written. Not the word for patient, "
				+ "not the clinic, not the ward.")),
			new PageField("nameEn", FieldNameEn, AskText.Of(
				"اسم المريض بالحروف اللاتينية إن كتبه. لا تنقله من العربية.",
				"The patient's name in Latin letters IF the sentence has one. Never transliterate the "
				+ "Arabic name — this spelling is printed on their reports.")),
			new PageField("sex", FieldSex, AskText.Of(
				"نوع المريض إن ذكرته الجملة. لا تستنتجه من الاسم.",
				"M if the sentence says this is a man, F if it says a woman, in either language. NEVER "
				+ "from the name — no name tells you this, and it is written into a clinical record. "
				+ "If the sentence does not say, answer null."),
				FieldShape.Choice, HospitalPatientSex.All),
			new PageField("nationalId", FieldId, AskText.Of(
				"رقم الهوية أو الرقم المدني إن ذكرته الجملة.",
				"The civil or national ID number, the one on their card. The sentence names it with a "
				+ "word such as الهوية, هويته, الرقم المدني, البطاقة, id, civil id. If no word says what a "
				+ "number is, answer null for this field."),
				FieldShape.Digits),
			new PageField("phone", FieldPhone, AskText.Of(
				"رقم الموبايل إن ذكرته الجملة.",
				"The mobile or telephone number."),
				FieldShape.Digits),
			new PageField("dob", AskText.Of("تاريخ الميلاد", "Date of birth"), AskText.Of(
				"تاريخ الميلاد كما كتبه حرفيًا.",
				"The date of birth: a DATE, with a day, a month and a year, copied exactly as the "
				+ "sentence writes it. Do not reformat it. A number that is not a date is not this — "
				+ "if the sentence carries no date, answer null.")),
		};

		private static readonly AskText NoCompany =
			AskText.Of("لا توجد شركة محددة.", "No company is resolved.");

		private static PagePlan Blocked(AskText label, AskText problem, AskText? summary = null,
			IReadOnlyList<PageChoice>? choices = null, params PagePlanField[] before) => new()
		{
			Page = FrontDeskPage.PageKey,
			Summary = summary,
			Fields = before.Append(new PagePlanField("blocked", label, null, problem)).ToList(),
			Choices = choices ?? Array.Empty<PageChoice>(),
		};

		private static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

		/// <summary>Without a reading. Behaves exactly as this act did before the reader existed.</summary>
		public Task<PagePlan> PlanAsync(string question, AskScope scope, CancellationToken ct = default)
			=> PlanAsync(question, PageReading.Nothing, scope, ct);

		public async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);

			var q = question ?? "";
			reading ??= PageReading.Nothing;
			var digitsOnly = IdRun.Matches(q).Select(m => m.Value).ToList();
			var date = DateRun.Match(q);

			// The ID and the phone are both digit runs, so they are told apart by SHAPE, not by
			// order: a civil id here is 10+ digits, a local mobile is 8 or 9. When only one run is
			// present and it is short, it is a phone — somebody giving one number at a desk is
			// giving a telephone number far more often than half an id.
			string? nid = digitsOnly.FirstOrDefault(d => d.Length >= 10);
			string? phone = digitsOnly.FirstOrDefault(d => d.Length is >= 6 and <= 9)
							?? digitsOnly.FirstOrDefault(d => d != nid);

			var stripped = Strip(q);
			// The digits are not part of anybody's name.
			foreach (var d in digitsOnly) stripped = stripped.Replace(d, " ");
			stripped = Regex.Replace(stripped, @"\s+", " ").Trim();

			var nameAr = Longest(ArabicRun, stripped);
			var nameEn = Longest(LatinRun, stripped);
			var sex = Sex(q);

			// ---- WHAT THE SENTENCE ITSELF SAID, where it said anything -------------------------
			//
			// THE ORDER IS THE WHOLE DESIGN. The shapes above have already produced a complete
			// answer; this only REPLACES a value where the sentence actually named one. So the
			// floor cannot move: no engine, a cold engine, a value that was not in what the person
			// typed — each of them leaves exactly the plan this act made a week ago.
			//
			// And each replacement is checked AGAIN here, against what this act knows that the
			// reader does not: a civil id is 5 to 20 digits, a telephone is 6 to 15, and one number
			// cannot be both. The reader enforces the sentence; the act enforces its own domain.
			var saidName = reading.Said("name");
			if (saidName != null && ArabicRun.IsMatch(saidName)) nameAr = Tidy(saidName);

			var saidNameEn = reading.Said("nameEn");
			if (saidNameEn != null && LatinRun.IsMatch(saidNameEn)) nameEn = Tidy(saidNameEn);

			// A CLOSED LIST, AND STILL NOT TAKEN ON TRUST. HospitalPatientSex.IsKnown is the
			// product's own test of its own domain, and it is asked here even though the grammar
			// and the reader have both already answered it — this value becomes a fact in a
			// clinical record, and three cheap checks are worth one wrong one.
			var saidSex = reading.Said("sex");
			if (HospitalPatientSex.IsKnown(saidSex)) sex = saidSex;

			// A RUN THE SENTENCE NAMED IS NO LONGER AVAILABLE TO THE SHAPES, and leaving it
			// available was a defect I shipped for an hour. «هويته 1055512» with no telephone
			// in it: the length rule had already called that run a telephone — seven digits —
			// before anybody read the word «هويته» standing in front of it, and the plan then
			// offered the SAME number as the file’s civil id and as the patient’s mobile. Nobody
			// reading that card could tell which of the two was the mistake.
			//
			// So the two are resolved together, once, in order of evidence: a run the sentence
			// NAMED is a fact and is taken out of the pile; what is left is what the shapes may
			// still guess from. With no reading at all the pile is untouched and this is exactly
			// the rule the act had before.
			(nid, phone) = Numbers(digitsOnly,
				Fits(Only(reading.Said("nationalId")), 5, 20),
				Fits(Only(reading.Said("phone")), 6, 15));

			// THE NAMES ARE STILL SPLIT BY SCRIPT. If the reading put Arabic letters in the English
			// name or the reverse, the fields above refused it and the shapes' answer stands.
			if (nameAr != null && !ArabicRun.IsMatch(nameAr)) nameAr = null;
			if (nameEn != null && !LatinRun.IsMatch(nameEn)) nameEn = null;

			// ---- what it will not invent -------------------------------------------------------
			if (nameAr == null && nameEn == null)
				return Blocked(FieldName, AskText.Of(
					"اكتب اسم المريض. مثال: «سجل مريض جديد نورة السالم Noura Al Salem أنثى».",
					"Give the patient's name. For example: “Register a new patient Noura Al Salem نورة السالم female”."));

			if (nameAr == null)
				return Blocked(FieldName, AskText.Of(
					"ينقص الاسم بالعربية. الملف يتطلّب الاسمين، ولن أخمّن كتابة اسم أحد.",
					"The Arabic name is missing. A file needs both names, and I will not guess the spelling of somebody's name."),
					before: new PagePlanField("nameEn", FieldNameEn, nameEn));

			if (nameEn == null)
				return Blocked(FieldNameEn, AskText.Of(
					"ينقص الاسم بالإنجليزية. الملف يتطلّب الاسمين، ولن أكتب نقلاً للحروف من عندي — فهذا الاسم يُطبع على التقارير.",
					"The English name is missing. A file needs both names, and I will not transliterate one — this name is printed on reports."),
					before: new PagePlanField("name", FieldName, nameAr));

			if (sex == null)
				return Blocked(FieldSex, AskText.Of(
					"ينقص النوع: ذكر أو أنثى. ولن أستنتجه من الاسم — فهذا يُكتب في سجل طبي.",
					"The sex is missing: male or female. I will not infer it from the name — it is written into a clinical record."),
					before: new[]
					{
						new PagePlanField("name", FieldName, nameAr),
						new PagePlanField("nameEn", FieldNameEn, nameEn),
					});

			// ---- the duplicate check, the screen's own ------------------------------------------
			var patients = _sp.GetRequiredService<HospitalPatientService>();
			var similar = await patients.SimilarAsync(ctx, nid, phone, nameAr, nameEn, null, ct);

			// A MATCHING CIVIL ID IS THE SAME PERSON. The service refuses it anyway; refusing here
			// means the person is told BEFORE they confirm, and is told which file it is, instead
			// of confirming a save and getting an error back.
			var sameId = nid == null ? null
				: similar.FirstOrDefault(h => !string.IsNullOrWhiteSpace(h.NationalId)
					&& string.Equals(h.NationalId, nid, StringComparison.Ordinal));
			if (sameId != null)
				return Blocked(FieldId, AskText.Of(
					$"رقم الهوية هذا له ملف بالفعل: {sameId.Mrn} — {sameId.Name}. هذا هو الشخص نفسه، فلن أفتح له ملفًا ثانيًا.",
					$"That ID number already has a file: {sameId.Mrn} — {sameId.Name}. That is the same person, so I will not open a second file."));
			// NO "open their file" BUTTON HERE. A PageChoice re-asks its question; there is no
			// question that navigates, so the button would look like a way out and do nothing.
			// The file number is in the sentence above, which is what the person actually needs.

			// A MATCHING NAME IS NOT. Two people at one desk really are called نورة السالم, so this
			// is said under the field and the person decides — it does not decide for them.
			var byName = similar.Where(h => h != sameId).Take(3).ToList();
			AskText? warning = byName.Count == 0 ? null : AskText.Of(
				"يوجد ملف شبيه بالفعل: " + string.Join("، ", byName.Select(h => $"{h.Mrn} — {h.Name}"))
					+ ". إن كان هذا هو الشخص نفسه، فافتح ملفه بدلاً من فتح ملف ثانٍ.",
				"A similar file already exists: " + string.Join(", ", byName.Select(h => $"{h.Mrn} — {h.NameEn ?? h.Name}"))
					+ ". If this is the same person, open their file instead of creating a second.");

			// THE DATE THE SENTENCE CALLED A BIRTHDAY, not the first date in it. A sentence can
			// carry two («مواليد 3/5/1990، الموعد 9/12/2026») and the shape alone cannot tell
			// them apart. Parsed by this act, as it always was — the reading only located it.
			var saidDob = reading.Said("dob");
			if (saidDob != null)
			{
				var m = DateRun.Match(saidDob);
				if (m.Success) date = m;
			}

			DateTime? dob = null;
			if (date.Success && DateTime.TryParse(date.Value, CultureInfo.InvariantCulture,
					DateTimeStyles.None, out var parsed)
				&& parsed.Date <= DateTime.UtcNow.Date && parsed.Date >= DateTime.UtcNow.Date.AddYears(-130))
				dob = parsed.Date;

			var sexSaid = sex == HospitalPatientSex.Female
				? AskText.Of("أنثى", "Female") : AskText.Of("ذكر", "Male");

			var fields = new List<PagePlanField>
			{
				new("name", FieldName, nameAr, Warning: warning, Initials: HospitalUi.Initials(nameAr)),
				new("nameEn", FieldNameEn, nameEn),
				new("sex", FieldSex, IsAr ? sexSaid.Ar : sexSaid.En),
				new("nationalId", FieldId, nid ?? (IsAr ? "— (غير مذكور)" : "— (not given)"),
					Warning: nid != null ? null : AskText.Of(
						"من دون رقم هوية لا شيء يمنع أن يُفتح للشخص نفسه ملف ثانٍ لاحقًا.",
						"Without an ID number, nothing stops a second file being opened for the same person later.")),
				new("phone", FieldPhone, phone ?? (IsAr ? "—" : "—")),
				new("act", FieldAct, IsAr
					? "ملف مريض جديد برقم ملف طبي جديد" + (dob == null ? "" : $"، تاريخ ميلاد {dob:yyyy-MM-dd}")
					: "A new patient file with a new medical record number"
						+ (dob == null ? "" : $", born {dob:yyyy-MM-dd}")),
			};

			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"سيُفتح ملف جديد باسم {nameAr}، ويأخذ رقم ملف طبي تلقائيًا.",
					$"A new file will be opened for {nameEn}, and will be given a medical record number automatically."),
				Fields = fields,
				Parameters = new Dictionary<string, string?>
				{
					["name"] = nameAr,
					["nameEn"] = nameEn,
					["sex"] = sex,
					["nationalId"] = nid,
					["phone"] = phone,
					["birthDate"] = dob?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
				},
			};
		}

		public async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");

			var p = plan.Parameters;
			var name = p.GetValueOrDefault("name");
			var nameEn = p.GetValueOrDefault("nameEn");
			var sex = p.GetValueOrDefault("sex");
			if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(nameEn) || string.IsNullOrWhiteSpace(sex))
				return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			DateTime? dob = DateTime.TryParse(p.GetValueOrDefault("birthDate"), CultureInfo.InvariantCulture,
				DateTimeStyles.None, out var d) ? d.Date : null;

			// THE SCREEN'S OWN SAVE. Same validation, same MRN sequence, same audit row, same
			// refusal when the id already has a file.
			var r = await _sp.GetRequiredService<HospitalPatientService>().SaveAsync(ctx, new HospitalPatientInput
			{
				Name = name!,
				NameEn = nameEn!,
				Sex = sex!,
				NationalId = p.GetValueOrDefault("nationalId"),
				Phone = p.GetValueOrDefault("phone"),
				BirthDate = dob,
			}, ctx.EmployeeId, DateTime.UtcNow, ct);

			// THE NEW FILE NUMBER, for a next step that says «him» (AI-5). Read, not tracked, and from
			// this company only; a number that cannot be read is simply not carried.
			string? mrn = null;
			if (r.Ok && r.Id is int made && made > 0)
				mrn = await _sp.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>().HospitalPatients
					.AsNoTracking()
					.Where(x => x.ID == made && x.CompanyId == ctx.CompanyId)
					.Select(x => x.Mrn)
					.FirstOrDefaultAsync(ct);

			return r.Ok
				? new PageDone(true,
					AskText.Of($"اتفتح ملف {name}.", $"{nameEn}'s file is open."),
					null, r.Id, r.Id > 0 ? "/Hospital/Patient/" + r.Id : "/Hospital/Patients") { Subject = mrn }
				: new PageDone(false, AskText.Of(
					$"الملف ما اتفتحش: {r.Error}", $"The file was not created: {r.Error}"), r.Error);
		}
	}
}
