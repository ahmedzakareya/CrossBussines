using System.Globalization;
using System.Text.Json;

namespace CrossBuy.BL.CrmIdentity
{
	/// CRM C10 — what the automation engine decides, with no database: which triggers exist and which record each one
	/// is about, whether a rule's conditions hold, which actions a rule may carry, which right each action needs from the
	/// rule's owner, when a timed trigger is due, and when the loop guard stops a run. Shadow-tested in
	/// CrmAutomationLogicTests.
	public static class CrmAutomationLogic
	{
		public sealed record Cond(string F, string Op, string? V);
		/// A = activity type | notify target | field; B = subject | title | value; C = English subject | body; N = days | tag id | sequence id.
		public sealed record Act(string Kind, string? A, string? B, string? C, int N);
		public sealed record Field(string Key, bool Numeric, string[]? Choices);

		// ---------------- triggers ----------------
		public static readonly string[] Triggers =
			{ "LeadCreated", "LeadStatusChanged", "LeadReplied", "LeadNotContacted", "OpportunityStageChanged", "DealIdle", "TicketCreated", "TicketReplied" };

		public static bool IsTrigger(string? t) => t != null && Array.IndexOf(Triggers, t) >= 0;

		/// The record a trigger is about — the record whose fields the conditions read and the actions touch.
		public static string EntityOf(string trigger) => trigger switch
		{
			"LeadCreated" or "LeadStatusChanged" or "LeadReplied" or "LeadNotContacted" => "Lead",
			"OpportunityStageChanged" or "DealIdle" => "Opportunity",
			"TicketCreated" or "TicketReplied" => "Ticket",
			_ => throw new ArgumentOutOfRangeException(nameof(trigger), trigger, "unknown trigger"),
		};

		/// Timed triggers are found by the worker's sweep, not raised by a save. LeadNotContacted counts hours, DealIdle days.
		public static bool IsTimed(string trigger) => trigger is "LeadNotContacted" or "DealIdle";
		public static bool AfterInHours(string trigger) => trigger == "LeadNotContacted";

		/// A timed rule is due when the record has been untouched for the rule's span. The caller passes the last touch
		/// (the latest activity, or the record's creation when it has none).
		public static bool TimedDue(string trigger, int after, DateTime lastTouchUtc, DateTime nowUtc)
		{
			if (!IsTimed(trigger) || after <= 0) return false;
			var span = AfterInHours(trigger) ? TimeSpan.FromHours(after) : TimeSpan.FromDays(after);
			return nowUtc - lastTouchUtc >= span;
		}

		// ---------------- fields ----------------
		public static readonly string[] LeadStatuses = { "New", "Contacted", "Qualified", "Converted", "Lost" };
		public static readonly string[] Stages = { "Prospecting", "Qualification", "Proposal", "Negotiation", "Won", "Lost" };
		public static readonly string[] Priorities = { "Low", "Normal", "High", "Urgent" };
		public static readonly string[] TicketStatuses = { "New", "Open", "Pending", "Resolved", "Closed" };

		/// The fields a condition may read, per record. "Owner" reads as the owner's employee id (empty when unassigned).
		public static IReadOnlyList<Field> FieldsOf(string entity) => entity switch
		{
			"Lead" => new[] { new Field("Status", false, LeadStatuses), new Field("Source", false, null), new Field("Segment", false, null),
				new Field("EstimatedValue", true, null), new Field("Score", true, null), new Field("Owner", false, null) },
			"Opportunity" => new[] { new Field("Stage", false, Stages), new Field("Amount", true, null), new Field("Probability", true, null), new Field("Owner", false, null) },
			"Ticket" => new[] { new Field("Priority", false, Priorities), new Field("Status", false, TicketStatuses), new Field("Category", false, null),
				new Field("Channel", false, null), new Field("Owner", false, null) },
			_ => Array.Empty<Field>(),
		};

		public static readonly string[] Ops = { "eq", "ne", "gt", "gte", "lt", "lte", "contains", "empty", "notempty" };
		static bool NumericOp(string op) => op is "gt" or "gte" or "lt" or "lte";
		static bool ValueLess(string op) => op is "empty" or "notempty";

