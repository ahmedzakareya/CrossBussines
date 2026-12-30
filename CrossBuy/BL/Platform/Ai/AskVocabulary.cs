using System.Collections.Generic;
using System.Linq;

namespace CrossBuy.BL.Platform.Ai
{
	// =================================================================================================
	// THE VOCABULARY — ONE PLACE WHERE WORDS LIVE.
	//
	// The stemmer next door (BL/ArabicLexicon) covers everything a word does to ITSELF: سجل، تسجيل،
	// سجلت، المسجل all reduce to one stem, so no list has to carry them. What a stemmer cannot do is
	// know that حضر، وصل، جاء and دخل are the same event, because they share no letters. That is the
	// job of a dictionary, and this is it.
	//
	// SO THE DIVISION IS EXACT, AND IT IS WHY THE CATALOGUE STOPS GROWING:
	//     morphology  → the stemmer. Inflection is free and nobody lists it.
	//     synonymy    → this file. One line per idea, not one line per spelling.
	//
	// WRITTEN FOR WHAT PEOPLE SAY, NOT FOR WHAT THE SCREEN IS LABELLED. A receptionist says «جه»,
	// «حضرت», «استلمته», «دخل». The UI's own Fusha is one of the surfaces, not the only one — a
	// product whose assistant only understands its own button captions is a product that understands
	// nobody. (The UI's OUTPUT stays Fusha; that rule is about what we write, not what we read.)
	//
	// ENGLISH SITS BESIDE THE ARABIC in the same concept, because the same desk runs in both and an
	// act must be reachable in whichever one the person is thinking in.
	// =================================================================================================

	/// <summary>One idea, and every way it is said.</summary>
	/// <param name="Key">Stable id used by an action to ask for this concept.</param>
	/// <param name="Forms">Surface phrasings. Inflections are NOT listed — the stemmer covers them.</param>
	/// <param name="Asks">
	/// TRUE when this is how somebody ASKS something — a question a page answers — and FALSE when
	/// it is how they TELL the system to do something, or a set of words that are never a name.
	///
	/// THE DISTINCTION IS NOT BOOKKEEPING. An act is selected BEFORE a question is answered, so any
	/// word an act claims is a word the answering layer can never see. Twice this shipped as a
	/// defect: «الاستشارات اللي عليا» — a consultant asking for their own pile — planned an
	/// acceptance because the accept act had claimed «عليا»; and «مين التالي؟», the commonest
	/// question at a reception desk, planned a call because the call-next act had claimed «التالي».
	/// Both read as the assistant doing something instead of answering, and neither failed anything.
	///
	/// With the flag here, PageAiCatalogueTests can state the rule outright: no act may claim a bare
	/// word that is a whole phrasing of an Asks concept.
	/// </param>
	public sealed record VocabConcept(string Key, IReadOnlyList<string> Forms, bool Asks = false);

	public static class AskVocabulary
	{
		// ---- what is being done ---------------------------------------------------------------------

		/// The patient is here. Everything a desk says when somebody turns up at the counter.
		public const string Arrival = "arrival";

		/// The patient did not turn up.
		public const string NoShow = "noshow";

		/// Seen today without an appointment.
		public const string WalkIn = "walkin";

		// ---- the things being acted on (used to strip the subject, not to select the act) ------------

		/// Words for the person, which are never part of their name.
		public const string PatientWord = "patient";

		/// Words for the doctor and the room, likewise.
		public const string DoctorWord = "doctor";

		/// Politeness and particles. They mean nothing to a matcher and must not reach a name search.
		public const string Courtesy = "courtesy";

		/// "Who is here today" — a QUESTION a desk asks about its own board, not an act.
		public const string BoardToday = "board.today";

		/// "Is there anything I need to do?" — the question a desk asks between patients, and the
		/// one the screen's own findings already answer. A concept rather than a hope: left to the
		/// model with the board in front of it, it answered «هذا خارج ما أراه» three runs running.
		public const string NeedsAttention = "needs.attention";

		/// The pharmacy's own "what is waiting" — the prescription queue, not the patient board.
		public const string PharmacyQueue = "pharmacy.queue";

		/// "Which doctors are here / which clinics are running" — a desk question with an exact
		/// answer on the clinic board, and one the first build refused outright.
		public const string DoctorsToday = "doctors.today";

		/// The lab bench's own "what is waiting" — orders moving through the pipeline. Said with the
		/// same words as the two queues before it, which is why the PAGE decides and not the word.
		public const string LabQueue = "lab.queue";

		/// The cashier's own "what is waiting": bills that still owe something. Said with the same
		/// words as every other queue in the hospital, which is why the PAGE decides and not the
		/// word — «ايه اللي مستني» means prescriptions in the pharmacy and money here.
		public const string BillsOpen = "bills.open";

		/// Its opposite pile, and a different job: paid in full and waiting to be CLOSED. A cashier
		/// asking for one of these two piles does not want the other, so they are two concepts.
		public const string BillsSettled = "bills.settled";

		/// sg112: «لماذا الكشف مجاني؟» - a consultation charged at 0 as the free revisit of a paid one.
		public const string FreeRevisit = "bills.free-revisit";

		/// The dental lab: cases at the labs, and the money owed to the labs that is not billed yet.
		/// It shares the billing words with BillsOpen ON PURPOSE — so the lab screen keeps first refusal
		/// on its own screen — and the page answers a billing question only when the sentence names a
		/// lab or a lab case, so the tie never hands it a patient's bill.
		public const string DentalLab = "dental.lab";

		/// The dental work's consumables: each procedure's kit, the dental store, and done work whose kit has
		/// not left the store. Lives on the treatment plans screen (DentalPlansPage).
		public const string DentalKits = "dental.kits";

		/// Treatment-plan discounts and their approval (dental phase 3c). Specific phrases only: «خصم» alone is
		/// every till's discount, so the plans screen answers it only on its own screen (first refusal).
		public const string DentalDiscounts = "dental.discounts";

		/// The dental practice's indicators: production by dentist, patient no-show, chair utilisation, case
		/// acceptance, recall. Phrases name the DENTAL idea — «الغياب» alone is also an employee's absence.
		public const string DentalKpis = "dental.kpis";

		/// The hygiene recall and its message (dental phase 3): who is due with no booking, and the recall SMS. Specific
		/// phrases: «رسائل» alone is the chat and the mail. Shares «استدعاء المرضى» / «الاستدعاء الدوري» with DentalKpis
		/// on purpose, so each of the two screens keeps first refusal on its own screen.
		public const string DentalRecall = "dental.recall";

		/// Treatment-plan payment terms (dental phase 3b): deposit, instalments, what is left and who is behind. Specific
		/// phrases: «الأقساط» alone is also an employee loan and an orthodontic contract.
		public const string DentalTerms = "dental.terms";
		/// Treatment-plan alternatives: which plans wait on the patient's choice, what the patient chose (dental p1).
		public const string DentalOptions = "dental.options";
		/// Dental visit notes: which template a procedure opens, why the visit note button is missing (dental p1).
		public const string DentalNotes = "dental.notes";
		/// The suggested periodontitis stage (2017 AAP/EFP) from a patient's latest perio exam (dental p1, e2a3a379).
		public const string PerioStage = "dental.perio-stage";
		/// A tooth's images: the imaging orders of a patient tagged with that tooth, on the dental chart (dental P2b, b73d5cbf).
		public const string ToothImages = "dental.tooth-images";
		/// Orthodontic ceph tracings: the skeletal class, the angles out of norm, the change since the first tracing (dental p1, 985f7df7).
		public const string Ceph = "dental.ceph";
		/// Orthodontic progress photos: how many, which views the last session lacks, the first session against the latest (6cd3d48b).
		public const string OrthoPhotos = "dental.ortho-photos";

		/// What a medicine is: the active ingredient behind a brand name, and other products with it (Hospital GAP-2).
		public const string DrugIdentity = "drug.identity";
		/// Accounting › Settings › Account mapping: which account a role (receivables, payables, VAT…) resolves to, and why a
		/// role cannot be remapped. Ties «حساب» with BillsOpen ON PURPOSE so the mapping screen keeps first refusal on its own
		/// screen; the page answers only when a role or a mapping word is said.
		public const string AccountMapping = "acc.mapping";

		/// Accounting › Settings › Change log: who changed which accounting record, and what it was before.
		public const string ChangeLog = "acc.changelog";

		/// The executive dashboard's DSO / DPO: why the figure is «—» or «> 365». «التحصيل» alone is the bills' word, so only
		/// «أيام التحصيل» / DSO / DPO are listed.
		public const string DaysOutstanding = "acc.days-outstanding";

		/// The hospital's central kitchen month: the cost pool and its sources, the allocation, a consumer's share.
		public const string KitchenCost = "hospital.kitchen-cost";
		/// Profit by branch: which branch earns most, one branch's net, what carries no branch.
		public const string BranchProfit = "acc.branch-profit";
		/// IFRS 16 leases: the lease liability, the ledger against the schedule, what is due, interest versus depreciation.
		public const string Leases = "acc.leases";
		/// How the facility numbers teeth (FDI / Universal / Palmer) and what a tooth is called in each.
		public const string ToothNumbering = "hospital.tooth-numbering";

		/// The care instructions after a dental session and the SMS that tells the patient they wait in the portal (dental 3g).
		public const string DentalAfterCare = "dental.aftercare";

		/// The emergency board: who is in the department right now. Its own concept rather than a
		/// corner of the desk's board, because «مين عندنا» at a triage desk means something with a
		/// severity level attached and the outpatient board has none.
		public const string ErBoard = "er.board";

		/// The queue nobody may let grow: arrivals with no triage level yet.
		public const string ErUntriaged = "er.untriaged";

		/// The ward's drug round: what is late and what is due this hour.
		public const string WardDoses = "ward.doses";

		/// sg115: «كم كيس حليب أم عندنا؟» - the bags of mothers' milk kept on the unit, their use-by, and feeds given without the scan.
		public const string WardMilk = "ward.milk";

		/// The ward's own to-do list, which is not the drug round and is asked for separately.
		public const string WardTasks = "ward.tasks";

		/// A TEAM that work is handed to, on /Tasks/Teams. Kept apart from WardTasks on purpose:
		/// «المهام» alone is the ward's pile or somebody's own list, and a team is a different
		/// subject even though both sentences carry the word.
		public const string TaskTeams = "task.teams";

