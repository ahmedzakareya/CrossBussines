using System.Text.Json;
using System.Text.RegularExpressions;
using CrossBuy.BL;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// SQL-206 (owner 2026-12-30) — the till is counted blind and closed by a manager, in the restaurant and the hypermarket.
	//
	// What must never happen: a till telling anyone what the drawer should hold, directly or as "sales less cards"; the count
	// box filled in for the cashier; a cashier's count posting or closing anything; a manager closing their own shift, a till
	// nobody counted, or a difference with no reason; a figure typed at the close standing in for the cashier's count.
	// ==========================================================================================
	public class PosShiftBlindCountTests
	{
		private static string Src(params string[] f)
		{
			for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent) { var p = Path.Combine(new[] { d.FullName, "CrossBuy" }.Concat(f).ToArray()); if (File.Exists(p)) return File.ReadAllText(p).Replace("\r\n", "\n"); }
			throw new FileNotFoundException(f[^1]);
		}
		private static string Service => Src("BL", "PosSetupService.cs");
		private static string Body(string src, string from) { int a = src.IndexOf(from, StringComparison.Ordinal); Assert.True(a >= 0, from); int b = src.IndexOf("\n\t\t}\n", a, StringComparison.Ordinal); return src[a..(b < 0 ? src.Length : b)]; }

		[Fact]
		public void The_cashiers_answer_carries_nothing_the_drawer_can_be_worked_out_from()
		{
			var z = new ZReportDto
			{
				ShiftId = 7, Status = "Counted", OrderCount = 12, SubTotal = 811.111m, ServiceAmount = 822.222m, TaxTotal = 833.333m, GrandTotal = 844.444m, TipsTotal = 855.555m, ReturnsTotal = 866.666m,
				OpeningFloat = 50m, ExpectedCash = 877.777m, CashVariance = -888.888m, ClosingFloat = 40m, CashMovedIn = 899.999m, CashMovedOut = 801.801m,
				Payments = new() { new ZPayLine { Method = "Cash", Amount = 812.812m, Count = 9 }, new ZPayLine { Method = "KNet", Amount = 31.5m, Count = 3 } },
			}.ForCashier();
			string json = JsonSerializer.Serialize(z);
			Assert.DoesNotMatch(@"8\d\d\.", json);
			Assert.True(z.AmountsHidden);
			Assert.Null(z.CashVariance);
			Assert.Equal((12, 40m, 9, 31.5m), (z.OrderCount, z.ClosingFloat, z.Payments[0].Count, z.Payments[1].Amount));   // what the cashier may know stays
		}

		[Fact]
		public void Every_answer_and_page_of_a_till_is_the_cashiers_answer()
		{
			string pos = Src("Controllers", "PosAppController.cs"), hyper = Src("Controllers", "HyperPosController.cs");
			Assert.Equal(2, Regex.Matches(pos, "GetShiftZReportAsync").Count);
			Assert.Equal(2, Regex.Matches(pos, @"report = z\??\.ForCashier\(\)").Count);
			Assert.Single(Regex.Matches(hyper, "GetShiftZReportAsync"));
			Assert.Contains("GetShiftZReportAsync(PosCompanyId, c.TerminalId.Value, sid))?.ForCashier();", hyper);
			foreach (var src in new[] { pos, hyper }) { Assert.DoesNotContain("ExpectedCashAsync", src); Assert.DoesNotContain("_pos.CloseShiftAsync", src); Assert.DoesNotContain("ReviewShiftAsync", src); Assert.Contains("_pos.CountShiftAsync(", src); }
			foreach (var view in new[] { Src("Views", "PosApp", "Terminal.cshtml"), Src("Views", "Hyper", "PosLane.cshtml"), Src("wwwroot", "Backend-assets", "js", "pos-terminal.js") })
				foreach (var word in new[] { "ExpectedCash", "expectedCash", "CashVariance", "cashVariance", "zExpected", "Expected cash", "z.GrandTotal", "z.grandTotal" }) Assert.DoesNotContain(word, view);
		}

		[Fact]
		public void The_count_box_is_empty_and_a_count_is_asked_for()
		{
			string lane = Src("Views", "Hyper", "PosLane.cshtml"), js = Src("wwwroot", "Backend-assets", "js", "pos-terminal.js");
			var box = Regex.Match(lane, "<input[^>]*name=\"closingFloat\"[^>]*>").Value;
			Assert.Contains(" required ", box);
			Assert.DoesNotContain("value=", box);
			Assert.Contains("ci.value = open || z.closingFloat == null ? '' : z.closingFloat;", js);
			Assert.Contains("var counted = zCountedValue(); if (counted == null) return;", js);
			Assert.Contains("closingFloat ?? -1m", Src("Controllers", "HyperPosController.cs"));   // nothing sent is refused, not zero
		}

		[Fact]
		public void The_count_posts_nothing_and_a_manager_closes_at_the_cashiers_figure()
		{
			string count = Body(Service, "public async Task<(bool ok, string? error)> CountShiftAsync("), review = Body(Service, "public async Task<(bool ok, string? error)> ReviewShiftAsync("), close = Body(Service, "public async Task<(bool ok, string? error)> CloseShiftAsync("), sync = Body(Service, "SyncShiftCloseAsync(int companyId, int terminalId, int shiftId, decimal closingFloat, int? closedByEmployeeId, DateTime date, string? userId)\n");
			Assert.DoesNotContain("_journals", count);
			Assert.DoesNotContain("ExpectedCash", count);
			Assert.Contains("s.Status = \"Counted\"", count);
			Assert.Contains("if (s.Status != \"Open\")", count);
			Assert.Contains("if (atTill) s.OpenedByEmployeeId ??= employeeId;", count);   // a nameless shift belongs to who counts it at the till
			foreach (var f in new[] { "PosAppController.cs", "HyperPosController.cs" }) Assert.Contains("c.EmployeeId, atTill: true)", Src("Controllers", f));
			Assert.Contains("crossbuy-confirm.js", Src("Views", "Hyper", "PosLane.cshtml"));
			Assert.Contains("CountShiftAsync(", sync);
			Assert.DoesNotContain("CloseShiftAsync(companyId", sync);
			Assert.Contains("managerEmployeeId == s.OpenedByEmployeeId ?", review);
			Assert.Contains("s.Status != \"Counted\" ?", review);
			Assert.Contains("if (gap != 0m && reason == null)", review);
			Assert.True(review.IndexOf("ExecuteUpdateAsync", StringComparison.Ordinal) < review.IndexOf("ShiftOfCompanyAsync", StringComparison.Ordinal));   // the row is held before it is read
			Assert.Contains("if (s.Status == \"Counted\") closingFloat = s.ClosingFloat ?? 0m;", close);
		}

		[Fact]
		public void The_back_office_shows_amounts_to_a_manager_who_did_not_work_the_shift()
		{
			string h = Src("Controllers", "HyperController.cs"), rows = Body(Service, "public async Task<List<PosShiftReviewRow>> ShiftsToReviewAsync(");
			Assert.Contains("canManage && me != null && me != openedBy ? z : z?.ForCashier()", h);
			Assert.Contains("ExpectedCash = canManage && me != null && me != sh.OpenedByEmployeeId ?", h);
			Assert.Contains("me != shift.OpenedByEmployeeId && await CanManagePosAsync(bid) ?", h);
			Assert.Equal(2, Regex.Matches(h, @"_pos\.ExpectedCashAsync\(").Count);
			Assert.True(rows.IndexOf("if (!row.Mine)", StringComparison.Ordinal) < rows.IndexOf("ExpectedCashAsync(", StringComparison.Ordinal));
			Assert.Contains("viewerEmployeeId == null || viewerEmployeeId == s.OpenedByEmployeeId", rows);
			string card = Src("Views", "Shared", "_PosShiftReview.cshtml");
			Assert.True(card.IndexOf("@if (r.Mine)", StringComparison.Ordinal) < card.IndexOf("r.Expected", StringComparison.Ordinal));
			Assert.DoesNotContain("name=\"closingFloat\"", card);
			Assert.DoesNotContain("ExpectedCashAsync", Src("Controllers", "PosController.cs"));   // no close at "whatever was expected"
		}

		[Fact]
		public void Money_is_written_in_the_tills_decimals()
		{
			Assert.Equal("1,234.500", new PosShiftReviewRow { Decimals = 3 }.Money(1234.5m));
			Assert.Equal("7.00", new PosShiftReviewRow { Decimals = 2 }.Money(7m));
		}
	}
}
