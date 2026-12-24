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

		/// Why this file is not filed on this order, or null.
		public static string? Refusal(string orderMrn, string orderAccession, string? filePatient, string? fileAccession)
		{
			if (filePatient != null && !string.Equals(filePatient, orderMrn, StringComparison.OrdinalIgnoreCase)) return OtherPatient;
			if (fileAccession != null && !string.Equals(fileAccession, orderAccession, StringComparison.OrdinalIgnoreCase)) return OtherOrder;
			return null;
		}
	}

	public static class HospitalImagingInbound
	{
		/// Files one picture a device sent. Error is an English sentence for the device's log (with {0} filled).
		public static async Task<(bool Ok, string? Accession, int? ImageId, string? Error)> FileAsync(IServiceProvider sp, BusinessContext ctx, string? accession,
			string? fileName, Stream body, DateTime nowUtc, CancellationToken ct = default)
		{
			var buffer = new MemoryStream();
			await body.CopyToAsync(buffer, ct);
			if (buffer.Length == 0 || buffer.Length > HospitalRadImageRules.DicomMaxBytes) return (false, null, null, "A file is up to 60 MB");
			string? filePatient = null, fileAccession = null;
			if (HospitalRadImageRules.Sniff(buffer.GetBuffer().AsSpan(0, (int)Math.Min(132, buffer.Length))) == HospitalRadImageRules.Dicom)
			{
				buffer.Position = 0;
				(filePatient, fileAccession) = HospitalImagingInboundRules.DicomIds(buffer);
			}
			var acc = string.IsNullOrWhiteSpace(accession) ? fileAccession : accession.Trim();
			if (acc == null) return (false, null, null, HospitalImagingInboundRules.NoAccession);
			// the upload's own checks answer a bare "forbidden"; a device's operator needs to know WHICH right is missing
			var access = sp.GetRequiredService<IHospitalAccessService>();
			if (!await access.CanAsync(ctx, HospitalActions.Rad, null, ct) && !await access.CanAsync(ctx, HospitalActions.RadReport, null, ct))
				return (false, acc, null, HospitalImagingInboundRules.NoImagingRights);
			var db = sp.GetRequiredService<CrossDbContext>();
			var order = await (from o in db.HospitalRadOrders.AsNoTracking()
							   join p in db.HospitalPatients.AsNoTracking() on o.PatientId equals p.ID
							   where o.CompanyId == ctx.CompanyId && o.AccessionNo == acc && HospitalImagingInboundRules.Open.Contains(o.Status)
							   select new { o.ID, o.AccessionNo, p.Mrn }).FirstOrDefaultAsync(ct);
			if (order == null) return (false, acc, null, HospitalImagingInboundRules.NoOrder);
			if (HospitalImagingInboundRules.Refusal(order.Mrn, order.AccessionNo, filePatient, fileAccession) is string why)
				return (false, acc, null, string.Format(why, why == HospitalImagingInboundRules.OtherPatient ? filePatient : fileAccession));
			buffer.Position = 0;
			var images = ActivatorUtilities.CreateInstance<HospitalRadImageService>(sp);
			var r = await images.UploadAsync(ctx, order.ID, buffer, buffer.Length, fileName, null, ctx.EmployeeId, nowUtc, ct);
			return r.Ok ? (true, acc, r.Id, null) : (false, acc, null, r.Error == "forbidden" ? HospitalImagingInboundRules.NoFileRights : r.Error);
		}
	}
}
