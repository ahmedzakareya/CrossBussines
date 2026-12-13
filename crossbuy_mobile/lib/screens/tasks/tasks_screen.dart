import 'dart:async';

import 'package:flutter/material.dart';

import '../../services/tasks_api.dart';
import '../../theme/brand.dart';
import '../../widgets/ui.dart';

// =====================================================================================================================
// المهام — exactly the approved prototype (owner 2026-12-12 «موافق», then «كمل بدون توقف»; design-output/
// executive-prototype ?page=tasks · tasks-queue · tasks-follow · task · task-new): what is on me today and what waits
// for my team; one task with its source, timer, sub-tasks, followers and last comment; a new task, once or repeating.
// Every button is asked of the server (the same task access service as the web); a refusal shows the server's words.
// =====================================================================================================================

String priorityLabel(BuildContext c, String p) => switch (p) {
      'Urgent' => L(c, 'عاجلة', 'Urgent'),
      'High' => L(c, 'عالية', 'High'),
      'Low' => L(c, 'منخفضة', 'Low'),
      _ => L(c, 'متوسطة', 'Normal'),
    };

String statusLabel(BuildContext c, String s) => switch (s) {
      'Done' => L(c, 'تمّت', 'Done'),
      'InProgress' => L(c, 'قيد التنفيذ', 'In progress'),
      _ => L(c, 'جديدة', 'New'),
    };

String _hm(DateTime d) => '${d.hour.toString().padLeft(2, '0')}:${d.minute.toString().padLeft(2, '0')}';

/// «اليوم 23:59» · «غداً» · «15 ديسمبر» — a due date as the prototype writes it.
String dueText(BuildContext c, DateTime? d) {
  if (d == null) return L(c, 'بلا موعد', 'No due date');
  final now = DateTime.now();
  final day = DateTime(d.year, d.month, d.day), today = DateTime(now.year, now.month, now.day);
  final diff = day.difference(today).inDays;
  final time = (d.hour == 0 && d.minute == 0) || (d.hour == 23 && d.minute == 59) ? '' : ' ${_hm(d)}';
  if (diff == 0) return L(c, 'اليوم', 'Today') + (time.isEmpty ? ' 23:59' : time);
  if (diff == 1) return L(c, 'غداً', 'Tomorrow') + time;
  if (diff == -1) return L(c, 'أمس', 'Yesterday');
  return dayMonth(c, d);
}

void _say(BuildContext context, String text) =>
    ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(text)));

/// The server's own words for a refused write, or a plain fallback.
String _why(BuildContext context, Map<String, dynamic> r) {
  final e = r['error'];
  if (e is String && e.isNotEmpty) return e;
  final es = r['errors'];
  if (es is Map && es.isNotEmpty) return '${es.values.first}';
  return L(context, 'تعذّر ذلك. حاول مرة أخرى.', 'That did not work. Try again.');
}

/// Every save asks first, naming what it saves (the owner's standing rule), in the app's own dialog.
Future<bool> askFirst(BuildContext context, String title, String text, {String? yes}) async =>
    await showDialog<bool>(
      context: context,
      builder: (c) => AlertDialog(
        title: Text(title, style: T.h2),
        content: Text(text, style: T.sub),
        actions: [
          TextButton(onPressed: () => Navigator.of(c).pop(false), child: Text(L(c, 'إلغاء', 'Cancel'))),
          FilledButton(onPressed: () => Navigator.of(c).pop(true), child: Text(yes ?? L(c, 'تأكيد', 'Confirm'))),
        ],
      ),
    ) ==
    true;

/// A validation message in red under its field (the owner's standing rule), never a toast.
Widget fieldError(String? e) => e == null || e.isEmpty
    ? const SizedBox.shrink()
    : Padding(padding: const EdgeInsetsDirectional.only(start: 4, top: 0, bottom: 9), child: Text(e, style: const TextStyle(fontSize: 10.5, color: Brand.badC)));

Widget _chip(IconData? icon, String text) => Container(
      padding: const EdgeInsets.symmetric(horizontal: 7, vertical: 2),
      decoration: BoxDecoration(color: Brand.soft, borderRadius: BorderRadius.circular(8)),
      child: Row(mainAxisSize: MainAxisSize.min, children: [
        if (icon != null) ...[Icon(icon, size: 11, color: Brand.blue), const SizedBox(width: 4)],
        Text(text, style: const TextStyle(fontSize: 9, color: Brand.blue)),
      ]),
    );

/// Urgent red, high blue, the rest quiet grey: no gold on a status (the brand bans amber/yellow there).
Widget _priorityTag(BuildContext c, String p) => switch (p) {
      'Urgent' => Tag.bad(priorityLabel(c, p)),
      'High' => Tag.info(priorityLabel(c, p)),
      _ => _quietTag(priorityLabel(c, p)),
    };

Widget _quietTag(String text) => Row(mainAxisSize: MainAxisSize.min, children: [
      Container(width: 4, height: 4, decoration: const BoxDecoration(color: Brand.mutedC, shape: BoxShape.circle)),
      const SizedBox(width: 5),
      Text(text, style: const TextStyle(fontSize: 9.5, color: Brand.mutedC)),
    ]);

/// The round check at the start of a task row (filled when done).
Widget _check(bool done) => Container(
      width: 20, height: 20, alignment: Alignment.center,
      decoration: BoxDecoration(
        color: done ? Brand.blue : Brand.paper, shape: BoxShape.circle,
        border: Border.all(color: done ? Brand.blue : Brand.lineC, width: 1.5),
      ),
      child: done ? const Icon(Lu.check, size: 12, color: Colors.white) : null,
    );

Widget _card(List<Widget> rows) => Container(
      padding: const EdgeInsets.symmetric(horizontal: 14),
      decoration: BoxDecoration(color: Brand.paper, borderRadius: BorderRadius.circular(18), border: Border.all(color: Brand.lineC)),
      child: Column(children: [for (var i = 0; i < rows.length; i++) ...[if (i > 0) const Divider(height: 1, color: Brand.lineC), rows[i]]]),
    );

class _Btn extends StatelessWidget {
  final String label;
  final bool primary;
  final VoidCallback? onTap;
  const _Btn(this.label, {this.primary = false, required this.onTap});
  @override
  Widget build(BuildContext context) => Material(
        color: primary ? Brand.navy : Brand.paper,
        shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(14), side: BorderSide(color: primary ? Brand.navy : Brand.lineC)),
        child: InkWell(
          borderRadius: BorderRadius.circular(14),
          onTap: onTap,
          child: Padding(
            padding: const EdgeInsets.symmetric(vertical: 12),
            child: Center(child: Text(label, maxLines: 1, overflow: TextOverflow.ellipsis,
                style: TextStyle(fontSize: 11.5, fontWeight: FontWeight.w600, color: primary ? Colors.white : Brand.navy))),
          ),
        ),
      );
}

Widget _search(BuildContext context, String hint, ValueChanged<String> onChanged) => Container(
      margin: const EdgeInsets.only(bottom: 12),
      padding: const EdgeInsets.symmetric(horizontal: 14),
      decoration: BoxDecoration(color: Brand.paper, borderRadius: BorderRadius.circular(14), border: Border.all(color: Brand.lineC)),
      child: Row(children: [
        const Icon(Lu.search, size: 16, color: Brand.mutedC),
        const SizedBox(width: 8),
        Expanded(child: TextField(
          onChanged: onChanged,
          style: const TextStyle(fontSize: 12),
          decoration: InputDecoration(hintText: hint, hintStyle: const TextStyle(fontSize: 11.5, color: Brand.mutedC),
              border: InputBorder.none, enabledBorder: InputBorder.none, focusedBorder: InputBorder.none, filled: false, isDense: true,
              contentPadding: const EdgeInsets.symmetric(vertical: 13)),
        )),
      ]),
    );