		/// SOMEBODY'S OWN TASK LIST, on /Tasks. The same general words as WardTasks ON PURPOSE: a tie
		/// leaves each screen its own sentence («المهام المتأخرة» is the ward's pile on the ward and
		/// the caller's list on /Tasks). Undeclared, the Tasks screen claimed nothing and «كم مهمة
		/// متأخرة؟» asked there was answered by the ward with a NEWS2 nursing task.
		public const string TaskMine = "task.mine";

		/// Work sitting in a team's queue that NOBODY has taken. Not "late" and not "open" — those
		/// are states a task has while somebody owns it. This one means it belongs to no person.
		public const string TaskWaiting = "task.waiting";

		/// HOW a team hands work out: by turns, to the least loaded, or members claim it themselves.
		public const string TaskHandout = "task.handout";

		/// THE PEOPLE THEMSELVES, asked for as people: who is in it, who is available right now.
		/// A question carrying this wants faces and names, not a count — «كام عضو» is answered by
		/// a figure, «مين موجود» is answered by the people, and the two are not interchangeable.
		public const string TeamPeople = "team.people";

		/// Who is in the beds. On this screen «المرضى» means the ward, with their beds.
		public const string WardPatients = "ward.patients";

		/// The imaging worklist: exams moving through the department.
		public const string RadQueue = "rad.queue";

		/// The machines themselves. A queue that cannot move because the room is down is a
		/// different problem from a queue nobody has reached yet, and it is asked for separately.
		public const string RadRooms = "rad.rooms";

		/// p116b: what an imaging machine itself reported (MPPS) and whether it asked that its pictures be kept
		/// (storage commitment). Without it the radiology screen claimed «هل حفظ الجهاز كل الصور في القسم؟» only by
		/// «الجهاز», and the emergency board's «في القسم» outweighed it: the board answered with its patients.
		public const string RadMachine = "rad.machine";

		/// The appointment book: who is booked, on which day.
		public const string ApptBook = "appt.book";

		/// Where there is room — which clinic can take somebody. A different question from the
		/// book's contents, and the one a desk is usually actually asking.
		public const string ApptFree = "appt.free";

		/// Consultations this person's specialty has been asked to answer — the pile with a clock.
		public const string ConsultQueue = "consult.queue";

		/// The opposite end: consultations this person ASKED somebody else for. The same rows from
		/// the other side, and a doctor asking for one does not want the other.
		public const string ConsultAsked = "consult.asked";

		/// The day's operating list.
		public const string TheatreList = "theatre.list";

		/// The surgical safety checklist — what a case is still missing. Its own concept because
		/// the answer is six named items, not a number, and it is what holds a list up.
		public const string TheatreChecklist = "theatre.checklist";

		/// What is on the blood bank's shelf, by group.
		public const string BloodShelf = "blood.shelf";

		/// The transfusion queue — a different question entirely, asked by a ward about a patient.
		public const string BloodRequests = "blood.requests";

		/// The dialysis unit's day.
		public const string DialysisBoard = "dialysis.board";

		/// Who did NOT come — the unit's real question, and one the screen answers badly because an
		/// absent patient is a row that is simply not there.
		public const string DialysisMissed = "dialysis.missed";

		/// WHAT HAS RUN LOW OR RUN OUT. The storekeeper's first question, and one no inventory
		/// screen answers today: the dashboard counts the catalogue, not the shelf.
		public const string StockLow = "stock.low";

		/// WHAT IS ABOUT TO EXPIRE, or already has. A separate question from "low" and asked by a
		/// different worry — low is about ordering, expiry is about throwing away.
		public const string StockExpiry = "stock.expiry";

		/// WHAT THE STORE IS WORTH. Asked by somebody closing a month, not by somebody picking.
		public const string StockValue = "stock.value";

		/// WHAT IS WAITING ON A DECISION — the approval queue, which is the only real queue this
		/// module has. A transfer is posted in one step, so "in transit" is not a state that exists.
		public const string StockPending = "stock.pending";

		/// WHAT HAS BEEN ORDERED AND NOT ARRIVED. The buyer's standing question.
		public const string PurchOpen = "purch.open";

		/// WHAT WAS PROMISED FOR A DATE THAT HAS PASSED — a different question from "open", and the
		/// only one that names a supplier who has let somebody down.
		public const string PurchLate = "purch.late";

		/// RECEIVED BUT NOT INVOICED. Goods are on the shelf and no supplier bill is against them,
		/// so the liability is real and unrecorded. Nobody has a screen for it today.
		public const string PurchUninvoiced = "purch.uninvoiced";

		/// WHAT HAS BEEN SOLD AND NOT SHIPPED. The seller's standing question.
		public const string SellOpen = "sell.open";

		/// WHAT WAS PROMISED TO A CUSTOMER FOR A DATE THAT HAS PASSED — the figure a customer
		/// telephones about, and the only one here that names a promise the company has broken.
		public const string SellLate = "sell.late";

		/// DELIVERED AND NEVER BILLED. Stock that left the building with no sales invoice against
		/// it: the company has neither the goods, nor the money, nor a receivable to chase. It does
		/// not age into a debt — it ages into nothing.
		public const string SellUnbilled = "sell.unbilled";

		/// <summary>ASKING HOW, WHICH IS NEITHER A QUESTION ABOUT A FIGURE NOR AN INSTRUCTION.</summary>
		/// <remarks>
		/// NOT marked Asks: it is a third kind, and lumping it in with the figure questions is how
		/// «ازاي اسجل فاتورة مشتريات» came back as "4 orders are open". The weighing between
		/// asking and doing must not see this at all; the procedure layer checks it first and
		/// takes the sentence out of that contest entirely.
		/// </remarks>
		public const string HowTo = "howto";

		/// A result dangerous enough that somebody must be told. Its own concept rather than a
		/// corner of NeedsAttention, because it is asked on its own, often by somebody who is
		/// worried, and it must be answered even when the answer is "none".
		public const string LabCritical = "lab.critical";

		// ---- THE RESTAURANT SCREENS -----------------------------------------------------------------
		// Four screens the kitchen and the restaurant owner stand on, each with a subject no other
		// screen shares. Declared as their own concepts rather than borrowing a near neighbour's: the
		// food-safety board used to borrow StockExpiry and would answer a real "what is expiring in the
		// store" question, and the auto-buyer used to claim StockLow and would steal "what is low" from
		// the inventory board. A screen answers about ITSELF, so it claims its own words.

		/// WHAT SELLS AND WHAT PAYS — the dish-level popularity × profitability question. «الأكثر
		/// مبيعًا», «أي صنف أوقفه». Not a sales order waiting to ship; that is SellOpen.
		public const string MenuMix = "menu.mix";

		/// THE KITCHEN PASS / KDS — what is late on the line and what is ready to carry out.
		public const string KitchenPass = "kitchen.pass";

		/// FOOD SAFETY / HACCP — fridge temperatures and the day's hygiene checks.
		public const string FoodSafety = "food.safety";

		/// THE SCHEDULED NIGHT BUYER — is auto-replenishment on, and what would it draft if it ran.
		public const string AutoReplenish = "auto.replenish";

		/// THE FIELD SALES FORCE — the reps' visits, their month against its targets, the cash still in
		/// their hands and the stock in their vans (GAPS §19).
		public const string SalesReps = "sales.reps";

		/// Employees and their attendance (Admin › Employees, Attendance) — 2026-12-29, owner: «كم موظف عندنا؟» had no screen.
		public const string HrEmployees = "hr.employees";
		/// Payslips and the payroll totals (Accounting › Payslips), HR payroll-view.
		public const string HrPayroll = "hr.payroll";
		/// Sales invoices (Accounting › Sales invoices) — not the selling screen's ORDERS, and not a hospital bill.
		public const string SalesInvoices = "acc.sales-invoices";

