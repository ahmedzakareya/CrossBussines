using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL D2 (downtime pack) — the outages and their re-entry, with no database: when an outage may start and end,
	// when a dose may carry the time it was really given, which scheduled doses an outage covers; the slice against the
	// model; the record path reads the given time for its timing rules; the screens' gates; the keys in three languages.
	// ==========================================================================================
	public class HospitalDowntimeReentryD2Tests
	{
		private static readonly DateTime Now = new(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);
		private static DateTime Same(DateTime t) => t;

		[Fact]
		public void An_outage_starts_once_in_the_past_week_and_after_the_last_one()
		{
			Assert.Null(HospitalDowntimeRules.StartRefusal(Now.AddHours(-2), Now, false, null));
			Assert.Equal(HospitalDowntimeRules.AlreadyOpen, HospitalDowntimeRules.StartRefusal(Now, Now, true, null));
			Assert.Equal(HospitalDowntimeRules.StartInFuture, HospitalDowntimeRules.StartRefusal(Now.AddMinutes(5), Now, false, null));
			Assert.Equal(HospitalDowntimeRules.StartTooOld, HospitalDowntimeRules.StartRefusal(Now.AddDays(-8), Now, false, null));
			Assert.Equal(HospitalDowntimeRules.OverlapsEarlier, HospitalDowntimeRules.StartRefusal(Now.AddHours(-3), Now, false, Now.AddHours(-2)));
			Assert.Null(HospitalDowntimeRules.StartRefusal(Now.AddHours(-1), Now, false, Now.AddHours(-2)));
		}

		[Fact]
		public void An_outage_ends_after_it_starts_and_not_in_the_future()
		{
			Assert.Null(HospitalDowntimeRules.EndRefusal(Now.AddHours(-3), Now, Now));
			Assert.Equal(HospitalDowntimeRules.EndBeforeStart, HospitalDowntimeRules.EndRefusal(Now, Now, Now));
			Assert.Equal(HospitalDowntimeRules.EndInFuture, HospitalDowntimeRules.EndRefusal(Now.AddHours(-3), Now.AddMinutes(5), Now));
		}

		[Fact]
		public void A_dose_carries_its_time_only_when_given_on_schedule_inside_an_outage()
		{
			var outages = new[] { (Now.AddHours(-6), (DateTime?)Now.AddHours(-2)) };
			var due = Now.AddHours(-4);
			Assert.Null(HospitalDowntimeRules.GivenAtRefusal(Now.AddHours(-4), due, HospitalMarStatus.Given, Now, outages));
			Assert.Equal(HospitalDowntimeRules.GivenOutsideOutage, HospitalDowntimeRules.GivenAtRefusal(Now.AddHours(-1), due, HospitalMarStatus.Given, Now, outages));
			Assert.Equal(HospitalDowntimeRules.GivenInFuture, HospitalDowntimeRules.GivenAtRefusal(Now.AddMinutes(1), due, HospitalMarStatus.Given, Now, outages));
			Assert.Equal(HospitalDowntimeRules.GivenOnlyScheduled, HospitalDowntimeRules.GivenAtRefusal(Now.AddHours(-4), null, HospitalMarStatus.Given, Now, outages));
			Assert.Equal(HospitalDowntimeRules.GivenOnlyScheduled, HospitalDowntimeRules.GivenAtRefusal(Now.AddHours(-4), due, HospitalMarStatus.Held, Now, outages));
			// an open outage runs to now
			Assert.True(HospitalDowntimeRules.Covers(new[] { (Now.AddHours(-1), (DateTime?)null) }, Now.AddMinutes(-1), Now));
			Assert.False(HospitalDowntimeRules.Covers(new[] { (Now.AddHours(-1), (DateTime?)null) }, Now.AddHours(-2), Now));
		}

		private static HospitalMedOrder Order(string drug, string? hours, bool prn = false, decimal? rate = null, DateTime? stopped = null)
			=> new() { ID = drug.GetHashCode(), Drug = drug, Dose = "1 g", Route = "IV", Hours = hours, AsNeeded = prn, RateMlH = rate, StartAt = Now.AddDays(-2), StoppedAt = stopped };

		[Fact]
		public void The_outage_covers_its_scheduled_doses_across_midnight()
		{
			var start = new DateTime(2026, 12, 27, 20, 0, 0, DateTimeKind.Utc); var end = new DateTime(2026, 12, 28, 7, 0, 0, DateTimeKind.Utc);
			var d = HospitalDowntimeRules.DosesIn(new[] { Order("A", "06,14,22"), Order("P", null, prn: true), Order("I", "02", rate: 50m), Order("S", "02,06", stopped: start.AddHours(7)) }, start, end, Same, Same);
			Assert.Equal(new[] { start.AddHours(2), start.AddHours(6), start.AddHours(10) }, d.Select(x => x.DueUtc));   // 22:00 A, 02:00 S, 06:00 A
			Assert.Equal(new[] { "A", "S", "A" }, d.Select(x => x.Order.Drug));
		}

		[Fact]
		public void The_slice_matches_the_model()
		{
			var m = HospitalSliceParity.Model(HospitalDowntimeEpisodeModel.Configure);
			var s = HospitalSliceParity.Slice("hospital_downtime_reentry.sql");
			HospitalSliceParity.NamesItsTable(m, s, typeof(HospitalDowntimeEpisode), "HospitalDowntimeEpisodes");
			HospitalSliceParity.ColumnsMatch(m, s, typeof(HospitalDowntimeEpisode), "HospitalDowntimeEpisodes");
			Assert.Contains("ALTER TABLE dbo.HospitalMarEntries ADD GivenAt datetime2 NULL;", s);
			Assert.Contains("CHECK (GivenAt IS NULL OR GivenAt <= RecordedAt)", s);
			Assert.Contains("CREATE UNIQUE INDEX UX_HospitalDowntimeEpisodes_Open ON dbo.HospitalDowntimeEpisodes (CompanyId) WHERE EndedAt IS NULL;", s);
			Assert.NotNull(typeof(HospitalMarEntry).GetProperty("GivenAt"));
			Assert.NotNull(typeof(HospitalMarInput).GetProperty("GivenAt"));
		}

		[Fact]
		public void The_record_path_reads_the_given_time_and_keeps_it()
		{
			var src = Repo("CrossBuy", "BL", "Hospital", "HospitalNursingService.cs").Replace("\r\n", "\n");
			Assert.Contains("HospitalDowntimeRules.GivenAtRefusal(givenUtc.Value, due, input.Status, nowUtc, outages)", src);
			Assert.Contains("employeeId, input.WitnessEmployeeId, due, givenUtc ?? nowUtc,", src);
			Assert.Contains("GivenAt = givenUtc,", src);
			Assert.Contains("input.ScanOverride = HospitalDowntimeRules.PaperScan;", src);
		}

		[Fact]
		public void The_screens_keep_their_gates()
		{
			var c = Repo("CrossBuy", "Controllers", "HospitalController.DowntimeReentry.cs").Replace("\r\n", "\n");
			Assert.Contains("[HttpPost(\"Wards/Downtime/Outages/Start\"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]", c);
			Assert.Contains("[HttpPost(\"Wards/Downtime/Outages/End\"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]", c);
			Assert.Contains("[HttpGet(\"Wards/Downtime/Outages/{id:int}\")]\n\t\t[HospitalPerm(HospitalActions.ClinicalRead)]", c);
			var v = Repo("CrossBuy", "Views", "Hospital", "DowntimeReentry.cshtml");
			Assert.Contains("cbConfirm(ask)", v); Assert.Contains("cbFieldError.refusal(body, res", v);
			Assert.Contains("Url.Action(\"NursingRecord\")", v);
		}

		[Fact]
		public void The_keys_are_in_three_languages()
		{
			var keys = new[] { HospitalDowntimeRules.NoTable, HospitalDowntimeRules.AlreadyOpen, HospitalDowntimeRules.NoneOpen, HospitalDowntimeRules.StartInFuture, HospitalDowntimeRules.StartTooOld,
				HospitalDowntimeRules.EndBeforeStart, HospitalDowntimeRules.EndInFuture, HospitalDowntimeRules.OverlapsEarlier, HospitalDowntimeRules.GivenInFuture, HospitalDowntimeRules.GivenOutsideOutage,
				HospitalDowntimeRules.GivenOnlyScheduled, "Re-entry checklist", "Outages and re-entry", "Given at {0}, entered after the outage" };
			foreach (var l in new[] { "ar", "en", "fr" })
			{
				var r = Repo("CrossBuy", "Resources", $"HospitalResources.{l}.resx");
				foreach (var k in keys) Assert.Contains($"<data name=\"{k}\" xml:space=\"preserve\">", r);
			}
		}

		/// D2c: every literal of a T[...] in the two screens, a conditional one too, is a key in three languages; and the
		/// picker's "yyyy-MM-dd HH:mm" is sent as an ISO time, or the JSON body binds to null and the post reads 404.
		[Fact]
		public void Every_screen_text_is_a_key_and_the_picker_time_posts_as_iso()
		{
			var views = new[] { "Downtime.cshtml", "DowntimeReentry.cshtml" }.Select(v => Repo("CrossBuy", "Views", "Hospital", v).Replace("\r\n", "\n")).ToArray();
			var keys = views.SelectMany(v => System.Text.RegularExpressions.Regex.Matches(v, @"\bT\[([^\]]*)\]").Select(m => m.Groups[1].Value))
				.SelectMany(e => System.Text.RegularExpressions.Regex.Matches(e, "\"((?:[^\"\\\\]|\\\\.)*)\"").Select(m => m.Groups[1].Value))
				.Where(k => !k.EndsWith(':') && k != "yyyy-MM-dd HH:mm").Distinct().ToList();
			Assert.Contains("Record an outage", keys);
			foreach (var l in new[] { "ar", "en", "fr" })
			{
				var r = Repo("CrossBuy", "Resources", $"HospitalResources.{l}.resx");
				var missing = keys.Where(k => !r.Contains($"<data name=\"{k}\" xml:space=\"preserve\">")).ToList();
				Assert.True(missing.Count == 0, l + ": " + string.Join(" | ", missing));
			}
			Assert.Contains("var iso = at ? at.replace(' ', 'T') + (at.length === 16 ? ':00' : '') : null;", views[0]);
			Assert.Contains("givenAt: g && at ? at.replace(' ', 'T') + (at.length === 16 ? ':00' : '') : null,", views[1]);
			Assert.Contains("if (gi._flatpickr) gi._flatpickr.setDate(dl.replace('T', ' '), false, 'Y-m-d H:i'); else gi.value = dl;", views[1]);
		}

		private static string Repo(params string[] parts)
		{
			for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
			{
				var f = Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray());
				if (File.Exists(f)) return File.ReadAllText(f);
			}
			throw new FileNotFoundException(string.Join("/", parts));
		}
	}
}
