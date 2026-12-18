using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	public class FxRevalLine
	{
		public string PartyType { get; set; } = "";   // AR | AP
		public string Party { get; set; } = "";
		public string CurrencyCode { get; set; } = "";
		public int ControlAccountId { get; set; }
		public decimal ForeignOutstanding { get; set; }
		public decimal BookBase { get; set; }
		public decimal ClosingRate { get; set; }
		public decimal RevaluedBase { get; set; }
		public decimal Diff { get; set; }             // RevaluedBase − BookBase (signed)
		// Bank lines: the imported statement the foreign balance came from (its PeriodTo), so the accountant sees the source.
		public DateTime? StatementTo { get; set; }
		// Bank lines: no statement on or before the revaluation date, so the account is listed but not revalued.
		public bool NotRevalued { get; set; }
	}

	// §18 0.4: an open foreign document the revaluation cannot value honestly. Listed with its number, never posted.
	public class FxRevalExcluded
	{
		public string PartyType { get; set; } = "";   // AR | AP
		public string DocumentNo { get; set; } = "";
		public string Party { get; set; } = "";
		public string CurrencyCode { get; set; } = "";
		public decimal ForeignOutstanding { get; set; }
		public string Reason { get; set; } = "";       // FxRevalExcluded.NoRate | NoBookingCurrency | OtherBookingCurrency
		public const string NoRate = "NoRate", NoBookingCurrency = "NoBookingCurrency", OtherBookingCurrency = "OtherBookingCurrency";
	}

	public class FxRevalPreview
	{
		public List<FxRevalExcluded> Excluded { get; set; } = new();
		public DateTime AsOfDate { get; set; }
		public string RateType { get; set; } = "Central";
		public List<FxRevalLine> Lines { get; set; } = new();
		public decimal TotalArDiff { get; set; }
		public decimal TotalApDiff { get; set; }
		public decimal TotalBankDiff { get; set; }
		// Something to post. A bank listed as "not revalued" is shown but posts nothing.
		public bool HasAny => Lines.Any(l => !l.NotRevalued);
	}

	public interface IFxRevaluationService
	{
		Task<FxRevalPreview> PreviewAsync(int companyId, DateTime asOf, string rateType);
		Task<(bool ok, string? error, int? runId)> PostAsync(int companyId, DateTime asOf, string rateType, string? userId);
		Task<List<FxRevaluationRun>> HistoryAsync(int companyId);
	}

	/// Multi-Currency 1-6: period-end revaluation of OPEN foreign AR/AP balances at the closing rate.
	/// Posts the unrealized FX (4903 gain / 5903 loss) against the control accounts, then an automatic
	/// reversing entry dated the next day — so the all-time control-account balance nets to zero and the
	/// AR/AP==subledger invariant stays intact, while each period's P&L/balance sheet reflect the revaluation.
	public class FxRevaluationService : IFxRevaluationService
	{
		private readonly CrossDbContext _db;
		private readonly ICurrencyService _currency;
		private readonly IJournalEntryService _journals;
		public FxRevaluationService(CrossDbContext db, ICurrencyService currency, IJournalEntryService journals, ICurrencyRounding? rounding = null)
		{ _db = db; _currency = currency; _journals = journals; _rounding = rounding; }

		// The company's FUNCTIONAL currency decimals (KWD 3), set by UseCompanyAsync at the top of every public
		// method below. It was a fixed 2, which cut the fils off every amount this service posts or reports.
		private readonly ICurrencyRounding? _rounding;
		private int _dp = 2;
		private async Task UseCompanyAsync(int companyId) { if (_rounding != null) _dp = await _rounding.DecimalsAsync(companyId, null); }
		private decimal R(decimal v) => Math.Round(v, _dp, MidpointRounding.AwayFromZero);
		// The service has no localizer (file convention); a refusal is chosen by the UI language.
		private static string Say(string ar, string en) =>
			System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar" ? ar : en;
		private async Task<int?> AccIdAsync(int companyId, string code) =>
			await _db.Accounts.Where(a => a.CompanyID == companyId && a.Code == code).Select(a => (int?)a.ID).FirstOrDefaultAsync();

		public async Task<FxRevalPreview> PreviewAsync(int companyId, DateTime asOf, string rateType)
		{
			await UseCompanyAsync(companyId);
			var p = new FxRevalPreview { AsOfDate = asOf.Date, RateType = rateType };
			// §18 0.2: everything below is AS OF the date. Documents dated after it were counted before, so a
			// back-dated run revalued December invoices into November and ignored nothing that happened later.
			var day = asOf.Date; var end = day.AddDays(1);
			// culture-aware party name: show English (NameEn) when UI is not Arabic, fall back to Arabic
			var isEn = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "ar";
			var functional = await _currency.GetFunctionalCurrencyIdAsync(companyId, null);
			var curByCode = await _db.Currencies.AsNoTracking().ToDictionaryAsync(c => c.ID, c => c.Code);
			var rateCache = new Dictionary<int, decimal>();
			async Task<decimal> ClosingRate(int curId)
			{
				if (rateCache.TryGetValue(curId, out var r)) return r;
				var (_, eff) = await _currency.ToBaseAsync(1m, curId, functional, asOf, rateType);
				rateCache[curId] = eff; return eff;
			}

			// §18 0.4: a document is revalued only with the rate it was booked at, in today's functional currency. One
			// with no stored rate (or 1 on a foreign currency: "?? 1" invented a base equal to the foreign amount), one
			// whose entry does not record its functional currency (legacy: a USD bill could carry the EGP rate from when
			// the company kept EGP books), or one booked in another functional currency is listed and left out.
			List<Doc> Valuable(string side, List<Doc> docs, Dictionary<int, decimal> settled)
			{
				var keep = new List<Doc>();
				foreach (var d in docs)
				{
					var rem = R(d.GrandTotal - (settled.TryGetValue(d.ID, out var s) ? s : 0m));
					if (rem <= 0) continue;
					string? why = d.ExchangeRate is not decimal r || r <= 0 || r == 1m ? FxRevalExcluded.NoRate
						: d.BookedIn == null ? FxRevalExcluded.NoBookingCurrency
						: d.BookedIn != functional ? FxRevalExcluded.OtherBookingCurrency : null;
					if (why == null) { keep.Add(d); continue; }
					p.Excluded.Add(new FxRevalExcluded { PartyType = side, DocumentNo = d.No ?? ("#" + d.ID), Party = d.Party, CurrencyCode = curByCode.GetValueOrDefault(d.CurrencyId!.Value, "?"), ForeignOutstanding = rem, Reason = why });
				}
				return keep;
			}

			// ---- AR: open foreign sales invoices (remaining foreign × rate diff) ----
			var arInv = await (from i in _db.SalesInvoices.AsNoTracking()
							   where i.CompanyID == companyId && i.Status == "Posted" && i.CurrencyId != null && i.CurrencyId != functional && i.InvoiceDate < end
							   join c in _db.Customers.AsNoTracking() on i.CustomerId equals c.ID
							   join e in _db.JournalEntries.AsNoTracking() on i.JournalEntryId equals (int?)e.ID into je
							   from e in je.DefaultIfEmpty()
							   select new Doc(i.ID, i.InvoiceNo, i.GrandTotal, i.CurrencyId, i.ExchangeRate, c.ControlAccountId, (isEn && c.NameEn != null && c.NameEn != "") ? c.NameEn : c.Name, e == null ? null : e.FunctionalCurrencyId)).ToListAsync();
			// A settlement counts from its receipt's date; a counter row (receipt reversed, cheque bounced) from the day it
			// was written, so an invoice settled on the date stays settled when the receipt is reversed later.
			var arSettled = (await (from a in _db.ReceiptAllocations.AsNoTracking()
									join r in _db.Receipts.AsNoTracking() on a.ReceiptId equals r.ID
									where a.CompanyID == companyId && r.CompanyID == companyId
										  && (a.ForeignAmount >= 0 ? r.ReceiptDate < end : (a.CreatedAt == null || a.CreatedAt < end))
									select a)
							 .GroupBy(a => a.SalesInvoiceId).Select(g => new { Inv = g.Key, F = g.Sum(x => x.ForeignAmount) }).ToListAsync())
							 .ToDictionary(x => x.Inv, x => x.F);
			foreach (var grp in Valuable("AR", arInv, arSettled).GroupBy(x => new { x.CurrencyId, x.ControlAccountId, x.Party }))
			{
				decimal outF = 0, bookBase = 0;
				foreach (var i in grp)
				{
					var rem = R(i.GrandTotal - (arSettled.TryGetValue(i.ID, out var s) ? s : 0m));
					if (rem <= 0) continue;
					outF += rem; bookBase += R(rem * i.ExchangeRate!.Value);
				}
				if (outF <= 0) continue;
				var cr = await ClosingRate(grp.Key.CurrencyId!.Value);
				var reval = R(outF * cr); var diff = R(reval - bookBase);
				p.Lines.Add(new FxRevalLine { PartyType = "AR", Party = grp.Key.Party, CurrencyCode = curByCode.GetValueOrDefault(grp.Key.CurrencyId!.Value, "?"), ControlAccountId = grp.Key.ControlAccountId, ForeignOutstanding = outF, BookBase = bookBase, ClosingRate = cr, RevaluedBase = reval, Diff = diff });
				p.TotalArDiff += diff;
			}

			// ---- AP: open foreign purchase invoices ----
			var apInv = await (from i in _db.PurchaseInvoices.AsNoTracking()
							   where i.CompanyID == companyId && i.Status == "Posted" && i.CurrencyId != null && i.CurrencyId != functional && i.InvoiceDate < end
							   join v in _db.Vendors.AsNoTracking() on i.VendorId equals v.ID
							   join e in _db.JournalEntries.AsNoTracking() on i.JournalEntryId equals (int?)e.ID into je
							   from e in je.DefaultIfEmpty()
							   select new Doc(i.ID, i.InvoiceNo, i.GrandTotal, i.CurrencyId, i.ExchangeRate, v.ControlAccountId, (isEn && v.NameEn != null && v.NameEn != "") ? v.NameEn : v.Name, e == null ? null : e.FunctionalCurrencyId)).ToListAsync();
			var apSettled = (await (from a in _db.PaymentAllocations.AsNoTracking()
									join y in _db.Payments.AsNoTracking() on a.PaymentId equals y.ID
									where a.CompanyID == companyId && y.CompanyID == companyId
										  && (a.ForeignAmount >= 0 ? y.PaymentDate < end : (a.CreatedAt == null || a.CreatedAt < end))
									select a)
							 .GroupBy(a => a.PurchaseInvoiceId).Select(g => new { Inv = g.Key, F = g.Sum(x => x.ForeignAmount) }).ToListAsync())
							 .ToDictionary(x => x.Inv, x => x.F);
			foreach (var grp in Valuable("AP", apInv, apSettled).GroupBy(x => new { x.CurrencyId, x.ControlAccountId, x.Party }))
			{
				decimal outF = 0, bookBase = 0;
				foreach (var i in grp)
				{
					var rem = R(i.GrandTotal - (apSettled.TryGetValue(i.ID, out var s) ? s : 0m));
					if (rem <= 0) continue;
					outF += rem; bookBase += R(rem * i.ExchangeRate!.Value);
				}
				if (outF <= 0) continue;
				var cr = await ClosingRate(grp.Key.CurrencyId!.Value);
				var reval = R(outF * cr); var diff = R(reval - bookBase);
				p.Lines.Add(new FxRevalLine { PartyType = "AP", Party = grp.Key.Party, CurrencyCode = curByCode.GetValueOrDefault(grp.Key.CurrencyId!.Value, "?"), ControlAccountId = grp.Key.ControlAccountId, ForeignOutstanding = outF, BookBase = bookBase, ClosingRate = cr, RevaluedBase = reval, Diff = diff });
				p.TotalApDiff += diff;
			}

			// ---- Bank: foreign cash/bank accounts restated to the closing rate ----
			// The foreign balance AS OF the date comes from the imported bank statement: the closing balance of the latest
			// statement ending on or before it, plus the statement lines dated after that and up to the date. The card's
			// ForeignBalance was written once, when the card was created, so it described no date at all. No journal line
			// carries a foreign amount, so the statement is the only dated source; an account without one is listed as
			// not revalued and posts nothing (never a guessed balance).
			var banks = await _db.BankAccounts.AsNoTracking()
				.Where(b => b.CompanyID == companyId && b.IsActive && b.CurrencyId != null && b.CurrencyId != functional)
				.ToListAsync();
			foreach (var b in banks)
			{
				// the GL carrying value on the date: ledger-effective entries only (Posted + Reversed); a draft never counts
				decimal bookBase = R(await (from l in _db.JournalEntryLines.AsNoTracking()
											join e in _db.JournalEntries.AsNoTracking().Where(LedgerStatus.IsEffective) on l.JournalEntryId equals e.ID
											where l.AccountId == b.GlAccountId && e.CompanyID == companyId && e.EntryDate < end
											select (decimal?)(l.Debit - l.Credit)).SumAsync() ?? 0m);
				var party = isEn ? DisplayName.Or(b.BankNameEn, b.BankName) : DisplayName.Or(b.BankName, b.BankNameEn);
				var code = curByCode.GetValueOrDefault(b.CurrencyId!.Value, "?");
				var stmt = await _db.BankStatements.AsNoTracking()
					.Where(s => s.CompanyID == companyId && s.BankAccountId == b.ID && s.ClosingBalance != null && s.PeriodTo <= day)
					.OrderByDescending(s => s.PeriodTo).ThenByDescending(s => s.ID)
					.Select(s => new { s.PeriodTo, s.ClosingBalance }).FirstOrDefaultAsync();
				if (stmt == null)
				{
					p.Lines.Add(new FxRevalLine { PartyType = "Bank", Party = party, CurrencyCode = code, ControlAccountId = b.GlAccountId, BookBase = bookBase, NotRevalued = true });
					continue;
				}
				var after = await (from ln in _db.BankStatementLines.AsNoTracking()
								   join s in _db.BankStatements.AsNoTracking() on ln.BankStatementId equals s.ID
								   where s.CompanyID == companyId && s.BankAccountId == b.ID && ln.ValueDate > stmt.PeriodTo && ln.ValueDate <= day
								   select (decimal?)ln.Amount).SumAsync() ?? 0m;
				decimal foreign = stmt.ClosingBalance!.Value + after;
				if (foreign == 0 && bookBase == 0) continue;
				var cr = await ClosingRate(b.CurrencyId!.Value);
				var reval = R(foreign * cr); var diff = R(reval - bookBase);
				p.Lines.Add(new FxRevalLine { PartyType = "Bank", Party = party, CurrencyCode = code, ControlAccountId = b.GlAccountId, ForeignOutstanding = foreign, BookBase = bookBase, ClosingRate = cr, RevaluedBase = reval, Diff = diff, StatementTo = stmt.PeriodTo });
				p.TotalBankDiff += diff;
			}
			return p;
		}

		public async Task<(bool ok, string? error, int? runId)> PostAsync(int companyId, DateTime asOf, string rateType, string? userId)
		{
			await UseCompanyAsync(companyId);
			// One standing revaluation per date. A second run used to post the same difference again on top of the
			// first; it may run again only once the first one's entry has been reversed.
			if (await StandingRunAsync(companyId, asOf.Date) is int standing)
				return (false, Say($"توجد إعادة تقييم مُرحَّلة بتاريخ {asOf.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)} (رقم {standing}). اعكس قيدها أولاً إن أردت إعادتها.",
								   $"A revaluation is already posted for {asOf.Date:yyyy-MM-dd} (run {standing}). Reverse its entry first to run it again."), null);
			var prev = await PreviewAsync(companyId, asOf, rateType);
			if (!prev.HasAny) return (false, "There are no open foreign-currency balances to revalue", null);

			var gain = await AccIdAsync(companyId, "4903");
			var loss = await AccIdAsync(companyId, "5903");
			if (gain == null || loss == null) return (false, "The unrealised exchange-difference accounts (4903/5903) are not configured", null);

			// build the revaluation lines (each control adjustment paired with its FX offset → balanced)
			var lines = new List<JournalLineInput>();
			foreach (var l in prev.Lines)
			{
				if (l.Diff == 0) continue;
				if (l.NotRevalued) continue;
				if (l.PartyType != "AP")   /* AR or Bank — an ASSET (Dr asset / Cr 4903 on gain) */
				{
					var what = l.PartyType == "Bank" ? $"Revaluation of bank account {l.Party}" : $"Revaluation of receivables for {l.Party}";
					if (l.Diff > 0) { lines.Add(new() { AccountId = l.ControlAccountId, Debit = l.Diff, Credit = 0, Description = what }); lines.Add(new() { AccountId = gain.Value, Debit = 0, Credit = l.Diff, Description = "Unrealised exchange gain" }); }
					else { lines.Add(new() { AccountId = l.ControlAccountId, Debit = 0, Credit = -l.Diff, Description = what }); lines.Add(new() { AccountId = loss.Value, Debit = -l.Diff, Credit = 0, Description = "Unrealised exchange loss" }); }
				}
				else // AP — liability
				{
					if (l.Diff > 0) { lines.Add(new() { AccountId = l.ControlAccountId, Debit = 0, Credit = l.Diff, Description = $"Revaluation of payables for {l.Party}" }); lines.Add(new() { AccountId = loss.Value, Debit = l.Diff, Credit = 0, Description = "Unrealised exchange loss" }); }
					else { lines.Add(new() { AccountId = l.ControlAccountId, Debit = -l.Diff, Credit = 0, Description = $"Revaluation of payables for {l.Party}" }); lines.Add(new() { AccountId = gain.Value, Debit = 0, Credit = -l.Diff, Description = "Unrealised exchange gain" }); }
				}
			}
			if (lines.Count == 0) return (false, "There is no difference to revalue (the rates match)", null);

			// ONE transaction for the revaluation, its next-day reversal and the run row. They used to commit
			// one by one, and when the reversal failed the code tried to undo the revaluation with a SECOND
			// reversal — itself able to fail — leaving an unreversed revaluation in the books.
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var (ok, err, entry) = await _journals.CreateAndPostAsync(new JournalEntryInput
			{
				CompanyID = companyId, EntryDate = asOf.Date, JournalType = "Auto", SourceType = "FxRevaluation",
				Description = $"إعادة تقييم عملات أجنبية {asOf:yyyy-MM-dd}", DescriptionEn = $"FX revaluation {asOf:yyyy-MM-dd}", Lines = lines,
			}, userId != null && int.TryParse(userId, out var uid) ? uid : (int?)null);
			if (!ok) { await tx.RollbackAsync(); return (false, err, null); }

			// automatic reversal dated the next day (start of next period)
			var revLines = lines.Select(x => new JournalLineInput { AccountId = x.AccountId, Debit = x.Credit, Credit = x.Debit, CostCenterId = x.CostCenterId, Description = "Revaluation reversal" }).ToList();
			var (rok, rerr, rentry) = await _journals.CreateAndPostAsync(new JournalEntryInput
			{
				CompanyID = companyId, EntryDate = asOf.Date.AddDays(1), JournalType = "Auto", SourceType = "FxRevaluationReversal",
				Description = $"عكس إعادة تقييم عملات {asOf:yyyy-MM-dd}", DescriptionEn = $"FX revaluation reversal {asOf:yyyy-MM-dd}", Lines = revLines,
			}, userId != null && int.TryParse(userId, out var uid2) ? uid2 : (int?)null);
			if (!rok)
			{
				// Both entries go: the rollback undoes the revaluation too, so nothing is left half-done.
				await tx.RollbackAsync();
				return (false, $"Could not post the automatic reversing entry: {rerr}", null);
			}

			var run = new FxRevaluationRun
			{
				CompanyID = companyId, AsOfDate = asOf.Date, RateType = rateType, Status = "Posted",
				TotalArDiff = R(prev.TotalArDiff), TotalApDiff = R(prev.TotalApDiff), TotalBankDiff = R(prev.TotalBankDiff),
				JournalEntryId = entry!.ID, ReversalEntryId = rentry!.ID, CreatedBy = userId, CreatedAt = DateTime.UtcNow,
			};
			_db.FxRevaluationRuns.Add(run);
			await _db.SaveChangesAsync();
			await tx.CommitAsync();
			return (true, null, run.ID);
		}

		// The run standing for this date: posted, and its revaluation entry not reversed.
		private Task<int?> StandingRunAsync(int companyId, DateTime day) =>
			(from r in _db.FxRevaluationRuns.AsNoTracking()
			 join e in _db.JournalEntries.AsNoTracking() on r.JournalEntryId equals e.ID
			 where r.CompanyID == companyId && r.AsOfDate == day && r.Status == "Posted" && e.Status != "Reversed"
			 select (int?)r.ID).FirstOrDefaultAsync();

		private sealed record Doc(int ID, string? No, decimal GrandTotal, int? CurrencyId, decimal? ExchangeRate, int ControlAccountId, string Party, int? BookedIn);

		public Task<List<FxRevaluationRun>> HistoryAsync(int companyId) =>
			_db.FxRevaluationRuns.AsNoTracking().Where(r => r.CompanyID == companyId).OrderByDescending(r => r.ID).ToListAsync();
	}
}
