using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL;
using CrossBuy.BL.Communication;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.Models;
using CrossBuy.Models.Context;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace CrossBuy.Controllers
{
	// ==========================================================================================
	// READING A PHOTOGRAPHED SUPPLIER INVOICE — a picture in, a DRAFT of the purchase invoice out.
	//
	// WHO MAY. The one who may record a purchase invoice (Accounting "post") — the same right the form's own
	// Save demands. Reading an invoice for someone who could not save it would be reading for nothing.
	//
	// NOTHING IS WRITTEN. The draft goes back to the purchase-invoice form; the person reviews every field and
	// saves through the form's ordinary post (CreatePurchaseInvoice), with its own checks and confirmation.
	// The picture is HELD (InvoiceReadingMemory, in memory, this employee only, two hours) so that the invoice's
	// own Save can attach it to the invoice in the document platform; nothing is written before that Save.
	//
	// NO EXTERNAL AI. The internal service reads the picture with Windows' own OCR and the local model; the
	// egress policy approves the purpose (DocumentReading, business text, Internal only) before a byte leaves.
	//
	// THE FIGURES ARE THE PAGE'S. The service takes quantities, prices and totals from the picture by arithmetic
	// (quantity x price = line total), not from the model; the vendor and the items are matched HERE, against
	// this company's own records, and a doubtful match is left empty for the person rather than guessed.
	// ==========================================================================================
	[SessionValidation]
	[Route("Ai/ReadInvoice")]
	public sealed class AiInvoiceReaderController : Controller
	{
		/// The policy's payload ceiling is 2 MB of JSON; base64 adds a third. The browser shrinks a photo well
		/// under this before sending.
		public const int MaxImageBytes = 1_450_000;

		private readonly IAccountingAccessService _access;
		private readonly IBusinessContextAccessor _context;
		private readonly CrossDbContext _db;
		private readonly InvoiceReadingMemory _memory;
		private readonly IHttpClientFactory _http;

		public AiInvoiceReaderController(IAccountingAccessService access, IBusinessContextAccessor context, CrossDbContext db,
			InvoiceReadingMemory memory, IHttpClientFactory http)
		{
			_access = access;
			_context = context;
			_db = db;
			_memory = memory;
			_http = http;
		}

		/// THE DUPLICATE CHECK for the form's «supplier invoice number» field: the same supplier invoice already
		/// recorded for this vendor, or none. Read-only; the same right as the reader.
		[HttpGet("Duplicate")]
		public async Task<IActionResult> Duplicate(int vendorId, string? no, CancellationToken ct = default)
		{
			if (!await _access.CanAsync("post")) return Json(new { ok = false, code = "forbidden" });
			var business = await _context.TryGetCurrentAsync(ct);
			if (business is not { CompanyId: > 0 }) return Json(new { ok = false, code = "forbidden" });
			var d = await _memory.FindDuplicateAsync(business.CompanyId, vendorId, no, ct);
			return Json(new { ok = true, duplicate = d == null ? null : new { id = d.Id, invoiceNo = d.InvoiceNo, date = d.InvoiceDate.ToString("yyyy-MM-dd") } });
		}

		[HttpPost("")]
		[ValidateAntiForgeryToken]
		[RequestSizeLimit(MaxImageBytes + 64_000)]
		public async Task<IActionResult> Read(IFormFile? image,
			[FromServices] IAiService ai, [FromServices] IAiEgressPolicy egress,
			[FromServices] IAiProviderAuthority providers, [FromServices] IConfiguration config,
			[FromServices] ILogger<AiInvoiceReaderController> log, CancellationToken ct = default)
		{
			// ---- the form's own right: recording a purchase invoice ----------------------------------
			if (!await _access.CanAsync("post")) return Json(new { ok = false, code = "forbidden" });
			var business = await _context.TryGetCurrentAsync(ct);
			if (business is not { CompanyId: > 0 }) return Json(new { ok = false, code = "forbidden" });
			int co = business.CompanyId;

			// ---- the picture -------------------------------------------------------------------
			if (image == null || image.Length == 0) return Json(new { ok = false, code = "empty" });
			if (image.Length > MaxImageBytes) return Json(new { ok = false, code = "too_large" });
			byte[] bytes;
			using (var ms = new MemoryStream())
			{
				await image.CopyToAsync(ms, ct);
				bytes = ms.ToArray();
			}
			return await ReadCoreAsync(bytes, image.ContentType, image.FileName, null, null, business, ai, egress, providers, config, log, ct);
		}

		/// THE FILE A SUPPLIER MAILED: a picture, PDF or e-invoice file attached to a mail in the reader's OWN mailbox,
		/// read exactly as an uploaded one. The mail is found through the mail service's own rule (the reader must hold
		/// a copy of it), and the file must be one of that mail's attachments - a path alone opens nothing.
		[HttpPost("Mail")]
		[ValidateAntiForgeryToken]
		public async Task<IActionResult> FromMail(int mailId, string? file,
			[FromServices] ICommService comm, [FromServices] Microsoft.AspNetCore.Hosting.IWebHostEnvironment env,
			[FromServices] IAiService ai, [FromServices] IAiEgressPolicy egress,
			[FromServices] IAiProviderAuthority providers, [FromServices] IConfiguration config,
			[FromServices] ILogger<AiInvoiceReaderController> log, CancellationToken ct = default)
		{
			if (!await _access.CanAsync("post")) return Json(new { ok = false, code = "forbidden" });
			var business = await _context.TryGetCurrentAsync(ct);
			if (business is not { CompanyId: > 0, EmployeeId: > 0 }) return Json(new { ok = false, code = "forbidden" });
			var m = await comm.GetAsync(business.CompanyId, business.EmployeeId!.Value, mailId);
			var a = m?.Attachments.FirstOrDefault(x => x.FilePath == file);
			if (m == null || a == null || !a.FilePath.StartsWith("/uploads/comm/", StringComparison.Ordinal) || a.FilePath.Contains(".."))
				return Json(new { ok = false, code = "empty" });
			var full = Path.Combine(env.WebRootPath, a.FilePath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
			if (!System.IO.File.Exists(full)) return Json(new { ok = false, code = "empty" });
			if (new FileInfo(full).Length > MaxImageBytes) return Json(new { ok = false, code = "too_large" });
			var bytes = await System.IO.File.ReadAllBytesAsync(full, ct);
			var ext = Path.GetExtension(a.FileName).ToLowerInvariant();
			var type = ext switch
			{
				".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".bmp" => "image/bmp", ".pdf" => "application/pdf",
				".json" => "application/json", ".xml" => "application/xml", _ => "",
			};
			return await ReadCoreAsync(bytes, type, a.FileName, MailAddress(m.FromAddress), m.Id, business, ai, egress, providers, config, log, ct);
		}

		/// «Name <a@b.com>» or «a@b.com» -> a@b.com, lower case; null when there is no address.
		private static string? MailAddress(string? from)
		{
			if (string.IsNullOrWhiteSpace(from)) return null;
			var mm = System.Text.RegularExpressions.Regex.Match(from, @"[^\s<>,;""]+@[^\s<>,;""]+");
			return mm.Success ? mm.Value.ToLowerInvariant() : null;
		}

		private async Task<IActionResult> ReadCoreAsync(byte[] bytes, string? contentType, string? fileName, string? senderEmail, int? mailId,
			BusinessContext business, IAiService ai, IAiEgressPolicy egress, IAiProviderAuthority providers, IConfiguration config,
			ILogger<AiInvoiceReaderController> log, CancellationToken ct)
		{
			int co = business.CompanyId;
			var type = (contentType ?? "").ToLowerInvariant();
			var fext = Path.GetExtension(fileName ?? "").ToLowerInvariant();
			var suffix = type switch
			{
				"image/png" => ".png", "image/jpeg" or "image/jpg" => ".jpg", "image/bmp" => ".bmp", "application/pdf" => ".pdf",
				"application/json" or "text/json" => ".json", "application/xml" or "text/xml" => ".xml", _ => "",
			};
			// a browser may send an e-invoice file with no type, or as plain text: its extension says what it is
			if (suffix == "" && fext is ".json" or ".xml") { suffix = fext; }
			if (suffix == ".json") type = "application/json";
			if (suffix == ".xml") type = "application/xml";
			if (suffix == "") return Json(new { ok = false, code = "not_image" });
			if (bytes.Length == 0) return Json(new { ok = false, code = "empty" });
			if (bytes.Length > MaxImageBytes) return Json(new { ok = false, code = "too_large" });
			// A PDF IS TRUSTED BY ITS BYTES, not by the type the browser claimed for it.
			if (suffix == ".pdf" && !(bytes.Length > 4 && bytes[0] == (byte)'%' && bytes[1] == (byte)'P' && bytes[2] == (byte)'D' && bytes[3] == (byte)'F'))
				return Json(new { ok = false, code = "not_image" });

			string json;
			bool eInvoice = suffix is ".json" or ".xml";
			if (eInvoice)
			{
				// AN EGYPTIAN E-INVOICE FILE is read here, as written - no picture, no model, nothing sent anywhere.
				var reading = EtaDocumentReader.ToReading(bytes);
				if (reading == null) return Json(new { ok = false, code = "not_einvoice" });
				json = reading;
			}
			else
			{
				var payload = new { imageBase64 = Convert.ToBase64String(bytes), suffix };
				// the service answered nothing within the time limit: say why from its real state, not "not available"
				// and not always "the memory is full" (ReaderReadiness)
				var before = await ReaderReadiness.ProbeAsync(_http, config, ct);
				var slow = false;
				var r = await CommAi.PostAsync(ai, egress, providers, config, log, AiEgressPurpose.DocumentReading,
					AiDataClassification.FreeTextBusinessContent, co, "/vision/invoice", payload, ct, () => slow = true);
				if (r == null || r.Status != 200)
					return Json(new { ok = false, code = slow
						? ReaderReadiness.TimeoutCode(before, await ReaderReadiness.ProbeAsync(_http, config, ct))
						: "not_available" });
				json = r.Json;
			}

			using var doc = JsonDocument.Parse(json);
			var j = doc.RootElement;
			if (j.TryGetProperty("error", out _)) return Json(new { ok = false, code = "unreadable" });
			if (!j.TryGetProperty("fields", out var f)) return Json(new { ok = false, code = "unreadable" });

			string Str(string name) => f.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "").Trim() : "";
			decimal? Num(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : null;

			var read = new List<(string desc, decimal qty, decimal price, decimal total)>();
			var alts = new Dictionary<int, List<string>>();   // the other OCR passes' words for the same line
			if (f.TryGetProperty("lines", out var ls) && ls.ValueKind == JsonValueKind.Array)
				foreach (var l in ls.EnumerateArray().Take(60))
				{
					var d = l.TryGetProperty("description", out var dv) ? (dv.GetString() ?? "").Trim() : "";
					if (l.TryGetProperty("alts", out var av) && av.ValueKind == JsonValueKind.Array)
						alts[read.Count] = av.EnumerateArray().Where(a => a.ValueKind == JsonValueKind.String)
							.Select(a => (a.GetString() ?? "").Trim()).Where(a => a.Length > 0).Take(3)
							.Select(a => a.Length > 200 ? a[..200] : a).ToList();
					read.Add((d.Length > 200 ? d[..200] : d, Num(l, "qty") ?? 0, Num(l, "unitPrice") ?? 0, Num(l, "total") ?? 0));
				}

			// ---- this company's vendor and items ---------------------------------------------------
			var supplier = Str("supplier");
			var vendorRows = await _db.Vendors.AsNoTracking().Where(v => v.CompanyID == co && v.IsActive)
				.Select(v => new { v.ID, v.Name, v.NameEn, v.TaxRegNo, v.Email }).ToListAsync(ct);
			var vendors = vendorRows.Select(v => new InvoiceReading.Candidate(v.ID, "", v.Name, v.NameEn, 0m)).ToList();
			var vendor = InvoiceReading.Best(supplier, vendors);
			bool vendorSure = vendor != null;
			string vendorBy = vendor != null ? "name" : "";

			// THE TAX NUMBER IS THE SURER NAME. A seller's tax number on the page is matched to the tax number on a vendor's
			// card: one vendor carrying it IS the seller, whatever the name was read as. The company's own number (the page
			// shows the buyer's too) is never the seller's.
			static string Digits(string? t) => new string((t ?? "").Where(char.IsDigit).ToArray());
			var ownTax = Digits(await _db.Companies.AsNoTracking().Where(c => c.CompanyID == co).Select(c => c.TaxNumber).FirstOrDefaultAsync(ct));
			var pageTax = f.TryGetProperty("taxNumbers", out var tnv) && tnv.ValueKind == JsonValueKind.Array
				? tnv.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => Digits(x.GetString()))
					.Where(x => x.Length >= 8 && x != ownTax).Distinct().Take(4).ToList()
				: new List<string>();
			var byTax = vendorRows.Where(v => Digits(v.TaxRegNo).Length >= 8 && pageTax.Contains(Digits(v.TaxRegNo))).ToList();
			if (byTax.Count == 1)
			{
				vendor = vendors.First(v => v.Id == byTax[0].ID);
				vendorSure = true; vendorBy = "tax";
			}
			// THE SENDER'S ADDRESS, for a file that came by mail: the vendor whose card carries that address - when the
			// tax number did not already settle it.
			if (vendorBy != "tax" && !string.IsNullOrEmpty(senderEmail))
			{
				var byMail = vendorRows.Where(v => !string.IsNullOrWhiteSpace(v.Email)
					&& v.Email!.Split(',', ';').Any(e => e.Trim().Equals(senderEmail, StringComparison.OrdinalIgnoreCase))).ToList();
				if (byMail.Count == 1)
				{
					vendor = vendors.First(v => v.Id == byMail[0].ID);
					vendorSure = true; vendorBy = "mail";
				}
			}
			if (vendor == null)
			{
				// what the model called the supplier matched nothing: look for a vendor's own name on the page itself
				var pageLines = new List<string>();
				foreach (var k in new[] { "text", "latin" })
					if (j.TryGetProperty(k, out var tx) && tx.ValueKind == JsonValueKind.String)
						pageLines.AddRange((tx.GetString() ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(200));
				vendor = InvoiceReading.FoundOnPage(pageLines, vendors);
				if (vendor != null) { supplier = vendor.Name; vendorSure = true; vendorBy = "page"; }   // printed on the page - so it is what was read
			}
			// WHAT THE TAX NUMBER SAYS ABOUT THE VENDOR CHOSEN: the same number (confirmed), another number (the page may
			// be another seller's - look), or a card with no number yet (the page's number can be written on it).
			object? taxCheck = null;
			if (vendor != null && pageTax.Count > 0)
			{
				var card = Digits(vendorRows.First(v => v.ID == vendor.Id).TaxRegNo);
				taxCheck = card.Length < 8 ? new { state = "missing", page = pageTax[0], card = (string?)null }
					: pageTax.Contains(card) ? new { state = "match", page = card, card = (string?)card }
					: new { state = "differs", page = pageTax[0], card = (string?)card };
			}

			// ---- what this supplier's lines were before: learned from invoices people saved -------------------
			var learned = vendor == null ? new Dictionary<string, int>() : await _memory.AliasesAsync(co, vendor.Id, ct);

			var items = read.Count == 0 ? new List<InvoiceReading.Candidate>() :
				await _db.Items.AsNoTracking().Where(i => i.CompanyID == co && i.IsActive)
					.OrderBy(i => i.ID).Take(20_000)
					.Select(i => new InvoiceReading.Candidate(i.ID, i.ItemCode, i.Name, i.NameEn, i.OpeningCost ?? 0m)).ToListAsync(ct);

			// A LINE WHOSE WORDS MATCH NO ITEM, read better by another pass («لابتوب OeIl» / «لابتوب Dell»): the other
			// reading of the SAME figures stands in, when it names an item (or items of one name) and the first does not.
			foreach (var (n, others) in alts)
			{
				var d = read[n].desc;
				if (InvoiceReading.Best(d, items) != null || InvoiceReading.SameName(d, items).Count > 0) continue;
				var better = others.FirstOrDefault(a => InvoiceReading.Best(a, items) != null || InvoiceReading.SameName(a, items).Count > 0);
				if (better != null) read[n] = (better, read[n].qty, read[n].price, read[n].total);
			}

			// A CURRENCY IS PRINTED AS A CODE (KWD) OR AS ITS SYMBOL (د.ك): the system's invoice prints the symbol, so a
			// symbol is looked up in the same table the page prints it from, and shown as its code.
			var currency = Str("currency").ToUpperInvariant();
			var cur = currency.Length == 0 ? null : await _db.Currencies.AsNoTracking()
				.Where(c => c.Code == currency || c.Symbol == currency)
				.Select(c => new { c.ID, c.Code }).FirstOrDefaultAsync(ct);
			int? currencyId = cur?.ID;
			if (cur != null) currency = cur.Code;

			// ---- an item named exactly as read, but under SEVERAL codes -----------------------------------
			// Leaving the line empty told the owner «not recognised» for an item he has. Every one of them carries
			// the name read, so the one this company has bought most often is taken - visibly marked, with the
			// others offered beside it to switch with one press.
			var twins = new Dictionary<int, InvoiceReading.Candidate>();
			for (int n = 0; n < read.Count; n++)
			{
				if (learned.ContainsKey(InvoiceReading.Key(read[n].desc))) continue;
				if (InvoiceReading.Best(read[n].desc, items) != null) continue;
				var same = InvoiceReading.SameName(read[n].desc, items);
				if (same.Count < 2) continue;
				var ids = same.Select(c => c.Id).ToList();
				var used = await _db.PurchaseInvoiceLines.AsNoTracking()
					.Where(pl => pl.ItemId != null && ids.Contains(pl.ItemId.Value) && pl.Invoice!.CompanyID == co)
					.GroupBy(pl => pl.ItemId!.Value).Select(g => new { id = g.Key, n = g.Count() }).ToListAsync(ct);
				twins[n] = same.OrderByDescending(c => used.FirstOrDefault(u => u.id == c.Id)?.n ?? 0).ThenBy(c => c.Id).First();
			}

			DateTime? date = DateTime.TryParseExact(Str("date"), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
				System.Globalization.DateTimeStyles.None, out var dt) ? dt : null;

			var checks = j.TryGetProperty("checks", out var ck) && ck.ValueKind == JsonValueKind.Array ? ck.GetArrayLength() : 0;
			var no = Str("invoiceNo");
			if (no.Length > 60) no = no[..60];
			// THE SAME SUPPLIER INVOICE, RECORDED BEFORE? Asked now, so the person sees it before filling anything.
			var dup = vendor == null ? null : await _memory.FindDuplicateAsync(co, vendor.Id, no, ct);
			// THE ACCOUNT FOR A LINE WITH NO ITEM (a service, rent, a charge): the one this vendor's past item-less lines
			// were booked to most often. Only a suggestion in an editable field.
			int? expenseAccountId = vendor == null ? null : await _db.PurchaseInvoiceLines.AsNoTracking()
				.Where(pl => pl.ItemId == null && pl.ExpenseAccountId > 0 && pl.Invoice!.CompanyID == co && pl.Invoice.VendorId == vendor.Id && pl.Invoice.Status != "Cancelled")
				.GroupBy(pl => pl.ExpenseAccountId).OrderByDescending(g => g.Count()).Select(g => (int?)g.Key).FirstOrDefaultAsync(ct);
			// THE ACCOUNT FOR A SHIPPING CHARGE: the one this company's past shipping lines were booked to most often
			// (from any vendor - freight is one account, whoever carried it), else this vendor's item-less account.
			int? shippingAccountId = null;
			if (j.TryGetProperty("fields", out var shf) && shf.TryGetProperty("shipping", out var shv) && shv.ValueKind == JsonValueKind.Number && shv.GetDouble() > 0)
				shippingAccountId = await _db.PurchaseInvoiceLines.AsNoTracking()
					.Where(pl => pl.ItemId == null && pl.ExpenseAccountId > 0 && pl.Invoice!.CompanyID == co && pl.Invoice.Status != "Cancelled"
						&& (pl.ItemDescription.Contains("شحن") || pl.ItemDescription.Contains("نقل") || pl.ItemDescription.Contains("توصيل")
							|| pl.ItemDescription.Contains("Shipping") || pl.ItemDescription.Contains("Freight") || pl.ItemDescription.Contains("Delivery")
							|| pl.ItemDescription.Contains("Livraison") || pl.ItemDescription.Contains("Transport")))
					.GroupBy(pl => pl.ExpenseAccountId).OrderByDescending(g => g.Count()).Select(g => (int?)g.Key).FirstOrDefaultAsync(ct)
					?? expenseAccountId;
			bool Flag(string name) => j.TryGetProperty("sure", out var su) && su.ValueKind == JsonValueKind.Object
				&& su.TryGetProperty(name, out var b) && b.ValueKind == JsonValueKind.True;
			var loose = j.TryGetProperty("loose", out var lo) && lo.ValueKind == JsonValueKind.Array
				? lo.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).Take(10).ToList() : new List<string>();
			bool handwriting = j.TryGetProperty("handwriting", out var hw) && hw.ValueKind == JsonValueKind.True;
			double angle = j.TryGetProperty("angle", out var an) && an.ValueKind == JsonValueKind.Number ? an.GetDouble() : 0;
			// each line's item: what a person chose for this supplier's same words before comes FIRST - it is an
			// answer, not a guess; then the one item of that name; then the most-bought of two of one name
			var chosen = read.Select((l, n) =>
			{
				var mem = learned.TryGetValue(InvoiceReading.Key(l.desc), out var lid) ? items.FirstOrDefault(c => c.Id == lid) : null;
				var it = mem ?? InvoiceReading.Best(l.desc, items) ?? (twins.TryGetValue(n, out var tw) ? tw : null);
				return (mem, it, twin: mem == null && twins.ContainsKey(n));
			}).ToList();

			// THE GOODS MAY ALREADY BE IN: an OPEN goods receipt of this vendor (posted, not invoiced) with the same items
			// and quantities, or the same value. Recording the invoice as new would then count the stock twice; it is
			// matched to the receipt instead (Accounting › Match receipts), which clears GRNI.
			var receipts = new List<object>();
			if (vendor != null)
			{
				var open = await _db.GoodsReceipts.AsNoTracking()
					.Where(g => g.CompanyID == co && g.Status == "Posted" && g.InvoiceId == null && g.VendorId == vendor.Id)
					.OrderByDescending(g => g.ID).Take(50)
					.Select(g => new { g.ID, g.ReceiptNo, g.ReceiptDate, g.TotalCost, Lines = g.Lines.Select(x => new { x.ItemId, x.Qty }).ToList() })
					.ToListAsync(ct);
				var readItems = chosen.Select((c, n) => (id: c.it?.Id ?? 0, qty: read[n].qty)).ToList();
				decimal readValue = read.Sum(l => l.total);
				foreach (var g in open)
				{
					bool sameLines = readItems.Count > 0 && readItems.All(r => r.id > 0)
						&& g.Lines.Select(x => x.ItemId).Distinct().Count() == readItems.Select(r => r.id).Distinct().Count()
						&& readItems.GroupBy(r => r.id).All(rg => g.Lines.Where(x => x.ItemId == rg.Key).Sum(x => x.Qty) == rg.Sum(r => r.qty));
					bool sameValue = readValue > 0 && Math.Abs(g.TotalCost - readValue) <= 0.005m;
					if (sameLines || sameValue)
						receipts.Add(new { id = g.ID, no = g.ReceiptNo, date = g.ReceiptDate.ToString("yyyy-MM-dd"), total = g.TotalCost, sameLines, sameValue });
					if (receipts.Count == 3) break;
				}
			}

			// THE PURCHASE ORDER: the vendor's open order (approved or received, not closed) holding most of the items read.
			// Each line's price is set against the order's price for that item, and a difference beyond the tolerance
			// (AiInvoice:PriceTolerancePct, 2% by default) is marked for the person - the three-way match's price check.
			// A quantity above the ordered quantity is marked too. Nothing is changed: the person decides.
			object? order = null;
			var poLines = new Dictionary<int, object>();
			if (vendor != null && chosen.Any(c => c.it != null))
			{
				decimal tol = decimal.TryParse(config["AiInvoice:PriceTolerancePct"], System.Globalization.NumberStyles.Number,
					System.Globalization.CultureInfo.InvariantCulture, out var tp) && tp >= 0 ? tp : 2m;
				var ids = chosen.Where(c => c.it != null).Select(c => c.it!.Id).Distinct().ToList();
				var pos = await _db.PurchaseOrders.AsNoTracking()
					.Where(p => p.CompanyID == co && p.VendorId == vendor.Id && (p.Status == "Approved" || p.Status == "Received"))
					.OrderByDescending(p => p.ID).Take(30)
					.Select(p => new { p.ID, p.OrderNo, p.OrderDate, Lines = p.Lines.Where(l => l.ItemId != null).Select(l => new { ItemId = l.ItemId!.Value, l.Qty, l.UnitPrice }).ToList() })
					.ToListAsync(ct);
				var po = pos.Select(p => new { p, covered = ids.Count(id => p.Lines.Any(l => l.ItemId == id)) })
					.Where(x => x.covered > 0).OrderByDescending(x => x.covered).ThenByDescending(x => x.p.ID).Select(x => x.p).FirstOrDefault();
				if (po != null)
				{
					int over = 0;
					for (int n = 0; n < chosen.Count; n++)
					{
						var it = chosen[n].it; if (it == null) continue;
						var pl = po.Lines.Where(l => l.ItemId == it.Id).ToList();
						if (pl.Count == 0) { poLines[n] = new { missing = true }; over++; continue; }
						decimal price = pl[0].UnitPrice, qty = pl.Sum(l => l.Qty);
						decimal? diff = price > 0 ? Math.Round((read[n].price - price) / price * 100m, 1) : null;
						bool priceOver = diff is decimal dd && Math.Abs(dd) > tol;
						bool qtyOver = read[n].qty > qty;
						if (priceOver || qtyOver) over++;
						poLines[n] = new { missing = false, price, qty, diff, priceOver, qtyOver };
					}
					order = new { id = po.ID, no = po.OrderNo, date = po.OrderDate.ToString("yyyy-MM-dd"), tolerance = tol, differences = over };
				}
			}

			// INVOICED IN A LARGER UNIT? The purchase invoice counts in the item's BASE unit. A carton's price read as a
			// piece's would book 144 times too little stock. The evidence is the price: when the read price is about the item's
			// usual base-unit price times one of its conversion factors (±20%), the line is offered in base units - same line
			// value, quantity x factor, price / factor - for the person to accept. Never applied on its own.
			var units = new Dictionary<int, object>();
			var chosenIds = chosen.Where(c => c.it != null).Select(c => c.it!.Id).Distinct().ToList();
			if (chosenIds.Count > 0)
			{
				var convs = await (from c in _db.UoMConversions.AsNoTracking()
								   join i in _db.Items.AsNoTracking() on c.ItemId equals i.ID
								   join u in _db.UnitsOfMeasure.AsNoTracking() on c.FromUoMId equals u.ID
								   where chosenIds.Contains(c.ItemId) && i.CompanyID == co && c.ToUoMId == i.BaseUoMId && c.Factor > 1
								   select new { c.ItemId, c.Factor, u.Name, u.NameEn }).ToListAsync(ct);
				if (convs.Count > 0)
				{
					var lastPrice = await _db.PurchaseInvoiceLines.AsNoTracking()
						.Where(pl => pl.ItemId != null && chosenIds.Contains(pl.ItemId.Value) && pl.Invoice!.CompanyID == co && pl.Invoice.Status != "Cancelled" && pl.UnitPrice > 0)
						.GroupBy(pl => pl.ItemId!.Value).Select(g => new { id = g.Key, price = g.OrderByDescending(x => x.ID).Select(x => x.UnitPrice).First() })
						.ToDictionaryAsync(x => x.id, x => x.price, ct);
					bool ar = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
					for (int n = 0; n < chosen.Count; n++)
					{
						var it = chosen[n].it; if (it == null || read[n].price <= 0) continue;
						decimal usual = lastPrice.TryGetValue(it.Id, out var lp) ? lp : it.Cost;
						if (usual <= 0) continue;
						var fit = convs.Where(c => c.ItemId == it.Id)
							.Select(c => new { c, ratio = read[n].price / (usual * c.Factor) })
							.Where(x => x.ratio >= 0.8m && x.ratio <= 1.25m)
							.OrderBy(x => Math.Abs(x.ratio - 1)).FirstOrDefault();
						if (fit == null) continue;
						units[n] = new
						{
							factor = fit.c.Factor,
							name = CrossBuy.BL.DisplayName.Or(ar ? fit.c.Name : fit.c.NameEn, ar ? fit.c.NameEn : fit.c.Name),
							qty = read[n].qty * fit.c.Factor,
							price = Math.Round(read[n].price / fit.c.Factor, 6),
						};
					}
				}
			}

			// the picture waits for the invoice's own Save, which attaches it to the invoice
			var token = business.EmployeeId is int emp && emp > 0 ? _memory.Hold(co, emp, bytes, type == "image/jpg" ? "image/jpeg" : type, mailId) : null;
			decimal Field(string name) => f.TryGetProperty(name, out var x) && x.ValueKind == JsonValueKind.Number ? x.GetDecimal() : 0m;
			return Json(new
			{
				ok = true,
				supplier,
				vendor = vendor == null ? null : new { id = vendor.Id, name = vendor.Name },
				// how the vendor was known: its tax number, the sender's mail address, its name read, its name on the page
				vendorBy,
				taxCheck,
				order,
				// a discount and a shipping charge the page's total proves (0 when none is proven)
				discount = Field("discount"),
				shipping = Field("shipping"),
				shippingTaxed = !(f.TryGetProperty("shippingTaxed", out var stx) && stx.ValueKind == JsonValueKind.False),
				eInvoice,
				fromMail = mailId,
				straightened = j.TryGetProperty("straightened", out var stv) && stv.ValueKind == JsonValueKind.True,
				pdfText = j.TryGetProperty("pdfText", out var ptv) && ptv.ValueKind == JsonValueKind.True,
				// where each value was read on the picture, as fractions of its size, for the review screen's frames
				boxes = j.TryGetProperty("boxes", out var bxv) && bxv.ValueKind == JsonValueKind.Object ? bxv.Clone() : (JsonElement?)null,
				// the picture the frames belong to, when it is not the file sent (a straightened photo, a PDF's page)
				picture = j.TryGetProperty("picture", out var pcv) && pcv.ValueKind == JsonValueKind.String ? pcv.GetString() : null,
				// the closest vendors, offered when none was certain
				vendorOptions = vendor != null ? null
					: InvoiceReading.Similar(supplier, vendors).Select(v => new { id = v.Id, name = v.Name }).ToList(),
				invoiceNo = no,
				duplicate = dup == null ? null : new { id = dup.Id, invoiceNo = dup.InvoiceNo, date = dup.InvoiceDate.ToString("yyyy-MM-dd") },
				pictureToken = token,
				// what is PROVEN (a well-formed number, a calendar date, a vendor whose name is on the page) and what
				// is only the model's word - the dialog colours the second for review. Handwriting is never proven.
				sure = new { supplier = vendorSure && !handwriting, invoiceNo = Flag("invoiceNo"), date = Flag("date") },
				handwriting,
				angle,
				loose,
				expenseAccountId,
				shippingAccountId,
				receipts,
				date = date?.ToString("yyyy-MM-dd"),
				currency,
				currencyId,
				// a rate the page itself proves (lines + tax = total), or null: then no tax is filled in
				taxRate = f.TryGetProperty("taxRate", out var xv) && xv.ValueKind == JsonValueKind.Number ? xv.GetDecimal() : (decimal?)null,
				total = f.TryGetProperty("total", out var tv) && tv.ValueKind == JsonValueKind.Number ? tv.GetDecimal() : (decimal?)null,
				lines = read.Select((l, n) =>
				{
					var (mem, it, twin) = chosen[n];
					return new
					{
						description = l.desc, qty = l.qty, unitPrice = l.price, total = l.total,
						item = it == null ? null : new { id = it.Id, code = it.Code, name = it.Name },
						// WHEN IT WOULD NOT CHOOSE, IT STILL SHOWS WHAT IT FOUND: the closest items, for the person to
						// pick. «لابتوب Dell» exists twice under two codes - a pick, not a guess.
						twin,
						learned = mem != null,
						unit = units.TryGetValue(n, out var un) ? un : null,
						po = poLines.TryGetValue(n, out var pv) ? pv : null,
						options = it != null && !twin ? null
							: InvoiceReading.Similar(l.desc, items).Select(o => new { id = o.Id, code = o.Code, name = o.Name }).ToList(),
					};
				}).ToList(),
				// the page's figures disagreed with themselves somewhere: the person must look before saving
				doubts = checks,
				seconds = j.TryGetProperty("seconds", out var sv) && sv.ValueKind == JsonValueKind.Number ? sv.GetDouble() : 0,
			});
		}
	}
}
