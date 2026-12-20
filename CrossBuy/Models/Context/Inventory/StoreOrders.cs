namespace CrossBuy.Models.Context.Inventory
{
	// GAPS §22 PHASE 1 (deploy/sql/store_web_orders.sql, SQL-119): a shopper's order from the online store.
	//
	// The anonymous storefront writes ONLY these intake rows - like a CRM web-form submission. It never writes a customer,
	// a sales order, stock or a journal. A signed-in employee accepts the web order, and only then does the existing
	// SellingService create the customer's sales order. A rejected order keeps its reason.

	/// <summary>One row per company: the store's delivery and ordering policy. No row = the defaults below.</summary>
	public class StoreSetting
	{
		public int CompanyID { get; set; }
		public decimal ShippingFee { get; set; }
		/// <summary>An order whose goods total reaches this ships free. Null = never free.</summary>
		public decimal? FreeShippingFrom { get; set; }
		/// <summary>False (the default) refuses an order for more than the stock on hand.</summary>
		public bool SellOutOfStock { get; set; }
		public int MaxQtyPerLine { get; set; } = 20;
		public DateTime? UpdatedAt { get; set; }
		public string? UpdatedBy { get; set; }
	}

	public static class StoreOrderStatus
	{
		public const string New = "New";
		public const string Accepted = "Accepted";
		public const string Rejected = "Rejected";
		public static readonly string[] All = { New, Accepted, Rejected };
	}

	public class StoreOrder
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		/// <summary>WEB-00001, given right after the row is first saved (it is built from the ID).</summary>
		public string? OrderNo { get; set; }
		/// <summary>The shopper's link to their order. Random, never the ID: the IDs are sequential and guessable.</summary>
		public string PublicKey { get; set; } = "";
		/// <summary>Made by the shopper's browser once per checkout, so a double click or a resend places ONE order.</summary>
		public string ClientKey { get; set; } = "";
		public string Status { get; set; } = StoreOrderStatus.New;
		public string CustomerName { get; set; } = "";
		public string Phone { get; set; } = "";
		public string? Email { get; set; }
		public string Country { get; set; } = "";
		public string City { get; set; } = "";
		public string? Area { get; set; }
		public string AddressLine { get; set; } = "";
		public string? Notes { get; set; }
		public int? CurrencyId { get; set; }
		public decimal SubTotal { get; set; }
		public decimal TaxTotal { get; set; }
		public decimal ShippingFee { get; set; }
		public decimal GrandTotal { get; set; }
		public DateTime CreatedAt { get; set; }
		public int? CustomerId { get; set; }
		public int? SalesOrderId { get; set; }
		public DateTime? DecidedAt { get; set; }
		public string? DecidedBy { get; set; }
		public string? RejectReason { get; set; }
		public List<StoreOrderLine> Lines { get; set; } = new();
	}

	/// <summary>A snapshot: the code, name and price are frozen as the shopper saw them (no English twin, by the
	/// snapshot rule - the row records what the order said, not what the item says today).</summary>
	public class StoreOrderLine
	{
		public int ID { get; set; }
		public int StoreOrderId { get; set; }
		public int LineNo { get; set; }
		public int ItemId { get; set; }
		public string ItemCode { get; set; } = "";
		public string ItemName { get; set; } = "";
		public decimal Qty { get; set; }
		public decimal UnitPrice { get; set; }
		public decimal TaxRate { get; set; }
		public decimal LineTotal { get; set; }
	}
}
