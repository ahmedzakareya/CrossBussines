using System.Reflection;
using System.Runtime.CompilerServices;
using CrossBuy.BL;
using Microsoft.Extensions.Localization;
using Xunit;

namespace CrossBuy.Tests
{
	// sg60 — PayableService says its refusals that carry a value in the reader's language. Pure: the service is made with
	// no constructor and no database; only its private Say and its source are read.
	public class PayableRefusalLocalizerTests
	{
		private sealed class Upper : IStringLocalizer<CrossBuy.SharedResources>
		{
			public LocalizedString this[string name] => new(name, "«" + name + "»");
			public LocalizedString this[string name, params object[] arguments] => new(name, "«" + string.Format(name, arguments) + "»");
			public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) => Array.Empty<LocalizedString>();
		}

		private static string Say(object svc, string key, params object?[] args) =>
			(string)typeof(PayableService).GetMethod("Say", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(svc, new object[] { key, args })!;

		[Fact]
		public void Without_a_localizer_the_refusal_reads_as_it_always_did()
		{
			var svc = RuntimeHelpers.GetUninitializedObject(typeof(PayableService));
			Assert.Equal("Goods receipt (GRN-7) is already invoiced — it cannot be invoiced twice",
				Say(svc, "Goods receipt ({0}) is already invoiced — it cannot be invoiced twice", "GRN-7"));
			Assert.Equal("a line on this invoice", Say(svc, "a line on this invoice"));
		}

		[Fact]
		public void With_a_localizer_the_refusal_goes_through_it_with_its_values()
		{
			var svc = RuntimeHelpers.GetUninitializedObject(typeof(PayableService));
			typeof(PayableService).GetField("_l", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(svc, new Upper());
			Assert.Equal("«Goods receipt (999999) not found»", Say(svc, "Goods receipt ({0}) not found", 999999));
			Assert.Equal("«item (ITM-1) in category (CAT)»", Say(svc, "item ({0}) in category ({1})", "ITM-1", "CAT"));
		}

		[Fact]
		public void The_constructor_takes_the_localizer_last_and_optional()
		{
			var p = typeof(PayableService).GetConstructors().Single().GetParameters().Last();
			Assert.Equal(typeof(IStringLocalizer<CrossBuy.SharedResources>), p.ParameterType);
			Assert.True(p.IsOptional);
		}

		[Fact]
		public void No_refusal_in_the_file_is_an_interpolated_english_sentence()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			var src = File.ReadAllText(Path.Combine(d!.FullName, "CrossBuy", "BL", "PayableService.cs"));
			Assert.DoesNotContain("return (false, $\"", src);
			Assert.Contains("private string Say(string key, params object?[] args)", src);
		}
	}
}
