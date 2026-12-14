import 'dart:async';
import 'dart:convert';
import 'dart:math';

import 'package:dio/dio.dart';
import 'package:flutter/foundation.dart';
import 'package:shared_preferences/shared_preferences.dart';

import 'api_service.dart';

// =====================================================================================================================
// المهام دون اتصال — the approved prototype pages tasks-offline · task-offline · tasks-sync (owner 2026-12-14 «yes»).
//
// What the phone keeps, per signed-in person (the token's employeeId, so one person's queue is never sent with
// another person's token):
//  • the last copy of each list, each opened task and its comments, with the SERVER's time of that copy (its Date
//    header): the server compares it with what others did since, so the phone's own clock is never the judge;
//  • the queue: what the person did with no connection, in order, each with its own id — the server does an action
//    with an id it has seen once only;
//  • a timer running on the phone's clock.
// Sending: by hand («أرسل الآن»), and on its own every 20 seconds while something waits. A conflict (someone changed
// the task meanwhile) waits for the person's decision; a refusal shows the server's words and waits to be removed.
// =====================================================================================================================

class OfflineAction {
  final String id;
  final String kind;          // status · comment · timer · timerStop · subtask · create
  final int? taskId;
  final String taskTitle;     // for the queue's rows; never sent
  final DateTime at;          // on the phone, UTC
  final DateTime? baseAt;     // the server's time of the copy the person acted on, UTC
  bool force;
  String state;               // pending · conflict · failed
  String? error;
  Map<String, dynamic>? conflict;
  final Map<String, dynamic> data;   // status · body · startedAt · endedAt · title · due · priority

  OfflineAction({required this.id, required this.kind, this.taskId, this.taskTitle = '', required this.at, this.baseAt, this.force = false,
      this.state = 'pending', this.error, this.conflict, Map<String, dynamic>? data})
      : data = data ?? {};

  Map<String, dynamic> toJson() => {
        'id': id, 'kind': kind, 'taskId': taskId, 'taskTitle': taskTitle, 'at': at.toIso8601String(), 'baseAt': baseAt?.toIso8601String(),
        'force': force, 'state': state, 'error': error, 'conflict': conflict, 'data': data,
      };

  factory OfflineAction.fromJson(Map<String, dynamic> j) => OfflineAction(
        id: j['id'] as String, kind: j['kind'] as String, taskId: (j['taskId'] as num?)?.toInt(), taskTitle: j['taskTitle'] as String? ?? '',
        at: DateTime.parse(j['at'] as String), baseAt: j['baseAt'] == null ? null : DateTime.parse(j['baseAt'] as String),
        force: j['force'] == true, state: j['state'] as String? ?? 'pending', error: j['error'] as String?,
        conflict: (j['conflict'] as Map?)?.cast<String, dynamic>(), data: (j['data'] as Map?)?.cast<String, dynamic>(),
      );

  /// What the server reads (the field names of OfflineTaskAction).
  Map<String, dynamic> toWire() => {
        'id': id, 'kind': kind, if (taskId != null) 'taskId': taskId, 'at': at.toUtc().toIso8601String(),
        if (baseAt != null) 'baseAt': baseAt!.toUtc().toIso8601String(), 'force': force,
        for (final e in data.entries) if (e.value != null) e.key: e.value,
      };
}

/// One saved copy: the raw JSON the server sent and the server's time of it.
class OfflineCopy<T> {
  final T value;
  final DateTime serverAt;
  OfflineCopy(this.value, this.serverAt);
}

class SyncReport {
  final DateTime at;
  final List<OfflineAction> sent, decide, left;
  SyncReport(this.at, this.sent, this.decide, this.left);
}

class OfflineTasks extends ChangeNotifier {
  OfflineTasks._();
  static final OfflineTasks I = OfflineTasks._();

  bool online = true;
  List<OfflineAction> _queue = [];
  Map<String, dynamic>? _timer;      // {taskId, title, startedAt}
  SyncReport? lastReport;
  bool sending = false;
  String? _who;
  Timer? _auto;
  SharedPreferences? _prefs;

  List<OfflineAction> get queue => List.unmodifiable(_queue);
  List<OfflineAction> get waiting => _queue.where((a) => a.state == 'pending').toList();
  List<OfflineAction> get needsDecision => _queue.where((a) => a.state != 'pending').toList();
  List<OfflineAction> forTask(int id) => _queue.where((a) => a.taskId == id).toList();

