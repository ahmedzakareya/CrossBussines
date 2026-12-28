using System.Text.RegularExpressions;
using System.Xml.Linq;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// D1 (the downtime pack): the code status. No database here: the rules, the colours, the slice's parity with the model,
	// the written-once trigger and the merge's one way through it, the portals that never show it, and the words in three
	// languages.
	public class HospitalCodeStatusTests
	{
		private static HospitalCodeStatusInput In(string? status, string? with = HospitalCodeStatusDecidedWith.Patient, string? reason = null, string? limits = null) =>
			new() { Status = status, DecidedWith = with, Reason = reason, Limits = limits };

		private static HospitalCodeStatus Was(string status, string? limits = null) => new() { Status = status, Limits = limits };

		[Fact]
		public void A_first_decision_needs_a_status_and_who_it_was_made_with_and_a_reason_only_when_the_company_asks()
		{
			Assert.Null(HospitalCodeStatusRules.Refusal(In(HospitalCodeStatusCode.Dnr), null, reasonOnFirst: false));
			var r = HospitalCodeStatusRules.Refusal(In(HospitalCodeStatusCode.Dnr), null, reasonOnFirst: true);
			Assert.Equal("reason", r!.Field); Assert.Equal(HospitalCodeStatusRules.NeedFirstReason, r.Error);
			Assert.Null(HospitalCodeStatusRules.Refusal(In(HospitalCodeStatusCode.Dnr, reason: "Discussed at the bedside."), null, reasonOnFirst: true));
		}

		[Theory]
		[InlineData(null, "status", HospitalCodeStatusRules.NeedStatus)]
		[InlineData("dnr", "status", HospitalCodeStatusRules.NeedStatus)]          // codes are exact: the label never posts
		[InlineData("Limited", "limits", HospitalCodeStatusRules.NeedLimits)]
		[InlineData("Limited.long", "limits", HospitalCodeStatusRules.LimitsTooLong)]
		[InlineData("DNR.nowho", "decidedWith", HospitalCodeStatusRules.NeedDecidedWith)]
		[InlineData("DNR.badwho", "decidedWith", HospitalCodeStatusRules.NeedDecidedWith)]
		[InlineData("DNR.longreason", "reason", HospitalCodeStatusRules.ReasonTooLong)]
		public void Each_refusal_stands_under_its_own_field(string? kase, string field, string error)
		{
			var i = kase switch
			{
				"Limited" => In(HospitalCodeStatusCode.Limited, limits: "   "),
				"Limited.long" => In(HospitalCodeStatusCode.Limited, limits: new string('x', HospitalCodeStatusRules.LimitsMax + 1)),
				"DNR.nowho" => In(HospitalCodeStatusCode.Dnr, with: " "),
				"DNR.badwho" => In(HospitalCodeStatusCode.Dnr, with: "Neighbour"),
				"DNR.longreason" => In(HospitalCodeStatusCode.Dnr, reason: new string('x', HospitalCodeStatusRules.ReasonMax + 1)),
				_ => In(kase),
			};
			var r = HospitalCodeStatusRules.Refusal(i, null, false);
			Assert.NotNull(r); Assert.False(r!.Ok);
			Assert.Equal(field, r.Field); Assert.Equal(error, r.Error);
		}

		[Fact]
		public void A_change_needs_a_reason_and_the_same_status_is_not_a_change()
		{
			var r = HospitalCodeStatusRules.Refusal(In(HospitalCodeStatusCode.Dnr), Was(HospitalCodeStatusCode.Full), false);
			Assert.Equal("reason", r!.Field); Assert.Equal(HospitalCodeStatusRules.NeedReason, r.Error);
			Assert.Null(HospitalCodeStatusRules.Refusal(In(HospitalCodeStatusCode.Dnr, reason: "The family agreed after the meeting."), Was(HospitalCodeStatusCode.Full), false));
			var same = HospitalCodeStatusRules.Refusal(In(HospitalCodeStatusCode.Dnr, reason: "again"), Was(HospitalCodeStatusCode.Dnr), false);
			Assert.Equal("status", same!.Field); Assert.Equal(HospitalCodeStatusRules.Unchanged, same.Error);
			// Limited with other limits IS a change; with the same limits it is not
			Assert.Null(HospitalCodeStatusRules.Refusal(In(HospitalCodeStatusCode.Limited, limits: "No intubation; antibiotics yes.", reason: "Reviewed"), Was(HospitalCodeStatusCode.Limited, "No intubation."), false));
			Assert.Equal(HospitalCodeStatusRules.Unchanged, HospitalCodeStatusRules.Refusal(In(HospitalCodeStatusCode.Limited, limits: " No intubation. ", reason: "x"), Was(HospitalCodeStatusCode.Limited, "No intubation."), false)!.Error);
		}

		[Fact]
		public void The_colours_are_the_themes_never_green_or_amber()
		{
			Assert.Equal("danger", HospitalCodeStatusRules.Tone(HospitalCodeStatusCode.Dnr));
			Assert.Equal("danger", HospitalCodeStatusRules.Tone(HospitalCodeStatusCode.Dni));
			Assert.Equal("danger", HospitalCodeStatusRules.Tone(HospitalCodeStatusCode.DnrDni));
			Assert.Equal("info", HospitalCodeStatusRules.Tone(HospitalCodeStatusCode.Limited));
			Assert.Equal("secondary", HospitalCodeStatusRules.Tone(HospitalCodeStatusCode.Full));
			Assert.Equal("secondary", HospitalCodeStatusRules.Tone(null));
			Assert.All(HospitalCodeStatusCode.All.Append(null), s => Assert.DoesNotMatch("success|warning", HospitalCodeStatusRules.Tone(s)));
		}

		[Theory]
		[InlineData(0, 400, false)]
		[InlineData(30, 30, false)]
		[InlineData(30, 31, true)]
		public void A_decision_is_due_for_review_only_when_the_company_reviews_and_it_is_older(int reviewDays, int ageDays, bool due)
		{
			var now = new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc);
			Assert.Equal(due, HospitalCodeStatusRules.ReviewDue(now.AddDays(-ageDays), reviewDays, now));
		}

		[Theory]
		[InlineData(null, false)]
		[InlineData(-1, false)]
		[InlineData(0, true)]
		[InlineData(365, true)]
		[InlineData(366, false)]
		public void The_review_is_a_setting_between_never_and_a_year(int? days, bool ok)
		{
			var r = HospitalCodeStatusRules.ReviewRefusal(days);
			Assert.Equal(ok, r == null);
			if (!ok) { Assert.Equal("reviewDays", r!.Field); Assert.Equal(HospitalCodeStatusRules.ReviewRange, r.Error); }
		}

		// ---- the slice ----
		[Fact]
		public void The_code_status_and_settings_tables_match_their_slice()
		{
			var m = HospitalSliceParity.Model(HospitalCodeStatusModel.Configure);
			var s = HospitalSliceParity.Slice("hospital_code_status.sql");
			HospitalSliceParity.NamesItsTable(m, s, typeof(HospitalCodeStatus), "HospitalCodeStatuses");
			HospitalSliceParity.ColumnsMatch(m, s, typeof(HospitalCodeStatus), "HospitalCodeStatuses");
			HospitalSliceParity.NamesItsTable(m, s, typeof(HospitalCodeStatusSettings), "HospitalCodeStatusSettings");
			HospitalSliceParity.ColumnsMatch(m, s, typeof(HospitalCodeStatusSettings), "HospitalCodeStatusSettings");
			Assert.Contains("CHECK (Status COLLATE Latin1_General_BIN2 IN (" + string.Join(", ", HospitalCodeStatusCode.All.Select(c => $"'{c}'")) + "))", s);
			Assert.Contains("CHECK (DecidedWith COLLATE Latin1_General_BIN2 IN (" + string.Join(", ", HospitalCodeStatusDecidedWith.All.Select(c => $"'{c}'")) + "))", s);
			Assert.Contains($"CHECK (ReviewDays BETWEEN 0 AND {HospitalCodeStatusRules.MaxReviewDays})", s);
			Assert.Contains("REFERENCES dbo.HospitalPatients (ID)", s);
		}

		[Fact]
		public void The_rows_are_written_once_and_ef_knows_the_trigger()
		{
			var s = HospitalSliceParity.Slice("hospital_code_status.sql");
			Assert.Contains($"CREATE OR ALTER TRIGGER dbo.{HospitalCodeStatusModel.Trigger} ON dbo.HospitalCodeStatuses AFTER UPDATE, DELETE", s);
			var et = HospitalSliceParity.Model(HospitalCodeStatusModel.Configure).FindEntityType(typeof(HospitalCodeStatus))!;
			Assert.Contains(et.GetDeclaredTriggers(), t => t.ModelName == HospitalCodeStatusModel.Trigger);
		}

		[Fact]
		public void Only_a_patient_merge_moves_a_decision_and_only_its_patient()
		{
			// the merge moves every patient table, this one included, under the session key the trigger reads
			Assert.Contains(HospitalPatientMergeRules.PatientTables, t => t.Entity == typeof(HospitalCodeStatus) && t.Table == "HospitalCodeStatuses");
			var s = HospitalSliceParity.Slice("hospital_code_status.sql");
			Assert.Contains($"SESSION_CONTEXT(N''{HospitalPatientMergeRules.MergeSessionKey}'')", s);
			// every column but PatientId must read back unchanged
			Assert.Contains("SELECT ID, CompanyId, Status, Limits, DecidedWith, Reason, SetByEmployeeId, SetAt FROM inserted", s);
			Assert.DoesNotContain("PatientId FROM inserted", s);
			// the key is set before the PatientId loop and cleared after it, in the merge's own transaction
			var merge = Repo("CrossBuy", "BL", "Hospital", "HospitalPatientMergeService.cs").Replace("\r\n", "\n");
			int tx = merge.IndexOf("BeginTransactionAsync", StringComparison.Ordinal);
			int set = merge.IndexOf("MergeSessionKey + \"', @value = N'merge';\"", StringComparison.Ordinal);
			int loop = merge.IndexOf("foreach (var (_, table) in HospitalPatientMergeRules.PatientTables)", StringComparison.Ordinal);
			int clear = merge.IndexOf("MergeSessionKey + \"', @value = NULL;\"", StringComparison.Ordinal);
			Assert.True(tx > 0 && tx < set && set < loop && loop < clear, "the merge sets the key inside its transaction, before the loop, and clears it after");
		}

		[Fact]
		public void The_raw_sql_inventory_counts_the_merges_two_new_statements()
		{
			// Stage1RawSqlSafetyTests runs on a test database, so this class pins its count for the merge service without one
			var merge = Repo("CrossBuy", "BL", "Hospital", "HospitalPatientMergeService.cs");
			int n = Regex.Matches(merge, @"\b(ExecuteSqlRaw|ExecuteSqlInterpolated|FromSqlRaw|FromSqlInterpolated|FromSql|ExecuteSql)(Async)?\(").Count;
			Assert.Equal(7, n);
			Assert.Contains("(\"BL/Hospital/HospitalPatientMergeService.cs\", 7,", Repo("CrossBuy.Tests", "Stage1RawSqlSafetyTests.cs"));
		}

		// ---- on the ward board and the downtime paper ----
		[Fact]
		public void The_downtime_paper_carries_the_code_status_beside_the_diagnosis()
		{
			var d = CrossBuy.BL.Reporting.HospitalDocumentDatasets.All().Single(x => x.DatasetCode == CrossBuy.BL.Reporting.HospitalDocumentDatasetCodes.WardDowntime);
			Assert.Contains(d.Fields, f => f.Key == "CodeStatus");
			var group = CrossBuy.BL.Reporting.HospitalDeskLayouts.WardDowntime().Bands.Single(b => b.Kind == CrossBuy.BL.Reporting.ReportBandKind.GroupHeader);
			Assert.Contains(group.Elements, e => e.FieldKey == "CodeStatus");
			var src = Repo("CrossBuy", "BL", "Reporting", "HospitalWardDowntimeSource.cs");
			Assert.Contains("[\"CodeStatus\"] = HospitalCodeStatusRules.Paper(codeNow.GetValueOrDefault(h.p.ID), codeShows, ar)", src);
			var now = new HospitalCodeStatusNow(HospitalCodeStatusCode.Limited, "No intubation", HospitalCodeStatusDecidedWith.Family, DateTime.UtcNow, null, null, false);
			Assert.Equal("Code status: Limited measures — No intubation", HospitalCodeStatusRules.Paper(now, true, false));
			Assert.Equal("حالة الإنعاش: إجراءات محدودة — No intubation", HospitalCodeStatusRules.Paper(now, true, true));
			Assert.Equal("Code status not recorded", HospitalCodeStatusRules.Paper(null, true, false));
			Assert.Null(HospitalCodeStatusRules.Paper(null, false, true));
			// the paper says words, never a raw code
			Assert.DoesNotContain("DNR_DNI", HospitalCodeStatusRules.Paper(now with { Status = HospitalCodeStatusCode.DnrDni, Limits = null }, true, false)!);
		}

		[Fact]
		public void The_ward_board_shows_it_beside_the_name()
		{
			var view = Repo("CrossBuy", "Views", "Hospital", "Nursing.cshtml");
			Assert.Contains("data-code-badge", view);
			var ctl = Repo("CrossBuy", "Controllers", "HospitalController.Nursing.cs");
			Assert.Contains("ViewBag.Code = await codes.CurrentAsync(ctx.CompanyId, board.Patients.Select(p => p.PatientId), DateTime.UtcNow, ct);", ctl);
		}

		// ---- never on a portal ----
		[Fact]
		public void No_portal_shows_the_code_status()
		{
			var root = RepoDir();
			var files = Directory.EnumerateFiles(Path.Combine(root, "CrossBuy", "Controllers"), "*.cs")
				.Where(f => Regex.IsMatch(Path.GetFileName(f), "^(PatientPortal|ConsultPortal|PortalAccount|Portal|ClientPortal)\\w*Controller|HospitalFhirApiController"))
				.Concat(new[] { "PatientPortal", "ConsultPortal", "Portal", "PortalAccount", "ClientPortal" }.SelectMany(v => Directory.Exists(Path.Combine(root, "CrossBuy", "Views", v))
					? Directory.EnumerateFiles(Path.Combine(root, "CrossBuy", "Views", v), "*.cshtml") : Enumerable.Empty<string>()))
				.Concat(Directory.EnumerateFiles(Path.Combine(root, "CrossBuy", "BL", "Hospital"), "HospitalPortal*.cs"))
				.ToList();
			Assert.True(files.Count > 20, "the portal files were found");
			foreach (var f in files) Assert.DoesNotContain("CodeStatus", File.ReadAllText(f));
		}

		// ---- the words, in the three languages ----
		[Fact]
		public void Every_message_and_label_is_translated()
		{
			var keys = typeof(HospitalCodeStatusRules).GetFields().Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!)
				.Concat(HospitalCodeStatusCode.All.Append(null).Select(HospitalCodeStatusRules.Label))
				.Concat(HospitalCodeStatusCode.All.Append(null).Select(HospitalCodeStatusRules.Short))
				.Concat(HospitalCodeStatusDecidedWith.All.Select(HospitalCodeStatusRules.DecidedWithLabel))
				.Concat(new[] { "Code status", "Record the code status", "Change the code status", "Decided", "What is done and what is not",
					"Record the code status of {0} as «{1}»?", "Change the code status of {0} from «{1}» to «{2}»?", "Due for review: decided more than {0} days ago",
					"No doctor has recorded whether this patient is to be resuscitated.", "Save the code-status settings?" })
				.Distinct().ToArray();
			Assert.DoesNotContain("—", keys);
			foreach (var lang in new[] { "en", "ar", "fr" })
			{
				var data = XDocument.Parse(Repo("CrossBuy", "Resources", $"HospitalResources.{lang}.resx")).Root!.Elements("data")
					.ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");
				foreach (var k in keys)
				{
					Assert.True(data.TryGetValue(k, out var v) && v.Trim().Length > 0, $"{lang}: «{k}» has no value");
					Assert.Equal(Regex.Matches(k, @"\{\d\}").Count, Regex.Matches(v!, @"\{\d\}").Count);
				}
			}
		}

		private static string RepoDir()
		{
			for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
				if (Directory.Exists(Path.Combine(dir.FullName, "CrossBuy", "Controllers"))) return dir.FullName;
			throw new DirectoryNotFoundException("the repository");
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
