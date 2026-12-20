using System.Security.Cryptography;
using System.Text.RegularExpressions;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Inventory;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// GAPS §22 PHASE 1: the online store's cart and cash-on-delivery order.
	//
	// THE SHOPPER WRITES ONLY THE INTAKE. Placing an order writes one StoreOrder and its lines, priced HERE from the
	// published catalogue - never from a price the browser sent. No customer, sales order, stock or journal is written
	// by an anonymous request. A signed-in employee accepts the order; only then does SellingService create the
	// customer's sales order, in one transaction with the customer and the order's new status.
	//
	// Messages are English sentences that the store and inventory views translate by key (StoreCatalogService has no
	// localizer either). A field error is keyed by the input's name, so the view prints it in red under that field.

	public class StoreCartLineInput
	{
		public string? Slug { get; set; }
		public decimal Qty { get; set; }
	}

	public class StoreCheckoutInput
	{
		public string? ClientKey { get; set; }
		public string? CustomerName { get; set; }
		public string? Phone { get; set; }
		public string? Email { get; set; }
		public string? Country { get; set; }
		public string? City { get; set; }
		public string? Area { get; set; }
		public string? AddressLine { get; set; }
		public string? Notes { get; set; }
		public List<StoreCartLineInput> Lines { get; set; } = new();
	}

	public class StorePricedLine
	{
		public string Slug { get; set; } = "";
		public int ItemId { get; set; }
		public string Code { get; set; } = "";
		public string Name { get; set; } = "";
		public string? Image { get; set; }
		public decimal Qty { get; set; }
		public decimal UnitPrice { get; set; }
		public decimal TaxRate { get; set; }
		public decimal LineTotal { get; set; }
		public decimal Tax { get; set; }
		/// <summary>Null for an item that does not count stock (a service, a bundle).</summary>
		public decimal? StockQty { get; set; }
		/// <summary>An English sentence the view translates; {0} is ErrorArg.</summary>
		public string? Error { get; set; }
		public string? ErrorArg { get; set; }
	}

	public class StorePricedCart
	{
		public List<StorePricedLine> Lines { get; set; } = new();
		/// <summary>Slugs the shopper's cart holds that are no longer on sale; the browser drops them.</summary>
		public List<string> Gone { get; set; } = new();
		public decimal SubTotal { get; set; }
		public decimal TaxTotal { get; set; }
		public decimal ShippingFee { get; set; }
		public decimal GrandTotal { get; set; }
		public decimal? FreeShippingFrom { get; set; }
		public int Decimals { get; set; } = 2;
		public int? CurrencyId { get; set; }
		public int MaxQtyPerLine { get; set; }
		public string? Error { get; set; }
		public bool Ok => Error == null && Lines.Count > 0 && Lines.All(l => l.Error == null);
	}

	public class StoreOrderResult
	{
		public bool Ok { get; set; }
		public Dictionary<string, string> FieldErrors { get; set; } = new(StringComparer.Ordinal);
		public string? Error { get; set; }
		public StorePricedCart? Cart { get; set; }
		public string? PublicKey { get; set; }
		public string? OrderNo { get; set; }
		/// <summary>The same checkout arrived again (a double click, a resend): the first order is returned, none is added.</summary>
		public bool Repeated { get; set; }
	}

	public class StoreOrderRow
	{
		public int Id { get; set; }
		public string? OrderNo { get; set; }
		public DateTime CreatedAt { get; set; }
		public string CustomerName { get; set; } = "";
		public string Phone { get; set; } = "";
		public string City { get; set; } = "";
		public string Country { get; set; } = "";
		public decimal GrandTotal { get; set; }
		public string Status { get; set; } = "";
		public int? SalesOrderId { get; set; }
		public string? SalesOrderNo { get; set; }
	}

	public interface IStoreOrderService
	{
		Task<StoreSetting> GetSettingsAsync(int companyId);
		Task<(bool ok, Dictionary<string, string> errors)> SaveSettingsAsync(int companyId, StoreSetting input, string? userId);
		Task<StorePricedCart> PriceCartAsync(int companyId, IEnumerable<StoreCartLineInput>? lines);
		Task<StoreOrderResult> PlaceAsync(int companyId, StoreCheckoutInput input);
		Task<StoreOrder?> GetByPublicKeyAsync(int companyId, string? publicKey);
		Task<StoreOrder?> GetAsync(int companyId, int id);
		IQueryable<StoreOrderRow> Search(int companyId, string? q, string? status);
		Task<int> CountNewAsync(int companyId);
		Task<(bool ok, string? error, int? salesOrderId)> AcceptAsync(int companyId, int id, int? warehouseId, string? userId);
		Task<(bool ok, string? error)> RejectAsync(int companyId, int id, string? reason, string? userId);
	}

	public class StoreOrderService : IStoreOrderService
	{
		public const int MaxLines = 30;
		public const int MaxNameLength = 120, MaxCityLength = 80, MaxAddressLength = 300, MaxNotesLength = 500, MaxEmailLength = 160, MaxReasonLength = 300;
		/// <summary>The countries the store delivers to; the slice's CK_StoreOrders_Country holds the same list.</summary>
		public static readonly string[] Countries = { "KW", "SA", "AE", "BH", "QA", "OM", "EG" };

		// The English sentences, written once: the views translate them by key, and the tests pin them.
		public const string ErrRequired = "This field is required.";
		public const string ErrTooLong = "This is too long.";
		public const string ErrPhone = "Enter a phone number of 7 to 15 digits.";
		public const string ErrEmail = "Enter a valid e-mail address.";
		public const string ErrCountry = "Choose a country we deliver to.";
		public const string ErrCartEmpty = "Your cart is empty.";
		public const string ErrCartTooLong = "A cart holds at most 30 products.";
		public const string ErrCartChanged = "Your cart needs your attention before you can order.";
		public const string ErrCheckout = "This checkout could not be read. Reload the page and try again.";
		public const string ErrQtyWhole = "Choose a whole number of at least 1.";
		public const string ErrQtyMax = "At most {0} of one product per order.";
		public const string ErrOutOfStock = "Out of stock.";
		public const string ErrOnlyLeft = "Only {0} left in stock.";
		public const string ErrDecided = "This web order was already accepted or rejected.";
		public const string ErrNotFound = "Web order not found.";
		public const string ErrWarehouse = "Choose a warehouse of this company.";
		public const string ErrReason = "Write the reason for rejecting this order.";
		public const string ErrFeeNegative = "The delivery fee cannot be negative.";
		public const string ErrFreeFrom = "Free delivery starts at an amount above zero.";
		public const string ErrMaxQty = "Choose a number from 1 to 1000.";
		/// <summary>The sales-order line that carries the delivery fee. A snapshot, so one language (English).</summary>
		public const string DeliveryFeeLine = "Delivery fee";

		private static readonly Regex ClientKeyShape = new("^[A-Za-z0-9-]{8,64}$", RegexOptions.CultureInvariant);

		private readonly CrossDbContext _db;
		private readonly ICurrencyService _currency;
		private readonly ICurrencyRounding _rounding;
		private readonly ISellingService _sell;
		private readonly IReceivableService _receivables;

		public StoreOrderService(CrossDbContext db, ICurrencyService currency, ICurrencyRounding rounding, ISellingService sell, IReceivableService receivables)
		{ _db = db; _currency = currency; _rounding = rounding; _sell = sell; _receivables = receivables; }

		// ---------------- settings ----------------

		public async Task<StoreSetting> GetSettingsAsync(int companyId) =>
			await _db.StoreSettings.AsNoTracking().FirstOrDefaultAsync(s => s.CompanyID == companyId)
			?? new StoreSetting { CompanyID = companyId };   // no row = the defaults: no fee, stock is respected, 20 a line

		public async Task<(bool ok, Dictionary<string, string> errors)> SaveSettingsAsync(int companyId, StoreSetting input, string? userId)
		{
			var errors = new Dictionary<string, string>(StringComparer.Ordinal);
			if (input.ShippingFee < 0) errors[nameof(StoreSetting.ShippingFee)] = ErrFeeNegative;
			if (input.FreeShippingFrom is <= 0) errors[nameof(StoreSetting.FreeShippingFrom)] = ErrFreeFrom;
			if (input.MaxQtyPerLine is < 1 or > 1000) errors[nameof(StoreSetting.MaxQtyPerLine)] = ErrMaxQty;
			if (errors.Count > 0) return (false, errors);

			var row = await _db.StoreSettings.FirstOrDefaultAsync(s => s.CompanyID == companyId);
			if (row == null) { row = new StoreSetting { CompanyID = companyId }; _db.StoreSettings.Add(row); }
			row.ShippingFee = input.ShippingFee;
			row.FreeShippingFrom = input.FreeShippingFrom;
			row.SellOutOfStock = input.SellOutOfStock;
			row.MaxQtyPerLine = input.MaxQtyPerLine;
			row.UpdatedAt = DateTime.UtcNow;
			row.UpdatedBy = userId;
			await _db.SaveChangesAsync();
			return (true, errors);
		}

		// ---------------- the cart, priced by the server ----------------

		public async Task<StorePricedCart> PriceCartAsync(int companyId, IEnumerable<StoreCartLineInput>? lines)
		{
			var settings = await GetSettingsAsync(companyId);
			var currencyId = await _currency.GetFunctionalCurrencyIdAsync(companyId, null);
			var dp = await _rounding.DecimalsAsync(companyId, currencyId);
			decimal R(decimal v) => Math.Round(v, dp, MidpointRounding.AwayFromZero);
			var cart = new StorePricedCart { Decimals = dp, CurrencyId = currencyId, MaxQtyPerLine = settings.MaxQtyPerLine, FreeShippingFrom = settings.FreeShippingFrom };

			// One line per product: the same product twice is added up, in the order the shopper first chose it.
			var wanted = new List<(string slug, decimal qty)>();
			foreach (var l in lines ?? Enumerable.Empty<StoreCartLineInput>())
			{
				var slug = StoreCatalogService.Slug(l.Slug);
				if (slug == null || slug.Length > 100) continue;
				var at = wanted.FindIndex(w => w.slug == slug);
				if (at < 0) wanted.Add((slug, l.Qty)); else wanted[at] = (slug, wanted[at].qty + l.Qty);
			}
			if (wanted.Count == 0) { cart.Error = ErrCartEmpty; return cart; }
			if (wanted.Count > MaxLines) { cart.Error = ErrCartTooLong; return cart; }

			var arabic = DisplayName.IsArabic;
			var slugs = wanted.Select(w => w.slug).ToList();
			// The published catalogue only, as the store pages show it. The code matches its slug under the column's
			// case-insensitive collation, and each row is mapped back through Slug() so the match is exact here too.
			var items = await _db.Items.AsNoTracking()
				.Where(p => p.CompanyID == companyId && p.IsActive && p.StorePublished && p.SalesPrice > 0 && slugs.Contains(p.ItemCode))
				.Select(p => new { p.ID, p.ItemCode, p.Name, p.NameEn, p.SalesPrice, p.ImagePath, p.ItemType, p.IsComposite, p.CompositeType, p.DefaultTaxCodeId })
				.ToListAsync();
			var byslug = items.GroupBy(i => StoreCatalogService.Slug(i.ItemCode)!).ToDictionary(g => g.Key, g => g.First());

			var taxIds = items.Where(i => i.DefaultTaxCodeId != null).Select(i => i.DefaultTaxCodeId!.Value).Distinct().ToList();
			var rates = taxIds.Count == 0 ? new Dictionary<int, decimal>() : await _db.TaxCodes.AsNoTracking()
				.Where(t => t.CompanyID == companyId && t.IsActive && taxIds.Contains(t.ID))
				.ToDictionaryAsync(t => t.ID, t => t.Rate);

			var stocked = items.Where(i => StoreCatalogService.CountsStock(i.ItemType, i.IsComposite, i.CompositeType)).Select(i => i.ID).ToList();
			// StockBalance carries no company filter by design, so the company is named explicitly.
			var onHand = stocked.Count == 0 ? new Dictionary<int, decimal>() : await _db.StockBalances.AsNoTracking()
				.Where(b => b.CompanyID == companyId && stocked.Contains(b.ItemId))
				.GroupBy(b => b.ItemId).Select(g => new { g.Key, Q = g.Sum(x => x.QtyOnHand) })
				.ToDictionaryAsync(x => x.Key, x => x.Q);

			foreach (var (slug, qty) in wanted)
			{
				if (!byslug.TryGetValue(slug, out var it)) { cart.Gone.Add(slug); continue; }
				var line = new StorePricedLine
				{
					Slug = slug, ItemId = it.ID, Code = it.ItemCode, Image = it.ImagePath,
					Name = arabic ? it.Name : (string.IsNullOrWhiteSpace(it.NameEn) ? it.Name : it.NameEn!),
					Qty = qty, UnitPrice = it.SalesPrice!.Value,
					TaxRate = it.DefaultTaxCodeId != null && rates.TryGetValue(it.DefaultTaxCodeId.Value, out var r) ? r : 0m,
					StockQty = stocked.Contains(it.ID) ? (onHand.TryGetValue(it.ID, out var q) ? q : 0m) : null,
				};
				if (qty < 1 || qty != Math.Floor(qty)) line.Error = ErrQtyWhole;
				else if (qty > settings.MaxQtyPerLine) { line.Error = ErrQtyMax; line.ErrorArg = settings.MaxQtyPerLine.ToString(System.Globalization.CultureInfo.InvariantCulture); }
				else if (line.StockQty != null && !settings.SellOutOfStock && qty > line.StockQty.Value)
				{
					if (line.StockQty.Value < 1) line.Error = ErrOutOfStock;
					else { line.Error = ErrOnlyLeft; line.ErrorArg = Math.Floor(line.StockQty.Value).ToString("0", System.Globalization.CultureInfo.InvariantCulture); }
				}
				// The sales order's own arithmetic (SellingService.CreateSalesOrderAsync), so the two totals agree.
				line.LineTotal = R(line.Qty * line.UnitPrice);
				line.Tax = R(line.LineTotal * line.TaxRate / 100m);
				cart.Lines.Add(line);
			}
			if (cart.Lines.Count == 0) { cart.Error = ErrCartEmpty; return cart; }

			cart.SubTotal = R(cart.Lines.Sum(l => l.LineTotal));
			cart.TaxTotal = R(cart.Lines.Sum(l => l.Tax));
			var free = settings.FreeShippingFrom != null && cart.SubTotal >= settings.FreeShippingFrom.Value;
			cart.ShippingFee = free ? 0m : R(settings.ShippingFee);
			cart.GrandTotal = cart.SubTotal + cart.TaxTotal + cart.ShippingFee;
			return cart;
		}

		// ---------------- placing the order (anonymous) ----------------

		public static Dictionary<string, string> Validate(StoreCheckoutInput i)
		{
			var e = new Dictionary<string, string>(StringComparer.Ordinal);
			void Need(string field, string? v, int max)
			{
				if (string.IsNullOrWhiteSpace(v)) e[field] = ErrRequired;
				else if (v.Trim().Length > max) e[field] = ErrTooLong;
			}
			void Max(string field, string? v, int max) { if (!string.IsNullOrWhiteSpace(v) && v.Trim().Length > max) e[field] = ErrTooLong; }

			Need(nameof(i.CustomerName), i.CustomerName, MaxNameLength);
			if (string.IsNullOrWhiteSpace(i.Phone)) e[nameof(i.Phone)] = ErrRequired;
			else if (NormalisePhone(i.Phone) == null) e[nameof(i.Phone)] = ErrPhone;
			if (!string.IsNullOrWhiteSpace(i.Email))
			{
				var m = i.Email.Trim();
				if (m.Length > MaxEmailLength) e[nameof(i.Email)] = ErrTooLong;
				else if (!System.Net.Mail.MailAddress.TryCreate(m, out var a) || a.Address != m || !m.Contains('.')) e[nameof(i.Email)] = ErrEmail;
			}
			if (string.IsNullOrWhiteSpace(i.Country)) e[nameof(i.Country)] = ErrRequired;
			else if (!Countries.Contains(i.Country.Trim().ToUpperInvariant())) e[nameof(i.Country)] = ErrCountry;
			Need(nameof(i.City), i.City, MaxCityLength);
			Max(nameof(i.Area), i.Area, MaxCityLength);
			Need(nameof(i.AddressLine), i.AddressLine, MaxAddressLength);
			Max(nameof(i.Notes), i.Notes, MaxNotesLength);
			return e;
		}

		/// <summary>Keeps a leading + and the digits; 7 to 15 digits (E.164 allows 15). Null when it is not a phone number.</summary>
		public static string? NormalisePhone(string? raw)
		{
			if (string.IsNullOrWhiteSpace(raw)) return null;
			var t = raw.Trim();
			if (t.Any(c => !(char.IsAsciiDigit(c) || c is '+' or ' ' or '-' or '(' or ')'))) return null;
			if (t.IndexOf('+') > 0 || t.Count(c => c == '+') > 1) return null;
			var digits = new string(t.Where(char.IsAsciiDigit).ToArray());
			if (digits.Length is < 7 or > 15) return null;
			return (t.StartsWith('+') ? "+" : "") + digits;
		}

		public async Task<StoreOrderResult> PlaceAsync(int companyId, StoreCheckoutInput input)
		{
			var res = new StoreOrderResult();
			var key = input.ClientKey?.Trim();
			if (key == null || !ClientKeyShape.IsMatch(key)) { res.Error = ErrCheckout; return res; }

			// THE SAME CHECKOUT TWICE IS ONE ORDER. Asked first, so a resend after a success answers with that order even
			// if the cart has changed since (the shopper sees what they actually ordered).
			var earlier = await _db.StoreOrders.AsNoTracking().Where(o => o.CompanyID == companyId && o.ClientKey == key)
				.Select(o => new { o.PublicKey, o.OrderNo }).FirstOrDefaultAsync();
			if (earlier != null) return new StoreOrderResult { Ok = true, Repeated = true, PublicKey = earlier.PublicKey, OrderNo = earlier.OrderNo };

			res.FieldErrors = Validate(input);
			var cart = await PriceCartAsync(companyId, input.Lines);
			res.Cart = cart;
			if (!cart.Ok) res.Error = cart.Error ?? ErrCartChanged;
			if (res.FieldErrors.Count > 0 || res.Error != null) return res;

			var order = new StoreOrder
			{
				CompanyID = companyId,   // the pinned store company, passed by the caller - never a value from the request
				PublicKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(),
				ClientKey = key,
				Status = StoreOrderStatus.New,
				CustomerName = input.CustomerName!.Trim(),
				Phone = NormalisePhone(input.Phone)!,
				Email = string.IsNullOrWhiteSpace(input.Email) ? null : input.Email.Trim(),
				Country = input.Country!.Trim().ToUpperInvariant(),
				City = input.City!.Trim(),
				Area = string.IsNullOrWhiteSpace(input.Area) ? null : input.Area.Trim(),
				AddressLine = input.AddressLine!.Trim(),
				Notes = string.IsNullOrWhiteSpace(input.Notes) ? null : input.Notes.Trim(),
				CurrencyId = cart.CurrencyId,
				SubTotal = cart.SubTotal, TaxTotal = cart.TaxTotal, ShippingFee = cart.ShippingFee, GrandTotal = cart.GrandTotal,
				CreatedAt = DateTime.UtcNow,
			};
			int n = 1;
			foreach (var l in cart.Lines)
				order.Lines.Add(new StoreOrderLine
				{
					LineNo = n++, ItemId = l.ItemId, ItemCode = l.Code, ItemName = l.Name,
					Qty = l.Qty, UnitPrice = l.UnitPrice, TaxRate = l.TaxRate, LineTotal = l.LineTotal,
				});

			await using (var tx = await ScopedTx.BeginOrJoinAsync(_db))
			{
				try
				{
					_db.StoreOrders.Add(order);
					await _db.SaveChangesAsync();
					order.OrderNo = $"WEB-{order.ID:D5}";
					await _db.SaveChangesAsync();
					await tx.CommitAsync();
				}
				catch (DbUpdateException)
				{
					// Two copies of the same checkout raced past the first question; the unique key let one in. Roll
					// this one back and answer with the order that won. Any other failure is not ours to hide.
					await tx.RollbackAsync();
					if (!await KeyTakenAsync(companyId, key)) throw;
					var won = await _db.StoreOrders.AsNoTracking().Where(o => o.CompanyID == companyId && o.ClientKey == key)
						.Select(o => new { o.PublicKey, o.OrderNo }).FirstAsync();
					return new StoreOrderResult { Ok = true, Repeated = true, PublicKey = won.PublicKey, OrderNo = won.OrderNo };
				}
			}
			return new StoreOrderResult { Ok = true, PublicKey = order.PublicKey, OrderNo = order.OrderNo, Cart = cart };
		}

		private async Task<bool> KeyTakenAsync(int companyId, string key)
		{
			// A fresh question to the database: this context's tracker still holds the row that failed to insert.
			_db.ChangeTracker.Clear();
			return await _db.StoreOrders.AsNoTracking().AnyAsync(o => o.CompanyID == companyId && o.ClientKey == key);
		}

		public async Task<StoreOrder?> GetByPublicKeyAsync(int companyId, string? publicKey)
		{
			var k = publicKey?.Trim().ToLowerInvariant();
			if (k == null || k.Length != 32 || k.Any(c => !Uri.IsHexDigit(c))) return null;
			return await _db.StoreOrders.AsNoTracking().Include(o => o.Lines)
				.FirstOrDefaultAsync(o => o.CompanyID == companyId && o.PublicKey == k);
		}

		// ---------------- staff ----------------

		public async Task<StoreOrder?> GetAsync(int companyId, int id) =>
			await _db.StoreOrders.AsNoTracking().Include(o => o.Lines).FirstOrDefaultAsync(o => o.ID == id && o.CompanyID == companyId);

		public Task<int> CountNewAsync(int companyId) =>
			_db.StoreOrders.AsNoTracking().CountAsync(o => o.CompanyID == companyId && o.Status == StoreOrderStatus.New);

		public IQueryable<StoreOrderRow> Search(int companyId, string? q, string? status)
		{
			var rows = from o in _db.StoreOrders.AsNoTracking().Where(o => o.CompanyID == companyId)
					   join s in _db.SalesOrders.AsNoTracking() on o.SalesOrderId equals s.ID into sj
					   from s in sj.DefaultIfEmpty()
					   select new StoreOrderRow
					   {
						   Id = o.ID, OrderNo = o.OrderNo, CreatedAt = o.CreatedAt, CustomerName = o.CustomerName, Phone = o.Phone,
						   City = o.City, Country = o.Country, GrandTotal = o.GrandTotal, Status = o.Status,
						   SalesOrderId = o.SalesOrderId, SalesOrderNo = s != null ? s.OrderNo : null,
					   };
			var terms = SearchTerms.Parse(q);
			if (terms.Count > 0)
			{
				var pred = PredicateBuilder.AnyTerm<StoreOrderRow>(terms, t => r =>
					(r.OrderNo != null && r.OrderNo.Contains(t)) || r.CustomerName.Contains(t) || r.Phone.Contains(t) || r.City.Contains(t)
					|| (r.SalesOrderNo != null && r.SalesOrderNo.Contains(t)));
				if (pred != null) rows = rows.Where(pred);
			}
			if (!string.IsNullOrWhiteSpace(status) && StoreOrderStatus.All.Contains(status)) rows = rows.Where(r => r.Status == status);
			return rows;
		}

		public async Task<(bool ok, string? error, int? salesOrderId)> AcceptAsync(int companyId, int id, int? warehouseId, string? userId)
		{
			var order = await GetAsync(companyId, id);
			if (order == null) return (false, ErrNotFound, null);
			if (order.Status != StoreOrderStatus.New) return (false, ErrDecided, null);
			if (warehouseId != null && !await _db.Warehouses.AsNoTracking().AnyAsync(w => w.ID == warehouseId && w.CompanyID == companyId))
				return (false, ErrWarehouse, null);

			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			try
			{
				// CLAIM FIRST. One conditional UPDATE decides the race between two employees: only the request that moves
				// DecidedAt off null goes on, and the other is told the order was already decided.
				var now = DateTime.UtcNow;
				var claimed = await _db.StoreOrders
					.Where(o => o.ID == id && o.CompanyID == companyId && o.Status == StoreOrderStatus.New && o.DecidedAt == null)
					.ExecuteUpdateAsync(s => s.SetProperty(o => o.DecidedAt, now).SetProperty(o => o.DecidedBy, userId));
				if (claimed == 0) { await tx.RollbackAsync(); return (false, ErrDecided, null); }

				// The same phone in this company is the same customer: a returning shopper is not created twice.
				var customer = await _db.Customers.FirstOrDefaultAsync(c => c.CompanyID == companyId && c.IsActive && c.Phone == order.Phone);
				if (customer == null)
				{
					customer = await _receivables.CreateCustomerAsync(companyId, order.CustomerName, null, null, null);
					customer.Phone = order.Phone;
					customer.Email = order.Email;
				}
				customer.ShippingAddress = Address(order);
				if (string.IsNullOrWhiteSpace(customer.Address)) customer.Address = customer.ShippingAddress;
				await _db.SaveChangesAsync();

				var lines = order.Lines.OrderBy(l => l.LineNo).Select(l => new SoLineInput
				{
					ItemId = l.ItemId, ItemDescription = l.ItemName, Qty = l.Qty, UnitPrice = l.UnitPrice, TaxRate = l.TaxRate,
				}).ToList();
				// The fee is a line with no item: it never ships, and the order's first invoice bills it once.
				if (order.ShippingFee > 0)
					lines.Add(new SoLineInput { ItemId = null, ItemDescription = DeliveryFeeLine, Qty = 1, UnitPrice = order.ShippingFee, TaxRate = 0 });

				var (ok, err, so) = await _sell.CreateSalesOrderAsync(companyId, customer.ID, warehouseId, DateTime.Today, null,
					$"Online store order {order.OrderNo}, cash on delivery. {order.Notes}".Trim(), lines, userId, order.CurrencyId);
				if (!ok || so == null) { await tx.RollbackAsync(); return (false, err, null); }
				so.ClientKey = $"store:{order.ID}";   // one sales order per web order, held by UX on (CompanyID, ClientKey)

				var row = await _db.StoreOrders.FirstAsync(o => o.ID == id && o.CompanyID == companyId);
				row.Status = StoreOrderStatus.Accepted;
				row.CustomerId = customer.ID;
				row.SalesOrderId = so.ID;
				row.DecidedAt = now;
				row.DecidedBy = userId;
				await _db.SaveChangesAsync();
				await tx.CommitAsync();
				return (true, null, so.ID);
			}
			catch (Exception ex) when (ex is DbUpdateException or InvalidOperationException)
			{
				await tx.RollbackAsync();
				return (false, ex is InvalidOperationException ? ex.Message : "The order could not be accepted. Nothing was saved.", null);
			}
		}

		public async Task<(bool ok, string? error)> RejectAsync(int companyId, int id, string? reason, string? userId)
		{
			var why = reason?.Trim();
			if (string.IsNullOrEmpty(why)) return (false, ErrReason);
			if (why.Length > MaxReasonLength) return (false, ErrTooLong);
			if (!await _db.StoreOrders.AsNoTracking().AnyAsync(o => o.ID == id && o.CompanyID == companyId)) return (false, ErrNotFound);
			var now = DateTime.UtcNow;
			var done = await _db.StoreOrders
				.Where(o => o.ID == id && o.CompanyID == companyId && o.Status == StoreOrderStatus.New && o.DecidedAt == null)
				.ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, StoreOrderStatus.Rejected).SetProperty(o => o.RejectReason, why)
					.SetProperty(o => o.DecidedAt, now).SetProperty(o => o.DecidedBy, userId));
			return done == 0 ? (false, ErrDecided) : (true, null);
		}

		public static string Address(StoreOrder o) =>
			string.Join(", ", new[] { o.AddressLine, o.Area, o.City, o.Country }.Where(x => !string.IsNullOrWhiteSpace(x)));
	}
}
