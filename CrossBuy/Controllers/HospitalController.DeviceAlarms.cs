using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// SQL-140 — device alarms (IHE ACM): the ward's panel on the nursing station (polled; it also sends up the line what
	// nobody acknowledged in time), the nurse's acknowledgement, and every alarm the devices sent. Reading is `read`;
	// acknowledging is `admit` (the ward's nursing work).
	public sealed class HospitalAlarmAckInput { public string? Note { get; set; } }
	public sealed class HospitalAlarmSettingsInput { public bool On { get; set; } }

	public partial class HospitalController
	{
		private HospitalDeviceAlarmService AlarmSvc => ActivatorUtilities.CreateInstance<HospitalDeviceAlarmService>(HttpContext.RequestServices, DevVitalSvc);

		[HttpGet("Wards/Alarms")]
		[HospitalPerm(HospitalActions.Read)]
		public async Task<IActionResult> DeviceAlarms(string? q, string? status, string? priority, int page = 1, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return RedirectToAction("Index", "Home");
			Chrome();
			const int size = 20;
			if (!string.IsNullOrEmpty(status) && !HospitalDeviceAlarmStatus.All.Contains(status)) status = null;
			if (!string.IsNullOrEmpty(priority) && !HospitalAlarmPriority.All.Contains(priority)) priority = null;
			var svc = AlarmSvc;
			await svc.MaintainAsync(ctx, DateTime.UtcNow, DateTime.Now, ct);
			var (rows, total, ready) = await svc.ListAsync(ctx, q, status, priority, page, size, ct);
			ViewBag.Q = q; ViewBag.Status = status; ViewBag.Priority = priority; ViewBag.Page = Math.Max(1, page); ViewBag.Pages = Math.Max(1, (total + size - 1) / size);
			ViewBag.Total = total; ViewBag.Ready = ready;
			var (escOn, escReady) = await svc.SettingsAsync(ctx, ct);
			ViewBag.EscOn = escOn; ViewBag.EscReady = escReady; ViewBag.CanManage = await _access.CanAsync(ctx, HospitalActions.Manage, null, ct);
			return View(rows);
		}

		/// The ward's alarm panel (a fragment the nursing station polls).
		[HttpGet("Wards/Alarms/Ward/{wardId:int}")]
		[HospitalPerm(HospitalActions.Read)]
		[NotAPatientRecord("a ward: its alarm board")]
		public async Task<IActionResult> DeviceAlarmPanel(int wardId, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound();
			var svc = AlarmSvc;
			await svc.MaintainAsync(ctx, DateTime.UtcNow, DateTime.Now, ct);
			ViewBag.CanAdmit = await _access.CanAsync(ctx, HospitalActions.Admit, null, ct);
			ViewBag.WardId = wardId;
			return PartialView("_HospitalDeviceAlarmPanel", await svc.WardAsync(ctx, wardId, DateTime.UtcNow, ct));
		}

		/// SQL-142: whether the background service sends the company's unacknowledged alarms up the line (managers).
		[HttpPost("Wards/Alarms/Settings"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		public async Task<IActionResult> DeviceAlarmSettings([FromBody] HospitalAlarmSettingsInput? input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await AlarmSvc.SaveSettingsAsync(ctx, input?.On ?? true, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		[HttpPost("Wards/Alarms/{id:int}/Acknowledge"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Admit)]
		[HospitalRecord(HospitalRecordKind.DeviceAlarm, "id")]
		public async Task<IActionResult> DeviceAlarmAcknowledge(int id, [FromBody] HospitalAlarmAckInput? input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await AlarmSvc.AcknowledgeAsync(ctx, id, input?.Note, ctx.EmployeeId, DateTime.UtcNow, ct));
		}
	}
}
