using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests
{
	// sg66 — the service (company, branch), file manager and chat settings screens say a refusal, or a send that failed, in
	// red on the page (under its field, under the button, or in the dialog it came from), never in a toast - error or
	// warning - nor a native alert(). The allow-list is EMPTY. And every module shell loads the one helper that draws it.
	public class ServiceFmChatNoErrorToastTests
	{
		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return d!.FullName;
		}

		[Theory]
		[InlineData("Service")]
		[InlineData("FileManager")]
		[InlineData("Chat")]
		public void No_screen_raises_a_refusal_toast(string folder)
		{
			var hits = new List<string>();
			foreach (var f in Directory.EnumerateFiles(Path.Combine(Root(), "CrossBuy", "Views", folder), "*.cshtml", SearchOption.AllDirectories))
			{
				var n = Regex.Matches(File.ReadAllText(f), @"CB\.toast\.(error|warning)|toastr\.(error|warning)|(?<![\w.])alert\(|window\.alert\(").Count;
				if (n > 0) hits.Add($"{folder}/{Path.GetFileName(f)}: {n}");
			}
			Assert.True(hits.Count == 0, "A screen raises a refusal toast or a native alert; say it in red on the page instead:\n" + string.Join("\n", hits));
		}

		[Theory]
		[InlineData("_LayoutBackend.cshtml")]
		[InlineData("_LayoutInventory.cshtml")]
		[InlineData("_LayoutHospital.cshtml")]
		[InlineData("_LayoutAccounting.cshtml")]
		[InlineData("_LayoutManufacturing.cshtml")]
		[InlineData("_LayoutPeople.cshtml")]
		public void Every_module_shell_loads_the_one_field_error_helper_before_the_screens_scripts(string shell)
		{
			var layout = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Views", "Shared", shell));
			var helper = layout.IndexOf("~/Backend-assets/js/crossbuy-field-errors.js", StringComparison.Ordinal);
			var scripts = layout.IndexOf("RenderSectionAsync(\"Scripts\"", StringComparison.Ordinal);
			Assert.True(helper > 0, shell + " does not load crossbuy-field-errors.js");
			Assert.True(scripts > helper, shell + ": the helper must load before the screens' own scripts");
			Assert.Single(Regex.Matches(layout, Regex.Escape("crossbuy-field-errors.js")));
		}

		[Fact]
		public void A_refused_upload_keeps_its_dialog_open()
		{
			var v = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Views", "FileManager", "Index.cshtml"));
			Assert.Contains("if(r&&r.ok){ previewModal.hide(); pendingFiles=null;", v);
			Assert.Contains("Swal.showValidationMessage('@Localizer[\"Name is required\"]'); return false;", v);
		}
	}
}
