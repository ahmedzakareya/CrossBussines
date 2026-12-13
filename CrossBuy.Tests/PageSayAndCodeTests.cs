using CrossBuy.BL;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Platform.Ai.Pages;
using System.Linq;
using Xunit;

namespace CrossBuy.Tests
{
	// =================================================================================================
	// THE TWO THINGS THAT WERE WRONG IN EVERY SENTENCE THE ASSISTANT WROTE, pinned.
	//
	// Both were found by READING the pages aloud in Arabic rather than by any test failing, which is
	// exactly why they are here now: a sentence can be assembled from true numbers and still be
	// wrong, and nothing in the product was looking at the sentence.
	//
	//   1. A COUNT WAS GLUED TO A NOUN. «1 مريضًا», «5 مريضًا» — ungrammatical for every number
	//      except eleven and above, which is to say for almost every number a ward actually sees.
	//   2. A PRINTED CODE FOLDED INTO TWO WORDS. «RX-000001» became «rx 000001», so the comparison
	//      that was supposed to find it never once matched: the pharmacy offered a prescription to
	//      press and then told the person there was no such prescription.
	// =================================================================================================
	public class PageSayAndCodeTests
	{
		// ---- Arabic counts agree with their number ------------------------------------------------
		[Theory]
		[InlineData(0, "لا مرضى")]
		[InlineData(1, "مريض واحد")]
		[InlineData(2, "مريضان")]
		[InlineData(3, "3 مرضى")]
		[InlineData(10, "10 مرضى")]
		[InlineData(11, "11 مريضًا")]
		[InlineData(82, "82 مريضًا")]
		public void A_counted_noun_takes_the_form_its_number_demands(int n, string expected)
			=> Assert.Equal(expected, PageSay.Ar(n, PageSay.Patients));

		// EVERY NOUN THE SWEEP ADDED, THROUGH ALL FIVE FORMS.
		//
		// This exists because the forms are written out by hand, one line per noun, and a hand-written
		// table is wrong silently: a slip in the dual or the broken plural produces a sentence that
		// still reads like a sentence. The sweep of 2026-12-09 replaced 45 raw interpolations
		// («{n} فاتورة», «منهم 0 مع مريض») with these nouns across eleven files, so a typo in one of
		// them would now be spoken by the accounting, inventory, kitchen, pharmacy and lab assistants
		// at once.
		[Theory]
		[InlineData(0, "لا تذاكر")] [InlineData(1, "تذكرة واحدة")] [InlineData(2, "تذكرتان")]
		[InlineData(4, "4 تذاكر")] [InlineData(11, "11 تذكرة")]
		public void Tickets_agree(int n, string expected) => Assert.Equal(expected, PageSay.Ar(n, PageSay.Tickets));

		[Theory]
		[InlineData(0, "لا فئات")] [InlineData(1, "فئة واحدة")] [InlineData(2, "فئتان")]
		[InlineData(4, "4 فئات")] [InlineData(11, "11 فئة")]
		public void Categories_agree(int n, string expected) => Assert.Equal(expected, PageSay.Ar(n, PageSay.Categories));

		[Theory]
		[InlineData(0, "لا أرصدة")] [InlineData(1, "رصيد واحد")] [InlineData(2, "رصيدان")]
		[InlineData(4, "4 أرصدة")] [InlineData(11, "11 رصيدًا")]
		public void Balances_agree(int n, string expected) => Assert.Equal(expected, PageSay.Ar(n, PageSay.Balances));

		[Theory]
		[InlineData(0, "لا أوامر شراء")] [InlineData(1, "أمر شراء واحد")] [InlineData(2, "أمرا شراء")]
		[InlineData(4, "4 أوامر شراء")] [InlineData(11, "11 أمر شراء")]
		public void Purchase_orders_agree(int n, string expected) => Assert.Equal(expected, PageSay.Ar(n, PageSay.PurchaseOrders));

		// A THRESHOLD IS SPOKEN TOO. «تنتهي خلال 30 يومًا» is right and «خلال 7 يومًا» is not, and the
		// near-expiry window is configuration: whichever number is set, the noun has to follow it.
		[Theory]
		[InlineData(7, "7 أيام")] [InlineData(30, "30 يومًا")] [InlineData(1, "يوم واحد")]
		public void A_day_threshold_agrees_with_whatever_it_is_set_to(int n, string expected)
			=> Assert.Equal(expected, PageSay.Ar(n, PageSay.Days));

		[Fact]
		public void The_number_is_never_written_for_one_or_two()
		{
			// The bug that started this: a digit in front of a singular noun.
			Assert.DoesNotContain("1", PageSay.Ar(1, PageSay.Bills));
			Assert.DoesNotContain("2", PageSay.Ar(2, PageSay.Bills));
			Assert.Contains("3", PageSay.Ar(3, PageSay.Bills));
		}

