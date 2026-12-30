using System.Text.Json;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Context.Platform;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL SQL-205 — the drawer is counted blind and closed by a supervisor (owner 2026-12-30: «the amount in the drawer
	// is seen only by the supervisor who closes the shift»).
	//   · THE CASHIER COUNTS what is in the drawer, says how much stays in it and who takes it. No screen, answer or attribute
	//     ever carries the amount expected. From the count on the shift takes no money (HospitalShiftGuard), and the count is
	//     not edited.
	//   · THE SUPERVISOR sees the expected amount only after the count, and closes the shift - with a reason when there is a
	//     difference, which posts then and only then - or asks for the count again, saying why. Nobody reviews their own shift,
	//     and nobody sees the amounts of their own shift. For an absent cashier the supervisor counts, blind like them.
	//   · THE NEXT CASHIER takes the drawer by counting it, not told what was left in it. A gap is the supervisor's to see; it
	//     posts when the taker's shift closes.
	//   · EVERY COUNT is kept as it was entered (HospitalShiftCounts).
	// ==========================================================================================

	/// The row lock between money and the count: every payment, deposit and refund of a shift runs this first inside its own
	/// transaction. It touches the shift only while it is open and holds its row until the commit, so no money lands on a
	/// shift that was counted meanwhile, and the count waits for a receipt being written.
	public static class HospitalShiftGuard
	{
		public const string Counted = "Your drawer is counted: open a new shift before taking a payment";

		public static async Task<bool> HoldOpenAsync(CrossDbContext db, int companyId, int shiftId, CancellationToken ct = default) =>
			await db.HospitalCashierShifts.Where(s => s.ID == shiftId && s.CompanyId == companyId && s.Status == HospitalShiftStatus.Open)
				.ExecuteUpdateAsync(u => u.SetProperty(s => s.Desk, s => s.Desk), ct) == 1;
	}

	/// The rules of a counted drawer, pure (CrossBuy.Tests/HospitalCashierShiftTests).
	public static class HospitalShiftRules
	{
		/// Who sees the money of a shift: a supervisor who is not its cashier, and only once the drawer is counted.
		public static bool AmountsSeen(string status, bool ownShift) => !ownShift && (status == HospitalShiftStatus.Counted || status == HospitalShiftStatus.Closed);

		public static HospitalResult? RefuseCount(string status, IReadOnlyDictionary<decimal, int> counts)
			=> status == HospitalShiftStatus.Closed ? HospitalResult.Fail("This shift is already closed")
			: status == HospitalShiftStatus.Counted ? HospitalResult.Fail("This drawer is counted already: the supervisor reviews it")
			: counts.Any(c => c.Value < 0 || c.Key <= 0) ? HospitalResult.Fail("A count cannot be negative") : null;

		public static decimal Total(IReadOnlyDictionary<decimal, int> counts) => Math.Round(counts.Sum(c => c.Key * c.Value), 4);

		/// What stays in the drawer is within the count and has a taker.
		public static HospitalResult? RefuseLeft(decimal left, decimal counted, int? to)
			=> left < 0 || left > counted ? HospitalResult.FailAt("leftInDrawer", "What stays in the drawer is between nothing and what was counted")
			: left > 0 && to == null ? HospitalResult.FailAt("handoverTo", "Choose who takes the drawer") : null;

		public static string CountKind(string status, bool ownShift) => !ownShift ? HospitalShiftCountKind.Supervisor
			: status == HospitalShiftStatus.Recount ? HospitalShiftCountKind.Recount : HospitalShiftCountKind.Cashier;

		/// A supervisor reviews a counted shift that is not their own.
		public static HospitalResult? RefuseReview(string status, bool ownShift)
			=> ownShift ? HospitalResult.Fail("Another supervisor reviews and closes your own shift")
			: status == HospitalShiftStatus.Closed ? HospitalResult.Fail("This shift is already closed")
			: status != HospitalShiftStatus.Counted ? HospitalResult.Fail("The drawer is not counted yet") : null;

		/// The count's own difference, and what posts with it: that and the gap found when the drawer was taken over.
		public static (decimal Variance, decimal Post) Difference(decimal counted, decimal expected, decimal? takeOverGap) => (counted - expected, counted - expected + (takeOverGap ?? 0m));

		/// Either one needs the supervisor's words, even when the two cancel out.
		public static HospitalResult? RefuseReason(decimal variance, decimal? takeOverGap, string? reason)
			=> (variance != 0 || (takeOverGap ?? 0m) != 0) && string.IsNullOrWhiteSpace(reason) ? HospitalResult.FailAt("reason", "Write the reason for the difference") : null;

		/// Cash over: Dr the cash, Cr the over/short account; cash short the other way round. Nothing for no difference.
		public static IReadOnlyList<HospitalLedgerLine> Lines(decimal post, int cashAccountId, int overShortAccountId)
		{
			var abs = Math.Abs(post);
			return post == 0 ? Array.Empty<HospitalLedgerLine>()
				: post > 0 ? new[] { new HospitalLedgerLine(cashAccountId, abs, 0), new HospitalLedgerLine(overShortAccountId, 0, abs) }
				: new[] { new HospitalLedgerLine(overShortAccountId, abs, 0), new HospitalLedgerLine(cashAccountId, 0, abs) };
		}
	}

	/// A drawer left for an employee and not taken yet: whose it was and when it was counted, never how much.
	public sealed record HospitalWaitingDrawer(int ShiftId, string Desk, int FromEmployeeId, DateTime CountedAt);

	public sealed record HospitalCashPerson(int Id, string Name, string? NameEn);

	/// A shift as the supervisor sees it. Money (receipts and the expected amount) is null while the drawer is not counted and
	/// on the viewer's own shift; Variance and FloatVariance are blanked with it.
	public sealed record HospitalShiftReview(HospitalCashierShift Shift, HospitalShiftSummary? Money, decimal? Variance, IReadOnlyList<HospitalShiftCount> Counts, bool Mine, int? TakenByEmployeeId)
	{
		/// The drawer's money left for the next cashier and not taken yet.
		public bool DrawerWaits => Shift.LeftInDrawer > 0 && TakenByEmployeeId == null;
		public decimal ToTreasury => (Shift.CountedCash ?? 0) - (Shift.LeftInDrawer ?? 0);
	}

	public sealed class HospitalCashierShiftService
	{
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		private readonly IHospitalLedger _ledger;
		private readonly HospitalBillingService _billing;
		private readonly IPlatformRoleDirectory? _roles;

		public HospitalCashierShiftService(CrossDbContext db, IHospitalAccessService access, IHospitalLedger ledger, HospitalBillingService billing, IPlatformRoleDirectory? roles = null)
		{ _db = db; _access = access; _ledger = ledger; _billing = billing; _roles = roles; }

		private IQueryable<HospitalCashierShift> Shifts(BusinessContext ctx) => _db.HospitalCashierShifts.Where(s => s.CompanyId == ctx.CompanyId);
		private static string? Text(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim()[..Math.Min(300, s.Trim().Length)];

		/// The roles that take money at the cashier (HospitalActions.Bill).
		private static readonly string[] CashRoles = { HospitalRoles.HospitalAdministrator, HospitalRoles.HospitalStaff, HospitalRoles.HospitalReception, HospitalRoles.HospitalCashier };

		/// Who may take a drawer: the active employees whose role takes money; every active employee while no hospital role is
		/// configured (the module is open to them all then).
		public async Task<IReadOnlyList<HospitalCashPerson>> CashStaffAsync(BusinessContext ctx, DateTime nowUtc, CancellationToken ct = default)
		{
			int cid = ctx.CompanyId;
			bool open = await HospitalHomeAlertService.HospitalOpenAsync(_roles, cid, ct);
			return await _db.Employee.AsNoTracking().Where(e => e.EmpCompanyID == cid && e.IsActive
					&& (open || _db.Set<PlatformRoleAssignment>().Any(a => a.PrincipalId == e.ID && a.CompanyID == cid && a.Scope == EntityRegistry.ScopeHospital
						&& a.PrincipalType == PlatformPrincipalTypes.Employee && a.IsActive && (a.ValidTo == null || a.ValidTo > nowUtc) && CashRoles.Contains(a.Role))))
				.OrderBy(e => e.FullName).Select(e => new HospitalCashPerson(e.ID, e.FullName, e.FullNameEn)).ToListAsync(ct);
		}

		/// The shift the cashier works on: one sent back to be counted again comes first, else the open one.
		public async Task<HospitalCashierShift?> CurrentAsync(BusinessContext ctx, int me, CancellationToken ct = default)
			=> await Shifts(ctx).AsNoTracking().Where(s => s.CashierEmployeeId == me && (s.Status == HospitalShiftStatus.Recount || s.Status == HospitalShiftStatus.Open))
				.OrderBy(s => s.Status == HospitalShiftStatus.Recount ? 0 : 1).ThenBy(s => s.ID).FirstOrDefaultAsync(ct);

		/// The cashier's own shifts since a moment and the ones not closed yet: times and states. The amounts the supervisor
		/// saw are not read at all.
		public async Task<IReadOnlyList<HospitalCashierShift>> MineAsync(BusinessContext ctx, int me, DateTime sinceUtc, CancellationToken ct = default)
			=> await Shifts(ctx).AsNoTracking().Where(s => s.CashierEmployeeId == me && (s.OpenedAt >= sinceUtc || s.ClosedAt >= sinceUtc || s.Status != HospitalShiftStatus.Closed))
				.OrderByDescending(s => s.OpenedAt)
				.Select(s => new HospitalCashierShift { ID = s.ID, CompanyId = s.CompanyId, Desk = s.Desk, CashierEmployeeId = s.CashierEmployeeId, Status = s.Status, OpenedAt = s.OpenedAt, CountedAt = s.CountedAt, ClosedAt = s.ClosedAt, CountedCash = s.CountedCash })
				.ToListAsync(ct);

		/// The drawers left for me and not taken yet.
		public async Task<IReadOnlyList<HospitalWaitingDrawer>> WaitingForAsync(BusinessContext ctx, int me, CancellationToken ct = default)
			=> await HospitalBillingService.Waiting(Shifts(ctx).AsNoTracking(), me).OrderBy(s => s.CountedAt)
				.Select(s => new HospitalWaitingDrawer(s.ID, s.Desk, s.CashierEmployeeId, s.CountedAt!.Value)).ToListAsync(ct);

		/// Counts a drawer: the shift's cashier, or a supervisor for an absent one. `counts` maps a denomination to how many were
		/// counted; `left` stays in the drawer for `to`, the rest goes to the treasury.
		public async Task<HospitalResult> CountAsync(BusinessContext ctx, int shiftId, IReadOnlyDictionary<decimal, int> counts, decimal left, int? to, string? note, int me, DateTime nowUtc, CancellationToken ct = default)
		{
			var s = await Shifts(ctx).AsNoTracking().FirstOrDefaultAsync(x => x.ID == shiftId, ct);
			if (s == null) return HospitalResult.Fail("not_found");
			bool own = s.CashierEmployeeId == me;
			if (!await _access.CanAsync(ctx, own ? HospitalActions.Bill : HospitalActions.CashSupervise, null, ct)) return HospitalResult.Fail("forbidden");
			if (HospitalShiftRules.RefuseCount(s.Status, counts) is HospitalResult no) return no;
			decimal counted = HospitalShiftRules.Total(counts);
			left = Math.Round(left, 4);
			if (HospitalShiftRules.RefuseLeft(left, counted, to) is HospitalResult noLeft) return noLeft;
			if (left == 0) to = null;
			else if ((await CashStaffAsync(ctx, nowUtc, ct)).All(p => p.Id != to)) return HospitalResult.FailAt("handoverTo", "Choose someone who works at the cashier");
			string kind = HospitalShiftRules.CountKind(s.Status, own);
			string json = JsonSerializer.Serialize(counts.Where(c => c.Value > 0).ToDictionary(c => c.Key.ToString(System.Globalization.CultureInfo.InvariantCulture), c => c.Value));

			await using var tx = await _db.Database.BeginTransactionAsync(ct);
			// only from the state just read: two counts at once, or a review meanwhile, refuse here
			int changed = await Shifts(ctx).Where(x => x.ID == s.ID && x.Status == s.Status).ExecuteUpdateAsync(u => u
				.SetProperty(x => x.Status, HospitalShiftStatus.Counted).SetProperty(x => x.CountedAt, nowUtc).SetProperty(x => x.CountedByEmployeeId, me)
				.SetProperty(x => x.CountedCash, counted).SetProperty(x => x.CountJson, json).SetProperty(x => x.LeftInDrawer, left).SetProperty(x => x.HandoverToEmployeeId, to), ct);
			if (changed != 1) return HospitalResult.Fail("The shift changed meanwhile; open the page again");
			_db.Add(new HospitalShiftCount { CompanyId = ctx.CompanyId, ShiftId = s.ID, Kind = kind, Counted = counted, CountJson = json, At = nowUtc, ByEmployeeId = me,
				Note = kind == HospitalShiftCountKind.Recount ? s.RecountNote : Text(note) });
			await _db.SaveChangesAsync(ct);
			await tx.CommitAsync(ct);
			return HospitalResult.Success(s.ID);
		}

		private async Task<(HospitalCashierShift? Shift, HospitalResult? Refusal)> ForReviewAsync(BusinessContext ctx, int shiftId, int me, CancellationToken ct)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.CashSupervise, null, ct)) return (null, HospitalResult.Fail("forbidden"));
			var s = await Shifts(ctx).AsNoTracking().FirstOrDefaultAsync(x => x.ID == shiftId, ct);
			if (s == null) return (null, HospitalResult.Fail("not_found"));
			return (s, HospitalShiftRules.RefuseReview(s.Status, s.CashierEmployeeId == me));
		}

		/// The supervisor sends the drawer back to be counted again. Not once the next cashier has taken it.
		public async Task<HospitalResult> RecountAsync(BusinessContext ctx, int shiftId, string? note, int me, DateTime nowUtc, CancellationToken ct = default)
		{
			var (s, refusal) = await ForReviewAsync(ctx, shiftId, me, ct);
			if (refusal != null) return refusal;
			if (Text(note) is not string why) return HospitalResult.FailAt("recountNote", "Write why the drawer is counted again");
			int changed = await Shifts(ctx).Where(x => x.ID == s!.ID && x.Status == HospitalShiftStatus.Counted && !_db.HospitalCashierShifts.Any(t => t.TakenFromShiftId == x.ID))
				.ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, HospitalShiftStatus.Recount).SetProperty(x => x.RecountNote, why), ct);
			return changed == 1 ? HospitalResult.Success(s!.ID)
				: await Shifts(ctx).AnyAsync(t => t.TakenFromShiftId == s!.ID, ct) ? HospitalResult.Fail("The next cashier has taken this drawer: it can no longer be counted again")
				: HospitalResult.Fail("The shift changed meanwhile; open the page again");
		}

		/// The supervisor closes a counted shift. The difference - the count's, and the gap found when the drawer was taken over -
		/// needs a reason and posts to the cash over/short account here, once.
		public async Task<HospitalResult> CloseAsync(BusinessContext ctx, int shiftId, string? reason, int me, DateTime nowUtc, CancellationToken ct = default)
		{
			var (s, refusal) = await ForReviewAsync(ctx, shiftId, me, ct);
			if (refusal != null) return refusal;
			var money = (await _billing.ShiftSummaryAsync(ctx, s!.ID, ct))!;   // a counted shift takes no money: this no longer moves
			var (variance, post) = HospitalShiftRules.Difference(s.CountedCash!.Value, money.Expected, s.FloatVariance);
			var why = Text(reason);
			if (HospitalShiftRules.RefuseReason(variance, s.FloatVariance, why) is HospitalResult no) return no;
			var set = await _billing.SettingsAsync(ctx, ct);
			if (post != 0 && (set.CashAccountId == null || set.CashOverShortAccountId == null)) return HospitalResult.Fail("Map the cash and cash over/short accounts in billing settings");

			await using var tx = await _db.Database.BeginTransactionAsync(ct);
			int changed = await Shifts(ctx).Where(x => x.ID == s.ID && x.Status == HospitalShiftStatus.Counted && x.CountedCash == s.CountedCash).ExecuteUpdateAsync(u => u
				.SetProperty(x => x.Status, HospitalShiftStatus.Closed).SetProperty(x => x.ClosedAt, nowUtc).SetProperty(x => x.ClosedByEmployeeId, me)
				.SetProperty(x => x.ExpectedCash, money.Expected).SetProperty(x => x.Variance, variance).SetProperty(x => x.VarianceReason, why), ct);
			if (changed != 1) return HospitalResult.Fail("The shift changed meanwhile; open the page again");
			if (post != 0)
			{
				var lines = HospitalShiftRules.Lines(post, set.CashAccountId!.Value, set.CashOverShortAccountId!.Value);
				var (ok, error, entryId) = await _ledger.PostAsync(ctx, nowUtc, "فرق خزينة — " + s.Desk, "Cash over/short — " + s.Desk, "HospitalShift", s.ID, lines, ct);
				if (!ok) return HospitalResult.Fail("The ledger refused the posting: {0}", error ?? "");
				await Shifts(ctx).Where(x => x.ID == s.ID).ExecuteUpdateAsync(u => u.SetProperty(x => x.JournalEntryId, entryId), ct);
			}
			await tx.CommitAsync(ct);
			return HospitalResult.Success(s.ID);
		}

		/// The supervisor's list: every shift not closed yet, and the ones closed since a moment. Null: not a supervisor.
		public async Task<IReadOnlyList<HospitalShiftReview>?> ReviewAsync(BusinessContext ctx, int me, DateTime sinceUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.CashSupervise, null, ct)) return null;
			var rows = await Shifts(ctx).AsNoTracking().Where(s => s.Status != HospitalShiftStatus.Closed || s.ClosedAt >= sinceUtc).OrderByDescending(s => s.OpenedAt).ToListAsync(ct);
			var ids = rows.Select(r => r.ID).ToList();
			var counts = (await _db.Set<HospitalShiftCount>().AsNoTracking().Where(c => c.CompanyId == ctx.CompanyId && ids.Contains(c.ShiftId)).OrderBy(c => c.ID).ToListAsync(ct)).ToLookup(c => c.ShiftId);
			var takers = await Shifts(ctx).AsNoTracking().Where(t => t.TakenFromShiftId != null && ids.Contains(t.TakenFromShiftId.Value)).ToDictionaryAsync(t => t.TakenFromShiftId!.Value, t => t.CashierEmployeeId, ct);
			var list = new List<HospitalShiftReview>();
			foreach (var s in rows)
			{
				bool mine = s.CashierEmployeeId == me, seen = HospitalShiftRules.AmountsSeen(s.Status, mine);
				var money = seen ? await _billing.ShiftSummaryAsync(ctx, s.ID, ct) : null;
				if (!seen) { s.ExpectedCash = null; s.Variance = null; s.FloatVariance = null; s.VarianceReason = null; }
				list.Add(new HospitalShiftReview(s, money, money == null ? null : s.Variance ?? s.CountedCash - money.Expected, counts[s.ID].ToList(), mine,
					takers.TryGetValue(s.ID, out var t) ? t : null));
			}
			return list;
		}
	}
}
