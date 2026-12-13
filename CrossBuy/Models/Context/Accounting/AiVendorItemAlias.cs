using System;

namespace CrossBuy.Models.Context.Accounting
{
	/// HOW A SUPPLIER NAMES AN ITEM -> the item it is in this company. Written when a person saves an invoice
	/// that came from a photographed reading: the item they kept for a line is the answer for what was read on
	/// it. The next invoice from that supplier finds the item here before any guessing. See
	/// deploy/sql/ai_invoice_reading_001.sql and BL/Platform/Ai/InvoiceReadingMemory.cs.
	public class AiVendorItemAlias
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		public int VendorId { get; set; }
		/// The reading's distinctive words, stemmed and sorted (InvoiceReading.Key).
		public string ReadKey { get; set; } = "";
		/// The reading as printed, for a person to see.
		public string ReadAs { get; set; } = "";
		public int ItemId { get; set; }
		/// How many saved invoices confirmed it.
		public int Uses { get; set; } = 1;
		public DateTime CreatedAt { get; set; }
		public int? CreatedByEmployeeId { get; set; }
		public DateTime? UpdatedAt { get; set; }
		public int? UpdatedByEmployeeId { get; set; }
	}
}