		[Theory]
		[InlineData(0, "0 bills")]
		[InlineData(1, "1 bill")]
		[InlineData(2, "2 bills")]
		public void English_needs_only_the_s(int n, string expected)
			=> Assert.Equal(expected, PageSay.En(n, "bill", "bills"));

		// ---- a duration is said at the scale a person thinks in ------------------------------------
		[Fact]
		public void A_wait_stops_being_minutes_once_it_stops_being_readable()
		{
			Assert.Equal("45 دقيقة", PageSay.Wait(45).Ar);
			Assert.Equal("45 minutes", PageSay.Wait(45).En);

			// an hour and a half is still said in minutes; past that it is hours
			Assert.Contains("دقيقة", PageSay.Wait(89).Ar);
			Assert.Equal("ساعتان و30 دقيقة", PageSay.Wait(150).Ar);
			Assert.Contains("hour", PageSay.Wait(150).En);

			// and the number that made this necessary: 34,112 minutes is twenty-three days
			Assert.Equal("23 يومًا و16 ساعة", PageSay.Wait(34112).Ar);
			Assert.Contains("23 days", PageSay.Wait(34112).En);
			Assert.DoesNotContain("34112", PageSay.Wait(34112).En);
		}

		[Fact]
		public void A_duration_agrees_in_arabic_too()
		{
			Assert.Equal("دقيقة واحدة", PageSay.Wait(1).Ar);
			Assert.Equal("دقيقتان", PageSay.Wait(2).Ar);
			Assert.Equal("ساعتان", PageSay.Wait(120).Ar);
			Assert.Equal("يومان", PageSay.Wait(2 * 1440).Ar);
		}

		// ---- a printed code is matched with its separators off -------------------------------------
		[Theory]
		[InlineData("اصرف الروشتة RX-000001", "RX-000001")]
		[InlineData("اصرف الروشتة rx 000001", "RX-000001")]
		[InlineData("اصرف الروشتة RX000001", "RX-000001")]
		[InlineData("زيارة فورية لسالم MRN-100033", "MRN-100033")]
		[InlineData("بلغت د. أحمد بنتيجة 24-000123", "24-000123")]
		public void A_code_is_found_however_its_separators_were_typed(string sentence, string code)
			=> Assert.True(ArabicText.SaysCode(sentence, code));

		[Fact]
		public void The_fold_alone_could_never_have_matched_a_code()
		{
			// WHY SaysCode EXISTS: folding turns one printed token into two words, so the equality
			// that the acts used to perform was false for every code that has a dash in it.
			Assert.Equal("rx 000001", ArabicText.Fold("RX-000001"));
			Assert.NotEqual(ArabicText.Fold("RX-000001"), "RX000001".ToLowerInvariant());
			Assert.Equal("rx000001", ArabicText.Code("RX-000001"));
		}

		[Theory]
		[InlineData("اصرف الروشتة RX-000002", "RX-000001")]   // a different prescription
		[InlineData("حصل 20 كاش من سالم", "BILL-000015")]      // an amount is not a bill number
		[InlineData("خلصت المهمة", "RX-000001")]
		public void A_code_that_was_not_said_is_not_found(string sentence, string code)
			=> Assert.False(ArabicText.SaysCode(sentence, code));

		[Fact]
		public void A_code_too_short_to_be_distinctive_is_refused_rather_than_matched_loosely()
		{
			// Three characters appear inside half the sentences anybody types; matching on them
			// would hand the act the wrong row and call it a hit.
			Assert.False(ArabicText.SaysCode("اصرف روشتة a1", "a1"));
			Assert.True(ArabicText.SaysCode("اصرف روشتة a123", "a123"));
		}

		// ---- a file number survives the subtraction only if it is read off the RAW sentence --------

		/// <summary>The product's own scan — called, not copied, so the guard cannot drift from it.</summary>
		private static string? Numbered(string question) => PageSubject.Numbered(question);

		private sealed record Row(string Mrn);

		[Fact]
		public void A_sentence_whose_only_identification_is_a_file_number_still_says_it()
		{
			// THE DEFECT THIS PINS: the act found its subject by subtraction, which drops the
			// all-digit words, so «أجّل موعد MRN-100006 إلى بكرة» arrived at the desk as «mrn» and
			// the act refused a question it could have answered. The number has to be read off the
			// sentence the person wrote, before anything is taken away from it.
			const string asked = "اجل موعد MRN-100006 الى بكرة";
			Assert.Equal("MRN-100006", Numbered(asked));
			Assert.True(ArabicText.SaysCode(asked, "MRN-100006"));

			// And the bare number is an identification too, even though it cannot match the stored
			// code outright — the desk's lone-result fallback is what settles that one.
			Assert.Equal("100006", Numbered("اجل موعد 100006 الى بكرة"));
			Assert.False(ArabicText.SaysCode("اجل موعد 100006 الى بكرة", "MRN-100006"));
		}