Widget _note(String text) => Padding(
      padding: const EdgeInsets.symmetric(vertical: 12),
      child: Text(text, textAlign: TextAlign.center, style: T.small),
    );

/// Followers or members as overlapping photos.
Widget _stack(List<TaskPerson> people) => SizedBox(
      height: 26, width: people.isEmpty ? 0 : 26.0 + 17.0 * (people.take(4).length - 1),
      child: Stack(children: [
        for (var i = 0; i < people.take(4).length; i++)
          PositionedDirectional(start: 17.0 * i, child: Container(
            decoration: BoxDecoration(shape: BoxShape.circle, border: Border.all(color: Colors.white, width: 2)),
            child: PersonAvatar(photo: people[i].photo, name: people[i].name, size: 22),
          )),
      ]),
    );

// ------------------------------------------------------------------------------------------------ the three lists
class TasksScreen extends StatefulWidget {
  final int tab;   // 0 mine · 1 team queue · 2 following
  const TasksScreen({super.key, this.tab = 0});
  @override
  State<TasksScreen> createState() => _TasksScreenState();
}

class _TasksScreenState extends State<TasksScreen> {
  static const _tabs = ['mine', 'queue', 'follow'];
  late int _tab = widget.tab;
  String _q = '';
  Timer? _debounce;
  List<TaskRow>? _rows;
  Map<String, dynamic>? _sum;
  bool _failed = false;
  final Set<int> _claiming = {};

  @override
  void initState() { super.initState(); _load(); }
  @override
  void dispose() { _debounce?.cancel(); super.dispose(); }

  Future<void> _load({bool quiet = false}) async {
    try {
      final s = await TasksApi.instance.summary();
      final rows = await TasksApi.instance.list(_tabs[_tab], q: _q);
      if (!mounted) return;
      setState(() { _sum = s; _rows = rows; _failed = false; });
    } catch (_) {
      if (mounted && !quiet) setState(() => _failed = true);
    }
  }

  int _n(String k) => (_sum?[k] as num?)?.toInt() ?? 0;

  Future<void> _open(int id) async {
    await Navigator.of(context).push(MaterialPageRoute(builder: (_) => TaskScreen(id: id)));
    _load(quiet: true);
  }

  Future<void> _claim(TaskRow r) async {
    if (!await askFirst(context, L(context, 'استلام المهمة', 'Claim the task'), L(context, 'تصبح «${r.title}» مكلَّفة لك، ويختفي زر الاستلام عند باقي الفريق.', '"${r.title}" becomes yours and leaves the team queue.'), yes: L(context, 'استلمها', 'Claim'))) return;
    setState(() => _claiming.add(r.id));
    final res = await TasksApi.instance.claim(r.id);
    if (!mounted) return;
    setState(() => _claiming.remove(r.id));
    if (res['ok'] == true) { _say(context, L(context, 'استلمت المهمة، وهي الآن في مهامك.', 'Claimed: it is now in your tasks.')); _open(r.id); }
    else { _say(context, _why(context, res)); _load(quiet: true); }
  }

  @override
  Widget build(BuildContext context) {
    final rows = _rows ?? const <TaskRow>[];
    final eyebrow = switch (_tab) {
      1 => L(context, 'مهام فرقك التي لم تُسنَد لأحد بعد', 'Your teams\' unassigned tasks'),
      2 => L(context, 'تصلك أخبارها دون أن تكون مكلَّفاً بها', 'News of them reaches you without being assigned'),
      _ => L(context, 'ما عليك اليوم، وما ينتظر فريقك', 'What is on you today, and what waits for your team'),
    };
    return ExecFrame(
      child: ExecBody(onRefresh: _load, children: [
        BackLink(L(context, 'مساحات العمل', 'Workspaces')),
        PageHead(L(context, 'المهام', 'Tasks'), eyebrow: eyebrow),
        if (_tab == 0 && _sum != null) _summary(context),
        ChipTabs(
          items: [
            L(context, 'مهامي · ${_n('open')}', 'Mine · ${_n('open')}'),
            L(context, 'طابور الفريق · ${_n('queue')}', 'Team queue · ${_n('queue')}'),
            L(context, 'أتابعها', 'Following'),
          ],
          index: _tab,
          onTap: (i) { setState(() { _tab = i; _rows = null; }); _load(); },
        ),
        if (_tab == 1) _banner(Lu.usersRound, L(context, 'مهام لم تُسنَد لأحد بعد. من يستلمها تصبح له، ويختفي زر الاستلام عند الباقين.', 'Tasks no one holds yet. Whoever claims one owns it, and the button disappears for the rest.')),
        _search(context, L(context, 'ابحث بعنوان المهمة', 'Search by task title'), (v) {
          _debounce?.cancel();
          _debounce = Timer(const Duration(milliseconds: 400), () { _q = v.trim(); _load(); });
        }),
        if (_failed)
          EmptyNote(icon: Lu.wifiOff, title: L(context, 'تعذّر التحميل', 'Could not load'), text: L(context, 'اسحب للأسفل لإعادة المحاولة.', 'Pull down to try again.'))
        else if (_rows == null)
          const Padding(padding: EdgeInsets.all(30), child: Center(child: CircularProgressIndicator()))
        else if (rows.isEmpty)
          EmptyNote(
            icon: _tab == 1 ? Lu.usersRound : Lu.circleCheck,
            title: switch (_tab) { 1 => L(context, 'الطابور فارغ', 'The queue is empty'), 2 => L(context, 'لا تتابع مهمة بعد', 'You follow no task yet'), _ => L(context, 'لا مهام مفتوحة عليك', 'No open tasks on you') },
            text: switch (_tab) {
              1 => L(context, 'تظهر هنا مهام فرقك التي لم يستلمها أحد.', 'Your teams\' unclaimed tasks appear here.'),
              2 => L(context, 'افتح أي مهمة واضغط «تابِع» لتصلك أخبارها.', 'Open any task and press Follow to get its news.'),
              _ => L(context, 'تصلك هنا المهام المسندة إليك.', 'Tasks assigned to you arrive here.'),
            },
          )
        else
          _card([for (final r in rows) _row(context, r)]),
        if (_tab == 0) _note(L(context, 'المهام التي أنشأها النظام تُغلق وحدها حين يُنجز العمل في شاشته، ويُسجَّل لمن أنجزه', 'Tasks the system raised close themselves when the work is done on its screen, and record who did it')),
        if (_tab == 2) _note(L(context, 'يُبلَّغ المتابع عند اكتمال المهمة أو إعادة فتحها أو إلغائها أو تغيير مكلَّفها أو موعدها', 'Followers are told when a task is completed, reopened, cancelled, reassigned or re-dated')),
        if (_tab == 0 && _sum?['canCreate'] == true)
          _Btn(L(context, 'مهمة جديدة', 'New task'), primary: true, onTap: () async {
            final made = await Navigator.of(context).push<bool>(MaterialPageRoute(builder: (_) => TaskNewScreen(canRepeat: _sum?['canRepeat'] == true)));
            if (made == true) _load(quiet: true);
          }),
      ]),
    );
  }

