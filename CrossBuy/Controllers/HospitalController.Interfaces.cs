using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// HOSPITAL H215 — the administrator's side of the interface channel: the machines allowed to talk to the hospital,
	// a new one (its key shown once), a new key, and switching one off. All `manage`.
	public partial class HospitalController
	{
		private HospitalInterfaceService? _ifSvc;
		private HospitalInterfaceService IfSvc => _ifSvc ??= ActivatorUtilities.CreateInstance<HospitalInterfaceService>(HttpContext.RequestServices);

		[HttpGet("Interfaces")]
		[HospitalPerm(HospitalActions.Manage)]
		public async Task<IActionResult> Interfaces(string? q, int page = 1, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return RedirectToAction("Index", "Home");
			Chrome();
			const int size = 20;
			var (rows, total, ready) = await IfSvc.ListAsync(ctx, q, page, size, ct);
			ViewBag.Q = q; ViewBag.Page = Math.Max(1, page); ViewBag.Pages = Math.Max(1, (total + size - 1) / size); ViewBag.Total = total; ViewBag.Ready = ready;
			ViewBag.Base = $"{Request.Scheme}://{Request.Host}{Url.Content("~/api/hospital/interfaces/")}";
			ViewBag.Moh = await MohSvc.SettingsAsync(ctx, ct);   // H229
			ViewBag.PumpGateways = await PumpSvc.GatewaysAsync(ctx, ct);   // SQL-141
			ViewBag.Outbox = await IfSvc.OutboxCountsAsync(ctx, ct);   // p123 B2: orders waiting for an analyser, and those given up
			ViewBag.AnalyserDevices = (await DeviceSvc.DevicesAsync(ctx, ct)).ToList();   // p123 B2: the analysers with codes
			// p138: each listening port: open or not (and why), the last message and what the device was told
			ViewBag.Listeners = await HospitalListenerHealth.ReadAsync(_db, Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetService<Microsoft.Extensions.Configuration.IConfiguration>(HttpContext.RequestServices), ctx.CompanyId, DateTime.UtcNow, ct);
			return View(rows);
		}

		// H229: the Ministry of Health gateway's address and key, kept here by the administrator instead of in server settings.
		private HospitalMohGatewayService MohSvc => ActivatorUtilities.CreateInstance<HospitalMohGatewayService>(HttpContext.RequestServices);

		[HttpPost("Interfaces/Moh"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		public async Task<IActionResult> InterfaceMohSave([FromBody] HospitalMohSettingsInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await MohSvc.SaveSettingsAsync(ctx, input, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		[HttpPost("Interfaces"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		public async Task<IActionResult> InterfaceCreate([FromBody] HospitalInterfaceInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			var (r, key) = await IfSvc.CreateAsync(ctx, input, ctx.EmployeeId, DateTime.UtcNow, ct);
			return r.Ok ? Json(new { ok = true, id = r.Id, key }) : Result(r);
		}

		[HttpPost("Interfaces/{id:int}/Rotate"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		[NotAPatientRecord("a device interface")]
		public async Task<IActionResult> InterfaceRotate(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			var (r, key) = await IfSvc.RotateAsync(ctx, id, ct);
			return r.Ok ? Json(new { ok = true, id = r.Id, key }) : Result(r);
		}

		// Device linking: a device's message pasted on the interface screen and read line by line, the way the import would
		// read it. Nothing is saved, so no confirmation: the clinic checks a device's first real export in seconds.
		[HttpPost("Interfaces/{id:int}/Test"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		[NotAPatientRecord("a device interface")]
		public async Task<IActionResult> InterfaceTest(int id, [FromBody] HospitalHl7TestInput? input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			bool ar = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			var t = await ActivatorUtilities.CreateInstance<HospitalHl7TesterService>(HttpContext.RequestServices).TestAsync(ctx, id, input?.Raw, ar, ct);
			if (t == null) return NotFound(new { ok = false, code = "not_found" });
			if (t.Refusal != null) return Json(new { ok = false, error = _t[t.Refusal].Value });
			return Json(new
			{
				ok = true, device = t.Device, messageId = t.MessageId, orderNo = t.OrderNo, read = t.Read, notRead = t.NotRead,
				order = t.OrderRefusal == null ? string.Format(_t["The message names {0}: it would be filed there"].Value, "\u2066" + (t.OrderNo ?? "") + "\u2069") : Said(t.OrderRefusal),
				orderOk = t.OrderRefusal == null,
				lines = t.Lines.Select(l => new
				{
					no = l.No, code = l.Code, text = l.Text, value = l.Value, units = l.Units, status = l.Status,
					field = l.Field == null ? null : l.FieldName != null ? l.FieldName + " · " + l.Field : _t["obx:" + l.Field].Value,
					problem = l.Problem == null ? null : _t[l.Problem].Value
				})
			});
		}

		// a refusal kept as its key and values (HospitalDeviceVitalRules.Pack), said in the reader's language
		private string Said(string packed) { var (k, a) = HospitalDeviceVitalRules.Unpack(packed); return a.Length == 0 ? _t[k].Value : string.Format(_t[k].Value, a.Select(x => (object)("\u2066" + x + "\u2069")).ToArray()); }   // each value kept left-to-right inside Arabic

		// SQL-120: the hours after which a silent results interface is flagged on this screen (0 switches it off).
		[HttpPost("Interfaces/{id:int}/Quiet"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		[NotAPatientRecord("a device interface")]
		public async Task<IActionResult> InterfaceQuiet(int id, [FromBody] HospitalInterfaceQuietInput? input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await IfSvc.SetQuietAsync(ctx, id, input?.Hours, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		// p122 B2: the patient's name to an analyser asking for its orders, sent or not
		[HttpPost("Interfaces/{id:int}/PatientName"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		[NotAPatientRecord("a device interface")]
		public async Task<IActionResult> InterfacePatientName(int id, [FromBody] HospitalInterfaceNameInput? input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await IfSvc.SetSendsNameAsync(ctx, id, input?.Sends == true, ct));
		}

		// p124g: the interface's display name only (its code, kind and key are never changed here)
		[HttpPost("Interfaces/{id:int}/Rename"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		[NotAPatientRecord("a device interface")]
		public async Task<IActionResult> InterfaceRename(int id, [FromBody] HospitalInterfaceRenameInput? input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await IfSvc.RenameAsync(ctx, id, input?.Name, HttpContext.Connection.RemoteIpAddress?.ToString(), ct));
		}

		// p123 B2 (SQL-173): whether, and at which step, the analyser is sent each order unasked, and with whose codes
		[HttpPost("Interfaces/{id:int}/SendsOrders"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		[NotAPatientRecord("a device interface")]
		public async Task<IActionResult> InterfaceSendsOrders(int id, [FromBody] HospitalInterfaceOrdersInput? input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await IfSvc.SetSendsOrdersAsync(ctx, id, input?.Step, input?.Device, ct));
		}

		[HttpPost("Interfaces/{id:int}/Toggle"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		[NotAPatientRecord("a device interface")]
		public async Task<IActionResult> InterfaceToggle(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await IfSvc.ToggleAsync(ctx, id, ct));
		}
	}
}
