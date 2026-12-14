using System.ComponentModel.DataAnnotations.Schema;

namespace CrossBuy.Models.Context.Accounting
{
	// Phase-6 Fixed Assets & Depreciation entities.

	public class AssetCategory
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		public string Name { get; set; } = "";
		public string? NameEn { get; set; }
		public int DefaultUsefulLifeMonths { get; set; } = 60;
		public string DepreciationMethod { get; set; } = "StraightLine";
		public int CostAccountId { get; set; }          // 1201 by default
		public int AccumDepAccountId { get; set; }       // 1202
		public int DepExpenseAccountId { get; set; }     // 520103
		public bool IsActive { get; set; } = true;
		public DateTime? CreatedAt { get; set; }
		// Item 16 (SQL-92). The three accounts a revaluation or an impairment posts to. A category without them cannot be
		// revalued or impaired: the service refuses and names the category, it never guesses an account.
		public decimal? DecliningFactor { get; set; }
		public int? RevaluationSurplusAccountId { get; set; }   // equity
		public int? ImpairmentLossAccountId { get; set; }       // profit or loss
		public int? AccumImpairmentAccountId { get; set; }      // contra-asset
	}

	public class FixedAsset
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		public string? AssetNo { get; set; }
		public string Name { get; set; } = "";
		public string? NameEn { get; set; }
		public int? CategoryId { get; set; }
		public DateTime AcquisitionDate { get; set; }
		public decimal Cost { get; set; }
		public decimal SalvageValue { get; set; }
		public int UsefulLifeMonths { get; set; } = 60;
		public string DepreciationMethod { get; set; } = "StraightLine";
		public int CostAccountId { get; set; }
		public int AccumDepAccountId { get; set; }
		public int DepExpenseAccountId { get; set; }
		public int? CostCenterId { get; set; }
		public decimal AccumulatedDepreciation { get; set; }   // running
		public DateTime? LastDepreciationDate { get; set; }
		public string Status { get; set; } = "Active";          // Active / FullyDepreciated / Disposed
		public DateTime? DisposalDate { get; set; }
		public decimal? DisposalProceeds { get; set; }
		public int? AcquisitionJournalEntryId { get; set; }
		public int? DisposalJournalEntryId { get; set; }
		public string? Notes { get; set; }
		public DateTime? CreatedAt { get; set; }
		// Item 16 (SQL-92). The defaults are today's behaviour: straight-line, whole months, nothing impaired, no branch.
		public decimal? DecliningFactor { get; set; }          // DecliningBalance: 2 = double-declining
		public decimal? TotalUnits { get; set; }               // UnitsOfProduction: units over the whole life
		public decimal UnitsUsed { get; set; }
		public string ProrationBasis { get; set; } = "FullMonth";   // FullMonth | Daily
		public decimal AccumulatedImpairment { get; set; }
		public decimal RevaluationSurplus { get; set; }        // this asset's share of the revaluation surplus in equity
		public decimal ChargedLosses { get; set; }             // decreases charged to profit or loss, not yet reversed
		[Column(TypeName = "date")] public DateTime? RemeasuredAt { get; set; }            // last revaluation or impairment
		public int? BranchId { get; set; }

		[NotMapped] public decimal NetBookValue => Cost - AccumulatedDepreciation - AccumulatedImpairment;
	}

	/// One revaluation, impairment, transfer or disposal of an asset (SQL-92). Never deleted: a wrong revaluation is
	/// corrected by another one.
	public class FixedAssetAdjustment
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		public int FixedAssetId { get; set; }
		public string Kind { get; set; } = "";
		[Column(TypeName = "date")] public DateTime EffectiveDate { get; set; }
		public decimal CarryingBefore { get; set; }
		public decimal CarryingAfter { get; set; }
		public decimal Amount { get; set; }          // fair value, recoverable amount or proceeds
		public decimal ToSurplus { get; set; }       // + into equity, - out of it
		public decimal ToProfitOrLoss { get; set; }  // + a gain, - a loss
		public decimal Depreciation { get; set; }    // a disposal's last part-month
		public int? FromCostCenterId { get; set; }
		public int? ToCostCenterId { get; set; }
		public int? FromBranchId { get; set; }
		public int? ToBranchId { get; set; }
		public int? JournalEntryId { get; set; }
		public string Reason { get; set; } = "";
		public int CreatedBy { get; set; }
		public DateTime CreatedAt { get; set; }
	}

	/// The units an asset produced in one month, for the units-of-production method (SQL-92).
	public class FixedAssetUsage
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		public int FixedAssetId { get; set; }
		[Column(TypeName = "date")] public DateTime PeriodDate { get; set; }     // the month's last day
		public decimal Units { get; set; }
		public string? Note { get; set; }
		public int UpdatedBy { get; set; }
		public DateTime UpdatedAt { get; set; }
	}

	public class DepreciationRun
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		public DateTime PeriodDate { get; set; }   // month being depreciated (month-end)
		public DateTime RunDate { get; set; }
		public decimal TotalAmount { get; set; }
		public int AssetCount { get; set; }
		public string Status { get; set; } = "Posted";
		public int? JournalEntryId { get; set; }
		public string? Notes { get; set; }
		public DateTime? CreatedAt { get; set; }
		public ICollection<DepreciationLine> Lines { get; set; } = new List<DepreciationLine>();
	}

	public class DepreciationLine
	{
		public int ID { get; set; }
		public int DepreciationRunId { get; set; }
		public int FixedAssetId { get; set; }
		public decimal Amount { get; set; }
		public decimal AccumulatedAfter { get; set; }
		public decimal NetBookValueAfter { get; set; }
		[ForeignKey(nameof(DepreciationRunId))] public DepreciationRun? Run { get; set; }
	}
}
