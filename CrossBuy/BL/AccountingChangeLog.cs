using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// ACCOUNTING-GAPS-BRIEF item 21 — reading the change log: the Settings › Change log screen and the «سجل التغييرات»
	// panel on a fixed asset and on a journal entry. Read-only; the rows are written by AccountingAuditInterceptor alone.
	// Every query names the company explicitly AND runs under the company query filter.
	public static class AccountingChangeLog
	{
		public const int PageSize = 25;

		public sealed record Filter(string? Q, string? Entity, int? Actor, DateTime? From, DateTime? To, string? Source, int Page);

		public sealed record Person(int Id, string Name, string? NameEn, string? Photo);

		// Values: the name behind a stored id ("Account:12" → code — name), so a reader sees a branch, an account or a
		// currency instead of a number. Display only; the log itself keeps the id it recorded.
		public sealed record Page(List<AccountingFieldAudit> Rows, int Total, int PageNo, Dictionary<int, Person> People,
			Dictionary<string, (string Ar, string En)>? Values = null);

		// ---- ids shown as names -------------------------------------------------------------------------------
		public enum RefKind { Account, Branch, Currency, CostCenter, Project, Employee }

		// Which record a field's value points at, or null for a plain value. ParentId means the parent of the record's
		// own kind; any other id (a journal entry, a period, a source document) stays a number.
		public static RefKind? RefOf(string entityType, string property)
		{
			if (property == "ParentId")
				return entityType == nameof(Account) ? RefKind.Account : entityType == nameof(CostCenter) ? RefKind.CostCenter : null;
			if (property.EndsWith("AccountId", StringComparison.Ordinal) && property != "BankAccountId") return RefKind.Account;
			return property switch
			{
				"BranchId" => RefKind.Branch,
				"CurrencyId" or "FunctionalCurrencyId" => RefKind.Currency,
				"CostCenterId" => RefKind.CostCenter,
				"ProjectId" => RefKind.Project,
				"EmployeeId" or "CustodianEmployeeId" => RefKind.Employee,
				_ => null,
			};
		}

		// The name to show for one stored value, or null to show the value as recorded.
		public static string? ValueName(Page page, AccountingFieldAudit row, string? value, bool isAr)
		{
			if (page.Values == null || string.IsNullOrEmpty(value) || RefOf(row.EntityType, row.Property) is not RefKind kind) return null;
			return page.Values.TryGetValue(kind + ":" + value, out var n) ? (isAr ? n.Ar : DisplayName.Or(n.En, n.Ar)) : null;
		}

		private static async Task<Dictionary<string, (string Ar, string En)>> ValuesAsync(CrossDbContext db, int companyId, List<AccountingFieldAudit> rows)
		{
			var want = new Dictionary<RefKind, HashSet<int>>();
			foreach (var r in rows)
			{
				if (RefOf(r.EntityType, r.Property) is not RefKind kind) continue;
				foreach (var v in new[] { r.OldValue, r.NewValue })
					if (int.TryParse(v, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id))
						(want.TryGetValue(kind, out var set) ? set : want[kind] = new HashSet<int>()).Add(id);
			}
			var map = new Dictionary<string, (string Ar, string En)>(StringComparer.Ordinal);
			void Put(RefKind k, int id, string ar, string? en) => map[k + ":" + id] = (ar, en ?? "");
			static string Coded(string code, string name) => string.IsNullOrWhiteSpace(code) ? name : code + " — " + name;
			foreach (var (kind, set) in want)
			{
				var ids = set.ToList();
				switch (kind)
				{
					case RefKind.Account:
						foreach (var a in await db.Accounts.AsNoTracking().Where(a => a.CompanyID == companyId && ids.Contains(a.ID)).Select(a => new { a.ID, a.Code, a.Name, a.NameEn }).ToListAsync())
							Put(kind, a.ID, Coded(a.Code, a.Name), Coded(a.Code, DisplayName.Or(a.NameEn, a.Name)));
						break;
					case RefKind.CostCenter:
						foreach (var c in await db.CostCenters.AsNoTracking().Where(c => c.CompanyID == companyId && ids.Contains(c.ID)).Select(c => new { c.ID, c.Code, c.Name, c.NameEn }).ToListAsync())
							Put(kind, c.ID, Coded(c.Code, c.Name), Coded(c.Code, DisplayName.Or(c.NameEn, c.Name)));
						break;
					case RefKind.Project:
						foreach (var p in await db.Projects.AsNoTracking().Where(p => p.CompanyID == companyId && ids.Contains(p.ID)).Select(p => new { p.ID, p.Code, p.Name, p.NameEn }).ToListAsync())
							Put(kind, p.ID, Coded(p.Code, p.Name), Coded(p.Code, DisplayName.Or(p.NameEn, p.Name)));
						break;
					case RefKind.Branch:   // Branch is inverted: Name = English, NameAr = Arabic
						foreach (var b in await db.Branches.AsNoTracking().Where(b => b.CompanyID == companyId && ids.Contains(b.ID)).Select(b => new { b.ID, b.Name, b.NameAr }).ToListAsync())
							Put(kind, b.ID, DisplayName.Or(b.NameAr, b.Name), b.Name);
						break;
					case RefKind.Currency:   // currencies are shared by every company
						foreach (var c in await db.Currencies.AsNoTracking().Where(c => ids.Contains(c.ID)).Select(c => new { c.ID, c.Code, c.Name, c.NameEn }).ToListAsync())
							Put(kind, c.ID, Coded(c.Code, c.Name), Coded(c.Code, DisplayName.Or(c.NameEn, c.Name)));
						break;
					case RefKind.Employee:
						foreach (var e in await db.Employee.AsNoTracking().Where(e => e.EmpCompanyID == companyId && ids.Contains(e.ID)).Select(e => new { e.ID, e.FullName, e.FullNameEn }).ToListAsync())
							Put(kind, e.ID, e.FullName, DisplayName.Or(e.FullNameEn, e.FullName));
						break;
				}
			}
			return map;
		}

		// ---- a deleted record shown as ONE row -------------------------------------------------------------------
		// Deleting a record writes one row per non-empty field. The screen folds the rows of one deleted record from one
		// save into a single row that opens to show them. Display only: paging still counts stored rows.
		public sealed record RowGroup(AccountingFieldAudit Head, List<AccountingFieldAudit> Fields)
		{
			public bool IsDeletion => Head.Operation == AccountingFieldAudit.Deleted && Fields.Count > 1;
		}

		public static List<RowGroup> Group(IReadOnlyList<AccountingFieldAudit> rows)
		{
			var groups = new List<RowGroup>();
			foreach (var r in rows)
			{
				var last = groups.Count > 0 ? groups[^1] : null;
				if (last != null && r.Operation == AccountingFieldAudit.Deleted && last.Head.Operation == AccountingFieldAudit.Deleted
					&& last.Head.CorrelationId == r.CorrelationId && last.Head.EntityType == r.EntityType && last.Head.EntityId == r.EntityId)
					last.Fields.Add(r);
				else
					groups.Add(new RowGroup(r, new List<AccountingFieldAudit> { r }));
			}
			return groups;
		}

		public static async Task<Page> PageAsync(CrossDbContext db, int companyId, Filter f)
		{
			var q = db.AccountingFieldAudits.AsNoTracking().Where(a => a.CompanyID == companyId);
			if (!string.IsNullOrWhiteSpace(f.Entity)) q = q.Where(a => a.EntityType == f.Entity);
			if (f.Actor is int actor) q = q.Where(a => a.ActorEmployeeId == actor);
			if (!string.IsNullOrWhiteSpace(f.Source)) q = q.Where(a => a.Source == f.Source);
			// the dates are the reader's calendar days; OccurredAt is UTC — a day either side is a fair search window,
			// and the screen shows each row's own time
			if (f.From is DateTime from) q = q.Where(a => a.OccurredAt >= from.Date.AddDays(-1));
			if (f.To is DateTime to) q = q.Where(a => a.OccurredAt < to.Date.AddDays(2));
			var term = (f.Q ?? "").Trim();
			if (term.Length > 0)
				q = q.Where(a => a.EntityId == term || a.Property.Contains(term) || (a.OldValue != null && a.OldValue.Contains(term)) || (a.NewValue != null && a.NewValue.Contains(term)));

			var total = await q.CountAsync();
			var page = Math.Max(1, f.Page);
			var rows = await q.OrderByDescending(a => a.OccurredAt).ThenByDescending(a => a.ID)
				.Skip((page - 1) * PageSize).Take(PageSize).ToListAsync();
			return new Page(rows, total, page, await PeopleAsync(db, rows), await ValuesAsync(db, companyId, rows));
		}

		// One record's history; for a journal entry its lines' too.
		public static async Task<Page> ForRecordAsync(CrossDbContext db, int companyId, string entityType, int id, IEnumerable<int>? childLineIds = null, int take = 50)
		{
			var key = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
			var lines = (childLineIds ?? Enumerable.Empty<int>()).Select(l => l.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList();
			var q = db.AccountingFieldAudits.AsNoTracking().Where(a => a.CompanyID == companyId
				&& ((a.EntityType == entityType && a.EntityId == key)
					|| (lines.Count > 0 && a.EntityType == nameof(JournalEntryLine) && lines.Contains(a.EntityId))));
			var total = await q.CountAsync();
			var rows = await q.OrderByDescending(a => a.OccurredAt).ThenByDescending(a => a.ID).Take(take).ToListAsync();
			return new Page(rows, total, 1, await PeopleAsync(db, rows), await ValuesAsync(db, companyId, rows));
		}

		private static async Task<Dictionary<int, Person>> PeopleAsync(CrossDbContext db, List<AccountingFieldAudit> rows)
		{
			var ids = rows.Where(r => r.ActorEmployeeId.HasValue).Select(r => r.ActorEmployeeId!.Value).Distinct().ToList();
			if (ids.Count == 0) return new();
			return await db.Employee.AsNoTracking().Where(e => ids.Contains(e.ID))
				.Select(e => new Person(e.ID, e.FullName, e.FullNameEn, e.ProfileImage))
				.ToDictionaryAsync(p => p.Id);
		}

		// The SharedResources key for a watched type (the screen's entity filter and each row's record column).
		public static readonly IReadOnlyDictionary<string, string> EntityLabels = new Dictionary<string, string>(StringComparer.Ordinal)
		{
			[nameof(Account)] = "Account", [nameof(AccountType)] = "Account type", [nameof(CostCenter)] = "Cost center",
			[nameof(TaxCode)] = "Tax code", [nameof(Currency)] = "Currency", [nameof(ExchangeRate)] = "Exchange rate",
			[nameof(FiscalYear)] = "Fiscal year", [nameof(FiscalPeriod)] = "Fiscal period", [nameof(BankAccount)] = "Bank account",
			[nameof(CashBox)] = "Cash box", [nameof(AssetCategory)] = "Asset category", [nameof(FixedAsset)] = "Fixed asset",
			[nameof(PostingRule)] = "Posting rule", [nameof(AccountingSettings)] = "Accounting settings",
			[nameof(NumberSequence)] = "Number sequence", [nameof(DunningLevel)] = "Dunning level", [nameof(KwLevyRule)] = "Levy rule",
			[nameof(ChequeSetting)] = "Cheque settings", [nameof(JournalEntry)] = "Journal entry", [nameof(JournalEntryLine)] = "Journal line",
		};

		// The SharedResources key for a watched property. A property missing here shows its own name, and a test refuses
		// that: every watched property of every watched type must have a label in Arabic, English and French.
		public static readonly IReadOnlyDictionary<string, string> FieldLabels = new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["AccountId"] = "Account", ["AccountNumber"] = "Account number", ["AccountTypeId"] = "Account type",
			["AccumDepAccountId"] = "Accumulated depreciation account", ["AccumImpairmentAccountId"] = "Accumulated impairment account",
			["AccumulatedDepreciation"] = "Accumulated depreciation", ["AccumulatedImpairment"] = "Accumulated impairment",
			["AcquisitionDate"] = "Acquisition date", ["AcquisitionJournalEntryId"] = "Acquisition entry",
			["ApprovalThreshold"] = "Approval threshold", ["AssetNo"] = "Asset number", ["BankName"] = "Bank name",
			["BankNameEn"] = "Bank name (English)", ["BodyAr"] = "Message body (Arabic)", ["BodyEn"] = "Message body (English)",
			["BranchId"] = "Branch", ["CashFlowCategory"] = "Cash flow category", ["CategoryId"] = "Category",
			["ChargedLosses"] = "Charged losses", ["ClosedAt"] = "Closed at", ["ClosedBy"] = "Closed by", ["Code"] = "Code",
			["ComponentCode"] = "Component code", ["Cost"] = "Cost", ["CostAccountId"] = "Cost account",
			["CostCenterId"] = "Cost center", ["CostCenterSource"] = "Cost center source", ["Credit"] = "Credit",
			["CreditAccountId"] = "Credit account", ["CurrencyId"] = "Currency", ["CustodianEmployeeId"] = "Custodian",
			["DaysOverdue"] = "Days overdue", ["Debit"] = "Debit", ["DebitAccountId"] = "Debit account",
			["DecimalPlaces"] = "Decimal places", ["DecliningFactor"] = "Declining factor",
			["DeductStatutoryReserve"] = "Deduct statutory reserve", ["DefaultUsefulLifeMonths"] = "Default useful life (months)",
			["DepExpenseAccountId"] = "Depreciation expense account", ["DepreciationMethod"] = "Depreciation method",
			["Description"] = "Description", ["DescriptionEn"] = "Description (English)", ["DisposalDate"] = "Disposal date",
			["DisposalJournalEntryId"] = "Disposal entry", ["DisposalProceeds"] = "Disposal proceeds", ["DueDay"] = "Due day",
			["DueMonths"] = "Due months", ["EmployeeId"] = "Employee", ["EndDate"] = "End date", ["EntryDate"] = "Entry date",
			["EntryNo"] = "Entry number", ["ExchangeRate"] = "Exchange rate", ["ExpenseAccountId"] = "Expense account",
			["FiscalPeriodId"] = "Fiscal period", ["FiscalYearId"] = "Fiscal year", ["ForeignAmount"] = "Foreign amount",
			["ForeignBalance"] = "Foreign balance", ["FunctionalCurrencyDecimals"] = "Functional currency decimals",
			["FunctionalCurrencyId"] = "Functional currency", ["GlAccountId"] = "Ledger account", ["IBAN"] = "IBAN",
			["ImpairmentLossAccountId"] = "Impairment loss account", ["IsActive"] = "Active", ["IsApplicable"] = "Applicable",
			["IsControl"] = "Control account", ["IsDefault"] = "Default", ["IsPostable"] = "Postable", ["IssuedPayableAccountId"] = "Issued cheques payable account",
			["JournalEntry"] = "Journal entry", ["JournalEntryId"] = "Journal entry", ["JournalType"] = "Journal type", ["Kind"] = "Kind",
			["LastDepreciationDate"] = "Last depreciation date", ["LevyCode"] = "Levy code", ["LineNo"] = "Line number",
			["Name"] = "Name", ["NameEn"] = "Name (English)", ["NormalBalance"] = "Normal balance", ["Notes"] = "Notes",
			["OffsetLossesBroughtForward"] = "Offset losses brought forward", ["OpeningBalance"] = "Opening balance",
			["PadLength"] = "Number length", ["ParentId"] = "Parent account", ["PayableAccountId"] = "Payable account",
			["PeriodNo"] = "Period number", ["PostedAt"] = "Posted at", ["PostedBy"] = "Posted by", ["Prefix"] = "Prefix",
			["ProjectId"] = "Project", ["ProrationBasis"] = "Proration basis", ["Rate"] = "Rate", ["RateDate"] = "Rate date",
			["RateMaxAgeDays"] = "Rate maximum age (days)", ["RatePct"] = "Rate %", ["RateStaleBehavior"] = "When the rate is stale",
			["RateType"] = "Rate type", ["RemeasuredAt"] = "Remeasured at", ["ReminderDays"] = "Reminder days",
			["ReopenReason"] = "Reopen reason", ["ReopenedAt"] = "Reopened at", ["ReopenedBy"] = "Reopened by",
			["RepeatDays"] = "Repeat every (days)", ["RequireCostCenter"] = "Requires a cost center", ["RequireProject"] = "Requires a project",
			["RevaluationSurplus"] = "Revaluation surplus", ["RevaluationSurplusAccountId"] = "Revaluation surplus account",
			["ReversedByEntryId"] = "Reversed by entry", ["SalvageValue"] = "Salvage value", ["SendEmail"] = "Send email",
			["SendSms"] = "Send SMS", ["Seq"] = "Order", ["SequenceKey"] = "Sequence", ["SmsAr"] = "SMS text (Arabic)",
			["SmsEn"] = "SMS text (English)", ["SourceHierarchicalId"] = "Source unit", ["SourceId"] = "Source document",
			["SourceType"] = "Source type", ["Sources"] = "Sources", ["StartDate"] = "Start date", ["StatementType"] = "Statement type",
			["Status"] = "Status", ["StatutoryReservePct"] = "Statutory reserve %", ["SubjectAr"] = "Subject (Arabic)",
			["SubjectEn"] = "Subject (English)", ["Symbol"] = "Symbol", ["TotalUnits"] = "Total units", ["UnitsUsed"] = "Units used",
			["UsefulLifeMonths"] = "Useful life (months)",
		};

		public static string FieldKey(string property) => FieldLabels.TryGetValue(property, out var k) ? k : property;
		public static string EntityKey(string type) => EntityLabels.TryGetValue(type, out var k) ? k : type;

		// The sources the screen can filter by; anything else (an AI act's name) shows as written.
		public static readonly IReadOnlyDictionary<string, string> SourceLabels = new Dictionary<string, string>(StringComparer.Ordinal)
		{
			[AccountingAuditInterceptor.SourceWeb] = "Screen", [AccountingAuditInterceptor.SourceSystem] = "System",
			["depreciation-run"] = "Depreciation run",
		};
		public static string SourceKey(string source) => SourceLabels.TryGetValue(source, out var k) ? k : source;
	}
}