		private static readonly VocabConcept[] All =
		{
			// ARRIVAL. "وصل" and "وصول" do not share a stem under a light stemmer, so both are here;
			// everything else is a different verb for the same event.
			new(Arrival, new[]
			{
				"وصول", "وصل", "حضور", "حضر", "جه", "جا", "جاء", "اتى", "دخل", "استقبل", "استقبال",
				"تسجيل وصول", "سجل وصول", "سجل حضور", "اثبات حضور", "تشييك",
				"check in", "checkin", "arrive", "arrived", "arrival", "present", "here",
			}),

			// NO-SHOW. The negation matters: «لم يحضر» must outweigh the «حضر» inside it, which the
			// weighing in ArabicLexicon handles by preferring the longer phrase.
			new(NoShow, new[]
			{
				"لم يحضر", "لم تحضر", "ما حضر", "مش جاي", "ما جاش", "لم يات", "تخلف", "غاب", "غياب",
				"عدم حضور", "لم يصل", "ما وصلش",
				"no show", "noshow", "did not attend", "absent", "missed",
			}),

			// WALK-IN. Named by what makes it different: no appointment, right now.
			new(WalkIn, new[]
			{
				// «حالا» IS NOT HERE. It stems to «حال» — the same stem as «الحالات» (the emergency
				// board's question) and «الحالة» (the word for a patient), so claiming it made
				// «ايه الحالات؟» weigh as an instruction to book a walk-in. «فورا» says the same
				// thing and collides with nothing.
				"زيارة فورية", "فوري", "فورية", "فورا", "بدون موعد", "بلا موعد", "من غير موعد", "الان",
				"كشف فوري", "دخول مباشر",
				"walk in", "walkin", "walk-in", "without appointment", "no appointment", "right now",
			}),

			// TODAY'S BOARD. On a reception desk «قائمة المرضى» does not mean the register — it
			// means the people who are here now. The register stays closed (it needs a treating
			// relationship rule that does not exist yet); this names what the screen already shows.
			new(BoardToday, new[]
			{
				"قائمة المرضى", "المرضى", "مرضى اليوم", "مرضى النهاردة", "لوحة اليوم", "الطابور",
				"من ينتظر", "من في الانتظار", "مين مستني", "من موجود", "الحضور اليوم", "مواعيد اليوم",
				// A COUNT IS THE SAME QUESTION. «كم مريض ينتظر» wants the same board; the answer
				// opens with the number and the list under it is the evidence, so one concept serves
				// both and the asker never has to guess which wording the thing was taught.
				"كم مريض", "عدد المرضى", "كام مريض", "كم ينتظر", "عدد المنتظرين", "ايه الحالات",
				// THE SUPERLATIVES AND THE COLLOQUIAL, because they are what a desk says out loud.
				// «مين أطول واحد فيهم» and «هو مستني من إمتى» both failed: the first because the
				// model was left to compare two numbers (it named the wrong person twice — the page
				// now computes it), the second because «من إمتى» is Egyptian and reads to the model
				// as "from WHOM". Both are the SAME question about the SAME board, so both belong
				// to this concept and the page answers them from its own figures.
				"اطول", "أطول", "اقصر", "أقصر", "من امتى", "من إمتى", "منذ متى", "بقاله",
				"التالي", "الي بعده", "اللي بعده", "مين بعده", "اقرب", "أقرب",
				"longest", "shortest", "since when", "how long", "next",
				"patients", "patient list", "today list", "the queue", "who is waiting", "board",
				"how many patients", "how many waiting",
			}, Asks: true),

			// THE DOCTORS. «مين الدكتور الموجود دلوقتي» was refused by the first build although the
			// clinic board answers it exactly — who works today, who is in a room, who is behind.
			// Kept apart from DoctorWord, which exists only to be SUBTRACTED out of a patient's name.
			new(DoctorsToday, new[]
			{
				"الاطباء", "الأطباء", "اطباء", "الدكاترة", "دكاترة", "قائمة الاطباء", "مين الدكتور",
				"الدكتور الموجود", "مين موجود", "مين الموجود", "الطبيب المناوب", "المناوب",
				"العيادات", "العيادات الشغالة", "مين في عيادته", "مين عنده عيادة", "مين شغال",
				"doctors", "the doctors", "doctor list", "which doctors", "who is on", "on duty",
				"clinics", "clinics running", "who is in clinic",
			}, Asks: true),

			// THE PHARMACY QUEUE. Said with the same words as the desk's board — «مين مستني» —
			// which is why the PAGE decides, not the vocabulary: on the pharmacy screen those words
			// mean prescriptions, and the page registered for that screen is the one asked first.
			new(PharmacyQueue, new[]
			{
				"الروشتات", "روشتات", "روشتة", "الطابور", "طابور الصرف", "مين مستني", "من ينتظر",
				"ايه اللي مستني", "اللي مستني", "قائمة الصرف", "الصرف", "تحت الصرف",
				"prescriptions", "the queue", "waiting", "to dispense", "dispensing queue",
			}, Asks: true),

			// THE LAB BENCH. An order on a bench is said as the work, the sample or the test — three
			// different nouns for one row — and the state words («تحت التنفيذ», «تنتظر الاعتماد»)
			// are how a technician asks where it has stopped.
			new(LabQueue, new[]
			{
				"التحاليل", "تحاليل", "تحليل", "العينات", "عينات", "عينة", "الطلبات", "طلبات",
				// A RESULT IS WHAT A LABORATORY IS FOR, and the word was missing from the one
				// screen that produces them: only «نتائج حرجة» was claimed, so «ايه المتأخر في
				// النتائج» found no laboratory word at all and went to the ward, which owns
				// «متأخر» outright. The ward was the only screen claiming anything in that
				// sentence, so it answered about doses — a true sentence about the wrong subject.
				"النتائج", "نتائج", "النتيجة", "نتيجة", "results", "result",

				"المنضدة", "طابور المختبر", "قائمة العمل", "الشغل", "ايه اللي مستني", "اللي مستني",
				"مين مستني", "من ينتظر", "تحت التنفيذ", "تنتظر الاعتماد", "في الانتظار",
				// THE VERB'S PERSON PREFIX IS THE ONE PIECE OF MORPHOLOGY THE STEMMER WILL NOT DO,
				// so its spellings are listed here. «لم تعتمد» and «لم يعتمد» differ by a single
				// letter the stemmer could strip — and stripping ي/ت/ن/أ would also turn «أحمد»
				// into «حمد» and «نورة» into «ورة», on a stemmer that runs over people's NAMES.
				// Same judgement as the «س» that is deliberately never stripped: a rule that is
				// right for verbs and wrong for names does not belong in a stemmer that sees both.
				"لم تعتمد", "لم يعتمد", "غير معتمدة", "غير معتمد", "مش معتمد", "بانتظار الاعتماد",
				"كم طلب", "عدد الطلبات", "كام تحليل",
				"worklist", "work list", "orders", "the orders", "specimens", "samples", "the bench",
				"what is waiting", "pending", "awaiting verification", "not verified", "how many orders",
			}, Asks: true),

			// A CRITICAL RESULT. Kept apart from everything else on purpose: it is the one question
			// on this screen whose answer changes what somebody does in the next minute.
			new(LabCritical, new[]
			{
				"حرجة", "حرج", "نتائج حرجة", "نتيجة حرجة", "قيم حرجة", "خطيرة", "خطير", "تنبيه حرج",
				"لم يبلغ", "بلا تبليغ", "محتاجة تبليغ",
				"critical", "criticals", "critical result", "critical results", "panic value",
				"panic values", "not acknowledged", "unacknowledged",
			}, Asks: true),

			// THE MONEY STILL OWED. «الفواتير» and «فواتير» differ by the article, which the
			// stemmer takes off, so only one of the pair needs listing — but «مستحق», «متبقي»,
			// «مديونية» and «علي ايه» are four different ideas of the same number and none of them
			// reduces to another, so each is a line of its own.
			// THE DENTAL LAB. «المعمل» alone is NOT here: in Egypt it is the medical laboratory too.
			new(DentalKpis, new[]
			{
				"مؤشرات الاسنان", "مؤشرات عيادة الاسنان", "انتاج الاطباء", "انتاج الطبيب", "الطبيب الاعلى انتاجا", "اكثر طبيب انتاجا", "اعلى طبيب انتاجا",
				"غياب المرضى", "نسبة غياب المرضى", "عدم حضور المرضى", "انشغال الكراسي", "اشغال الكراسي", "استغلال الكراسي", "الكراسي مشغولة",
				"نسبة قبول الخطط", "قبول خطط العلاج", "استدعاء المرضى", "الاستدعاء الدوري",
				// dental phase 3i: by branch. «فرع» alone is every module's branch, so the phrase says the dental idea.
				"الفرع الاكثر انشغالا", "اكثر فرع انشغالا", "اي فرع اكثر انشغالا", "الفرع الاكثر غيابا", "اكثر فرع غيابا", "انشغال الفروع", "غياب الفروع", "كراسي الفرع", "كراسي فرع",
				"busiest branch", "branch utilisation", "branch utilization", "branch no-show", "chairs in branch",
				"dental indicators", "dental kpis", "top dentist", "dentist production", "no show rate", "no-show rate", "chair utilisation", "chair utilization", "case acceptance",
			}),
			new(DentalAfterCare, new[]
			{
				"تعليمات ما بعد العلاج", "تعليمات بعد العلاج", "تعليمات الجلسه", "تعليمات الرعايه", "رساله التعليمات", "ارشادات ما بعد العلاج",
				"aftercare", "after care", "care instructions", "post-op instructions", "instructions message",
			}),
			new(AccountMapping, new[]
			{
				"ربط الحسابات", "ربط الحساب", "ربط حساب", "مربوط علي", "مربوطه علي", "حساب الرقابه", "حساب رقابه", "حسابات الرقابه", "اغير الربط", "تغيير الربط",
				"حساب", "الحساب",
				"account mapping", "control account", "mapped to", "remap", "receivables account", "payables account", "retained earnings account",
			}),
			new(ChangeLog, new[]
			{
				"سجل التغييرات", "مين غير", "مين عدل", "من عدل", "من قام بالتعديل", "ايه اللي اتغير", "ما الذي تغير", "التغييرات التي حدثت", "تاريخ التعديل",
				"change log", "changelog", "who changed", "what changed", "changes this week", "audit log",
			}),
			new(DaysOutstanding, new[]
			{
				"ايام التحصيل", "ايام السداد", "متوسط ايام التحصيل", "متوسط ايام السداد", "dso", "dpo",
				"days sales outstanding", "days payables outstanding",
			}),
			new(ToothNumbering, new[]
			{
				"ترقيم الاسنان", "ترقيم السن", "ترقيم الضروس", "نظام الترقيم", "الترقيم الدولي", "الترقيم الامريكي", "ترقيم بالمر", "بالمر",
				"tooth numbering", "tooth notation", "numbering system", "fdi", "universal numbering", "palmer",
			}),
			new(Leases, new[]
			{
				"عقود الايجار", "عقد الايجار", "التزام الايجار", "التزامات الايجار", "اصل حق الاستخدام", "حق الاستخدام", "اقساط الايجار المستحقه",
				"فائده الايجار", "استهلاك حق الاستخدام", "معيار 16",
				// Live 2026-12-16: «ما المستحق هذا الشهر وما الذي رُحّل؟» ON the leases screen was answered by the hospital
				// bills (their «المستحق»). A tie keeps the screen in front of them, so the lease screen claims the same words.
				"المستحق", "مستحق", "المستحق هذا الشهر", "ما الذي رحل", "رحل", "الفائده", "الاستهلاك",
				"lease liability", "leases", "right-of-use asset", "right of use", "ifrs 16", "lease interest", "lease depreciation",
			}),
			new(BranchProfit, new[]
			{
				"ربح الفرع", "ارباح الفروع", "صافي ربح الفرع", "قائمه الدخل حسب الفرع", "اي فرع حقق", "افضل فرع", "اعلي فرع ربحا", "اضعف فرع",
				"بدون فرع", "بلا فرع", "ايراد الفرع", "مصروفات الفرع",
				"branch profit", "profit by branch", "income statement by branch", "most profitable branch", "without a branch", "branch revenue",
			}),
			new(KitchenCost, new[]
			{
				"تكلفه المطبخ", "تكاليف المطبخ", "المطبخ المركزي", "تكلفه الوجبات", "تكلفه الوجبه", "توزيع تكلفه المطبخ", "نصيب الجناح", "حصه الجناح",
				"kitchen cost", "central kitchen", "meal cost", "kitchen allocation",
			}),
			new(DrugIdentity, new[]
			{
				"الماده الفعاله", "ماده فعاله", "المواد الفعاله", "الاسم العلمي", "اسمه العلمي", "الاسم العلمي للدواء", "تركيب الدواء", "مكونات الدواء",
				"بديل الدواء", "بدائل الدواء", "بديل له", "دواء بديل", "دليل الادويه", "سجل الدواء",
				"active ingredient", "generic name", "generic of", "drug alternative", "same ingredient", "drug formulary", "formulary",
			}),
			new(ToothImages, new[]
			{
				"صور السن", "صور هذه السن", "اشعه السن", "صور الاشعه للسن", "اي صور الاشعه تظهر السن", "الاشعه التي تظهر السن",
				"images of tooth", "images of this tooth", "x-rays of tooth", "which x-rays show tooth", "tooth images",
			}),
			new(PerioStage, new[]
			{
				"مرحله التهاب دواعم السن", "مرحله التهاب اللثه", "المرحله المقترحه للثه", "درجه التهاب اللثه", "تصنيف التهاب اللثه",
				"periodontitis stage", "perio stage", "perio staging", "suggested stage",
			}),
			new(DentalNotes, new[]
			{
				"ملاحظه الزياره", "زر ملاحظه الزياره", "قالب الملاحظه", "قوالب ملاحظات الاسنان", "اي ملاحظه يفتح", "ملاحظه الحشوه", "ملاحظه علاج العصب",
				"visit note", "dental note template", "note templates", "which note does", "visit note button",
			}),
			new(OrthoPhotos, new[]
			{
				"صور المتابعه", "صور متابعه التقويم", "صور التقويم", "جلسه التصوير", "جلسات التصوير", "الصور الناقصه", "اول جلسه واخر جلسه", "صور الحاله",
				"progress photos", "ortho photos", "photo session", "photo sessions", "missing views", "first and latest session",
			}),
			new(Ceph, new[]
			{
				"الصنف الهيكلي", "التصنيف الهيكلي", "الزوايا خارج المعدل", "زوايا خارج المعدل", "زاويه anb", "تغيرت anb", "تغير anb",
				"التتبع السيفالومتري", "تتبع سيفالومتري", "تحليل سيفالومتري", "صوره الراس الجانبيه",
				"skeletal class", "cephalometric", "ceph tracing", "angles out of norm", "anb change",
			}),
			new(DentalOptions, new[]
			{
				"خيارات الخطه", "خيارات خطه العلاج", "الخيارات البديله", "خيار بديل", "علاج بديل", "ينتظر اختيار المريض", "تنتظر اختيار المريض",
				"ماذا اختار المريض", "اختار المريض", "الخيار المختار", "استبعد اختير خيار اخر",
				"plan options", "plan alternatives", "treatment alternatives", "waiting on a choice", "what did the patient choose", "option chosen",
			}),
			new(DentalTerms, new[]
			{
				"اقساط الخطه", "اقساط خطه", "اقساط خطه العلاج", "قسط الخطه", "تقسيط الخطه", "عربون الخطه", "مقدم الخطه",
				"متاخر في الاقساط", "متاخرين في الاقساط", "المتاخرين في الاقساط", "الاقساط المتاخره", "اقساط متاخره", "باقي علي الخطه", "الباقي علي الخطه",
				"plan instalments", "plan installments", "overdue instalments", "overdue installments", "behind on instalments", "plan deposit", "left on the plan",
			}),
			new(DentalRecall, new[]
			{
				"رساله الاستدعاء", "رسائل الاستدعاء", "رساله استدعاء", "رسائل استدعاء", "مستحق للاستدعاء", "مستحقين للاستدعاء", "المستحقين للاستدعاء",
				"الاستدعاء المتاخر", "استدعاء متاخر", "استدعاءات متاخره", "استدعاء المرضى", "الاستدعاء الدوري", "مستحقين الاستدعاء",
				"recall message", "recall messages", "recall sms", "due for recall", "overdue recall", "overdue recalls", "hygiene recall",
			}),
			new(DentalDiscounts, new[]
			{
				"خصم الخطة", "خصم خطة", "خصم خطة العلاج", "خصومات الخطط", "طلب خصم", "طلبات الخصم", "طلبات خصم", "خصم العلاج",
				// «كم طلب خصم ينتظر الموافقة؟» went to the waiting board on «ينتظر» (live probe 2026-12-14): the whole idea, said whole.
				"خصم ينتظر الموافقة", "طلب خصم ينتظر", "طلبات خصم تنتظر", "خصومات تنتظر الموافقة", "خصم معلق", "خصومات معلقة",
				"discounts waiting", "discount waiting for approval", "pending discounts",
				"plan discount", "plan discounts", "discount request", "discount requests",
			}),
			// THE DENTAL KITS. «طقم أسنان» is also a denture (a lab case) — the page answers only kit questions.
			new(DentalKits, new[]
			{
				"طقم", "الطقم", "اطقم", "الاطقم", "طقمها", "مستلزمات", "المستلزمات", "مستلزمات الاسنان", "مستهلكات",
				"خطط العلاج", "خطة العلاج",
				"kit", "kits", "dental kit", "consumables", "treatment plan", "treatment plans",
			}),
			new(DentalLab, new[]
			{
				"معمل الاسنان", "معامل الاسنان", "مختبر الاسنان", "حالات المعمل", "حالة المعمل", "المعامل", "للمعامل",
				"التركيبات", "معمل التركيبات", "فاتورة المعمل", "فواتير المعامل",
				"فاتورة", "الفاتورة", "فواتير", "الفواتير", "المستحق", "مستحق",
				// «الحالة LC-0006 اتفوترت؟» was claimed by the patient vocabulary («الحالة» = the patient) and
				// never reached this screen on its own screen. Tied now; the page answers only a lab case number.
				"الحالة", "حالة",
				"dental lab", "lab case", "lab cases", "labs", "lab bill", "lab invoice",
			}),
			new(BillsOpen, new[]
			{
				"الفواتير", "فاتورة", "الفاتورة", "فواتير", "الحساب", "حساب", "المستحق", "مستحق",
				"المتبقي", "متبقي", "الباقي", "مديونية", "ديون", "عليه كام", "عليه ايه", "كام عليه",
				"المبلغ", "مبلغ", "الفلوس", "التحصيل", "تحصيل", "لم تسدد", "غير مسددة",
				// «مفتوحة» AS A PHRASE, NEVER ALONE.
				//
				// The bare adjective was listed here, and «اي العيادات المفتوحة الآن؟» — which
				// clinics are open — was answered with «82 فاتورة، المستحق عليها 20726.31 KWD».
				// Measured on the live screen, with 25 rows of invoices under it. «مفتوحة» is not
				// a billing word: it is the feminine of "open" and it belongs to a clinic, a room,
				// a task, a ticket and a ward bed just as much as to a bill. Every neighbouring
				// concept already knew this — AskTasks lists «المهام المفتوحة», the kitchen lists
				// «التذاكر المفتوحة» — and this was the one place it was listed bare.
				//
				// It is the «تقرير» defect for the third time: a word that can NAME more than one
				// thing must be listed with the thing, not on its own. Nothing is lost by the
				// removal — «الفواتير» is already in this list, so «الفواتير المفتوحة» still
				// scores, and now scores higher than the adjective ever did.
				"الفواتير المفتوحة", "فواتير مفتوحة", "الفاتورة المفتوحة",
				// AND THE AMOUNT NAMED TOGETHER WITH WHO OWES IT.
				//
				// «المستحق على المرضى كام؟» was answered with the patient board — «لا أحد على لوحة
				// اليوم» — because «المرضى» is a loud word on a reception screen and «المستحق»
				// alone could not out-say it. The sentence asks for a NUMBER OF DINARS, and the
				// product knows that number: it printed it for a different question in the same
				// run. Answering it with a list of nobody is the refusal the owner calls sabotage.
				//
				// Pinned as phrases rather than by raising the bare word, because «المستحق» on its
				// own must stay able to lose to a screen that is genuinely about something else.
				"المستحق على المرضى", "المستحق على المريض", "مستحق على المرضى",
				"المستحق علي المرضى", "اجمالي المستحق", "إجمالي المستحق", "المتبقي على المرضى",
				"outstanding on patients", "owed by patients", "total outstanding",
				"bills", "bill", "invoice", "invoices", "outstanding", "balance", "due", "owes",
				"owed", "unpaid", "receivable", "account", "how much", "amount",
				"open invoices", "open bills",
			}, Asks: true),

			// PAID AND STILL OPEN — the pile that needs an action rather than a payment.
			new(BillsSettled, new[]
			{
				"مسددة", "المسددة", "مدفوعة", "المدفوعة", "سددت", "اتسددت", "تنتظر الاقفال",
				"جاهزة للاقفال", "للاقفال", "اقفال",
				"paid", "settled", "fully paid", "ready to close", "to close", "closable",
			}, Asks: true),

			// THE FREE REVISIT (sg112). Asked about one line of one bill: why the consultation costs nothing.
			new(FreeRevisit, new[]
			{
				"مجاني", "مجانية", "مجانا", "مجانًا", "ببلاش", "بدون رسوم", "الكشف مجاني", "مراجعة مجانية", "لماذا الكشف مجاني",
				"ليه الكشف ببلاش", "لم يحاسب على الكشف",
				// never a bare "free" ("free beds", "free slots" are other screens') nor "no charge" (a two-letter word is dropped, leaving "charge")
				"free revisit", "free consultation", "free visit", "why free", "why is it free", "not charged", "why is the consultation free",
			}, Asks: true),

			// THE EMERGENCY BOARD. «الحالات» and «المرضى» are the same word here as everywhere
			// else in the hospital, which is exactly why the PAGE decides what they mean: on this
			// screen they mean the department, with its severity levels and its clock.
			new(ErBoard, new[]
			{
				"الطوارئ", "طوارئ", "اللوح", "لوح الطوارئ", "الحالات", "حالات", "مين عندنا",
				"من عندنا", "مين في القسم", "من في القسم", "في القسم", "كام حالة", "عدد الحالات",
				"emergency", "the board", "ed board", "er board", "cases", "who is in",
				"in the department", "how many cases",
			}, Asks: true),

			// UNTRIAGED. A separate question with a separate urgency: a patient nobody has given a
			// level to is a patient the board cannot order, so they are invisible to its priority.
			new(ErUntriaged, new[]
			{
				"بلا فرز", "لم يفرز", "لم تفرز", "غير مفروز", "غير مفروزين", "مش مفروز",
				"ينتظر الفرز", "في انتظار الفرز", "الفرز", "فرز",
				"untriaged", "not triaged", "awaiting triage", "triage queue", "to triage",
			}, Asks: true),

			// THE DRUG ROUND. «متأخرة» is the word that matters and it is listed in the spellings
			// a ward actually uses — the stemmer folds the article and the feminine ending, so
			// «المتأخرة» and «متأخر» both arrive here without being written out.
			// THE MOTHERS' MILK (sg115). Never a bare «حليب» or "milk": the kitchen and the diet orders speak of milk too.
			new(WardMilk, new[]
			{
				"حليب الأم", "حليب الام", "حليب الأمهات", "حليب الامهات", "أكياس الحليب", "اكياس الحليب", "كيس الحليب", "كيس حليب",
				"الحليب المعتصر", "الحليب المسحوب", "حليب مسحوب",
				"breast milk", "mother's milk", "mothers' milk", "milk bag", "milk bags", "expressed milk",
			}, Asks: true),

			new(WardDoses, new[]
			{
				"الجرعات", "جرعات", "جرعة", "الادوية", "ادوية", "دواء", "متاخرة", "متاخر", "فات موعدها",
				"مستحقة", "مستحق", "الراوند", "راوند", "جدول الدواء", "اللي متاخر",
				"doses", "dose", "medication", "meds", "overdue", "due now", "drug round", "mar",
			}, Asks: true),

			// THE WARD'S TO-DO LIST — a different pile from the drug round, and dangerous to mix:
			// «مهمة متأخرة» and «جرعة متأخرة» are not the same kind of late.
			new(WardTasks, new[]
			{
				"المهام", "مهام", "مهمة", "التكليفات", "شغل التمريض", "قائمة المهام", "المهام المفتوحة", "المهام المتاخرة", "مهام متاخرة", "مهمة متاخرة", "المهام العاجلة", "overdue tasks", "late tasks",
				"tasks", "task", "to do", "todo", "nursing tasks", "open tasks",
				// The same due-day phrases as TaskMine, so the tie still leaves each screen its own sentence (see TaskMine).
				"المهام المستحقه", "مهام مستحقه", "المهام المستحقه غدا", "مهام الغد", "حاله المهام", "tasks due", "due tasks",
			}, Asks: true),

			// MY OWN LIST — see TaskMine for why the general words are shared with the ward.
			new(TaskMine, new[]
			{
				"المهام", "مهام", "مهمة", "مهامي", "مهمتي", "قائمة المهام", "المهام المفتوحة", "المهام المتاخرة", "مهام متاخرة", "مهمة متاخرة", "المهام العاجلة", "overdue tasks", "late tasks",
				"tasks", "task", "my tasks", "to do", "todo", "open tasks",
				// DUE-DAY PHRASES, two words each. «ما حالة مهامي المستحقة غدًا؟» on /Tasks was answered with HOSPITAL
				// BILLS (live 2026-12-18): «المستحقة» is the billing screen's one-word subject and outweighed «مهامي» by
				// a letter. A two-word phrase naming the tasks outweighs any one-word claim. Mirrored on WardTasks.
				"المهام المستحقه", "مهام مستحقه", "المهام المستحقه غدا", "مهام الغد", "حاله المهام", "tasks due", "due tasks",
			}, Asks: true),

			// THE TEAMS WORK IS HANDED TO. «فريق» is the word, and it is deliberately NOT «مجموعة»
			// — a group in this product is an org unit, which is a different thing a team may span.
			new(TaskTeams, new[]
			{
				"الفرق", "فرق", "الفريق", "فريق", "فرق المهام", "فريق العمل", "اعضاء الفريق",
				"teams", "team", "task teams", "work team",
			}, Asks: true),

			// WORK NOBODY HAS TAKEN. The spoken forms are what people actually say at a queue, and
			// none of them is «متأخر»: late is a different fact and has its own words elsewhere.
			new(TaskWaiting, new[]
			{
				"لم ياخذها احد", "محدش خدها", "مش متاخدة", "بدون مسؤول", "بلا مسؤول", "في الانتظار",
				"منتظرة", "معلقة على الفريق", "لم تسند", "غير مسندة", "طابور الفريق",
				"unclaimed", "nobody holding", "nobody has taken", "waiting", "unassigned", "queue",
			}, Asks: true),

			// WHO, asked as people. «مين» carries this and «كام» deliberately does not.
			new(TeamPeople, new[]
			{
				"مين", "من هم", "من في", "الاعضاء", "اعضاء", "عضو", "من موجود", "مين موجود",
				"من متاح", "مين متاح", "المتاحين", "متصل", "اونلاين",
				"who", "who is in", "members", "member", "who is online", "available", "online",
			}, Asks: true),

			// HOW THE QUEUE EMPTIES.
			//
			// THE VERB FORMS ARE HERE BECAUSE PEOPLE USE THE VERB. The first list held only the
			// noun «التوزيع» and its phrases, so «كل فريق بيوزع شغله إزاي؟» — the plainest way to
			// ask this, and the one the owner would type — matched nothing: «بيوزع» is the
			// colloquial present with its «بـ» prefix and does not stem onto «التوزيع». The
			// screen then had no claim on a question about its own column.
			new(TaskHandout, new[]
			{
				"طريقة التوزيع", "التوزيع", "توزيع العمل", "توزيع المهام", "كيف توزع", "بالتناوب",
				"الاقل حملا", "طريقة التسليم",
				"بيوزع", "يوزع", "بتوزع", "توزع", "بيوزعوا", "يوزعون", "بيسلم", "يسلم الشغل",
				"hand out", "handout", "assign mode", "distribution", "round robin", "least load",
				// the task types a team takes over are how work reaches it at all
				"انواع المهام", "نوع المهام", "يتولى", "بيستلم", "يستلم", "task types", "takes over",
			}, Asks: true),

			// WHO IS IN THE BEDS.
			new(WardPatients, new[]
			{
				"الجناح", "جناح", "العنبر", "عنبر", "الاسرة", "اسرة", "سرير", "مين في الجناح",
				"من في الجناح", "مرضى الجناح", "التنويم", "المنومين",
				"ward", "the ward", "beds", "bed", "inpatients", "who is in the ward",
			}, Asks: true),

			// THE IMAGING WORKLIST. The modality words are NOT here: a hospital configures its
			// own, so the page reads them off the rows it already holds instead of matching a
			// list that would be right until somebody adds one.
			new(RadQueue, new[]
			{
				"الاشعة", "اشعة", "الفحوص", "فحوص", "فحص", "التصوير", "تصوير", "الصور", "صور",
				"قائمة الاشعة", "طابور الاشعة", "ايه اللي مستني", "اللي مستني", "في الانتظار",
				"تنتظر التقرير", "بلا تقرير", "لم يوقع", "غير موقع",
				"radiology", "imaging", "exams", "the exams", "scans", "worklist",
				"awaiting report", "unreported", "not signed",
			}, Asks: true),

			// THE MACHINES.
			new(RadRooms, new[]
			{
				"الغرف", "غرف", "الغرفة", "الاجهزة", "اجهزة", "الجهاز", "متوقفة", "صيانة",
				"غرف الاشعة", "حالة الاجهزة",
				"rooms", "the rooms", "machines", "scanners", "maintenance", "out of service",
			}, Asks: true),

			// WHAT THE MACHINE SAID (p116b). Phrases of two words and more: each must outweigh «في القسم» and
			// «in the department», which a radiographer says of her own department.
			new(RadMachine, new[]
			{
				"حفظ الجهاز الصور", "حفظت الصور", "حفظ الصور", "حفظ صوره", "حفظت صوره", "تاكيد حفظ الصور",
				"ابلغ الجهاز", "بلاغ الجهاز", "بلاغات الجهاز", "بلاغات الاجهزة", "رد الجهاز", "ردود الاجهزة", "اسئلة الاجهزة",
				"mpps", "storage commitment", "machine reported", "machines reported", "pictures kept", "pictures are kept",
				"images kept", "machines confirm pictures kept", "machine confirm pictures kept", "answers to the machines",
				// p119a: the ultrasound machine's measurements
				"قياسات الجهاز", "قياسات الجنين", "قياسات الموجات", "قاس الجهاز", "تقارير القياسات", "تقرير القياسات",
				"machine measurements", "fetal measurements", "measurement reports", "machine measured",
			}, Asks: true),

			// THE APPOINTMENT BOOK. The DAY words are deliberately not here: they are read off the
			// sentence by AppointmentsPage.DayIn and subtracted from the name, and listing them as
			// a concept as well would mean two places to keep the same list.
			new(ApptBook, new[]
			{
				"المواعيد", "مواعيد", "الموعد", "موعد", "الحجوزات", "حجوزات", "الحجز", "حجز",
				"الجدول", "جدول", "الشبكة", "كام موعد", "مين عنده موعد", "مين محجوز", "من محجوز",
				"appointments", "appointment", "bookings", "booked", "the book", "schedule",
				"how many appointments", "who is booked",
			}, Asks: true),

			// WHERE THERE IS ROOM.
			new(ApptFree, new[]
			{
				"فاضي", "فاضية", "متاح", "متاحة", "في مكان", "في وقت", "عيادة فاضية", "مين فاضي",
				"من متاح", "اقل انشغالا", "عندهم مكان",
				"free", "available", "any room", "who is free", "least busy", "slots",
			}, Asks: true),

			// CONSULTATIONS OWED BY ME.
			new(ConsultQueue, new[]
			{
				"الاستشارات", "استشارات", "الاستشارة", "استشارة", "مطلوب مني", "عليا", "علي",
				"اللي عليا", "طلبات الاستشارة", "تخصصي", "متاخرة", "تجاوزت وقتها",
				"consultations", "consults", "consultation", "owed by me", "my specialty",
				"referrals", "overdue consultations",
			}, Asks: true),

			// CONSULTATIONS I ASKED FOR.
			new(ConsultAsked, new[]
			{
				"اللي طلبتها", "طلبتها", "طلبتهم", "اللي طلبته", "استشاراتي المطلوبة", "طلباتي",
				"انا طلبت", "اللي بعتها",
				"i asked", "i requested", "my requests", "the ones i asked for", "requested by me",
			}, Asks: true),

			// THE OPERATING LIST.
			new(TheatreList, new[]
			{
				"العمليات", "عمليات", "العملية", "عملية", "قائمة العمليات", "جدول العمليات",
				"الغرف", "غرف العمليات", "الجراحة", "جراحة", "كام عملية", "ايه العمليات",
				"theatres", "theatre", "operations", "operation", "surgery", "surgeries",
				"the list", "operating list", "how many operations",
			}, Asks: true),

			// THE SAFETY CHECKLIST.
			new(TheatreChecklist, new[]
			{
				"قائمة التحقق", "التحقق", "الشيك ليست", "ناقص", "ناقصة", "مش مكتملة", "غير مكتملة",
				"جاهزة للبدء", "تقدر تبدا", "ليه مش بادية",
				"checklist", "safety checklist", "who checklist", "incomplete", "missing",
				"ready to start", "why not started",
			}, Asks: true),

			// THE SHELF. The blood GROUPS themselves are not listed: «A+» is not a word the
			// stemmer can help with, and the page counts every group it actually holds.
			new(BloodShelf, new[]
			{
				"الرف", "رف الدم", "المخزون", "مخزون الدم", "اكياس", "الاكياس", "كام كيس",
				"الفصائل", "فصائل", "فصيلة", "ناقص دم", "تحت حد الامان", "منتهية",
				"shelf", "blood stock", "stock", "bags", "units", "how many bags",
				"groups", "blood groups", "low", "expired",
			}, Asks: true),

			// THE TRANSFUSION QUEUE.
			new(BloodRequests, new[]
			{
				"طلبات الدم", "طلب دم", "نقل الدم", "نقل دم", "التطابق", "تطابق", "كروس ماتش",
				"غير متطابقة", "مطابقة", "تنتظر التطابق",
				"transfusion", "transfusions", "blood requests", "crossmatch", "cross match",
				"incompatible", "compatible", "awaiting crossmatch",
			}, Asks: true),

			// THE DIALYSIS UNIT.
			new(DialysisBoard, new[]
			{
				"الغسيل", "غسيل", "الكلى", "كلى", "الجلسات", "جلسات", "جلسة", "وحدة الغسيل",
				"لوح الغسيل", "على الاجهزة", "كام جلسة",
				"dialysis", "the unit", "sessions", "session", "on the machines", "how many sessions",
			}, Asks: true),

			// WHO DID NOT COME.
			new(DialysisMissed, new[]
			{
				"الغياب", "غياب", "الغائبين", "مين مجاش", "من لم يحضر", "اللي مجاش", "تغيبوا",
				"فوتوا الجلسة",
				"missed", "absences", "who missed", "did not come", "no shows",
			}, Asks: true),

			// ANYTHING NEEDING A HAND. The screen's findings answer it exactly, so it is answered
			// from them rather than left to a model to notice.
			new(NeedsAttention, new[]
			{
				"في حاجة محتاجة", "حاجة محتاجة", "محتاج مني", "محتاجة مني", "في حاجة", "اعمل ايه",
				// THE WORD THE CONCEPT IS NAMED AFTER WAS NOT IN IT. Every phrasing here was a way
				// of asking WITHOUT saying "attention", so «ايه اللي محتاج انتباه» - the plainest
				// form of the question, and the one a screen's own heading uses - reached nothing.
				"محتاج انتباه", "يحتاج انتباه", "محتاج انتباهي", "محتاج تدخل", "يحتاج تدخل",
				"محتاج متابعة", "يحتاج متابعة", "needs attention", "need attention", "attention",

				"فيه مشاكل", "في مشاكل", "اي مشاكل", "حالة الشاشة", "الوضع ايه", "الوضع",
				// THE TWO-WORD FORM IS BACK; THE BARE NOUN STAYS OUT.
				// «ملخص» alone was removed below for a real reason and must stay removed: a bare
				// document noun swallowed any sentence containing it. But «ملخص الشاشة» NAMES the
				// screen, so it cannot be a report about something else — the same distinction that
				// keeps «اي شاشة» while the bare «الشاشات» is gone.
				//
				// A test had asserted this sentence all along and had been RED ever since the bare
				// noun went. Nobody noticed, which is its own small lesson about a red test.
				"ملخص الشاشة", "ملخص الصفحة", "screen summary",
				"نظرة عامة", "ايه الجديد",
				// «تقرير» AND «ملخص» WERE HERE AND ARE NOT ANY MORE, AND THAT IS THE POINT.
				// They are NOUNS FOR A DOCUMENT, not ways of asking how things stand, and listing
				// them under "needs attention" made EVERY sentence containing the word mean
				// "summarise this screen". It cost two defects the owner found himself:
				// «محتاج تقرير مبيعات» on the stock screen was answered with the stock board, and
				// «تقدر تفيدني في تصميم التقرير» on the REPORT DESIGNER was answered with the
				// warehouse inventory - thirteen expired cartons and all.
				// Somebody saying «تقرير» wants a report ABOUT something, and the something is the
				// rest of their sentence. Swallowing the whole sentence under this concept threw
				// that away. Asking how a screen stands has its own words on the line above.
				"anything i should", "anything needs", "what needs", "any problems", "status",
				"summary", "overview", "how are we doing",
			}, Asks: true),

			// THE NOUNS A SENTENCE CARRIES THAT ARE NOT A NAME. Taken OUT before the remainder is
			// searched for as a patient, which is why «سجل وصول المريض سالم» finds سالم and not
			// «المريض سالم».
			new(PatientWord, new[]
			{
				"المريض", "المريضة", "مريض", "مريضة", "الحالة", "حالة", "الاستاذ", "السيد", "السيدة",
				"patient", "case", "mr", "mrs", "ms",
			}),

			new(DoctorWord, new[]
			{
				"دكتور", "دكتورة", "د", "طبيب", "طبيبة", "الطبيب", "عيادة", "العيادة", "قسم", "القسم",
				"doctor", "dr", "clinic", "department", "with",
			}),

			// Politeness AND the particles that join a sentence together. The prepositions are here
			// because of a regression: «زيارة فورية لنورة فهد عند هلا سعيد» had the doctor's name
			// taken out correctly and then searched for a patient called «نورة فهد عند», because
			// «عند» was on the old hand-written stopword list and had no home in the book yet.
			// Anything that is never part of a person's NAME belongs in this one concept.
			new(Courtesy, new[]
			{
				"من فضلك", "لو سمحت", "رجاء", "برجاء", "ياريت", "عايز", "عاوز", "اريد", "ممكن",
				// ASKING FOR SOMEBODY'S DETAILS IS NOT PART OF THEIR NAME. «بيانات سالم» was being
				// searched for whole; the desk's score is tolerant enough that it still found him,
				// which is worse than failing — it would have found the wrong person just as readily.
				"بيانات", "بيان", "معلومات", "ملف", "تفاصيل", "اعرض", "اظهر", "ابحث", "بحث",
				"details", "data", "info", "information", "file", "show", "find", "search", "about",
				"عند", "مع", "في", "الى", "على", "من", "عن", "ثم", "بعد", "قبل", "هذا", "هذه", "ده", "دي",
				"please", "kindly", "i want", "the", "for", "of", "to", "at", "in", "on", "and", "this",
			}),

			// ---- THE STORE -------------------------------------------------------------------------
			//
			// «ناقص» AND «نقص» ARE BOTH HERE for the same reason «وصل»/«وصول» are: a light stemmer
			// does not bring them together, and a storekeeper uses whichever comes to hand.
			new(StockLow, new[]
			{
				"تحت حد الطلب", "حد الطلب", "نقطة الطلب", "تحت الحد", "تحت الحد الادنى", "الحد الادنى",
				"ناقص", "نواقص", "النواقص", "نقص", "قارب ينتهي", "قرب يخلص", "خلص", "خلصان", "منتهي من المخزن",
				"نفد", "نفذ", "مش موجود", "غير متوفر", "محتاج طلب", "محتاج شراء", "اطلب", "يعاد طلبه",
				// Fusha «النفاد» and a zero balance said outright (live 2026-12-30: «كم صنف رصيده صفر؟» was read the item count).
				"النفاد", "نفاد", "رصيده صفر", "رصيدها صفر", "رصيد صفر", "بدون رصيد", "zero stock", "zero balance", "nothing left",
				"low stock", "below reorder", "reorder point", "out of stock", "stockout", "stock out",
				"running out", "short", "shortage", "needs ordering", "to order", "replenish",
			}, Asks: true),

			// EXPIRY. «منتهي الصلاحية» and «قرب ينتهي» are the same subject at two distances, and
			// the answer separates them — one is a loss already taken, the other is one still avoidable.
			new(StockExpiry, new[]
			{
				"الصلاحية", "صلاحية", "منتهي الصلاحية", "منتهية الصلاحية", "منتهي", "منتهية",
				"قرب ينتهي", "قارب على الانتهاء", "هينتهي", "قرب تاريخ الانتهاء", "تاريخ الانتهاء",
				"تواريخ الانتهاء", "تشغيلة", "تشغيلات", "دفعة", "دفعات",
				"expiry", "expiring", "expires", "expired", "shelf life", "near expiry", "batches",
				"batch", "lot", "lots", "about to expire",
			}, Asks: true),

			// VALUE. «كام فلوس في المخزن» is the same question as «قيمة المخزون» and nobody in a
			// store says the second one.
			new(StockValue, new[]
			{
				"قيمة المخزون", "قيمة المخزن", "قيمة البضاعة", "كام فلوس في المخزن", "المخزون كام",
				"اجمالي المخزون", "راس المال المخزني", "تكلفة المخزون", "قيمة الرصيد",
				"stock value", "inventory value", "value of stock", "worth", "how much stock",
				"total inventory", "stock on hand value",
			}, Asks: true),

			// ---- ASKING HOW ---------------------------------------------------------------------------
			//
			// «ازاي» AND «إزاي» AND «ازاى» are one word with three spellings, and the folder does not
			// bring the last two together with the first on its own. «خطوات» is the formal register
			// of the same question and the one a manual uses, so somebody who has read the manual
			// asks it that way.
			//
			// DELIBERATELY NOT Asks: see the HowTo remark. A sentence that asks HOW must leave the
			// ask-versus-act weighing untouched, or it will be answered with a figure.
			new(HowTo, new[]
			{
				"ازاي", "إزاي", "ازاى", "كيف", "ازاي اعمل", "كيف اعمل", "ازاي اقدر", "كيف يمكنني",
				"خطوات", "الخطوات", "ايه الخطوات", "ما الخطوات", "طريقة", "الطريقة", "ما طريقة",
				"علمني", "وريني", "ارشدني", "من وين", "اروح فين",
				// «من اين ابدا» AND «ابدا منين» ARE GONE, for the same reason «الشاشات» went.
				//
				// A how-word is STRIPPED from the sentence before the acts are weighed, because
				// "how" says nothing about which act is meant. But every word of every how-form
				// becomes a how-word, so these two donated the stem «ابدا» — which is also this
				// product's own verb for starting things. «ازاي ابدا عملية» and «ازاي ابدا تصوير
				// اشعة» therefore had their only distinguishing verb deleted before matching, and
				// both came back "the product does not do that" while theatre.start and rad.start
				// sat there with «بدء عملية» and «بدء تصوير» in their titles.
				//
				// Nothing is lost: «ازاي», «كيف», «خطوات», «الطريقة» and «من وين» all carry the
				// same question, and none of them is a verb this product performs.
				"اي شاشة", "ايه الشاشة", "المسار", "مساره",
				// «انهي شاشة» IS GONE — the third time this list has eaten a verb the product owns.
				//
				// It means "which screen" in colloquial Egyptian, and it stems to «انه», which is
				// also «أنهِ» — finish. Being a how-word, «انه» was stripped from every sentence
				// before the acts were weighed, so «ازاي انهي الفاتورة» and «ازاي انهي العملية»
				// lost their only distinguishing verb and came back with nothing, while the acts
				// that close a bill and finish an operation sat there declared.
				//
				// Measured, not guessed: SaidOrAsked("ازاي انهي الفاتورة") = {ازا, انه, فاتور},
				// of which BOTH «ازا» and «انه» are how-words — leaving one word against a floor
				// of two, so it could not match anything whatever it was asked about.
				//
				// Same cure as «ابدا» and «الشاشات» above, for the same reason: «اي شاشة» and
				// «ايه الشاشة» already carry this exact question and neither is a verb.
				// «الشاشات» IS NOT HERE ANY MORE. It is one word away from «شاش» — surgical gauze,
				// a real item in this warehouse — and the light stemmer brings the two close enough
				// that «حوّل 2 من شاش معقم من المخزن الرئيسي الى فرع 2» was read as a question about
				// HOW, and the assistant explained the procedure instead of doing the transfer.
				// Proved by substitution: the identical sentence with any other item planned fine.
				// The two-word forms above («اي شاشة», «ايه الشاشة») carry the same meaning and
				// cannot collide with a product name, which is why they stay and the bare one goes.

				"how do i", "how to", "how can i", "what are the steps", "steps", "show me how",
				"walk me through", "where do i", "which screen", "which screens", "guide me",
			}),

			// ---- SELLING -----------------------------------------------------------------------------
			new(SellOpen, new[]
			{
				"امر بيع", "اوامر البيع", "اوامر بيع", "طلبات العملاء", "طلب عميل", "اوردرات",
				"مبيعات", "المبيعات", "لسه ماتشحنش", "لم يشحن", "لم تشحن", "تحت التجهيز",
				"جاهز للشحن", "عملاء", "العملاء", "العميل",
				"sales order", "sales orders", "so", "customer order", "customer orders",
				"not shipped", "unshipped", "to ship", "open sales", "customer", "customers",
			}, Asks: true),

			// LATE TO A CUSTOMER. «متأخر» alone belongs to half the product, so this concept also
			// carries the forms that can only be about a promise to a buyer.
			new(SellLate, new[]
			{
				"تاخر الشحن", "تاخرت الشحنة", "فات موعد الشحن", "موعد الشحن", "تاخير للعميل",
				"وعدنا العميل", "تجاوزنا الموعد", "لم نسلم", "ماسلمناش", "متاخر عن التسليم للعميل",
				"late shipment", "late delivery to customer", "overdue shipment", "promised date",
				"behind on orders", "customer waiting",
			}, Asks: true),

			// OUT OF THE DOOR, NEVER BILLED.
			new(SellUnbilled, new[]
			{
				"سلمنا ومافيش فاتورة", "خرجت بلا فاتورة", "تسليم بلا فاتورة", "لم نفوتر",
				"مش متفوتر للعميل", "فواتير لم تصدر", "بضاعة خرجت بلا فاتورة", "اذون صرف بلا فاتورة",
				"delivered not invoiced", "shipped not billed", "unbilled", "not billed",
				"no sales invoice", "awaiting billing", "uninvoiced deliveries",
			}, Asks: true),

			// ---- BUYING ------------------------------------------------------------------------------
			new(PurchOpen, new[]
			{
				"امر شراء", "اوامر الشراء", "اوامر شراء", "طلبيات", "الطلبيات", "طلبية", "مشتريات",
				// EGYPTIAN DROPS THE FEMININE ت AS OFTEN AS IT KEEPS IT. «لسه ماوصلتش» was listed and
				// «لسه ماوصلش» was not, so the plainest way of asking the question reached nothing.
				// Listing one spelling of a colloquial negation and not the other is listing neither.
				"المشتريات", "لسه ماوصلتش", "لسه ماوصلش", "ماوصلش", "لم تصل",
				"تحت التوريد", "في الطريق", "منتظر التوريد",
				"عند المورد", "مع المورد", "موردين", "المورد", "الموردين",
				"purchase order", "purchase orders", "po", "pos", "on order", "ordered",
				"not arrived", "incoming", "open orders", "supplier", "suppliers", "vendor", "vendors",
			}, Asks: true),

			// LATE. «متأخر» is the ward's word too, which is exactly why this concept also carries
			// the ones that can only mean a supplier - «تأخر التوريد», «فات موعد التسليم».
			new(PurchLate, new[]
			{
				"تاخر التوريد", "تاخرت الطلبية", "فات موعد التسليم", "موعد التسليم", "تاخير الموردين",
				"متاخر عن الموعد", "تجاوز الموعد", "لم يسلم", "ماسلمش", "متاخرة عن التسليم",
				"late delivery", "overdue delivery", "past due", "late supplier", "late orders",
				"delivery date passed", "behind schedule",
			}, Asks: true),

			// RECEIVED, NOT INVOICED. The words people actually use for it, not the accounting term.
			new(PurchUninvoiced, new[]
			{
				"استلمنا ومافيش فاتورة", "بدون فاتورة", "بلا فاتورة", "لم تفوتر", "مش متفوتر",
				"محتاج فاتورة", "فواتير ناقصة", "استلام بلا فاتورة", "بضاعة بلا فاتورة",
				"received not invoiced", "not invoiced", "no invoice", "grni", "uninvoiced",
				"awaiting invoice", "missing invoice",
			}, Asks: true),

			// WAITING ON A DECISION.
			new(StockPending, new[]
			{
				"تنتظر الاعتماد", "في انتظار الموافقة", "تحت الموافقة", "معلق", "معلقة", "المعلقات",
				"طلبات الاعتماد", "تحتاج موافقة", "لم تعتمد", "موافقات", "الموافقات",
				"pending approval", "awaiting approval", "needs approval", "approvals", "pending",
				"not approved", "waiting on",
			}, Asks: true),

			// ---- THE RESTAURANT ----------------------------------------------------------------------
			//
			// The ROUTER shows the model only the FIRST FOUR forms of a concept as the screen's
			// description, so the most DISTINCT phrasings lead here: a run of near-spellings of one
			// word would describe the screen four times over and teach the model nothing.

			// MENU ENGINEERING. «مبيعا» carries the «مبيع» stem the sales-order concept owns, and when
			// it led the description the router read the screen as selling and handed the question over.
			// MEASURED: the fix is to keep «مبيعا» OUT of the first four forms (which are all the router
			// shows the model as the screen's description) and lead on PROFITABILITY and the drop/keep
			// decision instead — words selling does not share. The sales phrasings stay further down so
			// the deterministic matcher still reaches them; they just no longer describe the screen.
			new(MenuMix, new[]
			{
				"تحليل الاصناف", "هندسة القائمة", "الاصناف الاكثر ربحية", "اي طبق اوقفه",
				"افضل الاصناف", "الاصناف الضعيفة", "اقل الاصناف طلبا", "اي صنف اشيله",
				"الاصناف المربحة", "اكثر ربحا", "الاكثر مبيعا", "اكثر صنف مبيعا", "خليط المبيعات",
				"menu engineering", "item mix", "profitable items", "which dish to drop",
				"worst sellers", "top items", "best sellers", "sales mix",
			}, Asks: true),

			// THE KITCHEN PASS / KDS. «متأخر» belongs to half the product, so the forms that lead are
			// the ones that can only mean the kitchen line.
			new(KitchenPass, new[]
			{
				"شاشة المطبخ", "المطبخ", "الطلبات الجاهزة", "التذاكر المتاخرة",
				"جاهز للتقديم", "ايه المتاخر في المطبخ", "التذاكر المفتوحة", "محطات المطبخ",
				"بانتظار الاطلاق", "الممر",
				"kitchen display", "the pass", "ready to serve", "late tickets",
				"open tickets", "kds", "what is late in the kitchen",
			}, Asks: true),

			// FOOD SAFETY / HACCP. Its own words, so a real stock-expiry question is never pulled onto
			// this board — the mistake the borrowed StockExpiry subject used to make.
			new(FoodSafety, new[]
			{
				"سلامة الغذاء", "حرارة الثلاجات", "فحوص السلامة", "هاسب",
				"درجة حرارة الثلاجة", "فحوص النظافة", "الثلاجات", "سجل النظافة",
				"فحوص لم تسجل اليوم",
				"food safety", "haccp", "fridge temperature", "hygiene checks",
				"temperature log", "safety checks",
			}, Asks: true),

			// AUTO-REPLENISHMENT. The scheduled night buyer — its own subject, not "low stock" (which
			// is the inventory board's) and not "approvals".
			new(AutoReplenish, new[]
			{
				"التعبئة التلقائية", "الطلب التلقائي", "المشتري الليلي", "الشراء التلقائي",
				"هل التعبئة شغالة", "اوامر الشراء التلقائية", "التعبئة مفعلة", "الجدولة",
				"auto replenishment", "auto replenish", "scheduled ordering", "automatic purchase orders",
				"is auto replenish on", "nightly buyer",
			}, Asks: true),

			// SALES REPS. The field force as one subject: visits, targets, cash with the reps, vans.
			new(SalesReps, new[]
			{
				"المندوبين", "المندوبون", "مندوب المبيعات", "مندوبي المبيعات", "أداء المندوبين", "زيارات المندوبين",
				"أهداف المندوبين", "نقدية المندوبين", "نقدية مع المندوبين", "سيارات المندوبين", "مخزون السيارات",
				"sales reps", "sales rep", "rep performance", "rep visits", "rep targets", "cash with reps", "rep vans", "van stock",
			}, Asks: true),
			new(HrEmployees, new[]
			{
				"الموظفين", "الموظفون", "عدد الموظفين", "الموظفين النشطين", "غياب الموظفين", "حضور الموظفين", "الموظفين الغايبين",
				"employees", "headcount", "staff count", "staff attendance", "absent employees",
			}, Asks: true),
			new(HrPayroll, new[]
			{
				"الرواتب", "المرتبات", "كشف الرواتب", "مسير الرواتب", "قسائم الرواتب", "صافي الرواتب",
				"payroll", "salaries", "payslips", "net pay",
			}, Asks: true),
			new(SalesInvoices, new[]
			{
				"فواتير المبيعات", "فاتورة مبيعات", "فواتير البيع", "فاتورة بيع", "فواتير العملاء",
				"sales invoices", "sales invoice", "customer invoices",
			}, Asks: true),
		};

