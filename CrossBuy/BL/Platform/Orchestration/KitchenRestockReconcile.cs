using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Platform.Orchestration
{
	// =============================================================================================
	// A KITCHEN SHORTAGE CLOSES ITSELF WHEN THE SHELF IS FILLED  (Tasks hub, auto-done)
	//
	// KitchenShortageRule opens «نقص مكوّن في المطبخ» per item + warehouse + day; until now it was closed only by hand, so a
	// shortage restocked an hour later still sat open and turned overdue. This pass reads (never writes) stock:
	//   * an INBOUND movement (Direction +1, QtyBase > 0) of that item into that warehouse posted at or after the task opened, AND
	//   * the warehouse's StockBalance for the item is above zero now
	// → the task is complete. The restock is the work: credited to the movement's author when CreatedBy names an employee of
	// the same company (an employee id, or the employee's UserId); otherwise closed uncounted (most inbound rows carry no
	// author, and a guessed name would be a false history). StockService untouched.
	// =============================================================================================
	public sealed record KitchenRestockResult(int Closed);

	public static class KitchenRestockReconcile
	{
		public const string Restocked = EntityRegistry.Item + ".KitchenRestocked";
		public const int MaxPerPass = 300;

		public sealed record RestockedPayload(int WarehouseId, DateTime Day);

		public static async Task<KitchenRestockResult> RunAsync(CrossDbContext db, ITaskOrchestrationService orchestration, int companyId,
			Func<DateTime>? clock = null, CancellationToken ct = default)
		{
			if (companyId <= 0) return new(0);
			DateTime now = (clock ?? (() => DateTime.UtcNow))();
			string b = $"{TaskApprovalProjectionKeys.Prefix}{KitchenShortageRule.Rule}:";

			var open = await (from l in db.TaskAutoLogs.AsNoTracking()
							  join t in db.TaskItems.AsNoTracking() on l.TaskId equals t.ID
							  where l.CompanyId == companyId && t.CompanyId == companyId && l.RuleKey.StartsWith(b) && t.Status != TaskStatuses.Done
							  orderby t.ID
							  select new { l.RuleKey, t.CreatedAt }).Take(MaxPerPass).ToListAsync(ct);

			int closed = 0;
			foreach (var o in open)
			{
				var parts = o.RuleKey[b.Length..].Split(':');
				if (parts.Length != 3 || !int.TryParse(parts[0], out int wh) || !int.TryParse(parts[1], out int item)
					|| !DateTime.TryParseExact(parts[2], "yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture,
						System.Globalization.DateTimeStyles.None, out var day)) continue;

				DateTime since = o.CreatedAt;
				var inbound = await db.StockMovements.AsNoTracking()
					.Where(m => m.CompanyID == companyId && m.ItemId == item && m.WarehouseId == wh && m.Direction == 1 && m.QtyBase > 0
						&& m.CreatedAt != null && m.CreatedAt >= since)
					.OrderBy(m => m.CreatedAt).ThenBy(m => m.ID)
					.Select(m => new { m.CreatedBy, m.CreatedAt }).FirstOrDefaultAsync(ct);
				if (inbound == null) continue;
				decimal onHand = await db.StockBalances.AsNoTracking()
					.Where(x => x.CompanyID == companyId && x.ItemId == item && x.WarehouseId == wh)
					.SumAsync(x => (decimal?)x.QtyOnHand, ct) ?? 0m;
				if (onHand <= 0) continue;   // something came in but the shelf is empty again: still short

				int? by = await AuthorAsync(db, companyId, inbound.CreatedBy, ct);
				await orchestration.ProjectAsync(StateReconcileKit.Envelope(companyId, EntityRegistry.Item, item, Restocked, by,
					inbound.CreatedAt ?? now, new RestockedPayload(wh, day)), ct);
				closed++;
			}
			return new(closed);
		}

		/// The movement's CreatedBy as an employee of THIS company: an employee id, or an employee's UserId. Anything else: null.
		internal static async Task<int?> AuthorAsync(CrossDbContext db, int companyId, string? createdBy, CancellationToken ct)
		{
			if (string.IsNullOrWhiteSpace(createdBy)) return null;
			string v = createdBy.Trim();
			if (int.TryParse(v, out int id) && id > 0)
				return await db.Employee.AsNoTracking().AnyAsync(e => e.ID == id && e.EmpCompanyID == companyId, ct) ? id : null;
			var byUser = await db.Employee.AsNoTracking().Where(e => e.UserId == v && e.EmpCompanyID == companyId)
				.Select(e => (int?)e.ID).ToListAsync(ct);
			return byUser.Count == 1 ? byUser[0] : null;
		}
	}
}