  Widget _summary(BuildContext context) => Container(
        margin: const EdgeInsets.only(bottom: 16),
        decoration: BoxDecoration(color: Brand.paper, borderRadius: BorderRadius.circular(22), border: Border.all(color: Brand.lineC)),
        child: Column(children: [
          Padding(
            padding: const EdgeInsets.fromLTRB(18, 16, 18, 14),
            child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              Row(children: [
                Container(width: 3, height: 14, color: Brand.gold),
                const SizedBox(width: 8),
                Expanded(child: Text(L(context, 'مهامك المفتوحة', 'Your open tasks'), style: T.label)),
                const Icon(Lu.listChecks, size: 17, color: Brand.support),
              ]),
              const SizedBox(height: 6),
              Text('${_n('open')}', style: const TextStyle(fontSize: 30, fontWeight: FontWeight.w600, color: Brand.inkC, height: 1.3)),
              Text(L(context, 'أُغلق هذا الأسبوع: ${_n('doneThisWeek')}', 'Closed this week: ${_n('doneThisWeek')}'), style: T.small),
            ]),
          ),
          Container(
            decoration: const BoxDecoration(color: Brand.page, borderRadius: BorderRadius.vertical(bottom: Radius.circular(22))),
            padding: const EdgeInsets.symmetric(vertical: 12),
            child: Row(children: [
              _cell(L(context, 'اليوم', 'Today'), _n('today')),
              _cell(L(context, 'متأخرة', 'Overdue'), _n('overdue'), bad: _n('overdue') > 0),
              _cell(L(context, 'أتابعها', 'Following'), _n('following'), onTap: () { setState(() { _tab = 2; _rows = null; }); _load(); }),
            ]),
          ),
        ]),
      );

  Widget _cell(String label, int v, {bool bad = false, VoidCallback? onTap}) => Expanded(
        child: GestureDetector(
          onTap: onTap,
          child: Column(children: [
            Text(label, style: T.small),
            const SizedBox(height: 2),
            Text('$v', style: TextStyle(fontSize: 15, fontWeight: FontWeight.w600, color: bad ? Brand.badC : Brand.inkC)),
          ]),
        ),
      );

  Widget _row(BuildContext context, TaskRow r) {
    final meta = <Widget>[
      if (_tab == 2 && r.assignee != null) Text(r.assignee!.name, style: T.small),
      if (_tab == 1 && r.team != null) Text(r.team!, style: T.small),
      Row(mainAxisSize: MainAxisSize.min, children: [
        Icon(r.done ? Lu.check : (r.overdue ? Lu.alarmClock : Lu.calendar), size: 12, color: r.overdue ? Brand.badC : Brand.mutedC),
        const SizedBox(width: 3),
        Text(r.done ? L(context, 'تمّت', 'Done') : (r.overdue ? L(context, 'متأخرة · ${dueText(context, r.due)}', 'Overdue · ${dueText(context, r.due)}') : dueText(context, r.due)),
            style: TextStyle(fontSize: 10, color: r.overdue ? Brand.badC : Brand.mutedC)),
      ]),
      if (r.recurring) _chip(Lu.repeat, L(context, 'متكررة', 'Recurring')),
      if (r.auto) _chip(Lu.sparkles, L(context, 'من النظام', 'From the system')),
      if (r.source != null && !r.auto && !r.recurring) _chip(Lu.link, r.source!),
      if (r.parentId != null) _chip(Lu.listTree, L(context, 'فرعية', 'Sub-task')),
      if (r.subTotal > 0) _chip(Lu.listTree, L(context, 'الفرعية: ${r.subDone} من ${r.subTotal}', 'Sub-tasks: ${r.subDone} of ${r.subTotal}')),
    ];
    return InkWell(
      onTap: () => _open(r.id),
      child: Padding(
        padding: const EdgeInsets.symmetric(vertical: 12),
        child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
          if (_tab == 2 && r.assignee != null) PersonAvatar(photo: r.assignee!.photo, name: r.assignee!.name, size: 26) else _check(r.done),
          const SizedBox(width: 10),
          Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Text(r.title, style: TextStyle(fontSize: 12, fontWeight: FontWeight.w500, height: 1.5,
                color: r.done ? Brand.mutedC : Brand.inkC, decoration: r.done ? TextDecoration.lineThrough : null)),
            const SizedBox(height: 4),
            Wrap(spacing: 6, runSpacing: 4, crossAxisAlignment: WrapCrossAlignment.center, children: meta),
          ])),
          const SizedBox(width: 8),
          if (_tab == 1)
            _claiming.contains(r.id)
                ? const SizedBox(width: 18, height: 18, child: CircularProgressIndicator(strokeWidth: 2))
                : Material(
                    color: Brand.navy, borderRadius: BorderRadius.circular(10),
                    child: InkWell(borderRadius: BorderRadius.circular(10), onTap: () => _claim(r),
                        child: Padding(padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 6),
                            child: Text(L(context, 'استلمها', 'Claim'), style: const TextStyle(fontSize: 10, fontWeight: FontWeight.w600, color: Colors.white)))),
                  )
          else
            _priorityTag(context, r.priority),
        ]),
      ),
    );
  }
}

Widget _banner(IconData icon, String text) => Container(
      margin: const EdgeInsets.only(bottom: 12),
      padding: const EdgeInsets.all(12),
      decoration: BoxDecoration(color: Brand.soft, borderRadius: BorderRadius.circular(14)),
      child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Icon(icon, size: 16, color: Brand.blue),
        const SizedBox(width: 8),
        Expanded(child: Text(text, style: const TextStyle(fontSize: 11, color: Brand.inkC, height: 1.5))),
      ]),
    );

// ------------------------------------------------------------------------------------------------ one task
class TaskScreen extends StatefulWidget {
  final int id;
  const TaskScreen({super.key, required this.id});
  @override
  State<TaskScreen> createState() => _TaskScreenState();
}

class _TaskScreenState extends State<TaskScreen> {
  Map<String, dynamic>? _t;
  List<Map<String, dynamic>> _comments = const [];
  bool _failed = false, _busy = false;
  Timer? _tick;

  @override
  void initState() {
    super.initState();
    _load();
    _tick = Timer.periodic(const Duration(seconds: 1), (_) { if (mounted && _t?['timer']?['runningHere'] == true) setState(() {}); });
  }

  @override
  void dispose() { _tick?.cancel(); super.dispose(); }

  Future<void> _load() async {
    final t = await TasksApi.instance.task(widget.id);
    final c = t == null ? const <Map<String, dynamic>>[] : await TasksApi.instance.comments(widget.id);
    if (!mounted) return;
    setState(() { _t = t; _comments = c; _failed = t == null; });
  }

  Map<String, dynamic> get _can => (_t?['can'] as Map?)?.cast<String, dynamic>() ?? const {};
  String get _title => _t?['title'] as String? ?? '';

  Future<void> _act(String title, String text, Future<Map<String, dynamic>> Function() call, String done, {String? yes}) async {
    if (!await askFirst(context, title, text, yes: yes)) return;
    setState(() => _busy = true);
    final r = await call();
    if (!mounted) return;
    setState(() => _busy = false);
    _say(context, r['ok'] == true ? done : _why(context, r));
    _load();
  }

  /// The running timer: today's logged hours plus the time since it started here.
  String _clock() {
    final tm = (_t?['timer'] as Map?) ?? const {};
    var secs = (((tm['todayHours'] as num?) ?? 0) * 3600).round();
    if (tm['runningHere'] == true) {
      final s = taskLocal(tm['startedAt']);
      if (s != null) {
        // the server writes the timer's start in UTC
        final started = DateTime.utc(s.year, s.month, s.day, s.hour, s.minute, s.second).toLocal();
        secs += DateTime.now().difference(started).inSeconds.clamp(0, 86400);
      }
    }
    String two(int v) => v.toString().padLeft(2, '0');
    return '${two(secs ~/ 3600)}:${two(secs % 3600 ~/ 60)}:${two(secs % 60)}';
  }