		private static readonly Dictionary<string, VocabConcept> ByKey =
			All.ToDictionary(c => c.Key, System.StringComparer.OrdinalIgnoreCase);

		/// Every phrasing of a concept. An unknown key returns nothing rather than throwing: a
		/// concept that is not in the book must make an act unreachable, never make the app fall over.
		/// <summary>Every concept in the book, for anything that must reason about the book itself.</summary>
		/// <remarks>
		/// Exposed for one reason: a test cannot check that no act claims a question's word without
		/// being able to see which concepts are questions. Nothing in the product reads this.
		/// </remarks>
		public static IReadOnlyList<VocabConcept> Concepts => All;

		/// <summary>How strongly this sentence reads as a QUESTION — the best Asks phrase in it.</summary>
		/// <remarks>
		/// Weighed exactly as an act's keywords are, so the two numbers are comparable and the
		/// caller can simply ask which says more. Only Asks concepts count: the vocabularies that
		/// exist to be SAID to the system are an act's own and must not compete with it.
		/// </remarks>
		public static int AskWeight(System.Collections.Generic.HashSet<string> said)
		{
			int best = 0;
			foreach (var c in All)
			{
				if (!c.Asks) continue;
				foreach (var f in c.Forms)
					best = System.Math.Max(best, ArabicLexicon.Weigh(said, f));
			}
			return best;
		}