  /// The signed-in person, from the token itself (claim "employeeId"); null when nobody is signed in.
  static String? _employeeOf(String? token) {
    if (token == null) return null;
    final parts = token.split('.');
    if (parts.length < 2) return null;
    try {
      final j = jsonDecode(utf8.decode(base64Url.decode(base64Url.normalize(parts[1])))) as Map<String, dynamic>;
      final e = j['employeeId'];
      return e == null ? null : '$e';
    } catch (_) {
      return null;
    }
  }

  String _k(String name) => 'tasks.off.$_who.$name';

  /// Loads this person's queue and timer. Called before every read and write; cheap after the first time.
  Future<bool> ready() async {
    final who = _employeeOf(ApiService.instance.token);
    if (who == null) return false;
    _prefs ??= await SharedPreferences.getInstance();
    if (who != _who) {
      _who = who;
      final q = _prefs!.getString(_k('queue'));
      _queue = q == null ? [] : (jsonDecode(q) as List).map((e) => OfflineAction.fromJson((e as Map).cast<String, dynamic>())).toList();
      final t = _prefs!.getString(_k('timer'));
      _timer = t == null ? null : (jsonDecode(t) as Map).cast<String, dynamic>();
      lastReport = null;
      _arm();
    }
    return true;
  }

  Future<void> _saveQueue() async { await _prefs?.setString(_k('queue'), jsonEncode(_queue.map((a) => a.toJson()).toList())); _arm(); notifyListeners(); }

  // ------------------------------------------------------------------------------------------- connection state
  /// A request that never reached the server (no network, timeout) — not a refusal the server gave.
  static bool isOffline(Object e) => e is DioException && e.response == null &&
      (e.type == DioExceptionType.connectionError || e.type == DioExceptionType.connectionTimeout ||
       e.type == DioExceptionType.sendTimeout || e.type == DioExceptionType.receiveTimeout || e.type == DioExceptionType.unknown);

  void wentOffline() { if (online) { online = false; notifyListeners(); } _arm(); }
  void cameOnline() { if (!online) { online = true; notifyListeners(); } }

  void _arm() {
    final need = _queue.any((a) => a.state == 'pending') || !online;
    if (need && _auto == null) {
      _auto = Timer.periodic(const Duration(seconds: 20), (_) => _tick());
    } else if (!need) {
      _auto?.cancel();
      _auto = null;
    }
  }

  Future<void> _tick() async {
    if (sending) return;
    if (waiting.isNotEmpty) { await sendNow(); return; }
    try { await ApiService.instance.http.get('/api/tasks/summary'); cameOnline(); _arm(); } catch (e) { if (isOffline(e)) wentOffline(); }
  }

  // ------------------------------------------------------------------------------------------- the saved copies
  /// The server's own clock for a response (RFC 1123 Date header), or the phone's when there is none.
  static DateTime serverTime(Response r) => parseHttpDate(r.headers.value('date')) ?? DateTime.now().toUtc();

  static const _months = {'Jan': 1, 'Feb': 2, 'Mar': 3, 'Apr': 4, 'May': 5, 'Jun': 6, 'Jul': 7, 'Aug': 8, 'Sep': 9, 'Oct': 10, 'Nov': 11, 'Dec': 12};
  static DateTime? parseHttpDate(String? v) {
    final m = RegExp(r'(\d{1,2}) (\w{3}) (\d{4}) (\d{2}):(\d{2}):(\d{2}) GMT').firstMatch(v ?? '');
    if (m == null || !_months.containsKey(m.group(2))) return null;
    return DateTime.utc(int.parse(m.group(3)!), _months[m.group(2)]!, int.parse(m.group(1)!), int.parse(m.group(4)!), int.parse(m.group(5)!), int.parse(m.group(6)!));
  }

  Future<void> keep(String name, Object? value, DateTime serverAt) async {
    if (!await ready()) return;
    await _prefs!.setString(_k(name), jsonEncode({'at': serverAt.toIso8601String(), 'v': value}));
  }

  Future<OfflineCopy<Object?>?> copy(String name) async {
    if (!await ready()) return null;
    final s = _prefs!.getString(_k(name));
    if (s == null) return null;
    final j = jsonDecode(s) as Map<String, dynamic>;
    return OfflineCopy(j['v'], DateTime.parse(j['at'] as String));
  }

  /// When the server last sent this task (null when the phone never opened it).
  Future<DateTime?> baseOf(int taskId) async => (await copy('task.$taskId'))?.serverAt;

  /// What the person acted on: the task's own copy, else the list it was tapped in.
  Future<DateTime?> _actedOn(int taskId) async => await baseOf(taskId) ?? (await copy('list.mine'))?.serverAt;

