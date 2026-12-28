using System.Globalization;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL sg115 — expressed breast milk, from the mother's bag to the baby's cot (EMRAM stage 7: human milk scanned at
	// the bedside). The rules are pure; the service reads, checks and writes. See HospitalMilkBags.cs for the record.
	// ==========================================================================================
	public sealed class HospitalMilkBagInput
	{
		public DateTime? ExpressedAt { get; set; }   // ward time
		public int? VolumeMl { get; set; }
		public string? Storage { get; set; }
	}

	public sealed class HospitalMilkFeedInput
	{
		public string? Wristband { get; set; }   // the baby's band
		public string? BagCode { get; set; }     // the bag's label
		public int? FedMl { get; set; }
		public string? Reason { get; set; }      // why the scan cannot be made
	}

	public sealed class HospitalMilkDiscardInput { public string? Reason { get; set; } }

	public sealed class HospitalMilkSettingsInput
	{
		public int? FridgeHours { get; set; }
		public int? FreezerDays { get; set; }
		public int? ThawedHours { get; set; }
	}

	/// The company's hours (Own = a saved row; else the defaults).
	public sealed record HospitalMilkLimits(int FridgeHours, int FreezerDays, int ThawedHours, bool Own);

	/// A bag as the board shows it: times in ward time; Past = its use-by has passed.
	public sealed record HospitalMilkBagView(int Id, string BagNo, string MotherMrn, int VolumeMl, string Storage, DateTime ExpressedAt, DateTime UseBy, bool Past, double HoursLeft);

	/// A feed given without the scan, with the reason the nurse wrote, who and when (ward time).
	public sealed record HospitalMilkOverrideView(string? BagNo, string Reason, string? By, string? ByEn, DateTime At);

	/// A bag kept on the unit, for the ward assistant: its baby, how it is kept, its use-by (ward time).
	public sealed record HospitalMilkKept(string BagNo, string Baby, string? BabyEn, string BabyMrn, string Storage, DateTime UseBy, bool Past, double HoursLeft);

	/// The unit's bags still kept (soonest use-by first) and the feeds given without the scan in the last days.
	public sealed record HospitalMilkUnit(IReadOnlyList<HospitalMilkKept> Kept, int Overrides);

	public sealed record HospitalMilkBaby(IReadOnlyList<HospitalMilkBagView> Bags, IReadOnlyList<HospitalMilkOverrideView> Overrides);

	public static class HospitalMilkRules
	{
		public const string Prefix = "EBM-";
		public const int DefaultFridgeHours = 48, MinFridgeHours = 1, MaxFridgeHours = 96;
		public const int DefaultFreezerDays = 90, MinFreezerDays = 1, MaxFreezerDays = 365;
		public const int DefaultThawedHours = 24, MinThawedHours = 1, MaxThawedHours = 24;
		public const int MaxVolumeMl = 500, ReasonMin = 5, ReasonMax = 300;
		/// The board lists the feeds given without a scan over this many days.
		public const int OverrideDays = 7;

		public const string NoTables = "The breast-milk record is not set up on this database yet";
		public const string NoMother = "Only a mother's own milk is registered here, and this baby has no mother in the record. Donor milk is not supported yet";
		public const string NeedExpressedAt = "Enter when the milk was expressed";
		public const string ExpressedInFuture = "The milk cannot be expressed in the future";
		public const string VolumeRange = "The volume is 1 to {0} mL";
		public const string NeedStorage = "Choose how the bag is kept";
		public const string AlreadyPast = "This milk is already past its use-by ({0}): it is not registered";
		public const string WasFed = "This bag was already fed";
		public const string WasDiscarded = "This bag was discarded";
		public const string ThawedNeverFrozen = "A thawed bag is never frozen again";
		public const string AlreadyFrozen = "This bag is already frozen";
		public const string OnlyFrozenThawed = "Only a frozen bag is thawed";
		public const string PastUseBy = "This milk passed its use-by at {0}: discard it";
		public const string FeedFrozen = "Thaw the bag before it is fed";
		public const string FeedPast = "This milk passed its use-by at {0}: do not feed it";
		public const string FedRange = "The volume fed is 1 to {0} mL, what the bag holds";
		public const string WrongMother = "This milk is another mother's: stop and put it aside";
		public const string WrongBag = "This label is not the chosen bag: stop and check the label";
		public const string ScanOrReason = "Scan the baby's band and the bag's label, or write why they cannot be scanned";
		public const string DiscardReason = "Write why the bag is discarded (5 to 300 characters)";
		public const string FridgeRange = "The fridge hours are {0} to {1}";
		public const string FreezerRange = "The freezer days are {0} to {1}";
		public const string ThawedRange = "The thawed hours are {0} to {1}";

		/// When a bag must be used by, from how it is kept: in the fridge and frozen, from expression; thawed, from the thaw
		/// (the clock starts again on the thawed hours).
		public static DateTime UseBy(string storage, DateTime expressedAt, DateTime? thawedAt, HospitalMilkLimits l) => storage switch
		{
			HospitalMilkStorage.Frozen => expressedAt.AddDays(l.FreezerDays),
			HospitalMilkStorage.Thawed => (thawedAt ?? expressedAt).AddHours(l.ThawedHours),
			_ => expressedAt.AddHours(l.FridgeHours),
		};

		public static bool Past(DateTime useByUtc, DateTime nowUtc) => nowUtc >= useByUtc;

		/// Why a bag cannot be registered, or null. Times in UTC.
		public static HospitalResult? RegisterRefusal(HospitalMilkBagInput i, DateTime? expressedUtc, DateTime nowUtc, HospitalMilkLimits l)
		{
			if (expressedUtc == null) return HospitalResult.FailAt("expressedAt", NeedExpressedAt);
			if (expressedUtc > nowUtc.AddMinutes(5)) return HospitalResult.FailAt("expressedAt", ExpressedInFuture);
			if (i.VolumeMl is not (>= 1 and <= MaxVolumeMl)) return HospitalResult.FailAt("volumeMl", VolumeRange, MaxVolumeMl);
			if (string.IsNullOrEmpty(i.Storage) || !HospitalMilkStorage.AtRegistration.Contains(i.Storage)) return HospitalResult.FailAt("storage", NeedStorage);
			var useBy = UseBy(i.Storage, expressedUtc.Value, null, l);
			if (Past(useBy, nowUtc)) return HospitalResult.FailAt("expressedAt", AlreadyPast, Ward(useBy));
			return null;
		}

		/// A bag that is no longer kept: fed or discarded.
		public static string? Gone(string status) => status switch { HospitalMilkBagStatus.Fed => WasFed, HospitalMilkBagStatus.Discarded => WasDiscarded, _ => null };

		/// Why a bag cannot be frozen, or null: a thawed bag is never frozen again.
		public static string? FreezeRefusal(HospitalMilkBag b, DateTime nowUtc) =>
			Gone(b.Status) ?? (b.Storage == HospitalMilkStorage.Thawed ? ThawedNeverFrozen : b.Storage == HospitalMilkStorage.Frozen ? AlreadyFrozen : Past(b.UseBy, nowUtc) ? PastUseBy : null);

		public static string? ThawRefusal(HospitalMilkBag b, DateTime nowUtc) =>
			Gone(b.Status) ?? (b.Storage != HospitalMilkStorage.Frozen ? OnlyFrozenThawed : Past(b.UseBy, nowUtc) ? PastUseBy : null);

		/// The bag-side refusal of a feed, before any scan: gone, frozen, past its use-by, or a volume it does not hold.
		public static HospitalResult? FeedRefusal(HospitalMilkBag b, int? fedMl, DateTime nowUtc)
		{
			if (Gone(b.Status) is string gone) return HospitalResult.Fail(gone);
			if (b.Storage == HospitalMilkStorage.Frozen) return HospitalResult.Fail(FeedFrozen);
			if (Past(b.UseBy, nowUtc)) return HospitalResult.Fail(FeedPast, Ward(b.UseBy));
			if (fedMl is not int f || f < 1 || f > b.VolumeMl) return HospitalResult.FailAt("fedMl", FedRange, b.VolumeMl);
			return null;
		}

		/// The scan's verdict, or null when the band is the baby's and the label the chosen bag. A label of another bag
		/// is said as another mother's milk when it is one.
		public static string? ScanRefusal(string babyMrn, string bagNo, string wristband, string bagCode, bool labelIsAnotherMothers) =>
			!HospitalBedsideScanRules.WristbandMatches(wristband, babyMrn) ? HospitalBedsideScanRules.WrongPatient
			: HospitalBedsideScanRules.Same(bagCode, bagNo) ? null
			: labelIsAnotherMothers ? WrongMother : WrongBag;

		/// The day's feed type once expressed milk is added: none or expressed stays expressed, anything else becomes mixed.
		public static string FeedTypeAfter(string? current) =>
			current is null or HospitalNicuFeed.Expressed ? HospitalNicuFeed.Expressed : HospitalNicuFeed.Mixed;

		public static string? SettingsRefusalField(HospitalMilkSettingsInput i) =>
			i.FridgeHours is not (>= MinFridgeHours and <= MaxFridgeHours) ? "fridgeHours"
			: i.FreezerDays is not (>= MinFreezerDays and <= MaxFreezerDays) ? "freezerDays"
			: i.ThawedHours is not (>= MinThawedHours and <= MaxThawedHours) ? "thawedHours" : null;

		public static HospitalResult? SettingsRefusal(HospitalMilkSettingsInput i) => SettingsRefusalField(i) switch
		{
			"fridgeHours" => HospitalResult.FailAt("fridgeHours", FridgeRange, MinFridgeHours, MaxFridgeHours),
			"freezerDays" => HospitalResult.FailAt("freezerDays", FreezerRange, MinFreezerDays, MaxFreezerDays),
			"thawedHours" => HospitalResult.FailAt("thawedHours", ThawedRange, MinThawedHours, MaxThawedHours),
			_ => null,
		};

		/// A reason as kept: control and format characters out, trimmed.
		public static string Clean(string? s) => new string((s ?? "").Where(c => !char.IsControl(c) && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.Format).ToArray()).Trim();

		public static string Ward(DateTime utc) => HospitalNursingService.UtcToWard(utc).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

		public static string NextNo(IEnumerable<string> issued)
		{
			int max = 0;
			foreach (var n in issued) if (n.StartsWith(Prefix, StringComparison.Ordinal) && int.TryParse(n.AsSpan(Prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var v) && v > max) max = v;
			return Prefix + (max + 1).ToString("000000", CultureInfo.InvariantCulture);
		}
	}

	public sealed class HospitalMilkService
	{
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		public HospitalMilkService(CrossDbContext db, IHospitalAccessService access) { _db = db; _access = access; }

		private static bool Missing(Microsoft.Data.SqlClient.SqlException ex) => ex.Number is 207 or 208;
		private IQueryable<HospitalMilkBag> Bags(int co) => _db.Set<HospitalMilkBag>().Where(x => x.CompanyId == co);

		public async Task<HospitalMilkLimits> LimitsAsync(int companyId, CancellationToken ct = default)
		{
			try
			{
				var s = await _db.Set<HospitalMilkSettings>().AsNoTracking().FirstOrDefaultAsync(x => x.CompanyId == companyId, ct);
				if (s != null) return new(s.FridgeHours, s.FreezerDays, s.ThawedHours, true);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { }
			return new(HospitalMilkRules.DefaultFridgeHours, HospitalMilkRules.DefaultFreezerDays, HospitalMilkRules.DefaultThawedHours, false);
		}

		public async Task<HospitalResult> SaveSettingsAsync(BusinessContext ctx, HospitalMilkSettingsInput i, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Manage, null, ct)) return HospitalResult.Fail("forbidden");
			if (HospitalMilkRules.SettingsRefusal(i) is { } bad) return bad;
			try
			{
				var row = await _db.Set<HospitalMilkSettings>().FirstOrDefaultAsync(x => x.CompanyId == ctx.CompanyId, ct);
				if (row == null) _db.Add(row = new HospitalMilkSettings { CompanyId = ctx.CompanyId });
				row.FridgeHours = i.FridgeHours!.Value; row.FreezerDays = i.FreezerDays!.Value; row.ThawedHours = i.ThawedHours!.Value;
				row.UpdatedAt = nowUtc; row.UpdatedByEmployeeId = employeeId;
				await _db.SaveChangesAsync(ct);
				return HospitalResult.Success();
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalMilkRules.NoTables); }
			catch (DbUpdateException) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalNursingService.ConcurrentChange); }
		}

		/// A bag of the mother's milk for her baby in the neonatal unit (the baby's open admission). A baby with no mother
		/// in the record is refused: donor milk is not supported yet.
		public async Task<HospitalResult> RegisterAsync(BusinessContext ctx, int admissionId, HospitalMilkBagInput i, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Admit, null, ct)) return HospitalResult.Fail("forbidden");
			var a = await _db.HospitalAdmissions.AsNoTracking().FirstOrDefaultAsync(x => x.ID == admissionId && x.CompanyId == ctx.CompanyId, ct);
			if (a == null) return HospitalResult.Fail("not_found");
			if (a.Status != HospitalAdmissionStatus.Active) return HospitalResult.Fail("This admission is already discharged");
			var birth = await _db.Set<HospitalBirth>().AsNoTracking().Where(b => b.CompanyId == ctx.CompanyId && b.NewbornPatientId == a.PatientId && b.VoidedAt == null)
				.OrderByDescending(b => b.ID).FirstOrDefaultAsync(ct);
			if (birth == null) return HospitalResult.Fail(HospitalMilkRules.NoMother);
			var limits = await LimitsAsync(ctx.CompanyId, ct);
			DateTime? expressedUtc = i.ExpressedAt is DateTime e ? HospitalNursingService.WardToUtc(e) : null;
			if (HospitalMilkRules.RegisterRefusal(i, expressedUtc, nowUtc, limits) is { } bad) return bad;
			try
			{
				var issued = await Bags(ctx.CompanyId).AsNoTracking().Select(x => x.BagNo).ToListAsync(ct);
				var bag = new HospitalMilkBag
				{
					CompanyId = ctx.CompanyId, BagNo = HospitalMilkRules.NextNo(issued), MotherPatientId = birth.MotherPatientId, BabyPatientId = a.PatientId, BirthId = birth.ID,
					ExpressedAt = expressedUtc!.Value, VolumeMl = i.VolumeMl!.Value, Storage = i.Storage!, FrozenAt = i.Storage == HospitalMilkStorage.Frozen ? expressedUtc : null,
					UseBy = HospitalMilkRules.UseBy(i.Storage!, expressedUtc.Value, null, limits), Status = HospitalMilkBagStatus.Stored, CreatedAt = nowUtc, CreatedByEmployeeId = employeeId,
				};
				_db.Add(bag);
				await _db.SaveChangesAsync(ct);
				return HospitalResult.Success(bag.ID);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalMilkRules.NoTables); }
			catch (DbUpdateException) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalNursingService.ConcurrentChange); }
		}

		private async Task<HospitalMilkBag?> BagAsync(BusinessContext ctx, int bagId, CancellationToken ct) =>
			await Bags(ctx.CompanyId).FirstOrDefaultAsync(x => x.ID == bagId, ct);

		/// Fridge to freezer. A thawed bag is never frozen again.
		public async Task<HospitalResult> FreezeAsync(BusinessContext ctx, int bagId, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Admit, null, ct)) return HospitalResult.Fail("forbidden");
			try
			{
				var b = await BagAsync(ctx, bagId, ct);
				if (b == null) return HospitalResult.Fail("not_found");
				if (HospitalMilkRules.FreezeRefusal(b, nowUtc) is string why) return why == HospitalMilkRules.PastUseBy ? HospitalResult.Fail(why, HospitalMilkRules.Ward(b.UseBy)) : HospitalResult.Fail(why);
				var limits = await LimitsAsync(ctx.CompanyId, ct);
				b.Storage = HospitalMilkStorage.Frozen; b.FrozenAt = nowUtc; b.UseBy = HospitalMilkRules.UseBy(HospitalMilkStorage.Frozen, b.ExpressedAt, null, limits);
				await _db.SaveChangesAsync(ct);
				return HospitalResult.Success(b.ID);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalMilkRules.NoTables); }
			catch (DbUpdateException) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalNursingService.ConcurrentChange); }
		}

		/// Freezer to thawed: the use-by starts again from now on the thawed hours.
		public async Task<HospitalResult> ThawAsync(BusinessContext ctx, int bagId, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Admit, null, ct)) return HospitalResult.Fail("forbidden");
			try
			{
				var b = await BagAsync(ctx, bagId, ct);
				if (b == null) return HospitalResult.Fail("not_found");
				if (HospitalMilkRules.ThawRefusal(b, nowUtc) is string why) return why == HospitalMilkRules.PastUseBy ? HospitalResult.Fail(why, HospitalMilkRules.Ward(b.UseBy)) : HospitalResult.Fail(why);
				var limits = await LimitsAsync(ctx.CompanyId, ct);
				b.Storage = HospitalMilkStorage.Thawed; b.ThawedAt = nowUtc; b.UseBy = HospitalMilkRules.UseBy(HospitalMilkStorage.Thawed, b.ExpressedAt, nowUtc, limits);
				await _db.SaveChangesAsync(ct);
				return HospitalResult.Success(b.ID);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalMilkRules.NoTables); }
			catch (DbUpdateException) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalNursingService.ConcurrentChange); }
		}

		public async Task<HospitalResult> DiscardAsync(BusinessContext ctx, int bagId, HospitalMilkDiscardInput i, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Admit, null, ct)) return HospitalResult.Fail("forbidden");
			var reason = HospitalMilkRules.Clean(i.Reason);
			if (reason.Length < HospitalMilkRules.ReasonMin || reason.Length > HospitalMilkRules.ReasonMax) return HospitalResult.FailAt("discardReason", HospitalMilkRules.DiscardReason);
			try
			{
				var b = await BagAsync(ctx, bagId, ct);
				if (b == null) return HospitalResult.Fail("not_found");
				if (HospitalMilkRules.Gone(b.Status) is string gone) return HospitalResult.Fail(gone);
				b.Status = HospitalMilkBagStatus.Discarded; b.DiscardedAt = nowUtc; b.DiscardReason = reason; b.DiscardedByEmployeeId = employeeId;
				await _db.SaveChangesAsync(ct);
				return HospitalResult.Success(b.ID);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalMilkRules.NoTables); }
			catch (DbUpdateException) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalNursingService.ConcurrentChange); }
		}

		/// The feed at the cot: the baby's band and the bag's label scanned, or the reason they cannot be. A refused scan is
		/// kept (a near miss) and nothing else changes. Fed: the bag is closed, the scan kept with the nurse and the time, and
		/// the volume added to the baby's day in the neonatal record - in one save.
		public async Task<HospitalResult> FeedAsync(BusinessContext ctx, int bagId, HospitalMilkFeedInput i, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Admit, null, ct)) return HospitalResult.Fail("forbidden");
			try
			{
				var b = await BagAsync(ctx, bagId, ct);
				if (b == null) return HospitalResult.Fail("not_found");
				var a = await _db.HospitalAdmissions.AsNoTracking().Where(x => x.CompanyId == ctx.CompanyId && x.PatientId == b.BabyPatientId && x.Status == HospitalAdmissionStatus.Active)
					.OrderByDescending(x => x.ID).FirstOrDefaultAsync(ct);
				if (a == null) return HospitalResult.Fail("This admission is already discharged");
				var babyMrn = await _db.HospitalPatients.AsNoTracking().Where(p => p.ID == b.BabyPatientId && p.CompanyId == ctx.CompanyId).Select(p => p.Mrn).FirstAsync(ct);
				if (HospitalMilkRules.FeedRefusal(b, i.FedMl, nowUtc) is { } bad)
				{
					// a bag past its use-by at the cot is a near miss, kept as a refused scan
					if (bad.Error == HospitalMilkRules.FeedPast)
						await RefuseAsync(ctx, b, a.ID, i.Wristband, i.BagCode, HospitalBedsideScanCheck.Pack(bad.Error, bad.Args ?? Array.Empty<object>()), employeeId, nowUtc, ct);
					return bad;
				}
				HospitalBedsideScan scan;
				if (HospitalBedsideScanRules.Scanned(i.Wristband, i.BagCode))
				{
					bool other = !HospitalBedsideScanRules.Same(i.BagCode, b.BagNo) && await AnotherMothersAsync(ctx, i.BagCode!, b.MotherPatientId, ct);
					if (HospitalMilkRules.ScanRefusal(babyMrn, b.BagNo, i.Wristband!, i.BagCode!, other) is string why)
					{
						await RefuseAsync(ctx, b, a.ID, i.Wristband, i.BagCode, why, employeeId, nowUtc, ct);
						return HospitalResult.Fail(why);
					}
					scan = HospitalBedsideScanCheck.Row(ctx, HospitalBedsideScanKind.HumanMilk, b.BabyPatientId, a.ID, b.ID, i.Wristband, i.BagCode, null, HospitalBedsideScanOutcome.Matched, null, employeeId, nowUtc);
				}
				else
				{
					var reason = HospitalMilkRules.Clean(i.Reason);
					if (reason.Length == 0) return HospitalResult.FailAt("reason", HospitalMilkRules.ScanOrReason);
					scan = HospitalBedsideScanCheck.Row(ctx, HospitalBedsideScanKind.HumanMilk, b.BabyPatientId, a.ID, b.ID, i.Wristband, i.BagCode ?? b.BagNo, null, HospitalBedsideScanOutcome.Override, reason, employeeId, nowUtc);
				}
				int fed = i.FedMl!.Value;
				await using var tx = await _db.Database.BeginTransactionAsync(ct);
				b.Status = HospitalMilkBagStatus.Fed; b.FedAt = nowUtc; b.FedMl = fed; b.FedByEmployeeId = employeeId;
				scan.DoneId = b.ID;
				_db.Add(scan);
				var day = HospitalNursingService.UtcToWard(nowUtc).Date;
				var row = await _db.Set<HospitalNicuDay>().FirstOrDefaultAsync(d => d.CompanyId == ctx.CompanyId && d.AdmissionId == a.ID && d.Day == day, ct);
				if (row == null) _db.Add(row = new HospitalNicuDay { CompanyId = ctx.CompanyId, AdmissionId = a.ID, PatientId = a.PatientId, Day = day });
				row.FeedsMl = (row.FeedsMl ?? 0) + fed; row.FeedType = HospitalMilkRules.FeedTypeAfter(row.FeedType);
				row.RecordedAt = nowUtc; row.RecordedByEmployeeId = employeeId;
				await _db.SaveChangesAsync(ct);
				await tx.CommitAsync(ct);
				return HospitalResult.Success(b.ID);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalMilkRules.NoTables); }
			catch (DbUpdateException) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalNursingService.ConcurrentChange); }
		}

		/// Is the scanned label a bag of another mother's milk?
		private async Task<bool> AnotherMothersAsync(BusinessContext ctx, string code, int motherPatientId, CancellationToken ct)
		{
			var c = code.Trim().ToUpperInvariant();
			return await Bags(ctx.CompanyId).AsNoTracking().AnyAsync(x => x.BagNo == c && x.MotherPatientId != motherPatientId, ct);
		}

		private async Task RefuseAsync(BusinessContext ctx, HospitalMilkBag b, int admissionId, string? wristband, string? bagCode, string detail, int? employeeId, DateTime nowUtc, CancellationToken ct)
		{
			_db.Entry(b).State = EntityState.Unchanged;
			var row = HospitalBedsideScanCheck.Row(ctx, HospitalBedsideScanKind.HumanMilk, b.BabyPatientId, admissionId, b.ID, wristband, bagCode, null, HospitalBedsideScanOutcome.Refused, detail, employeeId, nowUtc);
			_db.Add(row);
			try { await _db.SaveChangesAsync(ct); } catch (DbUpdateException) { _db.Entry(row).State = EntityState.Detached; }
		}

		/// Every bag still kept in the company, soonest use-by first, and how many feeds were given without the scan in
		/// the last days: what the ward assistant says when asked about the milk. Null = not allowed to read.
		public async Task<HospitalMilkUnit?> UnitAsync(BusinessContext ctx, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Read, null, ct)) return null;
			try
			{
				var mask = await HospitalNameMask.ForAsync(_db, _access, ctx, ct);   // a restricted baby is named by its file number only
				var kept = await (from b in Bags(ctx.CompanyId).AsNoTracking()
								  join p in _db.HospitalPatients.AsNoTracking() on b.BabyPatientId equals p.ID
								  where b.Status == HospitalMilkBagStatus.Stored && p.CompanyId == ctx.CompanyId
								  orderby b.UseBy
								  select new { b.BagNo, b.BabyPatientId, p.Name, p.NameEn, p.Mrn, b.Storage, b.UseBy }).ToListAsync(ct);
				var since = nowUtc.AddDays(-HospitalMilkRules.OverrideDays);
				int overrides = await _db.Set<HospitalBedsideScan>().AsNoTracking().CountAsync(s => s.CompanyId == ctx.CompanyId && s.Kind == HospitalBedsideScanKind.HumanMilk
					&& s.Outcome == HospitalBedsideScanOutcome.Override && s.At >= since, ct);
				return new HospitalMilkUnit(kept.Select(x => new HospitalMilkKept(x.BagNo, mask.Name(x.BabyPatientId, x.Name), x.NameEn == null ? null : mask.NameEn(x.BabyPatientId, x.NameEn), x.Mrn, x.Storage, HospitalNursingService.UtcToWard(x.UseBy),
					HospitalMilkRules.Past(x.UseBy, nowUtc), (x.UseBy - nowUtc).TotalHours)).ToList(), overrides);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return new HospitalMilkUnit(Array.Empty<HospitalMilkKept>(), 0); }
		}

		/// The bags kept for each baby on the board, and the feeds given without a scan in the last days.
		public async Task<IReadOnlyDictionary<int, HospitalMilkBaby>> BoardAsync(BusinessContext ctx, IReadOnlyCollection<int> babyPatientIds, DateTime nowUtc, CancellationToken ct = default)
		{
			var result = new Dictionary<int, HospitalMilkBaby>();
			if (babyPatientIds.Count == 0) return result;
			try
			{
				var ids = babyPatientIds.ToList();
				var bags = await (from b in Bags(ctx.CompanyId).AsNoTracking()
								  join m in _db.HospitalPatients.AsNoTracking() on b.MotherPatientId equals m.ID
								  where ids.Contains(b.BabyPatientId) && b.Status == HospitalMilkBagStatus.Stored && m.CompanyId == ctx.CompanyId
								  orderby b.UseBy
								  select new { b, m.Mrn }).ToListAsync(ct);
				var since = nowUtc.AddDays(-HospitalMilkRules.OverrideDays);
				var overrides = await (from s in _db.Set<HospitalBedsideScan>().AsNoTracking()
									   join b0 in Bags(ctx.CompanyId).AsNoTracking() on s.RefId equals (int?)b0.ID into bb
									   from b in bb.DefaultIfEmpty()
									   join e0 in _db.Employee.AsNoTracking() on s.ByEmployeeId equals e0.ID into ee
									   from e in ee.DefaultIfEmpty()
									   where s.CompanyId == ctx.CompanyId && s.Kind == HospitalBedsideScanKind.HumanMilk && s.Outcome == HospitalBedsideScanOutcome.Override
										   && ids.Contains(s.PatientId) && s.At >= since
									   orderby s.At descending
									   select new { s.PatientId, BagNo = b == null ? null : b.BagNo, s.Detail, s.At, Name = e == null ? null : e.FullName, NameEn = e == null ? null : e.FullNameEn }).ToListAsync(ct);
				foreach (var id in ids)
				{
					var mine = bags.Where(x => x.b.BabyPatientId == id).Select(x => new HospitalMilkBagView(x.b.ID, x.b.BagNo, x.Mrn, x.b.VolumeMl, x.b.Storage,
						HospitalNursingService.UtcToWard(x.b.ExpressedAt), HospitalNursingService.UtcToWard(x.b.UseBy), HospitalMilkRules.Past(x.b.UseBy, nowUtc), (x.b.UseBy - nowUtc).TotalHours)).ToList();
					var ov = overrides.Where(x => x.PatientId == id).Select(x => new HospitalMilkOverrideView(x.BagNo, x.Detail ?? "", x.Name, x.NameEn, HospitalNursingService.UtcToWard(x.At))).ToList();
					result[id] = new HospitalMilkBaby(mine, ov);
				}
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { }
			return result;
		}
	}
}
