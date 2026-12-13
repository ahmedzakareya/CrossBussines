using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.Models.Context;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// MY LEAVES (People › Leaves), read aloud: what I have left, what I am waiting on, and whose
	// requests are waiting on ME.
	//
	// SELF-SERVICE, SO THE AUTHORITY IS ABOUT THE CALLER. The screen is every employee's own, and HR
	// answers its self-service right ("employee-request") only about yourself — see PageAuthority. The
	// figures are the screen's own: balances from ILeaveDashboardService.BuildAsync, the same call the
	// People dashboard makes; the approvals are the rows whose CURRENT step is mine, which is exactly
	// what the screen's «awaiting my decision» list shows and the only rows the workflow lets me decide.
	// =================================================================================================
	public sealed class HrLeavesPage : IPageAi
	{
		public const string PageKey = "hr.leaves";
		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public HrLeavesPage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeHr;
		public string Action => PageAuthority.Self(HrActions.EmployeeRequest);
		public AskText Title => AskText.Of("إجازاتي", "My leaves");
		private static Screen Me => Screen.At("People", "Leaves");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		private static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		private static string N(int v) => v.ToString(CultureInfo.InvariantCulture);

		/// One pending decision of mine — shared with the decide act, so the report and the act can never
		/// disagree about which requests are waiting.
		internal sealed record Waiting(int Id, int EmployeeId, string Name, string? NameEn, string? Photo,
			string Type, string? TypeEn, DateTime Start, DateTime End, int Days)
		{
			public string Shown(bool ar) => ar || string.IsNullOrWhiteSpace(NameEn) ? Name : NameEn!;
			public string TypeShown(bool ar) => ar || string.IsNullOrWhiteSpace(TypeEn) ? Type : TypeEn!;
			public string Span(bool ar) => LeaveRange.Shown(Start, End, ar);
		}

		internal static async Task<List<Waiting>> WaitingOnAsync(CrossDbContext db, int me, int companyId, CancellationToken ct)
		{
			var rows = await (from r in db.LeaveRequests.AsNoTracking()
							  where r.Status == 0 && r.CurrentApproverEmployeeID == me && r.EmployeeID != me
							  join e in db.Employee.AsNoTracking() on r.EmployeeID equals e.ID
							  where e.EmpCompanyID == companyId
							  join t in db.LeaveTypes.AsNoTracking() on r.LeaveTypeID equals t.ID into tj
							  from t in tj.DefaultIfEmpty()
							  orderby r.StartDate, r.ID
							  select new { r.ID, r.EmployeeID, e.FullName, e.FullNameEn, e.ProfileImage,
								  TAr = t == null ? "" : t.NameAr, TEn = t == null ? null : t.NameEn, r.StartDate, r.EndDate, r.Days })
							 .ToListAsync(ct);
			return rows.Select(x => new Waiting(x.ID, x.EmployeeID, x.FullName ?? "", x.FullNameEn,
				EmployeePhotos.Web(x.ProfileImage), (x.TAr ?? "").Trim(), x.TEn?.Trim(), x.StartDate, x.EndDate, x.Days)).ToList();
		}

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx?.EmployeeId is not int me || me <= 0)
				return PageReport.Refuse(AskRefusal.NoCompany, AskText.Of("لا يوجد موظف مرتبط بهذا الحساب.", "No employee is linked to this account."));

			var db = _sp.GetRequiredService<CrossDbContext>();
			var dash = await _sp.GetRequiredService<ILeaveDashboardService>().BuildAsync(me);
			var waiting = await WaitingOnAsync(db, me, scope.CompanyId, ct);
			bool ar = IsAr;

			var figures = new List<PageFigure>
			{
				new("mine", AskText.Of("طلباتي المعلّقة", "My pending requests"), N(dash.MyPending)),
				new("approvals", AskText.Of("بانتظار قراري", "Awaiting my decision"), N(waiting.Count), waiting.Count > 0),
			};
			foreach (var b in dash.Balances.Where(b => b.Entitlement > 0).Take(4))
				figures.Add(new("bal" + N(b.LeaveTypeId),
					AskText.Of("المتبقي — " + (b.NameAr ?? "").Trim(), "Left — " + DisplayName.Or(b.NameEn, b.NameAr ?? "")),
					N(Math.Max(0, b.Remaining))));

			// THE ANNUAL BALANCE IS THE ONE PEOPLE MEAN. Picking the largest entitlement opened the report with
			// "sick leave: 72 of 75" (measured) — a true figure nobody asked about. The type whose name says
			// annual comes first; the largest only when no type says so.
			// scored by how many of its two names say so: a type whose names disagree (the data has one,
			// Arabic «إجازة سنوية», English "sick leave") ranks below one whose names agree
			int SaysAnnual(LeaveBalanceRow b) =>
				(ArabicText.Fold(b.NameAr ?? "").Contains("سنوي") ? 1 : 0) + ((b.NameEn ?? "").Contains("annual", StringComparison.OrdinalIgnoreCase) ? 1 : 0);
			var annual = dash.Balances.Where(b => b.Entitlement > 0)
				.OrderByDescending(SaysAnnual).ThenByDescending(b => b.Entitlement).FirstOrDefault();
			AskText spoken = AskText.Of(
				(annual == null ? "لا رصيد إجازات مسجَّل لك." : $"المتبقي من {(annual.NameAr ?? "").Trim()}: {N(Math.Max(0, annual.Remaining))} من {N(annual.Entitlement)}.")
					+ (waiting.Count > 0 ? $" طلبات بانتظار قرارك: {N(waiting.Count)}." : " لا طلبات بانتظار قرارك."),
				(annual == null ? "No leave balance is recorded for you." : $"{DisplayName.Or(annual.NameEn, annual.NameAr ?? "")}: {N(Math.Max(0, annual.Remaining))} of {N(annual.Entitlement)} left.")
					+ (waiting.Count > 0 ? $" {N(waiting.Count)} request(s) await your decision." : " Nothing awaits your decision."));

			return new PageReport
			{
				Answered = true,
				Spoken = spoken,
				Figures = figures,
				Findings = waiting.Take(5).Select(w => new PageFinding(AskText.Of(
					$"{w.Name} — {w.Type} — {w.Span(true)} (أيام العمل: {N(w.Days)})",
					$"{w.Shown(false)} — {w.TypeShown(false)} — {w.Span(false)} ({N(w.Days)} working day(s))"))).ToList(),
			};
		}
	}
}