		[Theory]
		[InlineData("اجل موعد سالم الى بكرة الساعة 10")]
		[InlineData("اجل موعد سالم الى بكرة الساعة 9")]
		[InlineData("move Salem to tomorrow at 14")]
		public void An_hour_is_never_mistaken_for_a_file_number(string asked)
		{
			// An hour is a run of digits in the same sentence. Were it taken as an identification,
			// the lone-result fallback could hand the act somebody else's appointment and call it a
			// match — so the clock must not be able to reach that fallback at all.
			Assert.Null(Numbered(asked));
		}

		// ---- the row a sentence names by its printed number ----------------------------------------

		[Fact]
		public void A_row_is_found_by_the_number_printed_on_it()
		{
			var board = new[] { new Row("MRN-100006"), new Row("MRN-100007"), new Row("MRN-100008") };

			// however the separators were typed — this is the whole point of comparing codes
			Assert.Equal(board[0], PageSubject.ByCode("اسحب طلب دم MRN-100006 — نُقل لمستشفى آخر", board, r => r.Mrn));
			Assert.Equal(board[0], PageSubject.ByCode("اسحب طلب دم mrn 100006 — خطأ", board, r => r.Mrn));
			Assert.Equal(board[2], PageSubject.ByCode("سجل غياب MRN-100008 اليوم", board, r => r.Mrn));
		}

		[Fact]
		public void A_number_that_names_two_rows_names_neither()
		{
			// The same patient with two open requests is NOT identified by their file number.
			// Answering null here is what sends the sentence on to the choice the person needs;
			// taking the first row would hand them somebody else's request and call it a match.
			var twice = new[] { new Row("MRN-100006"), new Row("MRN-100006") };
			Assert.Null(PageSubject.ByCode("اسحب طلب دم MRN-100006 — خطأ", twice, r => r.Mrn));
		}

		[Theory]
		[InlineData("سجل غياب سالم اليوم — سافر")]              // no number at all
		[InlineData("سجل غياب سالم الساعة 10 — سافر")]          // an hour is not an identification
		[InlineData("اسحب طلب دم MRN-999999 — خطأ")]            // a number that names nobody here
		public void A_number_that_was_not_printed_on_any_row_finds_nothing(string asked)
		{
			var board = new[] { new Row("MRN-100006"), new Row("MRN-100007") };
			Assert.Null(PageSubject.ByCode(asked, board, r => r.Mrn));
		}

		// ---- what the product RECOGNISES is not what the product SAYS ------------------------------

		[Theory]
		[InlineData("اجل موعد سالم الى الاحد", "الأحد", "Sunday")]      // typed without the hamza
		[InlineData("اجل موعد سالم الى الأحد", "الأحد", "Sunday")]      // and with it
		[InlineData("اجل موعد سالم الى الاربعاء", "الأربعاء", "Wednesday")]
		[InlineData("اجل موعد سالم الى الخميس", "الخميس", "Thursday")]
		[InlineData("move Salem to sunday", "الأحد", "Sunday")]
		public void A_weekday_is_said_back_in_fusha_however_it_was_typed(string asked, string ar, string en)
		{
			// THE DEFECT THIS PINS: one column served both matching and display, so the assistant
			// printed the person's own unpointed spelling back at them — «إلى الاحد الساعة 11:00»,
			// and in English «moves to sunday». Matching must stay tolerant; the sentence the
			// product writes must not inherit that tolerance.
			var said = DayWordOf(asked);
			Assert.Equal(ar, said.Ar);
			Assert.Equal(en, said.En);
		}

		/// <summary>DayIn's spoken half, reached by reflection: the test project sees no internals.</summary>
		/// <remarks>
		/// Asserted to EXIST before it is used. A guard that cannot build its subject must fail
		/// loudly rather than quietly pass over it — a renamed method would otherwise retire this
		/// check without anybody deciding to.
		/// </remarks>
		private static AskText DayWordOf(string question)
		{
			var page = typeof(PageSay).Assembly
				.GetType("CrossBuy.BL.Platform.Ai.Pages.AppointmentsPage", throwOnError: false);
			Assert.NotNull(page);
			var dayIn = page!.GetMethod("DayIn",
				System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
			Assert.NotNull(dayIn);

			var result = dayIn!.Invoke(null, new object[] { question, new System.DateTime(2026, 12, 9) });
			Assert.NotNull(result);
			var said = result!.GetType().GetField("Item2")?.GetValue(result) as AskText;
			Assert.NotNull(said);
			return said!;
		}
	}
}
