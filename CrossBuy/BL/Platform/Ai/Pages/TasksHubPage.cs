using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Platform;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// TASKS HUB (Tasks › Tasks hub), read aloud: what is open, what was done and by whom, how fast compared
	// with the usual for the same work, and what waits in a team queue with nobody on it.
	//
	// THE SCREEN'S NUMBERS, BY THE SCREEN'S CODE. The rows are ITaskHubReadService.WorkAsync — already passed
	// through the task read authorizer — and the shaping is TaskHubScreen.Build, the same pure function
	// TasksController.Hub renders. So the assistant and the screen can never say two different numbers. The
	// report reads the screen's DEFAULT view (open work, the last 30 days) and says so.
	// =================================================================================================
	public sealed class TasksHubPage : IPageAi
	{
		public const string PageKey = "tasks.hub";
		private readonly IServiceProvider _sp;

		public TasksHubPage(IServiceProvider sp) => _sp = sp ?? throw new ArgumentNullException(nameof(sp));

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeTasks;
		public string Action => TasksActions.Read;
		public AskText Title => AskText.Of("مركز المهام", "Tasks hub");
		private static readonly Screen Me = Screen.At("Tasks", "Hub");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		private static string N(int v) => v.ToString(CultureInfo.InvariantCulture);

		/// How a person's pace reads: their time ÷ the usual time for the same type. Within ±10% is "usual".
		private static (string ar, string en) PaceWords(decimal pace)
		{
			int pct = (int)Math.Round(Math.Abs(pace - 1m) * 100m);
			if (pct <= 10) return ("في الوقت المعتاد", "at the usual pace");
			return pace > 1m
				? ($"أبطأ من المعتاد بنسبة {N(pct)}٪", $"{N(pct)}% slower than usual")
				: ($"أسرع من المعتاد بنسبة {N(pct)}٪", $"{N(pct)}% faster than usual");
		}

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var filters = new TaskHubFilters().Normalised();
			var now = DateTime.UtcNow;
			var env = await _sp.GetRequiredService<ITaskHubReadService>().WorkAsync(scope, now.AddDays(-filters.Days), now, ct);
			var m = TaskHubScreen.Build(env, filters, now);
			var k = m.Kpis;
			string days = N(filters.Days);

			var figures = new List<PageFigure>
			{
				new("open", AskText.Of("مفتوحة", "Open"), N(k.Open)),
				new("overdue", AskText.Of("تجاوزت موعدها", "Past due"), N(k.Overdue), k.Overdue > 0),
				new("overrun", AskText.Of("أطول من المعتاد", "Longer than usual"), N(k.Overrun), k.Overrun > 0),
				new("queued", AskText.Of("في طابور فريق بلا صاحب", "In a team queue, unassigned"), N(k.Queued), k.Queued > 0),
				new("done", AskText.Of($"أُنجزت — {days} يومًا", $"Done — {days} days"), N(k.DoneInWindow)),
				new("auto", AskText.Of("منها سُجّلت تلقائيًا", "Of which logged automatically"), N(k.AutoDone)),
			};

			// The figure stands after its label, never glued to a counted noun («5 مهمة» is wrong Arabic).
			var spoken = AskText.Of(
				$"المفتوحة: {N(k.Open)}، تجاوز موعدَه منها: {N(k.Overdue)}. المنجزة خلال {days} يومًا: {N(k.DoneInWindow)}."
					+ (k.Queued > 0 ? $" تنتظر في طوابير الفرق بلا صاحب: {N(k.Queued)}." : "")
					+ (m.Truncated ? " (القراءة اقتصرت على أول 500 مهمة.)" : ""),
				$"{N(k.Open)} open, {N(k.Overdue)} past due. {N(k.DoneInWindow)} done in {days} days."
					+ (k.Queued > 0 ? $" {N(k.Queued)} wait in team queues with nobody on them." : "")
					+ (m.Truncated ? " (Read limited to the first 500 tasks.)" : ""));

			var findings = new List<PageFinding>();
			foreach (var q in m.Queue.Take(2))
			{
				string team = DisplayName.Or(q.TeamNameAr, q.TeamNameEn), teamEn = DisplayName.Or(q.TeamNameEn, q.TeamNameAr);
				findings.Add(new PageFinding(AskText.Of(
					$"«{q.TitleAr}» — تنتظر من يأخذها في فريق {team}",
					$"“{DisplayName.Or(q.TitleEn, q.TitleAr)}” — waiting for someone in {teamEn}")));
			}
			foreach (var p in m.People.Where(p => p.Done > 0).Take(3))
			{
				var (pa, pe) = p.Pace is decimal pace ? PaceWords(pace) : ("", "");
				string who = DisplayName.Or(p.NameAr, p.NameEn), whoEn = DisplayName.Or(p.NameEn, p.NameAr);
				findings.Add(new PageFinding(AskText.Of(
					$"{who} — المنجزة: {N(p.Done)}" + (pa.Length > 0 ? $" — {pa}" : "") + (p.Overdue > 0 ? $" — متأخرة عليه: {N(p.Overdue)}" : ""),
					$"{whoEn} — done: {N(p.Done)}" + (pe.Length > 0 ? $" — {pe}" : "") + (p.Overdue > 0 ? $" — {N(p.Overdue)} past due" : "")),
					p.Overdue > 0));
			}

			return new PageReport { Answered = true, Spoken = spoken, Figures = figures, Findings = findings };
		}
	}
}
