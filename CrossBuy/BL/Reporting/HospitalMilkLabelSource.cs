using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Reporting
{
	// ============================================================================================
	// HOSPITAL sg115 — a bag of expressed breast milk's label as ONE row: the bag number (DocumentNo — the label prints it as
	// text and as the QR the cot scan reads), the baby (the patient of the label), the mother and her file number, the
	// volume, how it is kept, when it was expressed (DocumentDate) and its use-by. Another company's id is an empty set.
	// ============================================================================================
	public sealed class HospitalMilkLabelSource : IReportDataSource
	{
		private readonly CrossDbContext _db;
		private readonly IServiceProvider? _services;   // the restricted-file gate is resolved on use
		public HospitalMilkLabelSource(CrossDbContext db, IServiceProvider? services = null) { _db = db; _services = services; }
		public string Key => HospitalDocumentDatasetCodes.MilkLabel;

		public async Task<ReportDataSet> FetchAsync(ReportDataQuery query, CancellationToken cancellationToken = default)
		{
			ArgumentNullException.ThrowIfNull(query);
			var ctx = query.Context; var ct = cancellationToken;
			var builder = new ReportDataSetBuilder(query.RequestedColumns.Count > 0 ? query.RequestedColumns : query.Definition.Columns);
			if (ctx.CompanyId <= 0) return builder.Build(totalRowCount: 0);
			var id = query.Parameters.GetInt("MilkBagId");
			if (id is not > 0) return builder.Build(totalRowCount: 0);
			var bag = await _db.Set<HospitalMilkBag>().AsNoTracking().FirstOrDefaultAsync(x => x.ID == id.Value && x.CompanyId == ctx.CompanyId, ct);
			if (bag == null) return builder.Build(totalRowCount: 0);
			var baby = await _db.HospitalPatients.AsNoTracking().FirstOrDefaultAsync(p => p.ID == bag.BabyPatientId && p.CompanyId == ctx.CompanyId, ct);
			var mother = await _db.HospitalPatients.AsNoTracking().FirstOrDefaultAsync(p => p.ID == bag.MotherPatientId && p.CompanyId == ctx.CompanyId, ct);
			if (baby == null || mother == null) return builder.Build(totalRowCount: 0);
			bool ar = AccountingSourceHelpers.Arabic(query);

			if (await HospitalDocumentGate.RefusalAsync(_services, _db, query, baby.ID, ct) is { } refused) return builder.Build(totalRowCount: 0, notice: refused);   // a restricted file prints only for whom it opens (H64)
			var header = await HospitalDocumentRows.HeaderAsync(_db, ctx, ar, baby, null, bag.BagNo, bag.ExpressedAt, bag.ExpressedAt, ct);
			header["LineNo"] = 1;
			header["Mother"] = HospitalDocumentRows.P(ar, mother.Name, mother.NameEn);
			header["MotherMrn"] = mother.Mrn;
			header["Volume"] = bag.VolumeMl.ToString(System.Globalization.CultureInfo.InvariantCulture) + " mL";
			header["Storage"] = bag.Storage switch
			{
				HospitalMilkStorage.Frozen => ar ? "مجمّد" : "Frozen",
				HospitalMilkStorage.Thawed => ar ? "مُذاب" : "Thawed",
				_ => ar ? "مبرّد" : "Fridge",
			};
			header["UseBy"] = bag.UseBy.ToLocalTime();
			builder.AddRow(header);
			return builder.Build(totalRowCount: 1);
		}
	}
}
