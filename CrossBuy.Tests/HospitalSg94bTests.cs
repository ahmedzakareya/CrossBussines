using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg94b (SQL-178) - an emergency visit's urgent and STAT orders leave at once (case seven, step f).
	//   · a visit note's test or scan carries a priority; Urgent and STAT only on an emergency visit's note, refused in red
	//     under the line otherwise, and only a test or a scan takes one;
	//   · an emergency Urgent/STAT line is released to the lab or radiology when the note is saved; it stays on the note
	//     (taking it off the draft is refused under the line) and the bill takes it at signing, once;
	//   · the lab and radiology queues take a released line with its priority, before the signature;
	//   · a company setting, off by default, starts a new emergency order as STAT from a chosen triage level;
	//   · Primary's pin (1): an emergency visit does not close while its note is unsigned - a released order never sits on
	//     a closed visit with no bill (HospitalEmergencyRules.NoteRefusal, batch 2b; no code change).
	// Pure rules and source pins; no database.
	// ==========================================================================================
	public class HospitalSg94bTests
	{
		static string Root => TestSourceRoot.Find();
		static string Read(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root }.Concat(p).ToArray()));
		static string Bl(string f) => Read("CrossBuy", "BL", "Hospital", f);
		static string Sql => Read("CrossBuy", "deploy", "sql", "hospital_er_order_priority.sql");

		// ---------------- the rules ----------------

		[Theory]
		[InlineData(HospitalServiceCategories.Lab, HospitalLabPriority.Routine, false, null)]
		[InlineData(HospitalServiceCategories.Lab, HospitalLabPriority.Stat, true, null)]
		[InlineData(HospitalServiceCategories.Radiology, HospitalLabPriority.Urgent, true, null)]
		[InlineData(HospitalServiceCategories.Lab, HospitalLabPriority.Stat, false, HospitalErOrderRules.ErOnly)]
		[InlineData(HospitalServiceCategories.Radiology, HospitalLabPriority.Urgent, false, HospitalErOrderRules.ErOnly)]
		[InlineData(HospitalServiceCategories.Procedure, HospitalLabPriority.Stat, true, HospitalErOrderRules.TestsOnly)]
		[InlineData(HospitalServiceCategories.Procedure, HospitalLabPriority.Routine, false, null)]
		[InlineData(HospitalServiceCategories.Lab, "Soon", true, "Choose the priority")]
		public void Urgent_and_stat_are_for_an_emergency_test_or_scan(string category, string priority, bool emergency, string? refusal) =>
			Assert.Equal(refusal, HospitalErOrderRules.PriorityRefusal(category, priority, emergency));

		[Fact]
		public void Only_an_emergency_urgent_or_stat_line_leaves_on_save()
		{
			Assert.True(HospitalErOrderRules.ReleasesOnSave(true, HospitalLabPriority.Stat));
			Assert.True(HospitalErOrderRules.ReleasesOnSave(true, HospitalLabPriority.Urgent));
			Assert.False(HospitalErOrderRules.ReleasesOnSave(true, HospitalLabPriority.Routine));
			Assert.False(HospitalErOrderRules.ReleasesOnSave(false, HospitalLabPriority.Stat));
		}

		[Fact]
		public void A_missing_priority_is_routine()
		{
			Assert.Equal(HospitalLabPriority.Routine, HospitalErOrderRules.Priority(null, 10));
			Assert.Equal(HospitalLabPriority.Routine, HospitalErOrderRules.Priority(new Dictionary<int, string> { [20] = "Stat" }, 10));
			Assert.Equal(HospitalLabPriority.Stat, HospitalErOrderRules.Priority(new Dictionary<int, string> { [10] = " Stat " }, 10));
		}

		[Fact]
		public void A_released_line_cannot_leave_the_draft()
		{
			var cbc = new HospitalEncounterOrder { ServiceId = 10, Name = "صورة دم كاملة", NameEn = "Complete blood count", ReleasedAt = DateTime.UtcNow, Priority = HospitalLabPriority.Stat };
			Assert.Empty(HospitalErOrderRules.Dropped(new[] { cbc }, new List<int> { 10, 20 }));
			Assert.Same(cbc, Assert.Single(HospitalErOrderRules.Dropped(new[] { cbc }, new List<int> { 20 })));
		}

		[Theory]
		[InlineData(1, null, HospitalLabPriority.Routine)]   // off: every order starts routine
		[InlineData(1, (byte)2, HospitalLabPriority.Stat)]
		[InlineData(2, (byte)2, HospitalLabPriority.Stat)]
		[InlineData(3, (byte)2, HospitalLabPriority.Routine)]
		[InlineData(null, (byte)2, HospitalLabPriority.Routine)]   // not triaged yet
		public void The_setting_starts_an_urgent_enough_emergency_order_as_stat(int? esi, byte? statFromEsi, string expected) =>
			Assert.Equal(expected, HospitalErOrderRules.DefaultPriority(esi, statFromEsi));

		[Fact]
		public void The_setting_is_off_by_default_and_takes_1_to_5()
		{
			Assert.Null(new HospitalBillingSettings().ErStatFromEsi);
			Assert.Null(HospitalErOrderRules.EsiRefusal(null));
			Assert.Null(HospitalErOrderRules.EsiRefusal(1));
			Assert.Null(HospitalErOrderRules.EsiRefusal(5));
			Assert.Equal(HospitalErOrderRules.EsiRange, HospitalErOrderRules.EsiRefusal(0));
			Assert.Equal(HospitalErOrderRules.EsiRange, HospitalErOrderRules.EsiRefusal(6));
			Assert.Equal(HospitalLabPriority.Routine, new HospitalEncounterOrder().Priority);
			Assert.Null(new HospitalEncounterOrder().ReleasedAt);
		}

		/// Primary's pin (1): the visit does not close over an unsigned note, so a released order is always billed at the
		/// note's signature before the visit can close.
		[Fact]
		public void An_emergency_visit_does_not_close_over_an_unsigned_note()
		{
			Assert.NotNull(HospitalEmergencyRules.NoteRefusal(hasEncounter: true, signed: false));
			Assert.Null(HospitalEmergencyRules.NoteRefusal(hasEncounter: true, signed: true));
			var close = Bl("HospitalEmergencyService.cs");
			Assert.Contains("HospitalEmergencyRules.NoteRefusal(noteStatus != null, noteStatus == HospitalEncounterStatus.Signed)", close, StringComparison.Ordinal);
			// «left without being seen» is only for a patient no doctor saw - before there is a note to release from
			Assert.NotNull(HospitalEmergencyRules.CloseRefusal(HospitalErStage.Treatment, true, HospitalErOutcome.LeftWithoutBeingSeen));
		}

		// ---------------- the code that applies them ----------------

		[Fact]
		public void The_note_keeps_released_lines_and_bills_every_line_once()
		{
			var s = Bl("HospitalConsultationService.cs");
			Assert.Contains("o.EncounterId == e.ID && o.ReleasedAt == null).ToListAsync(ct));   // sg94b: a sent line stays", s, StringComparison.Ordinal);
			Assert.Contains("HospitalResult.FailAt(\"order:\" + gone.ServiceId, HospitalErOrderRules.AlreadySent", s, StringComparison.Ordinal);
			Assert.Contains("return HospitalResult.FailAt(\"order:\" + s.ID, bad);", s, StringComparison.Ordinal);
			Assert.Contains("var newRows = ordered.Where(s => !sentIds.Contains(s.ID))", s, StringComparison.Ordinal);
			Assert.Contains("ReleasedAt = HospitalErOrderRules.ReleasesOnSave(emergency, p) ? now : null", s, StringComparison.Ordinal);
			Assert.Contains("var orderRows = released.Concat(newRows).ToList();", s, StringComparison.Ordinal);
			Assert.Contains("await _billing.AddEncounterChargesAsync(ctx, e, orderRows, employeeId, now, ct);", s, StringComparison.Ordinal);
		}

		[Theory]
		[InlineData("HospitalLabService.cs", "HospitalServiceCategories.Lab")]
		[InlineData("HospitalRadiologyService.cs", "HospitalServiceCategories.Radiology")]
		public void A_queue_takes_a_released_line_with_its_priority(string file, string category)
		{
			var s = Bl(file);
			Assert.Contains("o.Category == " + category + " && (e.Status == HospitalEncounterStatus.Signed || o.ReleasedAt != null)", s, StringComparison.Ordinal);
			Assert.Contains("Priority = p.o.Priority", s, StringComparison.Ordinal);
			Assert.Contains("OrderedAt = p.SignedAt ?? p.o.ReleasedAt ?? DateTime.UtcNow", s, StringComparison.Ordinal);
			Assert.DoesNotContain("Priority = HospitalLabPriority.Routine, Status = HospitalLabStatus.Ordered, OrderedAt = p.SignedAt", s, StringComparison.Ordinal);
		}

		[Fact]
		public void Saving_the_note_fills_the_queues_and_the_screen_shows_the_priority()
		{
			var c = Read("CrossBuy", "Controllers", "HospitalController.Consultation.cs");
			Assert.Contains("if (saved.Ok) await VisitQueuesAsync(ctx, ct);", c, StringComparison.Ordinal);
			Assert.Contains("HospitalErOrderRules.DefaultPriority(erEsi.Esi, statFrom)", c, StringComparison.Ordinal);
			var v = Read("CrossBuy", "Views", "Hospital", "Consult.cshtml");
			Assert.Contains("data-order-prio=", v, StringComparison.Ordinal);
			Assert.Contains("orderPriorities: orders.reduce(", v, StringComparison.Ordinal);
			Assert.Contains("(canEdit && !o.sent ? trash('data-order-remove', i) : '')", v, StringComparison.Ordinal);
			Assert.Contains("if (!orderError(res) && !fieldError(res.key", v, StringComparison.Ordinal);
			Assert.DoesNotContain("alert(", v.Replace("clinical_alert", ""), StringComparison.Ordinal);
		}

		[Fact]
		public void The_setting_is_saved_and_refused_under_its_field()
		{
			Assert.Contains("row.ErStatFromEsi = input.ErStatFromEsi;", Bl("HospitalBillingService.cs"), StringComparison.Ordinal);
			Assert.Contains("HospitalErOrderRules.EsiRefusal(input.ErStatFromEsi)", Bl("HospitalBillingService.cs"), StringComparison.Ordinal);
			var v = Read("CrossBuy", "Views", "Hospital", "BillingSettings.cshtml");
			Assert.Contains("name=\"erStatFromEsi\"", v, StringComparison.Ordinal);
			Assert.Contains("'Choose an ESI level from 1 to 5': 'erStatFromEsi'", v, StringComparison.Ordinal);
			Assert.Contains("erStatFromEsi: n('erStatFromEsi')", v, StringComparison.Ordinal);
		}

		// ---------------- the slice ----------------

		[Fact]
		public void The_order_lines_are_read_in_the_types_the_slices_create()
		{
			var model = HospitalSliceParity.Model(HospitalBillingModel.Configure);
			HospitalSliceParity.ColumnsMatch(model, HospitalSliceParity.Slice("hospital_h6_billing.sql") + Environment.NewLine + Sql + Environment.NewLine + HospitalSliceParity.Slice("hospital_order_cancel.sql"), typeof(HospitalEncounterOrder), "HospitalEncounterOrders");
			var esi = model.FindEntityType(typeof(HospitalBillingSettings))!.FindProperty(nameof(HospitalBillingSettings.ErStatFromEsi))!;
			Assert.Equal((typeof(byte?), true), (esi.ClrType, esi.IsNullable));
			Assert.Contains("ADD ErStatFromEsi tinyint NULL", Sql, StringComparison.Ordinal);
			var prio = model.FindEntityType(typeof(HospitalEncounterOrder))!.FindProperty(nameof(HospitalEncounterOrder.Priority))!;
			Assert.Equal(10, prio.GetMaxLength());
		}

		[Fact]
		public void The_slice_checks_what_it_writes_and_is_registered()
		{
			Assert.Contains("ADD Priority nvarchar(10) NOT NULL CONSTRAINT DF_HospitalEncounterOrders_Priority DEFAULT N'Routine'", Sql, StringComparison.Ordinal);
			Assert.Contains("CHECK (Priority IN (N''Routine'', N''Urgent'', N''Stat''))", Sql, StringComparison.Ordinal);
			Assert.Contains("CHECK (ReleasedAt IS NULL OR Priority <> N''Routine'')", Sql, StringComparison.Ordinal);
			Assert.Contains("CHECK (ErStatFromEsi IS NULL OR ErStatFromEsi BETWEEN 1 AND 5)", Sql, StringComparison.Ordinal);
			Assert.Contains("THROW 53695,", Sql, StringComparison.Ordinal);
			Assert.Contains("THROW 53696, 'hospital_er_order_priority.sql did not read back as written.'", Sql, StringComparison.Ordinal);
			Assert.DoesNotContain("CREATE TRIGGER", Sql, StringComparison.OrdinalIgnoreCase);
			Assert.True(Sql.All(ch => ch < 128) && !Sql.Contains('\r'), "the slice is ASCII and LF");
			var reg = Read("governance", "registry", "sql-slices.json");
			Assert.Contains("\"sliceId\": \"SQL-178\",\n      \"slice\": \"hospital_er_order_priority.sql\"", reg.Replace("\r\n", "\n"), StringComparison.Ordinal);
		}

		[Theory]
		[InlineData("HospitalResources.resx")]
		[InlineData("HospitalResources.ar.resx")]
		[InlineData("HospitalResources.en.resx")]
		[InlineData("HospitalResources.fr.resx")]
		public void The_new_sentences_exist_in_every_language(string file)
		{
			var names = Regex.Matches(Read("CrossBuy", "Resources", file), "<data name=\"([^\"]*)\"").Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value)).ToHashSet(StringComparer.Ordinal);
			foreach (var k in new[] { HospitalErOrderRules.ErOnly, HospitalErOrderRules.TestsOnly, HospitalErOrderRules.AlreadySent, HospitalErOrderRules.EsiRange,
				"Sent to the department", "Emergency orders", "A new test or scan starts as STAT for", "No one: every order starts as routine", "Choose the priority", "Routine", "Urgent", "Priority" })
				Assert.True(names.Contains(k), file + " misses: " + k);
		}
	}
}
