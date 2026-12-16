using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CrossBuy.BL.Platform.Ai
{
	// =================================================================================================
	// AI-3 + AI-4 — THE ADMINISTRATOR'S CONTROLS OVER THE ASSISTANT, ASKED AT RUN TIME.
	//
	// Two questions, asked after authority and the budget and before the «Running» row:
	//
	//   1. MAY THE ASSISTANT RUN THIS AT ALL, for this person? A company-wide stop, an act switched off, an act
	//      switched off for a role. Any matching rule that says no is a no.
	//   2. IS THE AMOUNT WITHIN THE ASSISTANT'S CEILING? The lowest ceiling among the matching rules, in the
	//      company's functional currency. Above it, an act that has a real approval workflow FILES into it
	//      (a journal saved as a draft for the chief accountant; a transfer submitted to inventory approval); an act
	//      with none is REFUSED and pointed at its own screen, where a person doing it is the review. Microsoft's
	//      phrase for the thing this refuses to pretend: review is not approval.
	//
	// FAIL CLOSED, BOTH WAYS. A rule that cannot be read refuses (policy_unavailable) — a control nobody can read is
	// not a pass. An amount in another currency is compared only after conversion at the rate the act itself would
	// use; with no such rate it is refused (no_rate). Raw numbers are never compared across currencies.
	//
	// NO ROWS = TODAY'S BEHAVIOUR: every act enabled, no assistant ceiling.
	//
	// Re-derived on every run from the database, like authority — never carried in the plan.
	// =================================================================================================

	/// <summary>What an act moves, as the act itself would count it.</summary>
	/// <param name="Value">In the act's own currency.</param>
	/// <param name="CurrencyId">Null when the act works in the company's functional currency.</param>
	/// <param name="FunctionalValue">The same amount in the functional currency, at the rate the act itself would
	/// use — given only by an act that converts. Null for a foreign amount means there is no such rate.</param>
	public sealed record MoneyAmount(decimal Value, int? CurrencyId = null, decimal? FunctionalValue = null);

	/// <summary>An act that moves money, so a ceiling can apply to it.</summary>
	public interface IPageMoneyAct
	{
		/// <summary>The money the confirmed plan moves, re-read now. Null when it cannot be measured.</summary>
		Task<MoneyAmount?> AmountAsync(PagePlan plan, AskScope scope, CancellationToken ct = default);

		/// <summary>True when the act can file above the ceiling into its module's real approval workflow.</summary>
		bool Files => false;

		/// <summary>Files the plan for approval instead of running it. Only called when <see cref="Files"/>.</summary>
		Task<PageDone> FileAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
			=> throw new NotSupportedException("This act has no approval workflow.");
	}

	public enum AiPolicyKind { Allow, Disabled, Stopped, AboveCeilingFile, AboveCeilingRefuse, NoRate, AmountUnknown, Unavailable }

	public sealed record AiPolicyVerdict(AiPolicyKind Kind, decimal? Amount = null, decimal? Ceiling = null)
	{
		public bool Refuses => Kind is not (AiPolicyKind.Allow or AiPolicyKind.AboveCeilingFile);

		public string? Code => Kind switch
		{
			AiPolicyKind.Disabled => "act_disabled",
			AiPolicyKind.Stopped => "assistant_stopped",
			AiPolicyKind.AboveCeilingRefuse => "above_ceiling",
			AiPolicyKind.AboveCeilingFile => "filed_for_approval",
			AiPolicyKind.NoRate => "no_rate",
			AiPolicyKind.AmountUnknown => "amount_unknown",
			AiPolicyKind.Unavailable => "policy_unavailable",
			_ => null,
		};

		public AskText Said => Kind switch
		{
			AiPolicyKind.Stopped => AskText.Of(
				"أوقفت إدارة الشركة تنفيذ المساعد لأي إجراء. كل شاشة تعمل كالمعتاد، ويمكن إتمام العمل من شاشته.",
				"The company's administration has stopped the assistant from running any act. Every screen still works, and the job can be done on its own screen."),
			AiPolicyKind.Disabled => AskText.Of(
				"أوقفت إدارة الشركة تنفيذ المساعد لهذا الإجراء. يمكن إتمامه من شاشته.",
				"The company's administration has switched this act off for the assistant. It can be done on its own screen."),
			AiPolicyKind.AboveCeilingRefuse => AskText.Of(
				"المبلغ فوق حدّ المساعد لهذا الإجراء، فلم يُنفَّذ شيء. أتمّه من شاشته.",
				"The amount is above the assistant's limit for this act, so nothing was done. Finish it on its own screen."),
			AiPolicyKind.NoRate => AskText.Of(
				"المبلغ بعملة غير العملة الأساسية ولا سعر صرف يُقارن به حدّ المساعد، فلم يُنفَّذ شيء. أتمّه من شاشته.",
				"The amount is in another currency and there is no exchange rate to compare it with the assistant's limit, so nothing was done. Finish it on its own screen."),
			AiPolicyKind.AmountUnknown => AskText.Of(
				"تعذّر قياس مبلغ هذا الإجراء لمقارنته بحدّ المساعد، فلم يُنفَّذ شيء. أتمّه من شاشته.",
				"The amount of this act could not be measured against the assistant's limit, so nothing was done. Finish it on its own screen."),
			AiPolicyKind.Unavailable => AskText.Of(
				"تعذّرت قراءة ضوابط المساعد، فلم يُنفَّذ شيء. يمكن إتمام العمل من شاشته.",
				"The assistant's controls could not be read, so nothing was done. The job can be done on its own screen."),
			_ => AskText.Of("", ""),
		};

		/// <summary>The warning a plan card carries when confirming it files for approval instead of running.</summary>
		public static readonly AskText WillFile = AskText.Of(
			"المبلغ فوق حدّ المساعد لهذا الإجراء: عند التأكيد يُرفَع للاعتماد ولا يُنفَّذ مباشرة.",
			"The amount is above the assistant's limit for this act: confirming files it for approval rather than running it.");
	}

	/// <summary>The rules that apply to one act for one person, folded into one answer.</summary>
	public static class AiActPolicyRules
	{
		public sealed record Rule(bool Enabled, bool Stopped, decimal? Ceiling);

		/// <param name="roles">The person's roles in the act's module (AskScope.Roles). Ordinal: a role is an identifier.</param>
		public static Rule Resolve(IEnumerable<AiActPolicy> rows, string actKey, IReadOnlyCollection<string> roles)
		{
			var live = rows.Where(r => r.RemovedAtUtc == null).ToList();
			bool Applies(AiActPolicy r) =>
				(r.ActKey == AiActPolicy.EveryAct || string.Equals(r.ActKey, actKey, StringComparison.OrdinalIgnoreCase))
				&& (r.Role == null || roles.Contains(r.Role, StringComparer.Ordinal));
			var stopped = live.Any(r => r.ActKey == AiActPolicy.EveryAct && r.Role == null && !r.Enabled);
			var matching = live.Where(Applies).ToList();
			var enabled = !stopped && matching.All(r => r.Enabled);
			var ceiling = matching.Where(r => r.MaxAmount.HasValue).Select(r => r.MaxAmount!.Value).DefaultIfEmpty().Min();
			return new Rule(enabled, stopped, matching.Any(r => r.MaxAmount.HasValue) ? ceiling : null);
		}
	}

	public interface IAiActPolicyGate
	{
		/// <summary>Whether this act may run now for this person, and if its amount sends it for approval.</summary>
		/// <remarks>Never throws for a database failure: that is <see cref="AiPolicyKind.Unavailable"/>.</remarks>
		Task<AiPolicyVerdict> CheckAsync(IPageAction act, PagePlan plan, AskScope scope, CancellationToken ct = default);
	}

	public sealed class AiActPolicyGate : IAiActPolicyGate
	{
		private readonly CrossDbContext _db;
		private readonly ICurrencyService _currency;
		private readonly ICurrencyRounding _rounding;
		private readonly ILogger<AiActPolicyGate>? _log;

		public AiActPolicyGate(CrossDbContext db, ICurrencyService currency, ICurrencyRounding rounding, ILogger<AiActPolicyGate>? log = null)
		{
			_db = db;
			_currency = currency;
			_rounding = rounding;
			_log = log;
		}

		public async Task<AiPolicyVerdict> CheckAsync(IPageAction act, PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			List<AiActPolicy> rows;
			try
			{
				var company = scope.CompanyId;
				rows = await _db.Set<AiActPolicy>().AsNoTracking()
					.Where(r => r.CompanyId == company && r.RemovedAtUtc == null
						&& (r.ActKey == AiActPolicy.EveryAct || r.ActKey == act.Key))
					.ToListAsync(ct);
			}
			catch (Exception e) when (e is not OperationCanceledException)
			{
				_log?.LogError(e, "Assistant controls could not be read; act {Act} is refused.", act.Key);
				return new AiPolicyVerdict(AiPolicyKind.Unavailable);
			}

			var rule = AiActPolicyRules.Resolve(rows, act.Key, scope.Roles);
			if (rule.Stopped) return new AiPolicyVerdict(AiPolicyKind.Stopped);
			if (!rule.Enabled) return new AiPolicyVerdict(AiPolicyKind.Disabled);
			if (rule.Ceiling is not decimal ceiling || act is not IPageMoneyAct money) return new AiPolicyVerdict(AiPolicyKind.Allow);

			try
			{
				var amount = await money.AmountAsync(plan, scope, ct);
				if (amount == null) return new AiPolicyVerdict(AiPolicyKind.AmountUnknown, null, ceiling);
				var functional = await _currency.GetFunctionalCurrencyIdAsync(scope.CompanyId, null);
				decimal value;
				if (amount.CurrencyId == null || amount.CurrencyId == functional) value = amount.Value;
				else if (amount.FunctionalValue is decimal f) value = f;
				else return new AiPolicyVerdict(AiPolicyKind.NoRate, null, ceiling);
				value = await _rounding.RoundAsync(scope.CompanyId, value, functional);
				return Compare(value, ceiling, money.Files);
			}
			catch (Exception e) when (e is not OperationCanceledException)
			{
				_log?.LogError(e, "The amount of act {Act} could not be measured against the assistant's limit; refused.", act.Key);
				return new AiPolicyVerdict(AiPolicyKind.AmountUnknown, null, ceiling);
			}
		}

		/// <summary>At the ceiling is within it; above it files when the act can, and is refused when it cannot.</summary>
		public static AiPolicyVerdict Compare(decimal value, decimal ceiling, bool files) =>
			value <= ceiling ? new AiPolicyVerdict(AiPolicyKind.Allow, value, ceiling)
			: new AiPolicyVerdict(files ? AiPolicyKind.AboveCeilingFile : AiPolicyKind.AboveCeilingRefuse, value, ceiling);
	}

	// ---- the screen's side: listing and changing the rules ----------------------------------------------------

	public sealed record AiActPolicyInput(int? Id, string ActKey, string? Role, bool Enabled, decimal? MaxAmount);

	public interface IAiActPolicyStore
	{
		Task<IReadOnlyList<AiActPolicy>> ListAsync(int companyId, CancellationToken ct = default);
		Task<IReadOnlyList<AiActPolicyChange>> ChangesAsync(int companyId, int skip, int take, CancellationToken ct = default);
		Task<int> ChangeCountAsync(int companyId, CancellationToken ct = default);

		/// <summary>Adds or edits a rule. Returns the field that is wrong and why, or null when saved.</summary>
		Task<(string? Field, AskText? Error)> SaveAsync(int companyId, int? employeeId, AiActPolicyInput input,
			Func<string, string?, bool> roleIsKnown, Func<string, bool> actIsKnown, Func<string, bool> actMovesMoney,
			CancellationToken ct = default);

		Task<bool> RemoveAsync(int companyId, int? employeeId, int id, CancellationToken ct = default);
	}

	public sealed class AiActPolicyStore : IAiActPolicyStore
	{
		private readonly CrossDbContext _db;
		public AiActPolicyStore(CrossDbContext db) { _db = db; }

		public async Task<IReadOnlyList<AiActPolicy>> ListAsync(int companyId, CancellationToken ct = default) =>
			await _db.Set<AiActPolicy>().AsNoTracking().Where(r => r.CompanyId == companyId && r.RemovedAtUtc == null)
				.OrderBy(r => r.ActKey).ThenBy(r => r.Role).ToListAsync(ct);

		public async Task<IReadOnlyList<AiActPolicyChange>> ChangesAsync(int companyId, int skip, int take, CancellationToken ct = default) =>
			await _db.Set<AiActPolicyChange>().AsNoTracking().Where(c => c.CompanyId == companyId)
				.OrderByDescending(c => c.AtUtc).ThenByDescending(c => c.Id).Skip(skip).Take(take).ToListAsync(ct);

		public Task<int> ChangeCountAsync(int companyId, CancellationToken ct = default) =>
			_db.Set<AiActPolicyChange>().AsNoTracking().CountAsync(c => c.CompanyId == companyId, ct);

		/// <summary>The checks a rule must pass, field by field, before anything is written.</summary>
		public static (string? Field, AskText? Error) Validate(AiActPolicyInput i, IReadOnlyCollection<AiActPolicy> live,
			Func<string, string?, bool> roleIsKnown, Func<string, bool> actIsKnown, Func<string, bool> actMovesMoney)
		{
			var key = (i.ActKey ?? "").Trim();
			if (key.Length == 0) return ("ActKey", AskText.Of("اختر الإجراء.", "Choose the act."));
			if (key != AiActPolicy.EveryAct && !actIsKnown(key)) return ("ActKey", AskText.Of("إجراء غير معروف.", "An act this product does not know."));
			var role = string.IsNullOrWhiteSpace(i.Role) ? null : i.Role.Trim();
			if (role != null && !roleIsKnown(key, role)) return ("Role", AskText.Of("دور غير معروف لوحدة هذا الإجراء.", "A role this act's module does not know."));
			if (i.MaxAmount is decimal m)
			{
				if (m < 0) return ("MaxAmount", AskText.Of("الحد لا يكون سالبًا.", "The limit cannot be negative."));
				if (m > 999_999_999_999m) return ("MaxAmount", AskText.Of("الحد أكبر من المسموح.", "The limit is too large."));
				if (key == AiActPolicy.EveryAct || !actMovesMoney(key))
					return ("MaxAmount", AskText.Of("الحد المالي يخص إجراءً ينقل مالًا فقط.", "A money limit applies only to an act that moves money."));
			}
			if (key == AiActPolicy.EveryAct && role == null && i.MaxAmount == null && i.Enabled && i.Id == null)
				return ("Enabled", AskText.Of("قاعدة لكل الإجراءات ولكل الأدوار لا تفعل شيئًا وهي مفعّلة. أوقفها أو حدّد دورًا.",
					"A rule for every act and every role does nothing while enabled. Switch it off or choose a role."));
			if (live.Any(r => r.Id != i.Id && string.Equals(r.ActKey, key, StringComparison.OrdinalIgnoreCase) && r.Role == role))
				return ("Role", AskText.Of("توجد قاعدة لهذا الإجراء ولهذا الدور. عدّلها بدل إضافة ثانية.",
					"A rule for this act and this role already exists. Edit it instead of adding a second."));
			return (null, null);
		}

		internal static string Snapshot(AiActPolicy r) => JsonSerializer.Serialize(new Dictionary<string, object?>
		{
			["act"] = r.ActKey, ["role"] = r.Role, ["enabled"] = r.Enabled,
			["max"] = r.MaxAmount?.ToString(CultureInfo.InvariantCulture),
		});

		public async Task<(string? Field, AskText? Error)> SaveAsync(int companyId, int? employeeId, AiActPolicyInput input,
			Func<string, string?, bool> roleIsKnown, Func<string, bool> actIsKnown, Func<string, bool> actMovesMoney,
			CancellationToken ct = default)
		{
			if (companyId <= 0) return ("ActKey", AskText.Of("لا توجد شركة محدَّدة.", "No company is resolved."));
			var live = await _db.Set<AiActPolicy>().Where(r => r.CompanyId == companyId && r.RemovedAtUtc == null).ToListAsync(ct);
			var bad = Validate(input, live, roleIsKnown, actIsKnown, actMovesMoney);
			if (bad.Field != null) return bad;

			var now = DateTime.UtcNow;
			var role = string.IsNullOrWhiteSpace(input.Role) ? null : input.Role.Trim();
			if (input.Id is int id)
			{
				var row = live.FirstOrDefault(r => r.Id == id);
				if (row == null) return ("ActKey", AskText.Of("لم تعد هذه القاعدة موجودة.", "This rule no longer exists."));
				var before = Snapshot(row);
				row.ActKey = input.ActKey.Trim();
				row.Role = role;
				row.Enabled = input.Enabled;
				row.MaxAmount = input.MaxAmount;
				row.UpdatedAtUtc = now;
				row.UpdatedByEmployeeId = employeeId;
				_db.Set<AiActPolicyChange>().Add(new AiActPolicyChange
				{
					CompanyId = companyId, Policy = row, Change = AiActPolicyChangeKind.Edit,
					OldJson = before, NewJson = Snapshot(row), ByEmployeeId = employeeId, AtUtc = now,
				});
			}
			else
			{
				var row = new AiActPolicy
				{
					CompanyId = companyId, ActKey = input.ActKey.Trim(), Role = role, Enabled = input.Enabled,
					MaxAmount = input.MaxAmount, CreatedAtUtc = now, CreatedByEmployeeId = employeeId,
				};
				_db.Set<AiActPolicy>().Add(row);
				_db.Set<AiActPolicyChange>().Add(new AiActPolicyChange
				{
					CompanyId = companyId, Policy = row, Change = AiActPolicyChangeKind.Add,
					NewJson = Snapshot(row), ByEmployeeId = employeeId, AtUtc = now,
				});
			}
			// ONE SaveChanges: the rule and the record of the change land together or not at all.
			await _db.SaveChangesAsync(ct);
			return (null, null);
		}

		public async Task<bool> RemoveAsync(int companyId, int? employeeId, int id, CancellationToken ct = default)
		{
			var row = await _db.Set<AiActPolicy>().FirstOrDefaultAsync(r => r.CompanyId == companyId && r.Id == id && r.RemovedAtUtc == null, ct);
			if (row == null) return false;
			var now = DateTime.UtcNow;
			var before = Snapshot(row);
			row.RemovedAtUtc = now;
			row.RemovedByEmployeeId = employeeId;
			_db.Set<AiActPolicyChange>().Add(new AiActPolicyChange
			{
				CompanyId = companyId, Policy = row, Change = AiActPolicyChangeKind.Remove,
				OldJson = before, ByEmployeeId = employeeId, AtUtc = now,
			});
			await _db.SaveChangesAsync(ct);
			return true;
		}
	}
}