		/// <summary>Which words of this sentence are words people ASK with.</summary>
		/// <remarks>
		/// WHY A WEIGHT WAS NOT ENOUGH, measured rather than reasoned.
		///
		///   «كم عدد العمليات اللي خلصت؟»  →  said {كم, عدد, عمل, الل, خلص}, ask 5, act 10
		///   «خلصت العملية»                →  said {خلص, عمل},               ask 5, act 10
		///
		/// A question about how many operations finished, and an instruction to finish one, produce
		/// the SAME two numbers. The matcher had nothing to tell them apart with, and chose the act:
		/// a count was answered by planning to close a surgical case.
		///
		/// The reason is structural, not a missing word. An act's strength is concentrated in one
		/// long phrase; a question's is spread across several short ones — «كم», «عدد», «ايه»,
		/// «مين». AskWeight takes the BEST single phrase, so everything the question says after its
		/// loudest word is discarded, and two asking words weigh no more than one.
		///
		/// So the comparison stops being about size. The words are named instead of counted: a
		/// sentence that asks with a word the act does not itself use is a question, however loudly
		/// the act matches the rest of it. «خلصت العملية» asks with «عمل» — which is the act's own
		/// word — and stays an instruction.
		/// </remarks>
		/// <summary>The words people ASK WITH — not the things they ask about.</summary>
		/// <remarks>
		/// THIS IS DELIBERATELY NOT "EVERY WORD IN AN ASKS CONCEPT", and the first version was,
		/// which is how the distinction got measured. An Asks concept is a SUBJECT somebody can ask
		/// about, so its forms are full of ordinary domain nouns — «الروشتات», «الصرف», «المريض»,
		/// «الطابور». Disqualifying an instruction because it contains one of those took the golden
		/// suite from 45 right to 15: «اصرف الروشتة للمريض» is an instruction made entirely of words
		/// the pharmacy queue also asks about.
		///
		/// An interrogative is different in kind. «كم», «مين», «ايه», «فين», «ليه» do not name
		/// anything — they exist only to turn a sentence into a question, and no act is instructed
		/// with them. That is why this list is short, written out, and nothing else counts.
		/// </remarks>
		private static readonly string[] Interrogatives =
		{
			// Arabic — Fusha, Egyptian and Gulf, because all three are typed at these desks.
			//
			// «من» AND «ما» ARE NOT HERE, THOUGH BOTH ASK. Each is also an ordinary preposition or
			// negative — «استلم فلوس من المريض», «استلم العينة من الاستقبال», «ناد التالي من
			// فضلك» are all instructions, and listing «من هو» put the bare «من» in this set and
			// refused every one of them. «مين» and «ايه» carry the colloquial half without the
			// ambiguity, and that is the half people actually type.
			//
			// «قائمة», «اعرض», «وريني» ARE NOT HERE EITHER. They ask for something to be shown, but
			// they are ordinary words inside instructions too — «خليه عاجل في قائمة الاشعة» is an
			// instruction that merely mentions a list.
			"كم", "كام", "جم", "عدد", "مين", "ايه", "إيه", "ماذا",
			"فين", "اين", "أين", "وين", "ليه", "لماذا", "ليش", "امتى", "إمتى", "متى",
			"ازاي", "إزاي", "كيف", "شلون", "شنو", "وش", "هل",
			// English.
			"how", "how many", "how much", "what", "which", "who", "where", "when", "why",
		};