  @override
  Widget build(BuildContext context) {
    final t = _t;
    if (t == null) {
      return ExecFrame(child: ExecBody(children: [
        BackLink(L(context, 'المهام', 'Tasks')),
        if (_failed)
          EmptyNote(icon: Lu.lock, title: L(context, 'لا يمكن فتح هذه المهمة', 'This task cannot be opened'), text: L(context, 'غير موجودة أو ليست لك صلاحية قراءتها.', 'It does not exist or you may not read it.'))
        else
          const Padding(padding: EdgeInsets.all(30), child: Center(child: CircularProgressIndicator())),
      ]));
    }
    final status = t['status'] as String? ?? 'New';
    final done = status == 'Done';
    final assignee = TaskPerson.of(t['assignee']);
    final tags = ((t['tags'] as List?) ?? const []).map((e) => '$e').toList();
    final subs = ((t['subtasks'] as List?) ?? const []).cast<Map<String, dynamic>>();
    final followers = ((t['followers'] as List?) ?? const []).map(TaskPerson.of).whereType<TaskPerson>().toList();
    final parent = t['parent'] as Map?;
    final hold = t['hold'] as String? ?? 'none';
    final timer = (t['timer'] as Map?) ?? const {};
    final eyebrow = '#${t['id']}${t['auto'] == true ? L(context, ' · من النظام', ' · from the system') : ''}${t['recurring'] == true ? L(context, ' · متكررة', ' · recurring') : ''}';
    final due = taskLocal(t['due']);

    return ExecFrame(
      child: ExecBody(onRefresh: _load, children: [
        BackLink(L(context, 'المهام', 'Tasks')),
        // the task's title can be a whole sentence (system tasks name their record): smaller than a page title
        Text(eyebrow, style: T.eyebrow),
        const SizedBox(height: 3),
        Text(_title, style: T.h1.copyWith(fontSize: _title.length > 40 ? 17 : 21, height: 1.6)),
        if ((t['description'] as String?)?.trim().isNotEmpty == true)
          Padding(padding: const EdgeInsets.only(top: 6), child: Text((t['description'] as String).trim(), style: T.sub)),
        const SizedBox(height: 14),
        DataList(children: [
          KV(L(context, 'الحالة', 'Status'), '', trailing: Tag.info(statusLabel(context, status))),
          KV(L(context, 'المكلَّف', 'Assignee'), '', trailing: assignee == null
              ? Text(L(context, 'في طابور الفريق', 'In the team queue'), style: const TextStyle(fontSize: 11.5, color: Brand.inkC))
              : Row(mainAxisSize: MainAxisSize.min, children: [PersonAvatar(photo: assignee.photo, name: assignee.name, size: 22), const SizedBox(width: 6),
                  Text(assignee.name, style: const TextStyle(fontSize: 11.5, fontWeight: FontWeight.w500, color: Brand.inkC))])),
          KV(L(context, 'الاستحقاق', 'Due'), '', trailing: Text(dueText(context, due),
              style: TextStyle(fontSize: 11.5, fontWeight: FontWeight.w500, color: t['overdue'] == true ? Brand.badC : Brand.inkC))),
          KV(L(context, 'الأولوية', 'Priority'), priorityLabel(context, t['priority'] as String? ?? 'Normal')),
          if (tags.isNotEmpty) KV(L(context, 'الوسوم', 'Tags'), '', trailing: Wrap(spacing: 4, children: [for (final g in tags) _chip(null, g)])),
          if (hold != 'none')
            KV(L(context, 'التعليق', 'Pause'), '', trailing: hold == 'onHold' ? Tag.bad(L(context, 'معلّقة', 'On hold')) : Tag.info(L(context, 'بانتظار موافقة المدير', 'Awaiting the manager'))),
        ]),
        if (parent != null) ...[
          const SizedBox(height: 10),
          DataList(children: [
            ItemRow(leading: const IconBox(icon: Lu.cornerLeftUp), title: '${parent['title']}', subtitle: L(context, 'المهمة الأم', 'Parent task'),
                onTap: () => Navigator.of(context).push(MaterialPageRoute(builder: (_) => TaskScreen(id: (parent['id'] as num).toInt())))),
          ]),
        ],
        if (t['source'] != null) ...[
          const SizedBox(height: 10),
          DataList(children: [
            ItemRow(leading: const IconBox(icon: Lu.link), title: '${t['source']}',
                subtitle: t['auto'] == true ? L(context, 'تُغلق المهمة وحدها حين يُنجز العمل في شاشته', 'The task closes itself when the work is done on its screen') : L(context, 'مصدر المهمة', 'Where the task came from')),
          ]),
        ],
        if (_can['edit'] == true && !done) _timerCard(context, timer),
        if (parent == null && (subs.isNotEmpty || _can['addSub'] == true)) ..._subTasks(context, subs, (t['subDone'] as num?)?.toInt() ?? 0),
        _followRow(context, followers, t['following'] == true),
        if (_comments.isNotEmpty) ...[
          SectionHeading(L(context, 'آخر تعليق', 'Last comment'), action: L(context, 'الكل · ${_comments.length}', 'All · ${_comments.length}'), onAction: () => _allComments(context)),
          _commentRow(_comments.last),
        ],
        const SizedBox(height: 14),
        if (_busy) const Padding(padding: EdgeInsets.all(8), child: Center(child: CircularProgressIndicator())) else _actions(context, t, status, hold),
      ]),
    );
  }

