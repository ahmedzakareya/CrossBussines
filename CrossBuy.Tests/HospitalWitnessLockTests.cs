using System.Runtime.CompilerServices;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context;
using Microsoft.Extensions.Caching.Memory;
using Xunit;

namespace CrossBuy.Tests
{
	// Assessment report, Phase A: five wrong witness passwords in 15 minutes stop that witness from signing for 15 minutes,
	// at every screen where a witness signs — without touching her own sign-in. Pure: no database.
	public class HospitalWitnessLockTests
	{
		private static readonly DateTime T0 = new(2026, 12, 22, 9, 0, 0, DateTimeKind.Utc);

		[Fact]
		public void The_fifth_wrong_password_within_the_window_locks_for_fifteen_minutes()
		{
			HospitalWitnessLockRules.State? s = null;
			for (int i = 0; i < 4; i++) { s = HospitalWitnessLockRules.Failed(s, T0.AddMinutes(i)); Assert.False(HospitalWitnessLockRules.IsLocked(s, T0.AddMinutes(i))); }
			s = HospitalWitnessLockRules.Failed(s, T0.AddMinutes(4));
			Assert.True(HospitalWitnessLockRules.IsLocked(s, T0.AddMinutes(5)));
			Assert.True(HospitalWitnessLockRules.IsLocked(s, T0.AddMinutes(18)));
			Assert.False(HospitalWitnessLockRules.IsLocked(s, T0.AddMinutes(19)));     // 15 minutes after the fifth
			// after the lock a new wrong password starts a new count
			s = HospitalWitnessLockRules.Failed(s, T0.AddMinutes(20));
			Assert.Equal(1, s.Failures);
			Assert.False(HospitalWitnessLockRules.IsLocked(s, T0.AddMinutes(20)));
		}

		[Fact]
		public void Wrong_passwords_spread_beyond_the_window_do_not_add_up()
		{
			HospitalWitnessLockRules.State? s = null;
			for (int i = 0; i < 4; i++) s = HospitalWitnessLockRules.Failed(s, T0.AddMinutes(i));
			s = HospitalWitnessLockRules.Failed(s, T0.AddMinutes(16));                  // the first was 16 minutes ago
			Assert.Equal(1, s.Failures);
			Assert.False(HospitalWitnessLockRules.IsLocked(s, T0.AddMinutes(16)));
		}

		[Fact]
		public async Task A_locked_witness_is_refused_before_any_password_is_checked()
		{
			using var cache = new MemoryCache(new MemoryCacheOptions());
			var db = (CrossDbContext)RuntimeHelpers.GetUninitializedObject(typeof(CrossDbContext));   // touching it would throw
			var w = new HospitalPasswordWitness(db, null!, cache);
			Assert.Null(w.LockRefusal(1, 7, DateTime.UtcNow));
			cache.Set(HospitalWitnessLockRules.Key(1, 7), new HospitalWitnessLockRules.State(0, DateTime.UtcNow, DateTime.UtcNow.AddMinutes(15)));
			Assert.Equal(HospitalWitnessLockRules.Locked, w.LockRefusal(1, 7, DateTime.UtcNow));
			Assert.Null(w.LockRefusal(1, 8, DateTime.UtcNow));                          // another witness
			Assert.Null(w.LockRefusal(2, 7, DateTime.UtcNow));                          // another company
			Assert.False(await w.VerifyAsync(1, 7, "the right password"));
			IHospitalWitness fake = new NoLock();
			Assert.Null(fake.LockRefusal(1, 7, DateTime.UtcNow));                       // a witness with no lock says nothing
		}

		private sealed class NoLock : IHospitalWitness
		{
			public Task<bool> VerifyAsync(int companyId, int employeeId, string password, CancellationToken ct = default) => Task.FromResult(true);
		}

		[Fact]
		public void Every_screen_where_a_witness_signs_asks_the_lock_first_and_shows_it_under_the_field()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			string root = d?.FullName ?? throw new InvalidOperationException("repo root not found");
			string Src(string p) => File.ReadAllText(Path.Combine(root, p));
			foreach (var f in new[] { "HospitalControlledService.cs", "HospitalControlledCountService.cs", "HospitalStockDisposalService.cs" })
			{
				var s = Src("CrossBuy/BL/Hospital/" + f);
				int lockAt = s.IndexOf("_witness.LockRefusal(", StringComparison.Ordinal), verifyAt = s.IndexOf("_witness.VerifyAsync(", StringComparison.Ordinal);
				Assert.True(lockAt > 0 && lockAt < verifyAt, f + ": the lock is asked before the password");
			}
			foreach (var v in new[] { "Supply", "ControlledRegister", "Disposals" })
			{
				var s = Src("CrossBuy/Views/Hospital/" + v + ".cshtml");
				Assert.Contains("<partial name=\"_HospitalWitnessRefusal\" />", s);
				Assert.Contains("hpWitnessRefusal(", s);
			}
		}
	}
}
