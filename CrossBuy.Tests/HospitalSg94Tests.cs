using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg94 - what case seven found on the screens (2026-12-26):
	//   B. an emergency delivery's received step names the emergency department, not a ward;
	//   C. booking an appointment, opening a cashier shift and completing a checkout ask first, naming what is saved;
	//   D. the bill's no-shift notice links to the cashier by the step it leads to, opening the shift;
	//   E. a hospital record's conversation names the Tasks urls only for a reader Tasks lets read, so the panel
	//      neither shows a tasks section nor makes a call that can only come back 403.
	// Source pins only: the views read through TestSourceRoot.
	// ==========================================================================================
	public class HospitalSg94Tests
	{
		static string Root => TestSourceRoot.Find();
		static string Read(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root }.Concat(p).ToArray()));
		static string View(string file) => Read("CrossBuy", "Views", "Hospital", file);
		static void Before(string src, string first, string then)
		{
			int a = src.IndexOf(first, StringComparison.Ordinal), b = src.IndexOf(then, StringComparison.Ordinal);
			Assert.True(a >= 0, "missing: " + first);
			Assert.True(b > a, "'" + then + "' must come after '" + first + "'");
		}

		[Fact]
		public void An_emergency_delivery_is_received_in_the_emergency_department()
		{
			var v = View("MedRouting.cshtml");
			Assert.Contains("x.ErVisitId != null && stages[i] == \"Received\" ? \"mr:ReceivedEr\"", v, StringComparison.Ordinal);
			Assert.Contains("string tip = StageLabel(d, i)", v, StringComparison.Ordinal);
			Assert.Contains("data-label=\"@StageLabel(d, nx)\"", v, StringComparison.Ordinal);
			Assert.Contains("\"mr:ReceivedEr\"", View("_ErMedication.cshtml"), StringComparison.Ordinal);
		}

		[Fact]
		public void Booking_an_appointment_asks_first()
		{
			Before(View("Appointments.cshtml"), "cbConfirm(W.bookAsk", "post(urls.book,");
		}

		[Fact]
		public void Opening_a_cashier_shift_asks_first()
		{
			Before(View("Cashier.cshtml"), "cbConfirm(W.openAsk", "post(urls.open,");
		}

		[Fact]
		public void Completing_a_checkout_asks_first_naming_the_patient()
		{
			Before(View("FrontDesk.cshtml"), "cbConfirm(t.getAttribute('data-ask')", "post(U.checkout + cb.getAttribute('data-co-close')");
			Assert.Contains("data-ask=\"@string.Format(T[\"Complete the checkout of {0} after the visit with {1} at {2}?\"].Value, HospitalUi.Name(Model.PatientName, Model.PatientNameEn)",
				View("_DeskCheckout.cshtml"), StringComparison.Ordinal);
		}

		[Fact]
		public void The_bill_links_to_opening_the_shift()
		{
			var v = View("Bill.cshtml");
			Assert.Contains("<a href=\"@Url.Action(\"Cashier\")\" class=\"fs-6 fw-bold\">@T[\"Open the shift\"]</a>", v, StringComparison.Ordinal);
		}

		[Fact]
		public void A_record_conversation_names_the_tasks_urls_only_for_a_tasks_reader()
		{
			var v = View("_RecordConversation.cshtml");
			Assert.Contains("TasksAccess.CanAsync(taskCtx, CrossBuy.BL.TasksActions.Read,", v, StringComparison.Ordinal);
			foreach (var k in new[] { "ConversationCreateTaskUrl", "ConversationTasksUrl", "ConversationLinkUrl", "ConversationUnlinkUrl", "ConversationLinkSearchUrl" })
			{
				Assert.Single(Regex.Matches(v, "ViewBag\\." + k + " ="));
				Before(v, "if (canTasks)", "ViewBag." + k + " =");
			}
		}

		[Theory]
		[InlineData("HospitalResources.resx")]
		[InlineData("HospitalResources.ar.resx")]
		[InlineData("HospitalResources.en.resx")]
		[InlineData("HospitalResources.fr.resx")]
		public void The_new_sentences_exist_in_every_language(string file)
		{
			var names = Regex.Matches(Read("CrossBuy", "Resources", file), "<data name=\"([^\"]*)\"").Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value)).ToHashSet(StringComparer.Ordinal);
			foreach (var k in new[] { "Book {0} with {1} on {2} at {3}?", "Open a shift at {0} with an opening float of {1}?",
				"Complete the checkout of {0} after the visit with {1} at {2}?", "mr:ReceivedEr", "Open the shift" })
				Assert.True(names.Contains(k), file + " misses: " + k);
		}
	}
}