  Widget _timerCard(BuildContext context, Map timer) {
    final running = timer['runningHere'] == true;
    return Container(
      margin: const EdgeInsets.only(top: 10),
      padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 10),
      decoration: BoxDecoration(color: Brand.navy, borderRadius: BorderRadius.circular(18)),
      child: Row(children: [
        const Icon(Lu.timer, size: 18, color: Colors.white),
        const SizedBox(width: 10),
        Directionality(textDirection: TextDirection.ltr, child: Text(_clock(), style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w600, color: Colors.white, letterSpacing: .5))),
        const SizedBox(width: 10),
        Expanded(child: Text(timer['runningElsewhere'] == true && !running
            ? L(context, 'مؤقتك يعمل على مهمة أخرى', 'Your timer runs on another task')
            : L(context, 'الوقت المسجّل اليوم', 'Time logged today'), style: const TextStyle(fontSize: 10, color: Brand.onNavyMuted))),
        Material(
          color: Colors.white, borderRadius: BorderRadius.circular(10),
          child: InkWell(
            borderRadius: BorderRadius.circular(10),
            onTap: () => _act(
              running ? L(context, 'إيقاف المؤقت', 'Stop the timer') : L(context, 'بدء المؤقت', 'Start the timer'),
              running ? L(context, 'يُحفظ الوقت المسجّل على «$_title» في سجل ساعاتك.', 'The time on "$_title" is saved to your timesheet.')
                      : L(context, 'يبدأ تسجيل وقتك على «$_title».', 'Your time on "$_title" starts being logged.'),
              () => TasksApi.instance.timer(widget.id, !running),
              running ? L(context, 'أُوقف المؤقت وحُفظ الوقت.', 'Timer stopped; the time is saved.') : L(context, 'بدأ المؤقت.', 'Timer started.'),
              yes: running ? L(context, 'إيقاف', 'Stop') : L(context, 'ابدأ', 'Start'),
            ),
            child: Padding(padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 6),
                child: Text(running ? L(context, 'إيقاف', 'Stop') : L(context, 'ابدأ', 'Start'), style: const TextStyle(fontSize: 10, fontWeight: FontWeight.w600, color: Brand.navy))),
          ),
        ),
      ]),
    );
  }

  List<Widget> _subTasks(BuildContext context, List<Map<String, dynamic>> subs, int doneCount) => [
        SectionHeading(L(context, 'المهام الفرعية', 'Sub-tasks'),
            action: _can['addSub'] == true ? L(context, 'إضافة', 'Add') : null, actionIcon: Lu.plus, onAction: () => _addSub(context)),
        if (subs.isNotEmpty) ...[
          ClipRRect(borderRadius: BorderRadius.circular(5), child: LinearProgressIndicator(value: doneCount / subs.length, minHeight: 5, backgroundColor: Brand.soft, color: Brand.blue)),
          Padding(padding: const EdgeInsets.only(top: 6, bottom: 8), child: Text(L(context, 'المكتمل: $doneCount من ${subs.length}', 'Done: $doneCount of ${subs.length}'), style: T.small)),
          _card([
            for (final s in subs)
              InkWell(
                onTap: s['open'] == true ? () async { await Navigator.of(context).push(MaterialPageRoute(builder: (_) => TaskScreen(id: (s['id'] as num).toInt()))); _load(); } : null,
                child: Padding(
                  padding: const EdgeInsets.symmetric(vertical: 11),
                  child: Row(children: [
                    _check(s['status'] == 'Done'),
                    const SizedBox(width: 10),
                    Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                      Text('${s['title']}', style: TextStyle(fontSize: 12, fontWeight: FontWeight.w500,
                          color: s['status'] == 'Done' ? Brand.mutedC : Brand.inkC, decoration: s['status'] == 'Done' ? TextDecoration.lineThrough : null)),
                      const SizedBox(height: 2),
                      Text([
                        if (s['assignee'] is Map) '${(s['assignee'] as Map)['name']}',
                        s['status'] == 'Done' ? L(context, 'تمّت', 'Done') : dueText(context, taskLocal(s['due'])),
                      ].join(' · '), style: T.small),
                    ])),
                    if (s['status'] != 'Done') _priorityTag(context, s['priority'] as String? ?? 'Normal'),
                  ]),
                ),
              ),
          ]),
        ] else
          Text(L(context, 'قسّم المهمة إلى خطوات يُسند كل منها لشخص.', 'Split the task into steps, each for one person.'), style: T.small),
      ];

  Widget _followRow(BuildContext context, List<TaskPerson> followers, bool following) => Container(
        margin: const EdgeInsets.only(top: 12),
        padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 10),
        decoration: BoxDecoration(color: Brand.paper, borderRadius: BorderRadius.circular(18), border: Border.all(color: Brand.lineC)),
        child: Row(children: [
          _stack(followers),
          if (followers.isNotEmpty) const SizedBox(width: 8),
          Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Text(L(context, 'المتابعون: ${followers.length}', 'Followers: ${followers.length}'), style: const TextStyle(fontSize: 11, color: Brand.inkC)),
            if (followers.isNotEmpty) Text(followers.take(3).map((p) => p.name).join('، '), maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontSize: 9, color: Brand.mutedC)),
          ])),
          Material(
            color: Brand.soft, borderRadius: BorderRadius.circular(10),
            child: InkWell(
              borderRadius: BorderRadius.circular(10),
              onTap: () => _act(
                following ? L(context, 'إلغاء المتابعة', 'Unfollow') : L(context, 'متابعة المهمة', 'Follow the task'),
                following ? L(context, 'لن تصلك أخبار «$_title» بعد الآن.', 'You will no longer get news of "$_title".')
                          : L(context, 'تصلك أخبار «$_title» عند اكتمالها أو إعادة فتحها أو تغيير مكلَّفها أو موعدها.', 'You will be told when "$_title" is completed, reopened, reassigned or re-dated.'),
                () => TasksApi.instance.follow(widget.id, !following),
                following ? L(context, 'أُلغيت المتابعة.', 'Unfollowed.') : L(context, 'أنت تتابع المهمة الآن.', 'You now follow the task.'),
              ),
              child: Padding(
                padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 6),
                child: Row(mainAxisSize: MainAxisSize.min, children: [
                  Icon(following ? Lu.bellOff : Lu.bellPlus, size: 13, color: Brand.blue),
                  const SizedBox(width: 4),
                  Text(following ? L(context, 'إلغاء المتابعة', 'Unfollow') : L(context, 'تابِع', 'Follow'), style: const TextStyle(fontSize: 10, fontWeight: FontWeight.w600, color: Brand.blue)),
                ]),
              ),
            ),
          ),
        ]),
      );

  Widget _commentRow(Map<String, dynamic> c) {
    final at = taskLocal(c['at']);
    return Container(
      padding: const EdgeInsets.all(12),
      decoration: BoxDecoration(color: Brand.paper, borderRadius: BorderRadius.circular(16), border: Border.all(color: Brand.lineC)),
      child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
        PersonAvatar(photo: c['photo'] as String?, name: '${c['author'] ?? ''}', size: 30),
        const SizedBox(width: 10),
        Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Text('${c['author'] ?? ''}', style: const TextStyle(fontSize: 11.5, fontWeight: FontWeight.w600, color: Brand.inkC)),
          const SizedBox(height: 2),
          Text('${c['body'] ?? ''}', style: const TextStyle(fontSize: 11, color: Brand.inkC, height: 1.5)),
        ])),
        if (at != null) Text(_hm(at), style: T.small),
      ]),
    );
  }

  void _allComments(BuildContext context) => showModalBottomSheet<void>(
        context: context, backgroundColor: Brand.page, isScrollControlled: true,
        shape: const RoundedRectangleBorder(borderRadius: BorderRadius.vertical(top: Radius.circular(22))),
        builder: (c) => SafeArea(child: ConstrainedBox(
          constraints: BoxConstraints(maxHeight: MediaQuery.of(c).size.height * .75),
          child: ListView(shrinkWrap: true, padding: const EdgeInsets.fromLTRB(22, 18, 22, 18), children: [
            Text(L(c, 'التعليقات', 'Comments'), style: T.h2),
            const SizedBox(height: 12),
            for (final x in _comments) Padding(padding: const EdgeInsets.only(bottom: 8), child: _commentRow(x)),
          ]),
        )),
      );

  Widget _actions(BuildContext context, Map<String, dynamic> t, String status, String hold) {
    final done = status == 'Done';
    final buttons = <Widget>[];
    if (_can['claim'] == true) {
      buttons.add(_Btn(L(context, 'استلمها', 'Claim'), primary: true, onTap: () => _act(L(context, 'استلام المهمة', 'Claim the task'),
          L(context, 'تصبح «$_title» مكلَّفة لك، ويختفي زر الاستلام عند باقي الفريق.', '"$_title" becomes yours and leaves the team queue.'),
          () => TasksApi.instance.claim(widget.id), L(context, 'استلمت المهمة.', 'Claimed.'), yes: L(context, 'استلمها', 'Claim'))));
    } else if (!done && status == 'New' && _can['edit'] == true) {
      buttons.add(_Btn(L(context, 'ابدأ العمل', 'Start work'), primary: true, onTap: () => _act(L(context, 'بدء العمل', 'Start work'),
          L(context, 'تصبح «$_title» قيد التنفيذ.', '"$_title" becomes in progress.'), () => TasksApi.instance.status(widget.id, 'InProgress'), L(context, 'المهمة قيد التنفيذ.', 'The task is in progress.'))));
    } else if (!done && _can['complete'] == true) {
      buttons.add(_Btn(L(context, 'تمّت', 'Done'), primary: true, onTap: () => _act(L(context, 'إتمام المهمة', 'Complete the task'),
          L(context, 'تُسجَّل «$_title» منجزة باسمك، ويُبلَّغ متابعوها.', '"$_title" is recorded as done by you, and its followers are told.'),
          () => TasksApi.instance.status(widget.id, 'Done'), L(context, 'أُنجزت المهمة.', 'Task completed.'), yes: L(context, 'تمّت', 'Done'))));
    }
    if (_can['handover'] == true) buttons.add(_Btn(L(context, 'تسليم', 'Hand over'), onTap: () => _handover(context)));
    if (!done && _can['edit'] == true && hold == 'none') buttons.add(_Btn(L(context, 'تعليق', 'Pause'), onTap: () => _hold(context)));
    if (buttons.isEmpty) return const SizedBox.shrink();
    return Row(children: [for (var i = 0; i < buttons.length; i++) ...[if (i > 0) const SizedBox(width: 8), Expanded(child: buttons[i])]]);
  }

  // ---- pause: a reason, then the manager decides
  Future<void> _hold(BuildContext context) async {
    final reason = await _textSheet(context,
        title: L(context, 'طلب تعليق المهمة', 'Ask to pause the task'),
        label: L(context, 'سبب التعليق', 'Why should it pause'),
        hint: L(context, 'مثال: بانتظار رد المورد', 'e.g. waiting for the supplier'),
        validate: (v) => v.trim().isEmpty ? L(context, 'اكتب سبب التعليق.', 'Write why the task should be paused.') : null,
        submit: L(context, 'إرسال الطلب', 'Send the request'));
    if (reason == null || !context.mounted) return;
    await _act(L(context, 'طلب تعليق', 'Pause request'), L(context, 'يُرسل طلب تعليق «$_title» إلى المدير ليوافق عليه.', 'A request to pause "$_title" goes to the manager.'),
        () => TasksApi.instance.hold(widget.id, reason.trim()), L(context, 'أُرسل الطلب إلى المدير.', 'Request sent to the manager.'), yes: L(context, 'إرسال', 'Send'));
  }

  // ---- hand over: a colleague (lightest load first), then a note of what is done and what remains
  Future<void> _handover(BuildContext context) async {
    final people = await TasksApi.instance.handoverCandidates(widget.id);
    if (!context.mounted) return;
    final who = await showModalBottomSheet<Map<String, dynamic>>(
      context: context, backgroundColor: Brand.page, isScrollControlled: true,
      shape: const RoundedRectangleBorder(borderRadius: BorderRadius.vertical(top: Radius.circular(22))),
      builder: (c) => SafeArea(child: ConstrainedBox(
        constraints: BoxConstraints(maxHeight: MediaQuery.of(c).size.height * .75),
        child: ListView(shrinkWrap: true, padding: const EdgeInsets.fromLTRB(22, 18, 22, 18), children: [
          Text(L(c, 'تسليم المهمة إلى', 'Hand the task over to'), style: T.h2),
          const SizedBox(height: 4),
          Text(L(c, 'المتصلون أولاً، ثم الأقل انشغالاً. يقبلها الزميل أو يعتذر.', 'Online first, then the least busy. The colleague accepts or declines.'), style: T.sub),
          const SizedBox(height: 12),
          if (people.isEmpty) Text(L(c, 'لا يوجد زميل متاح.', 'No colleague is available.'), style: T.sub)
          else DataList(children: [
            for (final p in people)
              ItemRow(
                leading: _personWithDot(p), title: '${p['name']}',
                subtitle: L(c, 'المهام المفتوحة: ${p['openTasks']}', 'Open tasks: ${p['openTasks']}'),
                onTap: () => Navigator.of(c).pop(p),
              ),
          ]),
        ]),
      )),
    );
    if (who == null || !context.mounted) return;
    final note = await _textSheet(context,
        title: L(context, 'تسليم إلى ${who['name']}', 'Hand over to ${who['name']}'),
        label: L(context, 'ما أُنجز وما بقي', 'What is done and what remains'),
        hint: L(context, 'اكتب ما يحتاجه زميلك ليكمل', 'Write what your colleague needs to carry on'),
        validate: (v) => v.trim().length < 10 ? L(context, 'اكتب ملاحظة التسليم (10 أحرف على الأقل).', 'Write the handover note (at least 10 characters).') : null,
        submit: L(context, 'إرسال التسليم', 'Send the handover'), lines: 4);
    if (note == null || !context.mounted) return;
    await _act(L(context, 'تسليم المهمة', 'Hand over'), L(context, 'يُعرض «$_title» على ${who['name']} ليقبله، وتبقى المهمة لك حتى يقبل.', '"$_title" is offered to ${who['name']}; it stays yours until they accept.'),
        () => TasksApi.instance.handover(widget.id, (who['id'] as num).toInt(), note.trim()), L(context, 'أُرسل التسليم، وبانتظار قبول زميلك.', 'Handover sent; waiting for your colleague to accept.'), yes: L(context, 'إرسال', 'Send'));
  }

  // ---- a sub-task: title, who, when, how urgent
  Future<void> _addSub(BuildContext context) async {
    final added = await showModalBottomSheet<bool>(
      context: context, backgroundColor: Brand.page, isScrollControlled: true,
      shape: const RoundedRectangleBorder(borderRadius: BorderRadius.vertical(top: Radius.circular(22))),
      builder: (c) => _SubTaskSheet(parentId: widget.id, parentTitle: _title, defaultAssignee: TaskPerson.of(_t?['assignee'])),
    );
    if (added == true) _load();
  }
}

