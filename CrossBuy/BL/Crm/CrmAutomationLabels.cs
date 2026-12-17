namespace CrossBuy.BL.CrmIdentity
{
	/// CRM C10 — the words the automation screens use for the engine's keys, in Fusha Arabic and English. One table for
	/// the rules list, the editor and the run log, so a trigger is never called two different things.
	public static class CrmAutomationLabels
	{
		static string P(bool ar, string a, string e) => ar ? a : e;

		public static string Trigger(string t, bool ar) => t switch
		{
			"LeadCreated" => P(ar, "إضافة عميل محتمل", "Lead created"),
			"LeadStatusChanged" => P(ar, "تغيّر حالة عميل محتمل", "Lead status changed"),
			"LeadReplied" => P(ar, "ردّ عميل محتمل على رسالة", "Lead replied"),
			"LeadNotContacted" => P(ar, "عميل محتمل لم يُتواصل معه", "Lead not contacted"),
			"OpportunityStageChanged" => P(ar, "انتقال صفقة إلى مرحلة", "Deal stage changed"),
			"DealIdle" => P(ar, "صفقة بلا نشاط", "Deal idle"),
			"TicketCreated" => P(ar, "فتح تذكرة دعم", "Ticket opened"),
			"TicketReplied" => P(ar, "ردّ العميل على تذكرة", "Customer replied on a ticket"),
			_ => t,
		};

		public static string Entity(string e, bool ar) => e switch
		{
			"Lead" => P(ar, "عميل محتمل", "Lead"), "Opportunity" => P(ar, "صفقة", "Deal"), "Ticket" => P(ar, "تذكرة", "Ticket"), _ => e,
		};

		public static string Field(string f, bool ar) => f switch
		{
			"Status" => P(ar, "الحالة", "Status"), "Source" => P(ar, "المصدر", "Source"), "Segment" => P(ar, "الشريحة", "Segment"),
			"EstimatedValue" => P(ar, "القيمة التقديرية", "Estimated value"), "Score" => P(ar, "التقييم", "Score"), "Owner" => P(ar, "المسؤول", "Owner"),
			"Stage" => P(ar, "المرحلة", "Stage"), "Amount" => P(ar, "المبلغ", "Amount"), "Probability" => P(ar, "احتمال الفوز ٪", "Win probability %"),
			"Priority" => P(ar, "الأولوية", "Priority"), "Category" => P(ar, "التصنيف", "Category"), "Channel" => P(ar, "القناة", "Channel"),
			_ => f,
		};

		public static string Op(string o, bool ar) => o switch
		{
			"eq" => P(ar, "يساوي", "is"), "ne" => P(ar, "لا يساوي", "is not"), "gt" => P(ar, "أكبر من", "greater than"),
			"gte" => P(ar, "لا يقل عن", "at least"), "lt" => P(ar, "أقل من", "less than"), "lte" => P(ar, "لا يزيد على", "at most"),
			"contains" => P(ar, "يحتوي", "contains"), "empty" => P(ar, "فارغ", "is empty"), "notempty" => P(ar, "غير فارغ", "is not empty"),
			_ => o,
		};

		public static string Value(string v, bool ar) => v switch
		{
			"New" => P(ar, "جديد", "New"), "Contacted" => P(ar, "تم التواصل", "Contacted"), "Qualified" => P(ar, "مؤهَّل", "Qualified"),
			"Converted" => P(ar, "تحوّل إلى حساب", "Converted"), "Lost" => P(ar, "خاسر", "Lost"),
			"Prospecting" => P(ar, "استكشاف", "Prospecting"), "Qualification" => P(ar, "تأهيل", "Qualification"), "Proposal" => P(ar, "عرض", "Proposal"),
			"Negotiation" => P(ar, "تفاوض", "Negotiation"), "Won" => P(ar, "مكسوبة", "Won"),
			"Low" => P(ar, "منخفضة", "Low"), "Normal" => P(ar, "عادية", "Normal"), "High" => P(ar, "عالية", "High"), "Urgent" => P(ar, "عاجلة", "Urgent"),
			"Open" => P(ar, "قيد المعالجة", "Open"), "Pending" => P(ar, "بانتظار العميل", "Pending"), "Resolved" => P(ar, "تم الحل", "Resolved"), "Closed" => P(ar, "مغلقة", "Closed"),
			_ => v,
		};

		public static string Kind(string k, bool ar) => k switch
		{
			"Task" => P(ar, "إنشاء مهمة", "Create a task"), "Notify" => P(ar, "إرسال إشعار", "Send a notification"),
			"SetField" => P(ar, "تحديث حقل", "Update a field"), "AddTag" => P(ar, "إضافة وسم", "Add a tag"),
			"StartSequence" => P(ar, "بدء تسلسل رسائل (يحترم الموافقة)", "Start a message sequence (respects consent)"),
			_ => k,
		};

		public static string Result(string r, bool ar) => r switch
		{
			"Done" => P(ar, "نُفّذت", "Done"), "Partial" => P(ar, "نُفّذت جزئياً", "Partly done"), "Refused" => P(ar, "رُفضت", "Refused"),
			"Failed" => P(ar, "تعذّرت", "Failed"), "Stopped" => P(ar, "أوقفها حارس التكرار", "Stopped by the loop guard"),
			_ => r,
		};

		/// The rule a save broke, said in a sentence. Keys come from CrmAutomationLogic and CrmAutomationService.
		public static string Error(string key, bool ar) => key switch
		{
			"Rule name is required" => P(ar, "اكتب اسم القاعدة.", "Write the rule's name."),
			"auto:trigger" => P(ar, "اختر المشغِّل.", "Choose the trigger."),
			"auto:owner" => P(ar, "لا يمكن حفظ القاعدة لأن حسابك غير مرتبط بموظف؛ فالقاعدة تعمل بصلاحيات من يحفظها.", "The rule cannot be saved: your account has no employee record, and a rule runs with the rights of whoever saves it."),
			"auto:after" => P(ar, "حدّد المدة بين 1 و720.", "Set the span between 1 and 720."),
			"auto:too-many-conditions" => P(ar, "ستة شروط على الأكثر.", "Six conditions at most."),
			"auto:no-action" => P(ar, "أضف إجراءً واحداً على الأقل.", "Add at least one action."),
			"auto:too-many-actions" => P(ar, "خمسة إجراءات على الأكثر.", "Five actions at most."),
			"cond:field" => P(ar, "اختر حقلاً من حقول هذا السجل.", "Choose a field of this record."),
			"cond:op" or "cond:op-numeric" or "cond:op-text" => P(ar, "هذه المقارنة لا تناسب هذا الحقل.", "This comparison does not fit the field."),
			"cond:value" => P(ar, "اكتب القيمة.", "Write the value."),
			"cond:value-number" => P(ar, "القيمة يجب أن تكون رقماً.", "The value must be a number."),
			"cond:value-choice" => P(ar, "اختر قيمة من القائمة.", "Choose a value from the list."),
			"act:subject" => P(ar, "اكتب عنوان المهمة.", "Write the task's subject."),
			"act:days" => P(ar, "موعد المهمة بين 0 و365 يوماً.", "The task is due within 0 to 365 days."),
			"act:to" => P(ar, "اختر مستلم الإشعار.", "Choose who is notified."),
			"act:title" => P(ar, "اكتب عنوان الإشعار.", "Write the notification's title."),
			"act:field" => P(ar, "هذا الحقل لا تغيّره الأتمتة.", "Automation does not change this field."),
			"act:value" or "act:value-choice" => P(ar, "اختر القيمة الجديدة.", "Choose the new value."),
			"act:value-percent" => P(ar, "النسبة بين 0 و100.", "A percentage between 0 and 100."),
			"act:value-long" => P(ar, "القيمة أطول من 60 حرفاً.", "The value is longer than 60 characters."),
			"act:tag" => P(ar, "اختر الوسم.", "Choose the tag."),
			"act:sequence" => P(ar, "اختر تسلسلاً نشطاً للعملاء المحتملين.", "Choose an active lead sequence."),
			"act:sequence-lead" => P(ar, "التسلسلات تبدأ على العملاء المحتملين فقط.", "Sequences start on leads only."),
			_ => P(ar, "تعذّر حفظ القاعدة.", "The rule could not be saved."),
		};

		/// One line of a run's detail ("2:Notify=refused:read") in words.
		public static string Note(string note, bool ar)
		{
			var eq = note.IndexOf('=');
			var head = eq > 0 ? note[..eq] : note; var tail = eq > 0 ? note[(eq + 1)..] : "";
			var colon = head.IndexOf(':');
			var what = colon > 0 ? Kind(head[(colon + 1)..], ar) : head;
			string why = tail switch
			{
				"refused:edit" => P(ar, "صاحب القاعدة لا يملك صلاحية التعديل على هذا السجل", "the rule's owner may not edit this record"),
				"refused:read" => P(ar, "صاحب القاعدة لا يملك صلاحية الاطلاع على هذا السجل", "the rule's owner may not see this record"),
				"no-recipient" => P(ar, "لا يوجد مسؤول عن السجل", "the record has no owner"),
				"unchanged" => P(ar, "القيمة كما هي", "already that value"),
				"converted" => P(ar, "تحوّل العميل المحتمل إلى حساب", "the lead was converted"),
				"closed" => P(ar, "الصفقة مغلقة", "the deal is closed"),
				"gone" => P(ar, "السجل لم يعد موجوداً", "the record is gone"),
				"not-enrolled" => P(ar, "لم يُسجَّل في التسلسل (مسجَّل من قبل أو خارج نطاق صاحب القاعدة)", "not enrolled (already in it, or outside the owner's scope)"),
				_ when tail.StartsWith("error:") => P(ar, "خطأ: ", "error: ") + tail[6..],
				_ when tail.StartsWith("act:") || tail.StartsWith("cond:") => Error(tail, ar),
				_ => tail,
			};
			return what + (why.Length > 0 ? " — " + why : "");
		}

		public static string Stop(string? detail, bool ar) => detail switch
		{
			"loop-guard:depth" => P(ar, "سلسلة قواعد يشغّل بعضها بعضاً تجاوزت ثلاث خطوات", "a chain of rules triggering rules went past three steps"),
			"loop-guard:repeat" => P(ar, "القاعدة نفسها على السجل نفسه مرتين في السلسلة ذاتها", "the same rule on the same record twice in one chain"),
			"loop-guard:storm" => P(ar, "خمس مرات على السجل نفسه خلال ساعة", "five runs on the same record within an hour"),
			"no-owner" => P(ar, "القاعدة بلا صاحب — افتحها واحفظها لتعمل بصلاحياتك", "the rule has no owner — open and save it to run it with your rights"),
			"owner-gone" => P(ar, "صاحب القاعدة لم يعد موظفاً في هذه الشركة", "the rule's owner is no longer an employee of this company"),
			_ => detail ?? "",
		};
	}
}
