using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using CrossBuy.Models.Context.Crm;

namespace CrossBuy.BL.Crm
{
	/// WHO MAY SEE A TICKET OR A CALL, written once.
	///
	/// The ticket list already narrowed to "owner in my scope (or unowned) OR routed to a unit at or above me", and
	/// CrmService.GetTicketAsync answered the same question for one id. Two doors did not ask it at all: the ticket desk
	/// panel and the desk reply loaded the ticket by company + id, so any CRM reader could read a thread and any editor
	/// could answer it by typing the number. Calls never had a rule: the call log and the caller lookup were company
	/// wide, and the lookup handed back the subjects of the tickets those calls were about.
	///
	/// These are EXPRESSIONS so the database applies them (no row the user may not see is ever loaded), and so a
	/// database-free test can compile the very same expression and run it over rows in memory.
	///
	/// The caller handles the unrestricted case: a null scope (manager with team, marketing, viewer) applies no filter.
	/// An EMPTY scope is not unrestricted: it sees only what was routed to its units.
	public static class CrmVisibility
	{
		/// A ticket is visible when its owner is in my scope (or it has no owner), or it is routed to one of my units.
		public static Expression<Func<CrmTicket, bool>> Ticket(List<int> scope, HashSet<int> myUnits) =>
			t => (scope.Count > 0 && (t.OwnerEmployeeId == null || scope.Contains(t.OwnerEmployeeId.Value)))
				|| (t.DepartmentId != null && myUnits.Contains(t.DepartmentId.Value));

		/// A call is visible on the same terms, read off its agent and its routing, and also when it belongs to a ticket
		/// I can see: the calls on my ticket are part of my ticket. `visibleTickets` must already be narrowed by
		/// <see cref="Ticket"/>; the query inlines it as a subquery.
		public static Expression<Func<CrmCall, bool>> Call(List<int> scope, HashSet<int> myUnits, IQueryable<CrmTicket> visibleTickets) =>
			c => (scope.Count > 0 && (c.AgentEmployeeId == null || scope.Contains(c.AgentEmployeeId.Value)))
				|| (c.DepartmentId != null && myUnits.Contains(c.DepartmentId.Value))
				|| (c.TicketId != null && visibleTickets.Any(t => t.ID == c.TicketId));
	}
}
