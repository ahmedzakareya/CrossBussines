using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Models.Context.Hospital
{
	// ==========================================================================================
	// HOSPITAL PHARMACY (unit H10) — dispensing from the inventory.
	//
	// A signed visit's prescription becomes one DISPENSE (RX-000001) on the pharmacy queue, its lines copied
	// from the prescription. A line names an inventory ITEM (a medicine or consumable the doctor picked) or is
	// free text the hospital does not stock (the patient buys it outside). The pharmacist reviews it
	// (Verified), then dispenses: every stocked line leaves the pharmacy store through the inventory's one
	// stock writer (StockService — nearest expiry first, cost to the ledger) and becomes a charge on the
	// visit's bill at the patient's price. The pharmacy store is the warehouse named in the settings.
	// deploy/sql/hospital_h10_pharmacy.sql builds the tables.
	// ==========================================================================================

	public static class HospitalDispenseStatus
	{
		public const string New = "New";
		public const string Verified = "Verified";
		public const string Dispensed = "Dispensed";
		/// H136: the pharmacist refused it, with the reason; it never reaches dispensing.
		public const string Rejected = "Rejected";
		/// H145: some of it left the store and the rest is owed to the patient (the store was short); dispensing again
		/// gives what is owed. A partial dispense is still a dispense: what left is charged, what is owed is not.
		public const string Partial = "Partial";
		public static readonly IReadOnlyList<string> All = new[] { New, Verified, Dispensed, Rejected, Partial };
		/// The pharmacy can still dispense it: reviewed and not, or not wholly, dispensed.
		public static bool Dispensable(string s) => s is Verified or Partial;
	}

	public static class HospitalDispenseSource
	{
		public const string Outpatient = "Outpatient";
		public const string Inpatient = "Inpatient";
		public const string Emergency = "Emergency";
		/// H120: a chemotherapy cycle's drugs, sent to the pharmacy when the cycle is given.
		public const string Oncology = "Oncology";
	}

	/// The company's pharmacy: which warehouse it dispenses from, and how near an expiry counts as "near".
	public class HospitalPharmacySettings
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int? WarehouseId { get; set; }
		public int NearExpiryDays { get; set; } = 60;
		/// H134: the store a recalled or suspect batch is moved into, out of reach of dispensing (hospital_h134_recalls.sql).
		public int? QuarantineWarehouseId { get; set; }
		/// SQL-129: whether a nurse may take a verbal or telephone medication order (off: only the doctor writes orders, as before),
		/// and the hours the doctor has to sign it.
		public bool VerbalOrders { get; set; }
		public int VerbalSignHours { get; set; } = 24;
		/// SQL-135: how many minutes past its time a scheduled dose may be given before the nurse must write why it is late.
		/// NULL (the default) asks nothing, as before; else 15 to 1440.
		public int? LateReasonMinutes { get; set; }
		/// SQL-150: how many hours a continuous infusion's bag may hang, pauses included, before the nursing station warns
		/// that it is to be changed. NULL = 24 (HospitalInfusionRules.DefaultHangHours); else 12 to 168.
		public int? BagHangHours { get; set; }
		/// SQL-151: how the cart fill counts a continuous infusion's bags. NULL or false (the default, the safer rule): a
		/// part of a bag needed sends a whole bag; true: only the whole bags the fill window needs.
		public bool? InfusionFillWholeBags { get; set; }
		/// SQL-156: whether the ward (the nursing station's Admit right) may ask the pharmacy for an infusion's next bag.
		/// NULL or false (the default, as before): only the pharmacy's right (Pharmacy) asks; true: the ward too.
		public bool? WardAsksNextBag { get; set; }
		/// SQL-183 (sg101): what a discharge does with a medicine delivery not yet given. NULL or false (the default): it
		/// refuses and names the delivery, to be given or cancelled first; true: it cancels it, the dose back to the pharmacy store.
		public bool? DischargeReturnsDeliveries { get; set; }
		/// sg110: what a cephalosporin ordered for a patient recorded as allergic to penicillin asks of the doctor
		/// (HospitalCrossAllergyRule): 'reason' (the default) stops the order until the doctor writes why it is still right;
		/// 'caution' lets it go once the doctor ticks that the caution was read, and that tick is kept like a reason.
		public string CrossAllergy { get; set; } = HospitalCrossAllergyRule.Reason;
	}

	/// sg110: the two answers to a penicillin allergy meeting a cephalosporin (HospitalPharmacySettings.CrossAllergy).
	public static class HospitalCrossAllergyRule
	{
		public const string Reason = "reason";
		public const string Caution = "caution";
		public static readonly IReadOnlyList<string> All = new[] { Reason, Caution };
		/// The setting as the order check reads it: anything but 'caution' asks for the reason.
		public static bool Stops(string? rule) => rule != Caution;
	}

	public class HospitalDispense
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public string RxNo { get; set; } = "";
		public int PatientId { get; set; }
		public int? EncounterId { get; set; }
		public string Source { get; set; } = HospitalDispenseSource.Outpatient;
		public int? PrescribedByEmployeeId { get; set; }
		public int? PractitionerId { get; set; }
		public string Status { get; set; } = HospitalDispenseStatus.New;
		public DateTime PrescribedAt { get; set; }
		public DateTime? VerifiedAt { get; set; }
		public int? VerifiedByEmployeeId { get; set; }
		public string? PharmacistNote { get; set; }
		public DateTime? DispensedAt { get; set; }
		public int? DispensedByEmployeeId { get; set; }
		public int? WarehouseId { get; set; }
		public int? BillId { get; set; }
		/// H136: the pharmacist's priority (HospitalRxPriority; null: what the source implies), and a refusal.
		public string? Priority { get; set; }
		public DateTime? RejectedAt { get; set; }
		public int? RejectedByEmployeeId { get; set; }
		public string? RejectReason { get; set; }
	}

	public class HospitalDispenseLine
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int DispenseId { get; set; }
		public int? PrescriptionLineId { get; set; }
		/// The inventory item, or null for a drug the hospital does not stock (free text).
		public int? ItemId { get; set; }
		public string Drug { get; set; } = "";
		public string? Instructions { get; set; }
		public decimal Quantity { get; set; }
		/// Filled on dispensing: what left the store, at what price, from which batches.
		public decimal? DispensedQty { get; set; }
		public decimal? UnitPrice { get; set; }
		public decimal? UnitCost { get; set; }
		public string? Batches { get; set; }
		public DateTime? NearestExpiry { get; set; }
		public int? BillLineId { get; set; }
		public int SortOrder { get; set; }
	}

	public static class HospitalPharmacyModel
	{
		public static void Configure(ModelBuilder b)
		{
			b.Entity<HospitalPharmacySettings>(e => { e.HasIndex(x => x.CompanyId).IsUnique(); e.Property(x => x.CrossAllergy).HasMaxLength(7).IsUnicode(false); });
			HospitalDrugModel.Configure(b);   // H133: the drug master hangs off the pharmacy
			HospitalLotRecallModel.Configure(b);   // H134: batch recalls and their quarantine
			HospitalStockDisposalModel.Configure(b);   // H135: what is destroyed or returned to the supplier
			HospitalPharmacyReviewModel.Configure(b);   // H136: priority, refusal and the pharmacist's interventions
			HospitalControlledCountModel.Configure(b);   // H137: blind counts of the controlled drugs and their discrepancies
			HospitalCartFillModel.Configure(b);   // H138: the unit-dose cart fill
			HospitalDeskConfirmationModel.Configure(b);   // H141: the desk confirms tomorrow's appointments
			HospitalPatientDepositModel.Configure(b);   // H143: the patient's deposits taken at the counter
			HospitalPatientAllergyModel.Configure(b);   // H270: the patient's allergies as a coded list
			HospitalDispenseFillModel.Configure(b);   // H145: each time a dispense line leaves the store (partial dispensing)
			HospitalDispenseReturnModel.Configure(b);   // H146: medicine the patient brings back
			HospitalCreditNoteModel.Configure(b);       // H148: credit notes on a closed bill
			HospitalDispenseScanModel.Configure(b);     // H150: packs scanned at the counter (GS1)
			HospitalFormularyRequestModel.Configure(b); // H152: formulary governance (the committee's decisions)
			HospitalCompoundingModel.Configure(b);      // H153: compounding batch records
			HospitalDeskHandoffModel.Configure(b);      // H158: the desk's handoffs (why they came, where they were sent)
			HospitalCheckinGapModel.Configure(b);        // H159: check-in steps followed up after the counter
			HospitalDeskCheckoutModel.Configure(b);      // H160: checkout at the desk after the consultation
			HospitalClinicDisruptionModel.Configure(b);   // H161: clinic disruptions and the patients they reach
			HospitalVisitCoverageModel.Configure(b);     // H162: insurance verified for each visit
			HospitalPatientContactModel.Configure(b);    // H163: contact preferences, help needed, representatives
			HospitalDeskClaimModel.Configure(b);         // H164: who owns an item of the desk's queues
			HospitalDeskHandoverModel.Configure(b);      // H165: the desk's shift handover
			HospitalRequestKeyModel.Configure(b);        // H166: a desk action sent twice is done once
			HospitalImplantStabilityModel.Configure(b);  // H168: implant stability by protocol
			HospitalClinicalRulesModel.Configure(b);     // H171: the clinical rule register and its approvals
			HospitalClinicalAddendaModel.Configure(b);   // H177: addenda and corrections on locked records
			HospitalResultReviewModel.Configure(b);     // H178: the result follow-up inbox
			HospitalDentalSessionModel.Configure(b);    // H179: the signed dental treatment session
			HospitalCallModel.Configure(b);              // H176: internal calls (the record, never the audio) and their settings
			b.Entity<HospitalDispense>(e =>
			{
				e.HasIndex(x => new { x.CompanyId, x.RxNo }).IsUnique();
				e.HasIndex(x => new { x.CompanyId, x.EncounterId }).IsUnique().HasFilter("[EncounterId] IS NOT NULL");
				e.HasIndex(x => new { x.CompanyId, x.Status });
				e.HasIndex(x => new { x.CompanyId, x.PatientId });
			});
			b.Entity<HospitalDispenseLine>(e =>
			{
				foreach (var p in new[] { nameof(HospitalDispenseLine.Quantity), nameof(HospitalDispenseLine.DispensedQty), nameof(HospitalDispenseLine.UnitPrice), nameof(HospitalDispenseLine.UnitCost) })
					e.Property(p).HasPrecision(18, 4);
				e.HasOne<HospitalDispense>().WithMany().HasForeignKey(x => x.DispenseId).OnDelete(DeleteBehavior.NoAction);
				e.HasIndex(x => new { x.CompanyId, x.DispenseId });
			});
		}
	}
}
