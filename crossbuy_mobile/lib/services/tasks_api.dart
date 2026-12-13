import 'package:dio/dio.dart';

import 'api_service.dart';
import 'mail_api.dart' show mailTime;

/// المهام — /api/tasks (owner, 2026-12-12: «موافق» to the prototype pages tasks · tasks-queue · tasks-follow · task ·
/// task-new, then «كمل بدون توقف»). The same tasks and the same rules as the browser: every action is asked of the
/// server's task access service, so a button the server refuses answers with the server's own words.
class TasksApi {
  TasksApi._();
  static final TasksApi instance = TasksApi._();
  Dio get _dio => ApiService.instance.http;

  Future<Map<String, dynamic>?> summary() async {
    try { return (await _dio.get('/api/tasks/summary')).data as Map<String, dynamic>; } on DioException { return null; }
  }

  /// tab: mine · queue · follow
  Future<List<TaskRow>> list(String tab, {String? q}) async {
    final d = (await _dio.get('/api/tasks/list', queryParameters: {'tab': tab, if (q != null && q.isNotEmpty) 'q': q})).data;
    return (d as List).map((e) => TaskRow.fromJson(e as Map<String, dynamic>)).toList();
  }

  Future<Map<String, dynamic>?> task(int id) async {
    try { return (await _dio.get('/api/tasks/$id')).data as Map<String, dynamic>; } on DioException { return null; }
  }

  Future<List<Map<String, dynamic>>> comments(int id) async {
    try { return ((await _dio.get('/api/tasks/$id/comments')).data as List).cast<Map<String, dynamic>>(); } on DioException { return const []; }
  }

  Future<List<Map<String, dynamic>>> people(String q) async {
    try { return ((await _dio.get('/api/tasks/people', queryParameters: {'q': q})).data as List).cast<Map<String, dynamic>>(); } on DioException { return const []; }
  }

  Future<List<Map<String, dynamic>>> handoverCandidates(int id) async {
    try { return ((await _dio.get('/api/tasks/$id/handover-candidates')).data as List).cast<Map<String, dynamic>>(); } on DioException { return const []; }
  }

  /// Every write answers {ok, error?} or {ok, errors: {field: text}}; a refused or failed call answers {ok: false}.
  Future<Map<String, dynamic>> _post(String path, Map<String, dynamic> form) async {
    try {
      return (await _dio.post(path, data: FormData.fromMap(form))).data as Map<String, dynamic>;
    } on DioException catch (e) {
      final d = e.response?.data;
      return d is Map<String, dynamic> ? d : {'ok': false};
    }
  }

  Future<Map<String, dynamic>> status(int id, String status) => _post('/api/tasks/$id/status', {'status': status});
  Future<Map<String, dynamic>> claim(int id) => _post('/api/tasks/$id/claim', {});
  Future<Map<String, dynamic>> follow(int id, bool on) => _post('/api/tasks/$id/follow', {'follow': on});
  Future<Map<String, dynamic>> timer(int id, bool run) => _post('/api/tasks/$id/timer', {'run': run});
  Future<Map<String, dynamic>> hold(int id, String reason) => _post('/api/tasks/$id/hold', {'reason': reason});
  Future<Map<String, dynamic>> handover(int id, int to, String note) => _post('/api/tasks/$id/handover', {'to': to, 'note': note});
  Future<Map<String, dynamic>> addSubTask(int id, {required String title, int? assignee, DateTime? due, String? priority}) =>
      _post('/api/tasks/$id/subtasks', {'Title': title, if (assignee != null) 'AssigneeEmployeeId': assignee, if (due != null) 'DueDate': _day(due), if (priority != null) 'Priority': priority});
  Future<Map<String, dynamic>> create({required String title, int? assignee, DateTime? due, String? priority, String? note, String? repeat, String? sourceUrl, String? sourceLabel}) =>
      _post('/api/tasks/create', {
        'title': title, if (assignee != null) 'assignee': assignee, if (due != null) 'due': _day(due), if (priority != null) 'priority': priority,
        if (note != null && note.isNotEmpty) 'note': note, if (repeat != null) 'repeat': repeat,
        if (sourceUrl != null) 'sourceUrl': sourceUrl, if (sourceLabel != null) 'sourceLabel': sourceLabel,
      });

  static String _day(DateTime d) => '${d.year}-${d.month.toString().padLeft(2, '0')}-${d.day.toString().padLeft(2, '0')}';
}

class TaskPerson {
  final int id;
  final String name;
  final String? photo;
  TaskPerson(this.id, this.name, this.photo);
  static TaskPerson? of(Object? j) => j is Map ? TaskPerson((j['id'] as num).toInt(), j['name'] as String? ?? '', j['photo'] as String?) : null;
}

class TaskRow {
  final int id;
  final String title, status, priority;
  final DateTime? due;
  final bool overdue, auto, recurring;
  final String? source, team;
  final int? parentId;
  final int subTotal, subDone;
  final DateTime? createdAt;
  final TaskPerson? assignee;
  TaskRow({required this.id, required this.title, required this.status, required this.priority, this.due, this.overdue = false, this.auto = false,
      this.recurring = false, this.source, this.team, this.parentId, this.subTotal = 0, this.subDone = 0, this.createdAt, this.assignee});
  bool get done => status == 'Done';
  factory TaskRow.fromJson(Map<String, dynamic> j) => TaskRow(
        id: (j['id'] as num).toInt(), title: j['title'] as String? ?? '', status: j['status'] as String? ?? 'New', priority: j['priority'] as String? ?? 'Normal',
        due: taskLocal(j['due']), overdue: j['overdue'] == true, auto: j['auto'] == true, recurring: j['recurring'] == true,
        source: j['source'] as String?, team: j['team'] as String?, parentId: (j['parentId'] as num?)?.toInt(),
        subTotal: (j['subTotal'] as num?)?.toInt() ?? 0, subDone: (j['subDone'] as num?)?.toInt() ?? 0,
        createdAt: mailTime(j['createdAt']), assignee: TaskPerson.of(j['assignee']),
      );
}

/// A task's due date is the company's own wall-clock time (the web form's date), not UTC: read it as written.
DateTime? taskLocal(Object? v) => v == null ? null : DateTime.tryParse('$v'.replaceAll(RegExp(r'(Z|[+-]\d\d:?\d\d)$'), ''));
