using System.Globalization;
using ClosedXML.Excel;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// ==========================================================================================
	// ACCOUNTING PHASE 1 (item 5): Excel import of the chart of accounts, the opening balances and journals.
	//
	// Three steps, nothing stored in between (the HR bank-details pattern):
	//   1. the template (headers, and for opening balances every account that can take one);
	//   2. the upload: the workbook is read in memory, EVERY row is checked and the review shows each row with its own
	//      reasons in red under it. Nothing is written;
	//   3. the confirm: the rows come back from the page and are checked AGAIN from the start. One error anywhere and
	//      nothing is written: an import is all or nothing, inside one transaction, so half a chart or half a journal
	//      batch never reaches the ledger.
	//
	// The writers are the existing ones: accounts through IChartOfAccountsService.CreateAsync, opening balances through
	// IOpeningBalanceService.PostGlAsync (one entry, the difference to the opening-balance account), journals through
	// IJournalEntryService (draft, or post with the approval threshold that the manual journal screen applies).
	//
	// Messages are English sentences used as resource keys, with arguments (file convention of this module's services);
	// the controller and the view translate them.
	// ==========================================================================================
	public static class LedgerImportKinds
	{
		public const string Accounts = "accounts";
		public const string Opening = "opening";
		public const string Journals = "journals";
		public static readonly IReadOnlyList<string> All = new[] { Accounts, Opening, Journals };
		public static string Norm(string? k) => All.Contains((k ?? "").Trim().ToLowerInvariant()) ? k!.Trim().ToLowerInvariant() : Accounts;

		/// The columns of each kind's sheet, by position. The header text is the translated key.
		public static IReadOnlyList<string> Columns(string kind) => Norm(kind) switch
		{
			Opening => new[] { "Account code", "Account name", "Debit", "Credit", "Cost centre code" },
			Journals => new[] { "Entry No.", "Date", "Description", "Account code", "Debit", "Credit", "Cost centre code", "Line description" },
			_ => new[] { "Account code", "Arabic name", "English name", "Account type", "Parent account code", "Postable", "Cost centre required", "Cash-flow category" },
		};
	}

	public sealed record LedgerImportIssue(string Message, params object[] Args);

	/// One row as read from the file (and as sent back by the confirm): its sheet row number and its cells as text.
	public sealed record LedgerImportCells(int RowNo, string?[] Cells);

	public sealed class LedgerImportRow
	{
		public int RowNo { get; init; }
		public string?[] Cells { get; init; } = Array.Empty<string>();
		public List<LedgerImportIssue> Issues { get; } = new();
		/// A row with no amount in an opening-balance sheet: listed by the template, not part of the import.
		public bool Skipped { get; set; }
		public bool Ok => Issues.Count == 0 && !Skipped;
		public bool IsError => Issues.Count > 0;
	}

	public sealed class LedgerImportReview
	{
		public string Kind { get; init; } = LedgerImportKinds.Accounts;
		public List<LedgerImportRow> Rows { get; init; } = new();
		/// Problems with the whole import rather than one row (locked opening balances, a closed period...).
		public List<LedgerImportIssue> Blockers { get; } = new();
		public int Decimals { get; set; } = 2;
		public decimal Debit { get; set; }
		public decimal Credit { get; set; }
		/// Journals: how many entries the rows make.
		public int Entries { get; set; }
		public int OkRows => Rows.Count(r => r.Ok);
		public int ErrorRows => Rows.Count(r => r.IsError);
		public bool CanApply => Blockers.Count == 0 && ErrorRows == 0 && OkRows > 0;
	}

	public sealed record LedgerImportResult(LedgerImportIssue? Refusal, int Created, int Posted, int Drafts, int? FirstEntryId);

	/// An account as the import checks it: its code, whether it takes postings, what it requires, its type code.
	public sealed record LedgerAccount(int ID, string Code, bool IsPostable, bool IsActive, bool RequireCostCenter, bool RequireProject, string? TypeCode);

	public interface ILedgerImportService
	{
		Task<byte[]> TemplateAsync(int companyId, string kind, Func<string, string> t, bool rtl, CancellationToken ct = default);
		Task<LedgerImportReview> ReviewAsync(int companyId, string kind, IReadOnlyList<LedgerImportCells> rows, DateTime? cutoff, CancellationToken ct = default);
		Task<(LedgerImportReview Review, LedgerImportResult Result)> ApplyAsync(int companyId, string kind, IReadOnlyList<LedgerImportCells> rows, DateTime? cutoff, bool post, int? employeeId, CancellationToken ct = default);
	}

	public sealed class LedgerImportService : ILedgerImportService
	{
		public const int MaxRows = 5000;
		public const string OpeningEquityCode = "3301";   // the account OpeningBalanceService posts the difference to

		// ---- messages (resource keys) ----
		public const string MsgCodeMissing = "The account code is missing";
		public const string MsgTooLong = "{0} is longer than {1} characters";
		public const string MsgCodeExists = "Code {0} already exists in the chart of accounts";
		public const string MsgDuplicateInFile = "{0} appears more than once in the file";
		public const string MsgNameMissing = "The Arabic name is missing";
		public const string MsgUnknownType = "Unknown account type {0}: use ASSET, LIAB, EQUITY, REV or EXP";
		public const string MsgYesNo = "Write yes or no under {0}";
		public const string MsgUnknownCashFlow = "Unknown cash-flow category {0}: use Operating, Investing or Financing";
		public const string MsgParentMissing = "Parent account {0} is neither in the chart of accounts nor in the file";
		public const string MsgParentPostable = "Parent account {0} accepts postings: a parent must be a heading account";
		public const string MsgOwnParent = "An account cannot be its own parent";
		public const string MsgParentLoop = "The chain of parent accounts loops back to this account";
		public const string MsgHasChildren = "Account {0} has child accounts in the file, so it cannot accept postings";
		public const string MsgParentType = "The account type differs from parent account {0} ({1})";
		public const string MsgAccountMissing = "The account code is missing";
		public const string MsgAccountUnknown = "Account {0} is not in the chart of accounts";
		public const string MsgAccountHeading = "Account {0} is a heading account and does not accept postings";
		public const string MsgAccountInactive = "Account {0} is inactive";
		public const string MsgControlAccount = "Account {0} is a customer or supplier control account: enter its opening through customer and supplier opening balances";
		public const string MsgInventoryAccount = "Account {0} is an inventory account: enter it through opening stock";
		public const string MsgEquityAccount = "Account {0} is the opening-balance account itself: it takes the difference automatically";
		public const string MsgAlreadyOpened = "Account {0} already has an opening balance";
		public const string MsgBadAmount = "{0} is not a valid amount";
		public const string MsgNegative = "Amounts are entered as positive numbers in their own column";
		public const string MsgTooManyDecimals = "{0} has more than {1} decimal places";
		public const string MsgBothSides = "A line cannot be both a debit and a credit";
		public const string MsgNoAmount = "The line has neither a debit nor a credit";
		public const string MsgCostCentreUnknown = "Cost centre {0} was not found";
		public const string MsgCostCentreRequired = "Account {0} requires a cost centre";
		public const string MsgProjectRequired = "Account {0} requires a project: enter this entry on the journal screen";
		public const string MsgEntryMissing = "The entry number is missing";
		public const string MsgBadDate = "{0} is not a valid date: write it as yyyy-mm-dd";
		public const string MsgDateMissing = "The date is missing";
		public const string MsgEntryDates = "All lines of entry {0} must carry the same date";
		public const string MsgEntryOneLine = "Entry {0} needs at least two lines";
		public const string MsgEntryUnbalanced = "Entry {0} is not balanced: debit {1}, credit {2}";
		public const string MsgNoPeriod = "No fiscal period covers {0}";
		public const string MsgPeriodClosed = "The fiscal period of {0} is closed";
		public const string MsgCutoffMissing = "Choose the cut-off date of the opening balances";
		public const string MsgCutoffFixed = "The opening balances are dated {0}: use the same cut-off date";
		public const string MsgOpeningLocked = "The opening balances are locked: nothing can be added";
		public const string MsgNoEquityAccount = "The opening-balance account (3301) does not exist";
		public const string MsgNothingToImport = "The file has no rows to import";
		public const string MsgFileChanged = "The rows no longer pass the checks: upload the file again";
		public const string MsgEntryFailed = "Entry {0} could not be saved: {1}";
		public const string MsgAccountFailed = "Account {0} could not be created: {1}";

		public static readonly IReadOnlyList<string> AllMessages = new[]
		{
			MsgCodeMissing, MsgTooLong, MsgCodeExists, MsgDuplicateInFile, MsgNameMissing, MsgUnknownType, MsgYesNo, MsgUnknownCashFlow,
			MsgParentMissing, MsgParentPostable, MsgOwnParent, MsgParentLoop, MsgHasChildren, MsgParentType, MsgAccountUnknown, MsgAccountHeading,
			MsgAccountInactive, MsgControlAccount, MsgInventoryAccount, MsgEquityAccount, MsgAlreadyOpened, MsgBadAmount, MsgNegative,
			MsgTooManyDecimals, MsgBothSides, MsgNoAmount, MsgCostCentreUnknown, MsgCostCentreRequired, MsgProjectRequired, MsgEntryMissing,
			MsgBadDate, MsgDateMissing, MsgEntryDates, MsgEntryOneLine, MsgEntryUnbalanced, MsgNoPeriod, MsgPeriodClosed, MsgCutoffMissing,
			MsgCutoffFixed, MsgOpeningLocked, MsgNoEquityAccount, MsgNothingToImport, MsgFileChanged, MsgEntryFailed, MsgAccountFailed,
		};

		private const int CodeMax = 40, NameMax = 200, TextMax = 500;
		private static readonly string[] TypeCodes = { "ASSET", "LIAB", "EQUITY", "REV", "EXP" };
		private static readonly string[] CashFlows = { "Operating", "Investing", "Financing" };

		private readonly CrossDbContext _db;
		private readonly IChartOfAccountsService _coa;
		private readonly IOpeningBalanceService _opening;
		private readonly IJournalEntryService _journals;
		private readonly IFiscalPeriodService _periods;
		private readonly ICurrencyRounding _rounding;

		public LedgerImportService(CrossDbContext db, IChartOfAccountsService coa, IOpeningBalanceService opening, IJournalEntryService journals,
			IFiscalPeriodService periods, ICurrencyRounding rounding)
		{ _db = db; _coa = coa; _opening = opening; _journals = journals; _periods = periods; _rounding = rounding; }

		// ================================================================ cell reading (pure)

		/// Western digits for Arabic-Indic and Persian ones, and the Arabic decimal and thousands marks.
		public static string NormDigits(string s)
		{
			var b = new System.Text.StringBuilder(s.Length);
			foreach (var c in s)
			{
				if (c >= '٠' && c <= '٩') b.Append((char)('0' + (c - '٠')));
				else if (c >= '۰' && c <= '۹') b.Append((char)('0' + (c - '۰')));
				else if (c == '٫') b.Append('.');
				else if (c == '٬') b.Append(',');
				else b.Append(c);
			}
			return b.ToString();
		}

		public static string? Clean(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();

		/// A blank cell is zero. Thousands separators are allowed; a minus sign, brackets or letters are not.
		public static (bool Ok, decimal Value) ParseAmount(string? v)
		{
			var s = Clean(v);
			if (s == null) return (true, 0m);
			s = NormDigits(s).Replace(",", "").Replace(" ", "");
			if (s.StartsWith('(') && s.EndsWith(')')) s = "-" + s[1..^1];
			return decimal.TryParse(s, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var d) ? (true, d) : (false, 0m);
		}

		/// The decimal places a value really uses: 1.500 uses 1, 2.0 uses 0 (dividing by 1.000… drops trailing zeros).
		public static int DecimalPlaces(decimal d) => (decimal.GetBits(d / 1.000000000000000000000000000000000m)[3] >> 16) & 0xFF;

		private static readonly string[] DateFormats = { "yyyy-MM-dd", "yyyy/MM/dd", "yyyy-M-d", "yyyy/M/d", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy", "d-M-yyyy" };
		public static DateTime? ParseDate(string? v)
		{
			var s = Clean(v);
			if (s == null) return null;
			s = NormDigits(s);
			if (s.Length > 10 && (s[10] == ' ' || s[10] == 'T')) s = s[..10];
			return DateTime.TryParseExact(s, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.Date : null;
		}

		/// null = not a yes/no answer. A blank cell is null too; the caller decides its default.
		public static bool? ParseYesNo(string? v)
		{
			var s = Clean(v)?.ToLowerInvariant();
			return s switch
			{
				null => null,
				"yes" or "y" or "1" or "true" or "x" or "نعم" or "oui" => true,
				"no" or "n" or "0" or "false" or "لا" or "non" => false,
				_ => null,
			};
		}

		/// The rows of an uploaded workbook: the first sheet, the header on row 1, the columns by position. A number cell
		/// is read as its value (not as the text Excel shows, which may be rounded); a date cell as yyyy-MM-dd.
		/// Null when the file is not a readable workbook.
		public static List<LedgerImportCells>? Parse(Stream file, string kind) => ParseColumns(file, LedgerImportKinds.Columns(kind).Count);

		/// The same reader for any sheet whose first n columns are read by position (the bank statement import uses it too).
		public static List<LedgerImportCells>? ParseColumns(Stream file, int n)
		{
			try
			{
				using var wb = new XLWorkbook(file);
				var ws = wb.Worksheets.First();
				var rows = new List<LedgerImportCells>();
				foreach (var row in ws.RowsUsed().Skip(1).Take(MaxRows))
				{
					var cells = new string?[n];
					for (int c = 0; c < n; c++)
					{
						var cell = row.Cell(c + 1);
						var v = cell.Value;
						cells[c] = v.IsNumber ? ((decimal)v.GetNumber()).ToString("0.##########", CultureInfo.InvariantCulture)
							: v.IsDateTime ? v.GetDateTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
							: Clean(cell.GetFormattedString());
					}
					if (cells.All(x => x == null)) continue;
					rows.Add(new LedgerImportCells(row.RowNumber(), cells));
				}
				return rows;
			}
			catch (Exception ex) when (ex is not OperationCanceledException) { return null; }
		}

		// ================================================================ template

		/// Excel refuses : \\ / ? * [ ] in a sheet name and more than 31 characters; a translation may hold either.
		public static string SheetName(string s)
		{
			var clean = new string(s.Where(ch => ch is not (':' or '\\' or '/' or '?' or '*' or '[' or ']')).ToArray()).Trim().Trim('\'');
			if (clean.Length > 31) clean = clean[..31].TrimEnd();
			return clean.Length == 0 ? "Sheet" : clean;
		}

		public async Task<byte[]> TemplateAsync(int companyId, string kind, Func<string, string> t, bool rtl, CancellationToken ct = default)
		{
			kind = LedgerImportKinds.Norm(kind);
			using var wb = new XLWorkbook();
			var ws = wb.AddWorksheet(SheetName(t(kind == LedgerImportKinds.Opening ? "Opening balances" : kind == LedgerImportKinds.Journals ? "Journal entries" : "Chart of accounts")));
			ws.RightToLeft = rtl;
			var heads = LedgerImportKinds.Columns(kind);
			for (int c = 0; c < heads.Count; c++) ws.Cell(1, c + 1).Value = t(heads[c]);
			ws.Row(1).Style.Font.Bold = true;
			ws.Row(1).Style.Fill.BackgroundColor = XLColor.FromHtml("#E7F0FF");
			ws.SheetView.FreezeRows(1);

			if (kind == LedgerImportKinds.Opening)
			{
				var blocked = await BlockedOpeningAccountsAsync(companyId, ct);
				var opened = await OpenedCodesAsync(companyId, ct);
				var accs = await _db.Accounts.AsNoTracking().Where(a => a.CompanyID == companyId && a.IsPostable && a.IsActive)
					.OrderBy(a => a.Code).Select(a => new { a.ID, a.Code, a.Name, a.NameEn }).ToListAsync(ct);
				int r = 2;
				foreach (var a in accs.Where(a => !blocked.ContainsKey(a.ID) && !opened.Contains(a.Code)))
				{
					ws.Cell(r, 1).Value = a.Code;
					ws.Cell(r, 2).Value = rtl ? a.Name : DisplayName.Or(a.NameEn, a.Name);
					r++;
				}
				ws.Column(2).Style.Font.FontColor = XLColor.FromHtml("#6B7280");   // the name is for reading; it is not imported
			}
			// codes are text, never numbers: "1101" must not become 1101.0 and a leading zero must survive
			ws.Column(1).Style.NumberFormat.Format = "@";
			if (kind == LedgerImportKinds.Accounts) ws.Column(5).Style.NumberFormat.Format = "@";
			if (kind == LedgerImportKinds.Journals) { ws.Column(4).Style.NumberFormat.Format = "@"; ws.Column(2).Style.NumberFormat.Format = "yyyy-mm-dd"; }
			ws.Columns().AdjustToContents();
			foreach (var col in ws.ColumnsUsed()) if (col.Width < 16) col.Width = 16;

			// a second sheet that explains each column; it is never read back
			var help = wb.AddWorksheet(SheetName(t("How to fill")));
			help.RightToLeft = rtl;
			string[] lines = kind switch
			{
				LedgerImportKinds.Opening => new[]
				{
					"Fill the debit or the credit of each account that has a balance on the cut-off date; leave the others empty.",
					"The difference between the debits and the credits goes to the opening-balance account (3301).",
					"Customers, suppliers and stock are entered through their own opening screens, so their accounts are not listed.",
					"A cost centre is needed only where the account requires one; write its code.",
				},
				LedgerImportKinds.Journals => new[]
				{
					"Each row is one line. Rows with the same entry no. make one entry; every entry must balance.",
					"Write the date as yyyy-mm-dd. All lines of one entry carry the same date.",
					"Write the debit or the credit of a line, never both. Amounts are positive numbers.",
					"On the import screen choose whether the entries are saved as drafts or posted.",
				},
				_ => new[]
				{
					"One row per new account. The code must not already exist.",
					"Account type: ASSET, LIAB, EQUITY, REV or EXP.",
					"Parent account code: an account already in the chart or a row in this file. A parent is a heading account (Postable = no).",
					"Postable and Cost centre required: yes or no. An empty Postable means yes, unless the account has children in the file.",
					"Cash-flow category: Operating, Investing or Financing, or empty.",
				},
			};
			for (int i = 0; i < lines.Length; i++) help.Cell(i + 1, 1).Value = t(lines[i]);
			help.Column(1).Width = 110;
			help.Column(1).Style.Alignment.WrapText = true;

			using var ms = new MemoryStream();
			wb.SaveAs(ms);
			return ms.ToArray();
		}

		// ================================================================ review
		//
		// Each kind is read in two halves: the company's data is loaded first (every query filters the company on its
		// own), then a PURE check runs over the rows. The checks take plain dictionaries, so every rule is tested
		// without a database.

		public Task<LedgerImportReview> ReviewAsync(int companyId, string kind, IReadOnlyList<LedgerImportCells> rows, DateTime? cutoff, CancellationToken ct = default)
			=> LedgerImportKinds.Norm(kind) switch
			{
				LedgerImportKinds.Opening => ReviewOpeningAsync(companyId, rows, cutoff, ct),
				LedgerImportKinds.Journals => ReviewJournalsAsync(companyId, rows, ct),
				_ => ReviewAccountsAsync(companyId, rows, ct),
			};

		public static LedgerImportRow NewRow(LedgerImportCells c, int n)
		{
			var cells = new string?[n];
			for (int i = 0; i < n; i++) cells[i] = Clean(c.Cells.ElementAtOrDefault(i));
			return new LedgerImportRow { RowNo = c.RowNo, Cells = cells };
		}

		public static void Amount(LedgerImportRow row, string? cell, int dp, out decimal value)
		{
			var (ok, v) = ParseAmount(cell);
			value = 0m;
			if (!ok) { row.Issues.Add(new(MsgBadAmount, cell!)); return; }
			if (v < 0) { row.Issues.Add(new(MsgNegative)); return; }
			if (DecimalPlaces(v) > dp) { row.Issues.Add(new(MsgTooManyDecimals, cell!, dp)); return; }
			value = v;
		}

		private static string Iso(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

		/// What a period says about a date: null = open; otherwise the refusal.
		public static LedgerImportIssue? PeriodIssue(DateTime date, FiscalPeriod? p) =>
			p == null ? new(MsgNoPeriod, Iso(date)) : AccountingPeriodStatuses.BlocksPosting(p.Status) ? new(MsgPeriodClosed, Iso(date)) : null;

		private async Task<Dictionary<DateTime, LedgerImportIssue?>> PeriodsAsync(int companyId, IEnumerable<DateTime> dates)
		{
			var map = new Dictionary<DateTime, LedgerImportIssue?>();
			foreach (var d in dates.Distinct()) map[d] = PeriodIssue(d, await _periods.ResolveAsync(companyId, d));
			return map;
		}

		// ---- the company's data, each query filtered on the company by itself

		internal IQueryable<LedgerAccount> AccountsQuery(int companyId) =>
			_db.Accounts.AsNoTracking().Where(a => a.CompanyID == companyId)
				.Select(a => new LedgerAccount(a.ID, a.Code, a.IsPostable, a.IsActive, a.RequireCostCenter, a.RequireProject,
					_db.AccountTypes.Where(t => t.ID == a.AccountTypeId).Select(t => t.Code).FirstOrDefault()));

		// filtered on the TABLE, never on the projected record: EF cannot translate a Where over a constructed LedgerAccount
		internal IQueryable<int?> EquityQuery(int companyId) =>
			_db.Accounts.AsNoTracking().Where(a => a.CompanyID == companyId && a.Code == OpeningEquityCode).Select(a => (int?)a.ID);

		internal IQueryable<CostCenter> CostCentresQuery(int companyId) =>
			_db.CostCenters.AsNoTracking().Where(c => c.CompanyID == companyId && c.IsActive);

		internal IQueryable<string> OpenedQuery(int companyId) =>
			_db.OpeningBalances.AsNoTracking().Where(o => o.CompanyID == companyId && o.Kind == "GL").Select(o => o.EntityRef);

		internal IQueryable<int> CustomerControlsQuery(int companyId) => _db.Customers.AsNoTracking().Where(c => c.CompanyID == companyId).Select(c => c.ControlAccountId).Distinct();
		internal IQueryable<int> VendorControlsQuery(int companyId) => _db.Vendors.AsNoTracking().Where(v => v.CompanyID == companyId).Select(v => v.ControlAccountId).Distinct();
		internal IQueryable<int> InventoryAccountsQuery(int companyId) =>
			_db.ItemCategories.AsNoTracking().Where(c => c.CompanyID == companyId && c.InventoryAccountId != null).Select(c => c.InventoryAccountId!.Value).Distinct();

		private async Task<Dictionary<string, LedgerAccount>> AccountsByCodeAsync(int companyId, CancellationToken ct) =>
			ByCode(await AccountsQuery(companyId).ToListAsync(ct), a => a.Code);

		private async Task<Dictionary<string, int>> CostCentresByCodeAsync(int companyId, CancellationToken ct) =>
			ByCode((await CostCentresQuery(companyId).Select(c => new { c.ID, c.Code }).ToListAsync(ct)).Where(c => !string.IsNullOrWhiteSpace(c.Code)), c => c.Code)
				.ToDictionary(kv => kv.Key, kv => kv.Value.ID, StringComparer.OrdinalIgnoreCase);

		private async Task<HashSet<string>> OpenedCodesAsync(int companyId, CancellationToken ct) =>
			new((await OpenedQuery(companyId).ToListAsync(ct)).Where(x => x.StartsWith("acc:")).Select(x => x[4..]), StringComparer.OrdinalIgnoreCase);

		/// Accounts that may not take a general-ledger opening, with the reason.
		private async Task<Dictionary<int, string>> BlockedOpeningAccountsAsync(int companyId, CancellationToken ct)
		{
			var blocked = new Dictionary<int, string>();
			foreach (var id in await CustomerControlsQuery(companyId).ToListAsync(ct)) blocked[id] = MsgControlAccount;
			foreach (var id in await VendorControlsQuery(companyId).ToListAsync(ct)) blocked[id] = MsgControlAccount;
			foreach (var id in await InventoryAccountsQuery(companyId).ToListAsync(ct)) blocked.TryAdd(id, MsgInventoryAccount);
			var equity = await EquityQuery(companyId).FirstOrDefaultAsync(ct);
			if (equity != null) blocked[equity.Value] = MsgEquityAccount;
			return blocked;
		}

		private static Dictionary<string, T> ByCode<T>(IEnumerable<T> items, Func<T, string> code) =>
			items.GroupBy(x => code(x).Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

		// ---------------------------------------------------------------- chart of accounts

		private async Task<LedgerImportReview> ReviewAccountsAsync(int companyId, IReadOnlyList<LedgerImportCells> input, CancellationToken ct)
		{
			var review = new LedgerImportReview { Kind = LedgerImportKinds.Accounts };
			review.Rows.AddRange(input.Select(c => NewRow(c, 8)));
			CheckAccounts(review.Rows, await AccountsByCodeAsync(companyId, ct));
			return review;
		}

		/// Every rule for new accounts. `existing` is the company's chart by code.
		public static void CheckAccounts(IReadOnlyList<LedgerImportRow> rows, IReadOnlyDictionary<string, LedgerAccount> existing)
		{
			var codeCount = rows.Where(r => r.Cells[0] != null).GroupBy(r => r.Cells[0]!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
			var inFile = rows.Where(r => r.Cells[0] != null).GroupBy(r => r.Cells[0]!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
			var parentCodes = new HashSet<string>(rows.Where(r => r.Cells[4] != null).Select(r => r.Cells[4]!), StringComparer.OrdinalIgnoreCase);

			foreach (var r in rows)
			{
				var code = r.Cells[0]; var name = r.Cells[1]; var nameEn = r.Cells[2]; var type = r.Cells[3]?.ToUpperInvariant();
				var parent = r.Cells[4]; var cf = r.Cells[7];
				bool typeOk = type != null && TypeCodes.Contains(type);
				if (code == null) r.Issues.Add(new(MsgCodeMissing));
				else
				{
					if (code.Length > CodeMax) r.Issues.Add(new(MsgTooLong, code, CodeMax));
					if (existing.ContainsKey(code)) r.Issues.Add(new(MsgCodeExists, code));
					if (codeCount[code] > 1) r.Issues.Add(new(MsgDuplicateInFile, code));
				}
				if (name == null) r.Issues.Add(new(MsgNameMissing));
				else if (name.Length > NameMax) r.Issues.Add(new(MsgTooLong, name, NameMax));
				if (nameEn != null && nameEn.Length > NameMax) r.Issues.Add(new(MsgTooLong, nameEn, NameMax));
				if (!typeOk) r.Issues.Add(new(MsgUnknownType, r.Cells[3] ?? "—"));
				if (r.Cells[5] != null && ParseYesNo(r.Cells[5]) == null) r.Issues.Add(new(MsgYesNo, "Postable"));
				if (r.Cells[6] != null && ParseYesNo(r.Cells[6]) == null) r.Issues.Add(new(MsgYesNo, "Cost centre required"));
				if (cf != null && !CashFlows.Contains(cf, StringComparer.OrdinalIgnoreCase)) r.Issues.Add(new(MsgUnknownCashFlow, cf));
				if (code != null && parentCodes.Contains(code) && ParseYesNo(r.Cells[5]) == true) r.Issues.Add(new(MsgHasChildren, code));

				if (parent == null) continue;
				if (code != null && string.Equals(parent, code, StringComparison.OrdinalIgnoreCase)) { r.Issues.Add(new(MsgOwnParent)); continue; }
				if (existing.TryGetValue(parent, out var p))
				{
					if (p.IsPostable) r.Issues.Add(new(MsgParentPostable, parent));
					if (typeOk && p.TypeCode != null && p.TypeCode != type) r.Issues.Add(new(MsgParentType, parent, p.TypeCode));
				}
				else if (inFile.TryGetValue(parent, out var pr))
				{
					if (ParseYesNo(pr.Cells[5]) == true) r.Issues.Add(new(MsgParentPostable, parent));
					var pt = pr.Cells[3]?.ToUpperInvariant();
					if (typeOk && pt != null && TypeCodes.Contains(pt) && pt != type) r.Issues.Add(new(MsgParentType, parent, pt));
					// a loop inside the file: follow the parents; meeting a code twice is a loop
					var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { code ?? "" };
					var cur = parent;
					while (cur != null && inFile.TryGetValue(cur, out var step))
					{
						if (!seen.Add(cur)) { r.Issues.Add(new(MsgParentLoop)); break; }
						cur = step.Cells[4];
					}
				}
				else r.Issues.Add(new(MsgParentMissing, parent));
			}
		}

		/// Parents before children: a row whose parent is another row of the file comes after it.
		public static List<LedgerImportRow> ParentsFirst(IReadOnlyList<LedgerImportRow> rows)
		{
			var byCode = rows.Where(r => r.Cells[0] != null).GroupBy(r => r.Cells[0]!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
			var depth = new Dictionary<LedgerImportRow, int>();
			int Depth(LedgerImportRow r, int guard)
			{
				if (depth.TryGetValue(r, out var d)) return d;
				var p = r.Cells[4];
				d = p != null && guard < rows.Count && byCode.TryGetValue(p, out var pr) && !ReferenceEquals(pr, r) ? Depth(pr, guard + 1) + 1 : 0;
				depth[r] = d;
				return d;
			}
			return rows.OrderBy(r => Depth(r, 0)).ThenBy(r => r.RowNo).ToList();
		}

		// ---------------------------------------------------------------- opening balances

		private async Task<LedgerImportReview> ReviewOpeningAsync(int companyId, IReadOnlyList<LedgerImportCells> input, DateTime? cutoff, CancellationToken ct)
		{
			int dp = await _rounding.DecimalsAsync(companyId, null);
			var review = new LedgerImportReview { Kind = LedgerImportKinds.Opening, Decimals = dp };
			var control = await _db.OpeningBalanceControls.AsNoTracking().FirstOrDefaultAsync(c => c.CompanyID == companyId, ct);
			var accs = await AccountsByCodeAsync(companyId, ct);
			FiscalPeriod? period = cutoff == null ? null : await _periods.ResolveAsync(companyId, cutoff.Value.Date);
			review.Rows.AddRange(input.Select(c => NewRow(c, 5)));
			CheckOpening(review, cutoff, control?.CutoffDate, control?.Finalized == true, accs.ContainsKey(OpeningEquityCode),
				cutoff == null ? null : PeriodIssue(cutoff.Value.Date, period),
				accs, await CostCentresByCodeAsync(companyId, ct), await BlockedOpeningAccountsAsync(companyId, ct), await OpenedCodesAsync(companyId, ct));
			return review;
		}

		/// Every rule for an opening-balance sheet. `blocked` maps an account id to the reason it cannot take one here.
		public static void CheckOpening(LedgerImportReview review, DateTime? cutoff, DateTime? fixedCutoff, bool locked, bool equityExists, LedgerImportIssue? periodIssue,
			IReadOnlyDictionary<string, LedgerAccount> accs, IReadOnlyDictionary<string, int> ccs, IReadOnlyDictionary<int, string> blocked, IReadOnlySet<string> opened)
		{
			if (locked) review.Blockers.Add(new(MsgOpeningLocked));
			if (!equityExists) review.Blockers.Add(new(MsgNoEquityAccount));
			if (cutoff == null) review.Blockers.Add(new(MsgCutoffMissing));
			else
			{
				if (fixedCutoff is DateTime f && f.Date != cutoff.Value.Date) review.Blockers.Add(new(MsgCutoffFixed, Iso(f)));
				if (periodIssue != null) review.Blockers.Add(periodIssue);
			}
			var rows = review.Rows;
			// only rows that carry an amount count; the template lists every account
			foreach (var r in rows) r.Skipped = r.Cells[2] == null && r.Cells[3] == null;
			var codeCount = rows.Where(r => !r.Skipped && r.Cells[0] != null && !(ParseAmount(r.Cells[2]) is (true, 0m) && ParseAmount(r.Cells[3]) is (true, 0m))).GroupBy(r => r.Cells[0]!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
			foreach (var r in rows.Where(r => !r.Skipped))
			{
				// a zero written in the cells is the same as an empty row: nothing to post, nothing to check
				if (ParseAmount(r.Cells[2]) is (true, 0m) && ParseAmount(r.Cells[3]) is (true, 0m)) { r.Skipped = true; continue; }
				var code = r.Cells[0];
				AccountLine(r, code, accs, r.Cells[4], ccs, out var acc);
				if (acc != null)
				{
					if (blocked.TryGetValue(acc.ID, out var why)) r.Issues.Add(new(why, code!));
					if (opened.Contains(acc.Code.Trim())) r.Issues.Add(new(MsgAlreadyOpened, code!));
					if (codeCount[code!] > 1) r.Issues.Add(new(MsgDuplicateInFile, code!));
				}
				Amount(r, r.Cells[2], review.Decimals, out var debit);
				Amount(r, r.Cells[3], review.Decimals, out var credit);
				if (debit > 0 && credit > 0) r.Issues.Add(new(MsgBothSides));
				if (r.Ok) { review.Debit += debit; review.Credit += credit; }
			}
		}

		private static void AccountLine(LedgerImportRow row, string? code, IReadOnlyDictionary<string, LedgerAccount> accs, string? ccCode, IReadOnlyDictionary<string, int> ccs, out LedgerAccount? acc)
		{
			acc = null;
			if (code == null) row.Issues.Add(new(MsgAccountMissing));
			else if (!accs.TryGetValue(code, out acc)) row.Issues.Add(new(MsgAccountUnknown, code));
			else if (!acc.IsPostable) row.Issues.Add(new(MsgAccountHeading, code));
			else if (!acc.IsActive) row.Issues.Add(new(MsgAccountInactive, code));
			if (ccCode != null) { if (!ccs.ContainsKey(ccCode)) row.Issues.Add(new(MsgCostCentreUnknown, ccCode)); }
			else if (acc is { RequireCostCenter: true }) row.Issues.Add(new(MsgCostCentreRequired, code!));
		}

		// ---------------------------------------------------------------- journals

		/// The entries the rows make, in the order their first row appears.
		public static List<IGrouping<string, LedgerImportRow>> Entries(IEnumerable<LedgerImportRow> rows) =>
			rows.Where(r => r.Cells[0] != null).GroupBy(r => r.Cells[0]!, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Min(r => r.RowNo)).ToList();

		private async Task<LedgerImportReview> ReviewJournalsAsync(int companyId, IReadOnlyList<LedgerImportCells> input, CancellationToken ct)
		{
			int dp = await _rounding.DecimalsAsync(companyId, null);
			var review = new LedgerImportReview { Kind = LedgerImportKinds.Journals, Decimals = dp };
			review.Rows.AddRange(input.Select(c => NewRow(c, 8)));
			var dates = review.Rows.Select(r => ParseDate(r.Cells[1])).Where(d => d != null).Select(d => d!.Value);
			CheckJournals(review, await AccountsByCodeAsync(companyId, ct), await CostCentresByCodeAsync(companyId, ct), await PeriodsAsync(companyId, dates));
			return review;
		}

		/// Every rule for a journal sheet. `periods` holds, for each date in the file, null when its period is open.
		public static void CheckJournals(LedgerImportReview review, IReadOnlyDictionary<string, LedgerAccount> accs, IReadOnlyDictionary<string, int> ccs,
			IReadOnlyDictionary<DateTime, LedgerImportIssue?> periods)
		{
			var rows = review.Rows;
			var amounts = new Dictionary<LedgerImportRow, (decimal D, decimal C, DateTime? Date)>();
			foreach (var r in rows)
			{
				if (r.Cells[0] == null) r.Issues.Add(new(MsgEntryMissing));
				else if (r.Cells[0]!.Length > 60) r.Issues.Add(new(MsgTooLong, r.Cells[0]!, 60));
				DateTime? date = null;
				if (r.Cells[1] == null) r.Issues.Add(new(MsgDateMissing));
				else if ((date = ParseDate(r.Cells[1])) == null) r.Issues.Add(new(MsgBadDate, r.Cells[1]!));
				if (r.Cells[2] != null && r.Cells[2]!.Length > TextMax) r.Issues.Add(new(MsgTooLong, r.Cells[2]!, TextMax));
				if (r.Cells[7] != null && r.Cells[7]!.Length > TextMax) r.Issues.Add(new(MsgTooLong, r.Cells[7]!, TextMax));
				AccountLine(r, r.Cells[3], accs, r.Cells[6], ccs, out var acc);
				if (acc is { RequireProject: true }) r.Issues.Add(new(MsgProjectRequired, acc.Code));
				Amount(r, r.Cells[4], review.Decimals, out var debit);
				Amount(r, r.Cells[5], review.Decimals, out var credit);
				if (debit > 0 && credit > 0) r.Issues.Add(new(MsgBothSides));
				else if (debit == 0 && credit == 0 && ParseAmount(r.Cells[4]).Ok && ParseAmount(r.Cells[5]).Ok) r.Issues.Add(new(MsgNoAmount));
				amounts[r] = (debit, credit, date);
			}
			var entries = Entries(rows);
			review.Entries = entries.Count;
			foreach (var g in entries)
			{
				var lines = g.ToList();
				var date = amounts[lines.OrderBy(r => r.RowNo).First()].Date;
				foreach (var r in lines.Where(r => amounts[r].Date != null && date != null && amounts[r].Date != date)) r.Issues.Add(new(MsgEntryDates, g.Key));
				if (lines.Count < 2) foreach (var r in lines) r.Issues.Add(new(MsgEntryOneLine, g.Key));
				decimal d = lines.Sum(r => amounts[r].D), c = lines.Sum(r => amounts[r].C);
				if (d != c) foreach (var r in lines) r.Issues.Add(new(MsgEntryUnbalanced, g.Key, d, c));
				if (date != null && periods.TryGetValue(date.Value, out var pi) && pi != null) foreach (var r in lines) r.Issues.Add(pi);
				else if (date != null && !periods.ContainsKey(date.Value)) foreach (var r in lines) r.Issues.Add(new(MsgNoPeriod, Iso(date.Value)));
			}
			foreach (var r in rows.Where(r => r.Ok)) { review.Debit += amounts[r].D; review.Credit += amounts[r].C; }
		}

		// ================================================================ apply

		public async Task<(LedgerImportReview Review, LedgerImportResult Result)> ApplyAsync(int companyId, string kind, IReadOnlyList<LedgerImportCells> rows, DateTime? cutoff, bool post, int? employeeId, CancellationToken ct = default)
		{
			kind = LedgerImportKinds.Norm(kind);
			// checked again from the start: the page is never trusted
			var review = await ReviewAsync(companyId, kind, rows, cutoff, ct);
			if (review.OkRows == 0 && review.ErrorRows == 0 && review.Blockers.Count == 0) return (review, new(new(MsgNothingToImport), 0, 0, 0, null));
			if (!review.CanApply) return (review, new(new(MsgFileChanged), 0, 0, 0, null));

			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var result = kind switch
			{
				LedgerImportKinds.Opening => await ApplyOpeningAsync(companyId, review, cutoff!.Value.Date, employeeId, ct),
				LedgerImportKinds.Journals => await ApplyJournalsAsync(companyId, review, post, employeeId, ct),
				_ => await ApplyAccountsAsync(companyId, review, employeeId, ct),
			};
			if (result.Refusal != null) { await tx.RollbackAsync(); return (review, result); }
			await tx.CommitAsync();
			return (review, result);
		}

		private async Task<LedgerImportResult> ApplyAccountsAsync(int companyId, LedgerImportReview review, int? employeeId, CancellationToken ct)
		{
			var types = await _db.AccountTypes.AsNoTracking().ToDictionaryAsync(t => t.Code, t => t.ID, ct);
			var ids = (await _db.Accounts.AsNoTracking().Where(a => a.CompanyID == companyId).Select(a => new { a.ID, a.Code }).ToListAsync(ct))
				.GroupBy(a => a.Code.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().ID, StringComparer.OrdinalIgnoreCase);
			var parentCodes = new HashSet<string>(review.Rows.Where(r => r.Cells[4] != null).Select(r => r.Cells[4]!), StringComparer.OrdinalIgnoreCase);
			int created = 0;
			foreach (var r in ParentsFirst(review.Rows))
			{
				var code = r.Cells[0]!;
				int? parentId = r.Cells[4] != null ? ids[r.Cells[4]!] : null;
				bool postable = ParseYesNo(r.Cells[5]) ?? !parentCodes.Contains(code);
				var cf = r.Cells[7] == null ? null : CashFlows.First(x => string.Equals(x, r.Cells[7], StringComparison.OrdinalIgnoreCase));
				// createdBy stays NULL, as the chart-of-accounts screen passes it: the model says int? but the column is
				// nvarchar(450), and a written value makes every read of the chart fail (InvalidCast). Found by this
				// import's end-to-end run, 2026-12-14; recorded in SYSTEM-GAPS-MASTER.md.
				var (ok, err, id) = await _coa.CreateAsync(companyId, code, r.Cells[1]!, r.Cells[2] ?? "", types[r.Cells[3]!.ToUpperInvariant()], parentId,
					postable, ParseYesNo(r.Cells[6]) ?? false, cf, null);
				if (!ok) return new(new(MsgAccountFailed, code, err ?? ""), 0, 0, 0, null);
				ids[code] = id!.Value;
				created++;
			}
			return new(null, created, 0, 0, null);
		}

		private async Task<LedgerImportResult> ApplyOpeningAsync(int companyId, LedgerImportReview review, DateTime cutoff, int? employeeId, CancellationToken ct)
		{
			var accs = await AccountsByCodeAsync(companyId, ct);
			var ccs = await CostCentresByCodeAsync(companyId, ct);
			var lines = review.Rows.Where(r => r.Ok).Select(r => new OpeningGlLineInput
			{
				AccountId = accs[r.Cells[0]!].ID,
				Debit = ParseAmount(r.Cells[2]).Value,
				Credit = ParseAmount(r.Cells[3]).Value,
				CostCenterId = r.Cells[4] != null ? ccs[r.Cells[4]!] : null,
			}).ToList();
			// the cut-off is fixed by the first opening balance entered, as the opening screen does
			var control = await _db.OpeningBalanceControls.FirstOrDefaultAsync(c => c.CompanyID == companyId, ct);
			if (control == null) _db.OpeningBalanceControls.Add(new Models.Context.Inventory.OpeningBalanceControl { CompanyID = companyId, CutoffDate = cutoff });
			else control.CutoffDate ??= cutoff;
			await _db.SaveChangesAsync(ct);
			var (ok, err) = await _opening.PostGlAsync(companyId, cutoff, lines, employeeId?.ToString());
			if (!ok) return new(new(MsgEntryFailed, cutoff.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), err ?? ""), 0, 0, 0, null);
			var je = await _db.JournalEntries.AsNoTracking().Where(e => e.CompanyID == companyId && e.SourceType == "OpeningGL")
				.OrderByDescending(e => e.ID).Select(e => (int?)e.ID).FirstOrDefaultAsync(ct);
			return new(null, lines.Count, 1, 0, je);
		}

		private async Task<LedgerImportResult> ApplyJournalsAsync(int companyId, LedgerImportReview review, bool post, int? employeeId, CancellationToken ct)
		{
			var accs = await AccountsByCodeAsync(companyId, ct);
			var ccs = await CostCentresByCodeAsync(companyId, ct);
			int posted = 0, drafts = 0; int? firstId = null;
			foreach (var g in Entries(review.Rows))
			{
				var lines = g.OrderBy(r => r.RowNo).ToList();
				var head = lines[0];
				var input = new JournalEntryInput
				{
					CompanyID = companyId,
					EntryDate = ParseDate(head.Cells[1])!.Value,
					JournalType = "Manual",
					Description = lines.Select(r => r.Cells[2]).FirstOrDefault(x => x != null) ?? g.Key,
					Lines = lines.Select(r => new JournalLineInput
					{
						AccountId = accs[r.Cells[3]!].ID,
						Debit = ParseAmount(r.Cells[4]).Value,
						Credit = ParseAmount(r.Cells[5]).Value,
						CostCenterId = r.Cells[6] != null ? ccs[r.Cells[6]!] : null,
						Description = r.Cells[7],
					}).ToList(),
				};
				bool postThis = post;
				// the same rule as the manual journal screen: above the threshold an entry waits for the chief accountant
				if (postThis && (await AccountingApproval.DecideJournalAsync(_db, companyId, AccountingApproval.JournalAct.CreateAndPost, input.Lines.Sum(l => l.Debit), employeeId, employeeId, ct)).ForceDraft)
					postThis = false;
				var (ok, err, entry) = postThis ? await _journals.CreateAndPostAsync(input, employeeId) : await _journals.CreateDraftAsync(input, employeeId);
				if (!ok) return new(new(MsgEntryFailed, g.Key, err ?? ""), 0, 0, 0, null);
				firstId ??= entry!.ID;
				if (postThis) posted++; else drafts++;
			}
			return new(null, posted + drafts, posted, drafts, firstId);
		}
	}
}
