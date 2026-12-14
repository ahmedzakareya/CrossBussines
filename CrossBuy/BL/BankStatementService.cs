using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// ACCOUNTING PHASE 1 (ACCOUNTING-GAPS-BRIEF item 9): bank statement import and matching. No live bank link.
	//
	// Import : an Excel or CSV file in the template's five columns (date, description, reference, withdrawal, deposit),
	//          or an MT940 file as banks send it (its opening and closing balances come with it). The upload only
	//          REVIEWS; the confirm checks the rows again on the server and stores the statement in one transaction.
	//          A line already stored in an earlier statement of the same bank (same date, amount and reference) is
	//          skipped, and the same statement cannot be imported twice (a hash of its lines, unique per bank).
	// Match  : one statement line ↔ one POSTED ledger line of the bank's GL account (UNIQUE in the database). The
	//          automatic rules: the same signed amount, an entry date within ± n days, and, when several ledger lines
	//          fit, the one whose entry carries the statement's reference. A tie that the rules cannot settle is left
	//          for a person, who picks from the ledger lines of the same amount. A match can be undone while the
	//          statement is open. Reversed entries and their reversals never reach the bank, so they are not offered.
	// Journal: a line the ledger does not have (a bank charge, interest, a transfer nobody recorded) becomes a journal
	//          against the account the person chooses, suggested from the last line with the same description. It is
	//          posted through JournalEntryService (a draft above the approval threshold) and matched in the same
	//          transaction; a draft is matched by the rules once it is posted.
	// Close  : every line matched, the earlier statements of the bank closed first; it writes the existing
	//          BankReconciliation (statement closing balance against the cleared ledger lines) and locks the matches.

	public static class BankStatementColumns
	{
		public static readonly IReadOnlyList<string> All = new[] { "Date", "Description", "Reference", "Withdrawal", "Deposit" };
		public const int Date = 0, Description = 1, Reference = 2, Withdrawal = 3, Deposit = 4;
	}

	/// A statement as read from its file, before any check: the rows in the template's five columns.
	public sealed class BankStatementFile
	{
		public string Format { get; init; } = BankStatementFormats.Excel;
		public List<LedgerImportCells> Rows { get; init; } = new();
		public decimal? Opening { get; init; }
		public decimal? Closing { get; init; }
		/// MT940 :25: — the account the bank says the statement is for.
		public string? Account { get; init; }
	}

	public sealed class BankStatementReview
	{
		public string Format { get; init; } = BankStatementFormats.Excel;
		public List<LedgerImportRow> Rows { get; init; } = new();
		public List<LedgerImportIssue> Blockers { get; } = new();
		public int Decimals { get; set; } = 3;
		public decimal? Opening { get; set; }
		public decimal? Closing { get; set; }
		public string? Account { get; set; }
		public decimal MoneyIn { get; set; }
		public decimal MoneyOut { get; set; }
		public DateTime? From { get; set; }
		public DateTime? To { get; set; }
		public string? Hash { get; set; }
		public int OkRows => Rows.Count(r => r.Ok);
		public int ErrorRows => Rows.Count(r => r.IsError);
		/// Lines already stored in an earlier statement of this bank: shown, not imported.
		public int DuplicateRows => Rows.Count(r => r.Skipped);
		public bool CanApply => Blockers.Count == 0 && ErrorRows == 0 && OkRows > 0;
	}

	public sealed record BankStatementRefusal(string? Field, string Message, params object[] Args);

	/// A statement line as the matching rules see it.
	public sealed record MatchStatementLine(int Id, DateTime Date, decimal Amount, string? Reference);

	/// A posted ledger line of the bank's GL account that no statement line has taken yet. Amount = debit − credit,
	/// so it has the bank's sign: money into the account is positive on both sides.
	public sealed record LedgerMatchLine(int LineId, int EntryId, string? EntryNo, DateTime Date, decimal Amount, string? EntryText, string? LineText)
	{
		public string Text => $"{EntryNo} {EntryText} {LineText}";
	}

	public sealed class BankStatementLineView
	{
		public int Id { get; set; }
		public int RowNo { get; set; }
		public DateTime ValueDate { get; set; }
		public decimal Amount { get; set; }
		public string? Reference { get; set; }
		public string? Description { get; set; }
		public int? LedgerLineId { get; set; }
		public string? MatchKind { get; set; }
		public int? EntryId { get; set; }
		public string? EntryNo { get; set; }
		public DateTime? EntryDate { get; set; }
		public bool IsMatched => LedgerLineId != null;
	}

	public sealed class JournalHistoryRow
	{
		public string? Description { get; set; }
		public int AccountId { get; set; }
	}

	public sealed class BankStatementPage
	{
		public BankStatement Statement { get; init; } = new();
		public string BankName { get; init; } = "";
		public string? BankNameEn { get; init; }
		public List<BankStatementLineView> Lines { get; init; } = new();
		/// Unmatched line id → ledger lines of the same amount, nearest date first (at most CandidateLimit).
		public Dictionary<int, List<LedgerMatchLine>> Candidates { get; init; } = new();
		/// Unmatched line id → the account used the last time a line with the same description became a journal.
		public Dictionary<int, int> Suggestions { get; init; } = new();
		/// An earlier statement of the same bank is still open: this one cannot be closed before it.
		public bool EarlierOpen { get; init; }
		public bool IsClosed => Statement.BankReconciliationId != null;
		public int Matched => Lines.Count(l => l.IsMatched);
		public int Unmatched => Lines.Count(l => !l.IsMatched);
	}

	public sealed class BankStatementListRow
	{
		public int Id { get; set; }
		public int BankAccountId { get; set; }
		public string BankName { get; set; } = "";
		public string? BankNameEn { get; set; }
		public string FileName { get; set; } = "";
		public string Format { get; set; } = "";
		public DateTime PeriodFrom { get; set; }
		public DateTime PeriodTo { get; set; }
		public decimal? ClosingBalance { get; set; }
		public int LineCount { get; set; }
		public int Matched { get; set; }
		public bool IsClosed { get; set; }
		public DateTime CreatedAt { get; set; }
	}

	public sealed record BankStatementImportResult(BankStatementRefusal? Refusal, int? StatementId, int Imported, int AutoMatched);
	public sealed record BankStatementJournalResult(BankStatementRefusal? Refusal, int? EntryId, bool Posted);
	public sealed record BankStatementCloseResult(BankStatementRefusal? Refusal, int? ReconciliationId, decimal Difference);

	public interface IBankStatementService
	{
		byte[] Template(Func<string, string> t, bool rtl);
		Task<BankStatementReview> ReviewAsync(int companyId, int? bankAccountId, BankStatementFile file, decimal? opening, decimal? closing, CancellationToken ct = default);
		Task<(BankStatementReview Review, BankStatementImportResult Result)> ImportAsync(int companyId, int? bankAccountId, BankStatementFile file, string fileName,
			decimal? opening, decimal? closing, int days, int? employeeId, CancellationToken ct = default);
		Task<(int Total, List<BankStatementListRow> Rows)> ListAsync(int companyId, string? q, int? bankAccountId, int page, int size, CancellationToken ct = default);
		Task<BankStatementPage?> GetAsync(int companyId, int id, CancellationToken ct = default);
		Task<(BankStatementRefusal? Refusal, int Matched)> AutoMatchAsync(int companyId, int id, int days, int? employeeId, CancellationToken ct = default);
		Task<BankStatementRefusal?> MatchAsync(int companyId, int lineId, int? ledgerLineId, int? employeeId, CancellationToken ct = default);
		Task<BankStatementRefusal?> UnmatchAsync(int companyId, int lineId, CancellationToken ct = default);
		Task<BankStatementJournalResult> JournalAsync(int companyId, int lineId, int? accountId, int? costCentreId, string? description, int? employeeId, CancellationToken ct = default);
		Task<BankStatementCloseResult> CloseAsync(int companyId, int id, decimal? closing, int? employeeId, CancellationToken ct = default);
		Task<BankStatementRefusal?> RemoveAsync(int companyId, int id, CancellationToken ct = default);
	}

	public sealed class BankStatementService : IBankStatementService
	{
		public const int DefaultDays = 3;
		public const int MaxDays = 15;
		public const int CandidateLimit = 20;
		public const int ReferenceMax = 100;
		public const int DescriptionMax = 400;
		/// How far before the statement the screen looks for ledger lines a person may match by hand (cheques written
		/// in one month often reach the bank in the next).
		public const int LookBackDays = 60;

		// ---- messages (resource keys); the row messages shared with the ledger import are LedgerImportService.Msg* ----
		public const string MsgBankMissing = "Choose the bank account";
		public const string MsgBankInactive = "This bank account is inactive";
		public const string MsgForeignBank = "Statements of foreign-currency bank accounts cannot be matched yet: the ledger does not keep each line's foreign amount";
		public const string MsgWrongAccount = "The file is for account {0}, not for the bank account chosen";
		public const string MsgBothSides = "A line cannot be both a withdrawal and a deposit";
		public const string MsgNoAmount = "The line has neither a withdrawal nor a deposit";
		public const string MsgDoesNotAddUp = "The statement does not add up: opening {0} + deposits {1} − withdrawals {2} = {3}, but the closing balance is {4}";
		public const string MsgBalanceDecimals = "The balance {0} has more than {1} decimal places";
		public const string MsgSameFile = "This statement was already imported for this bank account";
		public const string MsgAllDuplicates = "Every line of this file is already in an earlier statement of this bank account";
		public const string MsgUnreadable = "The file could not be read: use the Excel or CSV template of this screen, or an MT940 file from the bank";
		public const string MsgWrongType = "Choose an Excel (.xlsx), CSV (.csv) or MT940 (.sta, .940, .txt) file";
		public const string MsgNotFound = "The statement was not found";
		public const string MsgLineNotFound = "The statement line was not found";
		public const string MsgClosed = "The statement is closed: its matches are part of a saved reconciliation";
		public const string MsgAlreadyMatched = "This line is already matched";
		public const string MsgNotMatched = "This line is not matched";
		public const string MsgChooseLedgerLine = "Choose the ledger line that matches";
		public const string MsgLedgerLineTaken = "That ledger line is no longer available: it was matched to another line or is not a posted line of this bank";
		public const string MsgAmountDiffers = "The ledger line is {0} and the statement line is {1}: a match needs the same amount";
		public const string MsgChooseAccount = "Choose the account of the other side";
		public const string MsgAccountNotFound = "The account was not found";
		public const string MsgAccountHeading = "This is a heading account and does not accept postings";
		public const string MsgAccountInactive = "This account is inactive";
		public const string MsgAccountIsBank = "The other side cannot be the bank's own account";
		public const string MsgCostCentreRequired = "This account requires a cost centre";
		public const string MsgCostCentreNotFound = "The cost centre was not found";
		public const string MsgProjectRequired = "This account requires a project: record this line on the journal screen and it will be matched";
		public const string MsgJournalFailed = "The journal could not be saved: {0}";
		public const string MsgClosingMissing = "Enter the closing balance shown on the statement";
		public const string MsgCloseUnmatched = "{0} lines are not matched yet: match each line or turn it into a journal before closing";
		public const string MsgEarlierOpen = "An earlier statement of this bank account is still open: close it first";
		public const string MsgCloseFailed = "The reconciliation could not be saved: {0}";
		public const string MsgRemoveMatched = "Undo the matches of this statement before removing it";
		public const string MsgDefaultDescription = "Bank statement line";

		public static readonly IReadOnlyList<string> AllMessages = new[]
		{
			MsgBankMissing, MsgBankInactive, MsgForeignBank, MsgWrongAccount, MsgBothSides, MsgNoAmount, MsgDoesNotAddUp, MsgBalanceDecimals,
			MsgSameFile, MsgAllDuplicates, MsgUnreadable, MsgWrongType, MsgNotFound, MsgLineNotFound, MsgClosed, MsgAlreadyMatched, MsgNotMatched,
			MsgChooseLedgerLine, MsgLedgerLineTaken, MsgAmountDiffers, MsgChooseAccount, MsgAccountNotFound, MsgAccountHeading, MsgAccountInactive,
			MsgAccountIsBank, MsgCostCentreRequired, MsgCostCentreNotFound, MsgProjectRequired, MsgJournalFailed, MsgClosingMissing, MsgCloseUnmatched,
			MsgEarlierOpen, MsgCloseFailed, MsgRemoveMatched, MsgDefaultDescription,
		};

		private readonly CrossDbContext _db;
		private readonly IBankService _banks;
		private readonly IJournalEntryService _journals;
		private readonly ICurrencyRounding _rounding;
		private readonly ICurrencyService _currency;

		public BankStatementService(CrossDbContext db, IBankService banks, IJournalEntryService journals, ICurrencyRounding rounding, ICurrencyService currency)
		{ _db = db; _banks = banks; _journals = journals; _rounding = rounding; _currency = currency; }

		// ================================================================ reading files (pure)

		public static readonly string[] Extensions = { ".xlsx", ".csv", ".txt", ".sta", ".940", ".mt940" };

		/// The statement in a file, or null when it cannot be read. The extension says how to read it; a .txt is read as
		/// MT940 when it carries MT940 tags and as CSV otherwise.
		public static BankStatementFile? ReadFile(byte[] bytes, string fileName)
		{
			var ext = Path.GetExtension(fileName ?? "").ToLowerInvariant();
			if (ext == ".xlsx")
			{
				using var ms = new MemoryStream(bytes);
				var rows = LedgerImportService.ParseColumns(ms, BankStatementColumns.All.Count);
				return rows == null ? null : new BankStatementFile { Format = BankStatementFormats.Excel, Rows = rows };
			}
			if (!Extensions.Contains(ext)) return null;
			var text = Decode(bytes);
			if (LooksLikeMt940(text)) return ParseMt940(text);
			if (ext is ".csv" or ".txt")
			{
				var rows = ParseCsv(text);
				return rows == null ? null : new BankStatementFile { Format = BankStatementFormats.Csv, Rows = rows };
			}
			return null;
		}

		/// UTF-8 (with or without its mark); a file that is not valid UTF-8 is read as Arabic Windows (1256), which is
		/// what Excel writes when it saves a CSV on an Arabic machine.
		public static string Decode(byte[] bytes)
		{
			try { return new UTF8Encoding(false, true).GetString(bytes).TrimStart('﻿'); }
			catch (DecoderFallbackException)
			{
				Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
				return Encoding.GetEncoding(1256).GetString(bytes);
			}
		}

		public static bool LooksLikeMt940(string text) => Regex.IsMatch(text, @"(^|\n)\s*:20:") && text.Contains(":61:");

		/// CSV rows in the template's five columns: the header on the first line, the delimiter (comma, semicolon or
		/// tab) taken from it, quoted fields with "" for a quote. Null when the first line has no delimiter at all.
		public static List<LedgerImportCells>? ParseCsv(string text)
		{
			text = text.TrimStart('﻿');
			var first = text.Split('\n')[0];
			var delim = new[] { ',', ';', '\t' }.OrderByDescending(c => first.Count(x => x == c)).First();
			if (!first.Contains(delim)) return null;

			var records = new List<List<string>>();
			var field = new StringBuilder(); var rec = new List<string>(); bool quoted = false;
			for (int i = 0; i < text.Length; i++)
			{
				char c = text[i];
				if (quoted)
				{
					if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
					else if (c == '"') quoted = false;
					else field.Append(c);
				}
				else if (c == '"' && field.Length == 0) quoted = true;
				else if (c == delim) { rec.Add(field.ToString()); field.Clear(); }
				else if (c == '\n' || c == '\r')
				{
					if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
					rec.Add(field.ToString()); field.Clear(); records.Add(rec); rec = new();
				}
				else field.Append(c);
			}
			if (field.Length > 0 || rec.Count > 0) { rec.Add(field.ToString()); records.Add(rec); }

			int n = BankStatementColumns.All.Count;
			var rows = new List<LedgerImportCells>();
			for (int r = 1; r < records.Count && rows.Count < LedgerImportService.MaxRows; r++)
			{
				var cells = new string?[n];
				for (int c = 0; c < n; c++) cells[c] = LedgerImportService.Clean(records[r].ElementAtOrDefault(c));
				if (cells.All(x => x == null)) continue;
				rows.Add(new LedgerImportCells(r + 1, cells));
			}
			return rows;
		}

		private static readonly Regex TagRx = new(@"^:(\d{2}[A-Z]?):(.*)$", RegexOptions.Compiled);
		private static readonly Regex BalanceRx = new(@"^([CD])(\d{6})([A-Z]{3})(\d+(?:,\d*)?)", RegexOptions.Compiled);
		// :61: value date, optional entry date, mark (C, D, RC, RD), optional funds code, amount, type code,
		// the customer's reference, the bank's reference after //, and supplementary details on the next line
		private static readonly Regex LineRx = new(@"^(\d{6})(\d{4})?(RC|RD|C|D)([A-Z])?(\d+,\d*)(?:[NSF][A-Z0-9]{3})?([^/\n]*)(?://([^\n]*))?(?:\n([\s\S]*))?$", RegexOptions.Compiled);

		/// An MT940 statement. Several statement blocks in one file (pages) are read as one: the first opening balance
		/// and the last closing balance. Null when the text has no statement line.
		public static BankStatementFile? ParseMt940(string text)
		{
			var tags = new List<(string Tag, string Value)>();
			foreach (var raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
			{
				var line = raw.TrimEnd();
				var block4 = line.IndexOf("{4:", StringComparison.Ordinal);
				if (block4 >= 0) line = line[(block4 + 3)..];
				else if (line.StartsWith('{')) continue;
				if (line.Length == 0 || line.StartsWith("-}") || line == "-") continue;
				var m = TagRx.Match(line);
				if (m.Success) tags.Add((m.Groups[1].Value, m.Groups[2].Value));
				else if (tags.Count > 0) tags[^1] = (tags[^1].Tag, tags[^1].Value + "\n" + line);
			}
			if (!tags.Any(t => t.Tag == "61")) return null;

			decimal? opening = null, closing = null; string? account = null;
			var rows = new List<LedgerImportCells>();
			for (int i = 0; i < tags.Count; i++)
			{
				var (tag, value) = tags[i];
				switch (tag)
				{
					case "25": account ??= LedgerImportService.Clean(value); break;
					case "60F" or "60M": opening ??= Balance(value); break;
					case "62F" or "62M": closing = Balance(value) ?? closing; break;
					case "61":
					{
						var m = LineRx.Match(value);
						string?[] cells;
						if (!m.Success) cells = new string?[] { null, value.Replace('\n', ' '), null, null, null };   // shown with its error
						else
						{
							var date = Yymmdd(m.Groups[1].Value);
							var amount = decimal.Parse(m.Groups[5].Value.Replace(',', '.').TrimEnd('.'), CultureInfo.InvariantCulture);
							var mark = m.Groups[3].Value;
							bool money_in = mark is "C" or "RD";
							var custRef = LedgerImportService.Clean(m.Groups[6].Value);
							if (string.Equals(custRef, "NONREF", StringComparison.OrdinalIgnoreCase)) custRef = null;
							var reference = custRef ?? LedgerImportService.Clean(m.Groups[7].Value);
							var info = i + 1 < tags.Count && tags[i + 1].Tag == "86" ? tags[i + 1].Value : m.Groups[8].Value;
							var amt = amount.ToString("0.##########", CultureInfo.InvariantCulture);
							cells = new string?[] { date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? m.Groups[1].Value, Info(info), reference,
								money_in ? null : amt, money_in ? amt : null };
						}
						rows.Add(new LedgerImportCells(rows.Count + 1, cells));
						break;
					}
				}
				if (rows.Count >= LedgerImportService.MaxRows) break;
			}
			return new BankStatementFile { Format = BankStatementFormats.Mt940, Rows = rows, Opening = opening, Closing = closing, Account = account };
		}

		private static decimal? Balance(string v)
		{
			var m = BalanceRx.Match(v.Trim());
			if (!m.Success) return null;
			var a = decimal.Parse(m.Groups[4].Value.Replace(',', '.').TrimEnd('.'), CultureInfo.InvariantCulture);
			return m.Groups[1].Value == "D" ? -a : a;
		}

		private static DateTime? Yymmdd(string s) =>
			DateTime.TryParseExact("20" + s, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

		/// :86: free text: the structured sub-field marks (?20, ?21...) and line breaks become spaces.
		private static string? Info(string? v) =>
			LedgerImportService.Clean(Regex.Replace(Regex.Replace(v ?? "", @"\?\d{2}", " "), @"\s+", " "));

		// ================================================================ checking rows (pure)

		public static decimal Signed(LedgerImportRow r) =>
			LedgerImportService.ParseAmount(r.Cells[BankStatementColumns.Deposit]).Value - LedgerImportService.ParseAmount(r.Cells[BankStatementColumns.Withdrawal]).Value;

		public static List<LedgerImportRow> CheckRows(IReadOnlyList<LedgerImportCells> cells, int dp)
		{
			var rows = new List<LedgerImportRow>();
			foreach (var c in cells)
			{
				var r = LedgerImportService.NewRow(c, BankStatementColumns.All.Count);
				var d = r.Cells[BankStatementColumns.Date];
				if (d == null) r.Issues.Add(new(LedgerImportService.MsgDateMissing));
				else if (LedgerImportService.ParseDate(d) == null) r.Issues.Add(new(LedgerImportService.MsgBadDate, d));
				int before = r.Issues.Count;
				LedgerImportService.Amount(r, r.Cells[BankStatementColumns.Withdrawal], dp, out var w);
				LedgerImportService.Amount(r, r.Cells[BankStatementColumns.Deposit], dp, out var dep);
				if (r.Issues.Count == before)
				{
					if (w > 0 && dep > 0) r.Issues.Add(new(MsgBothSides));
					else if (w == 0 && dep == 0) r.Issues.Add(new(MsgNoAmount));
				}
				var rf = r.Cells[BankStatementColumns.Reference];
				if (rf != null && rf.Length > ReferenceMax) r.Issues.Add(new(LedgerImportService.MsgTooLong, rf[..30] + "…", ReferenceMax));
				var ds = r.Cells[BankStatementColumns.Description];
				if (ds != null && ds.Length > DescriptionMax) r.Issues.Add(new(LedgerImportService.MsgTooLong, ds[..30] + "…", DescriptionMax));
				rows.Add(r);
			}
			return rows;
		}

		/// Upper-case letters and digits only (Arabic-Indic digits made Western), so "chq 00123" and "CHQ-00123" agree.
		public static string NormRef(string? s)
		{
			if (string.IsNullOrWhiteSpace(s)) return "";
			var b = new StringBuilder();
			foreach (var ch in LedgerImportService.NormDigits(s).ToUpperInvariant()) if (char.IsLetterOrDigit(ch)) b.Append(ch);
			return b.ToString();
		}

		/// The key that says two lines are the same bank transaction: date, signed amount, reference.
		public static string DuplicateKey(DateTime date, decimal amount, string? reference) =>
			$"{date:yyyyMMdd}|{amount.ToString("0.####", CultureInfo.InvariantCulture)}|{NormRef(reference)}";

		/// The statement's identity: a hash of its lines (date, amount, reference, description), not of the file's bytes,
		/// so the same statement saved again, or in another format, is still recognised.
		public static string Hash(IEnumerable<LedgerImportRow> okRows)
		{
			var b = new StringBuilder();
			foreach (var r in okRows)
				b.Append(DuplicateKey(LedgerImportService.ParseDate(r.Cells[BankStatementColumns.Date])!.Value, Signed(r), r.Cells[BankStatementColumns.Reference]))
				 .Append('|').Append(r.Cells[BankStatementColumns.Description]).Append('\n');
			return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(b.ToString()))).ToLowerInvariant();
		}

		/// Does the MT940 :25: account name the chosen bank? Its account number's digits, or its IBAN, must appear in it.
		/// A bank card with neither has nothing to compare, and passes.
		public static bool AccountMatches(string? statementAccount, string? accountNumber, string? iban)
		{
			if (string.IsNullOrWhiteSpace(statementAccount)) return true;
			var st = NormRef(statementAccount);
			var digits = new string(st.Where(char.IsDigit).ToArray());
			var num = new string(NormRef(accountNumber).Where(char.IsDigit).ToArray());
			var ib = NormRef(iban);
			if (num.Length < 4 && ib.Length < 8) return true;
			return (num.Length >= 4 && digits.Contains(num)) || (ib.Length >= 8 && (st.Contains(ib) || ib.Contains(st)));
		}

		// ================================================================ matching rules (pure)

		/// Statement line id → ledger line id, for the lines the rules settle without a doubt.
		///  1. candidates: the same signed amount and an entry date within ± days;
		///  2. several candidates and a reference of 3+ characters: keep those whose entry or line text carries it (or
		///     its longest run of 4+ digits, the cheque number);
		///  3. repeatedly: statement lines that want exactly the same set of ledger lines, as many lines as the set
		///     holds, are paired in date order, unless another open line would be left with nothing but that set.
		/// Anything else stays open for a person.
		public static Dictionary<int, int> AutoMatch(IReadOnlyList<MatchStatementLine> statement, IReadOnlyList<LedgerMatchLine> ledger, int days)
		{
			var result = new Dictionary<int, int>();
			var taken = new HashSet<int>();
			var byAmount = ledger.GroupBy(l => l.Amount).ToDictionary(g => g.Key, g => g.ToList());
			var cands = new Dictionary<int, List<LedgerMatchLine>>();
			foreach (var s in statement)
			{
				var list = byAmount.TryGetValue(s.Amount, out var g) ? g.Where(l => Math.Abs((l.Date.Date - s.Date.Date).Days) <= days).ToList() : new();
				var rf = NormRef(s.Reference);
				if (list.Count > 1 && rf.Length >= 3)
				{
					// the whole reference, or its cheque number: the bank writes "CHQ-00123", the ledger "cheque 00123"
					var digits = Regex.Matches(rf, @"\d{4,}").Select(m => m.Value).OrderByDescending(x => x.Length).FirstOrDefault();
					var withRef = list.Where(l => NormRef(l.Text) is var t && (t.Contains(rf) || (digits != null && t.Contains(digits)))).ToList();
					if (withRef.Count > 0) list = withRef;
				}
				if (list.Count > 0) cands[s.Id] = list;
			}

			for (bool progress = true; progress;)
			{
				progress = false;
				var open = statement.Where(s => !result.ContainsKey(s.Id) && cands.ContainsKey(s.Id))
					.Select(s => (S: s, Left: cands[s.Id].Where(l => !taken.Contains(l.LineId)).ToList()))
					.Where(x => x.Left.Count > 0).ToList();
				foreach (var grp in open.GroupBy(x => string.Join(",", x.Left.Select(l => l.LineId).OrderBy(i => i))))
				{
					var members = grp.OrderBy(x => x.S.Date).ThenBy(x => x.S.Id).ToList();
					var set = members[0].Left.OrderBy(l => l.Date).ThenBy(l => l.LineId).ToList();
					if (members.Count != set.Count || set.Any(l => taken.Contains(l.LineId))) continue;
					var ids = set.Select(l => l.LineId).ToHashSet();
					var memberIds = members.Select(m => m.S.Id).ToHashSet();
					// another open line whose every remaining option is in this set: the pairing is not certain
					if (open.Any(o => !memberIds.Contains(o.S.Id) && !result.ContainsKey(o.S.Id) && o.Left.All(l => ids.Contains(l.LineId)))) continue;
					for (int i = 0; i < members.Count; i++) { result[members[i].S.Id] = set[i].LineId; taken.Add(set[i].LineId); }
					progress = true;
				}
			}
			return result;
		}

		/// The description reduced to its words (digits, dates and amounts dropped), for remembering which account a
		/// recurring line (a monthly charge, the same transfer) went to. Null when fewer than three letters remain.
		public static string? SuggestKey(string? description)
		{
			if (string.IsNullOrWhiteSpace(description)) return null;
			var b = new StringBuilder();
			foreach (var ch in description.ToUpperInvariant())
				b.Append(char.IsLetter(ch) ? ch : ' ');
			var key = Regex.Replace(b.ToString(), @"\s+", " ").Trim();
			return key.Count(char.IsLetter) >= 3 ? key : null;
		}

		// ================================================================ template

		public byte[] Template(Func<string, string> t, bool rtl)
		{
			using var wb = new XLWorkbook();
			var ws = wb.Worksheets.Add(LedgerImportService.SheetName(t("Bank statement")));
			ws.RightToLeft = rtl;
			for (int c = 0; c < BankStatementColumns.All.Count; c++)
			{
				var cell = ws.Cell(1, c + 1);
				cell.Value = t(BankStatementColumns.All[c]);
				cell.Style.Font.Bold = true;
				cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#0E4A9E");
				cell.Style.Font.FontColor = XLColor.White;
			}
			ws.Column(1).Style.NumberFormat.Format = "yyyy-mm-dd";
			ws.Columns(4, 5).Style.NumberFormat.Format = "#,##0.000";
			ws.Column(1).Width = 14; ws.Column(2).Width = 44; ws.Column(3).Width = 22; ws.Columns(4, 5).Width = 16;
			ws.SheetView.FreezeRows(1);

			var help = wb.Worksheets.Add(LedgerImportService.SheetName(t("How to fill")));
			help.RightToLeft = rtl;
			var lines = new[]
			{
				t("One row for each line of the bank statement, in the order the bank shows them."),
				t("Date: the value date of the line, written as yyyy-mm-dd."),
				t("Withdrawal: money that left the account. Deposit: money that came in. Fill one of the two, as a positive number."),
				t("Reference: the cheque number or the bank's reference, if any. It helps the automatic matching."),
				t("The closing balance is entered on the screen when you upload; it is checked against the lines."),
			};
			for (int i = 0; i < lines.Length; i++) help.Cell(i + 1, 1).Value = lines[i];
			help.Column(1).Width = 110;
			using var ms = new MemoryStream();
			wb.SaveAs(ms);
			return ms.ToArray();
		}

		// ================================================================ company reads (each one names the company)

		internal IQueryable<BankAccount> BanksQuery(int companyId) =>
			_db.BankAccounts.AsNoTracking().Where(b => b.CompanyID == companyId);

		internal IQueryable<BankStatement> StatementsQuery(int companyId) =>
			_db.BankStatements.Where(s => s.CompanyID == companyId);

		internal IQueryable<BankStatementLine> LinesQuery(int companyId) =>
			_db.BankStatementLines.Where(l => l.CompanyID == companyId);

		/// What this bank's earlier statements already hold, by duplicate key, between two dates.
		internal IQueryable<BankStatementLine> StoredLinesQuery(int companyId, int bankAccountId, DateTime since, DateTime until) =>
			from l in _db.BankStatementLines.AsNoTracking()
			join s in _db.BankStatements.AsNoTracking() on l.BankStatementId equals s.ID
			where s.CompanyID == companyId && l.CompanyID == companyId && s.BankAccountId == bankAccountId && l.ValueDate >= since && l.ValueDate <= until
			select l;

		/// Posted ledger lines of the bank's GL account between two dates that no statement line holds, that no earlier
		/// manual reconciliation of this bank cleared, and that are not part of a reversed pair (a reversed entry and its
		/// reversal never reached the bank).
		/// Filtered on the tables before the projection (EF cannot translate a Where over a constructed record): pass
		/// onlyLineId to ask about one ledger line; null dates mean no bound.
		internal IQueryable<LedgerMatchLine> AvailableLedgerQuery(int companyId, int bankAccountId, int glAccountId, DateTime? since, DateTime? until, int? onlyLineId = null) =>
			from l in _db.JournalEntryLines.AsNoTracking()
			join e in _db.JournalEntries.AsNoTracking() on l.JournalEntryId equals e.ID
			where e.CompanyID == companyId && e.Status == "Posted" && l.AccountId == glAccountId
				&& (since == null || e.EntryDate >= since) && (until == null || e.EntryDate <= until)
				&& (onlyLineId == null || l.ID == onlyLineId)
				&& !_db.JournalEntries.Any(o => o.CompanyID == companyId && o.ReversedByEntryId == e.ID)
				&& !_db.BankStatementLines.Any(s => s.JournalEntryLineId == l.ID)
				&& !(from rl in _db.BankReconciliationLines
					 join r in _db.BankReconciliations on rl.BankReconciliationId equals r.ID
					 where r.CompanyID == companyId && r.BankAccountId == bankAccountId && rl.Cleared && rl.JournalEntryLineId == l.ID
					 select rl.ID).Any()
			orderby e.EntryDate, l.ID
			select new LedgerMatchLine(l.ID, e.ID, e.EntryNo, e.EntryDate, l.Debit - l.Credit, e.Description, l.Description);

		/// The account on the other side of each journal made from one of this bank's statement lines, newest first.
		internal IQueryable<JournalHistoryRow> JournalHistoryQuery(int companyId, int bankAccountId) =>
			from s in _db.BankStatementLines.AsNoTracking()
			join st in _db.BankStatements.AsNoTracking() on s.BankStatementId equals st.ID
			join l in _db.JournalEntryLines.AsNoTracking() on s.JournalEntryLineId equals l.ID
			join o in _db.JournalEntryLines.AsNoTracking() on l.JournalEntryId equals o.JournalEntryId
			where st.CompanyID == companyId && s.CompanyID == companyId && st.BankAccountId == bankAccountId && s.MatchKind == BankMatchKinds.Journal && o.ID != l.ID
			orderby s.MatchedAt descending
			select new JournalHistoryRow { Description = s.Description, AccountId = o.AccountId };

		// ================================================================ review and import

		public async Task<BankStatementReview> ReviewAsync(int companyId, int? bankAccountId, BankStatementFile file, decimal? opening, decimal? closing, CancellationToken ct = default)
		{
			var bank = bankAccountId is int bid ? await BanksQuery(companyId).FirstOrDefaultAsync(b => b.ID == bid, ct) : null;
			int functional = await _currency.GetFunctionalCurrencyIdAsync(companyId, null);
			int dp = await _rounding.DecimalsAsync(companyId, null);
			var review = new BankStatementReview
			{
				Format = file.Format, Rows = CheckRows(file.Rows, dp), Decimals = dp,
				// the bank's own balances, when the file carries them, win over what was typed
				Opening = file.Opening ?? opening, Closing = file.Closing ?? closing, Account = file.Account,
			};
			if (bank == null) review.Blockers.Add(new(MsgBankMissing));
			else
			{
				if (!bank.IsActive) review.Blockers.Add(new(MsgBankInactive));
				if (bank.CurrencyId is int cur && cur != functional) review.Blockers.Add(new(MsgForeignBank));
				if (!AccountMatches(file.Account, bank.AccountNumber, bank.IBAN)) review.Blockers.Add(new(MsgWrongAccount, file.Account!));
			}
			if (review.Rows.Count == 0) { review.Blockers.Add(new(LedgerImportService.MsgNothingToImport)); return review; }
			foreach (var b in new[] { review.Opening, review.Closing })
				if (b is decimal v && LedgerImportService.DecimalPlaces(v) > dp) review.Blockers.Add(new(MsgBalanceDecimals, Num(v), dp));

			var ok = review.Rows.Where(r => r.Ok).ToList();
			if (ok.Count == 0) return review;
			review.MoneyIn = ok.Sum(r => Math.Max(Signed(r), 0m));
			review.MoneyOut = ok.Sum(r => Math.Max(-Signed(r), 0m));
			review.From = ok.Min(r => LedgerImportService.ParseDate(r.Cells[0])!.Value);
			review.To = ok.Max(r => LedgerImportService.ParseDate(r.Cells[0])!.Value);
			review.Hash = Hash(ok);
			if (review.ErrorRows == 0 && review.Opening is decimal o && review.Closing is decimal c && o + review.MoneyIn - review.MoneyOut != c)
				review.Blockers.Add(new(MsgDoesNotAddUp, Num(o), Num(review.MoneyIn), Num(review.MoneyOut), Num(o + review.MoneyIn - review.MoneyOut), Num(c)));
			if (bank == null) return review;

			if (await StatementsQuery(companyId).AnyAsync(s => s.BankAccountId == bank.ID && s.FileHash == review.Hash, ct))
				review.Blockers.Add(new(MsgSameFile));
			// a line already in an earlier statement (overlapping periods) is skipped, as many times as it is stored
			var stored = (await StoredLinesQuery(companyId, bank.ID, review.From.Value, review.To.Value)
					.Select(l => new { l.ValueDate, l.Amount, l.Reference }).ToListAsync(ct))
				.GroupBy(l => DuplicateKey(l.ValueDate, l.Amount, l.Reference)).ToDictionary(g => g.Key, g => g.Count());
			foreach (var r in ok)
			{
				var key = DuplicateKey(LedgerImportService.ParseDate(r.Cells[0])!.Value, Signed(r), r.Cells[BankStatementColumns.Reference]);
				if (stored.TryGetValue(key, out var n) && n > 0) { r.Skipped = true; stored[key] = n - 1; }
			}
			if (review.OkRows == 0 && review.DuplicateRows > 0 && !review.Blockers.Any(b => b.Message == MsgSameFile))
				review.Blockers.Add(new(MsgAllDuplicates));
			return review;
		}

		private static string Num(decimal v) => v.ToString("#,##0.###", CultureInfo.InvariantCulture);

		public async Task<(BankStatementReview Review, BankStatementImportResult Result)> ImportAsync(int companyId, int? bankAccountId, BankStatementFile file, string fileName,
			decimal? opening, decimal? closing, int days, int? employeeId, CancellationToken ct = default)
		{
			var review = await ReviewAsync(companyId, bankAccountId, file, opening, closing, ct);
			if (!review.CanApply) return (review, new(new(null, LedgerImportService.MsgFileChanged), null, 0, 0));
			var lines = review.Rows.Where(r => r.Ok).ToList();

			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var st = new BankStatement
			{
				CompanyID = companyId, BankAccountId = bankAccountId!.Value, Format = file.Format,
				FileName = Path.GetFileName(fileName ?? "").Length is > 0 and var len ? Path.GetFileName(fileName!)[..Math.Min(len, 260)] : "statement",
				FileHash = review.Hash!, PeriodFrom = review.From!.Value, PeriodTo = review.To!.Value,
				OpeningBalance = review.Opening, ClosingBalance = review.Closing, LineCount = lines.Count,
				CreatedBy = employeeId, CreatedAt = DateTime.UtcNow,
			};
			_db.BankStatements.Add(st);
			int no = 0;
			foreach (var r in lines)
				_db.BankStatementLines.Add(new BankStatementLine
				{
					CompanyID = companyId, Statement = st, RowNo = ++no, ValueDate = LedgerImportService.ParseDate(r.Cells[0])!.Value, Amount = Signed(r),
					Reference = r.Cells[BankStatementColumns.Reference], Description = r.Cells[BankStatementColumns.Description],
				});
			try { await _db.SaveChangesAsync(ct); }
			catch (DbUpdateException ex) when (IsUniqueViolation(ex))
			{
				await tx.RollbackAsync();
				return (review, new(new(null, MsgSameFile), null, 0, 0));
			}
			int matched = await AutoMatchCoreAsync(companyId, st, Math.Clamp(days, 0, MaxDays), employeeId, ct);
			await tx.CommitAsync();
			return (review, new(null, st.ID, lines.Count, matched));
		}

		private static bool IsUniqueViolation(DbUpdateException ex) =>
			ex.InnerException is Microsoft.Data.SqlClient.SqlException s && (s.Number == 2601 || s.Number == 2627);

		// ================================================================ the statement screen

		public async Task<(int Total, List<BankStatementListRow> Rows)> ListAsync(int companyId, string? q, int? bankAccountId, int page, int size, CancellationToken ct = default)
		{
			var query = from s in StatementsQuery(companyId).AsNoTracking()
						join b in BanksQuery(companyId) on s.BankAccountId equals b.ID
						select new { s, b };
			if (bankAccountId is int bid) query = query.Where(x => x.s.BankAccountId == bid);
			if (LedgerImportService.Clean(q) is string term)
				query = query.Where(x => x.s.FileName.Contains(term) || x.b.BankName.Contains(term) || (x.b.BankNameEn != null && x.b.BankNameEn.Contains(term)));
			int total = await query.CountAsync(ct);
			var rows = await query.OrderByDescending(x => x.s.PeriodTo).ThenByDescending(x => x.s.ID)
				.Skip((Math.Max(page, 1) - 1) * size).Take(size)
				.Select(x => new BankStatementListRow
				{
					Id = x.s.ID, BankAccountId = x.s.BankAccountId, BankName = x.b.BankName, BankNameEn = x.b.BankNameEn, FileName = x.s.FileName,
					Format = x.s.Format, PeriodFrom = x.s.PeriodFrom, PeriodTo = x.s.PeriodTo, ClosingBalance = x.s.ClosingBalance,
					LineCount = x.s.LineCount, IsClosed = x.s.BankReconciliationId != null, CreatedAt = x.s.CreatedAt,
					Matched = _db.BankStatementLines.Count(l => l.BankStatementId == x.s.ID && l.CompanyID == companyId && l.JournalEntryLineId != null),
				}).ToListAsync(ct);
			return (total, rows);
		}

		public async Task<BankStatementPage?> GetAsync(int companyId, int id, CancellationToken ct = default)
		{
			var st = await StatementsQuery(companyId).AsNoTracking().FirstOrDefaultAsync(s => s.ID == id, ct);
			if (st == null) return null;
			var bank = await BanksQuery(companyId).FirstAsync(b => b.ID == st.BankAccountId, ct);
			var lines = await (from l in LinesQuery(companyId).AsNoTracking()
							   where l.BankStatementId == id
							   join jl in _db.JournalEntryLines.AsNoTracking() on l.JournalEntryLineId equals (int?)jl.ID into jls
							   from jl in jls.DefaultIfEmpty()
							   join e in _db.JournalEntries.AsNoTracking() on jl.JournalEntryId equals e.ID into es
							   from e in es.DefaultIfEmpty()
							   orderby l.RowNo
							   select new BankStatementLineView
							   {
								   Id = l.ID, RowNo = l.RowNo, ValueDate = l.ValueDate, Amount = l.Amount, Reference = l.Reference, Description = l.Description,
								   LedgerLineId = l.JournalEntryLineId, MatchKind = l.MatchKind,
								   EntryId = e == null ? null : e.ID, EntryNo = e == null ? null : e.EntryNo, EntryDate = e == null ? null : e.EntryDate,
							   }).ToListAsync(ct);

			var candidates = new Dictionary<int, List<LedgerMatchLine>>();
			var suggestions = new Dictionary<int, int>();
			bool closed = st.BankReconciliationId != null;
			var open = lines.Where(l => !l.IsMatched).ToList();
			if (!closed && open.Count > 0)
			{
				var ledger = await AvailableLedgerQuery(companyId, bank.ID, bank.GlAccountId, st.PeriodFrom.AddDays(-LookBackDays), st.PeriodTo.AddDays(31)).ToListAsync(ct);
				var byAmount = ledger.GroupBy(l => l.Amount).ToDictionary(g => g.Key, g => g.ToList());
				foreach (var l in open)
					if (byAmount.TryGetValue(l.Amount, out var g))
						candidates[l.Id] = g.OrderBy(x => Math.Abs((x.Date - l.ValueDate).Days)).ThenBy(x => x.Date).Take(CandidateLimit).ToList();

				var history = new Dictionary<string, int>();
				foreach (var h in await JournalHistoryQuery(companyId, bank.ID).Take(500).ToListAsync(ct))
					if (SuggestKey(h.Description) is string k) history.TryAdd(k, h.AccountId);
				foreach (var l in open)
					if (SuggestKey(l.Description) is string k && history.TryGetValue(k, out var acc)) suggestions[l.Id] = acc;
			}
			bool earlierOpen = !closed && await StatementsQuery(companyId).AnyAsync(s => s.BankAccountId == st.BankAccountId && s.ID != st.ID
				&& s.BankReconciliationId == null && s.PeriodTo < st.PeriodTo, ct);
			return new BankStatementPage
			{
				Statement = st, BankName = bank.BankName, BankNameEn = bank.BankNameEn, Lines = lines,
				Candidates = candidates, Suggestions = suggestions, EarlierOpen = earlierOpen,
			};
		}

		// ================================================================ matching

		public async Task<(BankStatementRefusal? Refusal, int Matched)> AutoMatchAsync(int companyId, int id, int days, int? employeeId, CancellationToken ct = default)
		{
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var st = await StatementsQuery(companyId).FirstOrDefaultAsync(s => s.ID == id, ct);
			if (st == null) return (new(null, MsgNotFound), 0);
			if (st.BankReconciliationId != null) return (new(null, MsgClosed), 0);
			int n;
			try { n = await AutoMatchCoreAsync(companyId, st, Math.Clamp(days, 0, MaxDays), employeeId, ct); }
			catch (DbUpdateException ex) when (IsUniqueViolation(ex)) { await tx.RollbackAsync(); return (new(null, MsgLedgerLineTaken), 0); }
			await tx.CommitAsync();
			return (null, n);
		}

		private async Task<int> AutoMatchCoreAsync(int companyId, BankStatement st, int days, int? employeeId, CancellationToken ct)
		{
			var bank = await BanksQuery(companyId).FirstAsync(b => b.ID == st.BankAccountId, ct);
			var open = await LinesQuery(companyId).Where(l => l.BankStatementId == st.ID && l.JournalEntryLineId == null).ToListAsync(ct);
			if (open.Count == 0) return 0;
			var ledger = await AvailableLedgerQuery(companyId, bank.ID, bank.GlAccountId, st.PeriodFrom.AddDays(-days), st.PeriodTo.AddDays(days)).ToListAsync(ct);
			var pairs = AutoMatch(open.Select(l => new MatchStatementLine(l.ID, l.ValueDate, l.Amount, l.Reference)).ToList(), ledger, days);
			var now = DateTime.UtcNow;
			foreach (var l in open)
				if (pairs.TryGetValue(l.ID, out var ledgerId))
				{ l.JournalEntryLineId = ledgerId; l.MatchKind = BankMatchKinds.Auto; l.MatchedAt = now; l.MatchedBy = employeeId; }
			await _db.SaveChangesAsync(ct);
			return pairs.Count;
		}

		public async Task<BankStatementRefusal?> MatchAsync(int companyId, int lineId, int? ledgerLineId, int? employeeId, CancellationToken ct = default)
		{
			if (ledgerLineId is not int lid) return new("ledgerLineId", MsgChooseLedgerLine);
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var (line, st, refusal) = await OpenLineAsync(companyId, lineId, ct);
			if (refusal != null) return refusal;
			if (line!.JournalEntryLineId != null) return new(null, MsgAlreadyMatched);
			var bank = await BanksQuery(companyId).FirstAsync(b => b.ID == st!.BankAccountId, ct);
			var ledger = await AvailableLedgerQuery(companyId, bank.ID, bank.GlAccountId, null, null, lid).FirstOrDefaultAsync(ct);
			if (ledger == null) return new("ledgerLineId", MsgLedgerLineTaken);
			if (ledger.Amount != line.Amount) return new("ledgerLineId", MsgAmountDiffers, Num(ledger.Amount), Num(line.Amount));
			line.JournalEntryLineId = lid; line.MatchKind = BankMatchKinds.Manual; line.MatchedAt = DateTime.UtcNow; line.MatchedBy = employeeId;
			try { await _db.SaveChangesAsync(ct); }
			catch (DbUpdateException ex) when (IsUniqueViolation(ex)) { await tx.RollbackAsync(); return new("ledgerLineId", MsgLedgerLineTaken); }
			await tx.CommitAsync();
			return null;
		}

		public async Task<BankStatementRefusal?> UnmatchAsync(int companyId, int lineId, CancellationToken ct = default)
		{
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var (line, _, refusal) = await OpenLineAsync(companyId, lineId, ct);
			if (refusal != null) return refusal;
			if (line!.JournalEntryLineId == null) return new(null, MsgNotMatched);
			line.JournalEntryLineId = null; line.MatchKind = null; line.MatchedAt = null; line.MatchedBy = null;
			await _db.SaveChangesAsync(ct);
			await tx.CommitAsync();
			return null;
		}

		/// The line and its statement, tracked; refused when either is missing or the statement is closed.
		private async Task<(BankStatementLine? Line, BankStatement? Statement, BankStatementRefusal? Refusal)> OpenLineAsync(int companyId, int lineId, CancellationToken ct)
		{
			var line = await LinesQuery(companyId).FirstOrDefaultAsync(l => l.ID == lineId, ct);
			if (line == null) return (null, null, new(null, MsgLineNotFound));
			var st = await StatementsQuery(companyId).FirstOrDefaultAsync(s => s.ID == line.BankStatementId, ct);
			if (st == null) return (null, null, new(null, MsgLineNotFound));
			if (st.BankReconciliationId != null) return (null, null, new(null, MsgClosed));
			return (line, st, null);
		}

		// ================================================================ a journal from an unmatched line

		public async Task<BankStatementJournalResult> JournalAsync(int companyId, int lineId, int? accountId, int? costCentreId, string? description, int? employeeId, CancellationToken ct = default)
		{
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var (line, st, refusal) = await OpenLineAsync(companyId, lineId, ct);
			if (refusal != null) return new(refusal, null, false);
			if (line!.JournalEntryLineId != null) return new(new(null, MsgAlreadyMatched), null, false);
			if (accountId is not int aid) return new(new("accountId", MsgChooseAccount), null, false);
			var bank = await BanksQuery(companyId).FirstAsync(b => b.ID == st!.BankAccountId, ct);
			var acc = await _db.Accounts.AsNoTracking().Where(a => a.ID == aid && a.CompanyID == companyId)
				.Select(a => new { a.ID, a.IsPostable, a.IsActive, a.RequireCostCenter, a.RequireProject }).FirstOrDefaultAsync(ct);
			if (acc == null) return new(new("accountId", MsgAccountNotFound), null, false);
			if (!acc.IsPostable) return new(new("accountId", MsgAccountHeading), null, false);
			if (!acc.IsActive) return new(new("accountId", MsgAccountInactive), null, false);
			if (acc.ID == bank.GlAccountId) return new(new("accountId", MsgAccountIsBank), null, false);
			if (acc.RequireProject) return new(new("accountId", MsgProjectRequired), null, false);
			if (costCentreId is int cc && !await _db.CostCenters.AsNoTracking().AnyAsync(c => c.ID == cc && c.CompanyID == companyId && c.IsActive, ct))
				return new(new("costCentreId", MsgCostCentreNotFound), null, false);
			if (acc.RequireCostCenter && costCentreId == null) return new(new("costCentreId", MsgCostCentreRequired), null, false);

			var amount = Math.Abs(line.Amount);
			bool moneyIn = line.Amount > 0;
			var text = LedgerImportService.Clean(description) ?? line.Description ?? line.Reference ?? MsgDefaultDescription;
			if (text.Length > DescriptionMax) text = text[..DescriptionMax];
			var input = new JournalEntryInput
			{
				CompanyID = companyId, EntryDate = line.ValueDate, JournalType = "Manual", Description = text,
				Lines = new()
				{
					new JournalLineInput { AccountId = bank.GlAccountId, Debit = moneyIn ? amount : 0m, Credit = moneyIn ? 0m : amount, Description = line.Reference },
					new JournalLineInput { AccountId = acc.ID, Debit = moneyIn ? 0m : amount, Credit = moneyIn ? amount : 0m, CostCenterId = costCentreId, Description = text },
				},
			};
			// the same rule as the manual journal screen: above the threshold an entry waits for the chief accountant
			bool post = !(await AccountingApproval.DecideJournalAsync(_db, companyId, AccountingApproval.JournalAct.CreateAndPost, amount, employeeId, employeeId, ct)).ForceDraft;
			var (ok, err, entry) = post ? await _journals.CreateAndPostAsync(input, employeeId) : await _journals.CreateDraftAsync(input, employeeId);
			if (!ok || entry == null) { await tx.RollbackAsync(); return new(new(null, MsgJournalFailed, err ?? ""), null, false); }
			if (post)
			{
				var bankLine = await _db.JournalEntryLines.AsNoTracking().Where(l => l.JournalEntryId == entry.ID && l.AccountId == bank.GlAccountId).Select(l => l.ID).FirstAsync(ct);
				line.JournalEntryLineId = bankLine; line.MatchKind = BankMatchKinds.Journal; line.MatchedAt = DateTime.UtcNow; line.MatchedBy = employeeId;
				await _db.SaveChangesAsync(ct);
			}
			await tx.CommitAsync();
			return new(null, entry.ID, post);
		}

		// ================================================================ closing and removing

		public async Task<BankStatementCloseResult> CloseAsync(int companyId, int id, decimal? closing, int? employeeId, CancellationToken ct = default)
		{
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var st = await StatementsQuery(companyId).FirstOrDefaultAsync(s => s.ID == id, ct);
			if (st == null) return new(new(null, MsgNotFound), null, 0);
			if (st.BankReconciliationId != null) return new(new(null, MsgClosed), null, 0);
			// the file's own closing balance is the bank's word; a typed one is used only when the file had none
			var balance = st.ClosingBalance ?? closing;
			if (balance == null) return new(new("closingBalance", MsgClosingMissing), null, 0);
			int dp = await _rounding.DecimalsAsync(companyId, null);
			if (LedgerImportService.DecimalPlaces(balance.Value) > dp) return new(new("closingBalance", MsgBalanceDecimals, Num(balance.Value), dp), null, 0);
			int unmatched = await LinesQuery(companyId).CountAsync(l => l.BankStatementId == id && l.JournalEntryLineId == null, ct);
			if (unmatched > 0) return new(new(null, MsgCloseUnmatched, unmatched), null, 0);
			if (await StatementsQuery(companyId).AnyAsync(s => s.BankAccountId == st.BankAccountId && s.ID != st.ID && s.BankReconciliationId == null && s.PeriodTo < st.PeriodTo, ct))
				return new(new(null, MsgEarlierOpen), null, 0);

			// cleared = what earlier reconciliations cleared + every ledger line any statement of this bank matched
			var (_, _, view) = await _banks.GetReconciliationViewAsync(companyId, st.BankAccountId, st.PeriodTo);
			var matched = (await (from l in LinesQuery(companyId).AsNoTracking()
								  join s in StatementsQuery(companyId).AsNoTracking() on l.BankStatementId equals s.ID
								  where s.BankAccountId == st.BankAccountId && l.JournalEntryLineId != null
								  select l.JournalEntryLineId!.Value).ToListAsync(ct)).ToHashSet();
			var cleared = view.Where(l => l.Cleared || matched.Contains(l.LineId)).Select(l => l.LineId).ToList();
			var (ok, err, reconId) = await _banks.ReconcileAsync(companyId, st.BankAccountId, st.PeriodTo, balance.Value, cleared);
			if (!ok || reconId == null) { await tx.RollbackAsync(); return new(new(null, MsgCloseFailed, err ?? ""), null, 0); }
			st.ClosingBalance = balance; st.BankReconciliationId = reconId; st.ClosedAt = DateTime.UtcNow; st.ClosedBy = employeeId;
			await _db.SaveChangesAsync(ct);
			var diff = await _db.BankReconciliations.AsNoTracking().Where(r => r.ID == reconId && r.CompanyID == companyId).Select(r => r.Difference).FirstAsync(ct);
			await tx.CommitAsync();
			return new(null, reconId, diff);
		}

		/// A statement imported by mistake can be removed while it is open and nothing in it is matched: it is a copy of
		/// the bank's file, not a record of ours, and nothing points at it.
		public async Task<BankStatementRefusal?> RemoveAsync(int companyId, int id, CancellationToken ct = default)
		{
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var st = await StatementsQuery(companyId).FirstOrDefaultAsync(s => s.ID == id, ct);
			if (st == null) return new(null, MsgNotFound);
			if (st.BankReconciliationId != null) return new(null, MsgClosed);
			var lines = await LinesQuery(companyId).Where(l => l.BankStatementId == id).ToListAsync(ct);
			if (lines.Any(l => l.JournalEntryLineId != null)) return new(null, MsgRemoveMatched);
			_db.BankStatementLines.RemoveRange(lines);
			_db.BankStatements.Remove(st);
			await _db.SaveChangesAsync(ct);
			await tx.CommitAsync();
			return null;
		}
	}
}
