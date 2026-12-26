using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg105a - Inventory form screens refuse before the form is filled, and records name who made them.
	// Found on the hospital's case eight: a user without Inventory "manage" opened Add item, filled it, confirmed, and was
	// only then sent to another page with a general error - the GET had no guard while its POST had InvPerm("manage").
	// Items and goods receipts also kept CreatedBy NULL: the controller passed null where the services take the user.
	// ==========================================================================================
	public class InventorySg105Tests
	{
		static string Root => TestSourceRoot.Find();
		static string Controllers => string.Join("\n", Directory.EnumerateFiles(Path.Combine(Root, "CrossBuy", "Controllers"), "InventoryController*.cs").OrderBy(f => f).Select(File.ReadAllText));

		sealed record Act(string Name, bool Post, string? Perm);

		static List<Act> Actions()
		{
			var s = Controllers; var list = new List<Act>();
			foreach (Match m in Regex.Matches(s, @"public\s+(?:async\s+)?(?:Task<)?IActionResult>?\s+(\w+)\("))
			{
				int a = new[] { s.LastIndexOf('}', m.Index), s.LastIndexOf(';', m.Index), s.LastIndexOf('{', m.Index) }.Max();
				var attrs = Regex.Replace(s[(a + 1)..m.Index], @"//[^\n]*", "");   // a comment naming InvPerm is not an attribute (WarehouseQuickAdd: ApiPerm)
				var perm = Regex.Match(attrs, @"InvPerm\(""(\w+)""\)");
				list.Add(new Act(m.Groups[1].Value, attrs.Contains("HttpPost"), perm.Success ? perm.Groups[1].Value : null));
			}
			return list;
		}

		// the form screens whose POST has another name: GET -> POST
		public static readonly (string Get, string Post)[] Forms =
		{
			("NewGoodsReceipt", "CreateGoodsReceipt"), ("NewPurchaseOrder", "CreatePurchaseOrder"), ("NewSalesOrder", "CreateSalesOrder"),
			("NewQuotation", "CreateQuotation"), ("NewDelivery", "CreateDelivery"), ("NewTransfer", "CreateTransfer"), ("NewCount", "PostCount"),
			("NewWriteOff", "CreateWriteOff"), ("NewLandedCost", "CreateLandedCost"), ("NewMovement", "PostMovement"), ("NewAssembly", "PostAssembly"),
			("PriceListEditor", "SavePriceList"), ("PromotionEditor", "SavePromotion"), ("BulkPriceChange", "BulkExecute"), ("CapitalizeAsset", "DoCapitalizeAsset"),
			("OpeningBalances", "OpFinalize"), ("ReorderSettings", "SaveReorderSettings"), ("Settings", "SaveSettings"),
			("AutoReplenish", "SaveAutoReplenish"),
		};

		[Fact]
		public void A_form_screen_asks_for_the_permission_its_save_asks_for()
		{
			var acts = Actions(); var bad = new List<string>();
			string? PostPerm(string n) => acts.Where(a => a.Name == n && a.Post).Select(a => a.Perm).FirstOrDefault();
			string? GetPerm(string n) => acts.Where(a => a.Name == n && !a.Post).Select(a => a.Perm ?? "-").FirstOrDefault();
			// same-name pairs (Create/Edit item and category, store settings): every guarded POST's GET twin
			foreach (var n in acts.Where(a => a.Post && a.Perm != null).Select(a => a.Name).Distinct())
				if (GetPerm(n) is string g && g != PostPerm(n)) bad.Add($"{n}: GET {g}, POST {PostPerm(n)}");
			foreach (var (get, post) in Forms)
			{
				Assert.True(PostPerm(post) != null, post + " lost its guard");
				if (GetPerm(get) != PostPerm(post)) bad.Add($"{get}: GET {GetPerm(get) ?? "missing"}, {post} {PostPerm(post)}");
			}
			Assert.Empty(bad);
			foreach (var n in new[] { "CreateItem", "EditItem", "CreateCategory", "EditCategory" }) Assert.Equal("manage", GetPerm(n));
		}

		[Fact]
		public void A_record_made_on_an_inventory_screen_names_the_signed_in_user()
		{
			var s = File.ReadAllText(Path.Combine(Root, "CrossBuy", "Controllers", "InventoryController.cs"));
			Assert.Contains("private string? SignedInUserId => User.FindFirstValue(ClaimTypes.NameIdentifier);", s);
			// every call whose last parameter is the acting user: never null from a screen
			var methods = new[] { "CreateCategoryAsync", "UpdateCategoryAsync", "CreateItemAsync", "UpdateItemAsync", "CreatePurchaseOrderAsync", "CreateReceiptAsync",
				"CreateWarehouseAsync", "UpdateWarehouseAsync", "InitializeBinStockFromDefaultsAsync", "SetBinCountAsync", "RelocateBinAsync", "AssembleAsync",
				"ConvertToInvoiceAsync", "ConvertQuotationToOrderAsync", "CreateDeliveryAsync", "TransferAsync", "PostCountAsync", "WriteOffAsync", "PostLandedCostAsync" };
			var nulls = Regex.Matches(s, @"await _(?:items|proc|sell|stock|warehouses)\.(" + string.Join("|", methods) + @")\([^;]*?,\s*null\s*\);").Select(m => m.Groups[1].Value).ToList();
			Assert.Empty(nulls);
			Assert.Contains("CreateItemAsync(co, input, SignedInUserId)", s);
			Assert.Contains("lines, SignedInUserId, currencyId, exchangeRate)", s);   // the goods receipt
			// and the services write it where the record keeps it
			var items = File.ReadAllText(Path.Combine(Root, "CrossBuy", "BL", "ItemService.cs"));
			Assert.Contains("CreatedBy = userId", items);
			var proc = File.ReadAllText(Path.Combine(Root, "CrossBuy", "BL", "ProcurementService.cs"));
			Assert.Matches(@"new GoodsReceipt \{[^}]*CreatedBy = userId", proc);
		}

		// ---------------- sg105b: a reading screen shows an action only to someone its action lets through ----------------

		[Fact]
		public void The_gate_reads_the_permission_from_the_action_itself()
		{
			Assert.Equal("manage", CrossBuy.Models.InvActionGate.PermOf("CreateItem"));   // GET and POST agree (sg105a)
			Assert.Equal("purchase", CrossBuy.Models.InvActionGate.PermOf("GeneratePO"));
			Assert.Equal("doc", CrossBuy.Models.InvActionGate.PermOf("SetQuoteStatus"));
			Assert.Throws<ArgumentException>(() => CrossBuy.Models.InvActionGate.PermOf("CreateItm"));   // a typo in a view fails loudly
			var acts = Actions();
			foreach (var n in acts.Where(a => a.Perm != null).Select(a => a.Name).Distinct())
				Assert.Equal(acts.Where(a => a.Name == n && a.Perm != null).Select(a => a.Perm).First(), CrossBuy.Models.InvActionGate.PermOf(n));
		}

		public static readonly string[] ReadingScreens = { "Items", "Categories", "Units", "RiskInsights", "PlanDetails", "QuotationDetails", "RackBalances",
			"WarehouseSections", "Routing", "WorkCenters", "Planning", "SuggestedPurchasing", "ProductionPlanning", "IntegrityReconciliation", "ItemLocations" };

		[Fact]
		public void Every_guarded_action_a_reading_screen_offers_is_gated_by_the_same_check()
		{
			var guarded = Actions().Where(a => a.Perm != null && a.Perm != "read").Select(a => a.Name).ToHashSet();   // a reader of the screen already has "read"
			var bad = new List<string>();
			foreach (var v in ReadingScreens)
			{
				var s = File.ReadAllText(Path.Combine(Root, "CrossBuy", "Views", "Inventory", v + ".cshtml"));
				var offered = Regex.Matches(s, @"asp-action=""(\w+)""|Url\.Action\(""(\w+)"",\s*""Inventory""").Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)
					.Where(guarded.Contains).Distinct();
				var gates = Regex.Matches(s, @"var (\w+) = await CrossBuy\.Models\.InvActionGate\.CanAsync\(Context, ""(\w+)""\)").ToDictionary(m => m.Groups[2].Value, m => m.Groups[1].Value);
				foreach (var a in offered)
				{
					if (!gates.TryGetValue(a, out var flag)) { bad.Add(v + ": " + a + " has no gate"); continue; }
					if (!Regex.IsMatch(s, @"@if \(" + flag + @"\b|\(" + flag + @" \?")) bad.Add(v + ": " + a + " gate " + flag + " is never used");
				}
			}
			Assert.Empty(bad);
			// Planning's script finds its button only when the user may raise an order
			Assert.Contains("if(genPo) genPo.addEventListener(", File.ReadAllText(Path.Combine(Root, "CrossBuy", "Views", "Inventory", "Planning.cshtml")));
		}
	}
}
