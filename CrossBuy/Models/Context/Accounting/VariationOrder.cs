using System.ComponentModel.DataAnnotations.Schema;

namespace CrossBuy.Models.Context.Accounting
{
	// Projects & Contracting — P6-د: variation order (أمر تغيير). OPERATIONAL / estimate only — NO GL.
	// On approve: New lines → inserted as BOQ items tagged VariationOrderId; Adjust lines → applied in place to the
	// existing BoqItem (Qty/UnitPrice) keeping the old snapshot on the line. Approved value adds to the revised contract
	// value (original ContractValue stays). Financial effect only later via billings/issues on the new/revised items.
	public class VariationOrder
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		public int ProjectId { get; set; }              // → Project (P0)
		public int VoNo { get; set; }                   // sequence per project
		public string? Description { get; set; }
		public string? DescriptionEn { get; set; }      // English twin (shown when UI is not Arabic; falls back to Description)
		public string? Reason { get; set; }
		public decimal Value { get; set; }              // derived Σ line changes (+/-)
		public string Status { get; set; } = "Draft";   // see VariationOrderStatuses; only Approved changes the BOQ
		public DateTime? CreatedAt { get; set; }
		public int? CreatedBy { get; set; }
		public DateTime? ApprovedAt { get; set; }       // the CLIENT accepted it (it is applied to the BOQ then)
		public int? ApprovedBy { get; set; }            // the employee who recorded the client's acceptance

		// The workflow (gap §12 phase 1, 2026-12-18; columns from projects_phase1_variation_workflow.sql).
		public DateTime? SubmittedAt { get; set; }
		public int? SubmittedBy { get; set; }
		public DateTime? ClientSentAt { get; set; }     // the internal review passed; the order went to the client
		public int? ClientSentBy { get; set; }          // the internal reviewer - never the preparer
		public string? ClientRef { get; set; }          // the client's letter / reference for the order
		public DateTime? RejectedAt { get; set; }
		public int? RejectedBy { get; set; }
		public string? DecisionNote { get; set; }       // why it was returned or rejected
		public int TimeExtensionDays { get; set; }      // added to the project end date when the client accepts

		public List<VariationOrderLine> Lines { get; set; } = new();
	}

	// THE ONLY LEGAL MOVES of a variation order (gap §12 phase 1, 2026-12-18). A table, so a test can assert the
	// state machine directly and the screen can ask the same question the service enforces.
	//   Draft -> Submitted                       the preparer puts it up for internal review
	//   Submitted -> Returned | ClientPending | Rejected   the reviewer (never the preparer) decides
	//   Returned -> Submitted                    corrected and put up again (Returned is editable)
	//   ClientPending -> Approved | Rejected     the client's answer, recorded by an employee
	// Approved is the ONLY state that touches the BOQ and the contract value; Approved and Rejected are final.
	public static class VariationOrderStatuses
	{
		public const string Draft = "Draft", Submitted = "Submitted", Returned = "Returned",
			ClientPending = "ClientPending", Approved = "Approved", Rejected = "Rejected";

		public static readonly IReadOnlyList<string> All = new[] { Draft, Submitted, Returned, ClientPending, Approved, Rejected };

		public static readonly IReadOnlyDictionary<string, string[]> LegalNext = new Dictionary<string, string[]>(StringComparer.Ordinal)
		{
			[Draft] = new[] { Submitted },
			[Submitted] = new[] { Returned, ClientPending, Rejected },
			[Returned] = new[] { Submitted },
			[ClientPending] = new[] { Approved, Rejected },
			[Approved] = Array.Empty<string>(),
			[Rejected] = Array.Empty<string>(),
		};

		public static bool CanMove(string? from, string to) =>
			from != null && LegalNext.TryGetValue(from, out var next) && Array.IndexOf(next, to) >= 0;

		public static bool IsEditable(string? status) => status == Draft || status == Returned;
	}

	public class VariationOrderLine
	{
		public int ID { get; set; }
		public int VariationOrderId { get; set; }       // → VariationOrder
		public string Kind { get; set; } = "New";       // New (add BOQ item) | Adjust (revise an existing item)
		public int? BoqItemId { get; set; }             // Adjust: the existing BOQ item
		public string? Code { get; set; }
		public string? Description { get; set; }
		public string? DescriptionEn { get; set; }
		public string? Unit { get; set; }
		public decimal Quantity { get; set; }
		public decimal UnitPrice { get; set; }
		public decimal? MaterialCost { get; set; }
		public decimal? LaborCost { get; set; }
		public decimal? SubcontractCost { get; set; }
		public decimal? EquipmentCost { get; set; }
		public decimal? OldQuantity { get; set; }        // Adjust: snapshot of the original
		public decimal? OldUnitPrice { get; set; }

		[NotMapped] public decimal LineValue => Math.Round(Quantity * UnitPrice, 2);
		[NotMapped] public decimal OldValue => Math.Round((OldQuantity ?? 0m) * (OldUnitPrice ?? 0m), 2);
		// value change this line contributes to the VO total: New = its value ; Adjust = new − old
		[NotMapped] public decimal ValueChange => Kind == "Adjust" ? Math.Round(LineValue - OldValue, 2) : LineValue;

		[ForeignKey(nameof(VariationOrderId))]
		public VariationOrder? Order { get; set; }
	}
}