Widget _personWithDot(Map<String, dynamic> p) => Stack(children: [
      PersonAvatar(photo: p['photo'] as String?, name: '${p['name']}', size: 36),
      if (p['online'] == true)
        PositionedDirectional(end: 0, bottom: 0, child: Container(width: 10, height: 10,
            decoration: BoxDecoration(color: Brand.blue, shape: BoxShape.circle, border: Border.all(color: Colors.white, width: 2)))),
    ]);

/// A short text asked in a bottom sheet; its rule is shown in red under the field. Null when dismissed.
Future<String?> _textSheet(BuildContext context, {required String title, required String label, required String hint,
    required String? Function(String) validate, required String submit, int lines = 3}) {
  final ctrl = TextEditingController();
  String? err;
  return showModalBottomSheet<String>(
    context: context, backgroundColor: Brand.page, isScrollControlled: true,
    shape: const RoundedRectangleBorder(borderRadius: BorderRadius.vertical(top: Radius.circular(22))),
    builder: (c) => StatefulBuilder(builder: (c, set) => Padding(
      padding: EdgeInsets.fromLTRB(22, 18, 22, 18 + MediaQuery.of(c).viewInsets.bottom),
      child: Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.stretch, children: [
        Text(title, style: T.h2),
        const SizedBox(height: 12),
        FieldBox(label: label, child: TextField(controller: ctrl, maxLines: lines, minLines: 1, autofocus: true,
            onChanged: (_) { if (err != null) set(() => err = null); },
            decoration: InputDecoration(hintText: hint, border: InputBorder.none, enabledBorder: InputBorder.none, focusedBorder: InputBorder.none, filled: false, isDense: true, contentPadding: EdgeInsets.zero))),
        fieldError(err),
        const SizedBox(height: 6),
        _Btn(submit, primary: true, onTap: () {
          final e = validate(ctrl.text);
          if (e != null) { set(() => err = e); return; }
          Navigator.of(c).pop(ctrl.text);
        }),
      ]),
    )),
  );
}

