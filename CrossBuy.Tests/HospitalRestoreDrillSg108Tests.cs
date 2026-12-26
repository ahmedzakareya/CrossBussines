using System.Xml.Linq;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Reporting;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// sg108 (SQL-190): the backup restore-drill log on the downtime copies screen. No database here: the rules, the slice's
	// parity with the model, the files-only entity and its owner, the report, and the strings in the three languages.
	public class HospitalRestoreDrillSg108Tests
	{
		private static readonly DateTime Now = new(2026, 12, 27, 10, 0, 0, DateTimeKind.Utc);

		private static HospitalRestoreDrillInput Good() => new()
		{
			DrilledAt = new DateTime(2026, 12, 27, 11, 0, 0), BackupTakenAt = new DateTime(2026, 12, 26, 23, 0, 0),
			RestoreMinutes = 42, DataLossMinutes = 60, Outcome = HospitalRestoreDrillOutcome.Passed,
		};

		private static HospitalResult? Refuse(HospitalRestoreDrillInput i, DateTime? drilled = null, DateTime? backup = null, bool noDrill = false, bool noBackup = false) =>
			HospitalRestoreDrillRules.Refusal(i, noDrill ? null : drilled ?? Now.AddHours(-1), noBackup ? null : backup ?? Now.AddHours(-13), Now);

		[Fact]
		public void A_complete_passed_drill_needs_no_note()
		{
			Assert.Null(Refuse(Good()));
			Assert.Null(Refuse(Good(), backup: Now.AddHours(-1)));   // a backup taken at the drill's own minute is still before it
		}

		[Theory]
		[InlineData("drilledAt", HospitalRestoreDrillRules.NeedDrilledAt)]
		[InlineData("drilledAt.future", HospitalRestoreDrillRules.DrillInFuture)]
		[InlineData("backupTakenAt", HospitalRestoreDrillRules.NeedBackupAt)]
		[InlineData("backupTakenAt.after", HospitalRestoreDrillRules.BackupAfterDrill)]
		[InlineData("restoreMinutes", HospitalRestoreDrillRules.NeedRestoreMinutes)]
		[InlineData("restoreMinutes.range", HospitalRestoreDrillRules.RestoreMinutesRange)]
		[InlineData("dataLossMinutes", HospitalRestoreDrillRules.NeedDataLoss)]
		[InlineData("dataLossMinutes.range", HospitalRestoreDrillRules.DataLossRange)]
		[InlineData("outcome", HospitalRestoreDrillRules.NeedOutcome)]
		[InlineData("outcome.unknown", HospitalRestoreDrillRules.NeedOutcome)]
		[InlineData("note", HospitalRestoreDrillRules.NeedNote)]
		[InlineData("note.long", HospitalRestoreDrillRules.NoteTooLong)]
		public void Each_refusal_stands_under_its_own_field(string kase, string error)
		{
			var i = Good(); HospitalResult? r = kase switch
			{
				"drilledAt" => Refuse(i, noDrill: true),
				"drilledAt.future" => Refuse(i, drilled: Now.AddMinutes(30)),
				"backupTakenAt" => Refuse(i, noBackup: true),
				"backupTakenAt.after" => Refuse(i, backup: Now.AddMinutes(-30)),
				"restoreMinutes" => Refuse(With(i, x => x.RestoreMinutes = null)),
				"restoreMinutes.range" => Refuse(With(i, x => x.RestoreMinutes = -1)),
				"dataLossMinutes" => Refuse(With(i, x => x.DataLossMinutes = null)),
				"dataLossMinutes.range" => Refuse(With(i, x => x.DataLossMinutes = HospitalRestoreDrillRules.MaxDataLossMinutes + 1)),
				"outcome" => Refuse(With(i, x => x.Outcome = " ")),
				"outcome.unknown" => Refuse(With(i, x => x.Outcome = "passed")),   // codes are exact: the label never posts
				"note" => Refuse(With(i, x => { x.Outcome = HospitalRestoreDrillOutcome.Failed; x.Note = "  "; })),
				_ => Refuse(With(i, x => { x.Outcome = HospitalRestoreDrillOutcome.Partial; x.Note = new string('x', HospitalRestoreDrillRules.NoteMax + 1); })),
			};
			Assert.NotNull(r);
			Assert.False(r!.Ok);
			Assert.Equal(kase.Split('.')[0], r.Field);
			Assert.Equal(error, r.Error);
		}

		[Fact]
		public void A_partial_or_failed_drill_with_its_reason_is_accepted()
		{
			foreach (var o in new[] { HospitalRestoreDrillOutcome.Partial, HospitalRestoreDrillOutcome.Failed })
				Assert.Null(Refuse(With(Good(), x => { x.Outcome = o; x.Note = "The pharmacy tables were not in the copy."; })));
			Assert.Null(Refuse(With(Good(), x => { x.RestoreMinutes = HospitalRestoreDrillRules.MaxRestoreMinutes; x.DataLossMinutes = 0; })));
		}

		[Theory]
		[InlineData("restore.log", "text/plain", 2048, null)]
		[InlineData("screen.png", "image/png", 2048, null)]
		[InlineData("report.pdf", "application/pdf", 2048, null)]
		[InlineData("", "text/plain", 2048, HospitalRestoreDrillRules.NeedEvidence)]
		[InlineData("restore.log", "text/plain", 0, HospitalRestoreDrillRules.NeedEvidence)]
		[InlineData("backup.bak", "application/octet-stream", 2048, HospitalRestoreDrillRules.EvidenceType)]
		[InlineData("run.exe", "application/octet-stream", 2048, HospitalRestoreDrillRules.EvidenceType)]
		[InlineData("screen.png", "image/png", HospitalRestoreDrillRules.MaxBytes + 1, HospitalRestoreDrillRules.EvidenceTooLarge)]
		public void The_evidence_is_a_picture_a_pdf_or_a_text_log_within_10_mb(string name, string type, long length, string? error)
		{
			var r = HospitalRestoreDrillRules.EvidenceRefusal(name, type, length);
			if (error == null) { Assert.Null(r); return; }
			Assert.NotNull(r);
			Assert.Equal("file", r!.Field);
			Assert.Equal(error, r.Error);
		}

		[Theory]
		[InlineData(null, false)]
		[InlineData(6, false)]
		[InlineData(7, true)]
		[InlineData(90, true)]
		[InlineData(366, true)]
		[InlineData(367, false)]
		public void The_interval_is_a_setting_between_a_week_and_a_year(int? days, bool ok)
		{
			var r = HospitalRestoreDrillRules.IntervalRefusal(days);
			Assert.Equal(ok, r == null);
			if (!ok) { Assert.Equal("intervalDays", r!.Field); Assert.Equal(HospitalRestoreDrillRules.IntervalRange, r.Error); }
		}

		[Fact]
		public void No_drill_or_a_passed_interval_is_overdue()
		{
			var none = HospitalRestoreDrillRules.State(null, 90, Now);
			Assert.True(none.Overdue); Assert.Null(none.DaysSince); Assert.Equal(90, none.IntervalDays);

			var on = HospitalRestoreDrillRules.State(Now.AddDays(-90).AddHours(-3), 90, Now);
			Assert.Equal(90, on.DaysSince); Assert.False(on.Overdue);   // the last allowed day is still on time

			var late = HospitalRestoreDrillRules.State(Now.AddDays(-91), 90, Now);
			Assert.Equal(91, late.DaysSince); Assert.True(late.Overdue);

			Assert.Equal(0, HospitalRestoreDrillRules.State(Now.AddMinutes(3), 30, Now).DaysSince);   // a clock a little ahead is today
		}

		[Fact]
		public void The_outcome_is_a_code_with_a_label()
		{
			Assert.Equal(new[] { "Passed", "Partial", "Failed" }, HospitalRestoreDrillOutcome.All);
			Assert.Equal(3, HospitalRestoreDrillOutcome.All.Select(HospitalRestoreDrillRules.Label).Distinct().Count());
			Assert.DoesNotContain(HospitalRestoreDrillOutcome.All, o => HospitalRestoreDrillRules.Label(o) == "—");
		}

		// ---- SQL-190: the two tables ----

		[Fact]
		public void The_drill_and_settings_tables_match_their_slice()
		{
			var m = HospitalSliceParity.Model(HospitalRestoreDrillModel.Configure);
			var s = HospitalSliceParity.Slice("hospital_restore_drills.sql");
			HospitalSliceParity.NamesItsTable(m, s, typeof(HospitalRestoreDrill), "HospitalRestoreDrills");
			HospitalSliceParity.ColumnsMatch(m, s, typeof(HospitalRestoreDrill), "HospitalRestoreDrills");
			HospitalSliceParity.NamesItsTable(m, s, typeof(HospitalRestoreDrillSettings), "HospitalRestoreDrillSettings");
			HospitalSliceParity.ColumnsMatch(m, s, typeof(HospitalRestoreDrillSettings), "HospitalRestoreDrillSettings");
			Assert.Contains("REFERENCES dbo.PlatformDocuments", s);
			foreach (var k in new[] { "CK_HospitalRestoreDrills_Outcome", "CK_HospitalRestoreDrills_Minutes", "CK_HospitalRestoreDrills_BackupFirst",
				"CK_HospitalRestoreDrills_NoteUnlessPassed", "CK_HospitalRestoreDrillSettings_Interval" })
				Assert.Contains(k, s);
			Assert.Contains($"BETWEEN {HospitalRestoreDrillRules.MinIntervalDays} AND {HospitalRestoreDrillRules.MaxIntervalDays}", s);
			Assert.Contains($"BETWEEN 0 AND {HospitalRestoreDrillRules.MaxRestoreMinutes}", s);
			Assert.Contains($"BETWEEN 0 AND {HospitalRestoreDrillRules.MaxDataLossMinutes}", s);
		}

		// ---- the files-only entity whose file is the drill's evidence ----

		[Fact]
		public void The_drill_is_a_files_only_hospital_entity()
		{
			var d = new EntityRegistry(null!).GetDefinitions().Single(x => x.Code == EntityRegistry.HospitalRestoreDrill);
			Assert.True(d.SupportsFiles);
			Assert.False(d.SupportsSearch || d.SupportsTimeline || d.SupportsComments || d.SupportsFollowers || d.ListedInRecordPicker);
			Assert.Equal("Hospital", d.Module);
			Assert.Equal("/Hospital/Wards/Downtime", d.RouteTemplate);
		}

		[Fact]
		public void The_evidence_is_the_managers_and_is_never_replaced_or_deleted()
		{
			var r = new HospitalRestoreDrillDocumentOwnerResolver(null!);
			Assert.Equal(EntityRegistry.HospitalRestoreDrill, r.EntityType);
			foreach (var a in new[] { DocumentAction.Upload, DocumentAction.View, DocumentAction.Download })
				Assert.Equal(CrossBuy.BL.HospitalActions.Manage, r.ModuleActionFor(a));
			foreach (var a in new[] { DocumentAction.Replace, DocumentAction.Delete, DocumentAction.Manage })
				Assert.Equal("hospital-document-unsupported", r.ModuleActionFor(a));
		}

		[Fact]
		public void The_owner_and_the_report_are_registered()
		{
			Assert.Contains("IDocumentOwnerResolver, CrossBuy.BL.Hospital.HospitalRestoreDrillDocumentOwnerResolver>()", Repo("CrossBuy", "BL", "Documents", "DocumentPlatformRegistration.cs"));
			Assert.Contains("services.AddScoped<IReportDataSource, HospitalRestoreDrillsSource>();", Repo("CrossBuy", "BL", "Reporting", "ReportingRegistration.cs"));
		}

		// ---- printing through Report Studio ----

		[Fact]
		public void The_report_prints_every_drill_field_over_a_year()
		{
			var r = HospitalManagementDatasets.All().Single(x => x.Dataset.DatasetCode == HospitalReportCodes.RestoreDrills);
			Assert.Equal(HospitalReportGroups.Operational, r.Group);
			var fields = r.Dataset.Fields.Select(f => f.Key).ToArray();
			Assert.Equal(new[] { "Order", "DrilledAt", "BackupTakenAt", "RestoreMinutes", "DataLossMinutes", "Outcome", "Note", "RecordedBy", "Evidence" }, fields);
			Assert.Equal("today-365", r.Dataset.Parameters.Single(p => p.Key == "From").DefaultValue);
			Assert.Equal(HospitalReportCodes.RestoreDrills, new HospitalRestoreDrillsSource(null!).Key);
			Assert.DoesNotMatch(@"\bsg\d", r.Dataset.DescriptionEn + r.Dataset.DescriptionAr);
		}

		// ---- the words, in the three languages ----

		[Fact]
		public void Every_message_and_label_is_translated()
		{
			var keys = typeof(HospitalRestoreDrillRules).GetFields()
				.Where(f => f.IsLiteral && f.FieldType == typeof(string) && f.Name != nameof(HospitalRestoreDrillRules.Metadata))
				.Select(f => (string)f.GetRawConstantValue()!)
				.Concat(HospitalRestoreDrillOutcome.All.Select(HospitalRestoreDrillRules.Label))
				.Concat(new[] { "Restore drills", "Record a drill", "Record this restore drill? It is kept as written, with its evidence, and cannot be edited or deleted.",
					"The last drill was {0} days ago, more than the {1} days allowed", "The last drill was {0} days ago · one is due every {1} days" })
				.ToArray();
			Assert.Equal(24, keys.Length);   // 16 messages, 3 outcome labels, 5 card words
			foreach (var lang in new[] { "en", "ar", "fr" })
			{
				var data = XDocument.Parse(Repo("CrossBuy", "Resources", $"HospitalResources.{lang}.resx")).Root!.Elements("data")
					.ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");
				foreach (var k in keys)
				{
					Assert.True(data.TryGetValue(k, out var v) && v.Trim().Length > 0, $"{lang}: «{k}» has no value");
					Assert.Equal(System.Text.RegularExpressions.Regex.Matches(k, @"\{\d\}").Count, System.Text.RegularExpressions.Regex.Matches(v!, @"\{\d\}").Count);
				}
			}
		}

		private static HospitalRestoreDrillInput With(HospitalRestoreDrillInput i, Action<HospitalRestoreDrillInput> change) { change(i); return i; }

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
