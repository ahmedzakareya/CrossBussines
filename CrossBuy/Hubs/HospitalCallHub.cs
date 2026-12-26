using System.Collections.Concurrent;
using System.Security.Claims;
using CrossBuy.BL;
using CrossBuy.BL.Communication;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Chat;
using CrossBuy.Models.Context.Hospital;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Hubs
{
	// ==========================================================================================
	// HOSPITAL H176 — the internal-calls hub (/hubs/calls). It rings, answers, refuses and hangs up, and passes each
	// browser's connection offer and network candidates to the OTHER party of the call only. The media never comes here.
	//
	// IDENTITY AND COMPANY come from the authenticated connection (NameIdentifier → Employee row), never from the client,
	// as ChatHub does: a hub invocation has no HTTP request for the business-context factory to read. Every call id a
	// client sends is checked against the live call it belongs to — a connection that is not one of its two ends gets
	// nothing relayed and learns nothing.
	//
	// PRESENCE AND CALL STATE LIVE IN SQL (SQL-186, p134): a row per connection (PresenceConnections, touched by this
	// process's heartbeat), the call's status, and which connection carries each side of it and since when that side has
	// been away (HospitalCalls / HospitalCallParticipants). "on" while any of their tabs is connected, "busy" while they
	// are in a call or rung, "phone" when only a registered phone can ring. Every read goes through CommPresenceStore;
	// the live-call maps here (_calls, _groups) only route messages to connections. After a restart each tab tells the
	// server which call it is in (Resume); CommPresenceHeartbeat ends what nobody came back to and rings out what rang on
	// a screen that is gone.
	// ==========================================================================================
	[Authorize(AuthenticationSchemes = "Identity.Application," + JwtBearerDefaults.AuthenticationScheme)]
	public sealed partial class HospitalCallHub : Hub
	{
		private sealed class Live
		{
			public int CallId, CompanyId, CallerId, CalleeId;
			public string CallerConn = "";
			public string? CalleeConn;
			public bool Video;
			public object? Offer;   // the ring as sent: a phone woken by push (PushWake) gets it when it connects
		}

		/// The people in a call right now, if this person is one of them — live captions (2026-11-22) reach exactly them.
		/// From SQL (the presence snapshot).
		public static IReadOnlyList<int>? ParticipantsOf(int callId, int employeeId) => CommPresenceStore.MembersOf(callId, employeeId);
		/// A person's own group on this hub (every connection of theirs, web and app).
		public static string EmployeeGroup(int employeeId) => Emp(employeeId);
		/// The company's group on this hub (its presence events).
		public static string CompanyGroup(int companyId) => Co(companyId);
		/// A call the heartbeat ended (CommPresenceHeartbeat): its routing here goes, and a guest in it is told.
		public static void Forget(int callId)
		{
			_calls.TryRemove(callId, out _);
			if (_groups.TryRemove(callId, out _)) GuestsCallEnded(callId);
		}

		/// The call ringing for this person now, if any (the app's push summary shows it as an incoming call).
		public static (int CallId, int CallerId, bool Video)? RingingFor(int employeeId) => CommPresenceStore.RingingFor(employeeId);

		private static readonly ConcurrentDictionary<int, Live> _calls = new();          // call id → live call (routing only)
		// push (owner 2026-11-22): who can be rung on a phone with the app closed — "phone" rather than "off" in presence,
		// so a call to them is offered (it rings through PushWake). Read from the push tokens in SQL with the rest of the
		// presence; the device registration endpoints and PushWake retiring a dead token have it read again.
		public static void SetPhone(int employeeId, bool reachable) => CommPresenceStore.InvalidateAll();
		/// Connections from the mobile app (it connects with ?client=app; PresenceConnections.IsApp): a phone cannot record
		/// a call, so a recording it asks for is recorded by the browser at the other end.
		private Task<bool> IsAppAsync(string? conn) => CommPresenceStore.IsAppAsync(_db, conn);
		public const string NeedsComputer = "Recording needs one side on a computer: a phone cannot record the call";

		/// "busy" also while someone's screen is ringing: a second caller is told at once instead of waiting out the ring.
		/// From SQL (the presence snapshot); the hub rebuilds it (SnapAsync) before deciding on it.
		public static string Presence(int employeeId) => CommPresenceStore.State(employeeId);
		public static int BusyCount(int companyId) => CommPresenceStore.BusyCount(companyId);
		private async Task<PresenceSnapshot> SnapAsync(int companyId)
			=> await CommPresenceStore.EnsureAsync(_db, companyId, force: true, push: await CrossBuy.BL.Communication.PushWake.EnabledAsync(_sp));
		private async Task<bool> BusyAsync(int companyId, int employeeId) => await CommPresenceStore.BusyAsync(_db, companyId, employeeId);

		private static string Emp(int id) => "hcall-e-" + id;
		private static string Co(int id) => "hcall-c-" + id;

		private readonly IServiceProvider _sp;
		private readonly IEmployeeService _employees;
		private readonly CrossBuy.Models.Context.CrossDbContext _db;
		public HospitalCallHub(IServiceProvider sp, IEmployeeService employees, CrossBuy.Models.Context.CrossDbContext db) { _sp = sp; _employees = employees; _db = db; }

		private HospitalCallService Svc => ActivatorUtilities.CreateInstance<HospitalCallService>(_sp);
		private HospitalCallRecordingService RecSvc => ActivatorUtilities.CreateInstance<HospitalCallRecordingService>(_sp);

		private async Task<(int Emp, int Company)?> MeAsync()
		{
			if (Context.Items.TryGetValue("emp", out var e) && e is int emp && Context.Items.TryGetValue("co", out var c) && c is int co) return (emp, co);
			var uid = Context.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
			if (string.IsNullOrEmpty(uid)) return null;
			var row = await _employees.GetEmployeeByUserIdAsync(uid);
			if (row == null) return null;
			var company = await _db.Employee.AsNoTracking().Where(x => x.ID == row.ID && x.IsActive).Select(x => x.EmpCompanyID).FirstOrDefaultAsync();
			if (company <= 0) return null;
			Context.Items["emp"] = row.ID; Context.Items["co"] = company;
			return (row.ID, company);
		}

		public override async Task OnConnectedAsync()
		{
			if (await MeAsync() is var (emp, co))
			{
				await Groups.AddToGroupAsync(Context.ConnectionId, Emp(emp));
				await Groups.AddToGroupAsync(Context.ConnectionId, Co(co));
				bool app = Context.GetHttpContext()?.Request.Query["client"].ToString() == "app";
				bool other = await CommPresenceStore.HasOtherAsync(_db, co, emp, PresenceHubs.Calls, Context.ConnectionId);
				await CommPresenceStore.ConnectAsync(_db, Context.ConnectionId, co, emp, PresenceHubs.Calls, app, _sp.GetRequiredService<CrossBuy.BL.Platform.IRuntimeInstanceInfo>().InstanceId);
				var snap = await SnapAsync(co);
				if (!other) await Clients.Group(Co(co)).SendAsync("presence", new { employeeId = emp, state = snap.StateOf(emp) });
				// a call a restart closed under this person: every screen of theirs still showing it closes it (Resume answers the same)
				await TellClosedAsync(co, emp);
				// a call rang while this person had no connection (their phone was woken by push): it rings here now
				foreach (var l in _calls.Values.Where(l => l.CalleeId == emp && l.CalleeConn == null && l.Offer != null).ToList())
					await Clients.Caller.SendAsync("incoming", l.Offer);
				// and a group call ringing for them
				foreach (var gl in _groups.Values.Where(x => x.Ringing.ContainsKey(emp) && !x.Joined.ContainsKey(emp)).ToList())
					if (gl.Offers.TryGetValue(emp, out var go)) await Clients.Caller.SendAsync("groupincoming", go);
			}
			await base.OnConnectedAsync();
		}

		public override async Task OnDisconnectedAsync(Exception? exception)
		{
			if (Context.Items.TryGetValue("emp", out var e) && e is int emp && Context.Items.TryGetValue("co", out var c) && c is int co)
			{
				// A RINGING call this tab was carrying ends with it. An ANSWERED one does not: the audio and picture go device to
				// device without us, so the tab is given time to reconnect (Resume); the other side is told meanwhile, and its own
				// connection ends the call if the media really failed.
				foreach (var live in _calls.Values.Where(l => l.CallerConn == Context.ConnectionId || l.CalleeConn == Context.ConnectionId).ToList())
				{
					if (live.CalleeConn == null) { await CloseAsync(live, emp, "drop", null); continue; }
					bool caller = live.CallerConn == Context.ConnectionId;
					if (caller) live.CallerConn = ""; else live.CalleeConn = "";
					string other = caller ? live.CalleeConn! : live.CallerConn;
					if (other.Length > 0) await Clients.Client(other).SendAsync("peeraway", new { callId = live.CallId });
				}
				// every answered call side and group member this connection carried is away from now (SQL): the heartbeat ends
				// the call after the grace unless the tab comes back (Resume / GroupResume)
				await CommPresenceStore.AwayAsync(_db, Context.ConnectionId, DateTime.UtcNow);
				await DropFromGroupsAsync();   // H176 group calls
				await CommPresenceStore.DisconnectAsync(_db, Context.ConnectionId, co);
				bool other2 = await CommPresenceStore.HasOtherAsync(_db, co, emp, PresenceHubs.Calls, Context.ConnectionId);
				var snap = await SnapAsync(co);
				if (!other2) await Clients.Group(Co(co)).SendAsync("presence", new { employeeId = emp, state = snap.StateOf(emp) });
			}
			await base.OnDisconnectedAsync(exception);
		}

		/// The caller rings someone. Returns { ok, callId, ringSeconds } or { ok:false, error } where error is a resx key.
		public async Task<object> Invite(int calleeId, bool video, int? patientId, string? reason)
		{
			if (await MeAsync() is not var (me, co)) return new { ok = false, error = "forbidden" };
			if (calleeId == me) return new { ok = false, error = "You cannot call yourself" };
			var svc = Svc; var now = DateTime.UtcNow;
			if (!await svc.InstalledAsync()) return new { ok = false, error = HospitalCallService.NoTables };
			await svc.SweepAsync(co, now);
			var settings = await svc.SettingsAsync(co);
			if (video && !settings.VideoEnabled) video = false;
			var people = (await svc.PeopleAsync(co, now, new[] { me, calleeId })).ToDictionary(p => p.EmployeeId);
			if (!people.TryGetValue(me, out var caller) || !people.TryGetValue(calleeId, out var callee)) return new { ok = false, error = "not_found" };
			if (!await svc.MayCallAsync(co, caller, callee)) return new { ok = false, error = "Your group may not call this person's group (call settings)" };
			if (await BusyAsync(co, me)) return new { ok = false, error = "You are already in a call" };
			if (patientId is int pid && !await _db.HospitalPatients.AnyAsync(p => p.ID == pid && p.CompanyId == co)) patientId = null;

			// Communication v2: someone in do-not-disturb is not rung — the call is recorded as missed, so it waits for a call back
			if (await CrossBuy.BL.Communication.ChatPlusService.InDndAsync(_db, calleeId))
			{
				var quiet = await svc.OpenAsync(co, me, calleeId, video, patientId, reason, HospitalCallStatus.Missed, "dnd", now);
				await Clients.Group(Emp(calleeId)).SendAsync("missed", new { callId = quiet.ID });
				await NotifyMissedAsync(co, quiet.ID, calleeId, me, video, false);
				return new { ok = false, error = "{0} asked not to be disturbed — it is recorded as a missed call so they call you back", name = DisplayName.Of(callee.Name, callee.NameEn) };
			}
			var snap = await SnapAsync(co);
			string state = snap.StateOf(calleeId);
			// owner 2026-11-22: an app that is closed is woken by push and rings — so "not connected" is not "missed" for
			// someone with a registered phone (the ring time covers the phone waking and connecting)
			bool byPush = state == "phone" && await CrossBuy.BL.Communication.PushWake.CanWakeAsync(_sp, co, calleeId);
			if (state == "phone" && !byPush) state = "off";   // the phone is gone: the old rule
			if (byPush) state = "on";
			// Communication v2, call waiting: someone IN a call (not merely ringing, and not rung by another call now) hears
			// this one waiting, and may end theirs to answer it
			bool waiting = state == "busy" && snap.InCall.ContainsKey(calleeId) && !snap.Ringing.ContainsKey(calleeId);
			if (state != "on" && !waiting)
			{
				// offline or in another call: recorded as a missed call so it waits for a call back
				var missed = await svc.OpenAsync(co, me, calleeId, video, patientId, reason, HospitalCallStatus.Missed, state == "busy" ? "busy" : "offline", now);
				await Clients.Group(Emp(calleeId)).SendAsync("missed", new { callId = missed.ID });
				await NotifyMissedAsync(co, missed.ID, calleeId, me, video, false);
				return new { ok = false, error = state == "busy" ? "{0} is in another call — it is recorded as a missed call so they call you back" : "{0} is not connected — it is recorded as a missed call so they call you back", name = DisplayName.Of(callee.Name, callee.NameEn) };
			}

			var row = await svc.OpenAsync(co, me, calleeId, video, patientId, reason, HospitalCallStatus.Ringing, null, now);
			var live = new Live { CallId = row.ID, CompanyId = co, CallerId = me, CalleeId = calleeId, CallerConn = Context.ConnectionId, Video = video };
			_calls[row.ID] = live;
			await CommPresenceStore.SideAsync(_db, row.ID, me, Context.ConnectionId);   // the ring rides on this connection
			await SnapAsync(co);
			await Clients.Group(Co(co)).SendAsync("presence", new { employeeId = me, state = "busy" });
			if (!waiting) await Clients.Group(Co(co)).SendAsync("presence", new { employeeId = calleeId, state = "busy" });   // ringing
			var patient = patientId is int p2 ? await svc.PatientCardAsync(co, p2) : null;
			var rec = RecSvc;
			var (calleeMay, kind, _) = await rec.OptionsAsync(co, callee, video);
			var (callerMay, _, _) = await rec.OptionsAsync(co, caller, video);
			var offer = new
			{
				callId = row.ID, video, reason = row.Reason, ringSeconds = settings.RingSeconds, share = settings.ScreenShareEnabled, maxHeight = settings.MaxVideoHeight,
				caller = Card(caller), patient, canRecord = calleeMay, recKind = kind, waiting,
			};
			live.Offer = offer;
			await Clients.Group(Emp(calleeId)).SendAsync("incoming", offer);
			if (byPush) CrossBuy.BL.Communication.PushWake.Enqueue(_sp, co, new[] { calleeId }, "call");
			return new { ok = true, callId = row.ID, ringSeconds = settings.RingSeconds, share = settings.ScreenShareEnabled, maxHeight = settings.MaxVideoHeight, video, callee = Card(callee), patient, canRecord = callerMay, recKind = kind };
		}

		/// A missed call reaches the bell too (the notification centre), once per call and person, with the way back to the
		/// calls screen — so it is seen even when the calls page is not open.
		public const string MissedNotificationType = "hospital_missed_call";
		private Task NotifyMissedAsync(int companyId, int callId, int calleeId, int callerId, bool video, bool group) => NotifyMissedAsync(_sp, companyId, callId, calleeId, callerId, video, group);
		/// The same notice from the heartbeat (a ring a restart cut off), with a company worker scope's services.
		public static async Task NotifyMissedAsync(IServiceProvider sp, int companyId, int callId, int calleeId, int callerId, bool video, bool group)
		{
			try
			{
				var notify = sp.GetService<INotificationService>();
				if (notify == null) return;
				var who = (await ActivatorUtilities.CreateInstance<HospitalCallService>(sp).PeopleAsync(companyId, DateTime.UtcNow, new[] { callerId })).FirstOrDefault();
				string ar = who?.Name ?? "", en = who?.NameEn ?? who?.Name ?? "";
				string kindAr = group ? "مكالمة جماعية" : video ? "مكالمة فيديو داخلية" : "مكالمة صوتية داخلية";
				string kindEn = group ? "Group call" : video ? "Internal video call" : "Internal voice call";
				await notify.NotifyAsync(calleeId, "مكالمة فائتة من " + ar, "Missed call from " + en,
					kindAr + " — يمكنك معاودة الاتصال من التواصل", kindEn + " — call back from Communication",
					MissedNotificationType, callId, "/Chat?tab=calls", companyId, callerId,
					priority: "High", category: "Hospital", dedupKey: $"hcall-missed-{callId}-{calleeId}", icon: "ki-call");
				CrossBuy.BL.Communication.PushWake.Enqueue(sp, companyId, new[] { calleeId }, "msg");   // a closed phone shows the missed call
			}
			catch (Exception) { }   // a failed notice never breaks the call flow
		}

		/// A call closed under this person (a restart rang it out, or ended it while they were away) within the last minutes:
		/// "ended" to their own group, so a screen still showing it closes it. A screen not showing it ignores it.
		private async Task TellClosedAsync(int co, int emp)
		{
			var since = DateTime.UtcNow - PresenceRules.TellBack;
			var closed = await _db.Set<HospitalCall>().AsNoTracking()
				.Where(c => c.CompanyId == co && c.EndedAt >= since && (c.MissedWhy == "restart" || c.Status == HospitalCallStatus.Ended)
					&& (c.CallerEmployeeId == emp || c.CalleeEmployeeId == emp))
				.Select(c => new { c.ID, c.Status, c.DurationSeconds }).ToListAsync();
			foreach (var c in closed) await Clients.Caller.SendAsync("ended", new { callId = c.ID, status = c.Status, reply = (string?)null, seconds = c.DurationSeconds });
		}

		private static object Card(HospitalCallPerson p) => new
		{
			id = p.EmployeeId, name = DisplayName.Of(p.Name, p.NameEn), nameEn = p.NameEn, photo = p.Photo, initials = HospitalUi.Initials(p.NameEn),
			title = DisplayName.Of(p.Title ?? "", p.TitleEn ?? p.Title ?? ""), department = DisplayName.Of(p.Department ?? "", p.DepartmentEn ?? p.Department ?? ""),
		};

		/// The callee answers on THIS tab; the caller's browser then sends its offer.
		public async Task<object> Answer(int callId, bool video)
		{
			if (await MeAsync() is not var (me, co) || !_calls.TryGetValue(callId, out var live) || live.CalleeId != me || live.CalleeConn != null) return new { ok = false };
			var row = await Svc.MoveAsync(co, callId, me, "answer", null, DateTime.UtcNow);
			if (row == null) return new { ok = false };
			live.CalleeConn = Context.ConnectionId;
			await CommPresenceStore.SideAsync(_db, callId, me, Context.ConnectionId);
			await SnapAsync(co);
			await Clients.Group(Co(co)).SendAsync("presence", new { employeeId = me, state = "busy" });
			await Clients.Client(live.CallerConn).SendAsync("answered", new { callId, video });
			await Clients.GroupExcept(Emp(me), Context.ConnectionId).SendAsync("taken", new { callId });   // my other tabs stop ringing
			return new { ok = true };
		}

		public async Task Decline(int callId, string? reply)
		{
			if (await MeAsync() is not var (me, _) || !_calls.TryGetValue(callId, out var live) || live.CalleeId != me) return;
			await CloseAsync(live, me, "decline", reply);
		}

		/// The caller gives up (missed = the ring time ran out), or either side hangs up.
		public async Task Hangup(int callId, bool timedOut)
		{
			if (await MeAsync() is not var (me, _) || !_calls.TryGetValue(callId, out var live) || (live.CallerId != me && live.CalleeId != me)) return;
			var row = await _db.Set<HospitalCall>().AsNoTracking().Where(c => c.ID == callId).Select(c => c.Status).FirstOrDefaultAsync();
			string action = row == HospitalCallStatus.Answered ? "hangup" : timedOut ? "timeout" : "cancel";
			await CloseAsync(live, me, action, null);
		}

		private async Task CloseAsync(Live live, int by, string action, string? reply)
		{
			if (!_calls.TryRemove(live.CallId, out _)) return;
			var row = await Svc.MoveAsync(live.CompanyId, live.CallId, by, action, reply, DateTime.UtcNow);
			var snap = await SnapAsync(live.CompanyId);
			foreach (var e in new[] { live.CallerId, live.CalleeId })
				await Clients.Group(Co(live.CompanyId)).SendAsync("presence", new { employeeId = e, state = snap.StateOf(e) });
			var msg = new { callId = live.CallId, status = row?.Status ?? HospitalCallStatus.Ended, reply = row?.Reply, seconds = row?.DurationSeconds };
			if (row?.Status == HospitalCallStatus.Missed) await NotifyMissedAsync(live.CompanyId, live.CallId, live.CalleeId, live.CallerId, live.Video, false);
			if (live.CallerConn.Length > 0) await Clients.Client(live.CallerConn).SendAsync("ended", msg);
			if (live.CalleeConn == null) await Clients.Group(Emp(live.CalleeId)).SendAsync("ended", msg);   // still ringing on every tab
			else if (live.CalleeConn.Length > 0) await Clients.Client(live.CalleeConn).SendAsync("ended", msg);
		}

		/// An SDP offer/answer, an ICE candidate or a state change (mic, camera, sharing), passed to the other end only.
		public async Task Signal(int callId, string payload)
		{
			if (payload == null || payload.Length > 64_000) return;
			if (!_calls.TryGetValue(callId, out var live) || live.CalleeConn == null) return;
			string? to = Context.ConnectionId == live.CallerConn ? live.CalleeConn : Context.ConnectionId == live.CalleeConn ? live.CallerConn : null;
			if (!string.IsNullOrEmpty(to)) await Clients.Client(to).SendAsync("signal", new { callId, payload });
		}

		// ---- live captions for someone who cannot record their own voice in a call (the app) ---------------------------
		// Each person normally sends their own voice for captions. The app cannot record its microphone while a call holds
		// it, so it ASKS: a browser in the call then captions what it hears from that person, under that person's name.
		// The server lets a relayed caption through only for someone who asked (their consent, kept here while they are in
		// the call), and from ONE relayer per speaker at a time (the first; another takes over after 20 s of silence), so a
		// group of browsers does not caption the same person several times.
		private static readonly ConcurrentDictionary<(int Call, int Emp), DateTime> _captionRelay = new();
		private static readonly ConcurrentDictionary<(int Call, int Speaker), (int Relayer, DateTime At)> _captionRelayer = new();
		public async Task CaptionRelay(int callId, bool on)
		{
			if (await MeAsync() is not var (me, _) || ParticipantsOf(callId, me) == null) return;
			foreach (var k in _captionRelay.Keys) if (ParticipantsOf(k.Call, k.Emp) == null) { _captionRelay.TryRemove(k, out _); _captionRelayer.TryRemove((k.Call, k.Emp), out _); }
			if (on) _captionRelay[(callId, me)] = DateTime.UtcNow;
			else { _captionRelay.TryRemove((callId, me), out _); _captionRelayer.TryRemove((callId, me), out _); }
		}
		/// May this relayer post captions of that speaker now? (the speaker asked, and no other relayer holds them)
		public static bool CaptionRelayClaim(int callId, int speaker, int relayer)
		{
			if (speaker == relayer || !_captionRelay.ContainsKey((callId, speaker))) return false;
			var now = DateTime.UtcNow;
			var held = _captionRelayer.AddOrUpdate((callId, speaker), (relayer, now), (_, old) => old.Relayer == relayer || old.At < now.AddSeconds(-20) ? (relayer, now) : old);
			return held.Relayer == relayer;
		}

		// ---- recording, with the other side's consent -------------------------------------------------------------

		private async Task<(Live Live, HospitalCallRecording Row)?> LiveRecAsync(int recId, int co)
		{
			var row = await _db.Set<HospitalCallRecording>().AsNoTracking().FirstOrDefaultAsync(r => r.ID == recId && r.CompanyId == co);
			return row != null && _calls.TryGetValue(row.CallId, out var live) && live.CalleeConn != null ? (live, row) : null;
		}
		private string? Other(Live live) => Context.ConnectionId == live.CallerConn ? live.CalleeConn : Context.ConnectionId == live.CalleeConn ? live.CallerConn : null;

		/// A participant asks to record; the OTHER side gets the consent window. Nothing is recorded until it agrees.
		/// <paramref name="picture"/>: a camera or a shared screen is live in the call now, so a voice call is recorded with its picture.
		public async Task<object> RecordRequest(int callId, bool picture)
		{
			if (await MeAsync() is not var (me, co) || !_calls.TryGetValue(callId, out var live) || live.CalleeConn == null) return new { ok = false, error = "failed" };
			string? to = Other(live);
			if (to == null) return new { ok = false, error = "failed" };
			// from the app: the browser at the other end records (a phone cannot mix both sides); two phones cannot record
			int? recorder = null;
			if (await IsAppAsync(Context.ConnectionId))
			{
				if (await IsAppAsync(to)) return new { ok = false, error = NeedsComputer };
				recorder = to == live.CallerConn ? live.CallerId : live.CalleeId;
			}
			var (row, error) = await RecSvc.AskAsync(co, callId, me, DateTime.UtcNow, picture, recorder);
			if (row == null) return new { ok = false, error };
			var s = await Svc.SettingsAsync(co);
			var by = (await Svc.PeopleAsync(co, DateTime.UtcNow, new[] { me })).FirstOrDefault();
			var call = await _db.Set<HospitalCall>().AsNoTracking().FirstAsync(c => c.ID == callId);
			var patient = call.PatientId is int pid ? await Svc.PatientCardAsync(co, pid) : null;
			await Clients.Client(to).SendAsync("recask", new { recId = row.ID, callId, kind = row.Kind, days = s.RecordingDays, by = by == null ? null : Card(by), patient });
			return new { ok = true, recId = row.ID, kind = row.Kind };
		}

		/// The other side answers. Agreeing starts it on BOTH screens (the requester's browser records); refusing tells the requester.
		public async Task RecordAnswer(int recId, bool agree)
		{
			if (await MeAsync() is not var (me, co) || await LiveRecAsync(recId, co) is not var (live, _)) return;
			var row = await RecSvc.AnswerAsync(co, recId, me, agree ? "agree" : "refuse", DateTime.UtcNow);
			if (row == null) return;
			if (row.Status == HospitalCallRecordingStatus.Recording)
			{
				var msg = new { recId, callId = live.CallId, kind = row.Kind, requesterId = row.RequestedByEmployeeId, recorderId = HospitalCallRecordingRules.RecorderOf(row), agreedAt = row.AgreedAt };
				await Clients.Client(live.CallerConn).SendAsync("recstart", msg);
				await Clients.Client(live.CalleeConn!).SendAsync("recstart", msg);
			}
			else await Clients.Clients(new[] { live.CallerConn, live.CalleeConn! }).SendAsync("recclosed", new { recId, refused = true });
		}

		/// The requester withdraws the question before it is answered.
		public async Task RecordWithdraw(int recId)
		{
			if (await MeAsync() is not var (me, co) || await LiveRecAsync(recId, co) is not var (live, _)) return;
			if (await RecSvc.AnswerAsync(co, recId, me, "cancel", DateTime.UtcNow) == null) return;
			await Clients.Clients(new[] { live.CallerConn, live.CalleeConn! }).SendAsync("recclosed", new { recId, refused = false });
		}

		/// Either side stops it; the requester's browser then sends the last piece and the file is kept.
		public async Task RecordStop(int recId)
		{
			if (await MeAsync() is not var (me, co) || await LiveRecAsync(recId, co) is not var (live, row)) return;
			if (Other(live) == null || row.Status != HospitalCallRecordingStatus.Recording) return;
			await RecSvc.MarkStoppedAsync(co, recId, me);
			var msg = new { recId, byId = me };
			await Clients.Client(live.CallerConn).SendAsync("recstop", msg);
			await Clients.Client(live.CalleeConn!).SendAsync("recstop", msg);
		}

		/// A tab that was in an ANSWERED two-person call reconnects (a network drop, or the server restarted and forgot every
		/// live call): the call is rebuilt from its record and this connection takes its place in it.
		public async Task<object> Resume(int callId)
		{
			if (await MeAsync() is not var (me, co)) return new { ok = false };
			var call = await _db.Set<HospitalCall>().AsNoTracking().FirstOrDefaultAsync(c => c.ID == callId && c.CompanyId == co && !c.IsGroup);
			if (call == null || (call.CallerEmployeeId != me && call.CalleeEmployeeId != me)) return new { ok = false };
			if (call.Status == HospitalCallStatus.Ringing) return new { ok = false };
			if (call.Status != HospitalCallStatus.Answered)
			{
				// it ended while this tab was away (the other side left, the grace ran out, or a restart rang it out): the
				// screen is told plainly, as the web and the app already handle "ended"
				await Clients.Caller.SendAsync("ended", new { callId, status = call.Status, reply = call.Reply, seconds = call.DurationSeconds });
				return new { ok = false, status = call.Status };
			}
			var live = _calls.GetOrAdd(callId, _ => new Live { CallId = callId, CompanyId = co, CallerId = call.CallerEmployeeId, CalleeId = call.CalleeEmployeeId, CallerConn = "", CalleeConn = "", Video = call.IsVideo });
			if (me == live.CallerId) live.CallerConn = Context.ConnectionId; else live.CalleeConn = Context.ConnectionId;
			await CommPresenceStore.SideAsync(_db, callId, me, Context.ConnectionId);   // this side is here again (SQL)
			await SnapAsync(co);
			await Clients.Group(Co(co)).SendAsync("presence", new { employeeId = me, state = "busy" });
			string other = me == live.CallerId ? live.CalleeConn ?? "" : live.CallerConn;
			if (other.Length > 0) await Clients.Client(other).SendAsync("peerback", new { callId });
			// a recording in progress goes on: its pieces arrive over HTTP and its row is in the database
			return new { ok = true, peerHere = other.Length > 0 };
		}

		/// Presence of the people a screen shows (the directory asks once, then follows "presence" events).
		public async Task<object> PresenceOf(int[] employeeIds)
		{
			if (await MeAsync() is not var (_, co)) return Array.Empty<object>();
			var snap = await CommPresenceStore.EnsureAsync(_db, co, push: await CrossBuy.BL.Communication.PushWake.EnabledAsync(_sp));
			return (employeeIds ?? Array.Empty<int>()).Take(500).Select(e => new { employeeId = e, state = snap.StateOf(e) }).ToList();
		}
	}
}
