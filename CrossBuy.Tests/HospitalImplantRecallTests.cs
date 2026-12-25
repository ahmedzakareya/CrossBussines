using CrossBuy.BL.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg72 — a recall reaches the consignment implants of its lot. What must never happen: a lot held only as consignment that
	// cannot be recalled; an implant of a recalled lot used on a case (charged, a purchase order raised); a patient who
	// received one missing from the recall's list; that list opening wider than the recall's own patient list does today.
	// ==========================================================================================
	public class HospitalImplantRecallTests
	{
		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return d!.FullName;
		}
		private static string Read(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root(), "CrossBuy" }.Concat(p).ToArray()));

		[Fact]
		public void An_implanted_unit_reaches_its_patient_as_one_unit()
		{
			var reached = HospitalLotRecallRules.Reached(new[]
			{
				new HospitalLotRecallIssue(23, -1, 1, new DateTime(2026, 12, 20), HospitalLotRecallWays.Implanted),
				new HospitalLotRecallIssue(25, -1, 2, new DateTime(2026, 12, 21), HospitalLotRecallWays.Dispensed),
			});
			var implanted = Assert.Single(reached, r => r.PatientId == 23);
			Assert.Equal(1m, implanted.Qty);
			Assert.Equal(new[] { "Implanted" }, implanted.Ways);
		}

		[Fact]
		public void Use_refuses_a_recalled_lot_before_the_implant_is_claimed()
		{
			var svc = Read("BL", "Hospital", "HospitalConsignmentService.cs");
			var use = svc[svc.IndexOf("public async Task<HospitalResult> UseAsync(", StringComparison.Ordinal)..];
			var refuse = use.IndexOf("return HospitalResult.Fail(\"Lot {0} of this implant is under recall {1}; it cannot be used\", lot, recall);", StringComparison.Ordinal);
			var claim = use.IndexOf("ExecuteUpdateAsync(", StringComparison.Ordinal);
			Assert.True(refuse > 0 && refuse < claim, "the recall refusal must come before the claim (nothing charged, no order raised)");
			Assert.Contains("r.Status == HospitalLotRecallStatus.Quarantined", svc);
			// the theatre's picker shows the recalled serial and cannot pick it
			Assert.Contains("<option value=\"@c.Row.ID\" disabled=\"@(c.RecallNo != null)\">", Read("Views", "Hospital", "Theatre.cshtml"));
		}

		[Fact]
		public void A_consignment_only_lot_opens_a_recall_and_its_patients_join_the_one_patient_list()
		{
			var svc = Read("BL", "Hospital", "HospitalLotRecallService.cs");
			Assert.Contains("&& !(await ImplantLotsAsync(ctx, input.ItemId, ct)).Any(l => l.Lot == input.BatchNo)) return HospitalResult.Fail(\"not_found\");", svc);
			Assert.Contains("if (batchId == null) return await ImplantedAsync(ctx, itemId, batchNo, ct);", svc);
			Assert.Contains("list.AddRange(await ImplantedAsync(ctx, itemId, batchNo, ct));", svc);
			// the implanted patients go through the same list, the same name mask and the same page gate as every other way:
			// no second list of names exists for implants - the screen shows only how many are still in the store
			Assert.Contains("var reached = HospitalLotRecallRules.Reached(await IssuesAsync(ctx, r.ItemId, r.BatchNo, ct));", svc);
			Assert.Contains("return new HospitalLotRecallPatient(p.ID, mask.Name(p.ID, p.Name), mask.NameEn(p.ID, p.NameEn!), p.Mrn, mask.Detail(p.ID, p.PhotoPath), mask.Detail(p.ID, p.Phone), x.Qty, x.LastAt, x.Ways);", svc);
			var view = Read("Views", "Hospital", "Recall.cshtml");
			var block = view[view.IndexOf("data-recall-implants", StringComparison.Ordinal)..];
			block = block[..block.IndexOf("}", StringComparison.Ordinal)];
			Assert.DoesNotContain("Patient", block);
			var ctl = Read("Controllers", "HospitalController.Recalls.cs");
			Assert.Contains("[HttpGet(\"Pharmacy/Recalls/{id:int}\")]\n\t\t[HospitalPerm(HospitalActions.Read)]", ctl.Replace("\r\n", "\n"));
		}

		// sg73: a dental implant of the lot is reached only when its scanned product code is a code of the recalled item;
		// one with the lot alone is counted as not certain, and never named
		[Fact]
		public void A_dental_implant_is_reached_by_its_product_code_and_one_without_is_only_counted()
		{
			var day = new DateTime(2026, 12, 20);
			var (reached, unsure) = HospitalLotRecallRules.DentalSplit(new (int, string?, DateTime)[]
			{
				(23, "09506000134352", day),   // the item's 13-digit barcode is one form of this GTIN
				(25, null, day),
				(27, "04000000000000", day),   // another product's lot of the same name
			}, new HashSet<string> { "9506000134352" });
			var r = Assert.Single(reached);
			Assert.Equal(23, r.PatientId);
			Assert.Equal(HospitalLotRecallWays.Implanted, r.Way);
			Assert.Equal(1, unsure);
		}

		[Fact]
		public void The_not_certain_dental_count_names_no_one()
		{
			var view = Read("Views", "Hospital", "Recall.cshtml");
			var block = view[view.IndexOf("data-recall-dental-unsure", StringComparison.Ordinal)..];
			block = block[..block.IndexOf("}", StringComparison.Ordinal)];
			Assert.DoesNotContain("Patient", block);
			var svc = Read("BL", "Hospital", "HospitalLotRecallService.cs");
			Assert.Contains(".Concat(dental).ToList();", svc);
			Assert.Contains("{ return dental; }", svc);
		}
	}
}
