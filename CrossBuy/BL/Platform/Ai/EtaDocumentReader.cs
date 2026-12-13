using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace CrossBuy.BL.Platform.Ai
{
	// ==========================================================================================
	// AN EGYPTIAN E-INVOICE FILE, READ AS WRITTEN - no picture, no OCR, no model.
	//
	// A supplier registered with the Egyptian Tax Authority's e-invoicing system issues each invoice as a
	// structured document (the ETA "document" format, JSON or XML: issuer, internalID, dateTimeIssued,
	// invoiceLines with quantity / unitValue / salesTotal / taxableItems, totalAmount). When the supplier sends
	// that file, every value is exact: this turns it into the same shape the picture reader returns, so the
	// review screen, the vendor and item matching, the duplicate check and the save are the very same.
	//
	// Accepted: the document itself, a { "document": {...} } or { "documents": [ {...} ] } wrapper (the first
	// document), a document stored as a JSON string, and the XML form of the same element names.
	// ==========================================================================================
	public static class EtaDocumentReader
	{
		/// The reading in the picture reader's response shape, or null when the bytes are no ETA document.
		public static string? ToReading(byte[] bytes)
		{
			JsonNode? doc = null;
			try
			{
				var text = Encoding.UTF8.GetString(bytes).TrimStart('﻿', ' ', '\r', '\n', '\t');
				if (text.StartsWith("<")) doc = FromXml(XDocument.Parse(text).Root);
				else doc = JsonNode.Parse(text);
			}
			catch (Exception) { return null; }
			doc = Unwrap(doc);
			if (doc is not JsonObject d || d["invoiceLines"] is not JsonArray lines) return null;

			var issuer = d["issuer"] as JsonObject;
			string supplier = Str(issuer?["name"]);
			string taxNo = Str(issuer?["id"]);
			string no = Str(d["internalID"]);
			string date = DateTime.TryParse(Str(d["dateTimeIssued"]), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var dt)
				? dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "";
			string currency = "EGP";

			var outLines = new JsonArray();
			var rates = new HashSet<decimal>();
			decimal discount = 0;
			foreach (var ln in lines.OfType<JsonObject>().Take(60))
			{
				decimal qty = Num(ln["quantity"]) ?? 1;
				var unit = ln["unitValue"] as JsonObject;
				decimal price = Num(unit?["amountSold"]) is decimal sold && sold > 0 && Str(unit?["currencySold"]) is { Length: 3 } c && c != "EGP"
					? sold : Num(unit?["amountEGP"]) ?? 0;
				if (unit != null && Str(unit["currencySold"]) is { Length: 3 } cs) currency = cs;
				decimal total = Num(ln["salesTotal"]) ?? Math.Round(qty * price, 5);
				discount += (Num((ln["discount"] as JsonObject)?["amount"]) ?? 0) + (Num(ln["itemsDiscount"]) ?? 0);
				foreach (var t in (ln["taxableItems"] as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
					if (Str(t["taxType"]) == "T1" && Num(t["rate"]) is decimal r) rates.Add(r);
				var desc = Str(ln["description"]);
				var alts = new JsonArray();
				foreach (var code in new[] { Str(ln["internalCode"]), Str(ln["itemCode"]) })
					if (code.Length > 0 && code != desc) alts.Add(code);
				var o = new JsonObject { ["description"] = desc, ["qty"] = qty, ["unitPrice"] = price, ["total"] = total };
				if (alts.Count > 0) o["alts"] = alts;
				outLines.Add(o);
			}
			if (outLines.Count == 0) return null;
			discount += Num(d["extraDiscountAmount"]) ?? 0;
			decimal? grand = Num(d["totalAmount"]);

			var fields = new JsonObject
			{
				["supplier"] = supplier, ["invoiceNo"] = no, ["date"] = date, ["currency"] = currency,
				["lines"] = outLines,
				// one VAT rate across the lines is the invoice's rate; several (or none) leave it to the person
				["taxRate"] = rates.Count == 1 ? JsonValue.Create(rates.First()) : null,
				["total"] = grand,
				["discount"] = discount, ["shipping"] = 0, ["shippingTaxed"] = true,
				["taxNumbers"] = taxNo.Length > 0 ? new JsonArray(taxNo) : new JsonArray(),
			};
			var reading = new JsonObject
			{
				["fields"] = fields, ["checks"] = new JsonArray(), ["text"] = supplier, ["latin"] = no,
				["handwriting"] = false,
				["sure"] = new JsonObject { ["invoiceNo"] = no.Length > 0, ["date"] = date.Length > 0 },
				["loose"] = new JsonArray(), ["angle"] = 0, ["eInvoice"] = true, ["seconds"] = 0,
			};
			return reading.ToJsonString();
		}

		private static JsonNode? Unwrap(JsonNode? n)
		{
			for (int i = 0; i < 3 && n != null; i++)
			{
				if (n is JsonValue v && v.TryGetValue<string>(out var s)) { try { n = JsonNode.Parse(s); continue; } catch (Exception) { return null; } }
				if (n is JsonObject o && o["invoiceLines"] == null)
				{
					if (o["document"] != null) { n = o["document"]; continue; }
					if (o["documents"] is JsonArray a && a.Count > 0) { n = a[0]; continue; }
				}
				break;
			}
			return n;
		}

		/// The XML form: elements become properties; an element repeated, or one of the known lists, becomes an array.
		private static JsonNode? FromXml(XElement? e)
		{
			if (e == null) return null;
			if (!e.HasElements) return JsonValue.Create(e.Value);
			var o = new JsonObject();
			foreach (var g in e.Elements().GroupBy(x => x.Name.LocalName))
			{
				bool list = g.Count() > 1 || g.Key is "invoiceLines" or "taxableItems" or "taxTotals" or "documents";
				if (g.Key is "invoiceLines" or "taxableItems" or "taxTotals" && g.Count() == 1 && g.First().HasElements
					&& g.First().Elements().All(c => c.Name.LocalName is "invoiceLine" or "taxableItem" or "taxTotal"))
				{
					o[g.Key] = new JsonArray(g.First().Elements().Select(c => FromXml(c)).ToArray());
					continue;
				}
				o[g.Key] = list ? new JsonArray(g.Select(x => FromXml(x)).ToArray()) : FromXml(g.First());
			}
			return o;
		}

		private static string Str(JsonNode? n)
		{
			if (n is JsonValue v)
			{
				if (v.TryGetValue<string>(out var s)) return (s ?? "").Trim();
				return v.ToJsonString().Trim('"');
			}
			return "";
		}

		private static decimal? Num(JsonNode? n)
		{
			if (n is not JsonValue v) return null;
			if (v.TryGetValue<decimal>(out var d)) return d;
			if (v.TryGetValue<double>(out var f)) return (decimal)f;
			if (v.TryGetValue<string>(out var s) && decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var p)) return p;
			return null;
		}
	}
}