		/// Null when the condition is well formed for this record; otherwise the rule it breaks (shown under the row).
		public static string? CheckCond(string entity, Cond c)
		{
			var f = FieldsOf(entity).FirstOrDefault(x => x.Key == c.F);
			if (f == null) return "cond:field";
			if (Array.IndexOf(Ops, c.Op) < 0) return "cond:op";
			if (NumericOp(c.Op) && !f.Numeric) return "cond:op-numeric";
			if (c.Op == "contains" && f.Numeric) return "cond:op-text";
			if (ValueLess(c.Op)) return null;
			if (string.IsNullOrWhiteSpace(c.V)) return "cond:value";
			if (f.Numeric && !decimal.TryParse(c.V, NumberStyles.Number, CultureInfo.InvariantCulture, out _)) return "cond:value-number";
			if (f.Choices != null && (c.Op is "eq" or "ne") && Array.IndexOf(f.Choices, c.V.Trim()) < 0) return "cond:value-choice";
			return null;
		}

		/// Every condition must hold (AND). No conditions = always.
		public static bool Holds(IReadOnlyDictionary<string, object?> record, IEnumerable<Cond> conds)
		{
			foreach (var c in conds) if (!HoldsOne(record.TryGetValue(c.F, out var v) ? v : null, c)) return false;
			return true;
		}