  // ------------------------------------------------------------------------------------------- the queue
  static String newId() {
    final r = Random.secure();
    final b = List<int>.generate(16, (_) => r.nextInt(256));
    b[6] = (b[6] & 0x0f) | 0x40;
    b[8] = (b[8] & 0x3f) | 0x80;
    final h = b.map((x) => x.toRadixString(16).padLeft(2, '0')).join();
    return '${h.substring(0, 8)}-${h.substring(8, 12)}-${h.substring(12, 16)}-${h.substring(16, 20)}-${h.substring(20)}';
  }

  Future<OfflineAction?> add(String kind, {int? taskId, String taskTitle = '', Map<String, dynamic>? data}) async {
    if (!await ready()) return null;
    final a = OfflineAction(id: newId(), kind: kind, taskId: taskId, taskTitle: taskTitle, at: DateTime.now().toUtc(),
        baseAt: taskId == null ? null : await _actedOn(taskId), data: data);
    _queue.add(a);
    await _saveQueue();
    return a;
  }

  Future<void> remove(String id) async { _queue.removeWhere((a) => a.id == id); await _saveQueue(); }

  /// «أضِف … كما هي الآن»: send it again, telling the server the person has seen the change.
  Future<void> applyAnyway(String id) async {
    for (final a in _queue) {
      if (a.id == id) { a.force = true; a.state = 'pending'; a.error = null; a.conflict = null; }
    }
    await _saveQueue();
  }

  // ------------------------------------------------------------------------------------------- the phone's timer
  Map<String, dynamic>? get timer => _timer;
  DateTime? timerStartFor(int taskId) => _timer != null && _timer!['taskId'] == taskId ? DateTime.parse(_timer!['startedAt'] as String) : null;

  Future<void> startTimer(int taskId, String title) async {
    if (!await ready()) return;
    if (_timer != null) await stopTimer();   // one timer at a time, as on the server
    _timer = {'taskId': taskId, 'title': title, 'startedAt': DateTime.now().toUtc().toIso8601String()};
    await _prefs!.setString(_k('timer'), jsonEncode(_timer));
    notifyListeners();
  }

  /// Stops the phone's timer and queues its period (a period under a minute is dropped, as nobody logs seconds).
  Future<void> stopTimer() async {
    if (!await ready() || _timer == null) return;
    final t = _timer!;
    _timer = null;
    await _prefs!.remove(_k('timer'));
    final s = DateTime.parse(t['startedAt'] as String), e = DateTime.now().toUtc();
    if (e.difference(s).inSeconds >= 60) {
      await add('timer', taskId: (t['taskId'] as num).toInt(), taskTitle: t['title'] as String? ?? '',
          data: {'startedAt': s.toIso8601String(), 'endedAt': e.toIso8601String()});
    } else {
      notifyListeners();
    }
  }

  // ------------------------------------------------------------------------------------------- sending
  /// Sends what waits, in order. Null when the phone is still offline (nothing changed).
  Future<SyncReport?> sendNow() async {
    if (!await ready() || sending) return null;
    final batch = waiting.take(50).toList();
    if (batch.isEmpty) {
      try { await ApiService.instance.http.get('/api/tasks/summary'); cameOnline(); _arm(); return SyncReport(DateTime.now(), [], needsDecision, []); }
      catch (e) { if (isOffline(e)) wentOffline(); return null; }
    }
    sending = true;
    notifyListeners();
    try {
      final r = await ApiService.instance.http.post('/api/tasks/sync', data: {'actions': batch.map((a) => a.toWire()).toList()},
          options: Options(contentType: Headers.jsonContentType));
      cameOnline();
      final outs = ((r.data as Map)['outcomes'] as List? ?? const []).cast<Map>();
      final sent = <OfflineAction>[];
      for (final o in outs) {
        final a = batch.firstWhere((x) => x.id == '${o['id']}', orElse: () => OfflineAction(id: '', kind: '', at: DateTime.now()));
        if (a.id.isEmpty) continue;
        switch (o['result']) {
          case 'done':
          case 'duplicate':
            sent.add(a);
            _queue.removeWhere((x) => x.id == a.id);
          case 'conflict':
            a.state = 'conflict';
            a.conflict = (o['conflict'] as Map?)?.cast<String, dynamic>();
          case 'failed':
            a.state = 'failed';
            a.error = o['error'] as String?;
          default:
            break;   // retry: stays pending
        }
      }
      await _saveQueue();
      lastReport = SyncReport(DateTime.now(), sent, needsDecision, waiting);
      return lastReport;
    } catch (e) {
      if (isOffline(e)) wentOffline();
      return null;
    } finally {
      sending = false;
      notifyListeners();
    }
  }
}
