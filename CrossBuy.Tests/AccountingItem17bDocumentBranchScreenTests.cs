using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests
{
	// Item 17b stage B: the four back-office screens choose the document's branch. DB-free: the controller actions,
	// the shared field and the resources are read from the source. The services' own refusal and storage are proven
	// on local DB2 by SqlServer.AccountingItem17bDocumentBranchLocalDbTests.
	public class AccountingItem17bDocumentBranchScreenTests
	{
		// action, the service call it makes, and the argument tail that must end in branchId
		public static TheoryData<string, string> Posts => new()
		{
			{ "CreateSalesInvoice", "_ar.CreateSalesInvoiceAsync(" },
			{ "UpdateSalesInvoice", "_ar.EditSalesInvoiceAsync(" },
			{ "CreateReceipt", "_ar.CreateReceiptAsync(" },
			{ "CreatePurchaseInvoice", "_ap.CreatePurchaseInvoiceAsync(" },
			{ "UpdatePurchaseInvoice", "_ap.EditPurchaseInvoiceAsync(" },
			{ "CreatePayment", "_ap.CreatePaymentAsync(" },
		};

		[Theory, MemberData(nameof(Posts))]
		public void Each_post_refuses_a_foreign_branch_before_the_service_and_passes_the_branch(string action, string call)
		{
			var body = Action(action);
			Assert.Matches(@"int\? branchId = null\)", Signature(action));
			var guard = body.IndexOf("await BranchRefusedAsync(co, branchId)", StringComparison.Ordinal);
			var svc = body.IndexOf(call, StringComparison.Ordinal);
			Assert.True(guard >= 0, action + ": no branch guard");
			Assert.True(svc > guard, action + ": the guard must run before the service");
			var args = body.Substring(svc, body.IndexOf(';', svc) - svc);
			Assert.EndsWith("branchId)", args.TrimEnd());
		}

		[Theory, MemberData(nameof(Posts))]
		public void Each_post_sends_back_what_was_typed_when_it_refuses(string action, string _)
		{
			var src = Src("Controllers", "AccountingController.cs");
			Assert.Contains("\t\t[KeepFormOnRefusal]\n\t\tpublic async Task<IActionResult> " + action + "(", src.Replace("\r\n", "\n"));
		}

		[Fact]
		public void The_kept_form_is_written_only_on_a_refusal_without_the_token_and_with_this_companys_item_names()
		{
			var src = Src("Controllers", "AccountingController.DocumentBranch.cs");
			Assert.Contains("done.Result is not RedirectToActionResult", src);
			Assert.Contains("!c.TempData.ContainsKey(\"AccErr\") && !c.TempData.ContainsKey(BranchErrKey)", src);
			Assert.Contains(".Where(f => f.Key != \"__RequestVerificationToken\")", src);
			Assert.Contains("i.CompanyID == co && ids.Contains(i.ID)", src);
		}

		[Fact]
		public void The_screens_put_the_kept_form_back()
		{
			var v = Src("Views", "Accounting", "_DocumentBranchField.cshtml");
			Assert.Contains("var keptForm = TempData[\"CbKeptForm\"] as string;", v);
			Assert.Contains("@if (branchErr != null || keptForm != null)", v);
			Assert.Contains("window.cbRefillLines(JSON.parse(kept.linesJson)", v);
			Assert.Contains("if (name === 'branchId' && err) return;", v);
			Assert.Contains("window.cbRefillLines=function(lines,names)", Src("Views", "Accounting", "NewSalesInvoice.cshtml"));
			Assert.Contains("window.cbRefillLines=function(lines,names)", Src("Views", "Accounting", "NewPurchaseInvoice.cshtml"));
		}

		[Theory]
		[InlineData("NewSalesInvoice")] [InlineData("EditSalesInvoice")] [InlineData("Receipts")]
		[InlineData("NewPurchaseInvoice")] [InlineData("EditPurchaseInvoice")] [InlineData("Payments")]
		public void Each_screen_lists_only_this_companys_branches(string action)
			=> Assert.Contains("ViewBag.Branches = await BranchPickAsync(co);", Action(action));

		[Fact]
		public void The_branch_list_and_the_guard_are_scoped_to_the_company()
		{
			var src = Src("Controllers", "AccountingController.DocumentBranch.cs");
			Assert.Contains(".Where(b => b.CompanyID == co)", src);
			Assert.Contains("DocumentBranch.RefusalAsync(_context, co, branchId)", src);
			Assert.Contains("TempData[BranchErrKey] = L[refusal].Value", src);
		}

		[Theory]
		[InlineData("NewSalesInvoice.cshtml", "((int?)edit?.BranchId, \"col-md-3\", true)")]
		[InlineData("NewPurchaseInvoice.cshtml", "((int?)edit?.BranchId, \"col-md-3\", true)")]
		[InlineData("Receipts.cshtml", "((int?)null, \"col-md-6\", false)")]
		[InlineData("Payments.cshtml", "((int?)null, \"col-md-6\", false)")]
		public void Each_view_carries_the_shared_branch_field(string view, string args)
			=> Assert.Contains("@await Html.PartialAsync(\"_DocumentBranchField\", " + args + ")", Src("Views", "Accounting", view));

		[Fact]
		public void The_field_says_its_refusal_under_itself_in_red()
		{
			var v = Src("Views", "Accounting", "_DocumentBranchField.cshtml");
			Assert.Contains("name=\"branchId\"", v);
			Assert.Contains("<option value=\"\">@SR[\"No branch\"]</option>", v);
			Assert.Contains("invalid-feedback d-block", v);
			Assert.Contains("is-invalid", v);
			Assert.DoesNotContain("confirm(", v);
			Assert.DoesNotContain("text-info", v);
			// the app compiles views at run time in their own assembly: an internal controller member is invisible there (500)
			Assert.DoesNotContain("AccountingController.", v.Replace("= AccountingController.BranchErrKey", ""));
			// Razor keeps a data-* attribute whose value is null, and the theme turns every select into select2: an
			// empty placeholder showed as a blank field in the dialogs
			Assert.Contains("data-placeholder=\"@SR[\"No branch\"].Value\"", v);
		}

		[Fact]
		public void Labels_exist_in_three_languages()
		{
			foreach (var lang in new[] { "ar", "en", "fr" })
			{
				var resx = Src("Resources", $"SharedResources.{lang}.resx");
				foreach (var k in new[] { "Branch", "No branch", "Choose a branch of this company" })
					Assert.Contains($"<data name=\"{k}\"", resx);
			}
			Assert.Contains("اختر فرعًا تابعًا لهذه الشركة", Src("Resources", "SharedResources.ar.resx"));
		}

		// The totals card under every document grid shows as many decimals as the grid's own total (#tot): a 3-decimal
		// currency read 3.045 as 3.05 while the grid said 3.045. Display only; the server computes what is posted.
		[Fact]
		public void The_totals_card_keeps_the_decimals_of_the_grid_total()
		{
			var qa = Src("Views", "Shared", "_QuickAdd.cshtml");
			Assert.Contains("function fmtMoney(n,dp)", qa);
			Assert.Contains("var dp=fr.length>1?fr[1].replace(/[^0-9]/g,'').length:2;", qa);
			foreach (var cell in new[] { "fm(sub)", "fm(tax)", "fm(sub+tax)", "fm(total)" }) Assert.Contains(cell, qa);
		}

		private static string Signature(string action)
		{
			var src = Src("Controllers", "AccountingController.cs");
			var m = Regex.Match(src, @"public async Task<IActionResult> " + action + @"\((?<p>[^{]*?)\)\s*\{", RegexOptions.Singleline);
			Assert.True(m.Success, action);
			return m.Value;
		}

		private static string Action(string action)
		{
			var src = Src("Controllers", "AccountingController.cs");
			var start = src.IndexOf("public async Task<IActionResult> " + action + "(", StringComparison.Ordinal);
			Assert.True(start >= 0, action);
			var next = src.IndexOf("public async Task<IActionResult> ", start + 10, StringComparison.Ordinal);
			return src.Substring(start, (next < 0 ? src.Length : next) - start);
		}

		private static string Src(params string[] parts) => File.ReadAllText(Path.Combine(new[] { Root(), "CrossBuy" }.Concat(parts).ToArray()));
		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !Directory.Exists(Path.Combine(d.FullName, "CrossBuy", "deploy"))) d = d.Parent;
			return d!.FullName;
		}
	}
}
