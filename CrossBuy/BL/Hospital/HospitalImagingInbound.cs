using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using FellowOakDicom;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL — PICTURES A DEVICE SENDS ON ITS OWN (the device-linking study: dental devices). A dental sensor's station,
	// a panoramic unit or an intraoral scanner that has no DICOM network sends each file over HTTPS to the imaging
	// interface, naming the imaging order (its accession number, in the address or inside a DICOM file):
	//   · the order must be open (scheduled, arrived, scanning or waiting for its report): a signed report is never added to;
	//   · a DICOM file's patient (PatientID) must be the order's patient, and a number it names must be the order's own;
	//   · the file is filed through the radiographer's own upload (JPEG, PNG, WebP, DICOM or STL, sniffed from its bytes),
	//     AS the employee the interface acts for, that person's imaging rights checked every time.
	// ==========================================================================================
	public static class HospitalImagingInboundRules
	{
		public const string NoAccession = "Name the imaging order: ?accession=, or a DICOM file that carries it";
		public const string NoOrder = "No open imaging order has this accession number";
		public const string OtherPatient = "This file is of another patient (file number {0})";
		public const string OtherOrder = "This file names another accession number ({0})";
		public const string NoImagingRights = "The interface employee lacks imaging rights";
		public const string NoFileRights = "The interface employee lacks File Manager rights";
		public static readonly IReadOnlyList<string> Open = new[] { HospitalRadStatus.Scheduled, HospitalRadStatus.Arrived, HospitalRadStatus.Scanning, HospitalRadStatus.Reporting };

		/// The patient and the accession number a DICOM file names (either may be absent); nulls for anything else.
		public static (string? PatientId, string? Accession) DicomIds(Stream content)
		{
			try
			{
				var ds = DicomFile.Open(content, FileReadOption.SkipLargeTags).Dataset;
				static string? T(string? s) { s = s?.Trim(); return string.IsNullOrEmpty(s) ? null : s; }
				return (T(ds.GetSingleValueOrDefault<string?>(DicomTag.PatientID, null)), T(ds.GetSingleValueOrDefault<string?>(DicomTag.AccessionNumber, null)));
			}
			catch (Exception e) when (e is DicomFileException or DicomDataException or IOException or EndOfStreamException) { return (null, null); }
		}

		/// p103: the study a DICOM file belongs to (its Study Instance UID), or null.
		public static string? StudyUid(Stream content)
		{
			try
			{
				var s = DicomFile.Open(content, FileReadOption.SkipLargeTags).Dataset.GetSingleValueOrDefault<string?>(DicomTag.StudyInstanceUID, null)?.Trim();
				return string.IsNullOrEmpty(s) ? null : s;
			}
			catch (Exception e) when (e is DicomFileException or DicomDataException or IOException or EndOfStreamException) { return null; }
		}

		/// Why this file is not filed on this order, or null.
		public static string? Refusal(string orderMrn, string orderAccession, string? filePatient, string? fileAccession)
		{
			if (filePatient != null && !string.Equals(filePatient, orderMrn, StringComparison.OrdinalIgnoreCase)) return OtherPatient;
			if (fileAccession != null && !string.Equals(fileAccession, orderAccession, StringComparison.OrdinalIgnoreCase)) return OtherOrder;
			return null;
		}

		/// p117: the refusal as the device reads it, with the number it named - the words FileAsync has always answered.
		public static string? RefusalSaid(string orderMrn, string orderAccession, string? filePatient, string? fileAccession) =>
			Refusal(orderMrn, orderAccession, filePatient, fileAccession) is string why ? string.Format(why, why == OtherPatient ? filePatient : fileAccession) : null;
	}

	/// p117: the open imaging order a device's file names, as the pictures and the dose report both find it.
	public sealed record HospitalInboundOrder(int Id, string AccessionNo, string Mrn, int PatientId, string Modality, DateTime? ArrivedAt, DateTime? ScanStartedAt);

	public static class HospitalImagingInbound
	{
		/// p117: ONE path from a device's accession number to its order: open, of this company, and of the patient and
		/// number the file names. The pictures (FileAsync) and the machine's dose report both come through here.
		public static async Task<(HospitalInboundOrder? Order, string? Error)> OrderForAsync(IServiceProvider sp, BusinessContext ctx, string acc,
			string? filePatient, string? fileAccession, CancellationToken ct)
		{
			var db = sp.GetRequiredService<CrossDbContext>();
			var order = await (from o in db.HospitalRadOrders.AsNoTracking()
							   join p in db.HospitalPatients.AsNoTracking() on o.PatientId equals p.ID
							   where o.CompanyId == ctx.CompanyId && o.AccessionNo == acc && HospitalImagingInboundRules.Open.Contains(o.Status)
							   select new HospitalInboundOrder(o.ID, o.AccessionNo, p.Mrn, o.PatientId, o.Modality, o.ArrivedAt, o.ScanStartedAt)).FirstOrDefaultAsync(ct);
			if (order == null) return (null, HospitalImagingInboundRules.NoOrder);
			if (HospitalImagingInboundRules.RefusalSaid(order.Mrn, order.AccessionNo, filePatient, fileAccession) is string why) return (null, why);
			return (order, null);
		}

		/// Files one picture a device sent. Error is an English sentence for the device's log (with {0} filled).
		/// p103: only the DICOM store port passes mayFilePrior - a picture of a study being brought from the archive is then
		/// filed as that earlier study's, and never on an order by its (old) accession number.
		public static async Task<(bool Ok, string? Accession, int? ImageId, string? Error)> FileAsync(IServiceProvider sp, BusinessContext ctx, string? accession,
			string? fileName, Stream body, DateTime nowUtc, CancellationToken ct = default, bool mayFilePrior = false)
		{
			var buffer = new MemoryStream();
			await body.CopyToAsync(buffer, ct);
			if (buffer.Length == 0 || buffer.Length > HospitalRadImageRules.DicomMaxBytes) return (false, null, null, "A file is up to 60 MB");
			string? filePatient = null, fileAccession = null;
			if (HospitalRadImageRules.Sniff(buffer.GetBuffer().AsSpan(0, (int)Math.Min(132, buffer.Length))) == HospitalRadImageRules.Dicom)
			{
				buffer.Position = 0;
				(filePatient, fileAccession) = HospitalImagingInboundRules.DicomIds(buffer);
				if (mayFilePrior)
				{
					buffer.Position = 0;
					if (HospitalImagingInboundRules.StudyUid(buffer) is string study && await PriorAsync(sp, ctx, study, ct) is { } prior)
						return await FilePriorAsync(sp, ctx, prior, filePatient, fileName, buffer, nowUtc, ct);
				}
			}
			var acc = string.IsNullOrWhiteSpace(accession) ? fileAccession : accession.Trim();
			if (acc == null) return (false, null, null, HospitalImagingInboundRules.NoAccession);
			// the upload's own checks answer a bare "forbidden"; a device's operator needs to know WHICH right is missing
			var access = sp.GetRequiredService<IHospitalAccessService>();
			if (!await access.CanAsync(ctx, HospitalActions.Rad, null, ct) && !await access.CanAsync(ctx, HospitalActions.RadReport, null, ct))
				return (false, acc, null, HospitalImagingInboundRules.NoImagingRights);
			var (order, refused) = await OrderForAsync(sp, ctx, acc, filePatient, fileAccession, ct);
			if (order == null) return (false, acc, null, refused);
			buffer.Position = 0;
			var images = ActivatorUtilities.CreateInstance<HospitalRadImageService>(sp);
			var r = await images.UploadAsync(ctx, order.Id, buffer, buffer.Length, fileName, null, ctx.EmployeeId, nowUtc, ct);
			return r.Ok ? (true, acc, r.Id, null) : (false, acc, null, r.Error == "forbidden" ? HospitalImagingInboundRules.NoFileRights : r.Error);
		}

		private sealed record PriorTarget(int Id, int RadOrderId, string Mrn, string? Accession);

		/// p103: the company's study being brought with this Study Instance UID, and its patient's record number; null when
		/// none is being brought (or the table is not there yet).
		private static async Task<PriorTarget?> PriorAsync(IServiceProvider sp, BusinessContext ctx, string studyUid, CancellationToken ct)
		{
			var db = sp.GetRequiredService<CrossDbContext>();
			try
			{
				return await (from s in db.Set<HospitalRadPriorStudy>().AsNoTracking()
							  join p in db.HospitalPatients.AsNoTracking() on s.PatientId equals p.ID
							  where s.CompanyId == ctx.CompanyId && p.CompanyId == ctx.CompanyId && s.StudyUid == studyUid && s.Status == HospitalRadPriorStatus.Retrieving
							  select new PriorTarget(s.ID, s.RadOrderId, p.Mrn, s.Accession)).FirstOrDefaultAsync(ct);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 208 or 207) { return null; }
		}

		private static async Task<(bool Ok, string? Accession, int? ImageId, string? Error)> FilePriorAsync(IServiceProvider sp, BusinessContext ctx, PriorTarget prior,
			string? filePatient, string? fileName, MemoryStream buffer, DateTime nowUtc, CancellationToken ct)
		{
			if (HospitalDicomRetrieveRules.FilingRefusal(prior.Mrn, filePatient) is string why)
				return (false, prior.Accession, null, string.Format(why, filePatient));
			var access = sp.GetRequiredService<IHospitalAccessService>();
			if (!await access.CanAsync(ctx, HospitalActions.Rad, null, ct) && !await access.CanAsync(ctx, HospitalActions.RadReport, null, ct))
				return (false, prior.Accession, null, HospitalImagingInboundRules.NoImagingRights);
			buffer.Position = 0;
			var images = ActivatorUtilities.CreateInstance<HospitalRadImageService>(sp);
			var r = await images.UploadAsync(ctx, prior.RadOrderId, buffer, buffer.Length, fileName, null, ctx.EmployeeId, nowUtc, ct, priorStudyId: prior.Id);
			if (!r.Ok) return (false, prior.Accession, null, r.Error == "forbidden" ? HospitalImagingInboundRules.NoFileRights : r.Error);
			// counted from the pictures themselves: a picture sent twice is filed (and counted) once
			var db = sp.GetRequiredService<CrossDbContext>();
			int co = ctx.CompanyId, id = prior.Id;
			int filed = await db.Set<HospitalRadImage>().CountAsync(i => i.CompanyId == co && i.PriorStudyId == id, ct);
			await db.Set<HospitalRadPriorStudy>().Where(s => s.CompanyId == co && s.ID == id).ExecuteUpdateAsync(u => u.SetProperty(s => s.Received, filed), ct);
			return (true, prior.Accession, r.Id, null);
		}
	}
}
