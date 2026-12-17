using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;

namespace CrossBuy.BL.CrmIdentity
{
    // SYSTEM-GAPS §7 item 3: the CRM tables are under the global company filter, and five CRM doors are ANONYMOUS:
    // the public web form, web chat and the WhatsApp webhook, the booking page and its calendar feed, the CSAT
    // survey, and the unsubscribe link. Such a request has no employee, so no company is resolved and every
    // filtered table reads NOTHING (FilterCompanyId 0), and the write guard refuses every insert.
    //
    // The visitor names only a public key or token. The row that key opens (CrmWebForm, CrmChannel,
    // CrmBookingLink, CrmTicketSurvey, or the signed unsubscribe token) says which company it belongs to, so the
    // door PINS the request to that company right after the lookup. This is the storefront's arrangement, not a
    // bypass: AllowsCrossCompany stays false, the filter stays fully in force, and every explicit company
    // predicate still runs on top. Nothing is Bound and nothing is IsSystem, so no trusted-platform path opens.
    //
    // FAIL CLOSED ON A DISAGREEMENT. A signed-in employee of company A who opens company B's public page already
    // has A in the scope; the holder refuses a second company in one scope. That refusal becomes "not found"
    // rather than a request working in a tenant the filters disagree with.
    public static class CrmPublicScope
    {
        public static bool TryPin(CrossDbContext db, int companyId) => TryPin(db.CompanyScope, companyId);

        public static bool TryPin(ICompanyScopeHolder scope, int companyId)
        {
            if (companyId <= 0) return false;
            if (scope.IsResolved) return scope.CompanyId == companyId;   // same company: keep its branch as it is
            try { scope.Set(companyId, null); return true; }
            catch (InvalidOperationException) { return false; }
        }
    }
}