/// Whom a task goes to: active colleagues, online first, searchable.
Future<Map<String, dynamic>?> pickPerson(BuildContext context, {String? title}) => showModalBottomSheet<Map<String, dynamic>>(
      context: context, backgroundColor: Brand.page, isScrollControlled: true,
      shape: const RoundedRectangleBorder(borderRadius: BorderRadius.vertical(top: Radius.circular(22))),
      builder: (c) => _PersonPicker(title: title ?? L(context, 'المكلَّف', 'Assignee')),
    );

class _PersonPicker extends StatefulWidget {
  final String title;
  const _PersonPicker({required this.title});
  @override
  State<_PersonPicker> createState() => _PersonPickerState();
}

class _PersonPickerState extends State<_PersonPicker> {
  List<Map<String, dynamic>>? _people;
  Timer? _debounce;
  @override
  void initState() { super.initState(); _find(''); }
  @override
  void dispose() { _debounce?.cancel(); super.dispose(); }
  Future<void> _find(String q) async { final p = await TasksApi.instance.people(q); if (mounted) setState(() => _people = p); }
  @override
  Widget build(BuildContext context) => SafeArea(child: Padding(
        padding: EdgeInsets.only(bottom: MediaQuery.of(context).viewInsets.bottom),
        child: ConstrainedBox(
          constraints: BoxConstraints(maxHeight: MediaQuery.of(context).size.height * .75),
          child: ListView(shrinkWrap: true, padding: const EdgeInsets.fromLTRB(22, 18, 22, 18), children: [
            Text(widget.title, style: T.h2),
            const SizedBox(height: 12),
            _search(context, L(context, 'ابحث بالاسم', 'Search by name'), (v) { _debounce?.cancel(); _debounce = Timer(const Duration(milliseconds: 300), () => _find(v.trim())); }),
            if (_people == null) const Padding(padding: EdgeInsets.all(20), child: Center(child: CircularProgressIndicator()))
            else if (_people!.isEmpty) Text(L(context, 'لا أحد بهذا الاسم.', 'No one by that name.'), style: T.sub)
            else DataList(children: [
              for (final p in _people!)
                ItemRow(leading: _personWithDot(p), title: '${p['name']}${p['me'] == true ? L(context, ' (أنت)', ' (you)') : ''}',
                    subtitle: p['online'] == true ? L(context, 'متصل الآن', 'Online now') : null, onTap: () => Navigator.of(context).pop(p)),
            ]),
          ]),
        ),
      ));
}

Future<DateTime?> _pickDay(BuildContext context, DateTime? current) => showDatePicker(
      context: context, initialDate: current ?? DateTime.now(),
      firstDate: DateTime.now().subtract(const Duration(days: 1)), lastDate: DateTime.now().add(const Duration(days: 730)),
    );

Future<String?> _pickPriority(BuildContext context, String current) => pickFromSheet<String>(context,
    title: L(context, 'الأولوية', 'Priority'), selected: current,
    options: [for (final p in const ['Low', 'Normal', 'High', 'Urgent']) (p, priorityLabel(context, p), null)]);

Widget _value(String text, IconData icon, {Widget? lead}) => Row(children: [
      if (lead != null) ...[lead, const SizedBox(width: 6)],
      Expanded(child: Text(text, maxLines: 1, overflow: TextOverflow.ellipsis)),
      Icon(icon, size: 15, color: Brand.mutedC),
    ]);

class _SubTaskSheet extends StatefulWidget {
  final int parentId;
  final String parentTitle;
  final TaskPerson? defaultAssignee;
  const _SubTaskSheet({required this.parentId, required this.parentTitle, this.defaultAssignee});
  @override
  State<_SubTaskSheet> createState() => _SubTaskSheetState();
}

class _SubTaskSheetState extends State<_SubTaskSheet> {
  final _title = TextEditingController();
  late TaskPerson? _who = widget.defaultAssignee;
  DateTime? _due;
  String _priority = 'Normal';
  Map<String, String> _errors = {};
  bool _busy = false;

  Future<void> _save() async {
    final t = _title.text.trim();
    if (t.isEmpty) { setState(() => _errors = {'title': L(context, 'اكتب عنوان المهمة الفرعية.', 'Write the sub-task title.')}); return; }
    if (!await askFirst(context, L(context, 'إضافة مهمة فرعية', 'Add a sub-task'),
        L(context, 'تُضاف «$t» تحت «${widget.parentTitle}»${_who != null ? ' وتُسند إلى ${_who!.name}' : ''}.', '"$t" is added under "${widget.parentTitle}"${_who != null ? ' for ${_who!.name}' : ''}.'),
        yes: L(context, 'إضافة', 'Add'))) {
      return;
    }
    setState(() => _busy = true);
    final r = await TasksApi.instance.addSubTask(widget.parentId, title: t, assignee: _who?.id, due: _due, priority: _priority);
    if (!mounted) return;
    setState(() => _busy = false);
    if (r['ok'] == true) { _say(context, L(context, 'أُضيفت المهمة الفرعية.', 'Sub-task added.')); Navigator.of(context).pop(true); return; }
    final es = (r['errors'] as Map?)?.map((k, v) => MapEntry('$k'.toLowerCase(), '$v')) ?? {};
    setState(() => _errors = es.isEmpty ? {'title': _why(context, r)} : {
      'title': es['title'] ?? es['form'] ?? es['parent'] ?? '',
      'assignee': es['assigneeemployeeid'] ?? es['assignee'] ?? '',
      'due': es['duedate'] ?? '',
    });
  }

  @override
  Widget build(BuildContext context) => Padding(
        padding: EdgeInsets.fromLTRB(22, 18, 22, 18 + MediaQuery.of(context).viewInsets.bottom),
        child: Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.stretch, children: [
          Text(L(context, 'مهمة فرعية', 'Sub-task'), style: T.h2),
          const SizedBox(height: 12),
          FieldBox(label: L(context, 'العنوان', 'Title'), child: TextField(controller: _title, autofocus: true,
              onChanged: (_) { if (_errors['title']?.isNotEmpty == true) setState(() => _errors = {..._errors, 'title': ''}); },
              decoration: const InputDecoration(border: InputBorder.none, enabledBorder: InputBorder.none, focusedBorder: InputBorder.none, filled: false, isDense: true, contentPadding: EdgeInsets.zero))),
          fieldError(_errors['title']),
          FieldBox(label: L(context, 'المكلَّف', 'Assignee'), onTap: () async {
            final p = await pickPerson(context);
            if (p != null) setState(() { _who = TaskPerson.of(p); _errors = {..._errors, 'assignee': ''}; });
          }, child: _value(_who?.name ?? L(context, 'مكلَّف المهمة الأم', 'The parent task\'s assignee'), Lu.chevronDown,
              lead: _who == null ? null : PersonAvatar(photo: _who!.photo, name: _who!.name, size: 22))),
          fieldError(_errors['assignee']),
          Row(children: [
            Expanded(child: FieldBox(label: L(context, 'الاستحقاق', 'Due'), onTap: () async {
              final d = await _pickDay(context, _due);
              if (d != null) setState(() => _due = d);
            }, child: _value(_due == null ? L(context, 'بلا موعد', 'None') : dayMonth(context, _due!), Lu.calendar))),
            const SizedBox(width: 8),
            Expanded(child: FieldBox(label: L(context, 'الأولوية', 'Priority'), onTap: () async {
              final p = await _pickPriority(context, _priority);
              if (p != null) setState(() => _priority = p);
            }, child: _value(priorityLabel(context, _priority), Lu.chevronDown))),
          ]),
          fieldError(_errors['due']),
          const SizedBox(height: 6),
          _busy ? const Center(child: CircularProgressIndicator()) : _Btn(L(context, 'إضافة', 'Add'), primary: true, onTap: _save),
        ]),
      );
}