		/// <summary>Which interrogatives this sentence actually uses.</summary>
		/// <remarks>
		/// WHY A WEIGHT WAS NOT ENOUGH, measured rather than reasoned.
		///
		///   «كم عدد العمليات اللي خلصت؟»  →  said {كم, عدد, عمل, الل, خلص}, ask 5, act 10
		///   «خلصت العملية»                →  said {خلص, عمل},               ask 5, act 10
		///
		/// A question about how many operations finished, and an instruction to finish one, produce
		/// the SAME two numbers. The matcher had nothing to tell them apart with and chose the act:
		/// a count was answered by planning to close a surgical case.
		///
		/// The reason is structural, not a missing word. An act's strength is concentrated in one
		/// long phrase; a question's is spread across several short ones. AskWeight keeps only the
		/// loudest, so everything the question says after its first interrogative is discarded, and
		/// two question words weigh no more than one.
		///
		/// So the comparison stops being about size. An interrogative is NAMED, and an act that does
		/// not itself say that word is not what the sentence is asking for.
		/// </remarks>
		public static HashSet<string> AskingStems(System.Collections.Generic.HashSet<string> said)
		{
			var asking = new HashSet<string>(System.StringComparer.Ordinal);
			if (said == null || said.Count == 0) return asking;
			foreach (var f in Interrogatives)
				foreach (var s in ArabicLexicon.Stems(f))
					if (said.Contains(s)) asking.Add(s);
			return asking;
		}

