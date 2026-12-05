using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Loyalty;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// ===== GIFT CARDS / STORED VALUE =====
	//
	// SELLING a card is a LIABILITY, not a sale: Dr cash (the money came in) / Cr gift-card liability (what the shop
	// now owes the bearer). Posted here through JournalEntryService — the SOLE GL writer; this service never writes a
	// journal line itself. REDEEMING a card at the till draws that liability down through the sale-settlement tender
	// (the «GiftCard» payment method whose TargetAccountId IS the liability account), exactly as the loyalty «Points»
	// tender draws down its own liability; RedeemForInvoiceAsync here only records the per-card movement and validates
	// the balance, inside the caller's settlement transaction.
	//
	// THE BALANCE IS DERIVED (Σ GiftCardMovement.Amount), never a stored column — no lost-update, reverse-never-delete.
	public class GiftCardDto
	{
		public int Id { get; set; } public string Code { get; set; } = "";
		public int? CustomerId { get; set; } public string CustomerName { get; set; } = "";
		public decimal InitialAmount { get; set; } public decimal Balance { get; set; }
		public string Status { get; set; } = "Active"; public DateTime? ExpiryDate { get; set; } public DateTime CreatedAt { get; set; }
	}
	public class GiftCardMoveDto { public string Kind { get; set; } = ""; public decimal Amount { get; set; } public DateTime CreatedAt { get; set; } public int? SourceInvoiceId { get; set; } }

	public interface IGiftCardService
	{
		Task<(bool ok, string? error, int id, string code)> IssueAsync(int companyId, int branchId, decimal amount, string? code, int? customerId, string? paidBy, int? terminalId, int? userId);
		Task<decimal> GetBalanceAsync(int companyId, int giftCardId);
		Task<GiftCard?> FindActiveByCodeAsync(int companyId, string code);
		Task<(bool ok, string? error, decimal balance)> CheckAsync(int companyId, string code);
		// Called INSIDE the sale-settlement transaction (after the invoice exists), mirroring LoyaltyPointsHelper.RedeemForInvoiceAsync.
		Task<(bool ok, string? error, decimal moved)> RedeemForInvoiceAsync(int companyId, int invoiceId, string code, decimal amount, int? userId);
		Task<(bool ok, string? error)> VoidAsync(int companyId, int giftCardId, int? userId);
		Task<List<GiftCardDto>> ListAsync(int companyId, string? term, string? status);
		Task<(GiftCardDto? card, List<GiftCardMoveDto> moves)> GetAsync(int companyId, int giftCardId);
	}

	public class GiftCardService : IGiftCardService
	{
		private readonly CrossDbContext _db;
		private readonly IJournalEntryService _journals;
		private readonly ICurrencyRounding _rounding;
		public GiftCardService(CrossDbContext db, IJournalEntryService journals, ICurrencyRounding rounding)
		{ _db = db; _journals = journals; _rounding = rounding; }

		public async Task<decimal> GetBalanceAsync(int companyId, int giftCardId) =>
			await _db.GiftCardMovements.AsNoTracking().Where(m => m.CompanyID == companyId && m.GiftCardId == giftCardId)
				.SumAsync(m => (decimal?)m.Amount) ?? 0m;

		public Task<GiftCard?> FindActiveByCodeAsync(int companyId, string code)
		{
			var c = (code ?? "").Trim();
			return _db.GiftCards.FirstOrDefaultAsync(g => g.CompanyID == companyId && g.Code == c && g.Status == "Active");
		}

		public async Task<(bool ok, string? error, decimal balance)> CheckAsync(int companyId, string code)
		{
			var card = await FindActiveByCodeAsync(companyId, code);
			if (card == null) return (false, "بطاقة غير موجودة أو موقوفة", 0m);
			if (card.ExpiryDate != null && card.ExpiryDate.Value.Date < DateTime.Today) return (false, "انتهت صلاحية البطاقة", 0m);
			return (true, null, await GetBalanceAsync(companyId, card.ID));
		}

		// The gift-card LIABILITY account for a branch = the «GiftCard» payment method's target. One account, credited on
		// issue and debited on redemption, nets to what the shop still owes. No account configured ⇒ the feature is not
		// set up, and issuance refuses rather than inventing a chart-of-accounts entry.
		private Task<int> LiabilityAccountAsync(int companyId, int branchId) =>
			_db.BranchPaymentMethods.AsNoTracking().Where(p => p.BranchId == branchId && p.IsActive && p.PaymentMethod == "GiftCard" && p.TargetAccountId != null)
				.Select(p => p.TargetAccountId!.Value).FirstOrDefaultAsync();

		private async Task<int> DebitAccountAsync(int companyId, int branchId, string paidBy, int? terminalId)
		{
			var m = string.IsNullOrWhiteSpace(paidBy) ? "Cash" : paidBy.Trim();
			if (m == "Cash" && terminalId != null)
			{
				var ta = await _db.PosTerminals.AsNoTracking().Where(t => t.ID == terminalId).Select(t => t.CashAccountId).FirstOrDefaultAsync();
				if (ta != null && ta != 0) return ta.Value;
			}
			var acc = await _db.BranchPaymentMethods.AsNoTracking().Where(p => p.BranchId == branchId && p.IsActive && p.PaymentMethod == m && p.TargetAccountId != null)
				.Select(p => p.TargetAccountId!.Value).FirstOrDefaultAsync();
			if (acc != 0) return acc;
			acc = await _db.Accounts.Where(a => a.CompanyID == companyId && a.Code == "110101").Select(a => a.ID).FirstOrDefaultAsync();
			if (acc == 0) acc = await _db.Accounts.Where(a => a.CompanyID == companyId && a.IsPostable && a.Code.StartsWith("1101")).OrderBy(a => a.Code).Select(a => a.ID).FirstOrDefaultAsync();
			return acc;
		}

		private static string NewCode() => "GC" + DateTime.UtcNow.ToString("yyMMdd") + Guid.NewGuid().ToString("N").Substring(0, 6).ToUpperInvariant();

		public async Task<(bool ok, string? error, int id, string code)> IssueAsync(int companyId, int branchId, decimal amount, string? code, int? customerId, string? paidBy, int? terminalId, int? userId)
		{
			int dp = await _rounding.DecimalsAsync(companyId, null, branchId);
			amount = Math.Round(amount, dp, MidpointRounding.AwayFromZero);
			if (amount <= 0) return (false, "المبلغ يجب أن يكون أكبر من صفر", 0, "");

			int liability = await LiabilityAccountAsync(companyId, branchId);
			if (liability == 0) return (false, "لم يُضبط حساب التزام لبطاقات الهدايا — عرّف طريقة دفع «GiftCard» بحساب التزام أولًا", 0, "");
			int debit = await DebitAccountAsync(companyId, branchId, paidBy ?? "Cash", terminalId);
			if (debit == 0) return (false, "لم يُحدَّد حساب النقدية/الدفع", 0, "");

			var cardCode = string.IsNullOrWhiteSpace(code) ? NewCode() : code.Trim();
			if (await _db.GiftCards.AnyAsync(g => g.CompanyID == companyId && g.Code == cardCode))
				return (false, "رقم البطاقة مستخدم بالفعل", 0, "");

			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);

			var card = new GiftCard
			{
				CompanyID = companyId, Code = cardCode, CustomerId = customerId, InitialAmount = amount,
				Status = "Active", IssuedByEmployeeId = null, CreatedAt = DateTime.UtcNow, CreatedBy = userId,
			};
			_db.GiftCards.Add(card);
			await _db.SaveChangesAsync();

			// Dr cash / Cr gift-card liability — the money received is held, not earned.
			var (jok, jerr, je) = await _journals.CreateAndPostAsync(new JournalEntryInput
			{
				CompanyID = companyId, EntryDate = DateTime.Today, JournalType = "Auto",
				SourceType = "GiftCardIssue", SourceId = card.ID,
				Description = $"Gift card {cardCode} sold",
				Lines = new List<JournalLineInput>
				{
					new JournalLineInput { AccountId = debit, Debit = amount, Credit = 0, Description = "استلام قيمة بطاقة هدية" },
					new JournalLineInput { AccountId = liability, Debit = 0, Credit = amount, Description = "التزام بطاقة هدية" },
				},
			}, userId);
			if (!jok || je == null) return (false, "تعذّر ترحيل قيد البطاقة: " + jerr, 0, "");
			card.IssueJournalEntryId = je.ID;

			_db.GiftCardMovements.Add(new GiftCardMovement
			{
				CompanyID = companyId, GiftCardId = card.ID, Kind = "Issue", Amount = amount,
				CreatedAt = DateTime.UtcNow, CreatedBy = userId,
			});
			await _db.SaveChangesAsync();
			await tx.CommitAsync();
			return (true, null, card.ID, cardCode);
		}

		// Spend from a card against an invoice. GL draw-down rides the «GiftCard» tender in the settlement; this records
		// the per-card movement and validates the balance HERE (re-read, not trusted) so two tills cannot overspend it.
		public Task<(bool ok, string? error, decimal moved)> RedeemForInvoiceAsync(int companyId, int invoiceId, string code, decimal amount, int? userId)
			=> GiftCardLedger.RedeemAsync(_db, companyId, invoiceId, code, amount, userId);

		public async Task<(bool ok, string? error)> VoidAsync(int companyId, int giftCardId, int? userId)
		{
			var card = await _db.GiftCards.FirstOrDefaultAsync(g => g.ID == giftCardId && g.CompanyID == companyId);
			if (card == null) return (false, "البطاقة غير موجودة");
			if (card.Status == "Void") return (true, null);
			decimal balance = await GetBalanceAsync(companyId, giftCardId);

			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			// reverse the remaining liability to cash/clearing (the mirror of issue) and zero the card with a Void movement.
			if (balance > 0 && card.IssueJournalEntryId != null)
			{
				int liability = card.CompanyID == companyId ? await _db.JournalEntryLines.AsNoTracking()
					.Where(l => l.JournalEntryId == card.IssueJournalEntryId && l.Credit > 0).Select(l => l.AccountId).FirstOrDefaultAsync() : 0;
				int debitBack = await _db.JournalEntryLines.AsNoTracking()
					.Where(l => l.JournalEntryId == card.IssueJournalEntryId && l.Debit > 0).Select(l => l.AccountId).FirstOrDefaultAsync();
				if (liability != 0 && debitBack != 0)
				{
					var (jok, jerr, _je) = await _journals.CreateAndPostAsync(new JournalEntryInput
					{
						CompanyID = companyId, EntryDate = DateTime.Today, JournalType = "Auto",
						SourceType = "GiftCardVoid", SourceId = card.ID, Description = $"Gift card {card.Code} voided",
						Lines = new List<JournalLineInput>
						{
							new JournalLineInput { AccountId = liability, Debit = balance, Credit = 0, Description = "إلغاء التزام بطاقة هدية" },
							new JournalLineInput { AccountId = debitBack, Debit = 0, Credit = balance, Description = "ردّ قيمة بطاقة هدية" },
						},
					}, userId);
					if (!jok) return (false, "تعذّر ترحيل قيد الإلغاء: " + jerr);
				}
				_db.GiftCardMovements.Add(new GiftCardMovement { CompanyID = companyId, GiftCardId = card.ID, Kind = "Void", Amount = -balance, CreatedAt = DateTime.UtcNow, CreatedBy = userId });
			}
			card.Status = "Void";
			await _db.SaveChangesAsync();
			await tx.CommitAsync();
			return (true, null);
		}

		public async Task<List<GiftCardDto>> ListAsync(int companyId, string? term, string? status)
		{
			var q = _db.GiftCards.AsNoTracking().Where(g => g.CompanyID == companyId);
			var s = (status ?? "").Trim();
			if (s.Length > 0) q = q.Where(g => g.Status == s);
			var t = (term ?? "").Trim();
			if (t.Length > 0) q = q.Where(g => g.Code.Contains(t));
			var cards = await q.OrderByDescending(g => g.ID).Take(300).ToListAsync();
			var ids = cards.Select(c => c.ID).ToList();
			var bal = await _db.GiftCardMovements.AsNoTracking().Where(m => m.CompanyID == companyId && ids.Contains(m.GiftCardId))
				.GroupBy(m => m.GiftCardId).Select(g => new { Id = g.Key, B = g.Sum(x => (decimal?)x.Amount) ?? 0m }).ToDictionaryAsync(x => x.Id, x => x.B);
			var custIds = cards.Where(c => c.CustomerId != null).Select(c => c.CustomerId!.Value).Distinct().ToList();
			var custs = await _db.Customers.AsNoTracking().Where(c => custIds.Contains(c.ID)).ToDictionaryAsync(c => c.ID, c => c.Name);
			return cards.Select(c => new GiftCardDto
			{
				Id = c.ID, Code = c.Code, CustomerId = c.CustomerId,
				CustomerName = c.CustomerId != null && custs.TryGetValue(c.CustomerId.Value, out var nm) ? nm : "",
				InitialAmount = c.InitialAmount, Balance = bal.TryGetValue(c.ID, out var b) ? b : 0m,
				Status = c.Status, ExpiryDate = c.ExpiryDate, CreatedAt = c.CreatedAt,
			}).ToList();
		}

		public async Task<(GiftCardDto? card, List<GiftCardMoveDto> moves)> GetAsync(int companyId, int giftCardId)
		{
			var c = await _db.GiftCards.AsNoTracking().FirstOrDefaultAsync(g => g.ID == giftCardId && g.CompanyID == companyId);
			if (c == null) return (null, new());
			var moves = await _db.GiftCardMovements.AsNoTracking().Where(m => m.CompanyID == companyId && m.GiftCardId == giftCardId)
				.OrderByDescending(m => m.ID).Select(m => new GiftCardMoveDto { Kind = m.Kind, Amount = m.Amount, CreatedAt = m.CreatedAt, SourceInvoiceId = m.SourceInvoiceId }).ToListAsync();
			string cust = c.CustomerId != null ? await _db.Customers.AsNoTracking().Where(x => x.ID == c.CustomerId).Select(x => x.Name).FirstOrDefaultAsync() ?? "" : "";
			var dto = new GiftCardDto { Id = c.ID, Code = c.Code, CustomerId = c.CustomerId, CustomerName = cust, InitialAmount = c.InitialAmount, Balance = moves.Sum(m => m.Amount), Status = c.Status, ExpiryDate = c.ExpiryDate, CreatedAt = c.CreatedAt };
			return (dto, moves);
		}
	}

	// THE TILL'S SIDE OF A CARD, on the caller's DbContext and therefore inside the caller's settlement transaction
	// (the LoyaltyPointsHelper pattern): the order engine needs no new dependency to spend a card or give it back.
	// Errors are English resource keys; the till translates them.
	public static class GiftCardLedger
	{
		public static async Task<decimal> BalanceAsync(CrossDbContext db, int companyId, int giftCardId) =>
			await db.GiftCardMovements.AsNoTracking().Where(m => m.CompanyID == companyId && m.GiftCardId == giftCardId)
				.SumAsync(m => (decimal?)m.Amount) ?? 0m;

		// A card the till may spend: it exists in this company, is active and has not expired.
		public static async Task<(GiftCard? card, decimal balance, string? error)> FindUsableAsync(CrossDbContext db, int companyId, string? code)
		{
			var c = (code ?? "").Trim();
			if (c.Length == 0) return (null, 0m, "Enter the gift card number.");
			var card = await db.GiftCards.FirstOrDefaultAsync(g => g.CompanyID == companyId && g.Code == c);
			if (card == null) return (null, 0m, "No gift card has this number.");
			if (card.Status != "Active") return (null, 0m, "This gift card has been cancelled.");
			if (card.ExpiryDate != null && card.ExpiryDate.Value.Date < DateTime.Today) return (null, 0m, "This gift card has expired.");
			return (card, await BalanceAsync(db, companyId, card.ID), null);
		}

		// Spend `amount` from the card against an invoice. The balance is re-read HERE, inside the settlement, so two
		// tills cannot both spend the same money; one redemption per (invoice, card), so a retried settlement is a no-op.
		public static async Task<(bool ok, string? error, decimal moved)> RedeemAsync(CrossDbContext db, int companyId, int invoiceId, string code, decimal amount, int? userId)
		{
			if (amount <= 0) return (true, null, 0m);
			var (card, balance, err) = await FindUsableAsync(db, companyId, code);
			if (card == null) return (false, err, 0m);
			if (await db.GiftCardMovements.AnyAsync(m => m.SourceInvoiceId == invoiceId && m.GiftCardId == card.ID && m.Kind == "Redeem"))
				return (true, null, 0m);
			if (amount > balance) return (false, "The gift card balance is not enough.", 0m);
			db.GiftCardMovements.Add(new GiftCardMovement
			{
				CompanyID = companyId, GiftCardId = card.ID, Kind = "Redeem", Amount = -amount,
				SourceInvoiceId = invoiceId, SourceDocType = "PosRedeem", CreatedAt = DateTime.UtcNow, CreatedBy = userId,
			});
			await db.SaveChangesAsync();
			return (true, null, -amount);
		}

		// A paid sale was cancelled: give back to each card what it paid. The receipt reversal has already restored the
		// liability in the GL; without this the shop would owe the money again while the card still showed it spent.
		// Reverse-never-delete, and idempotent: a redemption already reversed is not reversed twice.
		public static async Task ReverseRedeemForInvoiceAsync(CrossDbContext db, int companyId, int invoiceId, int? userId)
		{
			if (invoiceId <= 0) return;
			var moves = await db.GiftCardMovements.Where(m => m.CompanyID == companyId && m.SourceInvoiceId == invoiceId
				&& (m.Kind == "Redeem" || m.Kind == "RedeemReversal")).ToListAsync();
			foreach (var g in moves.GroupBy(m => m.GiftCardId))
			{
				decimal open = -(g.Where(m => m.Kind == "Redeem").Sum(m => m.Amount) + g.Where(m => m.Kind == "RedeemReversal").Sum(m => m.Amount));
				if (open <= 0) continue;
				db.GiftCardMovements.Add(new GiftCardMovement
				{
					CompanyID = companyId, GiftCardId = g.Key, Kind = "RedeemReversal", Amount = open,
					SourceInvoiceId = invoiceId, SourceDocType = "PosVoid", CreatedAt = DateTime.UtcNow, CreatedBy = userId,
				});
			}
			await db.SaveChangesAsync();
		}
	}
}