// ------------------------------------------------------------------------------------------------ a new task
class TaskNewScreen extends StatefulWidget {
  final bool canRepeat;
  final String? title, sourceUrl, sourceLabel;
  const TaskNewScreen({super.key, this.canRepeat = false, this.title, this.sourceUrl, this.sourceLabel});
  @override
  State<TaskNewScreen> createState() => _TaskNewScreenState();
}

class _TaskNewScreenState extends State<TaskNewScreen> {
  late final _title = TextEditingController(text: widget.title ?? '');
  final _note = TextEditingController();
  Map<String, dynamic>? _who;
  DateTime? _due;
  String _priority = 'Normal';
  int _repeat = 0;   // 0 once · 1 daily · 2 weekly · 3 monthly
  Map<String, String> _errors = {};
  bool _busy = false;

  static const _repeats = [null, 'daily', 'weekly', 'monthly'];

  void _clear(String k) { if (_errors[k]?.isNotEmpty == true) setState(() => _errors = {..._errors, k: ''}); }

  Future<void> _save() async {
    final t = _title.text.trim();
    final e = <String, String>{};
    if (t.isEmpty) e['title'] = L(context, 'اكتب عنوان المهمة.', 'Write the task title.');
    if (t.length > 250) e['title'] = L(context, 'العنوان أطول من 250 حرفًا.', 'The title is longer than 250 characters.');
    if (e.isNotEmpty) { setState(() => _errors = e); return; }
    final whom = _who == null ? L(context, 'لك', 'to you') : L(context, 'إلى ${_who!['name']}', 'to ${_who!['name']}');
    final how = switch (_repeat) {
      1 => L(context, ' كل يوم', ' every day'),
      2 => L(context, ' كل أسبوع', ' every week'),
      3 => L(context, ' كل شهر', ' every month'),
      _ => '',
    };
    if (!await askFirst(context, L(context, 'إنشاء المهمة', 'Create the task'), L(context, 'تُسند «$t» $whom$how.', '"$t" is assigned $whom$how.'), yes: L(context, 'إنشاء', 'Create'))) return;
    setState(() => _busy = true);
    final r = await TasksApi.instance.create(title: t, assignee: (_who?['id'] as num?)?.toInt(), due: _due, priority: _priority,
        note: _note.text.trim(), repeat: _repeats[_repeat], sourceUrl: widget.sourceUrl, sourceLabel: widget.sourceLabel);
    if (!mounted) return;
    setState(() => _busy = false);
    if (r['ok'] == true) {
      _say(context, _repeat == 0
          ? L(context, 'أُنشئت المهمة ووصلت المكلَّف.', 'Task created; the assignee has it.')
          : ((r['raised'] as num?)?.toInt() ?? 0) > 0 ? L(context, 'حُفظ التكرار، وأُنشئت مهمة اليوم.', 'Repeat saved, and today\'s task is created.') : L(context, 'حُفظ التكرار، وتُنشأ المهمة في موعدها.', 'Repeat saved; the task is raised on its day.'));
      Navigator.of(context).pop(true);
      return;
    }
    final es = (r['errors'] as Map?)?.map((k, v) => MapEntry('$k', '$v')) ?? {};
    setState(() => _errors = es.isEmpty ? {'title': _why(context, r)} : es);
  }

  @override
  Widget build(BuildContext context) {
    final whoName = _who == null ? L(context, 'أنا', 'Me') : '${_who!['name']}${_who!['online'] == true ? L(context, ' · متصل', ' · online') : ''}';
    return ExecFrame(
      child: ExecBody(children: [
        BackLink(L(context, 'المهام', 'Tasks')),
        PageHead(L(context, 'مهمة جديدة', 'New task'), eyebrow: L(context, 'تصل المكلَّف فوراً', 'It reaches the assignee at once')),
        FieldBox(label: L(context, 'العنوان', 'Title'), child: TextField(controller: _title, onChanged: (_) => _clear('title'),
            decoration: const InputDecoration(border: InputBorder.none, enabledBorder: InputBorder.none, focusedBorder: InputBorder.none, filled: false, isDense: true, contentPadding: EdgeInsets.zero))),
        fieldError(_errors['title']),
        FieldBox(label: L(context, 'المكلَّف', 'Assignee'), onTap: () async {
          final p = await pickPerson(context);
          if (p != null) { setState(() => _who = p['me'] == true ? null : p); _clear('assignee'); }
        }, child: _value(whoName, Lu.chevronDown, lead: _who == null ? null : PersonAvatar(photo: _who!['photo'] as String?, name: '${_who!['name']}', size: 22))),
        fieldError(_errors['assignee']),
        Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
            FieldBox(label: _repeat == 0 ? L(context, 'الاستحقاق', 'Due') : L(context, 'يبدأ في', 'Starts on'), onTap: () async {
              final d = await _pickDay(context, _due);
              if (d != null) { setState(() => _due = d); _clear('due'); }
            }, child: _value(_due == null ? (_repeat == 0 ? L(context, 'بلا موعد', 'None') : L(context, 'اليوم', 'Today')) : dayMonth(context, _due!), Lu.calendar)),
            fieldError(_errors['due']),
          ])),
          const SizedBox(width: 8),
          Expanded(child: FieldBox(label: L(context, 'الأولوية', 'Priority'), onTap: () async {
            final p = await _pickPriority(context, _priority);
            if (p != null) setState(() => _priority = p);
          }, child: _value(priorityLabel(context, _priority), Lu.chevronDown))),
        ]),
        if (widget.canRepeat) ...[
          ChipTabs(items: [L(context, 'مرة واحدة', 'Once'), L(context, 'يومياً', 'Daily'), L(context, 'أسبوعياً', 'Weekly'), L(context, 'شهرياً', 'Monthly')],
              index: _repeat, onTap: (i) { setState(() => _repeat = i); _clear('repeat'); }),
          fieldError(_errors['repeat'] ?? _errors['frequency']),
        ],
        FieldBox(label: L(context, 'ملاحظة', 'Note'), child: TextField(controller: _note, maxLines: 3, minLines: 1, onChanged: (_) => _clear('note'),
            decoration: InputDecoration(hintText: L(context, 'اختياري', 'Optional'), border: InputBorder.none, enabledBorder: InputBorder.none, focusedBorder: InputBorder.none, filled: false, isDense: true, contentPadding: EdgeInsets.zero))),
        fieldError(_errors['note'] ?? _errors['description']),
        if (widget.sourceUrl != null)
          Container(
            margin: const EdgeInsets.only(top: 4),
            padding: const EdgeInsets.all(12),
            decoration: BoxDecoration(color: Brand.paper, borderRadius: BorderRadius.circular(14), border: Border.all(color: Brand.lineC)),
            child: Row(children: [
              const IconBox(icon: Lu.mail),
              const SizedBox(width: 10),
              Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                Text(L(context, 'من رسالة بريد', 'From a mail message'), style: T.body),
                Text('${widget.sourceLabel ?? ''} · ${L(context, 'يُرفق رابطها، لا محتواها', 'its link is kept, not its content')}', maxLines: 2, overflow: TextOverflow.ellipsis, style: T.small),
              ])),
            ]),
          ),
        const SizedBox(height: 14),
        if (_busy) const Center(child: CircularProgressIndicator())
        else Row(children: [
          Expanded(child: _Btn(L(context, 'إنشاء المهمة', 'Create the task'), primary: true, onTap: _save)),
          const SizedBox(width: 8),
          Expanded(child: _Btn(L(context, 'إلغاء', 'Cancel'), onTap: () => Navigator.of(context).maybePop())),
        ]),
      ]),
    );
  }
}
