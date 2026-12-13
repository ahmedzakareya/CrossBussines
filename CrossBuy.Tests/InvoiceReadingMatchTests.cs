using System.Collections.Generic;
using System.Linq;
using CrossBuy.BL.Platform.Ai;
using Xunit;

namespace CrossBuy.Tests
{
	// Matching the words read off a photographed invoice to the company's vendors and items. The names below are
	// real rows of the demo company; the screen («شاشة LG») is the trap — it shares its first letters with gauze.
	public class InvoiceReadingMatchTests
	{
		private static readonly List<InvoiceReading.Candidate> Items = new()
		{
			new(12, "I-12", "شاشة LG 24 بوصة", "LG 24in monitor"),
			new(37, "I-37", "قفازات طبية (علبة)", "Medical gloves (box)"),
			new(11198, "I-11198", "قفازات فحص — زوج", "Examination gloves - pair"),
			new(11200, "I-11200", "شاش معقم — علبة", "Sterile gauze - box"),
		};

		[Theory]
		[InlineData("شاش معقم", 11200)]
		[InlineData("قفازات طبية", 37)]
		[InlineData("Medical gloves", 37)]
		public void A_read_line_finds_its_item(string read, int expected)
			=> Assert.Equal(expected, InvoiceReading.Best(read, Items)?.Id);

		[Theory]
		[InlineData("كحول طبي 500 مل")]   // nothing like it in stock
		[InlineData("قفازات")]            // two kinds of gloves cover it equally: no guess
		[InlineData("")]
		public void A_doubtful_line_is_left_for_the_person(string read)
			=> Assert.Null(InvoiceReading.Best(read, Items));

		[Fact]
		public void The_legal_form_does_not_make_a_match()
		{
			var vendors = new List<InvoiceReading.Candidate>
			{
				new(4, "", "شركة النقل", "Transport Co"),
				new(7, "", "مؤسسة الخليج للتوريدات", "Gulf Supplies Est"),
			};
			Assert.Equal(7, InvoiceReading.Best("شركة الخليج للتوريدات", vendors)?.Id);
			Assert.Equal(7, InvoiceReading.Best("Gulf Supplies Co", vendors)?.Id);
			Assert.Null(InvoiceReading.Best("شركة الأمل", vendors));
		}

		// THE OWNER'S OWN INVOICE: «لابتوب Dell» is two items under two codes. The reader must not pick one - and
		// must not leave the person with nothing either: both are offered, closest first, strangers left out.
		[Fact]
		public void Two_items_of_one_name_are_offered_not_guessed()
		{
			var items = new List<InvoiceReading.Candidate>
			{
				new(1, "ITM-0001", "لابتوب Dell", "Dell Laptop"),
				new(9, "ITM-1001", "لابتوب Dell Latitude", "Dell Latitude Laptop"),
				new(20, "ITM-1011", "شاحن لابتوب", "Laptop Charger"),
				new(63, "858585", "لابتوب Dell", "Dell Laptop"),
				new(12, "ITM-0012", "شاشة LG 24 بوصة", null),
			};
			Assert.Null(InvoiceReading.Best("لابتوب Dell", items));
			var offered = InvoiceReading.Similar("لابتوب Dell", items).Select(c => c.Id).ToList();
			Assert.Equal(new[] { 1, 63 }, offered.Take(2));
			Assert.Contains(9, offered);
			// both carry the very name read, so either is a right answer - the controller takes the most bought
			Assert.Equal(new[] { 1, 63 }, InvoiceReading.SameName("لابتوب Dell", items).Select(c => c.Id));
			Assert.DoesNotContain(12, offered);
		}

		// THE MODEL ONCE CALLED THE PRINT BUTTON THE SUPPLIER. The vendor's own name was printed on the page; it is
		// found there, without the model - and a page naming two vendors equally gives no answer.
		[Fact]
		public void A_vendor_printed_on_the_page_is_found_without_the_model()
		{
			var vendors = new List<InvoiceReading.Candidate>
			{
				new(1, "", "مورد الطاقة", "Energy Supplier"),
				new(2, "", "مؤسسة الخليج للتوريدات", "Gulf Supplies Est"),
			};
			var page = new[] { "طباعة | ترحيل", "المورد | مورد الطاقة 2026/11/24", "لابتوب Dell | 30.00 | 12.00 | 360.00" };
			Assert.Null(InvoiceReading.Best("طباعة ب", vendors));
			Assert.Equal(1, InvoiceReading.FoundOnPage(page, vendors)?.Id);
			Assert.Null(InvoiceReading.FoundOnPage(new[] { "لابتوب Dell | 30.00" }, vendors));
		}

		[Fact]
		public void A_name_read_without_its_spaces_still_finds_its_one_vendor()
		{
			var vendors = new[]
			{
				new InvoiceReading.Candidate(1, "V-1", "مورد الطاقة", "Energy Supplier"),
				new InvoiceReading.Candidate(2, "V-2", "مورد المياه", null),
			};
			Assert.Equal(1, InvoiceReading.Best("موردالطاقة", vendors)?.Id);
			Assert.Equal(1, InvoiceReading.Best("EnergySupplier", vendors)?.Id);
			// two records of one glued name are no answer
			var twins = vendors.Append(new InvoiceReading.Candidate(3, "V-3", "مورد الطاقة", null));
			Assert.Null(InvoiceReading.Best("موردالطاقة", twins));
			// O read for 0
			var codes = new[] { new InvoiceReading.Candidate(7, "V-7", "ZZ-STEP0-VEN", null), new InvoiceReading.Candidate(8, "V-8", "ZZ-KWD-VEN", null) };
			Assert.Equal(7, InvoiceReading.Best("ZZ-STEPO-VEN", codes)?.Id);
		}

		[Fact]
		public void Handwriting_read_a_letter_wrong_is_still_offered_but_never_chosen()
		{
			var vendors = new[]
			{
				new InvoiceReading.Candidate(1, "V-1", "مورد الطاقة", null),
				new InvoiceReading.Candidate(2, "V-2", "مورد الكهرباء", null),
			};
			// the owner's handwritten page, as the handwriting model read it
			Assert.Null(InvoiceReading.Best("عدو الطاقم", vendors));
			Assert.Equal(1, InvoiceReading.Similar("عدو الطاقم", vendors).FirstOrDefault()?.Id);
			var items = new[]
			{
				new InvoiceReading.Candidate(10, "ITM-0001", "لابتوب Dell", "Dell laptop"),
				new InvoiceReading.Candidate(11, "ITM-1014", "حبر طابعة أسود", null),
			};
			Assert.Null(InvoiceReading.Best("المحسن لكب توب الDe", items));
			Assert.Equal(10, InvoiceReading.Similar("المحسن لكب توب الDe", items).FirstOrDefault()?.Id);
			Assert.DoesNotContain(InvoiceReading.Similar("المحسن لكب توب الDe", items), c => c.Id == 11);
		}
	}
}
