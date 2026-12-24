using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace CrossBuy.Models
{
	// ==========================================================================================
	// HOSPITAL — THE RESTRICTED-FILE GUARD ON EVERY SCREEN. The file screen (Patient/{id}) has always asked whether the
	// caller may open a restricted file (H64); every other screen that opens a patient's record by id — a visit, a bill,
	// a lab order, an imaging order, a stay — did not. Now each such action names what its id is:
	//
	//   [HospitalRecord(HospitalRecordKind.Encounter, "id")]       the id is a visit; its patient is guarded
	//   [NotAPatientRecord("a price list")]                        the id is not a patient's: nothing to guard
	//
	// and this ONE filter (on HospitalController) turns the id into its patient (HospitalRecordPatients) and asks the same
	// question the file asks (HospitalRestrictedAccessService). A refusal is logged in the access trail (who, the kind,
	// the id, the screen, when); a page answers with the break-glass gate — breaking the glass reloads the screen that was
	// asked for — and anything else answers 403 "restricted". A record that is not there passes on to the action's own
	// "not found", so nothing about it leaks. HospitalScreenGateTests fails on any action with an id that names neither.
	// ==========================================================================================
	[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
	public sealed class HospitalRecordAttribute : Attribute
	{
		public HospitalRecordAttribute(string kind, string parameter) { Kind = kind; Parameter = parameter; }
		public string Kind { get; }
		public string Parameter { get; }
		/// With Kind = FromParameter: the parameter that names the kind (an entity code, a survey kind).
		/// Either name may be "input.Property": a property of the bound body.
		public string? KindParameter { get; init; }
		/// With Kind = FromParameter: the action saves only on a kind it knows, so a name the guard does not know is
		/// refused rather than passed (an addendum's subject, a result's kind, a session's kind). Without it, an unknown
		/// name is not a patient's record (a room's conversation) and passes.
		public bool KnownKind { get; init; }
		/// A second record of the same kind the action opens with the first (two files compared side by side): the
		/// screen opens only when both may be opened.
		public string? AndParameter { get; init; }
		/// The action asks the gate itself (the file and its summary: they also record the open), so the filter steps aside.
		public bool Inline { get; init; }
	}

	[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
	public sealed class NotAPatientRecordAttribute : Attribute
	{
		public NotAPatientRecordAttribute(string reason) { Reason = reason; }
		public string Reason { get; }
	}

	[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
	public sealed class HospitalRecordGuardAttribute : Attribute, IAsyncActionFilter
	{
		public const string Refused = "restricted";

		public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
		{
			var record = context.ActionDescriptor.EndpointMetadata.OfType<HospitalRecordAttribute>().FirstOrDefault();
			if (record == null || record.Inline) { await next(); return; }

			var kind = record.Kind == HospitalRecordKind.FromParameter
				? HospitalRecordPatients.KindOf(Arg(context, record.KindParameter) as string)
				: record.Kind;
			long Id(string? name) => Arg(context, name) switch { int i => i, long l => l, _ => 0 };
			// one record, or two of one kind (two files compared side by side): each must open
			var ids = new[] { Id(record.Parameter), Id(record.AndParameter) }.Where(x => x > 0).Distinct().ToList();
			// a kind the guard cannot check is refused, and answered as the action answers a kind it does not know
			if (kind == null && record.KnownKind) { context.Result = new NotFoundObjectResult(new { ok = false, code = "not_found" }); return; }
			if (kind == null || ids.Count == 0) { await next(); return; }

			var http = context.HttpContext; var ct = http.RequestAborted;
			var services = http.RequestServices;
			var contexts = services.GetService(typeof(IBusinessContextAccessor)) as IBusinessContextAccessor;
			var ctx = contexts == null ? null : await contexts.TryGetCurrentAsync(ct);
			if (ctx == null || ctx.CompanyId <= 0) { await next(); return; }   // no signed-in caller: the session and permission gates refuse it
			if (services.GetService(typeof(CrossDbContext)) is not CrossDbContext db) { await DenyAsync(context, null); return; }

			foreach (var id in ids)
			{
				var patientId = await HospitalRecordPatients.OfAsync(db, ctx.CompanyId, kind, id, ct);
				if (patientId is not int pid) continue;   // not there: the action answers its own "not found"

				// the same decision as the file and its papers (one gate, failing closed)
				if (await BL.Reporting.HospitalDocumentGate.OpensAsync(services, db, ctx, pid, ct)) continue;

				await HospitalAccessTrail.RefusedAsync(db, ctx.CompanyId, ctx.EmployeeId, pid, kind, id, http.Request.Path.Value, DateTime.UtcNow, ct);
				await DenyAsync(context, pid);
				return;
			}
			await next();
		}

		private static object? Arg(ActionExecutingContext context, string? name)
		{
			if (string.IsNullOrEmpty(name)) return null;
			// "input.AdmissionId": a property of the bound body, for a save whose record is named there (an order set
			// applied to a stay, a result reviewed as a lab or an imaging result)
			int dot = name.IndexOf('.');
			if (dot > 0)
				return context.ActionArguments.TryGetValue(name[..dot], out var body) && body != null
					? body.GetType().GetProperty(name[(dot + 1)..], System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)?.GetValue(body)
					: null;
			if (context.ActionArguments.TryGetValue(name, out var v)) return v;
			return context.RouteData.Values.TryGetValue(name, out var r) && long.TryParse(r?.ToString(), out var n) ? n : r;
		}

		public const string RefusedText = "This file is restricted";   // the gate page's own words (HospitalResources)

		private static async Task DenyAsync(ActionExecutingContext context, int? patientId)
		{
			var http = context.HttpContext;
			bool wantsJson = http.Request.Headers["X-Requested-With"] == "XMLHttpRequest" || !HttpMethods.IsGet(http.Request.Method)
				|| (http.Request.Headers.Accept.ToString()?.Contains("application/json") ?? false);
			if (!wantsJson && patientId is int pid && context.Controller is Controllers.HospitalController hc)
			{
				context.Result = await hc.RestrictedGateAsync(pid, http.RequestAborted);   // the break-glass gate; breaking it reloads this screen
				return;
			}
			var T = http.RequestServices.GetService(typeof(Microsoft.Extensions.Localization.IStringLocalizer<HospitalResources>)) as Microsoft.Extensions.Localization.IStringLocalizer;
			context.Result = new ObjectResult(new { ok = false, success = false, code = Refused, message = T?[RefusedText].Value ?? RefusedText })
				{ StatusCode = StatusCodes.Status403Forbidden };
		}
	}
}
