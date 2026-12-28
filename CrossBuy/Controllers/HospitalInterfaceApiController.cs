using System.Text;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

	/// A device posts its message or file as the raw body (HL7, ASTM text, DICOM, a picture). A body sent as a form
	/// (application/x-www-form-urlencoded, multipart/form-data) is not one of those, and MVC's form value providers would
	/// try to parse it before the action runs - a picture's bytes as form keys threw, a 500. Refused here, before model
	/// binding, as 415 Unsupported Media Type, with nothing read and no interface opened.
	[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
	public sealed class DeviceRawBodyAttribute : Attribute, Microsoft.AspNetCore.Mvc.Filters.IResourceFilter
	{
		public const string Refusal = "Send the message or file as the raw body (for example application/octet-stream), not as a form";
		public void OnResourceExecuting(Microsoft.AspNetCore.Mvc.Filters.ResourceExecutingContext context)
		{
			if (context.HttpContext.Request.HasFormContentType)
				context.Result = new ObjectResult(new { ok = false, error = Refusal }) { StatusCode = StatusCodes.Status415UnsupportedMediaType };
		}
		public void OnResourceExecuted(Microsoft.AspNetCore.Mvc.Filters.ResourceExecutedContext context) { }
	}

namespace CrossBuy.Controllers
{
	// HOSPITAL H215 — the machine side of the interface channel (see HospitalInterfaceService). No session and no
	// cookie: a machine presents its key in the X-Interface-Key header; the key opens one interface of one kind, and
	// the work is done as the employee that interface acts for, with that person's rights at that moment.
	[Route("api/hospital/interfaces")]
	[IgnoreAntiforgeryToken]
	[DeviceRawBody]
	public class HospitalInterfaceApiController : Controller
	{
		private readonly CrossDbContext _db;
		private readonly IBusinessContextFactory _contexts;
		public HospitalInterfaceApiController(CrossDbContext db, IBusinessContextFactory contexts) { _db = db; _contexts = contexts; }

		private HospitalInterfaceService Interfaces => ActivatorUtilities.CreateInstance<HospitalInterfaceService>(HttpContext.RequestServices);
		private const string KeyHeader = "X-Interface-Key";

		private async Task<(HospitalInterface I, BusinessContext Ctx)?> OpenAsync(string code, string kind, CancellationToken ct)
		{
			return await HospitalInterfaceInbound.OpenAsync(HttpContext.RequestServices, code, Request.Headers[KeyHeader].FirstOrDefault(), new[] { kind }, ct);   // H227: shared with MLLP
		}

		[AllowAnonymous]
		[AnonymousByDesign(
			"An analyser or interface engine has no login: it presents its interface key (X-Interface-Key; random, stored only as a " +
			"SHA-256 hash, shown once). The key opens one LabResults interface of one company; the message is filed through the " +
			"laboratory's own receive path AS the employee the interface acts for, with that person's rights checked on every message. " +
			"A wrong, inactive or other-kind key gets a bare 401 and nothing is read.")]
		[HttpPost("{code}/hl7")]
		[RequestSizeLimit(1_000_000)]
		public async Task<IActionResult> Hl7(string code, CancellationToken ct = default)
		{
			var open = await OpenAsync(code, HospitalInterfaceKind.LabResults, ct);
			if (open == null) return Unauthorized();
			string raw;
			raw = await HospitalMllp.ReadHl7Async(Request.Body, ct);   // p146: in the set MSH-18 names
			return Content(HospitalInterfaceRules.AddressTo(await HospitalInterfaceInbound.LabAsync(HttpContext.RequestServices, open.Value.I, open.Value.Ctx, raw, ct), raw), "application/hl7-v2", Encoding.UTF8);   // H227: the path an MLLP port shares
		}

		[AllowAnonymous]
		[AnonymousByDesign(
			"An ECG machine or its management system has no login: it presents its interface key (X-Interface-Key; hashed, shown once). " +
			"The key opens one CardioResults interface of one company; the measurements are filed on the requested ECG study the message " +
			"names, as the device reading, AS the employee the interface acts for (consult rights checked on every message); the cardiologist " +
			"still confirms and signs. A wrong, inactive or other-kind key gets a bare 401 and nothing is read.")]
		[HttpPost("{code}/ecg")]
		[RequestSizeLimit(28_000_000)]   // SQL-139: a Holter station's report (PDF up to 20 MB) travels inside the message, in Base64
		public async Task<IActionResult> Ecg(string code, CancellationToken ct = default)
		{
			var open = await OpenAsync(code, HospitalInterfaceKind.CardioResults, ct);
			if (open == null) return Unauthorized();
			string raw;
			raw = await HospitalMllp.ReadHl7Async(Request.Body, ct);   // p146: in the set MSH-18 names
			return Content(HospitalInterfaceRules.AddressTo(await HospitalInterfaceInbound.EcgAsync(HttpContext.RequestServices, open.Value.I, open.Value.Ctx, raw, ct), raw), "application/hl7-v2", Encoding.UTF8);   // H227: the path an MLLP port shares
		}

		[AllowAnonymous]
		[AnonymousByDesign(
			"A nerve function device (Sudoscan) or its workstation has no login: it presents its interface key (X-Interface-Key; hashed, shown once). " +
			"The key opens one NerveResults interface of one company; the hand and foot conductances are filed on the requested test the message " +
			"names, as the device reading, AS the employee the interface acts for (consult rights checked on every message); the doctor still " +
			"confirms and signs. A wrong, inactive or other-kind key gets a bare 401 and nothing is read.")]
		[HttpPost("{code}/nerve")]
		[RequestSizeLimit(1_000_000)]
		public async Task<IActionResult> Nerve(string code, CancellationToken ct = default)
		{
			var open = await OpenAsync(code, HospitalInterfaceKind.NerveResults, ct);
			if (open == null) return Unauthorized();
			string raw;
			raw = await HospitalMllp.ReadHl7Async(Request.Body, ct);   // p146: in the set MSH-18 names
			return Content(HospitalInterfaceRules.AddressTo(await HospitalInterfaceInbound.NerveAsync(HttpContext.RequestServices, open.Value.I, open.Value.Ctx, raw, ct), raw), "application/hl7-v2", Encoding.UTF8);
		}

		[AllowAnonymous]
		[AnonymousByDesign(
			"A bedside monitor or its central station has no login: it presents its interface key (X-Interface-Key; hashed, shown once). " +
			"The key opens one VitalSigns interface of one company; each set of vital signs is placed on the patient by the bed and file number " +
			"the message names, AS the employee the interface acts for (admission rights checked on every message), and waits for a nurse to " +
			"accept it before it is charted. A wrong, inactive or other-kind key gets a bare 401 and nothing is read.")]
		[HttpPost("{code}/vitals")]
		[RequestSizeLimit(1_000_000)]
		public async Task<IActionResult> Vitals(string code, CancellationToken ct = default)
		{
			var open = await OpenAsync(code, HospitalInterfaceKind.VitalSigns, ct);
			if (open == null) return Unauthorized();
			string raw;
			raw = await HospitalMllp.ReadHl7Async(Request.Body, ct);   // p146: in the set MSH-18 names
			return Content(HospitalInterfaceRules.AddressTo(await HospitalInterfaceInbound.VitalsAsync(HttpContext.RequestServices, open.Value.I, open.Value.Ctx, raw, ct), raw), "application/hl7-v2", Encoding.UTF8);
		}

		[AllowAnonymous]
		[AnonymousByDesign(
			"An infusion pump or a ventilator, or its maker's gateway, has no login: it presents its interface key (X-Interface-Key; hashed, shown once). " +
			"The key opens one TherapyDevices interface of one company; each reading is placed on the patient by the bed and file number the message " +
			"names, AS the employee the interface acts for (admission rights checked on every message), and is only shown: never charted, and nothing " +
			"is sent back to the device. A wrong, inactive or other-kind key gets a bare 401 and nothing is read.")]
		[HttpPost("{code}/therapy")]
		[RequestSizeLimit(1_000_000)]
		public async Task<IActionResult> Therapy(string code, CancellationToken ct = default)
		{
			var open = await OpenAsync(code, HospitalInterfaceKind.TherapyDevices, ct);
			if (open == null) return Unauthorized();
			string raw;
			raw = await HospitalMllp.ReadHl7Async(Request.Body, ct);   // p146: in the set MSH-18 names
			return Content(HospitalInterfaceRules.AddressTo(await HospitalInterfaceInbound.TherapyAsync(HttpContext.RequestServices, open.Value.I, open.Value.Ctx, raw, ct), raw), "application/hl7-v2", Encoding.UTF8);
		}

		[AllowAnonymous]
		[AnonymousByDesign(
			"A dental sensor's station, a panoramic unit or an intraoral scanner has no login: it presents its interface key (X-Interface-Key; " +
			"hashed, shown once). The key opens one ImagingWorklist interface of one company; the file (JPEG, PNG, WebP, DICOM or STL, sniffed " +
			"from its bytes) is filed on the OPEN imaging order its accession number names, through the radiographer's own upload AS the employee " +
			"the interface acts for (imaging rights checked each time); a DICOM file of another patient or another order is refused. A wrong, " +
			"inactive or other-kind key gets a bare 401 and nothing is read.")]
		[HttpPost("{code}/images")]
		[RequestSizeLimit(61 * 1024 * 1024)]
		public async Task<IActionResult> Images(string code, string? accession, string? name, CancellationToken ct = default)
		{
			var open = await OpenAsync(code, HospitalInterfaceKind.ImagingWorklist, ct);
			if (open == null) return Unauthorized();
			var (ok, acc, image, error) = await HospitalImagingInbound.FileAsync(HttpContext.RequestServices, open.Value.Ctx, accession, name, Request.Body, DateTime.UtcNow, ct);
			// p142: one line in the interface's message log, as the DICOM store writes for each picture (a worklist read is not
			// logged: a broker polls every minute or so; opening the interface already marks it used)
			await HospitalInterfaceInbound.LoggedAsync(HttpContext.RequestServices, open.Value.I, HospitalInterfaceChannel.Https, acc ?? accession ?? "",
				ok ? "AA" : "AR", ok ? "Picture filed" + (image is int id ? " (" + id + ")" : "") : error, ct);
			return ok ? Json(new { ok, accession = acc, image }) : StatusCode(422, new { ok, accession = acc, error });
		}

		[AllowAnonymous]
		[AnonymousByDesign(
			"A modality worklist broker has no login: it presents its interface key (X-Interface-Key; hashed, shown once). The key opens " +
			"one ImagingWorklist interface of one company, and the scheduled imaging orders are read AS the employee the interface acts " +
			"for (radiology rights checked each time). It reads; it writes nothing but the interface's last-used time.")]
		[HttpGet("{code}/worklist")]
		public async Task<IActionResult> Worklist(string code, string? modality, string? format, CancellationToken ct = default)
		{
			var open = await OpenAsync(code, HospitalInterfaceKind.ImagingWorklist, ct);
			if (open == null) return Unauthorized();
			var items = await Interfaces.WorklistAsync(open.Value.Ctx, modality, DateTime.UtcNow, ct);
			if (string.Equals(format, "hl7", StringComparison.OrdinalIgnoreCase))
				return Content(string.Concat(items.Select(x => "\v" + x.Hl7 + "\x1c\r")), "application/hl7-v2", Encoding.UTF8);   // MLLP-framed batch
			return Json(items.Select(x => new { accession = x.Accession, mrn = x.Mrn, patient = x.Patient, modality = x.Modality, exam = x.Exam, orderedAt = x.OrderedAt, priority = x.Priority, hl7 = x.Hl7 }));
		}
	}
}
