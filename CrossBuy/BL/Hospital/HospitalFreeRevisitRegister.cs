using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.Models.Context;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	/// <summary>
	/// sg113: the free revisits of a period - one row per consultation line that a free revisit priced at zero (sg112),
	/// with the paid bill it rode on, the doctor and department of the visit, and the consultation's list price.
	///
	/// THE PRICE IS TODAY'S LIST PRICE. A hospital service keeps no price history, so the consultation's price at the
	/// moment of the visit cannot be read back; the register prints the service's current list price and says so on every
	/// row (PriceBasis), rather than guessing. One read for the report and the assistant; patient names are the caller's
	/// to mask (the register names the patient by id only).
	/// </summary>
	public static class HospitalFreeRevisitRegister
	{
		public const string CurrentListPrice = "Current list price";

		public sealed record Row(int LineId, int BillId, string BillNo, string BillStatus, int PatientId, string PaidBillNo,
			string? Doctor, string? DoctorEn, string? Department, string? DepartmentEn, string? ServiceCode, string? Service, string? ServiceEn,
			decimal ListPrice, int WindowDays, DateTime AddedAtWard);

		/// The free revisits added in [fromWard, toExWard) on the ward's clock, newest first.
		public static async Task<List<Row>> RowsAsync(CrossDbContext db, int companyId, DateTime fromWard, DateTime toExWard, CancellationToken ct = default)
		{
			DateTime f = HospitalNursingService.WardToUtc(fromWard), t = HospitalNursingService.WardToUtc(toExWard);
			try
			{
				var settingsDays = await db.HospitalBillingSettings.AsNoTracking().Where(s => s.CompanyId == companyId).Select(s => (int?)s.FreeRevisitDays).FirstOrDefaultAsync(ct) ?? 0;
				var rows = await (from l in db.HospitalBillLines.AsNoTracking()
								  join b in db.HospitalBills.AsNoTracking() on l.BillId equals b.ID
								  join pb in db.HospitalBills.AsNoTracking() on l.FreeRevisitOfBillId equals (int?)pb.ID
								  join sv in db.HospitalServices.AsNoTracking() on l.ServiceId equals (int?)sv.ID into svs
								  from sv in svs.DefaultIfEmpty()
								  join e in db.HospitalEncounters.AsNoTracking() on b.EncounterId equals (int?)e.ID into es
								  from e in es.DefaultIfEmpty()
								  join pr in db.HospitalPractitioners.AsNoTracking() on e.PractitionerId equals pr.ID into prs
								  from pr in prs.DefaultIfEmpty()
								  join d in db.HospitalDepartments.AsNoTracking() on l.DepartmentId equals (int?)d.ID into ds
								  from d in ds.DefaultIfEmpty()
								  where l.CompanyId == companyId && b.CompanyId == companyId && pb.CompanyId == companyId
									 && l.FreeRevisitOfBillId != null && l.AddedAt >= f && l.AddedAt < t
								  orderby l.AddedAt descending, l.ID descending
								  select new
								  {
									  l.ID, BillId = b.ID, b.BillNo, b.Status, b.PatientId, Paid = pb.BillNo,
									  Doctor = pr == null ? null : pr.Name, DoctorEn = pr == null ? null : pr.NameEn,
									  Dept = d == null ? null : d.Name, DeptEn = d == null ? null : d.NameEn,
									  Code = sv == null ? l.Code : sv.Code, Service = sv == null ? l.Description : sv.Name, ServiceEn = sv == null ? l.DescriptionEn : sv.NameEn,
									  Price = sv == null ? 0m : sv.Price, Days = sv == null ? null : sv.FreeRevisitDays, l.AddedAt,
								  }).ToListAsync(ct);
				return rows.Select(r => new Row(r.ID, r.BillId, r.BillNo, r.Status, r.PatientId, r.Paid, r.Doctor, r.DoctorEn, r.Dept, r.DeptEn,
					r.Code, r.Service, r.ServiceEn, r.Price, HospitalFreeRevisitRules.Window(settingsDays, r.Days), HospitalNursingService.UtcToWard(r.AddedAt))).ToList();
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return new(); }   // SQL-196 not applied yet
		}

		/// How many free revisits and the list price they waived.
		public static (int Count, decimal Waived) Total(IEnumerable<Row> rows)
		{
			var list = rows.ToList();
			return (list.Count, list.Sum(r => r.ListPrice));
		}
	}
}
