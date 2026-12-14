using System.Text.Json;
using CrossBuy.BL;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// ACCOUNTING PHASE 1 (item 16): fixed assets done right. Revaluation, impairment, transfer and the categories' accounts
	// are `manage` (as disposal is); recording an asset's units for a month is `post`. A refusal that belongs to a field
	// comes back as TempData "FaErr" = "<form>|<field>|<message>" (form: asset | category | revalue | impair | transfer |
	// usage | dispose) and is shown in red under that field, with what was typed (TempData "FaForm"); one with no field is
	// shown at the top of its form.
	public partial class AccountingController
	{
		private async Task FixedAssetRefusedAsync(string form, FaRefusal r, object? typed, MoneyFormat fmt)
		{
			await fmt.LoadAsync();
			// every value is isolated (U+2066 ... U+2069), so a number or a date keeps its own order inside an Arabic sentence
			var args = r.Args.Select(a => (object)("⁦" + (a is decimal d ? d.ToString(fmt.N) : Convert.ToString(a, System.Globalization.CultureInfo.InvariantCulture)) + "⁩")).ToArray();
			TempData["FaErr"] = form + "|" + r.Field + "|" + L[r.Message, args].Value;
			if (typed != null) TempData["FaForm"] = JsonSerializer.Serialize(typed);
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("manage")]
		public async Task<IActionResult> SaveAssetCategory(AssetCategoryForm form, [FromServices] MoneyFormat fmt)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await _assets.SaveCategoryAsync(co, form);
			if (refusal != null) await FixedAssetRefusedAsync("category", refusal, form, fmt);
			else TempData["AccMsg"] = L["The asset category was saved"].Value;
			return RedirectToAction(nameof(AssetCategories));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("manage")]
		public async Task<IActionResult> RevalueAsset(int id, DateTime date, decimal fairValue, string? reason, [FromServices] MoneyFormat fmt)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (refusal, _) = await _assets.RevalueAsync(co, id, date, fairValue, reason, _access.CurrentEmployeeId());
			if (refusal != null) await FixedAssetRefusedAsync("revalue", refusal, new { date = date.ToString("yyyy-MM-dd"), fairValue, reason }, fmt);
			else TempData["AccMsg"] = L["The asset was revalued and the journal entry posted"].Value;
			return RedirectToAction(nameof(FixedAssetDetail), new { id });
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("manage")]
		public async Task<IActionResult> ImpairAsset(int id, DateTime date, decimal recoverable, string? reason, [FromServices] MoneyFormat fmt)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (refusal, _) = await _assets.ImpairAsync(co, id, date, recoverable, reason, _access.CurrentEmployeeId());
			if (refusal != null) await FixedAssetRefusedAsync("impair", refusal, new { date = date.ToString("yyyy-MM-dd"), recoverable, reason }, fmt);
			else TempData["AccMsg"] = L["The impairment was recorded and the journal entry posted"].Value;
			return RedirectToAction(nameof(FixedAssetDetail), new { id });
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("manage")]
		public async Task<IActionResult> TransferAsset(int id, DateTime date, int? toCostCenterId, int? toBranchId, string? reason, [FromServices] MoneyFormat fmt)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (refusal, adj) = await _assets.TransferAsync(co, id, date, toCostCenterId, toBranchId, reason, _access.CurrentEmployeeId());
			if (refusal != null) await FixedAssetRefusedAsync("transfer", refusal, new { date = date.ToString("yyyy-MM-dd"), toCostCenterId, toBranchId, reason }, fmt);
			else TempData["AccMsg"] = adj!.JournalEntryId.HasValue
				? L["The asset was moved and its cost carried to the new cost centre"].Value
				: L["The asset was moved to the new branch"].Value;
			return RedirectToAction(nameof(FixedAssetDetail), new { id });
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> SaveAssetUsage(int id, DateTime month, decimal units, string? note, [FromServices] MoneyFormat fmt)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await _assets.SaveUsageAsync(co, id, month, units, note, _access.CurrentEmployeeId());
			if (refusal != null) await FixedAssetRefusedAsync("usage", refusal, new { month = month.ToString("yyyy-MM"), units, note }, fmt);
			else TempData["AccMsg"] = L["The units for the month were saved"].Value;
			return RedirectToAction(nameof(FixedAssetDetail), new { id });
		}
	}
}
