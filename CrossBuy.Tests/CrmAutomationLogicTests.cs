using Xunit;
using A = CrossBuy.BL.CrmIdentity.CrmAutomationLogic;

namespace CrossBuy.Tests
{
	// CRM C10 — the automation engine's decisions: triggers, conditions, the actions a rule may carry, the right each
	// needs from the rule's owner, the timed triggers, and the loop guard. No database.
	public class CrmAutomationLogicTests
	{
		static Dictionary<string, object?> Lead(string status = "New", decimal value = 5000m, int score = 40, int? owner = 7, string? source = "Website") =>
			new() { ["Status"] = status, ["Source"] = source, ["Segment"] = null, ["EstimatedValue"] = value, ["Score"] = score, ["Owner"] = owner };

		[Fact]
		public void Each_trigger_names_the_record_it_is_about()
		{
			foreach (var t in A.Triggers) Assert.Contains(A.EntityOf(t), new[] { "Lead", "Opportunity", "Ticket" });
			Assert.Equal("Lead", A.EntityOf("LeadNotContacted"));
			Assert.Equal("Opportunity", A.EntityOf("DealIdle"));
			Assert.Equal("Ticket", A.EntityOf("TicketReplied"));
			Assert.False(A.IsTrigger("InvoicePosted"));
			Assert.Throws<ArgumentOutOfRangeException>(() => A.EntityOf("InvoicePosted"));
		}

		[Fact]
		public void Conditions_all_hold_or_the_rule_is_silent()
		{
			var hot = new[] { new A.Cond("EstimatedValue", "gte", "5000"), new A.Cond("Source", "eq", "website") };
			Assert.True(A.Holds(Lead(), hot));                                  // text compare ignores case
			Assert.False(A.Holds(Lead(value: 4999.99m), hot));                  // one failing condition is enough
			Assert.True(A.Holds(Lead(), Array.Empty<A.Cond>()));                // no conditions = always
			Assert.True(A.Holds(Lead(owner: null), new[] { new A.Cond("Owner", "empty", null) }));
			Assert.False(A.Holds(Lead(), new[] { new A.Cond("Owner", "empty", null) }));
			Assert.True(A.Holds(Lead(source: "Web chat"), new[] { new A.Cond("Source", "contains", "CHAT") }));
			Assert.False(A.Holds(Lead(source: null), new[] { new A.Cond("Source", "contains", "chat") }));
			Assert.True(A.Holds(Lead(status: "Qualified"), new[] { new A.Cond("Status", "ne", "New") }));
			Assert.True(A.Holds(Lead(score: 61), new[] { new A.Cond("Score", "gt", "60") }));
			Assert.False(A.Holds(Lead(score: 60), new[] { new A.Cond("Score", "gt", "60") }));
			Assert.True(A.Holds(Lead(score: 60), new[] { new A.Cond("Score", "lte", "60") }));
			Assert.False(A.Holds(Lead(score: 60), new[] { new A.Cond("Score", "lt", "60") }));
		}

		[Fact]
		public void A_condition_must_fit_its_field()
		{
			Assert.Null(A.CheckCond("Lead", new A.Cond("EstimatedValue", "gte", "1000.5")));
			Assert.Equal("cond:field", A.CheckCond("Lead", new A.Cond("Stage", "eq", "Won")));          // a deal's field on a lead
			Assert.Equal("cond:op-numeric", A.CheckCond("Lead", new A.Cond("Source", "gt", "1")));
			Assert.Equal("cond:op-text", A.CheckCond("Lead", new A.Cond("Score", "contains", "1")));
			Assert.Equal("cond:value", A.CheckCond("Lead", new A.Cond("Source", "eq", " ")));
			Assert.Equal("cond:value-number", A.CheckCond("Opportunity", new A.Cond("Amount", "gt", "lots")));
			Assert.Equal("cond:value-choice", A.CheckCond("Opportunity", new A.Cond("Stage", "eq", "Closing")));
			Assert.Null(A.CheckCond("Ticket", new A.Cond("Category", "empty", null)));
			Assert.Equal("cond:op", A.CheckCond("Ticket", new A.Cond("Priority", "like", "High")));
		}

		[Fact]
		public void No_action_can_move_money()
		{
			// a won deal creates the financial customer and feeds the sales order: stage and amount stay with people
			Assert.Equal("act:field", A.CheckAct("Opportunity", new A.Act("SetField", "Stage", "Won", null, 0)));
			Assert.Equal("act:field", A.CheckAct("Opportunity", new A.Act("SetField", "Amount", "100", null, 0)));
			Assert.Equal("act:field", A.CheckAct("Lead", new A.Act("SetField", "EstimatedValue", "100", null, 0)));
			Assert.Equal("act:value-choice", A.CheckAct("Lead", new A.Act("SetField", "Status", "Converted", null, 0)));
			Assert.DoesNotContain(A.WritableOf("Opportunity"), f => f.Key is "Stage" or "Amount");
			Assert.Null(A.CheckAct("Opportunity", new A.Act("SetField", "Probability", "70", null, 0)));
			Assert.Equal("act:value-percent", A.CheckAct("Opportunity", new A.Act("SetField", "Probability", "101", null, 0)));
		}

