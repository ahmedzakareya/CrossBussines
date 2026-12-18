using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using CrossBuy.BL.Construction;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// Projects & Contracting — P4 progress billing (المستخلص). Built from a Confirmed ProjectProgress.
	// Posts ONLY via existing services: invoice (W+T) via ReceivableService.CreateSalesInvoiceAsync +
	// retention (Dr 1104) & advance recovery (Dr 2104) as ProjectId-tagged settlement receipts via
	// CreateReceiptAsync — so the AR subledger (ar_sub) stays reconciled. No new accounting writer.

	public class BillingLineView
	{
		public int? BoqItemId { get; set; }
		public string? Code { get; set; }
		public string Description { get; set; } = "";
		public decimal CumulativeExecutedValue { get; set; }
		public decimal PreviouslyBilledValue { get; set; }
		public decimal PeriodValue { get; set; }
	}

	public class BillingPreview
	{
		public Project? Project { get; set; }
		public ProjectProgress? Progress { get; set; }
		public int BillingId { get; set; }             // 0 = new
		public int BillingNo { get; set; }
		public DateTime BillingDate { get; set; }
		public string Status { get; set; } = "Draft";
		public string? Note { get; set; }
		public List<BillingLineView> Lines { get; set; } = new();
		public decimal GrossWork { get; set; }         // W
		public decimal TaxRate { get; set; }
		public decimal TaxAmount { get; set; }         // T
		public decimal RetentionPercent { get; set; }
		public decimal RetentionAmount { get; set; }   // R
		public decimal AdvancePercent { get; set; }
		public decimal AdvanceBalance { get; set; }    // remaining 2104 for project (cap)
		public decimal AdvanceRecoveryAmount { get; set; }  // A
		public decimal NetDue { get; set; }            // W+T−R−A
		public List<ProjectProgress> BillableMeasurements { get; set; } = new();   // Confirmed & not yet billed

		// ---- lifecycle evidence, for the screen ----
		// Carried on the preview so the view renders WHO and WHEN without a second query, and so the
		// decision about what the current user may do next is made in one place rather than in Razor.
		public int BillingIdOrZero => BillingId;
		public int? CreatedBy { get; set; }      public DateTime? CreatedAt { get; set; }
		public int? UpdatedBy { get; set; }      public DateTime? UpdatedAt { get; set; }
		public int? SubmittedBy { get; set; }    public DateTime? SubmittedAt { get; set; }
		public int? ApprovedBy { get; set; }     public DateTime? ApprovedAt { get; set; }
		public int? PostedBy { get; set; }       public DateTime? PostedAt { get; set; }
		public Dictionary<int, string> ActorNames { get; set; } = new();
		public string ActorName(int? id) => id is int i && ActorNames.TryGetValue(i, out var n) ? n : "";

		// TRUE when the signed-in viewer prepared this billing. The screen uses it to explain why the
		// approve button is absent instead of silently omitting it - an unexplained missing control is
		// indistinguishable from a bug.
		public bool ViewerPreparedIt { get; set; }
	}

	// One Submitted billing that a specific caller is entitled to act on. Deliberately a small read
	// model rather than the entity: the inbox needs to render and navigate, not to mutate.
	public sealed record PendingBillingApproval(
		int BillingId, int BillingNo, int ProjectId, string ProjectCode, string ProjectName, string? ProjectNameEn,
		int? PreparedBy, DateTime? SubmittedAt, decimal NetDue, string Status);

	public interface IProgressBillingService
	{
		Task<List<ProgressBilling>> GetBillingsAsync(int companyId, int projectId);
		Task<ProgressBilling?> GetAsync(int companyId, int id);
		Task<BillingPreview> BuildPreviewAsync(int companyId, int projectId, int? progressId, int? billingId, decimal? taxRateOverride, int viewerEmployeeId);
		Task<(bool ok, string? error, int id)> SaveDraftAsync(int companyId, int projectId, int billingId, int progressId, DateTime date, decimal taxRate, string? note, int actorEmployeeId);
		Task<(bool ok, string? error)> SubmitAsync(int companyId, int id, int actorEmployeeId);
		Task<(bool ok, string? error)> ApproveAsync(int companyId, int id, int actorEmployeeId);
		Task<(bool ok, string? error)> ReturnAsync(int companyId, int id, int actorEmployeeId);
		Task<(bool ok, string? error)> PostAsync(int companyId, int id, int actorEmployeeId);
		Task<(bool ok, string? error)> DeleteAsync(int companyId, int id);

		// The inbox reader. Returns the Submitted billings THIS caller may actually approve - the approval
		// inbox is another entry point into these same rules, never a second workflow.
		Task<IReadOnlyList<PendingBillingApproval>> PendingApprovalsForAsync(
			CrossBuy.Models.Platform.BusinessContext context, CancellationToken cancellationToken = default);
	}

	public class ProgressBillingService : IProgressBillingService
	{
		private readonly CrossDbContext _db;
		private readonly IReceivableService _ar;
		private readonly IProgressService _progress;
		private readonly IContractService _contract;
		private readonly ICommercialRevisionService _commercialRevisions;
		// The canonical event backbone. It REFUSES to record outside an ambient transaction (ADR-001),
		// which is why every lifecycle method below now opens a ScopedTx even when its own write is a
		// single row: the fact and its event have to share one fate, or a rolled-back approval would
		// still have told the rest of the platform it happened.
		private readonly CrossBuy.BL.Platform.IBusinessEventService _events;
		// Asked for billing-approve when building the inbox, so the inbox cannot answer a permission
		// question the access service owns.
		private readonly IProjectsAccessService _access;
		public ProgressBillingService(CrossDbContext db, IReceivableService ar, IProgressService progress, IContractService contract,
			CrossBuy.BL.Platform.IBusinessEventService events, IProjectsAccessService access,
			ICommercialRevisionService commercialRevisions)
		{ _db = db; _ar = ar; _progress = progress; _contract = contract; _events = events; _access = access; _commercialRevisions = commercialRevisions; }

		// Surfaced to the user as-is, because "you cannot do that" without the reason is what makes a
		// workflow control feel like a bug. Public so the view and the tests name the same string.
		public const string SelfApprovalRefused = "You cannot approve a certificate that you prepared yourself";

		// Gap 12/0.4. Shown to the poster, so in the language of the screen.
		private static bool Ar => System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		public static string FiguresChangedRefused => Ar
			? "تغيّرت أرقام المستخلص منذ اعتماده، فلا يجوز ترحيله كما هو. أعِده إلى مُعِدّه ليحفظه من جديد ثم يُعتمد على الأرقام الصحيحة."
			: "The certificate's figures have changed since it was approved, so it cannot be posted as it is. Return it to its preparer to save it again and have it approved on the correct figures.";

		// ---- the lifecycle event ----
		//
		// ONE emitter for every transition, so the payload shape and the dedup rule cannot drift between
		// them. Called INSIDE the caller's ScopedTx and BEFORE its commit, which is the contract the
		// kernel enforces: an event for a transaction that rolls back is never written.
		//
		// THE DEDUP KEY IS THE TRANSITION ITSELF - billing id plus target state - AND, FOR THE TWO
		// TRANSITIONS THAT CAN HAPPEN MORE THAN ONCE, THE ROUND THEY BELONG TO.
		//
		// WHAT WAS BROKEN. The key was billing + action for every transition. Submitted and Returned
		// are the two the state machine lets a billing reach repeatedly - Submitted -> Returned ->
		// Submitted is a legal cycle - so a resubmission deduplicated against the FIRST submission:
		// RecordAsync returned the original event id, no second fact was written, and a consumer that
		// opens approval work on a submission created nothing for the second request. The approver was
		// never asked again.
		//
		// POSTED KEEPS THE OLD KEY, deliberately: a billing is posted at most once.
		//
		// APPROVED KEEPS THE OLD KEY FOR ITS FIRST ROUND ONLY (gap 12/0.4, 2026-12-17). Approved -> Returned
		// is now legal, so a billing can be approved again in a later round. Under the old key that second
		// approval deduplicated against the first: no fact was written and the round's approval task never
		// closed. Round 1 (and a legacy billing with no round) keeps the old key, so no fact already in
		// the log loses its dedup identity; round 2 onward carries its round.
		private Task EmitAsync(ProgressBilling hdr, string action, int actorEmployeeId,
			int? approvalCycle, CancellationToken cancellationToken = default)
		=> _events.RecordAsync(new CrossBuy.Models.Platform.BusinessEventRecord
		{
			EntityCode = CrossBuy.BL.Platform.EntityRegistry.ProjectBilling,
			EntityId = hdr.ID,
			EventType = $"{CrossBuy.BL.Platform.EntityRegistry.ProjectBilling}.{action}",
			PayloadVersion = ProgressBillingEventPayload.Version,
			Visibility = CrossBuy.Models.Platform.BusinessEventVisibility.Internal,
			// billing 12 can only be approved once; a second attempt is the same fact, not a new one.
			// A SUBMISSION OR A RETURN is only the same fact when it is the same ROUND.
			DedupKey = approvalCycle is int cycle
					   && (action == ProgressBillingEvents.Submitted
						   || action == ProgressBillingEvents.Returned
						   || (action == ProgressBillingEvents.Approved && cycle > 1))
				? $"projectbilling:{hdr.ID}:{action}:cycle:{cycle}"
				: $"projectbilling:{hdr.ID}:{action}",
			Payload = new ProgressBillingEventPayload
			{
				BillingId = hdr.ID,
				BillingNo = hdr.BillingNo,
				ProjectId = hdr.ProjectId,
				ProgressId = hdr.ProgressId,
				CustomerId = hdr.CustomerId,
				Status = hdr.Status,
				GrossWork = hdr.GrossWork,
				NetDue = hdr.NetDue,
				ActorEmployeeId = actorEmployeeId,
				// Financial document ids only once they exist - identifiers, never the documents.
				SalesInvoiceId = hdr.SalesInvoiceId,
				RetentionReceiptId = hdr.RetentionReceiptId,
				AdvanceReceiptId = hdr.AdvanceReceiptId,
				ApprovalCycle = approvalCycle,
			},
		}, cancellationToken);

		// ---- WHERE THE ROUND COMES FROM -------------------------------------------------------
		//
		// FROM THE LEDGER, which is the only durable record of how many times this billing has been
		// put up for approval. Not from a timestamp, not from the title, not from a task id, and not
		// from a new column - the facts are already persisted and they already answer the question.
		//
		// Both reads run inside the caller's ScopedTx, against the same DbContext, so they see this
		// transaction's own writes and a rolled-back transition leaves neither the event nor the
		// count behind.
		//
		// COMPANY IS IN EVERY PREDICATE. A ledger row belongs to one tenant, and a count that spanned
		// companies would hand one tenant's round number to another's billing.

		/// The round a NEW submission opens: one more than the billing has already had.
		private async Task<int> NextSubmissionCycleAsync(int companyId, int billingId,
			CancellationToken cancellationToken = default)
			=> await _db.BusinessEvents.AsNoTracking()
				.CountAsync(e => e.CompanyID == companyId
							  && e.EntityType == CrossBuy.BL.Platform.EntityRegistry.ProjectBilling
							  && e.EntityId == billingId
							  && e.EventType == SubmittedEventType, cancellationToken) + 1;

		/// The round a DECISION answers: the one the newest submission opened.
		///
		/// READ BACK FROM THE SUBMISSION'S OWN PAYLOAD rather than recomputed, and that is what makes
		/// this safe across the change. A billing submitted BEFORE rounds existed carries no cycle, so
		/// its decision carries none either and closes the legacy work that submission opened. One
		/// submitted after carries its round, and the decision carries the same one. Recomputing a
		/// count here would stamp "1" onto a decision whose submission had no round at all, and the
		/// approver's task would never close.
		private async Task<int?> OpenCycleAsync(int companyId, int billingId,
			CancellationToken cancellationToken = default)
		{
			var payload = await _db.BusinessEvents.AsNoTracking()
				.Where(e => e.CompanyID == companyId
						 && e.EntityType == CrossBuy.BL.Platform.EntityRegistry.ProjectBilling
						 && e.EntityId == billingId
						 && e.EventType == SubmittedEventType)
				.OrderByDescending(e => e.EventId)
				.Select(e => e.Payload)
				.FirstOrDefaultAsync(cancellationToken);

			if (string.IsNullOrWhiteSpace(payload)) return null;

			// TOLERANT ON PURPOSE. A payload this service did not write, or one written by an older
			// version, must not throw in the middle of an approval - it means "no recorded round".
			try
			{
				var node = System.Text.Json.Nodes.JsonNode.Parse(payload)?["approvalCycle"];
				if (node is null) return null;
				int cycle = node.GetValue<int>();
				return cycle > 0 ? cycle : null;
			}
			catch (System.Text.Json.JsonException) { return null; }
			catch (FormatException) { return null; }
			catch (InvalidOperationException) { return null; }
		}

		private static readonly string SubmittedEventType =
			$"{CrossBuy.BL.Platform.EntityRegistry.ProjectBilling}.{ProgressBillingEvents.Submitted}";

		private static decimal R(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);

		// The approved certificate against a fresh recompute: every total, and every line's period value.
		private static bool SameFigures(ProgressBilling approved, BillingPreview now)
		{
			if (approved.GrossWork != now.GrossWork || approved.TaxAmount != now.TaxAmount
				|| approved.RetentionAmount != now.RetentionAmount
				|| approved.AdvanceRecoveryAmount != now.AdvanceRecoveryAmount
				|| approved.NetDue != now.NetDue) return false;
			// Compared as NUMBERS per BOQ line, never as text: a value re-read from the database carries the
			// column's scale (5000.00) and a fresh one may not (5000), and decimal equality ignores scale.
			static Dictionary<int, decimal> ByLine(IEnumerable<(int? boq, decimal value)> lines) => lines
				.GroupBy(l => l.boq ?? 0).ToDictionary(g => g.Key, g => g.Sum(l => l.value));
			var was = ByLine(approved.Lines.Select(l => (l.BoqItemId, l.PeriodValue)));
			var now2 = ByLine(now.Lines.Select(l => (l.BoqItemId, l.PeriodValue)));
			return was.Keys.Union(now2.Keys).All(k => (was.TryGetValue(k, out var a) ? a : 0m) == (now2.TryGetValue(k, out var c) ? c : 0m));
		}
		private AccountMap? _map;
		private AccountMap Map => _map ??= new AccountMap(_db);

		public Task<List<ProgressBilling>> GetBillingsAsync(int companyId, int projectId) =>
			_db.ProgressBillings.AsNoTracking()
				.Where(b => b.CompanyID == companyId && b.ProjectId == projectId)
				.OrderByDescending(b => b.BillingNo).ToListAsync();

		public Task<ProgressBilling?> GetAsync(int companyId, int id) =>
			_db.ProgressBillings.AsNoTracking().Include(b => b.Lines).FirstOrDefaultAsync(b => b.ID == id && b.CompanyID == companyId);

		// previously-billed value per BOQ item = Σ PeriodValue over POSTED billings of the project (excluding `exceptBillingId`)
		private async Task<Dictionary<string, decimal>> PreviouslyBilledAsync(int companyId, int projectId, int exceptBillingId)
		{
			var rows = await (from l in _db.ProgressBillingLines.AsNoTracking()
							  join h in _db.ProgressBillings.AsNoTracking() on l.BillingId equals h.ID
							  where h.CompanyID == companyId && h.ProjectId == projectId && h.Status == "Posted" && h.ID != exceptBillingId
							  select new { l.BoqItemId, l.PeriodValue }).ToListAsync();
			return rows.GroupBy(x => x.BoqItemId?.ToString() ?? "null")
					   .ToDictionary(g => g.Key, g => R(g.Sum(x => x.PeriodValue)));
		}

		// core computation: build the period lines + W/T/R/A/net from a Confirmed measurement
		private async Task<BillingPreview> ComputeAsync(int companyId, int projectId, int progressId, int billingId, decimal taxRate, string? note, DateTime date, int billingNo, string status)
		{
			var project = await _db.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.ID == projectId && p.CompanyID == companyId);
			var progress = await _db.ProjectProgresses.AsNoTracking().FirstOrDefaultAsync(p => p.ID == progressId && p.CompanyID == companyId && p.ProjectId == projectId);
			var em = await _progress.BuildEditModelAsync(companyId, projectId, progressId);   // per-item cumulative executed value
			var prevBilled = await PreviouslyBilledAsync(companyId, projectId, billingId);

			var pv = new BillingPreview
			{
				Project = project, Progress = progress, BillingId = billingId, BillingNo = billingNo,
				BillingDate = date, Status = status, Note = note,
				TaxRate = taxRate,
				RetentionPercent = project?.RetentionPercent ?? 0m,
				AdvancePercent = project?.AdvancePercent ?? 0m
			};

			decimal w = 0m;
			foreach (var l in em.Lines)
			{
				var key = l.BoqItemId?.ToString() ?? "null";
				decimal cum = l.ExecutedValue;
				decimal prev = prevBilled.TryGetValue(key, out var pb) ? pb : 0m;
				decimal period = R(Math.Max(0m, cum - prev));
				if (cum == 0 && period == 0) continue;   // skip untouched items
				pv.Lines.Add(new BillingLineView { BoqItemId = l.BoqItemId, Code = l.Code, Description = l.Description, CumulativeExecutedValue = cum, PreviouslyBilledValue = prev, PeriodValue = period });
				w += period;
			}

			pv.GrossWork = R(w);
			pv.TaxAmount = R(w * taxRate / 100m);
			pv.RetentionAmount = R(w * pv.RetentionPercent / 100m);
			pv.AdvanceBalance = (await _contract.GetSummaryAsync(companyId, projectId)).AdvanceBalance;
			pv.AdvanceRecoveryAmount = R(Math.Min(w * pv.AdvancePercent / 100m, Math.Max(0m, pv.AdvanceBalance)));
			pv.NetDue = R(pv.GrossWork + pv.TaxAmount - pv.RetentionAmount - pv.AdvanceRecoveryAmount);
			return pv;
		}

		public async Task<BillingPreview> BuildPreviewAsync(int companyId, int projectId, int? progressId, int? billingId, decimal? taxRateOverride, int viewerEmployeeId)
		{
			// billable measurements = Confirmed & not already billed (by any billing)
			var billedProgressIds = await _db.ProgressBillings.AsNoTracking().Where(b => b.CompanyID == companyId && b.ProjectId == projectId).Select(b => b.ProgressId).ToListAsync();
			var confirmed = await _db.ProjectProgresses.AsNoTracking()
				.Where(p => p.CompanyID == companyId && p.ProjectId == projectId && p.Status == "Confirmed")
				.OrderByDescending(p => p.MeasurementNo).ToListAsync();

			ProgressBilling? existing = billingId.HasValue && billingId.Value > 0
				? await _db.ProgressBillings.AsNoTracking().FirstOrDefaultAsync(b => b.ID == billingId.Value && b.CompanyID == companyId && b.ProjectId == projectId)
				: null;

			int pgId = existing?.ProgressId ?? progressId ?? confirmed.Select(c => (int?)c.ID).FirstOrDefault() ?? 0;
			decimal taxRate = taxRateOverride ?? existing?.TaxRate ?? 0m;
			int nextNo = existing?.BillingNo ?? ((await _db.ProgressBillings.Where(b => b.CompanyID == companyId && b.ProjectId == projectId).Select(b => (int?)b.BillingNo).MaxAsync() ?? 0) + 1);
			var date = existing?.BillingDate ?? DateTime.Today;
			var status = existing?.Status ?? ProgressBillingStatuses.Draft;
			var note = existing?.Note;

			// Resolve the actor NAMES once, for whichever of the five actors this billing actually has.
			var actorIds = new[] { existing?.CreatedBy, existing?.UpdatedBy, existing?.SubmittedBy,
				existing?.ApprovedBy, existing?.PostedBy }
				.Where(x => x is > 0).Select(x => x!.Value).Distinct().ToList();
			var actorNames = actorIds.Count == 0
				? new Dictionary<int, string>()
				: await _db.Employee.AsNoTracking().Where(e => actorIds.Contains(e.ID))
					.Select(e => new { e.ID, e.FullName, e.FullNameEn })
                .ToDictionaryAsync(e => e.ID, e => EmployeeNames.Of(e.FullName, e.FullNameEn));

			BillingPreview pv;
			if (pgId > 0) pv = await ComputeAsync(companyId, projectId, pgId, existing?.ID ?? 0, taxRate, note, date, nextNo, status);
			else { var project = await _db.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.ID == projectId && p.CompanyID == companyId); pv = new BillingPreview { Project = project, BillingNo = nextNo, BillingDate = date }; }

			// for the picker: measurements still billable (exclude those already billed, but keep the current billing's own)
			// lifecycle evidence travels with the preview so the screen can show WHO and WHEN
			pv.BillingId = existing?.ID ?? 0;
			pv.CreatedBy = existing?.CreatedBy;     pv.CreatedAt = existing?.CreatedAt;
			pv.UpdatedBy = existing?.UpdatedBy;     pv.UpdatedAt = existing?.UpdatedAt;
			pv.SubmittedBy = existing?.SubmittedBy; pv.SubmittedAt = existing?.SubmittedAt;
			pv.ApprovedBy = existing?.ApprovedBy;   pv.ApprovedAt = existing?.ApprovedAt;
			pv.PostedBy = existing?.PostedBy;       pv.PostedAt = existing?.PostedAt;
			pv.ActorNames = actorNames;
			pv.ViewerPreparedIt = viewerEmployeeId > 0 && existing?.CreatedBy == viewerEmployeeId;

			pv.BillableMeasurements = confirmed.Where(c => !billedProgressIds.Contains(c.ID) || c.ID == existing?.ProgressId).ToList();
			return pv;
		}

		public async Task<(bool ok, string? error, int id)> SaveDraftAsync(int companyId, int projectId, int billingId, int progressId, DateTime date, decimal taxRate, string? note, int actorEmployeeId)
		{
			var project = await _db.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.ID == projectId && p.CompanyID == companyId);
			if (project == null) return (false, "Project not found", 0);
			var progress = await _db.ProjectProgresses.AsNoTracking().FirstOrDefaultAsync(p => p.ID == progressId && p.CompanyID == companyId && p.ProjectId == projectId);
			if (progress == null) return (false, "Measurement not found", 0);
			if (progress.Status != "Confirmed") return (false, "Only a confirmed measurement can be invoiced", 0);
			// no double billing: one billing per measurement (except the one being edited)
			var dupe = await _db.ProgressBillings.AnyAsync(b => b.CompanyID == companyId && b.ProjectId == projectId && b.ProgressId == progressId && b.ID != billingId);
			if (dupe) return (false, "This measurement already has a certificate", 0);
			if (taxRate < 0) taxRate = 0;

			ProgressBilling hdr;
			if (billingId > 0)
			{
				hdr = await _db.ProgressBillings.Include(b => b.Lines).FirstOrDefaultAsync(b => b.ID == billingId && b.CompanyID == companyId) ?? throw new InvalidOperationException("Certificate not found");
				// Draft AND Returned are editable - Returned exists so an approver can hand a billing back
			// without deleting it. Submitted, Approved and Posted are not ordinary drafts.
			if (!ProgressBillingStatuses.IsEditable(hdr.Status)) return (false, "A certificate in this status cannot be edited", 0);
			// CreatedBy is NOT touched here. See the entity comment: rewriting the preparer on edit would
			// let a preparer become eligible to approve their own billing.
			hdr.UpdatedBy = actorEmployeeId; hdr.UpdatedAt = DateTime.UtcNow;
				_db.ProgressBillingLines.RemoveRange(hdr.Lines); hdr.Lines.Clear();
			}
			else
			{
				int nextNo = (await _db.ProgressBillings.Where(b => b.CompanyID == companyId && b.ProjectId == projectId).Select(b => (int?)b.BillingNo).MaxAsync() ?? 0) + 1;
				hdr = new ProgressBilling
				{
					CompanyID = companyId, ProjectId = projectId, BillingNo = nextNo,
					Status = ProgressBillingStatuses.Draft,
					CreatedAt = DateTime.UtcNow, CreatedBy = actorEmployeeId,
				};
				_db.ProgressBillings.Add(hdr);
			}

			var pv = await ComputeAsync(companyId, projectId, progressId, billingId, taxRate, note, date, hdr.BillingNo, "Draft");
			hdr.ProgressId = progressId; hdr.CustomerId = project.CustomerId; hdr.BillingDate = date; hdr.Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
			hdr.GrossWork = pv.GrossWork; hdr.TaxRate = taxRate; hdr.TaxAmount = pv.TaxAmount;
			hdr.RetentionPercent = pv.RetentionPercent; hdr.RetentionAmount = pv.RetentionAmount;
			hdr.AdvanceRecoveryAmount = pv.AdvanceRecoveryAmount; hdr.NetDue = pv.NetDue;
			foreach (var l in pv.Lines)
				hdr.Lines.Add(new ProgressBillingLine { BoqItemId = l.BoqItemId, CumulativeExecutedValue = l.CumulativeExecutedValue, PreviouslyBilledValue = l.PreviouslyBilledValue, PeriodValue = l.PeriodValue });

			// Editing a Returned billing puts it back into Draft: the approver's return is answered, and the
			// next legal move is Submit again.
			if (hdr.Status == ProgressBillingStatuses.Returned) hdr.Status = ProgressBillingStatuses.Draft;

			await _db.SaveChangesAsync();
			return (true, null, hdr.ID);
		}

		// ---- SUBMIT: the preparer hands the billing to an approver ----
		public async Task<(bool ok, string? error)> SubmitAsync(int companyId, int id, int actorEmployeeId)
		{
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var hdr = await _db.ProgressBillings.FirstOrDefaultAsync(b => b.ID == id && b.CompanyID == companyId);
			if (hdr == null) return (false, "Certificate not found");
			if (!ProgressBillingStatuses.CanMove(hdr.Status, ProgressBillingStatuses.Submitted))
				return (false, "The current status does not allow submitting for approval");
			if (hdr.GrossWork <= 0) return (false, "There is no work to bill in this period");

            // Claim the authoritative state before allocating a round. A stale EF entity must not
            // turn a competing submission into a second round without an intervening return.
            var expectedStatus = hdr.Status;
            if (await _db.ProgressBillings.Where(b => b.ID == id && b.CompanyID == companyId
                    && b.Status == expectedStatus)
                .ExecuteUpdateAsync(s => s.SetProperty(b => b.Status, ProgressBillingStatuses.Submitted)) != 1)
                return (false, "The current status does not allow submitting for approval");

			hdr.Status = ProgressBillingStatuses.Submitted;
			hdr.SubmittedBy = actorEmployeeId; hdr.SubmittedAt = DateTime.UtcNow;
			await _db.SaveChangesAsync();
			await EmitAsync(hdr, ProgressBillingEvents.Submitted, actorEmployeeId,
				await NextSubmissionCycleAsync(companyId, hdr.ID));
			await tx.CommitAsync();
			return (true, null);
		}

		// ---- APPROVE: SEPARATION OF DUTIES LIVES HERE ----
		//
		// THE PREPARER MAY NOT APPROVE THEIR OWN BILLING. This is a RECORD-level rule, not a role one:
		// holding billing-approve says the actor may approve billings in general, and this says they may
		// not approve THIS one. A role check alone can never express that, because the thing being
		// compared is the record's own preparer.
		//
		// It is enforced in the SERVICE and not in the UI: a hidden button is not a control. The actor is
		// a parameter resolved from the authenticated context by the caller - never a posted field.
		public async Task<(bool ok, string? error)> ApproveAsync(int companyId, int id, int actorEmployeeId)
		{
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var hdr = await _db.ProgressBillings.FirstOrDefaultAsync(b => b.ID == id && b.CompanyID == companyId);
			if (hdr == null) return (false, "Certificate not found");
			if (!ProgressBillingStatuses.CanMove(hdr.Status, ProgressBillingStatuses.Approved))
				return (false, "The current status does not allow approval");
			if (hdr.GrossWork <= 0) return (false, "There is no work to bill in this period");

			// The rule. A billing with no recorded preparer is refused rather than waved through - an
			// unknown preparer cannot be shown to be someone other than this approver.
			if (hdr.CreatedBy == null)
				return (false, "A certificate with no recorded preparer cannot be approved");
			if (hdr.CreatedBy.Value == actorEmployeeId)
				return (false, SelfApprovalRefused);

			hdr.Status = ProgressBillingStatuses.Approved;
			hdr.ApprovedBy = actorEmployeeId; hdr.ApprovedAt = DateTime.UtcNow;
			await _db.SaveChangesAsync();
			await EmitAsync(hdr, ProgressBillingEvents.Approved, actorEmployeeId,
				await OpenCycleAsync(companyId, hdr.ID));
			await tx.CommitAsync();
			return (true, null);
		}

		// ---- RETURN: the approver sends it back instead of approving ----
		// Returned rather than Rejected: the billing stays alive and editable, which is what actually
		// happens on a site - a measurement is queried, corrected and resubmitted.
		public async Task<(bool ok, string? error)> ReturnAsync(int companyId, int id, int actorEmployeeId)
		{
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var hdr = await _db.ProgressBillings.FirstOrDefaultAsync(b => b.ID == id && b.CompanyID == companyId);
			if (hdr == null) return (false, "Certificate not found");
			if (!ProgressBillingStatuses.CanMove(hdr.Status, ProgressBillingStatuses.Returned))
				return (false, "The current status does not allow returning it");

			// Returning an APPROVED billing undoes that approval: the screen must not go on naming an
			// approver for figures that are about to be re-saved. The Approved event stays in the log.
			if (hdr.Status == ProgressBillingStatuses.Approved) { hdr.ApprovedBy = null; hdr.ApprovedAt = null; }
			hdr.Status = ProgressBillingStatuses.Returned;
			hdr.UpdatedBy = actorEmployeeId; hdr.UpdatedAt = DateTime.UtcNow;
			await _db.SaveChangesAsync();
			await EmitAsync(hdr, ProgressBillingEvents.Returned, actorEmployeeId,
				await OpenCycleAsync(companyId, hdr.ID));
			await tx.CommitAsync();
			return (true, null);
		}

		// ---- POST: ONE transaction, or nothing ----
		//
		// WHAT WAS BROKEN. This method creates a sales invoice and up to two settlement receipts through
		// ReceivableService, and each of those opens its OWN ScopedTx. With no ambient transaction here,
		// they committed separately: an invoice could be committed and the retention receipt then fail,
		// leaving the invoice in the ledger with the billing still 'Approved' and SalesInvoiceId unset.
		// The retry passed the status guard and posted a SECOND invoice for the same work.
		//
		// ScopedTx.BeginOrJoinAsync is the repository's existing answer and is exactly why BeginOrJoin
		// exists: opened here, the nested AR calls JOIN this transaction instead of owning one, so the
		// invoice, both receipts, the back-references and the Posted state share one fate.
		public async Task<(bool ok, string? error)> PostAsync(int companyId, int id, int actorEmployeeId)
		{
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);

			// The billing row is locked FOR THE LIFE OF THE TRANSACTION before anything is read from it.
			// Two simultaneous Post clicks would otherwise both read Status='Approved' and both proceed;
			// UPDLOCK serializes them, so the second sees 'Posted' and refuses. Same pattern as the stock
			// balance guard in StockService - a pessimistic row lock, not a distributed lock.
			// SQL Server takes a real row lock; SQLite (tests) has a single writer per connection, so the
			// race this guards against cannot occur there and the hint would only be a syntax error. Same
			// IsSqlServer() split the dispatch store uses for its claim query.
			if (_db.Database.IsSqlServer())
			{
				var locked = (await _db.ProgressBillings
					.FromSqlInterpolated($"SELECT * FROM ProgressBillings WITH (UPDLOCK) WHERE ID = {id} AND CompanyID = {companyId}")
					.AsTracking().ToListAsync()).FirstOrDefault();
				if (locked == null) return (false, "Certificate not found");
			}
			else if (!await _db.ProgressBillings.AnyAsync(b => b.ID == id && b.CompanyID == companyId))
			{
				return (false, "Certificate not found");
			}

			var hdr = await _db.ProgressBillings.Include(b => b.Lines).FirstAsync(b => b.ID == id);
			if (hdr.Status == ProgressBillingStatuses.Posted) return (false, "The certificate is already posted");   // no double posting
			if (!ProgressBillingStatuses.CanMove(hdr.Status, ProgressBillingStatuses.Posted))
					return (false, "The certificate must be approved before posting");
			var project = await _db.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.ID == hdr.ProjectId && p.CompanyID == companyId);
			if (project?.CustomerId == null) return (false, "The project has no customer — assign one to the project first");
			int customerId = project.CustomerId.Value;

			// recompute authoritatively (previously-billed may have changed since the draft)
			var pv = await ComputeAsync(companyId, hdr.ProjectId, hdr.ProgressId, hdr.ID, hdr.TaxRate, hdr.Note, hdr.BillingDate, hdr.BillingNo, hdr.Status);
			if (pv.GrossWork <= 0) return (false, "There is no work to bill in this period");

			// WHAT IS POSTED IS WHAT WAS APPROVED (gap 12/0.4, 2026-12-17). The recompute above used to be
			// posted as it came out, so a certificate approved at one net due could reach the ledger at
			// another - another certificate posted in between, the advance balance moved, the project's
			// retention changed. The approver approved the stored figures; if the recompute differs from
			// them in any total or any line, posting refuses, and the certificate goes back to its preparer.
			if (!SameFigures(hdr, pv)) return (false, FiguresChangedRefused);

			// gap 12 0.8: the three accounts come from the account map (default 4102 / 1104 / 2104); a broken mapping refuses by name
			var (rev, revBad) = await Map.TryIdAsync(companyId, AccountRole.ProjectRevenue);
			if (revBad != null) return (false, revBad);
			if (rev == null) return (false, "The construction-contract revenue account (4102) is not configured");
			var (acc1104, retBad) = await Map.TryIdAsync(companyId, AccountRole.ProjectRetentionReceivable);
			if (retBad != null) return (false, retBad);
			var (acc2104, advBad) = await Map.TryIdAsync(companyId, AccountRole.ProjectCustomerAdvances);
			if (advBad != null) return (false, advBad);

			// (1) invoice for the gross work (W) + tax (T) via ReceivableService — Dr 1102 / Cr 4102 / Cr 210201, ProjectId
			var invLines = new List<SalesLineInput> {
				new() { ItemDescription = $"Certificate #{hdr.BillingNo} - {project.Code}", Qty = 1m, UnitPrice = pv.GrossWork, DiscountAmount = 0m, TaxRate = hdr.TaxRate, RevenueAccountId = rev.Value }
			};
			var (iok, ierr, inv) = await _ar.CreateSalesInvoiceAsync(companyId, customerId, hdr.BillingDate, invLines, hdr.Note, actorEmployeeId, projectId: hdr.ProjectId);
			if (!iok || inv == null) return (false, "Could not create the certificate invoice: " + ierr);

			// (2) retention withheld (Dr 1104 / Cr 1102) — settlement receipt, ProjectId-tagged
			int? retReceiptId = null, advReceiptId = null;
			if (pv.RetentionAmount > 0)
			{
				if (acc1104 == null) return (false, "The retention account (1104) is not configured");
				var receiptsBefore = _db.ChangeTracker.Entries<Receipt>().Select(e => e.Entity).ToHashSet(ReferenceEqualityComparer.Instance);
				var (rok, rerr) = await _ar.CreateReceiptAsync(companyId, customerId, hdr.BillingDate, pv.RetentionAmount, "Retention", acc1104.Value, hdr.Note, actorEmployeeId, projectId: hdr.ProjectId, channel: CrossBuy.Models.Platform.MoneyDocEventPayload.ChannelProjectBilling);
				if (!rok) return (false, "Could not post the retention: " + rerr);
				var createdReceipts = _db.ChangeTracker.Entries<Receipt>().Select(e => e.Entity)
					.Where(r => !receiptsBefore.Contains(r) && r.CompanyID == companyId && r.CustomerId == customerId).ToList();
				if (createdReceipts.Count != 1 || createdReceipts[0].ID <= 0)
					return (false, "Could not identify the retention receipt created for this certificate.");
				retReceiptId = createdReceipts[0].ID;
			}
			// (3) advance recovery (Dr 2104 / Cr 1102) — settlement receipt, ProjectId-tagged
			if (pv.AdvanceRecoveryAmount > 0)
			{
				if (acc2104 == null) return (false, "The advance account (2104) is not configured");
				var receiptsBefore = _db.ChangeTracker.Entries<Receipt>().Select(e => e.Entity).ToHashSet(ReferenceEqualityComparer.Instance);
				var (aok, aerr) = await _ar.CreateReceiptAsync(companyId, customerId, hdr.BillingDate, pv.AdvanceRecoveryAmount, "AdvanceRecovery", acc2104.Value, hdr.Note, actorEmployeeId, projectId: hdr.ProjectId, channel: CrossBuy.Models.Platform.MoneyDocEventPayload.ChannelProjectBilling);
				if (!aok) return (false, "Could not post the advance recovery: " + aerr);
				var createdReceipts = _db.ChangeTracker.Entries<Receipt>().Select(e => e.Entity)
					.Where(r => !receiptsBefore.Contains(r) && r.CompanyID == companyId && r.CustomerId == customerId).ToList();
				if (createdReceipts.Count != 1 || createdReceipts[0].ID <= 0)
					return (false, "Could not identify the advance recovery receipt created for this certificate.");
				advReceiptId = createdReceipts[0].ID;
			}

			// persist snapshot + links + status
			var track = await _db.ProgressBillings.Include(b => b.Lines).FirstAsync(b => b.ID == id);
			_db.ProgressBillingLines.RemoveRange(track.Lines); track.Lines.Clear();
			track.GrossWork = pv.GrossWork; track.TaxAmount = pv.TaxAmount; track.RetentionAmount = pv.RetentionAmount;
			track.AdvanceRecoveryAmount = pv.AdvanceRecoveryAmount; track.NetDue = pv.NetDue;
			track.SalesInvoiceId = inv.ID; track.RetentionReceiptId = retReceiptId; track.AdvanceReceiptId = advReceiptId;
			track.CustomerId = customerId; track.Status = ProgressBillingStatuses.Posted;
			track.PostedAt = DateTime.UtcNow; track.PostedBy = actorEmployeeId;
			foreach (var l in pv.Lines)
				track.Lines.Add(new ProgressBillingLine { BoqItemId = l.BoqItemId, CumulativeExecutedValue = l.CumulativeExecutedValue, PreviouslyBilledValue = l.PreviouslyBilledValue, PeriodValue = l.PeriodValue });
			await _db.SaveChangesAsync();
			foreach (var line in track.Lines)
			{
				decimal certifiedQuantity = 0m;
				if (line.BoqItemId is > 0)
				{
					var rate = await _db.BoqItems.AsNoTracking()
						.Where(b => b.ID == line.BoqItemId && b.CompanyID == companyId && b.ProjectId == track.ProjectId)
						.Select(b => (decimal?)b.UnitPrice).SingleOrDefaultAsync();
					if (rate == null) return (false, "The certified BOQ line no longer exists in this project");
					if (rate.Value == 0m && line.PeriodValue != 0m)
						return (false, "Cannot capture certified quantity for a zero-rate BOQ line with a non-zero value");
					if (rate.Value != 0m)
						certifiedQuantity = Math.Round(line.PeriodValue / rate.Value, 4, MidpointRounding.AwayFromZero);
				}
				var captured = await _commercialRevisions.CaptureCertificateLineSnapshotAsync(
					companyId, line.ID, certifiedQuantity, actorEmployeeId);
				if (!captured.ok) return (false, "Could not preserve the certificate's commercial basis: " + captured.error);
			}
			// Inside the financial transaction, before the commit: if any compensation below had failed,
			// the rollback takes the event with it and nothing was ever told that this billing posted.
			// The round carried for FIDELITY, not for addressing: posting is not approval work and its
			// dedup key is unchanged. A consumer that ignores Posted - as the approval rule does - is
			// unaffected, and one that reports on it can still say which round was approved.
			await EmitAsync(track, ProgressBillingEvents.Posted, actorEmployeeId,
				await OpenCycleAsync(companyId, track.ID));
			await tx.CommitAsync();
			return (true, null);
		}

		// ---- WHAT THIS CALLER MAY APPROVE ----
		//
		// Two filters, and BOTH matter:
		//   1. company + Submitted state, from the record;
		//   2. the caller is not the preparer, and holds billing-approve on that project.
		//
		// Filter 2 is applied HERE rather than by the inbox because it is the same rule ApproveAsync
		// enforces. If the inbox re-derived it, the two could drift and the screen would offer an action
		// the service then refuses. A billing the caller prepared is not 'shown and disabled' - it is not
		// their work to do, so it is not in their inbox at all.
		public async Task<IReadOnlyList<PendingBillingApproval>> PendingApprovalsForAsync(
			CrossBuy.Models.Platform.BusinessContext context, CancellationToken cancellationToken = default)
		{
			if (context == null || context.CompanyId <= 0 || context.EmployeeId is not > 0)
				return Array.Empty<PendingBillingApproval>();
			int actor = context.EmployeeId.Value;

			var candidates = await (from b in _db.ProgressBillings.AsNoTracking()
									join p in _db.Projects.AsNoTracking() on b.ProjectId equals p.ID
									where b.CompanyID == context.CompanyId
										&& p.CompanyID == context.CompanyId
										&& (b.Status == ProgressBillingStatuses.Submitted
											|| b.Status == ProgressBillingStatuses.Approved)
									orderby b.SubmittedAt descending, b.ID descending
									select new PendingBillingApproval(
										b.ID, b.BillingNo, b.ProjectId, p.Code, p.Name, p.NameEn,
										b.CreatedBy, b.SubmittedAt, b.NetDue, b.Status))
							.ToListAsync(cancellationToken);

			if (candidates.Count == 0) return candidates;

			// Authority is asked per (PROJECT, STAGE), once each, not per row.
			//
			//   Submitted -> needs billing-approve, AND the caller must not be the preparer. That is the same
			//                rule ApproveAsync enforces; a billing the caller prepared is not their work to do,
			//                so it never reaches their inbox at all rather than appearing and then refusing.
			//   Approved  -> needs billing-post, which ALREADY subsumes the accounting posting right inside
			//                ProjectsAccessService. Asking for it here satisfies both halves of the rule without
			//                this reader naming an accounting permission of its own.
			var allowed = new List<PendingBillingApproval>();
			var decided = new Dictionary<(int Project, string Stage), bool>();
			foreach (var c in candidates)
			{
				bool approving = c.Status == ProgressBillingStatuses.Submitted;
				if (approving && (c.PreparedBy == null || c.PreparedBy == actor)) continue;

				var key = (c.ProjectId, c.Status);
				if (!decided.TryGetValue(key, out var ok))
				{
					ok = await _access.CanAsync(context,
						approving ? ProjectsActions.BillingApprove : ProjectsActions.BillingPost,
						CrossBuy.Models.Platform.PermissionTarget.ForProject(c.ProjectId), cancellationToken);
					decided[key] = ok;
				}
				if (ok) allowed.Add(c);
			}
			return allowed;
		}

		public async Task<(bool ok, string? error)> DeleteAsync(int companyId, int id)
		{
			var hdr = await _db.ProgressBillings.Include(b => b.Lines).FirstOrDefaultAsync(b => b.ID == id && b.CompanyID == companyId);
			if (hdr == null) return (false, "Certificate not found");
			// Tightened to match the state machine: Draft and Returned may be deleted, Submitted and
			// Approved may not - deleting a billing somebody is approving, or has approved, would erase the
			// decision along with the document. Posted was already refused.
			if (!ProgressBillingStatuses.IsEditable(hdr.Status))
				return (false, "A certificate in this status cannot be deleted");
			_db.ProgressBillingLines.RemoveRange(hdr.Lines);
			_db.ProgressBillings.Remove(hdr);
			await _db.SaveChangesAsync();
			return (true, null);
		}
	}
}