		public static IReadOnlyList<string> Of(string key) =>
			ByKey.TryGetValue(key, out var c) ? c.Forms : System.Array.Empty<string>();

		/// Every phrasing of several concepts at once — what an action hands the matcher.
		public static IReadOnlyList<string> Of(params string[] keys) =>
			keys.SelectMany(Of).Distinct(System.StringComparer.Ordinal).ToList();

		/// <summary>The STEMS of every word that is never part of a person's name.</summary>
		/// <remarks>
		/// This is the subtraction list. It is built from the vocabulary rather than written out a
		/// second time beside it, because two lists of the same words drift and the drift shows up
		/// as a patient called «المريض سالم».
		/// </remarks>
		/// <remarks>
		/// NAME-SAFE STEMS, NOT ORDINARY ONES — and the caller must stem the typed word the same
		/// way or nothing matches at all. «بيان» and «ليان» both reduce to «يان» under the ordinary
		/// stem, so a child's first name was subtracted from her own question as a filler word.
		/// See ArabicLexicon.NameSafeStem for why the article comes off and «ب» does not.
		/// </remarks>
		public static HashSet<string> NotANameStems(params string[] extraConcepts)
		{
			var set = new HashSet<string>(
				Of(new[] { PatientWord, DoctorWord, Courtesy }.Concat(extraConcepts).ToArray())
					.SelectMany(ArabicLexicon.NameSafeStems),
				System.StringComparer.Ordinal);

			foreach (var w in OpensAnInstruction)
				foreach (var st in ArabicLexicon.NameSafeStems(w)) set.Add(st);

			return set;
		}