		[Fact]
		public void Actions_are_checked_before_they_are_kept()
		{
			Assert.Null(A.CheckAct("Lead", new A.Act("Task", "Call", "اتصل بالعميل", null, 1)));
			Assert.Equal("act:subject", A.CheckAct("Lead", new A.Act("Task", "Call", "", null, 1)));
			Assert.Equal("act:days", A.CheckAct("Lead", new A.Act("Task", "Call", "x", null, 400)));
			Assert.Equal("act:to", A.CheckAct("Lead", new A.Act("Notify", "everyone", "x", null, 0)));
			Assert.Null(A.CheckAct("Ticket", new A.Act("Notify", "ruleOwner", "تذكرة عاجلة", null, 0)));
			Assert.Equal("act:tag", A.CheckAct("Lead", new A.Act("AddTag", null, null, null, 0)));
			Assert.Equal("act:sequence-lead", A.CheckAct("Opportunity", new A.Act("StartSequence", null, null, null, 3)));
			Assert.Null(A.CheckAct("Lead", new A.Act("StartSequence", null, null, null, 3)));
			Assert.Equal("act:kind", A.CheckAct("Lead", new A.Act("Webhook", "https://x", null, null, 0)));   // no outward sends
		}

		[Fact]
		public void Telling_someone_is_a_read_everything_else_an_edit()
		{
			Assert.Equal("read", A.RightFor("Notify"));
			foreach (var k in A.ActionKinds.Where(k => k != "Notify")) Assert.Equal("edit", A.RightFor(k));
		}

		[Fact]
		public void Only_a_lead_status_write_raises_a_trigger()
		{
			Assert.Equal("LeadStatusChanged", A.RaisesTrigger("Lead", new A.Act("SetField", "Status", "Contacted", null, 0)));
			Assert.Null(A.RaisesTrigger("Lead", new A.Act("SetField", "Segment", "VIP", null, 0)));
			Assert.Null(A.RaisesTrigger("Ticket", new A.Act("SetField", "Priority", "High", null, 0)));
		}

		[Fact]
		public void Timed_triggers_wait_their_span()
		{
			var created = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
			Assert.False(A.TimedDue("LeadNotContacted", 2, created, created.AddHours(1).AddMinutes(59)));
			Assert.True(A.TimedDue("LeadNotContacted", 2, created, created.AddHours(2)));                  // hours
			Assert.False(A.TimedDue("DealIdle", 14, created, created.AddDays(13)));
			Assert.True(A.TimedDue("DealIdle", 14, created, created.AddDays(14)));                         // days
			Assert.False(A.TimedDue("LeadCreated", 1, created, created.AddDays(30)));                      // not a timed trigger
			Assert.False(A.TimedDue("DealIdle", 0, created, created.AddDays(30)));
		}

		[Fact]
		public void The_loop_guard_stops_depth_repeats_and_storms()
		{
			Assert.Null(A.Guard(1, false, 0));
			Assert.Null(A.Guard(A.MaxDepth, false, A.StormLimit - 1));
			Assert.Equal("depth", A.Guard(A.MaxDepth + 1, false, 0));
			Assert.Equal("repeat", A.Guard(2, true, 0));
			Assert.Equal("storm", A.Guard(1, false, A.StormLimit));
		}

		[Fact]
		public void Stored_json_round_trips_and_junk_reads_as_nothing()
		{
			var acts = new List<A.Act> { new("Task", "Call", "اتصل", "Call", 1), new("Notify", "owner", "t", null, 0) };
			Assert.Equal(acts, A.ParseActs(A.Write(acts)));
			var conds = new List<A.Cond> { new("Score", "gte", "50") };
			Assert.Equal(conds, A.ParseConds(A.Write(conds)));
			Assert.Null(A.Write(new List<A.Cond>()));
			Assert.Empty(A.ParseConds("not json"));
			Assert.Empty(A.ParseActs(null));
		}

		[Fact]
		public void A_rule_with_no_owner_runs_as_nobody_and_is_counted()
		{
			Assert.Null(A.RunAs(null));                                         // written before C10: refused as no-owner
			Assert.Null(A.RunAs(0));                                            // never a fallback to some default employee
			Assert.Null(A.RunAs(-4));
			Assert.Equal(12, A.RunAs(12));
			Assert.Equal("no-owner", A.IdleReason(null, false));
			Assert.Equal("no-owner", A.IdleReason(0, true));                    // an id of 0 is no owner, whatever loaded
			Assert.Equal("owner-gone", A.IdleReason(12, false));                // left, deactivated, or not this company's
			Assert.Null(A.IdleReason(12, true));                                // the only state in which the rule runs
			Assert.Equal(3, A.NeedingOwner(new (int?, bool)[] { (null, false), (7, true), (0, false), (9, false) }));  // the notice's number
			Assert.Equal(0, A.NeedingOwner(new (int?, bool)[] { (3, true), (4, true) }));                             // every rule runs: no notice
			Assert.Equal(0, A.NeedingOwner(Array.Empty<(int?, bool)>()));
		}

		[Fact]
		public void The_actor_of_a_run_is_a_person_or_nobody()
		{
			Assert.Equal(5, A.ActorEmployee(A.ActorOf(5)));                        // a staff screen: shown with photo and name
			Assert.Null(A.ActorEmployee("worker"));                              // the scheduled pass: a dash
			Assert.Null(A.ActorEmployee("rule"));                                // another rule's action: a dash
			Assert.Null(A.ActorEmployee("Admin"));                               // a sign-in name is not an employee id
			Assert.Null(A.ActorEmployee("emp:0"));
			Assert.Null(A.ActorEmployee("emp:x"));
			Assert.Null(A.ActorEmployee("abc:7"));                              // only the emp: prefix names a person
			Assert.Null(A.ActorEmployee("EMP:7"));                              // compared ordinally, as written
			Assert.Equal("emp:12", A.ActorOf(12));                              // the stored form itself
			Assert.Null(A.ActorEmployee(null));
		}
	}
}
