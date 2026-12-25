using System.Text.Json;
using CrossBuy.BL;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers
{
	// ACCOUNTING item 17b (stage B): the sales invoice, receipt, purchase invoice and payment screens choose the
	// document's branch. The list holds only this company's branches; a branch of another company (a tampered form)
	// is refused before the service runs, and the refusal is shown in red under the branch field (TempData "BranchErr").
	public partial class AccountingController
	{
		internal const string BranchErrKey = "BranchErr";
		internal const string KeptFormKey = "CbKeptForm";

		// Branch names are inverted: Name = English, NameAr = Arabic (see Branch.cs).
		private async Task<List<(int id, string text)>> BranchPickAsync(int co)
		{
			var rows = await _context.Branches.AsNoTracking().Where(b => b.CompanyID == co)
				.OrderBy(b => b.Name).Select(b => new { b.ID, b.Name, b.NameAr }).ToListAsync();
			return rows.Select(b => (b.ID, DisplayName.Of(b.NameAr, b.Name))).ToList();
		}

		// true = refused; the message waits under the field on the screen the caller redirects to.
		private async Task<bool> BranchRefusedAsync(int co, int? branchId)
		{
			if (await DocumentBranch.RefusalAsync(_context, co, branchId) is not string refusal) return false;
			TempData[BranchErrKey] = L[refusal].Value;
			return true;
		}

		// A REFUSAL KEEPS WHAT WAS TYPED. The four document posts answer a refusal by redirecting back to their screen
		// with AccErr or BranchErr; before this, the screen came back empty. The posted form now goes back with the
		// refusal (TempData CbKeptForm, without the anti-forgery token) and _DocumentBranchField puts it back into the
		// fields: the dialog's fields, the invoice header and the invoice lines. Item names for the lines are read here,
		// from this company's items only, so a line shows its item again.
		[AttributeUsage(AttributeTargets.Method)]
		public sealed class KeepFormOnRefusalAttribute : ActionFilterAttribute
		{
			public override async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
			{
				var done = await next();
				if (done.Result is not RedirectToActionResult || done.Controller is not AccountingController c) return;
				// sg58: a refusal written through FormRefusal keeps the form as well (the four posts moved to it from AccErr)
				if (!c.TempData.ContainsKey("AccErr") && !c.TempData.ContainsKey(BranchErrKey) && !c.TempData.ContainsKey(FormRefusal.ErrKey)) return;
				if (!context.HttpContext.Request.HasFormContentType) return;
				var kept = context.HttpContext.Request.Form
					.Where(f => f.Key != "__RequestVerificationToken")
					.ToDictionary(f => f.Key, f => f.Value.ToString());
				if (kept.TryGetValue("linesJson", out var lj)) kept["__itemNames"] = JsonSerializer.Serialize(await c.KeptItemNamesAsync(lj));
				c.TempData[KeptFormKey] = JsonSerializer.Serialize(kept);
			}
		}

		private async Task<Dictionary<string, string>> KeptItemNamesAsync(string? linesJson)
		{
			var ids = new List<int>();
			try
			{
				using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(linesJson) ? "[]" : linesJson);
				if (doc.RootElement.ValueKind == JsonValueKind.Array)
					foreach (var l in doc.RootElement.EnumerateArray())
						if (l.ValueKind == JsonValueKind.Object && l.TryGetProperty("itemId", out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var id))
							ids.Add(id);
			}
			catch (JsonException) { return new(); }
			ids = ids.Distinct().Take(500).ToList();
			if (ids.Count == 0) return new();
			var co = await CompanyIdAsync();
			if (co == 0) return new();
			var rows = await _context.Items.AsNoTracking().Where(i => i.CompanyID == co && ids.Contains(i.ID))
				.Select(i => new { i.ID, i.Name, i.NameEn }).ToListAsync();
			return rows.ToDictionary(i => i.ID.ToString(), i => DisplayName.Of(i.Name, i.NameEn));
		}
	}
}