		/// <summary>The verbs an instruction opens with. Never a concept, and never part of a name.</summary>
		/// <remarks>
		/// WHY IT IS NOT A CONCEPT IN <see cref="All"/>. Everything in there is weighed as evidence
		/// that a sentence is a QUESTION. These are the opposite — they are what an instruction
		/// starts with — so putting them in the Ask vocabulary would make every order look like an
		/// enquiry. They exist only for subtracting a sentence down to the name inside it.
		///
		/// WHAT IT COST. An act subtracts ITS OWN keywords before reading the rest as a name, and
		/// «سجل» belongs to the ARRIVAL vocabulary, not the no-show one. So «سجل عدم حضور خالد»
		/// reached the right act — the negation rule saw to that — and then searched the register
		/// for a patient called «سجل خالد». Seen in a screenshot of the live panel on :7212, not
		/// in a test.
		///
		/// Each of these is a verb or a verbal noun. None of them is an Arabic given name, which is
		/// the only thing that could make subtracting one dangerous — «حافظ» is a name and «حفظ» is
		/// not, and they do not share a name-safe stem.
		/// </remarks>
		private static readonly string[] OpensAnInstruction =
		{
			"سجل", "تسجيل", "سجلت", "سجلنا", "قيد",
			"اعمل", "عمل", "اعملي", "سوي",
			"افتح", "فتح", "انشئ", "انشاء",
			"احفظ", "حفظ", "اضف", "اضافة", "ضيف", "دون",
			"record", "register", "create", "open", "save", "add", "make", "log",
		};
	}
}
