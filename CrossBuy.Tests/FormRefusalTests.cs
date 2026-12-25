using CrossBuy.BL;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Xunit;

namespace CrossBuy.Tests
{
	/// <summary>
	/// sg58: FormRefusal is the one carrier of a form refusal across a redirect (red under its field, never a toast).
	/// These drive it through a real TempDataDictionary over an in-memory provider: no database, no host.
	/// </summary>
	public class FormRefusalTests
	{
		private sealed class MemoryTempData : ITempDataProvider
		{
			private IDictionary<string, object> _kept = new Dictionary<string, object>();
			public IDictionary<string, object> LoadTempData(HttpContext context) => _kept;
			public void SaveTempData(HttpContext context, IDictionary<string, object> values) => _kept = new Dictionary<string, object>(values);
		}

		private static (ITempDataDictionary write, Func<ITempDataDictionary> nextRequest) Pair()
		{
			var provider = new MemoryTempData();
			var ctx = new DefaultHttpContext();
			var first = new TempDataDictionary(ctx, provider);
			return (first, () => { first.Save(); return new TempDataDictionary(ctx, provider); });
		}

		[Fact]
		public void A_field_refusal_comes_back_under_its_field_with_what_was_typed()
		{
			var (td, next) = Pair();
			FormRefusal.Write(td, "revalue", "fairValue", "Enter the fair value: zero or more", new { date = "2026-06-30", fairValue = -5m, reason = "a | b" });
			var r = FormRefusal.From(next());
			Assert.True(r.Is("revalue"));
			Assert.False(r.Is("impair"));
			Assert.Equal("Enter the fair value: zero or more", r.For("revalue", "FAIRVALUE"));   // a field name in any case
			Assert.Null(r.For("revalue", "date"));
			Assert.Null(r.For("impair", "fairValue"));                                          // another form on the page stays clean
			Assert.Null(r.FormLevel("revalue"));
			Assert.Equal("is-invalid", r.Invalid("revalue", "fairValue"));
			Assert.Equal("", r.Invalid("revalue", "reason"));
			Assert.Equal("2026-06-30", r.Typed("revalue", "date"));
			Assert.Equal("-5", r.Typed("revalue", "fairValue"));
			Assert.Equal("a | b", r.Typed("revalue", "reason"));
			Assert.Null(r.Typed("impair", "date"));
		}

		[Fact]
		public void A_form_level_refusal_keeps_a_pipe_in_its_message()
		{
			var (td, next) = Pair();
			FormRefusal.Write(td, "run", "", "Asset FA-1 | FA-2 has no cost centre", null);
			var r = FormRefusal.From(next());
			Assert.Equal("Asset FA-1 | FA-2 has no cost centre", r.FormLevel("run"));
			Assert.Null(r.For("run", ""));
			Assert.Null(r.TypedJson("run"));
		}

		[Fact]
		public void Nothing_refused_reads_as_nothing_and_a_refusal_is_read_once()
		{
			var (td, next) = Pair();
			var empty = FormRefusal.From(td);
			Assert.Null(empty.Form);
			Assert.False(empty.Is("asset"));
			Assert.Null(empty.Typed("asset", "name"));

			FormRefusal.Write(td, "asset", "name", "Asset name is required", new { name = "" });
			var second = next();
			Assert.True(FormRefusal.From(second).Is("asset"));
			second.Save();
			Assert.False(FormRefusal.From(new TempDataDictionary(new DefaultHttpContext(), new MemoryTempData())).Is("asset"));
		}
	}
}
