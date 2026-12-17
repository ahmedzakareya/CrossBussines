using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Transactions;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CrossBuy.BL.Platform.Ai
{
	// =================================================================================================
	// AI-2 — WHAT THE ASSISTANT WAS ASKED TO DO, KEPT WHERE A RESTART CANNOT LOSE IT.
	//
	// The audit line in PageAssistant.RunAsync answers "did it do it, or did we stop it?" — but only for as long as
	// the log file lives, and only for somebody who can read a log file. This is the same answer, in a table, behind
	// a screen.
	//
	// THE RULE, IN TWO PHASES, AND WHY IT IS NOT THE ACT'S OWN TRANSACTION.
	//
	// An act writes through its module's own service, which opens and commits its own transaction — and for money
	// and stock that is one of the two writers, which nothing here may open, extend or wrap. So the record is written
	// AROUND the act, not inside it:
	//
	//   1. BEFORE the act: a row saying «Running». If that row cannot be written, the act does NOT run.
	//      No record, no act — an act the product cannot account for afterwards is not one it may perform.
	//   2. AFTER the act: the same row, now saying how it ended and which record it wrote. If THIS write fails, the
	//      act has already committed; it is not undone (a second path that reverses a committed write is a second
	//      writer), the row stays «Running» as evidence that it may have run, and a warning is logged.
	//
	// IN A SCOPE OF ITS OWN. Every write here opens a fresh DI scope, a fresh CrossDbContext and its own connection,
	// with any ambient System.Transactions transaction suppressed. So: an act's rollback cannot erase the «Running»
	// row (it committed on its own, before the act began), and an act's SaveChanges cannot flush a half-written row
	// (it was never in the act's change tracker). Registered as a SINGLETON on purpose: a singleton cannot be handed
	// the request's scoped context at all — the DI container's scope validation refuses it — so the separation is
	// enforced by the wiring, not by remembering it.
	//
	// WHAT IS NEVER WRITTEN TO THE APP LOG: PlanJson. It can name a patient, a diagnosis, an amount. The log line
	// carries the act, the screen, the outcome, the employee id and the trail id, as it did before.
	// =================================================================================================

	/// <summary>Who is running what, before it runs.</summary>
	public sealed record AiActRunStart(int CompanyId, int? EmployeeId, string ActKey, string Page,
		Guid? CorrelationId, string? PlanJson);

	public interface IAiActRunLog
	{
		/// <summary>Writes the «Running» row and returns its id, or null when it could not be written.</summary>
		/// <remarks>Null means the act must not run. Never throws for a database failure.</remarks>
		Task<long?> StartAsync(AiActRunStart start, CancellationToken ct = default);

		/// <summary>Records how a started run ended. False when the row could not be updated.</summary>
		Task<bool> FinishAsync(long id, int companyId, string outcome, string? code, int? entityId, string? entityUrl);

		/// <summary>One finished row for an attempt refused before any act was reached.</summary>
		Task<bool> RecordAsync(AiActRunStart start, string outcome, string? code);
	}

	public sealed class SqlAiActRunLog : IAiActRunLog
	{
		private readonly IServiceScopeFactory _scopes;
		private readonly ILogger<SqlAiActRunLog>? _log;

		public SqlAiActRunLog(IServiceScopeFactory scopes, ILogger<SqlAiActRunLog>? log = null)
		{
			_scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
			_log = log;
		}

		// EACH SCOPE IS BOUND TO THE RUN'S COMPANY (WorkerScope.ForCompany). A bare CreateScope() here had no resolved
		// company: harmless while AiActRun was only read-filtered, and a refusal of EVERY act once the company write guard
		// covers it (no «Running» row, no act). The company is the one the act runs in; a company of 0 writes nothing.
		/// The suppression matters only if somebody one day wraps a request in a TransactionScope: a new connection
		/// opened inside one would enlist in it, and the «Running» row would roll back with the act.
		private static TransactionScope Alone() =>
			new(TransactionScopeOption.Suppress, TransactionScopeAsyncFlowOption.Enabled);

		private static AiActRun Row(AiActRunStart s, string outcome, string? code, DateTime now) => new()
		{
			CompanyId = s.CompanyId,
			EmployeeId = s.EmployeeId,
			ActKey = Cap(s.ActKey, 120),
			Page = Cap(s.Page, 120),
			CorrelationId = s.CorrelationId,
			PlanJson = s.PlanJson is { Length: > 4000 } ? s.PlanJson[..4000] : s.PlanJson,
			Outcome = outcome,
			Code = code == null ? null : Cap(code, 40),
			StartedUtc = now,
			FinishedUtc = outcome == AiActRunOutcome.Running ? null : now,
		};

		public async Task<long?> StartAsync(AiActRunStart start, CancellationToken ct = default)
		{
			ArgumentNullException.ThrowIfNull(start);
			// A row that cannot say whose company it belongs to is not a record, and the act it would cover is
			// refused: the database would reject it too (CK_AiActRuns_Company).
			if (start.CompanyId <= 0) return null;
			try
			{
				using var alone = Alone();
				using var scope = WorkerScope.ForCompany(_scopes, start.CompanyId);
				var db = scope.ServiceProvider.GetRequiredService<CrossDbContext>();
				var row = Row(start, AiActRunOutcome.Running, null, DateTime.UtcNow);
				db.Set<AiActRun>().Add(row);
				await db.SaveChangesAsync(ct);
				alone.Complete();
				return row.Id;
			}
			catch (Exception e) when (e is not OperationCanceledException)
			{
				_log?.LogError(e, "Assistant act run could NOT be recorded; the act is refused. act={Act} page={Page}"
					+ " company={Company} employee={Employee}", start.ActKey, start.Page, start.CompanyId, start.EmployeeId);
				return null;
			}
		}

		public async Task<bool> FinishAsync(long id, int companyId, string outcome, string? code, int? entityId, string? entityUrl)
		{
			if (id <= 0 || companyId <= 0) return false;
			try
			{
				using var alone = Alone();
				using var scope = WorkerScope.ForCompany(_scopes, companyId);
				var db = scope.ServiceProvider.GetRequiredService<CrossDbContext>();

				// AN UPDATE BY KEY, WITH NO READ FIRST: an attached stub writes UPDATE … WHERE Id = @id. A row that is not
				// there fails the save, which is reported as false. The stub CARRIES ITS COMPANY as the original value, so
				// the company write guard compares the run's own company with this scope's, which is the same one.
				var row = new AiActRun { Id = id, CompanyId = companyId };
				db.Set<AiActRun>().Attach(row);
				row.Outcome = outcome;
				row.Code = code == null ? null : Cap(code, 40);
				row.EntityId = entityId;
				row.EntityUrl = entityUrl == null ? null : Cap(entityUrl, 400);
				row.FinishedUtc = DateTime.UtcNow;
				var entry = db.Entry(row);
				entry.Property(x => x.Outcome).IsModified = true;
				entry.Property(x => x.Code).IsModified = true;
				entry.Property(x => x.EntityId).IsModified = true;
				entry.Property(x => x.EntityUrl).IsModified = true;
				entry.Property(x => x.FinishedUtc).IsModified = true;
				await db.SaveChangesAsync(CancellationToken.None);
				alone.Complete();
				return true;
			}
			catch (Exception e)
			{
				_log?.LogWarning(e, "Assistant act run {Run} finished as {Outcome} but the ending could NOT be recorded;"
					+ " the row stays Running as evidence that the act may have run.", id, outcome);
				return false;
			}
		}

		public async Task<bool> RecordAsync(AiActRunStart start, string outcome, string? code)
		{
			ArgumentNullException.ThrowIfNull(start);
			if (start.CompanyId <= 0) return false;
			try
			{
				using var alone = Alone();
				using var scope = WorkerScope.ForCompany(_scopes, start.CompanyId);
				var db = scope.ServiceProvider.GetRequiredService<CrossDbContext>();
				db.Set<AiActRun>().Add(Row(start, outcome, code, DateTime.UtcNow));
				await db.SaveChangesAsync(CancellationToken.None);
				alone.Complete();
				return true;
			}
			catch (Exception e)
			{
				_log?.LogWarning(e, "A refused assistant act could not be recorded. act={Act} code={Code}", start.ActKey, code);
				return false;
			}
		}

		private static string Cap(string? s, int max)
			=> string.IsNullOrEmpty(s) ? "" : (s.Length <= max ? s : s[..max]);
	}

	/// <summary>What the person confirmed, as the record keeps it.</summary>
	public static class AiActRunPlan
	{
		public const int Max = 4000;

		/// Arabic kept as Arabic, not \uXXXX: a third of the room and readable in the table; HTML-significant characters
		/// are still escaped.
		private static readonly JsonSerializerOptions Kept = new()
		{
			Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All),
		};

		/// The confirm card as the person read it — the sentence and each field with its label — plus the values the
		/// act replays. Capped at <see cref="Max"/> characters: the replay values are dropped first, then fields from
		/// the end, so what survives is always what a person saw.
		public static string? Json(PagePlan? plan)
		{
			if (plan == null) return null;
			var fields = plan.Fields
				.Select(f => new Dictionary<string, string?> { ["key"] = f.Key, ["ar"] = f.Label?.Ar, ["en"] = f.Label?.En, ["value"] = f.Value })
				.ToList();
			object Shape(bool withValues, int take) => new Dictionary<string, object?>
			{
				["summary"] = plan.Summary == null ? null : new Dictionary<string, string> { ["ar"] = plan.Summary.Ar, ["en"] = plan.Summary.En },
				["fields"] = fields.Take(take).ToList(),
				["values"] = withValues ? plan.Parameters : null,
			};
			var json = JsonSerializer.Serialize(Shape(true, fields.Count), Kept);
			if (json.Length <= Max) return json;
			for (var take = fields.Count; take >= 0; take--)
			{
				json = JsonSerializer.Serialize(Shape(false, take), Kept);
				if (json.Length <= Max) return json;
			}
			return null;
		}

		/// <summary>The confirm card read back: the sentence, then each field as label and value.</summary>
		public static (AskText? Summary, IReadOnlyList<(AskText Label, string? Value)> Fields) Read(string? json)
		{
			var list = new List<(AskText, string?)>();
			if (string.IsNullOrWhiteSpace(json)) return (null, list);
			try
			{
				using var doc = JsonDocument.Parse(json);
				var root = doc.RootElement;
				AskText? summary = null;
				if (root.TryGetProperty("summary", out var s) && s.ValueKind == JsonValueKind.Object)
					summary = AskText.Of(Str(s, "ar") ?? "", Str(s, "en") ?? "");
				if (root.TryGetProperty("fields", out var f) && f.ValueKind == JsonValueKind.Array)
					foreach (var x in f.EnumerateArray())
						list.Add((AskText.Of(Str(x, "ar") ?? Str(x, "key") ?? "", Str(x, "en") ?? Str(x, "key") ?? ""), Str(x, "value")));
				return (summary, list);
			}
			catch (JsonException) { return (null, list); }

			static string? Str(JsonElement e, string name) =>
				e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
		}
	}

	/// <summary>How a row reads on the history screen.</summary>
	public enum AiActRunShown { Ran, Refused, Running, Unconfirmed, Error }

	public static class AiActRunState
	{
		/// <summary>How long a run may stay «Running» before it is shown as not confirmed.</summary>
		/// <remarks>Every act here is one request; none legitimately runs for minutes.</remarks>
		public static readonly TimeSpan Unconfirmed = TimeSpan.FromMinutes(10);

		/// NEVER A SUCCESS UNLESS THE ROW SAYS SO. A run still «Running» past the window, or one that threw, may or
		/// may not have committed; the screen says exactly that.
		public static AiActRunShown Of(string? outcome, DateTime startedUtc, DateTime nowUtc) => outcome switch
		{
			AiActRunOutcome.Ran => AiActRunShown.Ran,
			AiActRunOutcome.Refused => AiActRunShown.Refused,
			AiActRunOutcome.Error => AiActRunShown.Error,
			AiActRunOutcome.Running when nowUtc - startedUtc <= Unconfirmed => AiActRunShown.Running,
			_ => AiActRunShown.Unconfirmed,
		};

		public static AskText Said(AiActRunShown s) => s switch
		{
			AiActRunShown.Ran => AskText.Of("نُفِّذ", "Done"),
			AiActRunShown.Refused => AskText.Of("رُفِض، ولم يُنفَّذ شيء", "Refused; nothing was done"),
			AiActRunShown.Running => AskText.Of("قيد التنفيذ", "Running"),
			AiActRunShown.Error => AskText.Of("توقّف بخطأ — غير مؤكد", "Stopped on an error — not confirmed"),
			_ => AskText.Of("غير مؤكد — قد يكون نُفّذ", "Not confirmed — it may have run"),
		};

		/// <summary>Why a run was refused, in words.</summary>
		public static AskText Reason(string? code) => code switch
		{
			null or "" => AskText.Of("", ""),
			"not_permitted" => AskText.Of("لا يملك صلاحية هذا الإجراء", "No authority for this act"),
			"stopped" => AskText.Of("المساعد موقوف بأمر من إدارة النظام", "The assistant was stopped by an administrator"),
			"ceiling" => AskText.Of("بلغ أقصى عدد من الإجراءات في الساعة", "The hourly limit was reached"),
			"repeat" => AskText.Of("الإجراء نفسه بالقيم نفسها قبل دقائق", "The same act with the same values minutes earlier"),
			"plan_expired" => AskText.Of("انتهت صلاحية الخطة قبل التأكيد", "The plan expired before it was confirmed"),
			"not_ready" => AskText.Of("الخطة غير مكتملة", "The plan was incomplete"),
			"unknown_action" => AskText.Of("إجراء غير معروف على هذه الشاشة", "An act this screen does not know"),
			"audit_unavailable" => AskText.Of("تعذّر تسجيل التشغيل، فلم يُنفَّذ", "The run could not be recorded, so it did not run"),
			"exception" => AskText.Of("خطأ أثناء التنفيذ", "An error while running"),
			_ => AskText.Of("رفضه الإجراء: \u2066" + code + "\u2069", "Refused by the act: " + code),
		};
	}

	/// <summary>Who may see a run, and who may see what was confirmed in it.</summary>
	public static class AiActRunAccess
	{
		/// <param name="own">The viewer is the employee the run was for.</param>
		/// <param name="companyAdmin">The viewer holds company administration or platform security.</param>
		/// <param name="mayRun">The viewer holds the act's own authority (they could have run it themselves).</param>
		/// <param name="mayRead">The viewer may read the act's own screen (clinical read for a clinical act, …).</param>
		/// <remarks>
		/// The row (act, person, time, outcome) is seen by its own employee, by a company administrator, and by anybody
		/// who holds the act's own authority. What was confirmed — names, diagnoses, amounts — additionally needs the
		/// screen's own read permission, whoever the viewer is: being an administrator is not a clinical right.
		/// </remarks>
		public static (bool See, bool Details) Decide(bool own, bool companyAdmin, bool mayRun, bool mayRead)
		{
			var see = own || companyAdmin || mayRun;
			return (see, see && mayRead);
		}
	}
}
