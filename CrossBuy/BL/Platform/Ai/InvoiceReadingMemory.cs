using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Documents;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace CrossBuy.BL.Platform.Ai
{
	// =================================================================================================
	// WHAT THE INVOICE READER KEEPS - three things the research said every invoice-capture system does and ours
	// did not (owner 2026-12-10, «نفذ كل اقتراحاتك»):
	//
	//  1. THE DUPLICATE CHECK. The supplier's own number (PI-2026-06061), normalised so «pi 2026 6061» is the
	//     same number, is looked up for the same vendor before an invoice is recorded twice and paid twice.
	//  2. THE PICTURE STAYS WITH THE INVOICE. The photographed invoice is attached to the purchase invoice it
	//     became, in the Central Document Platform (never a module file store) - an auditor asks for the original.
	//     Between reading and saving it is held in memory for this employee only, under a random token, for two
	//     hours; nothing is written until the invoice itself is saved.
	//  3. IT LEARNS. When a person saves an invoice that came from a reading, the item they kept for each line is
	//     remembered against what was read on it, for that supplier. The next invoice finds it at once.
	//
	// All three happen INSIDE the invoice's own Save, which the person has already confirmed - there is no
	// second save and no second question.
	// =================================================================================================
	public sealed record DuplicateInvoice(int Id, string? InvoiceNo, DateTime InvoiceDate, string? VendorInvoiceNo);

	public sealed record ReadLineChoice(string Read, int ItemId);

	public sealed class InvoiceReadingMemory
	{
		private const int MaxKey = 60, MaxRead = 200;
		private static readonly TimeSpan HoldPicture = TimeSpan.FromHours(2);

		private readonly CrossDbContext _db;
		private readonly IMemoryCache _cache;
		private readonly IPlatformDocumentService _docs;

		public InvoiceReadingMemory(CrossDbContext db, IMemoryCache cache, IPlatformDocumentService docs)
		{
			_db = db; _cache = cache; _docs = docs;
		}

		// ---- 1. the supplier's number -----------------------------------------------------------------

		/// «PI-2026-06061», «pi 2026 6061», «PI2026006061» -> one key: upper case, letters and digits only, each run
		/// of digits without its leading zeros. Empty when nothing is left.
		public static string InvoiceKey(string? number)
		{
			if (string.IsNullOrWhiteSpace(number)) return "";
			var sb = new StringBuilder();
			var digits = new StringBuilder();
			void Flush() { if (digits.Length > 0) { var d = digits.ToString().TrimStart('0'); sb.Append(d.Length == 0 ? "0" : d); digits.Clear(); } }
			foreach (var ch in number.Normalize(NormalizationForm.FormKC))
			{
				if (char.IsDigit(ch)) { digits.Append((char)('0' + (int)char.GetNumericValue(ch))); continue; }
				Flush();
				if (char.IsLetter(ch)) sb.Append(char.ToUpperInvariant(ch));
			}
			Flush();
			var key = sb.ToString();
			return key.Length > MaxKey ? key[..MaxKey] : key;
		}

		/// The same supplier invoice already recorded for this vendor (not a cancelled one), or null.
		public async Task<DuplicateInvoice?> FindDuplicateAsync(int companyId, int vendorId, string? vendorInvoiceNo, CancellationToken ct = default)
		{
			var key = InvoiceKey(vendorInvoiceNo);
			if (companyId <= 0 || vendorId <= 0 || key.Length == 0) return null;
			return await _db.PurchaseInvoices.AsNoTracking()
				.Where(p => p.CompanyID == companyId && p.VendorId == vendorId && p.VendorInvoiceKey == key && p.Status != "Cancelled")
				.OrderBy(p => p.ID)
				.Select(p => new DuplicateInvoice(p.ID, p.InvoiceNo, p.InvoiceDate, p.VendorInvoiceNo))
				.FirstOrDefaultAsync(ct);
		}

		/// Writes the supplier's number on a just-recorded invoice.
		public async Task SetVendorInvoiceNoAsync(int companyId, int invoiceId, string? vendorInvoiceNo, CancellationToken ct = default)
		{
			var no = (vendorInvoiceNo ?? "").Trim();
			if (no.Length == 0) return;
			if (no.Length > MaxKey) no = no[..MaxKey];
			var key = InvoiceKey(no);
			await _db.PurchaseInvoices.Where(p => p.ID == invoiceId && p.CompanyID == companyId)
				.ExecuteUpdateAsync(u => u.SetProperty(p => p.VendorInvoiceNo, no).SetProperty(p => p.VendorInvoiceKey, key.Length == 0 ? null : key), ct);
		}

		// ---- 2. the picture ---------------------------------------------------------------------------

		private sealed record HeldPicture(byte[] Bytes, string ContentType, string FileName, int? MailMessageId = null);

		private static string CacheKey(int companyId, int employeeId, string token) => $"ai-invoice-picture:{companyId}:{employeeId}:{token}";

		/// Holds the picture for this employee until their invoice is saved. Returns the token the form carries.
		/// mailMessageId: the mail the file came in with, so the mail can later say which invoice it became.
		public string Hold(int companyId, int employeeId, byte[] bytes, string contentType, int? mailMessageId = null)
		{
			var token = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
			var ext = contentType switch
			{
				"image/png" => ".png", "image/bmp" => ".bmp", "application/pdf" => ".pdf",
				"application/json" => ".json", "application/xml" => ".xml", _ => ".jpg",
			};
			_cache.Set(CacheKey(companyId, employeeId, token), new HeldPicture(bytes, contentType, "supplier-invoice" + ext, mailMessageId),
				new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = HoldPicture, Size = null });
			return token;
		}

		/// Attaches the held picture to the saved invoice, through the document platform (which checks the person
		/// may attach to it). False when there is no picture under that token for this person, or it was refused.
		public async Task<bool> AttachAsync(int companyId, int employeeId, string? token, int invoiceId, string? invoiceNo, CancellationToken ct = default)
		{
			if (string.IsNullOrWhiteSpace(token) || token.Length != 32 || !token.All(Uri.IsHexDigit)) return false;
			var key = CacheKey(companyId, employeeId, token);
			if (!_cache.TryGetValue(key, out HeldPicture? held) || held == null) return false;
			using var stream = new MemoryStream(held.Bytes, writable: false);
			var r = await _docs.UploadAsync(new DocumentUploadRequest
			{
				EntityType = EntityRegistry.PurchaseInvoice,
				EntityId = invoiceId,
				FileName = held.FileName,
				ContentType = held.ContentType,
				DocumentNumber = invoiceNo,
				Reason = "Photographed supplier invoice, read into this purchase invoice",
				Metadata = held.MailMessageId is int mid ? System.Text.Json.JsonSerializer.Serialize(new { mailMessageId = mid }) : null,
			}, stream, ct);
			if (r.Ok) _cache.Remove(key);
			return r.Ok;
		}

		/// THE INVOICE A MAIL BECAME: invoices whose attached supplier file came in with this mail (its id kept in the
		/// document's metadata when the invoice was saved from the mail). Read-only.
		public async Task<List<(int Id, string? InvoiceNo)>> InvoicesFromMailAsync(int companyId, int mailMessageId, CancellationToken ct = default)
		{
			var tag = "\"mailMessageId\":" + mailMessageId + "}";
			var ids = await _db.Set<CrossBuy.Models.Context.Documents.PlatformDocument>().AsNoTracking()
				.Where(d => d.CompanyID == companyId && d.EntityType == EntityRegistry.PurchaseInvoice && d.Metadata != null && d.Metadata.EndsWith(tag))
				.Select(d => d.EntityId).Distinct().Take(5).ToListAsync(ct);
			if (ids.Count == 0) return new();
			return (await _db.PurchaseInvoices.AsNoTracking().Where(p => p.CompanyID == companyId && ids.Contains(p.ID))
				.Select(p => new { p.ID, p.InvoiceNo }).ToListAsync(ct)).Select(p => (p.ID, p.InvoiceNo)).ToList();
		}

		// ---- 3. what it learns ------------------------------------------------------------------------

		/// What was remembered for this vendor: reading key -> item id (active items only).
		public async Task<Dictionary<string, int>> AliasesAsync(int companyId, int vendorId, CancellationToken ct = default)
		{
			if (companyId <= 0 || vendorId <= 0) return new();
			var rows = await (from a in _db.AiVendorItemAliases.AsNoTracking()
							  join i in _db.Items.AsNoTracking() on a.ItemId equals i.ID
							  where a.CompanyID == companyId && a.VendorId == vendorId && i.CompanyID == companyId && i.IsActive
							  select new { a.ReadKey, a.ItemId }).ToListAsync(ct);
			return rows.GroupBy(r => r.ReadKey).ToDictionary(g => g.Key, g => g.First().ItemId);
		}

		/// Remembers the item kept for each line that came from a reading. The newest answer wins; a confirmed one
		/// counts one more use. Items of another company are ignored.
		public async Task RememberAsync(int companyId, int employeeId, int vendorId, IEnumerable<ReadLineChoice> choices, DateTime nowUtc, CancellationToken ct = default)
		{
			if (companyId <= 0 || vendorId <= 0) return;
			var wanted = choices
				.Select(c => (key: InvoiceReading.Key(c.Read), read: (c.Read ?? "").Trim(), c.ItemId))
				.Where(c => c.key.Length > 0 && c.ItemId > 0)
				.GroupBy(c => c.key).Select(g => g.Last()).Take(60).ToList();
			if (wanted.Count == 0) return;

			var ids = wanted.Select(w => w.ItemId).Distinct().ToList();
			var mine = await _db.Items.AsNoTracking().Where(i => ids.Contains(i.ID) && i.CompanyID == companyId).Select(i => i.ID).ToListAsync(ct);
			var keys = wanted.Select(w => w.key).ToList();
			var existing = await _db.AiVendorItemAliases.Where(a => a.CompanyID == companyId && a.VendorId == vendorId && keys.Contains(a.ReadKey)).ToListAsync(ct);

			foreach (var w in wanted.Where(w => mine.Contains(w.ItemId)))
			{
				var read = w.read.Length > MaxRead ? w.read[..MaxRead] : w.read;
				var row = existing.FirstOrDefault(a => a.ReadKey == w.key);
				if (row == null)
				{
					_db.AiVendorItemAliases.Add(new AiVendorItemAlias
					{
						CompanyID = companyId, VendorId = vendorId, ReadKey = w.key, ReadAs = read, ItemId = w.ItemId,
						Uses = 1, CreatedAt = nowUtc, CreatedByEmployeeId = employeeId > 0 ? employeeId : null,
					});
				}
				else
				{
					row.Uses = row.ItemId == w.ItemId ? row.Uses + 1 : 1;   // a different answer starts counting again
					row.ItemId = w.ItemId; row.ReadAs = read;
					row.UpdatedAt = nowUtc; row.UpdatedByEmployeeId = employeeId > 0 ? employeeId : null;
				}
			}
			await _db.SaveChangesAsync(ct);
		}
	}

	/// The purchase invoice as an owner of documents: its photographed original. Reading follows the accounting
	/// module's read; attaching follows "post", the same right that records the invoice.
	public sealed class PurchaseInvoiceDocumentOwnerResolver(CrossDbContext db) : IDocumentOwnerResolver
	{
		public string EntityType => EntityRegistry.PurchaseInvoice;
		public Task<int?> OwningCompanyIdAsync(int entityId, CancellationToken cancellationToken = default)
			=> db.PurchaseInvoices.AsNoTracking().Where(p => p.ID == entityId && entityId > 0)
				.Select(p => (int?)p.CompanyID).FirstOrDefaultAsync(cancellationToken);
		public PermissionTarget TargetFor(int entityId, int companyId)
			=> PermissionTarget.ForEntity(EntityRegistry.PurchaseInvoice, entityId);
		public string ModuleActionFor(DocumentAction action) => action switch
		{
			DocumentAction.View or DocumentAction.Download => "read",
			DocumentAction.Upload => "post",
			_ => "purchase-invoice-document-unsupported",
		};
	}
}
