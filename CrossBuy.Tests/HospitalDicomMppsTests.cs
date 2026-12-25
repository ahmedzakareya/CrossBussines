using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using FellowOakDicom;
using FellowOakDicom.Network;
using FellowOakDicom.Network.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CrossBuy.Tests
{
	// SQL-165 (p114): an imaging machine reports an exam's start and end (DICOM MPPS). DATABASE-FREE: the decisions are
	// pure; the port runs for real on loopback with a real fo-dicom sender, but the recording is a stub; the source and
	// the slice are read as text.
	public class HospitalDicomMppsTests
	{
		const string Own = "CROSSBUSINESS", Ct = "CT-ROOM-1";
		static readonly HospitalMppsMessage Start = new("IN PROGRESS", "RAD-1", "MRN-1", null, null, null, null, null, null);
		static HospitalMppsMessage With(string? state) => Start with { State = state };

		// ---- what a message says ----

		[Fact]
		public void A_message_is_read_from_its_data_set()
		{
			var ds = new DicomDataset
			{
				{ DicomTag.PerformedProcedureStepStatus, "DISCONTINUED" },
				{ DicomTag.PatientID, "MRN-100003" },
				{ DicomTag.PerformedProcedureStepStartDate, "20261225" }, { DicomTag.PerformedProcedureStepStartTime, "101500" },
				{ DicomTag.PerformedProcedureStepEndDate, "20261225" }, { DicomTag.PerformedProcedureStepEndTime, "1032" },
				{ DicomTag.ScheduledStepAttributesSequence, new DicomDataset { { DicomTag.AccessionNumber, "RAD-000123" } } },
				{ DicomTag.PerformedSeriesSequence,
					new DicomDataset { { DicomTag.ReferencedImageSequence, new DicomDataset(), new DicomDataset() } },
					new DicomDataset { { DicomTag.ReferencedImageSequence, new DicomDataset() } } },
				{ DicomTag.PerformedProcedureStepDiscontinuationReasonCodeSequence, new DicomDataset { { DicomTag.CodeValue, "110514" }, { DicomTag.CodeMeaning, "Incorrect worklist entry selected" } } },
			};
			var m = HospitalDicomMppsRules.Read(ds);
			Assert.Equal(("DISCONTINUED", "RAD-000123", "MRN-100003", 2, 3, "110514", "Incorrect worklist entry selected"),
				(m.State, m.Accession, m.PatientId, m.Series, m.Images, m.ReasonCode, m.ReasonText));
			Assert.Equal(new DateTime(2026, 12, 25, 10, 15, 0, DateTimeKind.Local).ToUniversalTime(), m.StartedAt);
			Assert.Equal(new DateTime(2026, 12, 25, 10, 32, 0, DateTimeKind.Local).ToUniversalTime(), m.EndedAt);
			Assert.Null(HospitalDicomMppsRules.Read(new DicomDataset()).Series);   // no series said: unknown, not 0
			Assert.Null(HospitalDicomMppsRules.When("2026-12-25", "10"));
		}

		[Fact]
		public void The_three_DICOM_statuses_map_and_anything_else_does_not()
		{
			Assert.Equal(HospitalRadMppsState.InProgress, HospitalDicomMppsRules.State("IN PROGRESS"));
			Assert.Equal(HospitalRadMppsState.Completed, HospitalDicomMppsRules.State(" completed "));
			Assert.Equal(HospitalRadMppsState.Discontinued, HospitalDicomMppsRules.State("DISCONTINUED"));
			Assert.Null(HospitalDicomMppsRules.State("PAUSED"));
			Assert.Null(HospitalDicomMppsRules.State(null));
		}

		// ---- a start (N-CREATE) ----

		[Fact]
		public void A_start_is_refused_without_creating_anything_when_it_names_no_open_order()
		{
			var d = HospitalDicomMppsRules.Create(With("COMPLETED"), HospitalRadStatus.Arrived, true, false, true);
			Assert.Equal((0x0106, HospitalDicomMppsRules.NotStarted, (string?)null), (d.Answer.Status.Code, d.Answer.Error, d.State));
			d = HospitalDicomMppsRules.Create(Start with { Accession = null }, HospitalRadStatus.Arrived, true, false, true);
			Assert.Equal((0x0106, HospitalDicomMppsRules.NoAccession), (d.Answer.Status.Code, d.Answer.Error));
			d = HospitalDicomMppsRules.Create(Start, HospitalRadStatus.Arrived, true, true, true);
			Assert.Equal((0x0111, (string?)null), (d.Answer.Status.Code, d.State));
			d = HospitalDicomMppsRules.Create(Start, null, true, false, true);   // no order: never made, nothing kept
			Assert.Equal((0x0110, HospitalDicomMppsRules.NoOrder, (string?)null, false), (d.Answer.Status.Code, d.Answer.Error, d.State, d.KeepRefusal));
		}

		[Theory]
		[InlineData(HospitalRadStatus.Reporting)]
		[InlineData(HospitalRadStatus.Signed)]
		public void A_start_on_an_order_being_reported_or_signed_is_refused_and_kept_on_it(string status)
		{
			var d = HospitalDicomMppsRules.Create(Start, status, true, false, true);
			Assert.Equal((0x0110, HospitalDicomMppsRules.PastScan, HospitalRadMppsState.Refused, HospitalMppsMove.None, true),
				(d.Answer.Status.Code, d.Answer.Error, d.State, d.Move, d.KeepRefusal));
		}

		[Fact]
		public void A_start_for_another_patient_is_refused_and_kept()
		{
			var d = HospitalDicomMppsRules.Create(Start, HospitalRadStatus.Arrived, false, false, true);
			Assert.Equal((0x0110, HospitalDicomMppsRules.OtherPatient, HospitalRadMppsState.Refused, HospitalMppsMove.None), (d.Answer.Status.Code, d.Answer.Error, d.State, d.Move));
		}

		[Theory]
		[InlineData(HospitalRadStatus.Scheduled, true, HospitalMppsMove.Start)]
		[InlineData(HospitalRadStatus.Arrived, true, HospitalMppsMove.Start)]
		[InlineData(HospitalRadStatus.Scanning, true, HospitalMppsMove.None)]   // the radiographer started it already
		[InlineData(HospitalRadStatus.Arrived, false, HospitalMppsMove.None)]   // the setting off: today's behaviour
		[InlineData(HospitalRadStatus.Scheduled, false, HospitalMppsMove.None)]
		public void A_start_moves_the_order_only_when_the_setting_says_so(string status, bool startsScan, HospitalMppsMove move)
		{
			var d = HospitalDicomMppsRules.Create(Start, status, true, false, startsScan);
			Assert.True(d.Answer.Ok);
			Assert.Equal((HospitalRadMppsState.InProgress, move), (d.State, d.Move));
		}

		[Theory]
		[InlineData(true, HospitalRadStatus.Arrived, true)]
		[InlineData(true, HospitalRadStatus.Scheduled, true)]
		[InlineData(false, HospitalRadStatus.Arrived, false)]   // the setting off: nothing would move, nothing to say
		[InlineData(true, HospitalRadStatus.Scanning, false)]
		public void A_start_naming_no_patient_is_kept_but_never_moves_the_order(bool startsScan, string status, bool noted)
		{
			var d = HospitalDicomMppsRules.Create(Start with { PatientId = null }, status, null, false, startsScan);
			Assert.True(d.Answer.Ok);
			Assert.Equal((HospitalRadMppsState.InProgress, HospitalMppsMove.None, false), (d.State, d.Move, d.KeepRefusal));
			Assert.Equal(noted ? HospitalDicomMppsRules.NotMoved + HospitalDicomMppsRules.NoPatient : null, d.Note);
		}

		[Theory]
		[InlineData(null, null, HospitalRadStatus.Scheduled, null, HospitalDicomMppsRules.NoRoom)]
		[InlineData("CT-1", null, HospitalRadStatus.Scheduled, null, HospitalDicomMppsRules.UnknownRoom)]
		[InlineData("CT-1", 4, HospitalRadStatus.Arrived, 5, HospitalDicomMppsRules.OtherRoom)]   // waiting in another room: not taken over
		[InlineData("CT-1", 4, HospitalRadStatus.Arrived, 4, null)]
		[InlineData("CT-1", 4, HospitalRadStatus.Scheduled, null, null)]   // arrives in the machine's room
		public void A_machine_moves_an_order_only_into_its_own_room(string? deviceRoom, int? roomId, string status, int? orderRoom, string? why)
			=> Assert.Equal(why, HospitalDicomMppsRules.RoomRefusal(deviceRoom, roomId, status, orderRoom));

		[Fact]
		public void A_device_room_is_trimmed_and_a_long_one_refuses_the_port()
		{
			HospitalDicomStoreOptions O(string? room) => new() { Port = 11113, Bind = "127.0.0.1", AeTitle = Own, Devices = new() { new() { CallingAe = Ct, Interface = "I", Key = "k", Room = room } } };
			Assert.Equal("CT-1", HospitalDicomStoreRules.Validate(O("  CT-1 ")).Ok!.Devices[0].Room);
			Assert.Null(HospitalDicomStoreRules.Validate(O("  ")).Ok!.Devices[0].Room);
			var (ok, why) = HospitalDicomStoreRules.Validate(O(new string('R', 21)));
			Assert.Null(ok);
			Assert.Contains("longer than 20", why);
		}

		[Fact]
		public void The_first_refusal_stays_on_the_step()
		{
			// the service writes a refusal only on a step that has none: a later one is in the interface log only (pinned in the source)
			var src = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "BL", "Hospital", "HospitalDicomMpps.cs"));
			var set = src[src.IndexOf("public async Task<HospitalMppsOutcome> SetAsync", StringComparison.Ordinal)..src.IndexOf("public Task<List<HospitalRadPerformedStep>> OfOrderAsync", StringComparison.Ordinal)];
			Assert.Equal(2, Regex.Matches(set, @"step\.Refusal == null").Count);
			Assert.Equal(2, Regex.Matches(set, @"step\.Refusal = ").Count);
		}

		// ---- an update (N-SET) ----

		[Fact]
		public void An_update_of_an_unknown_refused_foreign_or_finished_step_is_refused()
		{
			var c = With("COMPLETED");
			var d = HospitalDicomMppsRules.Set(c, null, null, Ct, false, "", true, true);
			Assert.Equal((0x0112, false), (d.Answer.Status.Code, d.KeepRefusal));
			d = HospitalDicomMppsRules.Set(c, HospitalRadMppsState.Refused, Ct, Ct, false, HospitalRadStatus.Signed, true, true);
			Assert.Equal((0x0110, HospitalDicomMppsRules.StartRefused), (d.Answer.Status.Code, d.Answer.Error));   // B1b: the step exists; its start was refused
			d = HospitalDicomMppsRules.Set(c, HospitalRadMppsState.InProgress, Ct, "XR-ROOM-2", true, HospitalRadStatus.Scanning, true, true);
			Assert.Equal((0x0110, HospitalDicomMppsRules.OtherDevice, true, HospitalMppsMove.None), (d.Answer.Status.Code, d.Answer.Error, d.KeepRefusal, d.Move));
			foreach (var done in new[] { HospitalRadMppsState.Completed, HospitalRadMppsState.Discontinued })
			{
				d = HospitalDicomMppsRules.Set(c, done, Ct, Ct, true, HospitalRadStatus.Scanning, true, true);
				Assert.Equal((0xA710, HospitalDicomMppsRules.Final, true, HospitalMppsMove.None), (d.Answer.Status.Code, d.Answer.Error, d.KeepRefusal, d.Move));
			}
			d = HospitalDicomMppsRules.Set(With("PAUSED"), HospitalRadMppsState.InProgress, Ct, Ct, true, HospitalRadStatus.Scanning, true, true);
			Assert.Equal((0x0106, HospitalDicomMppsRules.BadState), (d.Answer.Status.Code, d.Answer.Error));
		}

		[Theory]
		// COMPLETED ends only a scan this step started, with the setting on
		[InlineData("COMPLETED", true, HospitalRadStatus.Scanning, true, false, HospitalMppsMove.End)]
		[InlineData("COMPLETED", false, HospitalRadStatus.Scanning, true, false, HospitalMppsMove.None)]
		[InlineData("COMPLETED", true, HospitalRadStatus.Scanning, false, false, HospitalMppsMove.None)]
		// never backwards: the radiographer ended or the doctor signed already
		[InlineData("COMPLETED", true, HospitalRadStatus.Reporting, true, true, HospitalMppsMove.None)]
		[InlineData("DISCONTINUED", true, HospitalRadStatus.Reporting, true, true, HospitalMppsMove.None)]
		[InlineData("DISCONTINUED", true, HospitalRadStatus.Signed, true, true, HospitalMppsMove.None)]
		// DISCONTINUED returns to waiting only with its own setting, and only an order this step moved
		[InlineData("DISCONTINUED", true, HospitalRadStatus.Scanning, true, true, HospitalMppsMove.Return)]
		[InlineData("DISCONTINUED", true, HospitalRadStatus.Scanning, true, false, HospitalMppsMove.None)]
		[InlineData("DISCONTINUED", false, HospitalRadStatus.Scanning, true, true, HospitalMppsMove.None)]
		[InlineData(null, true, HospitalRadStatus.Scanning, true, true, HospitalMppsMove.None)]   // an update without a status: still in progress
		public void An_update_moves_the_order_forward_only(string? state, bool moved, string order, bool startsScan, bool returns, HospitalMppsMove move)
		{
			var d = HospitalDicomMppsRules.Set(With(state), HospitalRadMppsState.InProgress, Ct, "ct-room-1", moved, order, startsScan, returns);
			Assert.True(d.Answer.Ok);
			Assert.Equal(move, d.Move);
			Assert.Equal(HospitalDicomMppsRules.State(state) ?? HospitalRadMppsState.InProgress, d.State);
		}

		// ---- the port for real ----

		sealed class Stub
		{
			public readonly ConcurrentQueue<(string Ae, bool Create, string Sop, string? State)> Calls = new();
			public Task<HospitalMppsOutcome> Mpps(HospitalDicomStoreDevice d, bool create, string sop, DicomDataset? ds, CancellationToken ct)
			{
				var m = HospitalDicomMppsRules.Read(ds);
				Calls.Enqueue((d.CallingAe, create, sop, m.State));
				if (m.Accession == "SIGNED-1") return Task.FromResult(new HospitalMppsOutcome(DicomStatus.ProcessingFailure, HospitalDicomMppsRules.PastScan));
				if (!create && sop.EndsWith(".9")) return Task.FromResult(new HospitalMppsOutcome(HospitalDicomMppsRules.MayNoLongerBeUpdated, HospitalDicomMppsRules.Final));
				return Task.FromResult(HospitalMppsOutcome.Success);
			}
			public Task<HospitalDicomStoreOutcome> File(HospitalDicomStoreDevice d, DicomFile f, CancellationToken ct) => Task.FromResult(new HospitalDicomStoreOutcome(true, null));
		}

		// an OS-chosen (ephemeral) loopback port, never the application's store port or the device test receiver's 2576
		static int FreePort()
		{
			var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); var p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop();
			Assert.NotEqual(2576, p); Assert.NotEqual(11113, p);
			return p;
		}

		static async Task<IDicomServer> Listen(int port, Stub stub, bool mpps = true)
		{
			HospitalDicomSetup.Ensure();
			var o = HospitalDicomStoreRules.Validate(new HospitalDicomStoreOptions
			{
				Port = port, Bind = "127.0.0.1", AeTitle = Own, Devices = new() { new() { CallingAe = Ct, Interface = "PACS-SIM-CT", Key = "k" } },
			}).Ok!;
			var server = DicomServerFactory.Create<HospitalDicomStoreScp>("127.0.0.1", port, userState: new HospitalDicomStoreState(o, stub.File, NullLogger.Instance, mpps ? stub.Mpps : null));
			for (var i = 0; i < 50 && !server.IsListening; i++) await Task.Delay(100);
			Assert.True(server.IsListening);
			return server;
		}

		static DicomDataset Step(string status, string accession) => new()
		{
			{ DicomTag.PerformedProcedureStepStatus, status },
			{ DicomTag.PatientID, "MRN-1" },
			{ DicomTag.ScheduledStepAttributesSequence, new DicomDataset { { DicomTag.AccessionNumber, accession } } },
		};

		static Task<List<(ushort Code, string? Comment)>> Send(int port, params DicomRequest[] requests) => SendAs(port, Ct, Own, requests);

		static async Task<List<(ushort Code, string? Comment)>> SendAs(int port, string callingAe, string calledAe, params DicomRequest[] requests)
		{
			var answers = new List<(ushort, string?)>();
			var client = DicomClientFactory.Create("127.0.0.1", port, false, callingAe, calledAe);
			foreach (var rq in requests)
			{
				var i = answers.Count;
				lock (answers) answers.Add((0xFFFF, null));
				void Got(DicomResponse rs) { lock (answers) answers[i] = (rs.Status.Code, rs.Command.GetSingleValueOrDefault<string?>(DicomTag.ErrorComment, null)); }
				if (rq is DicomNCreateRequest c) c.OnResponseReceived = (_, rs) => Got(rs);
				if (rq is DicomNSetRequest s) s.OnResponseReceived = (_, rs) => Got(rs);
				await client.AddRequestAsync(rq);
			}
			await client.SendAsync();
			return answers;
		}

		static DicomNCreateRequest Create(string uid, DicomDataset ds) => new(DicomUID.ModalityPerformedProcedureStep, new DicomUID(uid, "step", DicomUidType.SOPInstance)) { Dataset = ds };
		static DicomNSetRequest Update(string uid, DicomDataset ds) => new(DicomUID.ModalityPerformedProcedureStep, new DicomUID(uid, "step", DicomUidType.SOPInstance)) { Dataset = ds };

		[Fact]
		public async Task A_device_starts_and_completes_a_step_and_each_answer_carries_its_status()
		{
			var port = FreePort(); var stub = new Stub();
			using var server = await Listen(port, stub);
			var a = await Send(port,
				Create("1.2.826.0.1.3680043.10.1.1", Step("IN PROGRESS", "RAD-1")),
				Update("1.2.826.0.1.3680043.10.1.1", Step("COMPLETED", "RAD-1")),
				Create("1.2.826.0.1.3680043.10.1.2", Step("IN PROGRESS", "SIGNED-1")),
				Update("1.2.826.0.1.3680043.10.1.9", Step("COMPLETED", "RAD-1")));
			Assert.Equal(new (ushort, string?)[] { (0x0000, null), (0x0000, null), (0x0110, HospitalDicomMppsRules.PastScan), (0xA710, HospitalDicomMppsRules.Final) }, a);
			var calls = stub.Calls.ToList();
			Assert.Equal(4, calls.Count);
			Assert.All(calls, c => Assert.Equal(Ct, c.Ae));
			Assert.Equal((true, "1.2.826.0.1.3680043.10.1.1", "IN PROGRESS"), (calls[0].Create, calls[0].Sop, calls[0].State));
			Assert.Equal((false, "1.2.826.0.1.3680043.10.1.1", "COMPLETED"), (calls[1].Create, calls[1].Sop, calls[1].State));
		}

		[Fact]
		public async Task A_port_with_no_step_recorder_refuses_the_step_and_another_SOP_class_is_not_heard()
		{
			var port = FreePort(); var stub = new Stub();
			using var server = await Listen(port, stub, mpps: false);
			var a = Assert.Single(await Send(port, Create("1.2.826.0.1.3680043.10.1.3", Step("IN PROGRESS", "RAD-1"))));
			Assert.Equal(((ushort)0x0110, HospitalDicomMppsRules.Clip(HospitalDicomMppsRules.NotOpen, 64)!.TrimEnd()), a);   // an Error Comment is a DICOM LO: 64 characters, trailing spaces dropped
			Assert.Empty(stub.Calls);
			Assert.True(HospitalDicomStoreRules.Accepts(DicomUID.ModalityPerformedProcedureStep));
			Assert.False(HospitalDicomStoreRules.Accepts(DicomUID.ModalityPerformedProcedureStepRetrieve));
		}

		[Fact]
		public async Task MPPS_does_not_widen_the_port_an_unknown_machine_or_a_wrong_called_AE_is_refused_before_any_step()
		{
			var port = FreePort(); var stub = new Stub();
			using var server = await Listen(port, stub);
			var unknown = await Assert.ThrowsAsync<DicomAssociationRejectedException>(() =>
				SendAs(port, "CT-ROOM-9", Own, Create("1.2.826.0.1.3680043.10.1.4", Step("IN PROGRESS", "RAD-1"))));
			Assert.Equal(DicomRejectReason.CallingAENotRecognized, unknown.RejectReason);
			var update = await Assert.ThrowsAsync<DicomAssociationRejectedException>(() =>
				SendAs(port, "CT-ROOM-9", Own, Update("1.2.826.0.1.3680043.10.1.1", Step("COMPLETED", "RAD-1"))));
			Assert.Equal(DicomRejectReason.CallingAENotRecognized, update.RejectReason);
			var called = await Assert.ThrowsAsync<DicomAssociationRejectedException>(() =>
				SendAs(port, Ct, "OTHER-PACS", Create("1.2.826.0.1.3680043.10.1.5", Step("IN PROGRESS", "RAD-1"))));
			Assert.Equal(DicomRejectReason.CalledAENotRecognized, called.RejectReason);
			Assert.Empty(stub.Calls);   // nothing reached the recorder
		}

		// ---- B2: how the order shows a step ----

		[Fact]
		public void A_kept_refusal_reads_as_a_key_and_its_value()
		{
			Assert.Equal((HospitalDicomMppsRules.NotMovedShown, HospitalDicomMppsRules.OtherRoom, true),
				HospitalDicomMppsRules.Shown(HospitalDicomMppsRules.NotMoved + HospitalDicomMppsRules.OtherRoom));
			Assert.Equal((HospitalDicomMppsRules.OtherDeviceShown, "XR-ROOM-2", false), HospitalDicomMppsRules.Shown(HospitalDicomMppsRules.OtherDevice + " (XR-ROOM-2)"));
			Assert.Equal((HospitalDicomMppsRules.PastScan, (string?)null, false), HospitalDicomMppsRules.Shown(HospitalDicomMppsRules.PastScan));
			Assert.True(HospitalDicomMppsRules.Missing(3, 2));
			Assert.False(HospitalDicomMppsRules.Missing(3, 3));
			Assert.False(HospitalDicomMppsRules.Missing(null, 0));   // the machine has not said: nothing is missing
		}

		[Fact]
		public void Every_sentence_the_order_card_can_show_has_its_four_translations()
		{
			// what is kept on a step and shown on the order, the states, the trail's machine line, and what the radiology steps refuse with
			var keys = new[] { HospitalDicomMppsRules.PastScan, HospitalDicomMppsRules.OtherPatient, HospitalDicomMppsRules.Final, HospitalDicomMppsRules.StartRefused,
				HospitalDicomMppsRules.BadState, HospitalDicomMppsRules.NotMovedShown, HospitalDicomMppsRules.OtherDeviceShown,
				HospitalDicomMppsRules.NoPatient, HospitalDicomMppsRules.NoRoom, HospitalDicomMppsRules.UnknownRoom, HospitalDicomMppsRules.OtherRoom,
				"forbidden", "not_found", "Returned to waiting", "Machine {0}", "Reason the machine gave: {0}",
				"Mark the patient arrived before scanning", "This room is in maintenance", "The room is scanning another patient", "The scan has not started",
				"The patient has already arrived", "Choose a working room of this exam's modality", "No working room does this modality. Add one in radiology setup, or end its maintenance" }
				.Concat(HospitalRadMppsState.All.Select(st => "mpps:" + st));
			foreach (var suffix in new[] { "", ".en", ".ar", ".fr" })
			{
				var resx = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Resources", "HospitalResources" + suffix + ".resx"));
				foreach (var k in keys) Assert.True(resx.Contains("<data name=\"" + System.Security.SecurityElement.Escape(k).Replace("&apos;", "'") + "\""), "HospitalResources" + suffix + " lacks " + k);
			}
		}

		[Fact]
		public void The_machine_lines_fit_the_event_columns()
		{
			// BusinessEvents.EventType is 80 and DedupKey 120: "<type>:<company>:<order>:step-<row>" at the largest ids
			foreach (var type in new[] { CrossBuy.BL.Platform.Orchestration.HospitalOrderWorkEvents.RadDeviceArrived, CrossBuy.BL.Platform.Orchestration.HospitalOrderWorkEvents.RadDeviceReturned })
			{
				Assert.True(type.Length <= CrossBuy.BL.Platform.BusinessEventTypes.MaxEventTypeLength, type);
				Assert.True($"{type}:{int.MaxValue}:{int.MaxValue}:step-{int.MaxValue}".Length <= 120, type);
			}
			var src = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "BL", "Hospital", "HospitalDicomMpps.cs"));
			Assert.Equal(2, Regex.Matches(src, "\"step-\" \\+ step\\.ID").Count);   // never the step's UID (up to 64 characters)
			Assert.DoesNotContain("deviceStep: sop", src);
		}

		// keys with a {n} placeholder given arguments in the localizer indexer and then read through .Value: the text comes out unformatted
		static List<string> UnformattedKeys(string s)
		{
			var found = new List<string>();
			for (var i = s.IndexOf("T[\"", StringComparison.Ordinal); i >= 0; i = s.IndexOf("T[\"", i + 3, StringComparison.Ordinal))
			{
				if (i > 0 && (char.IsLetterOrDigit(s[i - 1]) || s[i - 1] == '_')) continue;
				var j = i + 3; while (s[j] != '"') j += s[j] == '\\' ? 2 : 1;
				var key = s[(i + 3)..j];
				int k = j + 1, depth = 1; bool inStr = false, args = false;
				while (depth > 0 && k < s.Length)
				{
					var c = s[k];
					if (inStr) { if (c == '\\') k++; else if (c == '"') inStr = false; }
					else if (c == '"') inStr = true;
					else if (c is '[' or '(') depth++;
					else if (c is ']' or ')') depth--;
					else if (c == ',' && depth == 1) args = true;
					k++;
				}
				if (args && Regex.IsMatch(key, @"\{\d\}") && string.CompareOrdinal(s, k, ".Value", 0, 6) == 0) found.Add(key);
			}
			return found;
		}

		[Fact]
		public void The_hospital_views_fill_their_arguments_in()
		{
			// «الجهاز {0}» reached RAD-000017's exam trail on screen (p114 live): the indexer's .Value is the unformatted text; T.GetString(key, args).Value formats.
			// Three peer views carried the trap before this pin; Primary routed them to «hospital». A fix there needs no change here; a new one fails.
			var before = new HashSet<string> { "Calls.cshtml", "DentalLab.cshtml", "DentalOrthoPhotos.cshtml" };
			var bad = new List<string>();
			foreach (var f in Directory.GetFiles(Path.Combine(Root(), "CrossBuy", "Views", "Hospital"), "*.cshtml"))
				foreach (var key in UnformattedKeys(File.ReadAllText(f)))
					if (!before.Contains(Path.GetFileName(f))) bad.Add(Path.GetFileName(f) + ": " + key);
			Assert.Empty(bad);
			// the scanner itself: it catches the trap with one or more arguments, and lets an inner T[..].Value given as an argument pass
			Assert.Equal(new[] { "Machine {0}", "{0} of {1}" }, UnformattedKeys("a T[\"Machine {0}\", x].Value b T[\"{0} of {1}\", y, z].Value"));
			Assert.Empty(UnformattedKeys("T[\"Angle {0}\", T[\"angs:\" + c].Value] T.GetString(\"Machine {0}\", x).Value T[\"Mark {0}\"].Value"));
			var view = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Views", "Hospital", "RadOrder.cshtml"));
			Assert.Equal(2, Regex.Matches(view, @"T\.GetString\(""Machine \{0\}""").Count);
			Assert.Contains("T.GetString(\"Reason the machine gave: {0}\"", view);
		}

		[Fact]
		public void An_order_a_machine_reported_is_never_deleted()
		{
			// B1c: the steps keep their order (a Restrict key). The one place an imaging order is removed - cancelling an
			// inpatient order - refuses first when a machine reported the exam, before the bill line or the order is touched.
			var removes = Directory.GetFiles(Path.Combine(Root(), "CrossBuy"), "*.cs", SearchOption.AllDirectories)
				.Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
				.Where(f => Regex.IsMatch(File.ReadAllText(f), @"HospitalRadOrders\.(Remove|RemoveRange)\(|Set<HospitalRadOrder>\(\)\.(Remove|RemoveRange)\(|HospitalRadOrders[^;]*ExecuteDelete"))
				.Select(Path.GetFileName).OrderBy(x => x).ToList();
			Assert.Equal(new[] { "HospitalInpatientOrderService.cs" }, removes);
			var src = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "BL", "Hospital", "HospitalInpatientOrderService.cs"));
			var cancel = src[src.IndexOf("public async Task<HospitalResult> CancelAsync", StringComparison.Ordinal)..];
			int guard = cancel.IndexOf("Set<HospitalRadPerformedStep>()", StringComparison.Ordinal);
			Assert.True(guard > 0, "CancelAsync does not look for the machine's steps");
			Assert.Contains("x.CompanyId == ctx.CompanyId && x.RadOrderId == ro.ID", cancel[guard..(guard + 200)]);
			Assert.True(guard < cancel.IndexOf("HospitalBillLines.Remove", StringComparison.Ordinal), "the bill line is touched before the steps are checked");
			Assert.True(guard < cancel.IndexOf("HospitalRadOrders.Remove", StringComparison.Ordinal), "the order is removed before the steps are checked");
			// a step that arrives between the check and the save: its key refuses the delete, answered as a refusal (never a 500)
			var body = cancel[..cancel.IndexOf("public async Task<IReadOnlyList<HospitalInpatientOrderRow>> ForAdmissionAsync", StringComparison.Ordinal)];
			Assert.Contains("catch (DbUpdateException) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(\"The change could not be saved\"); }", body);
			foreach (var suffix in new[] { "", ".en", ".ar", ".fr" })
				Assert.Contains("<data name=\"" + HospitalInpatientOrderRules.MachineReported + "\"",
					File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Resources", "HospitalResources" + suffix + ".resx")));
		}

		// ---- tenancy and the slice ----

		static string Root()
		{
			for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
				if (Directory.Exists(Path.Combine(d.FullName, "CrossBuy", "deploy", "sql"))) return d.FullName;
			throw new InvalidOperationException("the repository root was not found");
		}

		[Fact]
		public void Every_query_on_the_steps_names_the_company()
		{
			// no query filter covers hospital tables: each statement that reads or writes a step names CompanyId itself
			var found = 0;
			foreach (var f in Directory.GetFiles(Path.Combine(Root(), "CrossBuy"), "*.cs", SearchOption.AllDirectories))
			{
				if (f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) || f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)) continue;
				var src = File.ReadAllText(f);
				foreach (Match m in Regex.Matches(src, @"Set<HospitalRadPerformedStep>\(\)"))
				{
					var end = src.IndexOf(';', m.Index);
					var statement = src[m.Index..end];
					found++;
					if (statement.Contains(".Add(")) { Assert.Contains("CompanyId = co", src); continue; }   // a new step is given the bound company
					Assert.True(Regex.IsMatch(statement, @"\.Where\(x => x\.CompanyId == co\b|FirstOrDefaultAsync\(x => x\.CompanyId == co\b|AnyAsync\(x => x\.CompanyId == co\b|x\.CompanyId == companyId\b|x\.CompanyId == ctx\.CompanyId\b"),
						Path.GetFileName(f) + ": a query on HospitalRadPerformedSteps does not name the company: " + statement.Trim());
				}
			}
			Assert.True(found >= 5, "expected the step queries, found " + found);
		}

		[Fact]
		public void The_table_and_the_two_settings_match_the_slice()
		{
			var model = HospitalSliceParity.Model(HospitalPacsModel.Configure);
			var s = HospitalSliceParity.Slice("hospital_rad_mpps.sql");
			HospitalSliceParity.NamesItsTable(model, s, typeof(HospitalRadPerformedStep), "HospitalRadPerformedSteps");
			HospitalSliceParity.ColumnsMatch(model, s, typeof(HospitalRadPerformedStep), "HospitalRadPerformedSteps");
			foreach (var st in HospitalRadMppsState.All) Assert.Contains($"N'{st}'", s);
			var e = model.FindEntityType(typeof(HospitalRadPerformedStep))!;
			var fk = Assert.Single(e.GetForeignKeys());
			Assert.Equal(("FK_HospitalRadPerformedSteps_Order", "RadOrderId", typeof(HospitalRadOrder)), (fk.GetConstraintName(), fk.Properties.Single().Name, fk.PrincipalEntityType.ClrType));
			var ux = e.GetIndexes().Single(i => i.GetDatabaseName() == "UX_HospitalRadPerformedSteps_Company_Sop");
			Assert.Equal((true, "CompanyId,SopInstanceUid"), (ux.IsUnique, string.Join(",", ux.Properties.Select(p => p.Name))));
			var settings = model.FindEntityType(typeof(HospitalPacsSettings))!;
			foreach (var c in new[] { nameof(HospitalPacsSettings.MppsStartsScan), nameof(HospitalPacsSettings.MppsDiscontinuedReturns) })
			{
				Assert.True(settings.FindProperty(c)!.IsNullable);
				Assert.Contains($"ADD {c} bit NULL;", s);
			}
		}
	}
}
