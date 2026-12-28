using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Reporting;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	/// <summary>
	/// sg115: a mother's expressed milk, labelled and scanned at the baby's cot (HIMSS EMRAM stage 7). The rules are pure and
	/// tested here whole; the service, the screen, the label and the registrations are pinned by their source.
	/// </summary>
	public class HospitalMilkSg115Tests
	{
		static string Root => TestSourceRoot.Find();
		static string Read(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root }.Concat(p).ToArray())).Replace("\r\n", "\n");
		static string Bl(string f) => Read("CrossBuy", "BL", "Hospital", f);
		static string Sql => HospitalSliceParity.Slice("hospital_milk_bags.sql").Replace("\r\n", "\n");
		static readonly HospitalMilkLimits L = new(48, 90, 24, false);
		static readonly DateTime Now = new(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc);

		static HospitalMilkBag Bag(string storage = HospitalMilkStorage.Fridge, string status = HospitalMilkBagStatus.Stored, double hoursLeft = 10, int ml = 60) => new()
		{
			ID = 7, BagNo = "EBM-000007", Storage = storage, Status = status, VolumeMl = ml, ExpressedAt = Now.AddHours(-2), UseBy = Now.AddHours(hoursLeft),
			FrozenAt = storage == HospitalMilkStorage.Fridge ? null : Now.AddHours(-1), ThawedAt = storage == HospitalMilkStorage.Thawed ? Now : null,
		};

		// ---------------- the use-by follows how the bag is kept ----------------

		[Fact]
		public void The_use_by_counts_from_expression_in_the_fridge_and_the_freezer_and_from_the_thaw_once_thawed()
		{
			var expressed = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
			Assert.Equal(expressed.AddHours(48), HospitalMilkRules.UseBy(HospitalMilkStorage.Fridge, expressed, null, L));
			Assert.Equal(expressed.AddDays(90), HospitalMilkRules.UseBy(HospitalMilkStorage.Frozen, expressed, null, L));
			// a thawed bag starts again on the thawed hours from the thaw, however long it was frozen
			var thawed = expressed.AddDays(30);
			Assert.Equal(thawed.AddHours(24), HospitalMilkRules.UseBy(HospitalMilkStorage.Thawed, expressed, thawed, L));
			// the company's hours, never fixed in code
			Assert.Equal(expressed.AddHours(12), HospitalMilkRules.UseBy(HospitalMilkStorage.Fridge, expressed, null, new HospitalMilkLimits(12, 30, 6, true)));
		}

		[Fact]
		public void The_defaults_and_the_limits_are_the_slices()
		{
			Assert.Equal((48, 90, 24), (HospitalMilkRules.DefaultFridgeHours, HospitalMilkRules.DefaultFreezerDays, HospitalMilkRules.DefaultThawedHours));
			Assert.Contains($"CHECK (FridgeHours BETWEEN {HospitalMilkRules.MinFridgeHours} AND {HospitalMilkRules.MaxFridgeHours} AND FreezerDays BETWEEN {HospitalMilkRules.MinFreezerDays} AND {HospitalMilkRules.MaxFreezerDays} AND ThawedHours BETWEEN {HospitalMilkRules.MinThawedHours} AND {HospitalMilkRules.MaxThawedHours})", Sql);
			Assert.Contains($"CHECK (VolumeMl BETWEEN 1 AND {HospitalMilkRules.MaxVolumeMl} AND (FedMl IS NULL OR FedMl BETWEEN 1 AND VolumeMl))", Sql);
		}

		[Theory]
		[InlineData(48, 90, 24, null)]
		[InlineData(0, 90, 24, "fridgeHours")]
		[InlineData(97, 90, 24, "fridgeHours")]
		[InlineData(48, 0, 24, "freezerDays")]
		[InlineData(48, 366, 24, "freezerDays")]
		[InlineData(48, 90, 25, "thawedHours")]
		[InlineData(48, 90, 0, "thawedHours")]
		public void The_storage_hours_are_refused_out_of_range_under_their_field(int fridge, int freezer, int thawed, string? field)
		{
			var i = new HospitalMilkSettingsInput { FridgeHours = fridge, FreezerDays = freezer, ThawedHours = thawed };
			Assert.Equal(field, HospitalMilkRules.SettingsRefusalField(i));
			Assert.Equal(field, HospitalMilkRules.SettingsRefusal(i)?.Field);
		}

		// ---------------- registering ----------------

		[Fact]
		public void A_bag_is_registered_only_with_a_time_a_volume_and_fresh_or_frozen()
		{
			HospitalResult? R(DateTime? at, int? ml, string? st) => HospitalMilkRules.RegisterRefusal(new HospitalMilkBagInput { VolumeMl = ml, Storage = st }, at, Now, L);
			Assert.Null(R(Now.AddHours(-1), 60, HospitalMilkStorage.Fridge));
			Assert.Null(R(Now.AddDays(-30), 60, HospitalMilkStorage.Frozen));
			Assert.Equal(HospitalMilkRules.NeedExpressedAt, R(null, 60, HospitalMilkStorage.Fridge)!.Error);
			Assert.Equal(HospitalMilkRules.ExpressedInFuture, R(Now.AddHours(1), 60, HospitalMilkStorage.Fridge)!.Error);
			Assert.Equal("volumeMl", R(Now, 0, HospitalMilkStorage.Fridge)!.Field);
			Assert.Equal("volumeMl", R(Now, 501, HospitalMilkStorage.Fridge)!.Field);
			Assert.Equal("storage", R(Now, 60, HospitalMilkStorage.Thawed)!.Field);   // a bag is never registered as thawed
			Assert.Equal("storage", R(Now, 60, null)!.Field);
			Assert.Equal(HospitalMilkRules.AlreadyPast, R(Now.AddHours(-49), 60, HospitalMilkStorage.Fridge)!.Error);   // already past its fridge hours
		}

		[Fact]
		public void Donor_milk_is_refused_a_bag_needs_the_birth_that_names_its_baby()
		{
			var s = Bl("HospitalMilkService.cs");
			Assert.Contains("b.NewbornPatientId == a.PatientId && b.VoidedAt == null", s);
			Assert.Contains("if (birth == null) return HospitalResult.Fail(HospitalMilkRules.NoMother);", s);
			Assert.Contains("Donor milk is not supported yet", HospitalMilkRules.NoMother);
			Assert.Contains("FOREIGN KEY (BirthId) REFERENCES dbo.HospitalBirths(ID)", Sql);
			Assert.Contains("CHECK (MotherPatientId <> BabyPatientId)", Sql);
		}

		// ---------------- freezing and thawing ----------------

		[Fact]
		public void A_thawed_bag_is_never_frozen_again()
		{
			Assert.Equal(HospitalMilkRules.ThawedNeverFrozen, HospitalMilkRules.FreezeRefusal(Bag(HospitalMilkStorage.Thawed), Now));
			// and the database says so too: a Frozen bag carries no thaw time
			Assert.Contains("AND (Storage <> N'Frozen' OR (FrozenAt IS NOT NULL AND ThawedAt IS NULL))", Sql);
		}

		[Fact]
		public void Only_a_fresh_bag_within_its_time_is_frozen_and_only_a_frozen_one_is_thawed()
		{
			Assert.Null(HospitalMilkRules.FreezeRefusal(Bag(), Now));
			Assert.Equal(HospitalMilkRules.AlreadyFrozen, HospitalMilkRules.FreezeRefusal(Bag(HospitalMilkStorage.Frozen), Now));
			Assert.Equal(HospitalMilkRules.PastUseBy, HospitalMilkRules.FreezeRefusal(Bag(hoursLeft: -1), Now));
			Assert.Equal(HospitalMilkRules.WasFed, HospitalMilkRules.FreezeRefusal(Bag(status: HospitalMilkBagStatus.Fed), Now));
			Assert.Null(HospitalMilkRules.ThawRefusal(Bag(HospitalMilkStorage.Frozen), Now));
			Assert.Equal(HospitalMilkRules.OnlyFrozenThawed, HospitalMilkRules.ThawRefusal(Bag(), Now));
			Assert.Equal(HospitalMilkRules.OnlyFrozenThawed, HospitalMilkRules.ThawRefusal(Bag(HospitalMilkStorage.Thawed), Now));
			Assert.Equal(HospitalMilkRules.WasDiscarded, HospitalMilkRules.ThawRefusal(Bag(HospitalMilkStorage.Frozen, HospitalMilkBagStatus.Discarded), Now));
		}

		[Fact]
		public void Thawing_restarts_the_clock_and_freezing_sets_the_freezer_time()
		{
			var s = Bl("HospitalMilkService.cs");
			Assert.Contains("b.Storage = HospitalMilkStorage.Thawed; b.ThawedAt = nowUtc; b.UseBy = HospitalMilkRules.UseBy(HospitalMilkStorage.Thawed, b.ExpressedAt, nowUtc, limits);", s);
			Assert.Contains("b.Storage = HospitalMilkStorage.Frozen; b.FrozenAt = nowUtc; b.UseBy = HospitalMilkRules.UseBy(HospitalMilkStorage.Frozen, b.ExpressedAt, null, limits);", s);
		}

		// ---------------- the feed at the cot ----------------

		[Fact]
		public void A_bag_frozen_past_its_use_by_gone_or_asked_for_more_than_it_holds_is_refused_before_any_scan()
		{
			Assert.Null(HospitalMilkRules.FeedRefusal(Bag(), 60, Now));
			Assert.Null(HospitalMilkRules.FeedRefusal(Bag(HospitalMilkStorage.Thawed), 30, Now));
			Assert.Equal(HospitalMilkRules.FeedFrozen, HospitalMilkRules.FeedRefusal(Bag(HospitalMilkStorage.Frozen), 60, Now)!.Error);
			Assert.Equal(HospitalMilkRules.FeedPast, HospitalMilkRules.FeedRefusal(Bag(hoursLeft: 0), 60, Now)!.Error);   // the use-by itself is past
			Assert.Equal(HospitalMilkRules.WasFed, HospitalMilkRules.FeedRefusal(Bag(status: HospitalMilkBagStatus.Fed), 60, Now)!.Error);
			Assert.Equal("fedMl", HospitalMilkRules.FeedRefusal(Bag(ml: 60), 61, Now)!.Field);
			Assert.Equal("fedMl", HospitalMilkRules.FeedRefusal(Bag(), 0, Now)!.Field);
			Assert.Equal("fedMl", HospitalMilkRules.FeedRefusal(Bag(), null, Now)!.Field);
		}

		[Theory]
		[InlineData("MRN-100042", "EBM-000007", false, null)]
		[InlineData(" mrn-100042 ", "ebm-000007", false, null)]   // a scanner's case and spaces
		[InlineData("MRN-100041", "EBM-000007", false, HospitalBedsideScanRules.WrongPatient)]
		[InlineData("MRN-100042", "EBM-000009", true, HospitalMilkRules.WrongMother)]
		[InlineData("MRN-100042", "EBM-000009", false, HospitalMilkRules.WrongBag)]
		public void The_band_must_be_the_babys_and_the_label_the_chosen_bag_another_mothers_milk_said_as_such(string band, string label, bool otherMother, string? refusal)
			=> Assert.Equal(refusal, HospitalMilkRules.ScanRefusal("MRN-100042", "EBM-000007", band, label, otherMother));

		[Fact]
		public void A_feed_without_the_scan_needs_a_reason_kept_with_the_nurse_and_the_time_and_a_refused_scan_is_a_near_miss()
		{
			var s = Bl("HospitalMilkService.cs");
			int feed = s.IndexOf("public async Task<HospitalResult> FeedAsync", StringComparison.Ordinal);
			var body = s[feed..s.IndexOf("private async Task<bool> AnotherMothersAsync", feed, StringComparison.Ordinal)];
			// the bag's own refusals come first (a past bag is kept as a refused scan), then the scan, then one save
			Assert.True(body.IndexOf("HospitalMilkRules.FeedRefusal(b, i.FedMl, nowUtc)", StringComparison.Ordinal) < body.IndexOf("HospitalBedsideScanRules.Scanned(i.Wristband, i.BagCode)", StringComparison.Ordinal));
			Assert.Contains("if (bad.Error == HospitalMilkRules.FeedPast)", body);
			Assert.Contains("await RefuseAsync(ctx, b, a.ID, i.Wristband, i.BagCode, why, employeeId, nowUtc, ct);", body);
			Assert.Contains("if (reason.Length == 0) return HospitalResult.FailAt(\"reason\", HospitalMilkRules.ScanOrReason);", body);
			Assert.Contains("HospitalBedsideScanOutcome.Override, reason, employeeId, nowUtc);", body);
			Assert.Contains("HospitalBedsideScanOutcome.Matched, null, employeeId, nowUtc);", body);
			Assert.Contains("scan.DoneId = b.ID;", body);
			Assert.Contains("await using var tx = await _db.Database.BeginTransactionAsync(ct);", body);
			Assert.Contains("row.FeedsMl = (row.FeedsMl ?? 0) + fed; row.FeedType = HospitalMilkRules.FeedTypeAfter(row.FeedType);", body);
			Assert.True(body.IndexOf("BeginTransactionAsync", StringComparison.Ordinal) > body.IndexOf("HospitalBedsideScanRules.Scanned", StringComparison.Ordinal));
		}

		[Theory]
		[InlineData(null, HospitalNicuFeed.Expressed)]
		[InlineData(HospitalNicuFeed.Expressed, HospitalNicuFeed.Expressed)]
		[InlineData(HospitalNicuFeed.Formula, HospitalNicuFeed.Mixed)]
		[InlineData(HospitalNicuFeed.Breast, HospitalNicuFeed.Mixed)]
		public void The_days_feed_type_becomes_expressed_or_mixed(string? before, string after)
			=> Assert.Equal(after, HospitalMilkRules.FeedTypeAfter(before));

		[Fact]
		public void The_bag_numbers_run_on_and_a_reason_is_kept_clean()
		{
			Assert.Equal("EBM-000001", HospitalMilkRules.NextNo(Array.Empty<string>()));
			Assert.Equal("EBM-000013", HospitalMilkRules.NextNo(new[] { "EBM-000002", "EBM-000012", "X-99" }));
			Assert.Equal("tube broken", HospitalMilkRules.Clean("  tube\u202E broken\r\n"));
		}

		// ---------------- the record ----------------

		[Fact]
		public void The_tables_match_the_slice()
		{
			var m = HospitalSliceParity.Model(HospitalMilkModel.Configure);
			HospitalSliceParity.NamesItsTable(m, Sql, typeof(HospitalMilkBag), "HospitalMilkBags");
			HospitalSliceParity.ColumnsMatch(m, Sql, typeof(HospitalMilkBag), "HospitalMilkBags");
			HospitalSliceParity.NamesItsTable(m, Sql, typeof(HospitalMilkSettings), "HospitalMilkSettings");
			HospitalSliceParity.ColumnsMatch(m, Sql, typeof(HospitalMilkSettings), "HospitalMilkSettings");
			Assert.Equal(new[] { "HospitalBirths", "HospitalPatients" }, HospitalSliceParity.CheckedPrerequisites(Sql).OrderBy(x => x, StringComparer.Ordinal));
			foreach (var x in HospitalMilkStorage.All.Concat(HospitalMilkBagStatus.All)) Assert.Contains("N'" + x + "'", Sql);
			Assert.Equal(new[] { "CompanyId", "BagNo" }, m.FindEntityType(typeof(HospitalMilkBag))!.GetIndexes().Single(i => i.IsUnique).Properties.Select(p => p.Name));
			Assert.Contains("HospitalMilkModel.Configure(b);", Read("CrossBuy", "Models", "Context", "Hospital", "HospitalNursing.cs"));
			Assert.DoesNotContain("DROP TABLE", Sql, StringComparison.OrdinalIgnoreCase);
		}

		[Fact]
		public void Both_tables_are_company_filtered_on_both_sites()
		{
			Assert.True(CompanyQueryFilters.IsPilotEntity(nameof(HospitalMilkBag)));
			Assert.True(CompanyQueryFilters.IsPilotEntity(nameof(HospitalMilkSettings)));
			var f = Read("CrossBuy", "BL", "Platform", "CompanyQueryFilters.cs");
			Assert.Contains("builder.Entity<CrossBuy.Models.Context.Hospital.HospitalMilkBag>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany\n                || e.CompanyId == db.CompanyScope.FilterCompanyId);", f);
			Assert.Contains("builder.Entity<CrossBuy.Models.Context.Hospital.HospitalMilkSettings>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany\n                || e.CompanyId == db.CompanyScope.FilterCompanyId);", f);
		}

		[Fact]
		public void A_merge_moves_the_bag_with_its_mother_and_its_baby_and_a_bag_opens_its_babys_file()
		{
			Assert.Contains((typeof(HospitalMilkBag), "HospitalMilkBags", "MotherPatientId"), HospitalPatientMergeRules.OtherPatientColumns);
			Assert.Contains((typeof(HospitalMilkBag), "HospitalMilkBags", "BabyPatientId"), HospitalPatientMergeRules.OtherPatientColumns);
			Assert.Contains(HospitalRecordKind.MilkBag, HospitalRecordPatients.Kinds);
			Assert.Contains("[HospitalRecordKind.MilkBag] = async (db, co, id, ct) => await db.Set<HospitalMilkBag>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.BabyPatientId).FirstOrDefaultAsync(ct),",
				Bl("HospitalRecordPatients.cs"));
		}

		[Fact]
		public void Every_save_is_the_babys_record_and_the_hours_are_the_managers()
		{
			var c = Read("CrossBuy", "Controllers", "HospitalController.Milk.cs");
			Assert.Equal(4, c.Split("[HospitalRecord(HospitalRecordKind.MilkBag, \"bagId\")]").Length - 1);
			Assert.Contains("[HospitalRecord(HospitalRecordKind.Admission, \"admissionId\")]", c);
			Assert.Contains("[HttpPost(\"Nicu/MilkSettings\"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]", c);
			Assert.Equal(6, c.Split("ValidateAntiForgeryToken").Length - 1);
			Assert.Contains("if (!await _access.CanAsync(ctx, HospitalActions.Manage, null, ct)) return HospitalResult.Fail(\"forbidden\");", Bl("HospitalMilkService.cs"));
		}

		// ---------------- the scan kind and EMRAM ----------------

		[Fact]
		public void Human_milk_is_a_scan_kind_and_a_measured_EMRAM_measure()
		{
			Assert.Contains(HospitalBedsideScanKind.HumanMilk, HospitalBedsideScanKind.All);
			Assert.True(HospitalBedsideScanKind.HumanMilk.Length <= 12);   // HospitalBedsideScans.Kind nvarchar(12)
			Assert.Equal(HospitalBedsideScanKind.HumanMilk, HospitalHimssRules.HumanMilk);
			Assert.Contains(HospitalHimssRules.HumanMilk, HospitalHimssRules.ScanMeasures);
			Assert.True(HospitalHimssRules.IsMeasured(HospitalHimssRules.HumanMilk));
			var from = new DateTime(2026, 9, 1); var to = new DateTime(2027, 1, 1);
			var acts = Enumerable.Range(0, 10).Select(i => new HospitalHimssAct(HospitalHimssRules.HumanMilk, from.AddDays(i), 3, i < 9 ? HospitalHimssOutcome.Done : HospitalHimssOutcome.WithReason)).ToList();
			var near = new[] { new HospitalHimssNearMiss(HospitalHimssRules.HumanMilk, from.AddDays(2), 3) };
			var row = HospitalHimssRules.Build(from, to, acts, near, new[] { 3 }).Single(r => r.Measure == HospitalHimssRules.HumanMilk && r.WardId == null && r.Month == null);
			Assert.True(row.Measured);
			Assert.Equal((10, 9, 1, 1), (row.Total, row.Done, row.WithReason, row.NearMisses!.Value));
			Assert.Equal(90.0, row.Percent);
			Assert.Contains("acts.AddRange(milk.Select(m => new HospitalHimssAct(HospitalBedsideScanKind.HumanMilk, Local(m.At), WardAt(m.BabyPatientId, null, m.At), Scan(HospitalBedsideScanKind.HumanMilk, m.ID))));",
				Bl("HospitalDigitalMaturityService.cs"));
		}

		// ---------------- the label ----------------

		[Fact]
		public void The_label_prints_through_Report_Studio_and_draws_every_field_it_is_given()
		{
			var ds = HospitalDocumentDatasets.All().Single(d => d.DatasetCode == HospitalDocumentDatasetCodes.MilkLabel);
			var layout = HospitalDeskLayouts.For(HospitalDocumentDatasetCodes.MilkLabel)!;
			var permitted = ds.Fields.Select(f => f.Key).ToHashSet(StringComparer.Ordinal);
			var result = new ReportVisualLayoutValidator().Validate(layout, ds, permitted, new HashSet<int>());
			Assert.True(result.Ok, string.Join(" | ", result.Errors));
			var drawn = layout.Bands.SelectMany(b => b.Elements).Where(e => e.FieldKey != null).Select(e => e.FieldKey!).ToHashSet();
			foreach (var k in new[] { "CompanyName", "PatientName", "PatientMrn", "DocumentNo", "DocumentDate", "Mother", "MotherMrn", "Volume", "Storage", "UseBy" }) Assert.Contains(k, drawn);
			Assert.Contains(layout.Bands.SelectMany(b => b.Elements), e => e.Kind == ReportElementKind.QrCode && e.FieldKey == "DocumentNo");   // the code the cot scan reads
			double width = ReportPaper.ContentWidthMm(layout.Page);
			Assert.All(layout.Bands.SelectMany(b => b.Elements), e => Assert.True(e.XMm + e.WidthMm <= width + 0.01, $"{e.Kind} {e.FieldKey ?? e.Text} runs off the label"));
			Assert.All(layout.Bands.SelectMany(b => b.Elements).Where(e => e.Kind is ReportElementKind.Text or ReportElementKind.Field),
				e => Assert.True(e.HeightMm >= HospitalDeskLayouts.Need(e.Style.FontSizePt) - 0.01, $"{e.FieldKey ?? e.Text} is cut"));
			Assert.False(layout.Page.ShowFooter); Assert.False(layout.Page.ShowHeader); Assert.False(layout.Page.ShowPageNumbers);
			Assert.Contains(HospitalDocumentDatasetCodes.MilkLabel, HospitalDocumentDatasets.ClinicalDocuments);
		}

		[Fact]
		public void The_label_is_bound_to_the_bag_and_its_source_is_registered()
		{
			var b = ReportScreenBindings.For(ReportScreenKeys.HospitalMilkBag).Single();
			Assert.Equal((HospitalDocumentDatasetCodes.MilkLabel, "MilkBagId"), (b.ReportCode, b.IdParameter));
			Assert.Equal(HospitalDocumentDatasetCodes.MilkLabel, new HospitalMilkLabelSource(null!).Key);
			Assert.Contains("services.AddScoped<IReportDataSource, HospitalMilkLabelSource>(); // sg115", Read("CrossBuy", "BL", "Reporting", "ReportingRegistration.cs"));
			var s = Read("CrossBuy", "BL", "Reporting", "HospitalMilkLabelSource.cs");
			Assert.Contains("x.ID == id.Value && x.CompanyId == ctx.CompanyId", s);
			Assert.Contains("HospitalDocumentGate.RefusalAsync(_services, _db, query, baby.ID, ct)", s);
		}

		// ---------------- the screen ----------------

		[Fact]
		public void The_board_asks_before_each_save_refuses_in_red_and_shows_a_feed_without_the_scan_in_danger()
		{
			var v = Read("CrossBuy", "Views", "Hospital", "Nicu.cshtml");
			Assert.Equal(5, v.Split("ask(W.").Length - 1 + v.Split("ask((act ===").Length - 1);   // register, feed, freeze or thaw, discard, the hours
			Assert.Contains("cbFieldError.refusal(box, res, { at: btn, failed: W.failed })", v);
			Assert.DoesNotContain("toastr", v);
			Assert.Contains("<span class=\"badge badge-light-danger fs-9 me-1\">@T[\"Fed without the scan\"]</span>", v);
			Assert.Contains("ScreenKey = CrossBuy.BL.Reporting.ReportScreenKeys.HospitalMilkBag, DocumentId = g.Id.ToString(inv), DocumentTitle = g.BagNo", v);
			Assert.Contains("Donor milk is not supported yet.", v);
			foreach (var f in new[] { "expressedAt", "volumeMl", "storage", "wristband", "bagCode", "fedMl", "reason", "discardReason", "fridgeHours", "freezerDays", "thawedHours" })
				Assert.Contains("data-field=\"" + f + "\"", v);
			Assert.Contains("@if (canManage && Model.Ready)", v);
			Assert.Contains("ViewBag.Milk = await MilkSvc.BoardAsync(ctx, d.Babies.Select(b => b.PatientId).ToList(), now, ct);", Read("CrossBuy", "Controllers", "HospitalController.Nicu.cs"));
			Assert.Contains("HospitalBedsideScanKind.HumanMilk => T[\"Milk bag label\"]", Read("CrossBuy", "Views", "Hospital", "BedsideScans.cshtml"));
		}

		// ---------------- the ward assistant ----------------

		[Theory]
		[InlineData("كم كيس حليب الأم عندنا؟")]
		[InlineData("اكياس الحليب المعتصر")]
		[InlineData("Which breast milk bags expire today?")]
		public void The_ward_assistant_hears_the_mothers_milk(string q)
		{
			var said = CrossBuy.BL.ArabicLexicon.Said(q);
			Assert.Contains(CrossBuy.BL.Platform.Ai.AskVocabulary.Of(CrossBuy.BL.Platform.Ai.AskVocabulary.WardMilk), p => CrossBuy.BL.ArabicLexicon.Weigh(said, p) > 0);
		}

		[Theory]
		[InlineData("is there milk on the diet order?")]
		[InlineData("هل يوجد حليب في الوجبة؟")]
		public void A_bare_milk_is_the_kitchens_not_the_wards(string q)
		{
			var said = CrossBuy.BL.ArabicLexicon.Said(q);
			Assert.DoesNotContain(CrossBuy.BL.Platform.Ai.AskVocabulary.Of(CrossBuy.BL.Platform.Ai.AskVocabulary.WardMilk), p => CrossBuy.BL.ArabicLexicon.Weigh(said, p) > 0);
		}

		[Fact]
		public void The_ward_page_answers_the_milk_before_the_doses()
		{
			var p = Read("CrossBuy", "BL", "Platform", "Ai", "Pages", "WardPage.cs");
			Assert.Contains("AskVocabulary.WardMilk };", p);
			int milk = p.IndexOf("if (AskVocabulary.Of(AskVocabulary.WardMilk).Any(p => ArabicLexicon.Weigh(said, p) > 0))", StringComparison.Ordinal);
			Assert.True(milk > 0 && milk < p.IndexOf("bool asksDoses", StringComparison.Ordinal));
			Assert.Contains("public async Task<HospitalMilkUnit?> UnitAsync(BusinessContext ctx, DateTime nowUtc, CancellationToken ct = default)", Bl("HospitalMilkService.cs"));
			Assert.Contains("mask.Name(x.BabyPatientId, x.Name)", Bl("HospitalMilkService.cs"));   // a restricted baby is said by its file number only
		}

		// ---------------- the words ----------------

		[Fact]
		public void Every_refusal_and_label_is_in_the_three_languages()
		{
			var keys = typeof(HospitalMilkRules).GetFields().Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!)
				.Where(s => s.Contains(' ')).ToList();
			Assert.True(keys.Count >= 20, "the refusals were not found");
			keys.AddRange(new[] { "bsk:HumanMilk", "emram-short:HumanMilk", "emram-missing:HumanMilk", "milk:Fridge", "milk:Frozen", "milk:Thawed", "Milk bag label", "Fed without the scan", "Milk storage hours" });
			foreach (var l in new[] { "ar", "en", "fr" })
			{
				var resx = Read("CrossBuy", "Resources", "HospitalResources." + l + ".resx");
				foreach (var k in keys) Assert.Contains("<data name=\"" + k.Replace("&", "&amp;") + "\"", resx);
			}
		}
	}
}
