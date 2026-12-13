using System.Collections.Generic;
using System.Linq;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Platform.Ai.Pages;
using Xunit;

namespace CrossBuy.Tests
{
	// A new customer / supplier by sentence (AccountingPartyActs). The plan's database half is the
	// quick-add's own service; what is pinned here is the part that is new: which sentences reach the
	// act, and which words of them become the NAME — the one value the card is created with.
	public class AccountingPartyActsTests
	{
		private static readonly List<ActNaming.Candidate> Everything = PageAiInstances.All<IPageAction>()
			.Select(a => ActNaming.Candidate.Of(a)).ToList();

		private static string? Reached(string text)
		{
			var named = ActNaming.Pick(text, Everything);
			return ActNaming.IsAnInstruction(named, text) ? named.Key : null;
		}

		private static AccountingPartyCreateBase Act(string key) =>
			(AccountingPartyCreateBase)PageAiInstances.All<IPageAction>().First(a => a.Key == key);

		[Theory]
		[InlineData("أضف عميلًا جديدًا باسم مطاعم الواحة", "acc.customer.create")]
		[InlineData("new customer called Harbour Cafe", "acc.customer.create")]
		[InlineData("سجل مورد جديد اسمه مطبعة الساحل", "acc.vendor.create")]
		[InlineData("add a new vendor named Coastal Paper", "acc.vendor.create")]
		public void The_sentence_reaches_the_act(string text, string act) => Assert.Equal(act, Reached(text));

		[Theory]
		// Asking is not ordering; a purchase order is not a supplier card; a task is not a supplier card.
		[InlineData("كم عميل جديد سجلنا هذا الشهر؟")]
		[InlineData("اعمل أمر شراء جديد لمورد الطاقة بعشر كراتين")]
		[InlineData("create a task for Ahmed: call the supplier")]
		[InlineData("ابحث عن عميل اسمه النور")]
		public void Nothing_is_planned(string text)
		{
			var got = Reached(text);
			Assert.NotEqual("acc.customer.create", got);
			Assert.NotEqual("acc.vendor.create", got);
		}

		[Theory]
		// A CRM lead is not an accounting card: the plan refuses it and says where it belongs.
		[InlineData("أضف عميل محتمل جديد اسمه مطاعم الواحة", true)]
		[InlineData("add a new lead called Harbour Cafe", true)]
		[InlineData("أضف عميلًا جديدًا باسم مطاعم الواحة", false)]
		public void A_lead_is_told_apart(string text, bool lead) => Assert.Equal(lead, AccountingPartyCreateBase.IsLead(text));

		[Theory]
		[InlineData("أضف عميلًا جديدًا باسم مطاعم الواحة", "مطاعم الواحة")]
		[InlineData("add a new customer called Blue Bay Trading.", "Blue Bay Trading")]
		[InlineData("ضيف عميل جديد اسمه «مطعم النخلة»", "مطعم النخلة")]
		public void The_name_is_what_follows_the_marker(string text, string name)
			=> Assert.Equal(name, Act("acc.customer.create").NameIn(text));

		[Theory]
		[InlineData("أضف عميل جديد")]
		[InlineData("add a new customer")]
		public void No_name_no_plan(string text) => Assert.Null(Act("acc.customer.create").NameIn(text));

		[Fact]
		public void Both_take_the_screen_authority_not_read()
		{
			foreach (var key in new[] { "acc.customer.create", "acc.vendor.create" })
			{
				var a = PageAiInstances.All<IPageAction>().First(x => x.Key == key);
				Assert.Equal("post", a.Action);
				Assert.Equal(CrossBuy.BL.Platform.EntityRegistry.ScopeAccounting, a.Module);
			}
		}
	}
}
