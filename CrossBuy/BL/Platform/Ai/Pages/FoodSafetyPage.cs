using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// THE KITCHEN'S FOOD-SAFETY ASSISTANT — the screen read aloud.
	//
	// The food-safety board shows seven checks and their state today. A chef standing at the pass has
	// one question — "what still has to be done, and did anything fail?" — and the honest lead is the
	// DUE count, not the done one: an inspector writes up the fridge that was never logged, not the one
	// logged at 3°C. "Nothing failed" is the most misleading sentence of all when half the checks were
	// never taken, so the report says DUE first and names each unlogged check by its own word.
	//
	// It reads only this screen's own table (FoodSafetyLogs). It never reads stock, a price or a person.
	// =================================================================================================
	public sealed class FoodSafetyPage : IPageAi
	{
		public const string PageKey = "foodsafety.logs";

		private readonly IFoodSafetyService _food;
		public FoodSafetyPage(IFoodSafetyService food) => _food = food;

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopePos;
		/// Reading the board needs the POS "view" action — the same a POS screen needs to be looked at.
		public string Action => "view";
		public AskText Title => AskText.Of("سلامة الغذاء", "Food safety");
		// DECLARED, NOT COPIED: the path and the URL are read from the menu and the routing
		// table, so a screen that moves takes its own answer with it. See ScreenDirectory.
		private static readonly Screen Me = Screen.At("FoodSafety", "Index");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		// Its OWN subject, not the borrowed StockExpiry it once used: a real "what is expiring in the
		// store" question belongs to the stock screen, and claiming expiry here pulled it onto this board.
		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.FoodSafety };

		private static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		private static string N(int v) => v.ToString(CultureInfo.InvariantCulture);
		private static string T(decimal v) => v.ToString("0.#", CultureInfo.InvariantCulture);
		private static string CheckName(FoodCheckpoint c) => IsAr ? c.Ar : c.En;

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var board = await _food.TodayAsync(scope.CompanyId, null, DateTime.Now, ct);

			var figures = new List<PageFigure>
			{
				new("due",   AskText.Of("لم تُسجَّل اليوم", "Not logged today"),   N(board.Due),     board.Due > 0),
				new("fail",  AskText.Of("خارج الحد الآمن",  "Out of safe range"),  N(board.Failing), board.Failing > 0),
				new("ok",    AskText.Of("تمّت بسلامة",       "Done and in range"),  N(board.Ok)),
				new("total", AskText.Of("إجمالي الفحوص",     "Total checks"),       N(board.Total)),
			};

			var findings = new List<PageFinding>();
			foreach (var c in board.Checks.Where(c => c.State == "Fail"))
			{
				var r = c.LastReading;
				findings.Add(new PageFinding(IsAr
					? AskText.Of($"{CheckName(c.Check)} خارج الحد الآمن" + (r != null ? $" ({T(r.Value)}{c.Check.Unit})" : ""),
								 $"{CheckName(c.Check)} is out of its safe range" + (r != null ? $" ({T(r.Value)}{c.Check.Unit})" : ""))
					: AskText.Of($"{CheckName(c.Check)} is out of its safe range" + (r != null ? $" ({T(r.Value)}{c.Check.Unit})" : ""),
								 $"{CheckName(c.Check)} is out of its safe range")));
			}
			foreach (var c in board.Checks.Where(c => c.State == "Due"))
			{
				findings.Add(new PageFinding(
					AskText.Of($"لم تُسجَّل بعد اليوم: {c.Check.Ar}", $"Not logged yet today: {c.Check.En}")));
			}

			AskText spoken;
			if (board.Failing > 0)
				spoken = AskText.Of(
					$"{N(board.Failing)} فحص خارج الحد الآمن، و{N(board.Due)} لم يُسجَّل بعد اليوم.",
					$"{N(board.Failing)} check(s) are out of safe range and {N(board.Due)} are not logged yet today.");
			else if (board.Due > 0)
				spoken = AskText.Of(
					$"لا شيء خارج الحد، لكن {N(board.Due)} من {N(board.Total)} فحوص لم تُسجَّل بعد اليوم.",
					$"Nothing is out of range, but {N(board.Due)} of {N(board.Total)} checks are not logged yet today.");
			else
				spoken = AskText.Of("كل فحوص اليوم مسجَّلة وضمن الحدود الآمنة.",
									"All of today's checks are logged and within safe limits.");

			return new PageReport
			{
				Answered = true,
				Spoken = spoken,
				Figures = figures,
				Findings = findings
			};
		}
	}
}
