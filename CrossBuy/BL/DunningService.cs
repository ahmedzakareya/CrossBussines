using System.Globalization;
using System.Net;
using System.Net.Mail;
using System.Text;
using System.Text.RegularExpressions;
using CrossBuy.BL.Comm;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// =================================================================================================
	// ACCOUNTING PHASE 1 (item 14): PAYMENT REMINDERS BY AGING STAGE.
	//
	// What a customer owes comes from the receivables aging itself (ReceivableAging + AgingEngine.OpenItems: due date
	// from the payment terms, receipts applied to their invoices first), so a reminder never disagrees with the aging.
	// The customer's stage is the active level with the largest "days overdue" their OLDEST unpaid invoice has reached.
	//
	// Nothing goes out unseen by default: the screen proposes, a person ticks and sends, and the server decides again
	// before writing. A company may turn on automatic sending; the daily run then sends exactly what the screen would.
	// Email goes to the company outbox (ICommService.QueueAsync; its dispatcher delivers), a text through ISmsSender,
	// which waits as Queued while no SMS provider is connected. Every reminder written is one DunningLetter row.
	// =================================================================================================
	public sealed record DunningRefusal(string? Field, string Message, params object[] Args);

	public sealed record DunningInvoice(int InvoiceId, string? InvoiceNo, DateTime InvoiceDate, DateTime DueDate, int DaysLate, decimal Open);

	public sealed record DunningLastSent(int Seq, DateTime At);

	public sealed record DunningCandidate(int CustomerId, string Name, string? Email, string? Phone, decimal OverdueTotal, int OldestDays,
		IReadOnlyList<DunningInvoice> Invoices, DunningLevel? Level, DunningLastSent? Last, string Decision, int? NextInDays,
		string? HoldReason, bool CanEmail, bool CanSms);

	public sealed record DunningSendSummary(int Customers, int Emails, int Texts, int Failed, int Skipped);

	public sealed record DunningLetterView(string Subject, string Html, string? Sms);

	public sealed class DunningLevelForm
	{
		public int? Id { get; set; }
		public int? Seq { get; set; }
		public string? Name { get; set; }
		public string? NameEn { get; set; }
		public int? DaysOverdue { get; set; }
		public int? RepeatDays { get; set; }
		public bool SendEmail { get; set; }
		public bool SendSms { get; set; }
		public string? SubjectAr { get; set; }
		public string? SubjectEn { get; set; }
		public string? BodyAr { get; set; }
		public string? BodyEn { get; set; }
		public string? SmsAr { get; set; }
		public string? SmsEn { get; set; }
	}

	public sealed class DunningSettingsForm
	{
		public bool AutoSend { get; set; }
		public string? Language { get; set; }
		public decimal? MinAmount { get; set; }
	}

	public sealed record DunningLetterRow(int Id, DateTime CreatedAt, int CustomerId, string Customer, int Seq, string? LevelName, string Channel,
		string Recipient, decimal OverdueTotal, int OldestDays, string Status, string? Error, string Mode, int? SentBy);

	public sealed record DunningHoldRow(int Id, int CustomerId, string Customer, string Reason, DateTime? Until, bool Active, int CreatedBy, DateTime CreatedAt);

	public interface IDunningService
	{
		Task<DunningSetting> SettingsAsync(int companyId, CancellationToken ct = default);
		Task<List<DunningLevel>> LevelsAsync(int companyId, CancellationToken ct = default);
		Task<List<DunningCandidate>> ProposeAsync(int companyId, DateTime today, CancellationToken ct = default);
		Task<(DunningRefusal? Refusal, DunningLetterView? Letter)> PreviewAsync(int companyId, int customerId, DateTime today, CancellationToken ct = default);
		Task<(DunningRefusal? Refusal, DunningSendSummary? Summary)> SendAsync(int companyId, IReadOnlyCollection<int>? customerIds, DateTime today, int? actorId, CancellationToken ct = default);
		Task<DunningSendSummary?> AutoRunAsync(int companyId, DateTime today, CancellationToken ct = default);
		Task<(DunningRefusal? Refusal, int Sent)> RetryTextsAsync(int companyId, int? actorId, CancellationToken ct = default);
		Task<DunningRefusal?> SaveSettingsAsync(int companyId, DunningSettingsForm form, int? actorId, CancellationToken ct = default);
		Task<DunningRefusal?> SaveLevelAsync(int companyId, DunningLevelForm form, int? actorId, CancellationToken ct = default);
		Task<DunningRefusal?> SetLevelActiveAsync(int companyId, int levelId, bool active, int? actorId, CancellationToken ct = default);
		Task<DunningRefusal?> SeedLevelsAsync(int companyId, int? actorId, CancellationToken ct = default);
		Task<(List<DunningLetterRow> Rows, int Total)> LettersAsync(int companyId, string? q, string? channel, string? status, int page, int pageSize, CancellationToken ct = default);
		Task<(List<DunningHoldRow> Rows, int Total)> HoldsAsync(int companyId, string? q, DateTime today, int page, int pageSize, CancellationToken ct = default);
		Task<DunningRefusal?> SaveHoldAsync(int companyId, int? customerId, string? reason, DateTime? until, DateTime today, int? actorId, CancellationToken ct = default);
		Task<DunningRefusal?> LiftHoldAsync(int companyId, int holdId, DateTime today, int? actorId, CancellationToken ct = default);
		bool SmsConfigured { get; }
	}

	public sealed class DunningService : IDunningService
	{
		public const int MaxSeq = 9;
		public const int MaxPerRun = 500;
		public const int SmsMax = 480;

		public static class Decisions
		{
			public const string Due = "Due";
			public const string NotYet = "NotYet";
			public const string OnHold = "OnHold";
			public const string NoContact = "NoContact";
			public const string BelowMinimum = "BelowMinimum";
			public const string NoLevel = "NoLevel";
		}

		public static readonly string[] Languages = { "ar", "en", "both" };
		public static readonly string[] Placeholders = { "customer", "company", "total", "currency", "oldest_days", "count", "date", "invoices" };

		// refusals (English keys: the screen localizes them)
		public const string MsgNoActor = "Your sign-in could not be identified: sign in again";
		public const string MsgPickCustomers = "Tick at least one customer to remind";
		public const string MsgNoneDue = "None of the ticked customers is due a reminder now: the list was refreshed";
		public const string MsgNoLevels = "Set up the reminder levels first";
		public const string MsgSeqRange = "The order must be a whole number from 1 to {0}";
		public const string MsgSeqTaken = "Another level already has this order";
		public const string MsgName = "Enter the level's name";
		public const string MsgDays = "Enter the days overdue: a whole number from 1 to 3650";
		public const string MsgDaysTaken = "Another active level starts at the same number of days";
		public const string MsgRepeat = "Enter the repeat days: 0 to send once, up to 365";
		public const string MsgChannel = "Choose email, text message or both";
		public const string MsgSubject = "Enter the email's subject in Arabic";
		public const string MsgBody = "Enter the email's text in Arabic";
		public const string MsgSms = "Enter the text message in Arabic";
		public const string MsgSmsLong = "A text message is at most {0} characters";
		public const string MsgPlaceholder = "Unknown placeholder {0}: use {1}";
		public const string MsgLevelNotFound = "The reminder level was not found";
		public const string MsgLevelsExist = "Reminder levels are already set up";
		public const string MsgLanguage = "Choose the letter's language";
		public const string MsgMinAmount = "The minimum amount cannot be negative";
		public const string MsgCustomer = "Choose the customer";
		public const string MsgReason = "Write why reminders are held";
		public const string MsgUntilPast = "The hold cannot end before today";
		public const string MsgHoldNotFound = "The hold was not found";
		public const string MsgNoReason = "The provider refused it without giving a reason";
		public const string MsgNoSmsProvider = "No SMS provider is connected: the text waits until one is";
		public const string MsgNotOverdue = "This customer has nothing overdue";

		private readonly CrossDbContext _db;
		private readonly ICommService _comm;
		private readonly ICurrencyService _currency;
		private readonly ICurrencyRounding _rounding;
		private readonly ISmsSender _sms;

		public DunningService(CrossDbContext db, ICommService comm, ICurrencyService currency, ICurrencyRounding rounding, ISmsSender? sms = null)
		{ _db = db; _comm = comm; _currency = currency; _rounding = rounding; _sms = sms ?? new NoSmsSender(); }

		public bool SmsConfigured => _sms.Configured;

		// ---------------------------------------------------------------------------------------------------- pure rules

		/// The customer's stage: the active level with the largest "days overdue" that the oldest invoice has reached.
		public static DunningLevel? PickLevel(IEnumerable<DunningLevel> levels, int oldestDays) =>
			levels.Where(l => l.IsActive && l.DaysOverdue <= oldestDays).OrderByDescending(l => l.DaysOverdue).ThenByDescending(l => l.Seq).FirstOrDefault();

		/// A reminder written before the oldest invoice now overdue fell due belongs to an earlier, settled episode: it
		/// neither counts as "already sent" nor delays the first reminder of this one.
		public static DunningLastSent? InEpisode(DunningLastSent? last, DateTime episodeStart) =>
			last != null && last.At.Date >= episodeStart.Date ? last : null;

		/// Whether the customer is due a reminder today, and if not, why (and in how many days, when that is known).
		public static (string Decision, int? NextInDays) Decide(DunningLevel? level, DunningLastSent? last, DateTime today, bool onHold, bool belowMinimum, bool canEmail, bool canSms)
		{
			if (onHold) return (Decisions.OnHold, null);
			if (belowMinimum) return (Decisions.BelowMinimum, null);
			if (level == null) return (Decisions.NoLevel, null);
			if (!canEmail && !canSms) return (Decisions.NoContact, null);
			if (last == null || last.Seq < level.Seq) return (Decisions.Due, null);
			if (level.RepeatDays <= 0) return (Decisions.NotYet, null);
			var elapsed = (today.Date - last.At.Date).Days;
			return elapsed >= level.RepeatDays ? (Decisions.Due, null) : (Decisions.NotYet, level.RepeatDays - elapsed);
		}

		public static bool ValidEmail(string? s)
		{
			if (string.IsNullOrWhiteSpace(s)) return false;
			try { var a = new MailAddress(s.Trim()); return a.Address == s.Trim(); } catch { return false; }
		}

		/// A phone a text can go to: at least 7 digits once spaces, dashes and brackets are set aside, an optional leading +.
		public static bool ValidPhone(string? s)
		{
			if (string.IsNullOrWhiteSpace(s)) return false;
			var t = Regex.Replace(s.Trim(), @"[\s\-()]", "");
			return Regex.IsMatch(t, @"^\+?\d{7,15}$");
		}

		/// The placeholders a text uses that the letter cannot fill (a typo such as {totla} would otherwise go out as is).
		public static List<string> UnknownPlaceholders(string? text) =>
			text == null ? new() : Regex.Matches(text, @"\{([^{}\s]{1,40})\}").Select(m => m.Groups[1].Value)
				.Where(p => !Placeholders.Contains(p)).Distinct().ToList();

		public sealed record LetterContext(string Customer, string Company, decimal Total, string Currency, int Decimals, int OldestDays, DateTime Date, IReadOnlyList<DunningInvoice> Invoices);

		private static string Money(decimal v, int dp) => v.ToString("N" + dp, CultureInfo.InvariantCulture);

		/// Fills a text's placeholders. In a letter (html) every value and the text itself are encoded, line breaks become
		/// <br>, and {invoices} is the table of overdue invoices; in a text message {invoices} is their count.
		public static string Fill(string template, LetterContext c, bool html, bool arabic)
		{
			string Enc(string v) => html ? WebUtility.HtmlEncode(v) : v;
			var text = html ? WebUtility.HtmlEncode(template).Replace("\r\n", "\n").Replace("\n", "<br>") : template;
			// a number keeps its own direction inside an Arabic sentence
			string Iso(string v) => html ? "<bdi dir=\"ltr\">" + v + "</bdi>" : "⁦" + v + "⁩";
			text = text.Replace("{customer}", Enc(c.Customer)).Replace("{company}", Enc(c.Company))
				.Replace("{total}", Iso(Money(c.Total, c.Decimals))).Replace("{currency}", Enc(c.Currency))
				.Replace("{oldest_days}", Iso(c.OldestDays.ToString(CultureInfo.InvariantCulture)))
				.Replace("{count}", Iso(c.Invoices.Count.ToString(CultureInfo.InvariantCulture)))
				.Replace("{date}", Iso(c.Date.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture)));
			return text.Replace("{invoices}", html ? InvoiceTable(c, arabic) : Iso(c.Invoices.Count.ToString(CultureInfo.InvariantCulture)));
		}

		public static string InvoiceTable(LetterContext c, bool arabic)
		{
			string[] h = arabic
				? new[] { "رقم الفاتورة", "تاريخ الفاتورة", "تاريخ الاستحقاق", "أيام التأخر", "المبلغ المستحق" }
				: new[] { "Invoice no.", "Invoice date", "Due date", "Days late", "Amount due" };
			// "start" follows the dir of the table, and keeps a justified renderer from stretching Arabic words with kashida.
			const string align = "start";
			var sb = new StringBuilder();
			sb.Append("<table style=\"border-collapse:collapse;margin:12px 0;font-size:13px\" dir=\"").Append(arabic ? "rtl" : "ltr").Append("\"><thead><tr>");
			foreach (var x in h) sb.Append("<th style=\"border-bottom:2px solid #0E4A9E;padding:6px 10px;text-align:").Append(align).Append("\">").Append(WebUtility.HtmlEncode(x)).Append("</th>");
			sb.Append("</tr></thead><tbody>");
			foreach (var i in c.Invoices)
				sb.Append("<tr>")
					.Append("<td style=\"padding:5px 10px;border-bottom:1px solid #eef1f6\"><bdi dir=\"ltr\">").Append(WebUtility.HtmlEncode(i.InvoiceNo ?? ("#" + i.InvoiceId))).Append("</bdi></td>")
					.Append("<td style=\"padding:5px 10px;border-bottom:1px solid #eef1f6\"><bdi dir=\"ltr\">").Append(i.InvoiceDate.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture)).Append("</bdi></td>")
					.Append("<td style=\"padding:5px 10px;border-bottom:1px solid #eef1f6\"><bdi dir=\"ltr\">").Append(i.DueDate.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture)).Append("</bdi></td>")
					.Append("<td style=\"padding:5px 10px;border-bottom:1px solid #eef1f6\"><bdi dir=\"ltr\">").Append(i.DaysLate.ToString(CultureInfo.InvariantCulture)).Append("</bdi></td>")
					.Append("<td style=\"padding:5px 10px;border-bottom:1px solid #eef1f6\"><bdi dir=\"ltr\">").Append(Money(i.Open, c.Decimals)).Append(' ').Append(WebUtility.HtmlEncode(c.Currency)).Append("</bdi></td>")
					.Append("</tr>");
			sb.Append("<tr><td colspan=\"4\" style=\"padding:6px 10px;font-weight:bold\">").Append(arabic ? "الإجمالي" : "Total").Append("</td>")
				.Append("<td style=\"padding:6px 10px;font-weight:bold\"><bdi dir=\"ltr\">").Append(Money(c.Total, c.Decimals)).Append(' ').Append(WebUtility.HtmlEncode(c.Currency)).Append("</bdi></td></tr>");
			return sb.Append("</tbody></table>").ToString();
		}

		/// The letter in the company's language: Arabic, English, or both (Arabic first). A missing English text falls back
		/// to the Arabic one, so a letter is never sent empty.
		public static DunningLetterView Compose(DunningLevel level, string language, LetterContext ar, LetterContext en)
		{
			bool wantAr = language != "en", wantEn = language != "ar";
			var subAr = Fill(level.SubjectAr, ar, false, true);
			var subEn = Fill(string.IsNullOrWhiteSpace(level.SubjectEn) ? level.SubjectAr : level.SubjectEn!, en, false, false);
			var subject = wantAr && wantEn && !string.IsNullOrWhiteSpace(level.SubjectEn) ? subAr + " | " + subEn : wantAr ? subAr : subEn;
			var bodyAr = "<div dir=\"rtl\" style=\"text-align:start;font-family:'Segoe UI',Tahoma,Arial,sans-serif;line-height:1.8\">" + Fill(level.BodyAr, ar, true, true) + "</div>";
			var bodyEn = "<div dir=\"ltr\" style=\"text-align:start;font-family:Arial,sans-serif;line-height:1.6\">" + Fill(string.IsNullOrWhiteSpace(level.BodyEn) ? level.BodyAr : level.BodyEn!, en, true, false) + "</div>";
			var html = wantAr && wantEn && !string.IsNullOrWhiteSpace(level.BodyEn) ? bodyAr + "<hr style=\"border:0;border-top:1px solid #dfe3ea;margin:20px 0\">" + bodyEn : wantAr ? bodyAr : bodyEn;
			string? sms = null;
			if (!string.IsNullOrWhiteSpace(level.SmsAr))
			{
				var sAr = Fill(level.SmsAr!, ar, false, true);
				var sEn = Fill(string.IsNullOrWhiteSpace(level.SmsEn) ? level.SmsAr! : level.SmsEn!, en, false, false);
				sms = wantAr && wantEn && !string.IsNullOrWhiteSpace(level.SmsEn) ? sAr + "\n" + sEn : wantAr ? sAr : sEn;
				if (sms.Length > SmsMax) sms = sms[..SmsMax];
			}
			return new DunningLetterView(subject.Length > 200 ? subject[..200] : subject, html, sms);
		}

		public static DunningRefusal? CheckLevel(DunningLevelForm f)
		{
			if (f.Seq is not (>= 1 and <= MaxSeq)) return new("seq", MsgSeqRange, MaxSeq);
			if (string.IsNullOrWhiteSpace(f.Name)) return new("name", MsgName);
			if (f.DaysOverdue is not (>= 1 and <= 3650)) return new("daysOverdue", MsgDays);
			if (f.RepeatDays is not (>= 0 and <= 365)) return new("repeatDays", MsgRepeat);
			if (!f.SendEmail && !f.SendSms) return new("sendEmail", MsgChannel);
			if (f.SendEmail && string.IsNullOrWhiteSpace(f.SubjectAr)) return new("subjectAr", MsgSubject);
			if (f.SendEmail && string.IsNullOrWhiteSpace(f.BodyAr)) return new("bodyAr", MsgBody);
			if (f.SendSms && string.IsNullOrWhiteSpace(f.SmsAr)) return new("smsAr", MsgSms);
			foreach (var (field, text) in new[] { ("smsAr", f.SmsAr), ("smsEn", f.SmsEn) })
				if (text != null && text.Trim().Length > SmsMax) return new(field, MsgSmsLong, SmsMax);
			var known = string.Join(" ", Placeholders.Select(p => "{" + p + "}"));
			foreach (var (field, text) in new[] { ("subjectAr", f.SubjectAr), ("subjectEn", f.SubjectEn), ("bodyAr", f.BodyAr), ("bodyEn", f.BodyEn), ("smsAr", f.SmsAr), ("smsEn", f.SmsEn) })
			{
				var bad = UnknownPlaceholders(text);
				if (bad.Count > 0) return new(field, MsgPlaceholder, "{" + bad[0] + "}", known);
			}
			return null;
		}

		/// The three suggested stages a company starts from (all editable): a friendly note the day after the due date, a
		/// second notice at 30 days repeated fortnightly, a final notice at 60 days repeated weekly.
		public static List<DunningLevel> SuggestedLevels(int companyId, int actorId, DateTime nowUtc) => new()
		{
			new() { CompanyID = companyId, Seq = 1, Name = "تذكير ودي", NameEn = "Friendly reminder", DaysOverdue = 1, RepeatDays = 0, SendEmail = true, SendSms = false,
				SubjectAr = "تذكير بفواتير مستحقة من {company}", SubjectEn = "Reminder of invoices due to {company}",
				BodyAr = "السادة {customer} المحترمين،\n\nنود تذكيركم بأن الفواتير التالية قد تجاوزت تاريخ استحقاقها، وإجمالي المستحق {total} {currency}:\n{invoices}\nنرجو التكرم بالسداد، وإن كنتم قد سددتم فنرجو اعتبار هذا التذكير لاغيًا مع الشكر.\n\n{company}",
				BodyEn = "Dear {customer},\n\nThis is a reminder that the invoices below are past their due date, with {total} {currency} due in all:\n{invoices}\nWe would be grateful for your payment. If you have already paid, please disregard this reminder with our thanks.\n\n{company}",
				IsActive = true, UpdatedBy = actorId, UpdatedAt = nowUtc },
			new() { CompanyID = companyId, Seq = 2, Name = "تذكير ثان", NameEn = "Second reminder", DaysOverdue = 30, RepeatDays = 14, SendEmail = true, SendSms = true,
				SubjectAr = "تذكير ثان: فواتير متأخرة السداد لدى {company}", SubjectEn = "Second reminder: overdue invoices with {company}",
				BodyAr = "السادة {customer} المحترمين،\n\nسبق أن ذكرناكم بالفواتير التالية، وعدد أيام التأخر في أقدمها {oldest_days}، وإجمالي المستحق {total} {currency}:\n{invoices}\nنرجو السداد في أقرب وقت، أو التواصل معنا إن كان هناك ما يحول دون ذلك.\n\n{company}",
				BodyEn = "Dear {customer},\n\nWe wrote to you about the invoices below; the oldest is now {oldest_days} days past its due date, with {total} {currency} due in all:\n{invoices}\nPlease settle them at your earliest convenience, or contact us if anything prevents it.\n\n{company}",
				SmsAr = "{company}: عدد الفواتير المتأخرة {count}، بإجمالي {total} {currency}. نرجو السداد.", SmsEn = "{company}: overdue invoices: {count}, total {total} {currency}. Please pay.",
				IsActive = true, UpdatedBy = actorId, UpdatedAt = nowUtc },
			new() { CompanyID = companyId, Seq = 3, Name = "إشعار أخير", NameEn = "Final notice", DaysOverdue = 60, RepeatDays = 7, SendEmail = true, SendSms = true,
				SubjectAr = "إشعار أخير بالسداد من {company}", SubjectEn = "Final notice of payment from {company}",
				BodyAr = "السادة {customer} المحترمين،\n\nلم يصلنا سداد الفواتير التالية رغم تذكيرنا السابق، وعدد أيام التأخر في أقدمها {oldest_days}، وإجمالي المستحق {total} {currency}:\n{invoices}\nنرجو السداد خلال سبعة أيام من تاريخه، ونأمل ألا نضطر إلى إيقاف التعامل الآجل.\n\n{company}",
				BodyEn = "Dear {customer},\n\nDespite our earlier reminders we have not received payment of the invoices below; the oldest is {oldest_days} days past its due date, with {total} {currency} due in all:\n{invoices}\nPlease pay within seven days of this notice; we hope not to have to suspend credit terms.\n\n{company}",
				SmsAr = "{company}: إشعار أخير. المستحق {total} {currency}، وعدد أيام التأخر {oldest_days}. نرجو السداد خلال سبعة أيام.", SmsEn = "{company}: final notice. {total} {currency} overdue; days late: {oldest_days}. Please pay within 7 days.",
				IsActive = true, UpdatedBy = actorId, UpdatedAt = nowUtc },
		};

		// ---------------------------------------------------------------------------------------------------- reads

		public async Task<DunningSetting> SettingsAsync(int companyId, CancellationToken ct = default) =>
			await _db.DunningSettings.AsNoTracking().FirstOrDefaultAsync(s => s.CompanyID == companyId, ct)
			?? new DunningSetting { CompanyID = companyId, AutoSend = false, Language = "both", MinAmount = 0 };

		public Task<List<DunningLevel>> LevelsAsync(int companyId, CancellationToken ct = default) =>
			_db.DunningLevels.AsNoTracking().Where(l => l.CompanyID == companyId).OrderBy(l => l.Seq).ToListAsync(ct);

		public async Task<List<DunningCandidate>> ProposeAsync(int companyId, DateTime today, CancellationToken ct = default)
		{
			var day = today.Date;
			var inp = await ReceivableAging.LoadAsync(_db, companyId, day, ct);
			// overdue = past its due date today; what is open comes from the aging's own rules
			var overdue = AgingEngine.OpenItems(inp.Invoices, inp.Credits, day).Where(i => i.Due.Date < day).ToList();
			if (overdue.Count == 0) return new();
			var ids = overdue.Select(i => i.PartyId).Distinct().ToList();
			var invIds = overdue.Select(i => i.InvoiceId).ToList();
			var contacts = (await _db.Customers.AsNoTracking().Where(c => c.CompanyID == companyId && ids.Contains(c.ID))
				.Select(c => new { c.ID, c.Email, c.Phone }).ToListAsync(ct)).ToDictionary(c => c.ID);
			var numbers = (await _db.SalesInvoices.AsNoTracking().Where(i => i.CompanyID == companyId && invIds.Contains(i.ID))
				.Select(i => new { i.ID, i.InvoiceNo }).ToListAsync(ct)).ToDictionary(i => i.ID, i => i.InvoiceNo);
			var levels = await LevelsAsync(companyId, ct);
			var setting = await SettingsAsync(companyId, ct);
			var holds = (await _db.DunningHolds.AsNoTracking().Where(h => h.CompanyID == companyId && ids.Contains(h.CustomerId) && (h.Until == null || h.Until >= day))
				.Select(h => new { h.CustomerId, h.Reason }).ToListAsync(ct)).ToDictionary(h => h.CustomerId, h => h.Reason);
			var earliest = overdue.Min(i => i.Due.Date);
			var letters = await _db.DunningLetters.AsNoTracking()
				.Where(l => l.CompanyID == companyId && ids.Contains(l.CustomerId) && l.Status != DunningStatuses.Failed && l.CreatedAt >= earliest)
				.Select(l => new { l.CustomerId, l.Seq, l.CreatedAt }).ToListAsync(ct);
			var names = inp.Customers.ToDictionary(c => c.Id, c => EmployeeNames.Arabic ? c.Name : DisplayName.Or(c.NameEn, c.Name));

			var result = new List<DunningCandidate>();
			foreach (var g in overdue.GroupBy(i => i.PartyId))
			{
				var invs = g.OrderBy(i => i.Due).ThenBy(i => i.InvoiceId)
					.Select(i => new DunningInvoice(i.InvoiceId, numbers.GetValueOrDefault(i.InvoiceId), i.Date, i.Due, (day - i.Due.Date).Days, i.Open)).ToList();
				var total = invs.Sum(i => i.Open);
				var oldest = invs.Max(i => i.DaysLate);
				var level = PickLevel(levels, oldest);
				var mine = letters.Where(l => l.CustomerId == g.Key).OrderByDescending(l => l.CreatedAt).FirstOrDefault();
				var last = InEpisode(mine == null ? null : new DunningLastSent(mine.Seq, mine.CreatedAt), g.Min(i => i.Due.Date));
				var c = contacts.GetValueOrDefault(g.Key);
				bool canEmail = level != null && level.SendEmail && ValidEmail(c?.Email);
				bool canSms = level != null && level.SendSms && ValidPhone(c?.Phone);
				var hold = holds.GetValueOrDefault(g.Key);
				var (decision, next) = Decide(level, last, day, hold != null, total < setting.MinAmount, canEmail, canSms);
				result.Add(new DunningCandidate(g.Key, names.GetValueOrDefault(g.Key) ?? ("#" + g.Key), c?.Email?.Trim(), c?.Phone?.Trim(), total, oldest, invs, level, last, decision, next, hold, canEmail, canSms));
			}
			return result.OrderBy(r => r.Decision == Decisions.Due ? 0 : 1).ThenByDescending(r => r.OldestDays).ThenByDescending(r => r.OverdueTotal).ToList();
		}

		private async Task<(LetterContext Ar, LetterContext En)> ContextsAsync(int companyId, DunningCandidate c, DateTime day, CancellationToken ct)
		{
			var functional = await _currency.GetFunctionalCurrencyIdAsync(companyId, null);
			var dp = await _rounding.DecimalsAsync(companyId, null);
			var code = await _db.Currencies.AsNoTracking().Where(x => x.ID == functional).Select(x => x.Code).FirstOrDefaultAsync(ct) ?? "";
			var co = await _db.Companies.AsNoTracking().Where(x => x.CompanyID == companyId).Select(x => new { x.CompanyName, x.ComoanyNameAr }).FirstOrDefaultAsync(ct);
			var names = await _db.Customers.AsNoTracking().Where(x => x.ID == c.CustomerId && x.CompanyID == companyId).Select(x => new { x.Name, x.NameEn }).FirstOrDefaultAsync(ct);
			string coAr = DisplayName.Or(co?.ComoanyNameAr, co?.CompanyName ?? ""), coEn = DisplayName.Or(co?.CompanyName, co?.ComoanyNameAr ?? "");
			string cuAr = names?.Name ?? c.Name, cuEn = DisplayName.Or(names?.NameEn, cuAr);
			return (new LetterContext(cuAr, coAr, c.OverdueTotal, code, dp, c.OldestDays, day, c.Invoices),
				new LetterContext(cuEn, coEn, c.OverdueTotal, code, dp, c.OldestDays, day, c.Invoices));
		}

		public async Task<(DunningRefusal? Refusal, DunningLetterView? Letter)> PreviewAsync(int companyId, int customerId, DateTime today, CancellationToken ct = default)
		{
			var c = (await ProposeAsync(companyId, today, ct)).FirstOrDefault(x => x.CustomerId == customerId);
			if (c == null) return (new(null, MsgNotOverdue), null);
			if (c.Level == null) return (new(null, MsgNoLevels), null);
			var setting = await SettingsAsync(companyId, ct);
			var (ar, en) = await ContextsAsync(companyId, c, today.Date, ct);
			return (null, Compose(c.Level, setting.Language, ar, en));
		}

		// ---------------------------------------------------------------------------------------------------- sending

		public async Task<(DunningRefusal? Refusal, DunningSendSummary? Summary)> SendAsync(int companyId, IReadOnlyCollection<int>? customerIds, DateTime today, int? actorId, CancellationToken ct = default)
		{
			// every reminder names the person who sent it: an unidentified actor is refused, never recorded as nobody
			if (actorId is not > 0) return (new(null, MsgNoActor), null);
			if (customerIds == null || customerIds.Count == 0) return (new("customerIds", MsgPickCustomers), null);
			var wanted = customerIds.ToHashSet();
			var due = (await ProposeAsync(companyId, today, ct)).Where(c => wanted.Contains(c.CustomerId) && c.Decision == Decisions.Due).Take(MaxPerRun).ToList();
			if (due.Count == 0) return (new("customerIds", MsgNoneDue), null);
			return (null, await WriteAsync(companyId, due, today.Date, DunningModes.Manual, actorId.Value, wanted.Count - due.Count, ct));
		}

		public async Task<DunningSendSummary?> AutoRunAsync(int companyId, DateTime today, CancellationToken ct = default)
		{
			var setting = await SettingsAsync(companyId, ct);
			if (!setting.AutoSend) return null;
			var due = (await ProposeAsync(companyId, today, ct)).Where(c => c.Decision == Decisions.Due).Take(MaxPerRun).ToList();
			if (due.Count == 0) return new(0, 0, 0, 0, 0);
			return await WriteAsync(companyId, due, today.Date, DunningModes.Auto, null, 0, ct);
		}

		private async Task<DunningSendSummary> WriteAsync(int companyId, List<DunningCandidate> due, DateTime day, string mode, int? actorId, int skipped, CancellationToken ct)
		{
			var setting = await SettingsAsync(companyId, ct);
			int customers = 0, emails = 0, texts = 0, failed = 0;
			var waiting = new List<(int LetterId, string Phone, string Text)>();
			foreach (var c in due)
			{
				var (ar, en) = await ContextsAsync(companyId, c, day, ct);
				var letter = Compose(c.Level!, setting.Language, ar, en);
				await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
				// one writer per customer at a time: a second sender (or the daily run) waits here, then finds the reminder
				// already written and skips the customer instead of sending it twice
				await _db.Database.ExecuteSqlInterpolatedAsync($"EXEC sp_getapplock @Resource = {"dunning:" + companyId + ":" + c.CustomerId}, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 15000", ct);
				var since = c.Invoices.Min(i => i.DueDate.Date);
				var lastRow = await _db.DunningLetters.AsNoTracking()
					.Where(l => l.CompanyID == companyId && l.CustomerId == c.CustomerId && l.Status != DunningStatuses.Failed && l.CreatedAt >= since)
					.OrderByDescending(l => l.CreatedAt).Select(l => new { l.Seq, l.CreatedAt }).FirstOrDefaultAsync(ct);
				// a hold placed after the list was drawn still stops this customer
				var heldNow = await _db.DunningHolds.AsNoTracking().AnyAsync(h => h.CompanyID == companyId && h.CustomerId == c.CustomerId && (h.Until == null || h.Until >= day), ct);
				var again = Decide(c.Level, lastRow == null ? null : new DunningLastSent(lastRow.Seq, lastRow.CreatedAt), day, heldNow, false, c.CanEmail, c.CanSms);
				if (again.Decision != Decisions.Due) { await tx.RollbackAsync(); skipped++; continue; }

				var now = DateTime.UtcNow;
				var rows = new List<DunningLetter>();
				if (c.CanEmail)
				{
					// the outbox row's sender: the person, or 0 (the outbox's system sender, as the automatic CRM journey uses) for the daily run
					var sender = mode == DunningModes.Manual ? actorId!.Value : 0;
					var (mailId, mailStatus, mailError) = await _comm.QueueAsync(companyId, sender, c.Email!, null, letter.Subject, letter.Html, null, null, "Dunning");
					rows.Add(Row(companyId, c, DunningChannels.Email, c.Email!, letter.Subject, letter.Html, mailStatus == "Sent" ? DunningStatuses.Sent : mailStatus == "Failed" ? DunningStatuses.Failed : DunningStatuses.Queued,
						mailError, mailId > 0 ? mailId : null, mode, actorId, now));
				}
				if (c.CanSms && letter.Sms != null)
					rows.Add(Row(companyId, c, DunningChannels.Sms, c.Phone!, null, letter.Sms, DunningStatuses.Queued, _sms.Configured ? null : MsgNoSmsProvider, null, mode, actorId, now));
				_db.DunningLetters.AddRange(rows);
				await _db.SaveChangesAsync(ct);
				await tx.CommitAsync();
				customers++;
				foreach (var r in rows)
				{
					if (r.Channel == DunningChannels.Email) { if (r.Status == DunningStatuses.Failed) failed++; else emails++; }
					else waiting.Add((r.ID, r.Recipient, r.Body));
				}
			}
			// a text leaves only after its reminder is recorded, so one sent is never lost to a rollback
			var sent = await TransmitAsync(companyId, waiting, ct);
			texts += sent.Sent; failed += sent.Failed;
			return new DunningSendSummary(customers, emails, texts, failed, skipped);
		}

		private static DunningLetter Row(int companyId, DunningCandidate c, string channel, string recipient, string? subject, string body, string status, string? error, int? mailId, string mode, int? actorId, DateTime now) => new()
		{
			CompanyID = companyId, CustomerId = c.CustomerId, LevelId = c.Level!.ID, Seq = c.Level.Seq, Channel = channel, Recipient = recipient.Length > 200 ? recipient[..200] : recipient,
			Subject = subject, Body = body, OverdueTotal = c.OverdueTotal, OldestDays = c.OldestDays, InvoiceCount = c.Invoices.Count,
			Status = status, Error = FailReason(status, error), CommMessageId = mailId, Mode = mode, SentBy = mode == DunningModes.Manual ? actorId : null,
			CreatedAt = now, SentAt = status == DunningStatuses.Sent ? now : null,
		};

		private async Task<(int Sent, int Failed)> TransmitAsync(int companyId, List<(int LetterId, string Phone, string Text)> texts, CancellationToken ct)
		{
			if (!_sms.Configured || texts.Count == 0) return (0, 0);
			int sent = 0, failed = 0;
			foreach (var (id, phone, text) in texts)
			{
				var r = await _sms.SendAsync(phone, text, ct);
				var status = r.Ok ? DunningStatuses.Sent : DunningStatuses.Failed;
				var err = r.Ok ? null : FailReason(status, r.Error);
				DateTime? at = r.Ok ? DateTime.UtcNow : null;
				await _db.DunningLetters.Where(l => l.ID == id && l.CompanyID == companyId && l.Status == DunningStatuses.Queued)
					.ExecuteUpdateAsync(s => s.SetProperty(l => l.Status, status).SetProperty(l => l.Error, err).SetProperty(l => l.SentAt, at), ct);
				if (r.Ok) sent++; else failed++;
			}
			return (sent, failed);
		}

		public async Task<(DunningRefusal? Refusal, int Sent)> RetryTextsAsync(int companyId, int? actorId, CancellationToken ct = default)
		{
			if (actorId is not > 0) return (new(null, MsgNoActor), 0);
			if (!_sms.Configured) return (new(null, MsgNoSmsProvider), 0);
			var waiting = await _db.DunningLetters.AsNoTracking()
				.Where(l => l.CompanyID == companyId && l.Channel == DunningChannels.Sms && l.Status == DunningStatuses.Queued)
				.OrderBy(l => l.ID).Take(MaxPerRun).Select(l => new { l.ID, l.Recipient, l.Body }).ToListAsync(ct);
			var r = await TransmitAsync(companyId, waiting.Select(w => (w.ID, w.Recipient, w.Body)).ToList(), ct);
			return (null, r.Sent);
		}

		// ---------------------------------------------------------------------------------------------------- settings and levels

		public async Task<DunningRefusal?> SaveSettingsAsync(int companyId, DunningSettingsForm f, int? actorId, CancellationToken ct = default)
		{
			if (actorId is not > 0) return new(null, MsgNoActor);
			var lang = (f.Language ?? "").Trim().ToLowerInvariant();
			if (!Languages.Contains(lang)) return new("language", MsgLanguage);
			if (f.MinAmount is < 0) return new("minAmount", MsgMinAmount);
			var row = await _db.DunningSettings.FirstOrDefaultAsync(s => s.CompanyID == companyId, ct);
			if (row == null) { row = new DunningSetting { CompanyID = companyId }; _db.DunningSettings.Add(row); }
			row.AutoSend = f.AutoSend; row.Language = lang; row.MinAmount = f.MinAmount ?? 0;
			row.UpdatedBy = actorId.Value; row.UpdatedAt = DateTime.UtcNow;
			await _db.SaveChangesAsync(ct);
			return null;
		}

		public async Task<DunningRefusal?> SaveLevelAsync(int companyId, DunningLevelForm f, int? actorId, CancellationToken ct = default)
		{
			if (actorId is not > 0) return new(null, MsgNoActor);
			var r = CheckLevel(f);
			if (r != null) return r;
			var others = await _db.DunningLevels.AsNoTracking().Where(l => l.CompanyID == companyId).Select(l => new { l.ID, l.Seq, l.DaysOverdue, l.IsActive }).ToListAsync(ct);
			var selfId = f.Id ?? 0;
			if (others.Any(o => o.ID != selfId && o.Seq == f.Seq)) return new("seq", MsgSeqTaken);
			DunningLevel? row = null;
			if (f.Id is > 0)
			{
				row = await _db.DunningLevels.FirstOrDefaultAsync(l => l.ID == selfId && l.CompanyID == companyId, ct);
				if (row == null) return new(null, MsgLevelNotFound);
			}
			var active = row?.IsActive ?? true;
			if (active && others.Any(o => o.ID != selfId && o.IsActive && o.DaysOverdue == f.DaysOverdue)) return new("daysOverdue", MsgDaysTaken);
			if (row == null) { row = new DunningLevel { CompanyID = companyId, IsActive = true }; _db.DunningLevels.Add(row); }
			row.Seq = f.Seq!.Value; row.Name = f.Name!.Trim(); row.NameEn = Clip(f.NameEn, 100);
			row.DaysOverdue = f.DaysOverdue!.Value; row.RepeatDays = f.RepeatDays!.Value;
			row.SendEmail = f.SendEmail; row.SendSms = f.SendSms;
			row.SubjectAr = Clip(f.SubjectAr, 200) ?? ""; row.SubjectEn = Clip(f.SubjectEn, 200);
			row.BodyAr = f.BodyAr?.Trim() ?? ""; row.BodyEn = string.IsNullOrWhiteSpace(f.BodyEn) ? null : f.BodyEn.Trim();
			row.SmsAr = Clip(f.SmsAr, SmsMax); row.SmsEn = Clip(f.SmsEn, SmsMax);
			row.UpdatedBy = actorId.Value; row.UpdatedAt = DateTime.UtcNow;
			if (row.Name.Length > 100) row.Name = row.Name[..100];
			await _db.SaveChangesAsync(ct);
			return null;
		}

		public async Task<DunningRefusal?> SetLevelActiveAsync(int companyId, int levelId, bool active, int? actorId, CancellationToken ct = default)
		{
			if (actorId is not > 0) return new(null, MsgNoActor);
			var row = await _db.DunningLevels.FirstOrDefaultAsync(l => l.ID == levelId && l.CompanyID == companyId, ct);
			if (row == null) return new(null, MsgLevelNotFound);
			if (active && await _db.DunningLevels.AnyAsync(l => l.CompanyID == companyId && l.ID != levelId && l.IsActive && l.DaysOverdue == row.DaysOverdue, ct))
				return new(null, MsgDaysTaken);
			row.IsActive = active; row.UpdatedBy = actorId.Value; row.UpdatedAt = DateTime.UtcNow;
			await _db.SaveChangesAsync(ct);
			return null;
		}

		public async Task<DunningRefusal?> SeedLevelsAsync(int companyId, int? actorId, CancellationToken ct = default)
		{
			if (actorId is not > 0) return new(null, MsgNoActor);
			if (await _db.DunningLevels.AnyAsync(l => l.CompanyID == companyId, ct)) return new(null, MsgLevelsExist);
			_db.DunningLevels.AddRange(SuggestedLevels(companyId, actorId.Value, DateTime.UtcNow));
			await _db.SaveChangesAsync(ct);
			return null;
		}

		// ---------------------------------------------------------------------------------------------------- the log and the holds

		public async Task<(List<DunningLetterRow> Rows, int Total)> LettersAsync(int companyId, string? q, string? channel, string? status, int page, int pageSize, CancellationToken ct = default)
		{
			var query = _db.DunningLetters.AsNoTracking().Where(l => l.CompanyID == companyId);
			if (channel == DunningChannels.Email || channel == DunningChannels.Sms) query = query.Where(l => l.Channel == channel);
			if (status == DunningStatuses.Queued || status == DunningStatuses.Sent || status == DunningStatuses.Failed) query = query.Where(l => l.Status == status);
			var term = (q ?? "").Trim();
			if (term.Length > 0)
			{
				var hits = await _db.Customers.AsNoTracking().Where(c => c.CompanyID == companyId && (c.Name.Contains(term) || (c.NameEn != null && c.NameEn.Contains(term)))).Select(c => c.ID).ToListAsync(ct);
				query = query.Where(l => hits.Contains(l.CustomerId) || l.Recipient.Contains(term));
			}
			var total = await query.CountAsync(ct);
			var size = Math.Clamp(pageSize, 1, 100);
			var rows = await query.OrderByDescending(l => l.CreatedAt).ThenByDescending(l => l.ID).Skip((Math.Max(1, page) - 1) * size).Take(size)
				.Select(l => new { l.ID, l.CreatedAt, l.CustomerId, l.Seq, l.LevelId, l.Channel, l.Recipient, l.OverdueTotal, l.OldestDays, l.Status, l.Error, l.Mode, l.SentBy, l.CommMessageId }).ToListAsync(ct);
			var custIds = rows.Select(r => r.CustomerId).Distinct().ToList();
			var levelIds = rows.Select(r => r.LevelId).Distinct().ToList();
			var mailIds = rows.Where(r => r.CommMessageId != null).Select(r => r.CommMessageId!.Value).ToList();
			var names = (await _db.Customers.AsNoTracking().Where(c => c.CompanyID == companyId && custIds.Contains(c.ID)).Select(c => new { c.ID, c.Name, c.NameEn }).ToListAsync(ct))
				.ToDictionary(c => c.ID, c => EmployeeNames.Arabic ? c.Name : DisplayName.Or(c.NameEn, c.Name));
			var levelNames = (await _db.DunningLevels.AsNoTracking().Where(l => l.CompanyID == companyId && levelIds.Contains(l.ID)).Select(l => new { l.ID, l.Name, l.NameEn }).ToListAsync(ct))
				.ToDictionary(l => l.ID, l => EmployeeNames.Arabic ? l.Name : DisplayName.Or(l.NameEn, l.Name));
			// an email's own fate is the outbox's: the dispatcher may have sent or failed it since the reminder was written
			var mail = (await _db.CommMessages.AsNoTracking().Where(m => m.CompanyID == companyId && mailIds.Contains(m.Id)).Select(m => new { m.Id, m.Status, m.Error }).ToListAsync(ct))
				.ToDictionary(m => m.Id);
			return (rows.Select(r =>
			{
				var st = r.Status; var err = r.Error;
				if (r.CommMessageId is int mid && mail.TryGetValue(mid, out var m))
				{
					st = m.Status == "Sent" ? DunningStatuses.Sent : m.Status == "Failed" ? DunningStatuses.Failed : DunningStatuses.Queued;
					err = m.Status == "Failed" ? m.Error : null;
				}
				return new DunningLetterRow(r.ID, r.CreatedAt, r.CustomerId, names.GetValueOrDefault(r.CustomerId) ?? ("#" + r.CustomerId), r.Seq, levelNames.GetValueOrDefault(r.LevelId),
					r.Channel, r.Recipient, r.OverdueTotal, r.OldestDays, st, err, r.Mode, r.SentBy);
			}).ToList(), total);
		}

		public async Task<(List<DunningHoldRow> Rows, int Total)> HoldsAsync(int companyId, string? q, DateTime today, int page, int pageSize, CancellationToken ct = default)
		{
			var day = today.Date;
			var query = _db.DunningHolds.AsNoTracking().Where(h => h.CompanyID == companyId);
			var term = (q ?? "").Trim();
			if (term.Length > 0)
			{
				var hits = await _db.Customers.AsNoTracking().Where(c => c.CompanyID == companyId && (c.Name.Contains(term) || (c.NameEn != null && c.NameEn.Contains(term)))).Select(c => c.ID).ToListAsync(ct);
				query = query.Where(h => hits.Contains(h.CustomerId) || h.Reason.Contains(term));
			}
			var total = await query.CountAsync(ct);
			var size = Math.Clamp(pageSize, 1, 100);
			var rows = await query.OrderByDescending(h => h.Until == null || h.Until >= day).ThenByDescending(h => h.CreatedAt).Skip((Math.Max(1, page) - 1) * size).Take(size).ToListAsync(ct);
			var custIds = rows.Select(r => r.CustomerId).Distinct().ToList();
			var names = (await _db.Customers.AsNoTracking().Where(c => c.CompanyID == companyId && custIds.Contains(c.ID)).Select(c => new { c.ID, c.Name, c.NameEn }).ToListAsync(ct))
				.ToDictionary(c => c.ID, c => EmployeeNames.Arabic ? c.Name : DisplayName.Or(c.NameEn, c.Name));
			return (rows.Select(h => new DunningHoldRow(h.ID, h.CustomerId, names.GetValueOrDefault(h.CustomerId) ?? ("#" + h.CustomerId), h.Reason, h.Until,
				h.Until == null || h.Until >= day, h.CreatedBy, h.CreatedAt)).ToList(), total);
		}

		public async Task<DunningRefusal?> SaveHoldAsync(int companyId, int? customerId, string? reason, DateTime? until, DateTime today, int? actorId, CancellationToken ct = default)
		{
			if (actorId is not > 0) return new(null, MsgNoActor);
			if (customerId is not > 0) return new("customerId", MsgCustomer);
			if (string.IsNullOrWhiteSpace(reason)) return new("reason", MsgReason);
			if (until != null && until.Value.Date < today.Date) return new("until", MsgUntilPast);
			var cid = customerId.Value;
			if (!await _db.Customers.AsNoTracking().AnyAsync(c => c.ID == cid && c.CompanyID == companyId, ct)) return new("customerId", MsgCustomer);
			var row = await _db.DunningHolds.FirstOrDefaultAsync(h => h.CompanyID == companyId && h.CustomerId == cid, ct);
			if (row == null) { row = new DunningHold { CompanyID = companyId, CustomerId = cid }; _db.DunningHolds.Add(row); }
			row.Reason = Clip(reason, 200)!; row.Until = until?.Date; row.CreatedBy = actorId.Value; row.CreatedAt = DateTime.UtcNow;
			await _db.SaveChangesAsync(ct);
			return null;
		}

		/// Lifting a hold ends it yesterday: the row (who held, why, until when) stays as the record.
		public async Task<DunningRefusal?> LiftHoldAsync(int companyId, int holdId, DateTime today, int? actorId, CancellationToken ct = default)
		{
			if (actorId is not > 0) return new(null, MsgNoActor);
			var end = today.Date.AddDays(-1);
			var moved = await _db.DunningHolds.Where(h => h.ID == holdId && h.CompanyID == companyId && (h.Until == null || h.Until >= today.Date))
				.ExecuteUpdateAsync(s => s.SetProperty(h => h.Until, (DateTime?)end), ct);
			return moved == 1 ? null : new(null, MsgHoldNotFound);
		}

		/// A failed reminder always says why (CK_DunningLetters_Failed): a provider that gave no reason still gets one.
		public static string? FailReason(string status, string? error)
		{
			if (status == DunningStatuses.Failed && string.IsNullOrWhiteSpace(error)) error = MsgNoReason;
			return error is { Length: > 400 } ? error[..400] : error;
		}

		private static string? Clip(string? s, int max)
		{
			if (string.IsNullOrWhiteSpace(s)) return null;
			var t = s.Trim();
			return t.Length > max ? t[..max] : t;
		}
	}

	/// The daily run (DocumentExpiryHostedService, once per company): sends what is due where the company turned
	/// automatic reminders on, and does nothing anywhere else.
	public sealed class DunningFollowUp
	{
		private readonly IDunningService _dunning;
		public DunningFollowUp(IDunningService dunning) { _dunning = dunning; }

		public Task<DunningSendSummary?> RunAsync(int companyId, CancellationToken ct = default) =>
			_dunning.AutoRunAsync(companyId, DateTime.Today, ct);
	}
}
