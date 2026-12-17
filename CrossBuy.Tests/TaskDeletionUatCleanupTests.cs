using Xunit;

namespace CrossBuy.Tests
{
	// §15 0.1 follow-on: a UAT task deleted in the UI is hidden from every EF read by the model filter, so the UAT
	// cleanup used to leave it behind. Cleanup now revives this run's deleted tasks by a scoped raw-SQL update before
	// it collects the ids, without IgnoreQueryFilters (reserved for the audited bypass). DB-free: reads the source.
	public class TaskDeletionUatCleanupTests
	{
		private static string CleanupBody()
		{
			var rel = Path.Combine("CrossBuy", "BL", "Uat", "UatDatasetSeeder.Platform.cs");
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, rel))) dir = dir.Parent;
			Assert.NotNull(dir);
			var lines = File.ReadAllText(Path.Combine(dir!.FullName, rel)).Split('\n')
				.Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal));
			var src = string.Join("\n", lines);
			int start = src.IndexOf("public async Task<UatSeedReport> CleanupAsync(", StringComparison.Ordinal);
			Assert.True(start >= 0, "CleanupAsync not found");
			var next = System.Text.RegularExpressions.Regex.Match(src[(start + 10)..], @"\n\t\t(public|private|internal|protected) ");
			return next.Success ? src.Substring(start, 10 + next.Index) : src[start..];
		}

		[Fact]
		public void Cleanup_revives_this_runs_deleted_tasks_before_it_collects_the_ids()
		{
			var body = CleanupBody();
			int revive = body.IndexOf("UPDATE dbo.TaskItems SET Status", StringComparison.Ordinal);
			int collect = body.IndexOf("OwnedTaskIdsAsync(companyId, ct)", StringComparison.Ordinal);
			Assert.True(revive > 0, "no revive step");
			Assert.True(collect > revive, "the revive must run before the ids are collected");
		}

		[Fact]
		public void The_revive_is_scoped_to_the_company_the_run_marker_and_deleted_tasks_only()
		{
			var body = CleanupBody();
			var stmt = body[body.IndexOf("UPDATE dbo.TaskItems SET Status", StringComparison.Ordinal)..];
			stmt = stmt[..stmt.IndexOf("ct);", StringComparison.Ordinal)];
			Assert.Contains("CompanyId = {companyId}", stmt);
			Assert.Contains("Status = {CrossBuy.BL.TasksHub.TaskDeletion.Status}", stmt);
			Assert.Contains("Category LIKE {UatMarkers.RunId + \"%\"}", stmt);
			Assert.DoesNotContain("IgnoreQueryFilters", body);
		}
	}
}
