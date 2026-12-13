using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Pos;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// ============================================================================================
	// FOOD SAFETY (HACCP) — the kitchen's daily checks, logged.
	//
	// The expiry engine already stops a date-expired batch being sold. Food safety is the OTHER
	// half the inspector asks for: were the fridges cold this morning, was the hot food hot, was
	// the station cleaned. None of it touches stock or GL — it is a time-series of readings against
	// a fixed catalogue of checks, each with the temperature band it must sit in.
	//
	// The CATALOGUE is in code on purpose (like the hypermarket capability list): the set of checks
	// a kitchen runs is a product decision, not customer data, and a band typed into a row is a band
	// nobody can see is wrong. A reading is PASS when it sits inside its band; a task check passes by
	// being done. "DUE" is the honest third state — not logged yet today — and it is the one the
	// board leads with, because a missing check is the failure an inspector writes up.
	// ============================================================================================
	public enum FoodCheckKind { Temperature, Task }

	public sealed record FoodCheckpoint(string Key, string Ar, string En, FoodCheckKind Kind,
		decimal? Min, decimal? Max, string? Unit, string Icon);

	public sealed class FoodCheckStatus
	{
		public FoodCheckpoint Check { get; init; } = default!;
		public int CountToday { get; init; }
		public int FailToday { get; init; }
		public decimal? LastReading { get; init; }
		public DateTime? LastAt { get; init; }
		public bool Logged => CountToday > 0;
		public bool Failing => FailToday > 0;
		// Due = nothing logged yet today; Fail = a reading today was out of band; else Ok.
		public string State => !Logged ? "Due" : (Failing ? "Fail" : "Ok");
	}

	public sealed class FoodSafetyBoard
	{
		public IReadOnlyList<FoodCheckStatus> Checks { get; init; } = System.Array.Empty<FoodCheckStatus>();
		public int Due => Checks.Count(c => c.State == "Due");
		public int Failing => Checks.Count(c => c.State == "Fail");
		public int Ok => Checks.Count(c => c.State == "Ok");
		public int Total => Checks.Count;
	}

	public interface IFoodSafetyService
	{
		IReadOnlyList<FoodCheckpoint> Catalog { get; }
		FoodCheckpoint? Find(string key);
		bool PassesBand(FoodCheckpoint c, decimal? reading);
		Task<FoodSafetyBoard> TodayAsync(int companyId, int? branchId, DateTime localNow, CancellationToken ct = default);
		Task<IReadOnlyList<FoodSafetyLog>> RecentAsync(int companyId, int? branchId, int take, CancellationToken ct = default);
		Task<(bool ok, string? error)> LogAsync(int companyId, int? branchId, string checkpoint,
			string? area, decimal? reading, string? notes, string? userId, CancellationToken ct = default);
	}

	public sealed class FoodSafetyService : IFoodSafetyService
	{
		private readonly CrossDbContext _db;
		public FoodSafetyService(CrossDbContext db) => _db = db;

		// The fixed set of checks. Bands are the ordinary UK/EHO-style kitchen numbers in °C.
		public IReadOnlyList<FoodCheckpoint> Catalog { get; } = new List<FoodCheckpoint>
		{
			new("fridge",      "ثلاجة",            "Refrigerator",       FoodCheckKind.Temperature, 0m,  5m,   "°C", "ki-abstract-26"),
			new("freezer",     "فريزر",            "Freezer",            FoodCheckKind.Temperature, -22m,-15m,  "°C", "ki-abstract-25"),
			new("hothold",     "حفظ ساخن",         "Hot holding",        FoodCheckKind.Temperature, 63m, null, "°C", "ki-cup"),
			new("colddisplay", "عرض مبرّد",         "Chilled display",    FoodCheckKind.Temperature, 0m,  8m,   "°C", "ki-shop"),
			new("delivery",    "فحص الاستلام",      "Goods-in check",     FoodCheckKind.Temperature, 0m,  8m,   "°C", "ki-truck"),
			new("cleaning",    "نظافة وتعقيم",      "Cleaning & sanitising", FoodCheckKind.Task,     null,null, null, "ki-trash"),
			new("handwash",    "غسيل الأيدي",       "Handwashing",        FoodCheckKind.Task,        null,null, null, "ki-drop"),
		};

		public FoodCheckpoint? Find(string key) => Catalog.FirstOrDefault(c => c.Key == key);

		public bool PassesBand(FoodCheckpoint c, decimal? reading)
		{
			if (c.Kind == FoodCheckKind.Task) return true;      // doing the task is the pass
			if (reading == null) return false;                   // a temperature check with no number is not a pass
			if (c.Min != null && reading < c.Min) return false;
			if (c.Max != null && reading > c.Max) return false;
			return true;
		}

		public async Task<FoodSafetyBoard> TodayAsync(int companyId, int? branchId, DateTime localNow, CancellationToken ct = default)
		{
			var dayStart = localNow.Date;
			var dayEnd = dayStart.AddDays(1);
			var rows = await _db.Set<FoodSafetyLog>().AsNoTracking()
				.Where(l => l.CompanyID == companyId
					&& (branchId == null || l.BranchId == branchId)
					&& l.RecordedAt >= dayStart && l.RecordedAt < dayEnd)
				.Select(l => new { l.Checkpoint, l.Reading, l.Pass, l.RecordedAt })
				.ToListAsync(ct);

			var checks = Catalog.Select(c =>
			{
				var mine = rows.Where(r => r.Checkpoint == c.Key).OrderByDescending(r => r.RecordedAt).ToList();
				var last = mine.FirstOrDefault();
				return new FoodCheckStatus
				{
					Check = c,
					CountToday = mine.Count,
					FailToday = mine.Count(r => !r.Pass),
					LastReading = last?.Reading,
					LastAt = last?.RecordedAt
				};
			}).ToList();

			return new FoodSafetyBoard { Checks = checks };
		}

		public async Task<IReadOnlyList<FoodSafetyLog>> RecentAsync(int companyId, int? branchId, int take, CancellationToken ct = default)
		{
			if (take < 1) take = 20; else if (take > 200) take = 200;
			return await _db.Set<FoodSafetyLog>().AsNoTracking()
				.Where(l => l.CompanyID == companyId && (branchId == null || l.BranchId == branchId))
				.OrderByDescending(l => l.RecordedAt)
				.Take(take)
				.ToListAsync(ct);
		}

		public async Task<(bool ok, string? error)> LogAsync(int companyId, int? branchId, string checkpoint,
			string? area, decimal? reading, string? notes, string? userId, CancellationToken ct = default)
		{
			var c = Find(checkpoint);
			if (c == null) return (false, "unknown-check");
			if (c.Kind == FoodCheckKind.Temperature && reading == null) return (false, "reading-required");

			var pass = PassesBand(c, reading);
			_db.Set<FoodSafetyLog>().Add(new FoodSafetyLog
			{
				CompanyID = companyId,
				BranchId = branchId,
				Checkpoint = c.Key,
				Area = string.IsNullOrWhiteSpace(area) ? null : area.Trim(),
				Reading = c.Kind == FoodCheckKind.Temperature ? reading : null,
				Unit = c.Unit,
				Pass = pass,
				Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
				RecordedBy = userId,
				RecordedAt = DateTime.Now
			});
			await _db.SaveChangesAsync(ct);
			return (true, null);
		}
	}
}
