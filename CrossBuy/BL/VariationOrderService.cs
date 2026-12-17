using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using CrossBuy.Models.Context.Construction;
using CrossBuy.BL.Construction;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// Projects & Contracting — P6-د: variation orders. OPERATIONAL/estimate — writes NO GL, no new writer.
	// Approve applies the VO to BOQ (insert New items tagged VariationOrderId / revise Adjust items in place with old
	// snapshot). Revised contract value = original ContractValue + Σ approved VO values (original stays immutable).
	public class VoLineInput
	{
		public string Kind { get; set; } = "New";       // New | Adjust
		public int? BoqItemId { get; set; }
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
	}

	public class RevisedContract
	{
		public decimal Original { get; set; }
		public decimal ApprovedChanges { get; set; }
		public decimal PendingClient { get; set; }       // sent to the client, not yet answered: NOT in Revised
		public decimal Revised => Math.Round(Original + ApprovedChanges, 2);
	}

	public interface IVariationOrderService
	{
		Task<List<VariationOrder>> GetForProjectAsync(int companyId, int projectId);
		Task<VariationOrder?> GetAsync(int companyId, int id);
		Task<RevisedContract> RevisedContractValueAsync(int companyId, int projectId);
		Task<(bool ok, string? error, int id)> SaveDraftAsync(int companyId, int projectId, int voId, string? description, string? descriptionEn, string? reason, List<VoLineInput> lines, int? userId, int timeExtensionDays = 0);
		Task<(bool ok, string? error)> SubmitAsync(int companyId, int id, int? userId);
		Task<(bool ok, string? error)> ReturnAsync(int companyId, int id, int? userId, string? note);
		Task<(bool ok, string? error)> SendToClientAsync(int companyId, int id, int? userId, string? clientRef);
		Task<(bool ok, string? error)> RejectAsync(int companyId, int id, int? userId, string? note);
		/// The CLIENT accepted the order: it is applied to the BOQ and the contract value, and its time extension moves the project end date.
		Task<(bool ok, string? error)> ApproveAsync(int companyId, int id, int? userId);
		Task<(bool ok, string? error)> DeleteAsync(int companyId, int id);
	}

	public class VariationOrderService : IVariationOrderService
	{
		private readonly CrossDbContext _db;
		private readonly ICommercialRevisionService _revisions;
		public VariationOrderService(CrossDbContext db, ICommercialRevisionService revisions) { _db = db; _revisions = revisions; }
		private static decimal R(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);

		public Task<List<VariationOrder>> GetForProjectAsync(int companyId, int projectId) =>
			_db.VariationOrders.AsNoTracking().Where(v => v.CompanyID == companyId && v.ProjectId == projectId).OrderBy(v => v.VoNo).ToListAsync();

		public Task<VariationOrder?> GetAsync(int companyId, int id) =>
			_db.VariationOrders.AsNoTracking().Include(v => v.Lines).FirstOrDefaultAsync(v => v.ID == id && v.CompanyID == companyId);

		public async Task<RevisedContract> RevisedContractValueAsync(int companyId, int projectId)
		{
			var orig = await _db.Projects.AsNoTracking().Where(p => p.ID == projectId && p.CompanyID == companyId).Select(p => p.ContractValue).FirstOrDefaultAsync() ?? 0m;
			// Summed in memory: provider-neutral (SQLite has no decimal aggregate).
			var open = await _db.VariationOrders.AsNoTracking()
				.Where(v => v.CompanyID == companyId && v.ProjectId == projectId
						 && (v.Status == VariationOrderStatuses.Approved || v.Status == VariationOrderStatuses.ClientPending))
				.Select(v => new { v.Status, v.Value }).ToListAsync();
			return new RevisedContract
			{
				Original = R(orig),
				ApprovedChanges = R(open.Where(v => v.Status == VariationOrderStatuses.Approved).Sum(v => v.Value)),
				PendingClient = R(open.Where(v => v.Status == VariationOrderStatuses.ClientPending).Sum(v => v.Value)),
			};
		}

		public async Task<(bool ok, string? error, int id)> SaveDraftAsync(int companyId, int projectId, int voId, string? description, string? descriptionEn, string? reason, List<VoLineInput> lines, int? userId, int timeExtensionDays = 0)
		{
			if (!await _db.Projects.AnyAsync(p => p.ID == projectId && p.CompanyID == companyId)) return (false, "Project not found", 0);
			if (timeExtensionDays is < 0 or > MaxTimeExtensionDays) return (false, TimeExtensionRefused, 0);
			var clean = (lines ?? new()).Where(l => (l.Kind == "Adjust" && l.BoqItemId > 0) || (l.Kind == "New" && !string.IsNullOrWhiteSpace(l.Description))).ToList();
			if (clean.Count == 0) return (false, "Add at least one line (a new item or an amendment)", 0);

			VariationOrder vo;
			if (voId > 0)
			{
				vo = await _db.VariationOrders.Include(v => v.Lines).FirstOrDefaultAsync(v => v.ID == voId && v.CompanyID == companyId) ?? throw new InvalidOperationException("Variation order not found");
				if (!VariationOrderStatuses.IsEditable(vo.Status)) return (false, NotEditableRefused, 0);   // Draft or Returned only
				_db.VariationOrderLines.RemoveRange(vo.Lines); vo.Lines.Clear();
			}
			else
			{
				int nextNo = (await _db.VariationOrders.Where(v => v.CompanyID == companyId && v.ProjectId == projectId).Select(v => (int?)v.VoNo).MaxAsync() ?? 0) + 1;
				vo = new VariationOrder { CompanyID = companyId, ProjectId = projectId, VoNo = nextNo, Status = "Draft", CreatedAt = DateTime.UtcNow, CreatedBy = userId };
				_db.VariationOrders.Add(vo);
			}
			vo.Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
			vo.DescriptionEn = string.IsNullOrWhiteSpace(descriptionEn) ? null : descriptionEn.Trim();
			vo.Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
			vo.TimeExtensionDays = timeExtensionDays;

			decimal total = 0m;
			foreach (var l in clean)
			{
				decimal? oldQ = null, oldP = null;
				if (l.Kind == "Adjust" && l.BoqItemId > 0)
				{
					var it = await _db.BoqItems.AsNoTracking().FirstOrDefaultAsync(b => b.ID == l.BoqItemId!.Value && b.ProjectId == projectId && b.CompanyID == companyId);
					if (it == null) return (false, "The amended line was not found", 0);
					oldQ = it.Quantity; oldP = it.UnitPrice;
				}
				var line = new VariationOrderLine
				{
					Kind = l.Kind == "Adjust" ? "Adjust" : "New", BoqItemId = l.Kind == "Adjust" ? l.BoqItemId : null,
					Code = l.Code, Description = l.Description, DescriptionEn = l.DescriptionEn, Unit = l.Unit,
					Quantity = l.Quantity, UnitPrice = l.UnitPrice,
					MaterialCost = l.MaterialCost, LaborCost = l.LaborCost, SubcontractCost = l.SubcontractCost, EquipmentCost = l.EquipmentCost,
					OldQuantity = oldQ, OldUnitPrice = oldP
				};
				vo.Lines.Add(line);
				total += line.ValueChange;
			}
			vo.Value = R(total);
			await _db.SaveChangesAsync();
			return (true, null, vo.ID);
		}

		// ---- MAKER / CHECKER (gaps §12 PHASE 0.2, 2026-12-16) ----
		// Approving a variation order changes the contract value and the BOQ, so the person who prepared it may
		// not approve it. Compared against the record's own preparer, in the service; an approver or preparer
		// that is not known is refused, because "not the same person" cannot be shown for an unknown one.
		private static bool Ar => System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		public static string SelfApprovalRefused => Ar
			? "لا يجوز لك اعتماد أمر تغيير أعددته بنفسك؛ يعتمده زميل آخر."
			: "You cannot approve a variation order that you prepared yourself; a colleague must approve it.";
		public static string UnknownPartyRefused => Ar
			? "لا يمكن اعتماد أمر تغيير لم يُعرف من أعدّه أو من يعتمده."
			: "A variation order cannot be approved when its preparer or its approver is not known.";

		// ---- THE WORKFLOW (gap §12 phase 1, 2026-12-18) ----
		// Every message is in the screen's language. Each transition asks the transition table and CLAIMS the row with
		// a conditional update on the status it read, so two clicks cannot both move it.
		private static string T(string ar, string en) => Ar ? ar : en;
		public const int MaxTimeExtensionDays = 3650;
		public static string TimeExtensionRefused => T("مدة التمديد يجب أن تكون بين 0 و3650 يومًا.", "The time extension must be between 0 and 3650 days.");
		public static string NotEditableRefused => T("لا يُعدَّل أمر التغيير إلا وهو مسودة أو مُعاد للتعديل.", "A variation order can be edited only while it is a draft or returned for changes.");
		public static string WrongStateRefused => T("حالة أمر التغيير لا تسمح بهذه الخطوة؛ حدِّث الصفحة.", "The variation order's status does not allow this step; reload the page.");
		public static string NoteRequired => T("اكتب سبب الإرجاع أو الرفض.", "Write the reason for returning or rejecting it.");
		public static string SelfReviewRefused => T("لا يجوز لك مراجعة أمر تغيير أعددته بنفسك؛ يراجعه زميل آخر.", "You cannot review a variation order that you prepared yourself; a colleague must review it.");
		public static string Submitted => T("أُرسل أمر التغيير للمراجعة.", "The variation order was submitted for review.");
		public static string Returned => T("أُعيد أمر التغيير إلى مُعِدّه.", "The variation order was returned to its preparer.");
		public static string SentToClient => T("أُرسل أمر التغيير إلى العميل بانتظار موافقته.", "The variation order was sent to the client for approval.");
		public static string RejectedDone => T("رُفض أمر التغيير ولم يُطبَّق شيء منه.", "The variation order was rejected; nothing from it was applied.");
		public static string ApprovedDone => T("وافق العميل على أمر التغيير وطُبِّق على جدول الكميات وقيمة العقد.", "The client accepted the variation order; it was applied to the BOQ and the contract value.");

		// The claim also RELOADS the tracked order: on SQL Server VariationOrders carries a native rowversion that the
		// claim's UPDATE moves, so saving the stale tracked copy afterwards would be refused as a concurrency conflict.
		private async Task<bool> ClaimAsync(VariationOrder vo, string to)
		{
			var from = vo.Status;
			var claimed = await _db.VariationOrders.Where(v => v.ID == vo.ID && v.CompanyID == vo.CompanyID && v.Status == from)
				.ExecuteUpdateAsync(s => s.SetProperty(v => v.Status, to)) == 1;
			if (claimed) await _db.Entry(vo).ReloadAsync();
			return claimed;
		}

		private async Task<(VariationOrder? vo, string? error)> LoadForAsync(int companyId, int id, string to)
		{
			var vo = await _db.VariationOrders.Include(v => v.Lines).FirstOrDefaultAsync(v => v.ID == id && v.CompanyID == companyId);
			if (vo == null) return (null, "Variation order not found");
			if (!VariationOrderStatuses.CanMove(vo.Status, to)) return (null, WrongStateRefused);
			return (vo, null);
		}

		public async Task<(bool ok, string? error)> SubmitAsync(int companyId, int id, int? userId)
		{
			if (userId is not > 0) return (false, UnknownPartyRefused);
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var (vo, err) = await LoadForAsync(companyId, id, VariationOrderStatuses.Submitted);
			if (vo == null) return (false, err);
			if (vo.Lines.Count == 0) return (false, "The variation order has no lines");
			if (string.IsNullOrWhiteSpace(vo.Reason)) return (false, "A reason is required to approve a variation order");
			if (!await ClaimAsync(vo, VariationOrderStatuses.Submitted)) return (false, WrongStateRefused);
			vo.Status = VariationOrderStatuses.Submitted; vo.SubmittedAt = DateTime.UtcNow; vo.SubmittedBy = userId;
			vo.DecisionNote = null;   // a resubmission answers the earlier return
			await _db.SaveChangesAsync(); await tx.CommitAsync();
			return (true, null);
		}

		// The reviewer's three answers. The preparer may not give any of them: reviewing your own order is the same
		// conflict as approving it.
		private async Task<(VariationOrder? vo, string? error)> ReviewAsync(int companyId, int id, int? userId, string to)
		{
			if (userId is not > 0) return (null, UnknownPartyRefused);
			var (vo, err) = await LoadForAsync(companyId, id, to);
			if (vo == null) return (null, err);
			if (vo.CreatedBy is not > 0) return (null, UnknownPartyRefused);
			if (vo.Status == VariationOrderStatuses.Submitted && vo.CreatedBy.Value == userId.Value) return (null, SelfReviewRefused);
			return (vo, null);
		}

		public async Task<(bool ok, string? error)> ReturnAsync(int companyId, int id, int? userId, string? note)
		{
			if (string.IsNullOrWhiteSpace(note)) return (false, NoteRequired);
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var (vo, err) = await ReviewAsync(companyId, id, userId, VariationOrderStatuses.Returned);
			if (vo == null) return (false, err);
			if (!await ClaimAsync(vo, VariationOrderStatuses.Returned)) return (false, WrongStateRefused);
			vo.Status = VariationOrderStatuses.Returned; vo.DecisionNote = note.Trim();
			await _db.SaveChangesAsync(); await tx.CommitAsync();
			return (true, null);
		}

		public async Task<(bool ok, string? error)> SendToClientAsync(int companyId, int id, int? userId, string? clientRef)
		{
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var (vo, err) = await ReviewAsync(companyId, id, userId, VariationOrderStatuses.ClientPending);
			if (vo == null) return (false, err);
			if (!await ClaimAsync(vo, VariationOrderStatuses.ClientPending)) return (false, WrongStateRefused);
			vo.Status = VariationOrderStatuses.ClientPending; vo.ClientSentAt = DateTime.UtcNow; vo.ClientSentBy = userId;
			vo.ClientRef = string.IsNullOrWhiteSpace(clientRef) ? null : clientRef.Trim()[..Math.Min(80, clientRef.Trim().Length)];
			vo.DecisionNote = null;
			await _db.SaveChangesAsync(); await tx.CommitAsync();
			return (true, null);
		}

		// Rejected by the reviewer (Submitted) or by the client (ClientPending). Nothing was applied, so nothing is undone.
		public async Task<(bool ok, string? error)> RejectAsync(int companyId, int id, int? userId, string? note)
		{
			if (string.IsNullOrWhiteSpace(note)) return (false, NoteRequired);
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var (vo, err) = await ReviewAsync(companyId, id, userId, VariationOrderStatuses.Rejected);
			if (vo == null) return (false, err);
			if (!await ClaimAsync(vo, VariationOrderStatuses.Rejected)) return (false, WrongStateRefused);
			vo.Status = VariationOrderStatuses.Rejected; vo.RejectedAt = DateTime.UtcNow; vo.RejectedBy = userId; vo.DecisionNote = note.Trim();
			await _db.SaveChangesAsync(); await tx.CommitAsync();
			return (true, null);
		}

		// Apply the VO to BOQ. NO journal entry (operational scope change; money follows via later billings/issues).
		public async Task<(bool ok, string? error)> ApproveAsync(int companyId, int id, int? userId)
		{
			var vo = await _db.VariationOrders.Include(v => v.Lines).FirstOrDefaultAsync(v => v.ID == id && v.CompanyID == companyId);
			if (vo == null) return (false, "Variation order not found");
			// Only the CLIENT's acceptance applies an order (phase 1): it must be waiting on the client.
			if (!VariationOrderStatuses.CanMove(vo.Status, VariationOrderStatuses.Approved)) return (false, WrongStateRefused);
			if (vo.Lines.Count == 0) return (false, "The variation order has no lines");
			if (string.IsNullOrWhiteSpace(vo.Reason)) return (false, "A reason is required to approve a variation order");
			if (userId is not > 0 || vo.CreatedBy is not > 0) return (false, UnknownPartyRefused);
			if (vo.CreatedBy.Value == userId.Value) return (false, SelfApprovalRefused);

			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			// The claim: one acceptance applies the order, a second click finds it already moved.
			if (!await ClaimAsync(vo, VariationOrderStatuses.Approved)) return (false, WrongStateRefused);
			var adjusted = new List<(VariationOrderLine Line, BoqItem Item)>();
			foreach (var line in vo.Lines.Where(l => l.Kind == "Adjust"))
			{
				if (line.BoqItemId is not > 0) return (false, "An amended line must reference an existing BOQ item");
				var item = await _db.BoqItems.FirstOrDefaultAsync(b => b.ID == line.BoqItemId && b.ProjectId == vo.ProjectId && b.CompanyID == companyId);
				if (item == null) return (false, $"The amended line #{line.BoqItemId} was not found");
				adjusted.Add((line, item));
			}

			int sort = ((await _db.BoqItems.Where(b => b.CompanyID == companyId && b.ProjectId == vo.ProjectId).Select(b => (int?)b.SortOrder).MaxAsync()) ?? 0) + 1;
			var addedItems = new List<BoqItem>();
			foreach (var line in vo.Lines.Where(l => l.Kind != "Adjust"))
			{
				var item = new BoqItem
				{
					CompanyID = companyId, ProjectId = vo.ProjectId, VariationOrderId = vo.ID, SortOrder = sort++,
					Code = line.Code, Description = line.Description ?? "", DescriptionEn = line.DescriptionEn, Unit = line.Unit,
					Quantity = line.Quantity, UnitPrice = line.UnitPrice,
					MaterialCost = line.MaterialCost, LaborCost = line.LaborCost, SubcontractCost = line.SubcontractCost, EquipmentCost = line.EquipmentCost,
					CreatedAt = DateTime.UtcNow
				};
				_db.BoqItems.Add(item);
				addedItems.Add(item);
			}

			// The revision service accepts only approved variation sources. This status change and all BOQ/revision
			// writes stay inside the same transaction, so no partially approved change can escape.
			vo.Status = "Approved"; vo.ApprovedAt = DateTime.UtcNow; vo.ApprovedBy = userId;
			await _db.SaveChangesAsync();

			var opened = await _revisions.OpenAsync(companyId, vo.ProjectId, null,
				CommercialRevisionSource.Variation, vo.ID, vo.ApprovedAt!.Value,
				userId);
			if (!opened.ok) return (false, opened.error);

			foreach (var (line, item) in adjusted)
			{
				line.OldQuantity = item.Quantity;
				line.OldUnitPrice = item.UnitPrice;
				var staged = await _revisions.StageLineChangeAsync(companyId, opened.revisionId,
					item.ID, line.Quantity, line.UnitPrice, $"Variation order VO-{vo.VoNo}");
				if (!staged.ok) return (false, staged.error);
				if (line.MaterialCost.HasValue) item.MaterialCost = line.MaterialCost;
				if (line.LaborCost.HasValue) item.LaborCost = line.LaborCost;
				if (line.SubcontractCost.HasValue) item.SubcontractCost = line.SubcontractCost;
				if (line.EquipmentCost.HasValue) item.EquipmentCost = line.EquipmentCost;
			}
			foreach (var item in addedItems)
			{
				var staged = await _revisions.StageLineChangeAsync(companyId, opened.revisionId,
					item.ID, item.Quantity, item.UnitPrice, $"New line from variation order VO-{vo.VoNo}");
				if (!staged.ok) return (false, staged.error);
			}

			var approved = await _revisions.ApproveAsync(companyId, opened.revisionId, userId, vo.Reason);
			if (!approved.ok) return (false, approved.error);

			// Recalculate the VO amount from the actual values at approval time; a draft may have become stale.
			var adjustmentImpact = await _db.CommercialRevisionLines
				.Where(l => l.CommercialRevisionId == opened.revisionId && l.BoqItemId != null)
				.SumAsync(l => (decimal?)l.ValueImpact) ?? 0m;
			vo.Value = R(addedItems.Sum(i => i.Quantity * i.UnitPrice) + adjustmentImpact);
			// The time extension the client accepted moves the project's end date (a project with no end date has
			// nothing to move; the days stay on the order as the record).
			if (vo.TimeExtensionDays > 0)
			{
				var project = await _db.Projects.FirstAsync(p => p.ID == vo.ProjectId && p.CompanyID == companyId);
				if (project.EndDate.HasValue) project.EndDate = project.EndDate.Value.AddDays(vo.TimeExtensionDays);
			}
			await _db.SaveChangesAsync();
			await tx.CommitAsync();	// operational/commercial only; no journal entry
			return (true, null);
		}

		public async Task<(bool ok, string? error)> DeleteAsync(int companyId, int id)
		{
			var vo = await _db.VariationOrders.Include(v => v.Lines).FirstOrDefaultAsync(v => v.ID == id && v.CompanyID == companyId);
			if (vo == null) return (false, "Variation order not found");
			if (vo.Status != VariationOrderStatuses.Draft) return (false, NotEditableRefused);   // a reviewed order stays on record
			_db.VariationOrderLines.RemoveRange(vo.Lines);
			_db.VariationOrders.Remove(vo);
			await _db.SaveChangesAsync();
			return (true, null);
		}
	}
}
