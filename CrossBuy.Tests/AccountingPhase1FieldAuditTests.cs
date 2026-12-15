using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CrossBuy.Tests
{
	// ACCOUNTING PHASE 1, item 21: the field-level change log. Database-free (owner policy): Collect() is pure over the
	// change tracker, and the model is built from the SQL Server provider without opening a connection. Adding the rows
	// asks the sequence for IDs, which needs a database: that half is SqlServer/AccountingPhase1FieldAuditSqlTests.cs
	// (written, not run). Against the OLD code neither the interceptor nor the entity existed, so this file does not
	// compile on HEAD.
	public class AccountingPhase1FieldAuditTests
	{
		private const string Slice = "accounting_phase1_field_audit.sql";

		// ---------------------------------------------------------------- what one save logs

		[Fact]
		public void A_changed_field_is_logged_with_its_old_and_new_value()
		{
			using var db = Db(companyScope: 3);
			var acc = new Account { ID = 42, CompanyID = 3, Code = "1101", Name = "Cash", NameEn = "Cash" };
			db.Attach(acc);
			acc.Name = "Cash on hand";
			acc.IsPostable = true;

			var rows = Interceptor().Collect(db);

			Assert.Equal(2, rows.Count);
			var name = rows.Single(r => r.Property == nameof(Account.Name));
			Assert.Equal(("Cash", "Cash on hand"), (name.OldValue, name.NewValue));
			Assert.Equal(("Account", "42", 3, "U"), (name.EntityType, name.EntityId, name.CompanyID, name.Operation));
			Assert.Equal(("false", "true"), (rows.Single(r => r.Property == nameof(Account.IsPostable)).OldValue, rows.Single(r => r.Property == nameof(Account.IsPostable)).NewValue));
			Assert.Single(rows.Select(r => r.CorrelationId).Distinct());          // one save, one correlation
			Assert.All(rows, r => Assert.Equal(DateTimeKind.Utc, r.OccurredAt.Kind));
			Assert.All(rows, r => Assert.False(r.ValueTruncated));
		}

		[Fact]
		public void Update_of_an_unchanged_record_logs_nothing()
		{
			using var db = Db(companyScope: 3);
			db.Update(new Account { ID = 42, CompanyID = 3, Code = "1101", Name = "Cash", NameEn = "Cash" });   // every property IsModified
			// Update() has no original values to compare with: EF takes the current ones as original, so nothing differs.
			Assert.Empty(Interceptor().Collect(db));
		}

		[Fact]
		public void An_insert_is_not_logged_and_an_unwatched_type_is_not_logged()
		{
			using var db = Db(companyScope: 3);
			db.Add(new Account { CompanyID = 3, Code = "1199", Name = "New" });
			var run = new DepreciationRun { ID = 9, CompanyID = 3, Status = "Draft" };
			db.Attach(run);
			run.Status = "Posted";
			Assert.Empty(Interceptor().Collect(db));
		}

		[Fact]
		public void Bookkeeping_columns_and_the_number_counter_are_not_logged()
		{
			using var db = Db(companyScope: 3);
			var seq = new NumberSequence { ID = 5, CompanyID = 3, SequenceKey = "JV", Prefix = "JV-", NextNumber = 10 };
			db.Attach(seq);
			seq.NextNumber = 11;          // the raw-SQL counter: never watched
			seq.Prefix = "GJ-";
			var acc = new Account { ID = 7, CompanyID = 3, Code = "1101", Name = "Cash", ModifiedAt = new DateTime(2026, 1, 1) };
			db.Attach(acc);
			acc.ModifiedAt = new DateTime(2026, 12, 15);

			var rows = Interceptor().Collect(db);

			Assert.Equal(new[] { "NumberSequence.Prefix" }, rows.Select(r => r.EntityType + "." + r.Property));
		}

		[Fact]
		public void A_delete_logs_what_the_record_held_and_skips_empty_values()
		{
			using var db = Db(companyScope: 3);
			var cc = new CostCenter { ID = 12, CompanyID = 3, Code = "CC-12", Name = "Branch A", NameEn = "" };
			db.Attach(cc);
			db.Remove(cc);

			var rows = Interceptor().Collect(db);

			Assert.NotEmpty(rows);
			Assert.All(rows, r => Assert.Equal(("D", (string?)null, "12"), (r.Operation, r.NewValue, r.EntityId)));
			Assert.All(rows, r => Assert.NotNull(r.OldValue));
			Assert.Contains(rows, r => r.Property == "Code" && r.OldValue == "CC-12");
			Assert.DoesNotContain(rows, r => r.Property == "NameEn");                    // a blank is not a value worth keeping
			Assert.DoesNotContain(rows, r => r.Property == "ID");   // the key is the row's EntityId, not a value
		}

		[Fact]
		public void A_value_longer_than_the_column_is_cut_and_marked_in_its_own_column()
		{
			using var db = Db(companyScope: 3);
			var acc = new Account { ID = 1, CompanyID = 3, Code = "1", Name = "short" };
			db.Attach(acc);
			acc.Name = new string('x', AccountingFieldAudit.MaxValueLength + 5);

			var row = Assert.Single(Interceptor().Collect(db));

			Assert.True(row.ValueTruncated);
			Assert.Equal(AccountingFieldAudit.MaxValueLength, row.NewValue!.Length);
			Assert.Equal("short", row.OldValue);                                  // no marker inside the text
		}

		[Fact]
		public void Values_are_written_in_invariant_text_whatever_the_culture()
		{
			var saved = CultureInfo.CurrentCulture;
			try
			{
				CultureInfo.CurrentCulture = new CultureInfo("ar-EG");
				Assert.Equal("1234.5", AccountingAuditInterceptor.Text(1234.5m));
				Assert.Equal("10", AccountingAuditInterceptor.Text(10.0000m));          // the stored scale is not a value
				Assert.Equal("2026-12-15", AccountingAuditInterceptor.Text(new DateTime(2026, 12, 15)));
				Assert.Equal("2026-12-15 09:05:00", AccountingAuditInterceptor.Text(new DateTime(2026, 12, 15, 9, 5, 0)));
				Assert.Equal("1000000", AccountingAuditInterceptor.Text(1000000));
			}
			finally { CultureInfo.CurrentCulture = saved; }
		}

		// ---------------------------------------------------------------- the company each row belongs to

		[Fact]
		public void A_journal_line_takes_its_tracked_entrys_company_before_the_scopes()
		{
			using var db = Db(companyScope: 3);
			db.Attach(new JournalEntry { ID = 100, CompanyID = 5 });
			var line = new JournalEntryLine { ID = 1000, JournalEntryId = 100, Debit = 10m };
			db.Attach(line);
			line.Debit = 12m;

			Assert.All(Interceptor().Collect(db), r => Assert.Equal(5, r.CompanyID));
		}

		[Fact]
		public void A_shared_table_takes_the_company_of_the_person_saving()
		{
			using var db = Db(companyScope: 4);
			var rate = new ExchangeRate { ID = 8, CurrencyId = 2, Rate = 3.25m, RateType = "Central", RateDate = new DateTime(2026, 12, 1) };
			db.Attach(rate);
			rate.Rate = 3.30m;

			var row = Assert.Single(Interceptor().Collect(db));
			Assert.Equal((4, "3.25", "3.3"), (row.CompanyID, row.OldValue, row.NewValue));
		}

		[Fact]
		public void A_change_that_cannot_be_placed_in_a_company_refuses_the_save()
		{
			using var db = Db(companyScope: null);
			var rate = new ExchangeRate { ID = 8, CurrencyId = 2, Rate = 3.25m, RateType = "Central", RateDate = new DateTime(2026, 12, 1) };
			db.Attach(rate);
			rate.Rate = 3.30m;

			var ex = Assert.Throws<InvalidOperationException>(() => Interceptor().Collect(db));
			Assert.Contains("ExchangeRate #8", ex.Message);
		}

		// ---------------------------------------------------------------- who and from where

		[Fact]
		public void With_no_session_the_source_is_system_and_there_is_no_actor()
		{
			using var db = Db(companyScope: 3);
			Touch(db);
			var row = Assert.Single(Interceptor().Collect(db));
			Assert.Equal(("system", (int?)null), (row.Source, row.ActorEmployeeId));
		}

		[Fact]
		public void A_signed_in_person_is_the_actor_and_the_source_is_web()
		{
			using var db = Db(companyScope: 3);
			Touch(db);
			var row = Assert.Single(Interceptor(employeeId: 17).Collect(db));
			Assert.Equal(("web", (int?)17), (row.Source, row.ActorEmployeeId));
		}

		[Fact]
		public void A_named_source_tags_the_saves_on_that_context_only_and_ends_with_its_scope()
		{
			using var db = Db(companyScope: 3);
			using var other = Db(companyScope: 3);
			Touch(db); Touch(other);
			using (AccountingAuditSource.Use(db, "depreciation-run"))
			{
				Assert.Equal("depreciation-run", Assert.Single(Interceptor(employeeId: 17).Collect(db)).Source);
				Assert.Equal("web", Assert.Single(Interceptor(employeeId: 17).Collect(other)).Source);   // another context
				using (AccountingAuditSource.Use(db, "ai:acc.period.close"))
					Assert.Equal("ai:acc.period.close", Assert.Single(Interceptor().Collect(db)).Source);
				Assert.Equal("depreciation-run", Assert.Single(Interceptor().Collect(db)).Source);      // nested restores
			}
			Assert.Equal("system", Assert.Single(Interceptor().Collect(db)).Source);
		}

		[Fact]
		public void The_depreciation_run_tags_its_changes()
		{
			var src = Src("BL", "FixedAssetService.cs");
			var run = src.Substring(src.IndexOf("public async Task<(bool ok, string? error, DepreciationRun? run)> RunDepreciationAsync", StringComparison.Ordinal));
			run = run.Substring(0, run.IndexOf("\n\t\t}", StringComparison.Ordinal));
			Assert.Contains("AccountingAuditSource.Use(_context, \"depreciation-run\")", run);
			Assert.True(run.IndexOf("AccountingAuditSource.Use", StringComparison.Ordinal) < run.IndexOf("SaveChangesAsync", StringComparison.Ordinal),
				"the tag must be in place before the run's first save");
		}

		// ---------------------------------------------------------------- the model agrees with SQL-93

		[Fact]
		public void Every_watched_type_is_an_entity_of_the_model()
		{
			using var db = Db(companyScope: 3);
			var missing = AccountingAuditInterceptor.Watched.Where(t => db.Model.FindEntityType(t) == null).Select(t => t.Name).ToList();
			Assert.Empty(missing);
			Assert.Equal(20, AccountingAuditInterceptor.Watched.Count);
			Assert.DoesNotContain(typeof(AccountingFieldAudit), AccountingAuditInterceptor.Watched);   // never audits itself
		}

		[Fact]
		public void The_model_matches_the_slice_column_for_column_except_RecordedAt()
		{
			var sql = Sql();
			var start = sql.IndexOf("CREATE TABLE dbo.AccountingFieldAudits (", StringComparison.Ordinal);
			Assert.True(start >= 0);
			var body = sql.Substring(start, sql.IndexOf("\n);", start, StringComparison.Ordinal) - start);
			var sliceTypes = Regex.Matches(body, @"^\s+\[(\w+)\]\s+(\w+(?:\s*\([^)]*\))?)", RegexOptions.Multiline)
				.ToDictionary(m => m.Groups[1].Value, m => Norm(m.Groups[2].Value), StringComparer.OrdinalIgnoreCase);

			using var db = Db(companyScope: 3);
			var entity = db.Model.FindEntityType(typeof(AccountingFieldAudit))!;
			Assert.Equal("AccountingFieldAudits", entity.GetTableName());
			var store = Microsoft.EntityFrameworkCore.Metadata.StoreObjectIdentifier.Table("AccountingFieldAudits", entity.GetSchema());
			var model = entity.GetProperties().ToDictionary(p => p.GetColumnName(store)!, p => Norm(p.GetColumnType(store)!), StringComparer.OrdinalIgnoreCase);

			// RecordedAt is the database's own witness: EF must never send it, so it must not be mapped.
			Assert.True(sliceTypes.ContainsKey("RecordedAt"));
			Assert.False(model.ContainsKey("RecordedAt"));
			Assert.Empty(model.Keys.Except(sliceTypes.Keys, StringComparer.OrdinalIgnoreCase));
			Assert.Equal(new[] { "RecordedAt" }, sliceTypes.Keys.Except(model.Keys, StringComparer.OrdinalIgnoreCase));
			var wrong = model.Where(m => sliceTypes[m.Key] != m.Value).Select(m => m.Key + ": model " + m.Value + ", slice " + sliceTypes[m.Key]).ToList();
			Assert.Empty(wrong);
			Assert.Contains($"nvarchar({AccountingFieldAudit.MaxValueLength})", sliceTypes["OldValue"]);
		}

		[Fact]
		public void The_ids_come_from_the_sequence_in_blocks_of_the_slices_increment()
		{
			using var db = Db(companyScope: 3);
			var id = db.Model.FindEntityType(typeof(AccountingFieldAudit))!.FindProperty(nameof(AccountingFieldAudit.ID))!;
			Assert.Equal(Microsoft.EntityFrameworkCore.Metadata.SqlServerValueGenerationStrategy.SequenceHiLo, id.GetValueGenerationStrategy());
			Assert.Equal("AccountingFieldAuditIds", id.GetHiLoSequenceName());
			var seq = db.Model.FindSequence("AccountingFieldAuditIds")!;
			Assert.NotNull(seq);
			var m = Regex.Match(Sql(), @"CREATE SEQUENCE dbo\.AccountingFieldAuditIds AS bigint START WITH (\d+) INCREMENT BY (\d+)");
			Assert.True(m.Success);
			// unequal increments are not an error anywhere: they are two rows silently sharing an ID
			Assert.Equal(int.Parse(m.Groups[2].Value), seq.IncrementBy);
			Assert.Equal(long.Parse(m.Groups[1].Value), seq.StartValue);
			Assert.Equal(typeof(long), seq.Type);
		}

		[Fact]
		public void Both_triggers_of_the_slice_are_declared_to_EF()
		{
			// Any CREATE TRIGGER anywhere in the text, including one inside an EXEC(N'...') string (TARGET: a trigger created
			// that way would slip past a pattern anchored to the plain statement). The database half is the slice's read-back.
			var created = Regex.Matches(Sql(), @"CREATE\s+(?:OR\s+ALTER\s+)?TRIGGER\s+(?:\[?dbo\]?\.)?\[?(\w+)\]?", RegexOptions.IgnoreCase)
				.Select(m => m.Groups[1].Value).Distinct().OrderBy(x => x).ToList();
			Assert.Equal(2, created.Count);
			using var db = Db(companyScope: 3);
			var declared = db.Model.FindEntityType(typeof(AccountingFieldAudit))!.GetDeclaredTriggers().Select(t => t.GetDatabaseName()!).OrderBy(x => x).ToList();
			Assert.Equal(created, declared);
		}

		[Fact]
		public void The_change_log_is_company_filtered_in_both_declaration_sites()
		{
			Assert.Contains(nameof(AccountingFieldAudit), CompanyQueryFilters.PilotEntities);
			using var db = Db(companyScope: 3);
			Assert.NotNull(db.Model.FindEntityType(typeof(AccountingFieldAudit))!.GetQueryFilter());
		}

		[Fact]
		public void Another_companys_history_is_not_read()
		{
			using var db = Db(companyScope: 3);
			var sql = db.AccountingFieldAudits.Where(a => a.EntityType == "Account").ToQueryString();
			// the filter is in the SQL the database receives, not applied afterwards
			Assert.Matches(@"\[a\]\.\[CompanyID\] = @__ef_filter__FilterCompanyId_\d+|\[CompanyID\] = @", sql);
		}

		[Fact]
		public void Nothing_in_the_code_updates_or_deletes_a_change_log_row()
		{
			var hits = Directory.EnumerateFiles(Path.Combine(Root(), "CrossBuy"), "*.cs", SearchOption.AllDirectories)
				.Where(f => !f.Contains(Path.DirectorySeparatorChar + "bin") && !f.Contains(Path.DirectorySeparatorChar + "obj"))
				.SelectMany(f => File.ReadLines(f).Select((l, i) => (f, i, l)))
				.Where(x => Regex.IsMatch(x.l, @"AccountingFieldAudits?\b.*\b(Remove|RemoveRange|Update|UpdateRange|ExecuteUpdate|ExecuteDelete)\w*\(")
					|| Regex.IsMatch(x.l, @"(UPDATE|DELETE)\s+(FROM\s+)?(dbo\.)?AccountingFieldAudits", RegexOptions.IgnoreCase))
				.Select(x => Path.GetFileName(x.f) + ":" + (x.i + 1)).ToList();
			Assert.Empty(hits);
		}

		// ---------------------------------------------------------------- the screen's words

		[Fact]
		public void Every_watched_field_type_and_source_has_a_label_in_Arabic_English_and_French()
		{
			using var db = Db(companyScope: 3);
			var keys = new HashSet<string>(StringComparer.Ordinal);
			foreach (var t in AccountingAuditInterceptor.Watched)
			{
				Assert.True(AccountingChangeLog.EntityLabels.ContainsKey(t.Name), t.Name + " has no record label");
				keys.Add(AccountingChangeLog.EntityKey(t.Name));
				AccountingAuditInterceptor.IgnoredByType.TryGetValue(t, out var skip);
				foreach (var p in db.Model.FindEntityType(t)!.GetProperties())
				{
					if (p.IsPrimaryKey() || p.IsShadowProperty() || p.IsConcurrencyToken || AccountingAuditInterceptor.Ignored.Contains(p.Name) || (skip?.Contains(p.Name) ?? false)) continue;
					Assert.True(AccountingChangeLog.FieldLabels.ContainsKey(p.Name), t.Name + "." + p.Name + " has no field label");
					keys.Add(AccountingChangeLog.FieldKey(p.Name));
				}
			}
			foreach (var v in AccountingChangeLog.SourceLabels.Values) keys.Add(v);
			foreach (var lang in new[] { "ar", "en", "fr" })
			{
				var resx = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Resources", $"SharedResources.{lang}.resx"));
				var names = Regex.Matches(resx, "<data name=\"([^\"]*)\"").Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value)).ToHashSet(StringComparer.Ordinal);
				var missing = keys.Where(k => !names.Contains(k)).OrderBy(k => k).ToList();
				Assert.True(missing.Count == 0, lang + " is missing: " + string.Join(", ", missing));
			}
		}

		[Fact]
		public void The_screens_words_have_no_tatweel()
		{
			var ar = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Resources", "SharedResources.ar.resx"));
			foreach (var k in AccountingChangeLog.FieldLabels.Values.Concat(AccountingChangeLog.EntityLabels.Values).Distinct())
			{
				var m = Regex.Match(ar, "<data name=\"" + Regex.Escape(System.Security.SecurityElement.Escape(k)!) + "\"[^>]*>\\s*<value>([^<]*)</value>");
				if (m.Success) Assert.DoesNotContain('\u0640', m.Groups[1].Value);
			}
		}

		// ---------------------------------------------------------------- registration

		[Fact]
		public void The_interceptor_resolves_as_a_singleton_the_way_Program_registers_it()
		{
			var services = new ServiceCollection();
			services.AddHttpContextAccessor();
			services.AddSingleton<AccountingAuditInterceptor>();
			using var sp = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
			Assert.Same(sp.GetRequiredService<AccountingAuditInterceptor>(), sp.GetRequiredService<AccountingAuditInterceptor>());
		}

		[Fact]
		public void The_context_resolves_with_the_interceptor_attached_the_way_Program_wires_it()
		{
			// The real provider and the real DI shape, no database of any kind (owner policy): nothing here opens a connection.
			var services = new ServiceCollection();
			services.AddHttpContextAccessor();
			services.AddScoped<ICompanyScopeHolder, CompanyScopeHolder>();
			services.AddSingleton<AccountingAuditInterceptor>();
			services.AddDbContext<CrossDbContext>((sp, o) => o.UseSqlServer("Server=none.invalid;Database=none;Integrated Security=true")
				.AddInterceptors(sp.GetRequiredService<AccountingAuditInterceptor>()));
			using var root = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
			using var scope = root.CreateScope();
			var db = scope.ServiceProvider.GetRequiredService<CrossDbContext>();
			Assert.NotNull(db.Model.FindEntityType(typeof(AccountingFieldAudit)));
			var interceptors = db.GetService<Microsoft.EntityFrameworkCore.Infrastructure.IDbContextOptions>()
				.FindExtension<Microsoft.EntityFrameworkCore.Infrastructure.CoreOptionsExtension>()!.Interceptors!;
			Assert.Contains(root.GetRequiredService<AccountingAuditInterceptor>(), interceptors);
		}

		[Fact]
		public void Program_registers_the_interceptor_and_puts_it_last()
		{
			var program = Src("Program.cs");
			Assert.Contains("builder.Services.AddSingleton<CrossBuy.BL.AccountingAuditInterceptor>();", program);
			var start = program.IndexOf(".AddInterceptors(", StringComparison.Ordinal);
			Assert.True(start >= 0);
			var call = program.Substring(start, program.IndexOf(");", program.IndexOf("AccountingAuditInterceptor>()", start, StringComparison.Ordinal), StringComparison.Ordinal) - start);
			var order = Regex.Matches(call, @"GetRequiredService<([\w.]+)>").Select(m => m.Groups[1].Value.Split('.').Last()).ToList();
			Assert.Equal("CompanyWriteGuardInterceptor", order.First());   // a refused write throws before an audit row is staged
			Assert.Equal("AccountingAuditInterceptor", order.Last());
		}

		// ---------------------------------------------------------------- helpers

		private static void Touch(CrossDbContext db)
		{
			var acc = new Account { ID = 42, CompanyID = 3, Code = "1101", Name = "Cash" };
			db.Attach(acc);
			acc.Name = "Cash " + Guid.NewGuid().ToString("N")[..4];
		}

		private static CrossDbContext Db(int? companyScope)
		{
			var scope = new CompanyScopeHolder();
			if (companyScope is int c) scope.Set(c, null);
			return new CrossDbContext(new DbContextOptionsBuilder<CrossDbContext>()
				.UseSqlServer("Server=none.invalid;Database=none;Integrated Security=true").Options, scope);
		}

		private static AccountingAuditInterceptor Interceptor(int? employeeId = null)
		{
			// HttpContextAccessor keeps its context in a STATIC AsyncLocal: every instance shares it, so "no session" must be
			// set explicitly or a previous signed-in call in the same flow leaks in.
			var http = new HttpContextAccessor { HttpContext = null };
			if (employeeId is int id)
			{
				var ctx = new DefaultHttpContext();
				var session = new TestSession();
				session.SetString("Employee", JsonSerializer.Serialize(new { ID = id }));
				ctx.Session = session;
				http.HttpContext = ctx;
			}
			return new AccountingAuditInterceptor(http);
		}

		private sealed class TestSession : ISession
		{
			private readonly Dictionary<string, byte[]> _d = new();
			public bool IsAvailable => true;
			public string Id => "test";
			public IEnumerable<string> Keys => _d.Keys;
			public void Clear() => _d.Clear();
			public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
			public Task LoadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
			public void Remove(string key) => _d.Remove(key);
			public void Set(string key, byte[] value) => _d[key] = value;
			public bool TryGetValue(string key, out byte[] value) => _d.TryGetValue(key, out value!);
		}

		private static string Norm(string t) => Regex.Replace(t.ToLowerInvariant(), @"\s+", "") switch
		{
			"datetime2(7)" => "datetime2",
			"char(1)" => "char(1)",
			var x => x,
		};

		private static string Sql() => File.ReadAllText(Path.Combine(Root(), "CrossBuy", "deploy", "sql", Slice));
		private static string Src(params string[] parts) => File.ReadAllText(Path.Combine(new[] { Root(), "CrossBuy" }.Concat(parts).ToArray()));
		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !Directory.Exists(Path.Combine(d.FullName, "CrossBuy", "deploy"))) d = d.Parent;
			return d?.FullName ?? throw new DirectoryNotFoundException("repository root");
		}
	}
}
