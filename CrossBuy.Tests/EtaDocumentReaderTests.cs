using System.Linq;
using System.Text;
using System.Text.Json;
using CrossBuy.BL.Platform.Ai;
using Xunit;

namespace CrossBuy.Tests
{
	// An Egyptian e-invoice file (the tax authority's "document" format) read as written: the same response shape the
	// picture reader gives, every figure exact. JSON, a wrapped JSON, and the XML form.
	public class EtaDocumentReaderTests
	{
		private const string Doc = @"{
  ""issuer"": { ""type"": ""B"", ""id"": ""113317713"", ""name"": ""شركة النيل للتوريدات"" },
  ""receiver"": { ""type"": ""B"", ""id"": ""200000001"", ""name"": ""مستشفى النهضة"" },
  ""documentType"": ""I"", ""documentTypeVersion"": ""1.0"",
  ""dateTimeIssued"": ""2026-12-09T10:00:00Z"", ""internalID"": ""NL-2026-118"",
  ""invoiceLines"": [
    { ""description"": ""لابتوب Dell"", ""itemType"": ""EGS"", ""itemCode"": ""EG-113317713-1"", ""internalCode"": ""ITM-0001"",
      ""unitType"": ""EA"", ""quantity"": 2, ""unitValue"": { ""currencySold"": ""EGP"", ""amountEGP"": 250 },
      ""salesTotal"": 500, ""discount"": { ""rate"": 0, ""amount"": 10 }, ""netTotal"": 490,
      ""taxableItems"": [ { ""taxType"": ""T1"", ""amount"": 68.6, ""subType"": ""V009"", ""rate"": 14 } ], ""total"": 558.6 },
    { ""description"": ""حبر طابعة"", ""itemType"": ""EGS"", ""itemCode"": ""EG-113317713-2"",
      ""unitType"": ""EA"", ""quantity"": 5, ""unitValue"": { ""currencySold"": ""EGP"", ""amountEGP"": 12 },
      ""salesTotal"": 60, ""netTotal"": 60,
      ""taxableItems"": [ { ""taxType"": ""T1"", ""amount"": 8.4, ""subType"": ""V009"", ""rate"": 14 } ], ""total"": 68.4 }
  ],
  ""totalSalesAmount"": 560, ""totalDiscountAmount"": 10, ""netAmount"": 550,
  ""taxTotals"": [ { ""taxType"": ""T1"", ""amount"": 77 } ], ""extraDiscountAmount"": 0, ""totalAmount"": 627
}";

		private static JsonElement Fields(string text)
		{
			var r = EtaDocumentReader.ToReading(Encoding.UTF8.GetBytes(text));
			Assert.NotNull(r);
			return JsonDocument.Parse(r!).RootElement.GetProperty("fields");
		}

		[Fact]
		public void A_document_gives_its_seller_number_date_lines_rate_and_total_as_written()
		{
			var f = Fields(Doc);
			Assert.Equal("شركة النيل للتوريدات", f.GetProperty("supplier").GetString());
			Assert.Equal("NL-2026-118", f.GetProperty("invoiceNo").GetString());
			Assert.Equal("2026-12-09", f.GetProperty("date").GetString());
			Assert.Equal("EGP", f.GetProperty("currency").GetString());
			Assert.Equal("113317713", f.GetProperty("taxNumbers")[0].GetString());
			var lines = f.GetProperty("lines");
			Assert.Equal(2, lines.GetArrayLength());
			Assert.Equal(2m, lines[0].GetProperty("qty").GetDecimal());
			Assert.Equal(250m, lines[0].GetProperty("unitPrice").GetDecimal());
			Assert.Equal(500m, lines[0].GetProperty("total").GetDecimal());
			// the item's own codes travel as other readings of the line, for the item matcher
			Assert.Contains("ITM-0001", lines[0].GetProperty("alts").EnumerateArray().Select(a => a.GetString()));
			Assert.Equal(14m, f.GetProperty("taxRate").GetDecimal());
			Assert.Equal(10m, f.GetProperty("discount").GetDecimal());
			Assert.Equal(627m, f.GetProperty("total").GetDecimal());
		}

		[Fact]
		public void A_wrapped_document_and_a_document_kept_as_a_string_read_the_same()
		{
			Assert.Equal("NL-2026-118", Fields("{\"documents\":[" + Doc + "]}").GetProperty("invoiceNo").GetString());
			Assert.Equal("NL-2026-118", Fields("{\"document\":" + JsonSerializer.Serialize(Doc) + "}").GetProperty("invoiceNo").GetString());
		}

		[Fact]
		public void The_xml_form_reads_the_same()
		{
			const string xml = @"<document><issuer><id>113317713</id><name>Nile Supplies</name></issuer>
<dateTimeIssued>2026-12-09T10:00:00Z</dateTimeIssued><internalID>NL-2026-118</internalID>
<invoiceLines><invoiceLine><description>Dell laptop</description><quantity>2</quantity>
<unitValue><currencySold>EGP</currencySold><amountEGP>250</amountEGP></unitValue><salesTotal>500</salesTotal>
<taxableItems><taxableItem><taxType>T1</taxType><rate>14</rate><amount>70</amount></taxableItem></taxableItems></invoiceLine></invoiceLines>
<totalAmount>570</totalAmount></document>";
			var f = Fields(xml);
			Assert.Equal("Nile Supplies", f.GetProperty("supplier").GetString());
			Assert.Equal(1, f.GetProperty("lines").GetArrayLength());
			Assert.Equal(500m, f.GetProperty("lines")[0].GetProperty("total").GetDecimal());
			Assert.Equal(14m, f.GetProperty("taxRate").GetDecimal());
			Assert.Equal(570m, f.GetProperty("total").GetDecimal());
		}

		[Theory]
		[InlineData("{\"hello\":1}")]
		[InlineData("not a file at all")]
		[InlineData("<html><body>x</body></html>")]
		public void Anything_else_is_no_e_invoice(string text)
		{
			Assert.Null(EtaDocumentReader.ToReading(Encoding.UTF8.GetBytes(text)));
		}
	}
}
