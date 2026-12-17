using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using CrossBuy.BL.Crm;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Crm;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests
{
	// GAPS §7 PHASE 0 items 1-2. A ticket was readable and answerable by id from the desk panel and the desk reply
	// (company + id only), and calls were company wide. Database-free: the rule is an expression, compiled here and run
	// over rows in memory; its SQL translation is checked from the model alone (no connection is opened); the doors
	// that load a ticket by id are pinned from the source.
	public class CrmTicketAndCallVisibilityTests
	{
		const int Rep = 5, OtherRep = 7, MyUnit = 10, OtherUnit = 20;
		static readonly List<int> RepScope = new() { Rep };            // a SalesRep sees their own records
		static readonly HashSet<int> RepUnits = new() { MyUnit };       // and what is routed to their unit

		static bool SeesTicket(CrmTicket t, List<int> scope, HashSet<int> units) => CrmVisibility.Ticket(scope, units).Compile()(t);

		[Fact]
		public void A_rep_outside_the_tickets_owner_and_unit_does_not_see_it()
		{
			Assert.False(SeesTicket(new CrmTicket { ID = 1, OwnerEmployeeId = OtherRep, DepartmentId = OtherUnit }, RepScope, RepUnits));
			Assert.False(SeesTicket(new CrmTicket { ID = 2, OwnerEmployeeId = OtherRep }, RepScope, RepUnits));
		}

		[Fact]
		public void Owner_unowned_and_unit_arms_each_open_the_ticket()
		{
			Assert.True(SeesTicket(new CrmTicket { OwnerEmployeeId = Rep, DepartmentId = OtherUnit }, RepScope, RepUnits));
			Assert.True(SeesTicket(new CrmTicket { OwnerEmployeeId = null }, RepScope, RepUnits));                       // unowned stays visible
			Assert.True(SeesTicket(new CrmTicket { OwnerEmployeeId = OtherRep, DepartmentId = MyUnit }, RepScope, RepUnits)); // routed to my unit
		}

		[Fact]
		public void An_empty_scope_sees_only_what_was_routed_to_its_units()
		{
			var none = new List<int>();
			Assert.False(SeesTicket(new CrmTicket { OwnerEmployeeId = null }, none, RepUnits));
			Assert.True(SeesTicket(new CrmTicket { OwnerEmployeeId = OtherRep, DepartmentId = MyUnit }, none, RepUnits));
		}

		[Fact]
		public void A_SalesRep_sees_only_the_calls_they_may_see()
		{
			var tickets = new List<CrmTicket>
			{
				new() { ID = 100, OwnerEmployeeId = Rep },                              // mine
				new() { ID = 200, OwnerEmployeeId = OtherRep, DepartmentId = OtherUnit }, // not mine
			};
			var visibleTickets = tickets.AsQueryable().Where(CrmVisibility.Ticket(RepScope, RepUnits));
			var calls = new List<CrmCall>
			{
				new() { ID = 1, AgentEmployeeId = Rep },                                  // I took it
				new() { ID = 2, AgentEmployeeId = OtherRep, DepartmentId = OtherUnit },   // someone else's, elsewhere
				new() { ID = 3, AgentEmployeeId = OtherRep, DepartmentId = MyUnit },      // routed to my unit
				new() { ID = 4, AgentEmployeeId = OtherRep, TicketId = 100 },             // on my ticket
				new() { ID = 5, AgentEmployeeId = OtherRep, TicketId = 200 },             // on a ticket I cannot see
				new() { ID = 6, AgentEmployeeId = null },                                 // unowned
			};
			var seen = calls.AsQueryable().Where(CrmVisibility.Call(RepScope, RepUnits, visibleTickets)).Select(c => c.ID).OrderBy(i => i).ToArray();
			Assert.Equal(new[] { 1, 3, 4, 6 }, seen);
		}

		[Fact]
		public void Both_rules_translate_to_SQL_without_opening_a_connection()
		{
			using var db = new CrossDbContext(new DbContextOptionsBuilder<CrossDbContext>().UseSqlServer("Server=none.invalid;Database=none;Integrated Security=true").Options);
			var tickets = db.CrmTickets.Where(t => t.CompanyID == 1).Where(CrmVisibility.Ticket(RepScope, RepUnits));
			var sql = db.CrmCalls.Where(c => c.CompanyID == 1).Where(CrmVisibility.Call(RepScope, RepUnits, tickets)).ToQueryString();
			Assert.Contains("EXISTS", sql);       // the ticket arm is a subquery, not a client-side evaluation
			Assert.NotEmpty(tickets.ToQueryString());
		}

		// ---- the doors ------------------------------------------------------------------------------------------

		// Every place in BL/ and Controllers/ that loads a CrmTicket by id, with why it is safe. A new one fails this test
		// until it is classified (memory a-controller-guard-needs-every-door). DevSeedController is excluded: dev data only.
		static readonly Dictionary<string, string> Classified = new()
		{
			["BL/CrmService.cs::GetTicketAsync"] = "THE rule: CrmVisibility.Ticket",
			["BL/CrmService.cs::SaveTicketAsync"] = "edit: CrmController.SaveTicket asks TicketHiddenAsync first; inbox/portal/call paths only CREATE",
			["BL/CrmService.cs::LogCallAsync"] = "CrmController.LogCall asks TicketHiddenAsync for the ticket id first",
			["BL/CrmService.cs::EscalateTicketAsync"] = "CrmController.EscalateTicket asks TicketHiddenAsync first",
			["BL/CrmService.cs::MarkRespondedAsync"] = "AccountingController's comment gate checks GetTicketAsync before it",
			["BL/CrmService.cs::UpdateTicketStatusAsync"] = "CrmController.UpdateTicketStatus asks TicketHiddenAsync; the portal path is pinned to the portal customer's own ticket",
			["BL/Crm/CrmInboxService.cs::ThreadAsync"] = "the ticket subject of a conversation already filtered by the inbox's visible-owner rule",
			["BL/Crm/CrmServiceDeskService.cs::ReplyAsync"] = "asks _crm.GetTicketAsync first; CrmController.TicketReply asks TicketHiddenAsync too",
			["BL/Crm/CrmServiceDeskService.cs::SurveyForAsync"] = "after UpdateTicketStatus's check, and the resolved-ticket worker",
			["BL/Crm/CrmServiceDeskService.cs::SurveyByTokenAsync"] = "the customer's survey link: a 48-char secret token, not an id",
			["BL/Crm/CrmServiceDeskService.cs::AnswerAsync"] = "reached only from AnswerByTokenAsync (the 48-char token) and PortalRateAsync (Mine(ctx): the portal customer's own ticket); reads the survey's own ticket to notify its owner",
			["BL/CrmAutomationService.cs::ReadAsync"] = "CRM C10 engine: the id is the record its trigger just saved (SaveTicket/SaveLead, past TicketHiddenAsync); it runs as the rule owner and every act asks CanAsync with PermissionTarget.ForOwner(record owner)",
			["BL/CrmAutomationService.cs::SetFieldAsync"] = "CRM C10 engine: an act of a rule, after the rule owner's CanAsync over the record owner (RunRuleAsync)",
			["BL/Crm/CrmServiceDeskService.cs::PortalReplyAsync"] = "portal: pinned to the signed-in customer's own ticket",
		};

		[Fact]
		public void Every_read_of_a_ticket_by_id_is_accounted_for()
		{
			var found = new SortedSet<string>();
			var read = new Regex(@"CrmTickets\b[^;]*\bID\s*==");
			// a member with an access modifier, or a private one written as `async Task...` with none (C10's engine has both)
			var method = new Regex(@"^\s*(?:\[[^\]]*\]\s*)*(?:(?:public|private|internal|protected)[^=;]*?|(?:static\s+)?async\s+Task\b[^=;]*?)\s(\w+)\s*\(");
			foreach (var dir in new[] { "BL", "Controllers" })
				foreach (var file in Directory.EnumerateFiles(Path.Combine(Root(), "CrossBuy", dir), "*.cs", SearchOption.AllDirectories))
				{
					if (file.Contains("DevSeed", StringComparison.Ordinal)) continue;
					var lines = File.ReadAllLines(file);
					for (var i = 0; i < lines.Length; i++)
					{
						if (!read.IsMatch(lines[i])) continue;
						string? name = null;
						for (var j = i; j >= 0 && name == null; j--) { var m = method.Match(lines[j]); if (m.Success) name = m.Groups[1].Value; }
						found.Add(Path.GetRelativePath(Path.Combine(Root(), "CrossBuy"), file).Replace('\\', '/') + "::" + name);
					}
				}
			Assert.Empty(found.Except(Classified.Keys));      // a new door: classify it here, with its guard
			Assert.Empty(Classified.Keys.Except(found));      // a door that is gone: take it off the list
		}

		// The staff doors that take a ticket id from the request, and must ask the visibility rule before acting.
		[Theory]
		[InlineData("CrmController.Service.cs", "TicketDesk", "GetTicketAsync(")]
		[InlineData("CrmController.Service.cs", "TicketReply", "TicketHiddenAsync(")]
		[InlineData("CrmController.cs", "SaveTicket", "TicketHiddenAsync(")]
		[InlineData("CrmController.cs", "UpdateTicketStatus", "TicketHiddenAsync(")]
		[InlineData("CrmController.cs", "EscalateTicket", "TicketHiddenAsync(")]
		[InlineData("CrmController.cs", "LogCall", "TicketHiddenAsync(")]
		[InlineData("CrmController.cs", "TicketEditor", "GetTicketAsync(")]
		[InlineData("CrmController.cs", "CallerLookup", "GetTicketAsync(")]
		public void Each_staff_door_asks_the_rule_first_and_answers_NotFound(string file, string action, string guard)
		{
			var src = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Controllers", file));
			var start = src.IndexOf("IActionResult> " + action + "(", StringComparison.Ordinal);
			Assert.True(start >= 0, action + " not found in " + file);
			var next = src.IndexOf("IActionResult> ", start + 20, StringComparison.Ordinal);
			var body = src.Substring(start, (next < 0 ? src.Length : next) - start);
			Assert.Contains(guard, body);
			if (guard == "TicketHiddenAsync(") Assert.Contains("return NotFound();", body);
			// the two pages a person lands on answer with the house refusal notice, still a 404 - not the browser's error page
			if (action is "TicketEditor" or "TicketDesk") { Assert.Contains("return TicketRefused();", body); Assert.DoesNotContain("return NotFound();", body); }
			Assert.DoesNotContain("_context.CrmTickets", body);   // no second, unscoped read of the same ticket
		}

		[Fact]
		public void The_refusal_page_is_a_404_with_the_notice()
		{
			var ctl = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Controllers", "CrmController.cs"));
			Assert.Contains("private IActionResult TicketRefused() { Response.StatusCode = StatusCodes.Status404NotFound; return View(\"TicketNotFound\"); }", ctl);
			var view = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Views", "Crm", "TicketNotFound.cshtml"));
			Assert.Contains("notice d-flex bg-light-danger", view);
			Assert.Contains("ki-lock-2", view);
			foreach (var lang in new[] { "ar", "en", "fr" })
				Assert.True(File.Exists(Path.Combine(Root(), "CrossBuy", "Resources", "Views", "Crm", "TicketNotFound." + lang + ".resx")), lang);
		}

		// The bulk sweep's POST needs CRM "manage"; the button that sends it must be drawn only for those who hold it.
		[Fact]
		public void The_escalate_button_follows_its_post_guard()
		{
			var ctl = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Controllers", "CrmController.cs"));
			var i = ctl.IndexOf("IActionResult> EscalateBreaches(", StringComparison.Ordinal);
			Assert.True(i > 0);
			Assert.Contains("CrmPerm(\"manage\")", ctl.Substring(Math.Max(0, i - 200), 200));
			var calls = ctl.Substring(ctl.IndexOf("ViewBag.Breached = await _crm.BreachedTicketsAsync(cid);", StringComparison.Ordinal), 200);
			Assert.Contains("ViewBag.CanManage = await _access.CanAsync(\"manage\");", calls);
			var view = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Views", "Crm", "Calls.cshtml"));
			var form = view.IndexOf("asp-action=\"EscalateBreaches\"", StringComparison.Ordinal);
			Assert.True(form > 0);
			Assert.Contains("@if (canEscalate)", view.Substring(Math.Max(0, form - 120), 120));
		}

		static string Root()
		{
			var d = new DirectoryInfo(TestSourceRoot.Find());   // CROSSBUY_REPO_ROOT, then up from bin, then from cwd
			return d?.FullName ?? throw new InvalidOperationException("repo root not found");
		}
	}
}
