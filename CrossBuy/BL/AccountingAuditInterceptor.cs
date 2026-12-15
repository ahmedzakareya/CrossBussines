using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using CrossBuy.ViewModel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CrossBuy.BL
{
	// ==========================================================================================
	// ACCOUNTING-GAPS-BRIEF item 21 — the field-level change log. Who changed which field of accounting master data or a
	// journal, from what, to what, and when.
	//
	// WHY AN INTERCEPTOR: the watched records are written from many services, controllers and AI acts. As of item 21 no
	// hosted service writes one; a background writer added later is caught here too, but check it like any new writer.
	// A call in each writer is a list somebody forgets to extend; watching the save itself cannot miss an EF writer.
	//
	// SAME BATCH, SAME FATE: the audit rows are added to the SAME SaveChanges, so they commit or roll back with the change.
	// A refused or rolled-back save leaves no audit row; a committed change always has one.
	//
	// WHAT IT CANNOT SEE (accepted gaps, listed in the brief): ExecuteUpdate / ExecuteDelete and raw SQL bypass the change
	// tracker. Two sites write watched tables that way: JournalEntryService's raw NumberSequences counter (NextNumber is
	// therefore not watched at all — a counter is not a setting) and DevSeedController's ExecuteDeleteAsync calls (dev only).
	//
	// ORDER (Program.cs): LAST in AddInterceptors, after CompanyWriteGuardInterceptor. A write the guard refuses throws
	// before any audit row is staged, and the guard never has to judge the audit rows themselves.
	//
	// A SINGLETON inside CrossDbContext: it injects only IHttpContextAccessor (itself a singleton) — never a scoped service.
	// ==========================================================================================
	public sealed class AccountingAuditInterceptor : SaveChangesInterceptor
	{
		public const string SourceWeb = "web", SourceSystem = "system";

		// The 20 watched accounting types. An insert is not audited (the row's own CreatedAt/CreatedBy say it); a change
		// or a delete is.
		public static readonly IReadOnlySet<Type> Watched = new HashSet<Type>
		{
			typeof(Account), typeof(AccountType), typeof(CostCenter), typeof(TaxCode), typeof(Currency), typeof(ExchangeRate),
			typeof(FiscalYear), typeof(FiscalPeriod), typeof(BankAccount), typeof(CashBox), typeof(AssetCategory),
			typeof(FixedAsset), typeof(PostingRule), typeof(AccountingSettings), typeof(NumberSequence), typeof(DunningLevel),
			typeof(KwLevyRule), typeof(ChequeSetting), typeof(JournalEntry), typeof(JournalEntryLine),
		};

		// Bookkeeping columns: they change on every save and say nothing a person decided.
		public static readonly IReadOnlySet<string> Ignored = new HashSet<string>(StringComparer.Ordinal)
		{
			"CreatedAt", "CreatedBy", "UpdatedAt", "UpdatedBy", "ModifiedAt", "ModifiedBy",
			"CompanyID", "CompanyId",   // every row carries its company already; the write guard refuses a move between companies
		};

		// Per type: properties never audited. NumberSequence.NextNumber is a counter that JournalEntryService also moves
		// with raw SQL — auditing half of its moves would be worse than none.
		public static readonly IReadOnlyDictionary<Type, IReadOnlySet<string>> IgnoredByType = new Dictionary<Type, IReadOnlySet<string>>
		{
			[typeof(NumberSequence)] = new HashSet<string>(StringComparer.Ordinal) { nameof(NumberSequence.NextNumber) },
		};

		private readonly IHttpContextAccessor _http;

		public AccountingAuditInterceptor(IHttpContextAccessor http) { _http = http; }

		public override InterceptionResult<int> SavingChanges(DbContextEventData e, InterceptionResult<int> result)
		{
			if (e.Context is DbContext db) { var rows = Collect(db); if (rows.Count > 0) db.AddRange(rows); }
			return result;
		}

		public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData e, InterceptionResult<int> result, CancellationToken ct = default)
		{
			if (e.Context is DbContext db) { var rows = Collect(db); if (rows.Count > 0) await db.AddRangeAsync(rows, ct); }
			return result;
		}

		// The rows this save would write, without adding them. Pure over the change tracker, so it is tested with no
		// database (adding the rows asks the sequence for IDs, which needs one).
		public List<AccountingFieldAudit> Collect(DbContext db)
		{
			var rows = new List<AccountingFieldAudit>();
			if (db.ChangeTracker.AutoDetectChangesEnabled) db.ChangeTracker.DetectChanges();

			List<EntityEntry>? watched = null;
			foreach (var entry in db.ChangeTracker.Entries())
				if (entry.State is EntityState.Modified or EntityState.Deleted && Watched.Contains(entry.Metadata.ClrType))
					(watched ??= new()).Add(entry);
			if (watched == null) return rows;

			var actor = ActorEmployeeId();
			var source = AccountingAuditSource.Current(db) ?? (actor != null ? SourceWeb : SourceSystem);
			var correlation = Guid.NewGuid();
			var now = DateTime.UtcNow;

			foreach (var entry in watched)
			{
				var type = entry.Metadata.ClrType;
				IgnoredByType.TryGetValue(type, out var skip);
				var company = CompanyOf(db, entry);
				var id = KeyOf(entry);
				foreach (var p in entry.Properties)
				{
					var name = p.Metadata.Name;
					if (p.Metadata.IsPrimaryKey() || p.Metadata.IsConcurrencyToken || p.Metadata.IsShadowProperty()
						|| Ignored.Contains(name) || (skip?.Contains(name) ?? false)) continue;

					string? oldText = Text(p.OriginalValue), newText;
					string op;
					if (entry.State == EntityState.Modified)
					{
						if (!p.IsModified) continue;
						newText = Text(p.CurrentValue);
						if (string.Equals(oldText, newText, StringComparison.Ordinal)) continue;   // Update() marks everything
						op = AccountingFieldAudit.Updated;
					}
					else
					{
						if (string.IsNullOrEmpty(oldText)) continue;                              // a delete keeps what it had, not its blanks
						newText = null;
						op = AccountingFieldAudit.Deleted;
					}

					var truncated = false;
					rows.Add(new AccountingFieldAudit
					{
						CompanyID = company,
						EntityType = type.Name,
						EntityId = id,
						Property = name,
						OldValue = Cap(oldText, ref truncated),
						NewValue = Cap(newText, ref truncated),
						ValueTruncated = truncated,
						Operation = op,
						ActorEmployeeId = actor,
						Source = source,
						OccurredAt = now,
						CorrelationId = correlation,
					});
				}
			}
			return rows;
		}

		// The record's own company; for a record that has none, its tracked parent's; for a shared table (currencies,
		// account types, rates), the company of the person saving. With none of those a row cannot be placed, and an audit
		// row no company sees is no evidence at all — so the save is refused, never written as company 0.
		public static int CompanyOf(DbContext db, EntityEntry entry)
		{
			var own = entry.Metadata.FindProperty("CompanyID") ?? entry.Metadata.FindProperty("CompanyId");
			if (own != null && entry.Property(own.Name).OriginalValue is int c && c > 0) return c;

			int? parent = entry.Entity switch
			{
				JournalEntryLine l => db.ChangeTracker.Entries<JournalEntry>().FirstOrDefault(j => j.Entity.ID == l.JournalEntryId)?.Entity.CompanyID,
				FiscalPeriod fp => db.ChangeTracker.Entries<FiscalYear>().FirstOrDefault(y => y.Entity.ID == fp.FiscalYearId)?.Entity.CompanyID,
				_ => null,
			};
			if (parent is int pc && pc > 0) return pc;

			if (db is CrossDbContext cdb && cdb.CompanyScope.FilterCompanyId > 0) return cdb.CompanyScope.FilterCompanyId;

			throw new InvalidOperationException(
				$"The accounting change log cannot place a change to {entry.Metadata.ClrType.Name} #{KeyOf(entry)}: the record has no company, " +
				"no tracked parent with one, and the save runs with no company scope. The save was refused rather than logged without a company.");
		}

		public static string KeyOf(EntityEntry entry)
		{
			var key = entry.Metadata.FindPrimaryKey();
			if (key == null) return "?";
			return string.Join(",", key.Properties.Select(k => Text(entry.Property(k.Name).OriginalValue) ?? ""));
		}

		// Invariant text, so a value reads the same whatever culture the save ran under.
		public static string? Text(object? v) => v switch
		{
			null => null,
			string s => s,
			DateTime d => d.TimeOfDay == TimeSpan.Zero ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : d.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
			DateTimeOffset o => o.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture),
			bool b => b ? "true" : "false",
			decimal m => m.ToString("0.############################", CultureInfo.InvariantCulture),   // 10, not 10.0000
			IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
			_ => v.ToString(),
		};

		public static string? Cap(string? s, ref bool truncated)
		{
			if (s == null || s.Length <= AccountingFieldAudit.MaxValueLength) return s;
			truncated = true;
			return s.Substring(0, AccountingFieldAudit.MaxValueLength);
		}

		private int? ActorEmployeeId()
		{
			try
			{
				var json = _http.HttpContext?.Session.GetString("Employee");
				if (string.IsNullOrEmpty(json)) return null;
				var id = JsonSerializer.Deserialize<EmployeeViewModel>(json)?.ID;
				return id > 0 ? id : null;
			}
			catch (InvalidOperationException) { return null; }   // no session on this request (an API key, a hub)
			catch (JsonException) { return null; }
		}
	}

	// Names where a batch of changes came from, for the saves made inside it on ONE context:
	//   using (AccountingAuditSource.Use(_db, "depreciation-run")) { ... await _db.SaveChangesAsync(); }
	// Kept per DbContext instance, not in a static or an AsyncLocal, for the reason CompanyScopeHolder gives: a value that
	// follows the async flow leaks into continuations nobody meant it for.
	public static class AccountingAuditSource
	{
		private sealed class Box { public string? Value; }
		private static readonly ConditionalWeakTable<DbContext, Box> Sources = new();

		public static string? Current(DbContext db) => Sources.TryGetValue(db, out var b) ? b.Value : null;

		public static IDisposable Use(DbContext db, string source)
		{
			if (string.IsNullOrWhiteSpace(source) || source.Length > 40) throw new ArgumentException("A source is 1 to 40 characters.", nameof(source));
			var box = Sources.GetOrCreateValue(db);
			var previous = box.Value;
			box.Value = source;
			return new Restore(box, previous);
		}

		private sealed class Restore : IDisposable
		{
			private readonly Box _box; private readonly string? _previous; private bool _done;
			public Restore(Box box, string? previous) { _box = box; _previous = previous; }
			public void Dispose() { if (_done) return; _done = true; _box.Value = _previous; }
		}
	}
}