		static bool HoldsOne(object? value, Cond c)
		{
			var text = value switch { null => "", decimal d => d.ToString(CultureInfo.InvariantCulture), int i => i.ToString(CultureInfo.InvariantCulture), _ => value.ToString()!.Trim() };
			switch (c.Op)
			{
				case "empty": return text.Length == 0;
				case "notempty": return text.Length > 0;
				case "eq": return string.Equals(text, (c.V ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
				case "ne": return !string.Equals(text, (c.V ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
				case "contains": return text.Length > 0 && text.Contains((c.V ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
			}
			if (!decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var a)
				|| !decimal.TryParse(c.V, NumberStyles.Number, CultureInfo.InvariantCulture, out var b)) return false;
			return c.Op switch { "gt" => a > b, "gte" => a >= b, "lt" => a < b, "lte" => a <= b, _ => false };
		}

		// ---------------- actions ----------------
		public static readonly string[] ActionKinds = { "Task", "Notify", "SetField", "AddTag", "StartSequence" };
		public const int MaxActions = 5;
		public const int MaxConditions = 6;

		/// The fields an action may WRITE. Deliberately narrow: no stage, no amount, no won/converted — those move money
		/// (a won deal creates the financial customer and feeds the sales order), and money stays with people.
		public static IReadOnlyList<Field> WritableOf(string entity) => entity switch
		{
			"Lead" => new[] { new Field("Status", false, new[] { "New", "Contacted", "Qualified", "Lost" }), new Field("Segment", false, null) },
			"Opportunity" => new[] { new Field("Probability", true, null) },
			"Ticket" => new[] { new Field("Priority", false, Priorities) },
			_ => Array.Empty<Field>(),
		};

		/// Null when the action is well formed for this record; otherwise the rule it breaks.
		public static string? CheckAct(string entity, Act a)
		{
			switch (a.Kind)
			{
				case "Task":
					if (string.IsNullOrWhiteSpace(a.B)) return "act:subject";
					if (a.N is < 0 or > 365) return "act:days";
					return null;
				case "Notify":
					if (a.A is not ("owner" or "ruleOwner")) return "act:to";
					if (string.IsNullOrWhiteSpace(a.B)) return "act:title";
					return null;
				case "SetField":
					var f = WritableOf(entity).FirstOrDefault(x => x.Key == a.A);
					if (f == null) return "act:field";
					if (string.IsNullOrWhiteSpace(a.B)) return "act:value";
					if (f.Numeric) return int.TryParse(a.B, NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) && p is >= 0 and <= 100 ? null : "act:value-percent";
					if (f.Choices != null && Array.IndexOf(f.Choices, a.B.Trim()) < 0) return "act:value-choice";
					return a.B.Trim().Length > 60 ? "act:value-long" : null;
				case "AddTag":
					return a.N > 0 ? null : "act:tag";
				case "StartSequence":
					if (entity != "Lead") return "act:sequence-lead";
					return a.N > 0 ? null : "act:sequence";
				default:
					return "act:kind";
			}
		}

		/// The right the rule's OWNER must hold, on the record's owner, for this action to run. Telling someone is a read;
		/// anything that changes the record, starts a send or files a task is an edit.
		public static string RightFor(string kind) => kind == "Notify" ? "read" : "edit";

		/// A SetField that writes the field a trigger listens to raises that trigger again — the loop the guard exists for.
		public static string? RaisesTrigger(string entity, Act a) =>
			a.Kind == "SetField" && entity == "Lead" && a.A == "Status" ? "LeadStatusChanged" : null;

		// ---------------- whom a rule runs as ----------------
		/// The employee a rule's actions run as, or null: a rule with no owner (written before C10) does not run at all
		/// ("no-owner"); it never falls back to anyone's rights. The engine and the rules screen ask this one question, so
		/// a rule the screen marks "no owner — not running" is exactly a rule the engine refuses.
		public static int? RunAs(int? ownerEmployeeId) => ownerEmployeeId is > 0 ? ownerEmployeeId : null;

		/// Why a rule will not run however it is triggered, or null when it can: "no-owner" (none recorded) or
		/// "owner-gone" (recorded, but not an active employee of this company). ownerAvailable is exactly the engine's
		/// test - IBusinessContextFactory.ForEmployeeAsync with NO orphan fallback yields this company's context only for
		/// an existing, active employee of this company - so the screen's red badge and the engine's refusal are one
		/// fact. The codes are the ones the run log records.
		public static string? IdleReason(int? ownerEmployeeId, bool ownerAvailable) =>
			RunAs(ownerEmployeeId) == null ? "no-owner" : ownerAvailable ? null : "owner-gone";

		/// How many rules will not run until someone saves them (switched-off rules count too: switching one on does not
		/// give it an owner).
		public static int NeedingOwner(IEnumerable<(int? Owner, bool Available)> rules) => rules.Count(r => IdleReason(r.Owner, r.Available) != null);

		/// Who caused a run, as the run log stores it: "emp:<id>" (a person on a staff screen), "worker" (the scheduled
		/// pass), "rule" (another rule's action). Returns the employee for the first form, otherwise null - a system
		/// actor, or a row written before the actor was recorded as a person.
		public static int? ActorEmployee(string? causedBy) =>
			causedBy != null && causedBy.StartsWith("emp:", StringComparison.Ordinal) && int.TryParse(causedBy.AsSpan(4), out var id) && id > 0 ? id : null;

		public static string ActorOf(int employeeId) => "emp:" + employeeId;

		// ---------------- loop guard ----------------
		public const int MaxDepth = 3;
		public const int StormLimit = 5;
		public static readonly TimeSpan StormWindow = TimeSpan.FromHours(1);

		/// Null = run. Otherwise why the run stops: "depth" (a chain of rules triggering rules ran too deep), "repeat"
		/// (this rule already ran on this record in the same chain), "storm" (it ran on this record StormLimit times
		/// within the hour — the loop that crosses requests or worker passes).
		public static string? Guard(int depth, bool alreadyInChain, int runsInWindow)
		{
			if (depth > MaxDepth) return "depth";
			if (alreadyInChain) return "repeat";
			if (runsInWindow >= StormLimit) return "storm";
			return null;
		}

		// ---------------- storage ----------------
		static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

		public static List<Cond> ParseConds(string? json)
		{
			if (string.IsNullOrWhiteSpace(json)) return new();
			try { return JsonSerializer.Deserialize<List<Cond>>(json, Json)?.Where(c => c != null && c.F != null && c.Op != null).ToList() ?? new(); }
			catch (JsonException) { return new(); }
		}

		public static List<Act> ParseActs(string? json)
		{
			if (string.IsNullOrWhiteSpace(json)) return new();
			try { return JsonSerializer.Deserialize<List<Act>>(json, Json)?.Where(a => a != null && a.Kind != null).ToList() ?? new(); }
			catch (JsonException) { return new(); }
		}

		public static string? Write<T>(IReadOnlyCollection<T> items) => items.Count == 0 ? null : JsonSerializer.Serialize(items);
	}
}
