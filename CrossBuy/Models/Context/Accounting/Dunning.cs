using System.ComponentModel.DataAnnotations.Schema;

namespace CrossBuy.Models.Context.Accounting
{
	// ACCOUNTING PHASE 1 (item 14): payment reminders by aging stage (accounting_phase1_dunning.sql).
	public static class DunningChannels
	{
		public const string Email = "Email";
		public const string Sms = "Sms";
	}

	public static class DunningStatuses
	{
		/// The email is in the company outbox (the dispatcher sends it), or the text waits for an SMS provider.
		public const string Queued = "Queued";
		public const string Sent = "Sent";
		public const string Failed = "Failed";
	}

	public static class DunningModes
	{
		/// A person ticked and sent it: SentBy names them.
		public const string Manual = "Manual";
		/// The daily run sent it because the company turned automatic reminders on: SentBy is empty by design.
		public const string Auto = "Auto";
	}

	/// One reminder stage: a customer whose oldest unpaid invoice is this many days past its due date gets this letter.
	/// The texts carry placeholders ({customer}, {total}, {invoices}...) filled when the reminder is written.
	public class DunningLevel
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		public int Seq { get; set; }
		public string Name { get; set; } = "";
		public string? NameEn { get; set; }
		public int DaysOverdue { get; set; }
		/// 0 = once per stage; otherwise the stage is sent again after this many days while the customer stays in it.
		public int RepeatDays { get; set; }
		public bool SendEmail { get; set; } = true;
		public bool SendSms { get; set; }
		public string SubjectAr { get; set; } = "";
		public string? SubjectEn { get; set; }
		public string BodyAr { get; set; } = "";
		public string? BodyEn { get; set; }
		public string? SmsAr { get; set; }
		public string? SmsEn { get; set; }
		public bool IsActive { get; set; } = true;
		public int UpdatedBy { get; set; }
		public DateTime UpdatedAt { get; set; }
	}

	/// One reminder written to one customer on one channel: what it said, to whom, and what became of it.
	public class DunningLetter
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		public int CustomerId { get; set; }
		public int LevelId { get; set; }
		public int Seq { get; set; }
		public string Channel { get; set; } = DunningChannels.Email;
		public string Recipient { get; set; } = "";
		public string? Subject { get; set; }
		public string Body { get; set; } = "";
		public decimal OverdueTotal { get; set; }
		public int OldestDays { get; set; }
		public int InvoiceCount { get; set; }
		public string Status { get; set; } = DunningStatuses.Queued;
		public string? Error { get; set; }
		/// The email's row in the company outbox (CommMessages), whose own status says whether it left.
		public int? CommMessageId { get; set; }
		public string Mode { get; set; } = DunningModes.Manual;
		public int? SentBy { get; set; }
		public DateTime CreatedAt { get; set; }
		public DateTime? SentAt { get; set; }
	}

	/// A company's reminder settings: one row per company.
	public class DunningSetting
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		/// Off until a person turns it on: the daily run then sends what is due without anyone ticking it.
		public bool AutoSend { get; set; }
		/// "ar", "en" or "both" (Arabic first, then English, in one letter).
		public string Language { get; set; } = "both";
		/// A customer whose overdue total is below this is not chased.
		public decimal MinAmount { get; set; }
		public int UpdatedBy { get; set; }
		public DateTime UpdatedAt { get; set; }
	}

	/// No reminder to this customer while the hold lasts (a dispute, an agreed plan). Until empty = until lifted.
	public class DunningHold
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		public int CustomerId { get; set; }
		public string Reason { get; set; } = "";
		[Column(TypeName = "date")] public DateTime? Until { get; set; }
		public int CreatedBy { get; set; }
		public DateTime CreatedAt { get; set; }
	}
}
