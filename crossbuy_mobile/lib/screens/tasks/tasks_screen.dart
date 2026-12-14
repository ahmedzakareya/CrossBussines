import 'dart:async';

import 'package:flutter/material.dart';

import '../../services/tasks_api.dart';
import '../../services/tasks_offline.dart';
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

// ------------------------------------------------------------------------------------------------ offline pieces
// The approved prototype pages tasks-offline · task-offline · tasks-sync (owner 2026-12-14 «yes»).

/// «اليوم 08:40» · «أمس 17:05» · «12 ديسمبر 09:30» — a moment, in the phone's own time.
String whenText(BuildContext c, DateTime utc) {
  final d = utc.toLocal(), now = DateTime.now();
  final diff = DateTime(now.year, now.month, now.day).difference(DateTime(d.year, d.month, d.day)).inDays;
  final day = diff == 0 ? L(c, 'اليوم', 'Today') : diff == 1 ? L(c, 'أمس', 'Yesterday') : dayMonth(c, d);
  return '$day ${_hm(d)}';
}

/// The navy bar: no connection, what is done now stays on the phone, how much waits.
Widget offBar(BuildContext c, int waiting) => Container(
      margin: const EdgeInsets.only(bottom: 12),
      padding: const EdgeInsets.all(12),
      decoration: BoxDecoration(color: Brand.navy, borderRadius: BorderRadius.circular(14)),
      child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
        const Icon(Lu.wifiOff, size: 16, color: Colors.white),
        const SizedBox(width: 8),
        Expanded(child: Text.rich(TextSpan(style: const TextStyle(fontSize: 11, color: Colors.white, height: 1.5), children: [
          TextSpan(text: L(c, 'لا يوجد اتصال. ما تفعله الآن يُحفظ على الجهاز ويُرسل وحده عند عودة الشبكة', 'No connection. What you do now is kept on the phone and sent by itself when the network returns')),
          if (waiting > 0) TextSpan(text: L(c, ' · $waiting بانتظار الإرسال', ' · $waiting waiting to send'), style: const TextStyle(fontWeight: FontWeight.w700)),
        ]))),
      ]),
    );

/// Back online, but something waits for the person's decision.
Widget decideBar(BuildContext c, int n, VoidCallback onTap) => GestureDetector(
      onTap: onTap,
      child: Container(
        margin: const EdgeInsets.only(bottom: 12),
        padding: const EdgeInsets.all(12),
        decoration: BoxDecoration(color: Brand.paper, borderRadius: BorderRadius.circular(14), border: Border.all(color: Brand.badC)),
        child: Row(children: [
          const Icon(Lu.gitCompare, size: 16, color: Brand.badC),
          const SizedBox(width: 8),
          Expanded(child: Text(L(c, '$n من أفعالك على الجهاز تحتاج قرارك', '$n of your phone\'s actions need your decision'), style: const TextStyle(fontSize: 11, color: Brand.inkC))),
          Icon(isAr(c) ? Lu.arrowLeft : Lu.arrowRight, size: 14, color: Brand.badC),
        ]),
      ),
    );

Widget pendingTag(BuildContext c) => Row(mainAxisSize: MainAxisSize.min, children: [
      const Icon(Lu.cloudUpload, size: 12, color: Brand.blue),
      const SizedBox(width: 4),
      Text(L(c, 'بانتظار الإرسال', 'Waiting to send'), style: const TextStyle(fontSize: 9.5, color: Brand.blue)),
    ]);

/// What a queued action is, in one line.
String actionText(BuildContext c, OfflineAction a) => switch (a.kind) {
      'status' => a.data['status'] == 'Done' ? L(c, 'تغيير الحالة إلى «تمّت»', 'Status changed to "Done"') : L(c, 'تغيير الحالة إلى «قيد التنفيذ»', 'Status changed to "In progress"'),
      'comment' => L(c, 'تعليق: «${a.data['body']}»', 'Comment: "${a.data['body']}"'),
      'timer' => L(c, 'وقت المؤقت: ${_minutes(a)} دقيقة', 'Timer: ${_minutes(a)} minutes'),
      'timerStop' => L(c, 'إيقاف المؤقت', 'Timer stopped'),
      'subtask' => L(c, 'مهمة فرعية: «${a.data['title']}»', 'Sub-task: "${a.data['title']}"'),
      'create' => L(c, 'مهمة جديدة لك: «${a.data['title']}»', 'A new task for you: "${a.data['title']}"'),
      _ => a.kind,
    };

int _minutes(OfflineAction a) {
  final s = DateTime.tryParse('${a.data['startedAt']}'), e = DateTime.tryParse('${a.data['endedAt']}');
  return s == null || e == null ? 0 : e.difference(s).inMinutes;
}

IconData actionIcon(OfflineAction a) => switch (a.kind) {
      'status' => Lu.checkCheck,
      'comment' => Lu.messageSquare,
      'timer' || 'timerStop' => Lu.timer,
      'subtask' => Lu.listTree,
      _ => Lu.plus,
    };

/// One queued action as a row: what, when, and its state.
Widget queuedRow(BuildContext c, OfflineAction a, {String? sub}) => Padding(
      padding: const EdgeInsets.symmetric(vertical: 11),
      child: Row(children: [
        IconBox(icon: actionIcon(a)),
        const SizedBox(width: 10),
        Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Text(actionText(c, a), maxLines: 2, overflow: TextOverflow.ellipsis, style: const TextStyle(fontSize: 11.5, fontWeight: FontWeight.w500, color: Brand.inkC, height: 1.5)),
          const SizedBox(height: 2),
          Text(sub ?? _hm(a.at.toLocal()), style: T.small),
        ])),
        const SizedBox(width: 8),
        a.state == 'conflict' ? Tag.bad(L(c, 'تعارض', 'Conflict')) : a.state == 'failed' ? Tag.bad(L(c, 'رُفض', 'Refused')) : pendingTag(c),
      ]),
    );

/// The person's decision on a conflict: who changed what, when, against what the phone did.
String conflictText(BuildContext c, OfflineAction a) {
  final k = a.conflict ?? const {};
  final who = (k['who'] as Map?)?['name'] as String? ?? L(c, 'النظام', 'the system');
  final to = (k['assignee'] as Map?)?['name'] as String? ?? L(c, 'طابور الفريق', 'the team queue');
  final at = DateTime.tryParse('${k['at']}');
  final when = at == null ? '' : L(c, ' الساعة ${_hm(at.toLocal())}', ' at ${_hm(at.toLocal())}');
  final what = switch ('${k['eventType']}') {
    'Task.Reassigned' || 'Task.Assigned' || 'Task.Claimed' || 'Task.HandoverAccepted' || 'Task.AssignedToTeam' =>
        L(c, 'أعاد $who إسناد المهمة إلى $to$when', '$who reassigned the task to $to$when'),
    'Task.Completed' => L(c, 'أنهى $who المهمة$when', '$who completed the task$when'),
    'Task.Reopened' => L(c, 'أعاد $who فتح المهمة$when', '$who reopened the task$when'),
    'Task.Cancelled' => L(c, 'ألغى $who المهمة$when', '$who cancelled the task$when'),
    'Task.DueDateChanged' => L(c, 'غيّر $who موعد المهمة$when', '$who changed the due date$when'),
    'Task.HoldApproved' => L(c, 'عُلّقت المهمة بموافقة $who$when', 'The task was paused, approved by $who$when'),
    'Task.StageChanged' => L(c, 'نقل $who المهمة إلى مرحلة أخرى$when', '$who moved the task to another stage$when'),
    _ => L(c, 'غيّر $who حالة المهمة إلى «${statusLabel(c, '${k['status']}')}»$when', '$who changed the status to "${statusLabel(c, '${k['status']}')}"$when'),
  };
  final mine = L(c, 'وما فعلته على جهازك كان الساعة ${_hm(a.at.toLocal())}.', 'What you did on your phone was at ${_hm(a.at.toLocal())}.');
  return L(c, 'بينما كنت دون اتصال، $what. $mine', 'While you were offline, $what. $mine');
}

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
  DateTime? _copyAt;   // the server's time of the saved list, shown when offline
  OfflineTasks get _off => OfflineTasks.I;

  @override
  void initState() { super.initState(); _off.addListener(_changed); _off.ready().then((_) => _changed()); _load(); }
  @override
  void dispose() { _off.removeListener(_changed); _debounce?.cancel(); super.dispose(); }
  void _changed() { if (mounted) setState(() {}); }

  Future<void> _load({bool quiet = false}) async {
    try {
      final s = await TasksApi.instance.summary();
      final rows = await TasksApi.instance.list(_tabs[_tab], q: _q);
      final at = await TasksApi.instance.listTime(_tabs[_tab]);
      if (!mounted) return;
      setState(() { _sum = s; _rows = rows; _failed = false; _copyAt = at; });
      if (_off.online && _tab == 0) TasksApi.instance.warm(rows);
    } catch (_) {
      if (mounted && !quiet) setState(() => _failed = true);
    }
  }

  /// «أرسل الآن»: sends what waits and shows what happened; still offline says so.
  Future<void> _sendNow() async {
    final r = await _off.sendNow();
    if (!mounted) return;
    if (r == null) { _say(context, L(context, 'لا يزال الجهاز دون اتصال. سيُرسل وحده عند عودة الشبكة.', 'Still offline. It will be sent by itself when the network returns.')); return; }
    await Navigator.of(context).push(MaterialPageRoute(builder: (_) => const TasksSyncScreen()));
    _load(quiet: true);
  }

  void _needsConnection(String what) => _say(context, L(context, '$what يحتاج الاتصال.', '$what needs a connection.'));

  int _n(String k) => (_sum?[k] as num?)?.toInt() ?? 0;

  Future<void> _open(int id) async {
    await Navigator.of(context).push(MaterialPageRoute(builder: (_) => TaskScreen(id: id)));
    _load(quiet: true);
  }

  Future<void> _claim(TaskRow r) async {
    if (!_off.online) { _needsConnection(L(context, 'الاستلام من طابور الفريق', 'Claiming from the team queue')); return; }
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
    final off = !_off.online;
    final made = _tab == 0 ? _off.waiting.where((a) => a.kind == 'create').toList() : const <OfflineAction>[];
    return ExecFrame(
      child: ExecBody(onRefresh: () async { if (_off.waiting.isNotEmpty) await _off.sendNow(); await _load(); }, children: [
        BackLink(L(context, 'مساحات العمل', 'Workspaces')),
        PageHead(L(context, 'المهام', 'Tasks'),
            eyebrow: off && _copyAt != null ? L(context, 'آخر تحديث من الخادم: ${whenText(context, _copyAt!)}', 'Last update from the server: ${whenText(context, _copyAt!)}') : eyebrow),
        if (off) offBar(context, _off.waiting.length)
        else if (_off.needsDecision.isNotEmpty)
          decideBar(context, _off.needsDecision.length, () async {
            await Navigator.of(context).push(MaterialPageRoute(builder: (_) => const TasksSyncScreen()));
            _load(quiet: true);
          }),
        if (_tab == 0 && _sum != null && !off) _summary(context),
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
        _search(context, off ? L(context, 'البحث يعمل على المهام المحفوظة في الجهاز', 'Search works on the tasks kept on the phone') : L(context, 'ابحث بعنوان المهمة', 'Search by task title'), (v) {
          _debounce?.cancel();
          _debounce = Timer(const Duration(milliseconds: 400), () { _q = v.trim(); _load(); });
        }),
        if (_failed)
          EmptyNote(icon: Lu.wifiOff, title: L(context, 'تعذّر التحميل', 'Could not load'),
              text: off ? L(context, 'لا توجد نسخة محفوظة من هذه القائمة على الجهاز بعد. تُحفظ عند فتحها والاتصال متاح.', 'No copy of this list is kept on the phone yet. It is kept when you open it online.')
                        : L(context, 'اسحب للأسفل لإعادة المحاولة.', 'Pull down to try again.'))
        else if (_rows == null)
          const Padding(padding: EdgeInsets.all(30), child: Center(child: CircularProgressIndicator()))
        else if (rows.isEmpty && made.isEmpty)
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
          _card([
            for (final a in made) _madeRow(context, a),
            for (final r in rows) _row(context, r),
          ]),
        if (off) _note(L(context, 'يعمل دون اتصال: الإنجاز، والتعليق، والمؤقت، والمهام الفرعية، وإنشاء مهمة لنفسك. ويحتاج الاتصال: الإسناد لغيرك، والاستلام من طابور الفريق، والمرفقات الكبيرة.',
            'Works offline: completing, commenting, the timer, sub-tasks, and a task for yourself. Needs a connection: assigning to others, claiming from the team queue, and big attachments.'))
        else if (_tab == 0) _note(L(context, 'المهام التي أنشأها النظام تُغلق وحدها حين يُنجز العمل في شاشته، ويُسجَّل لمن أنجزه', 'Tasks the system raised close themselves when the work is done on its screen, and record who did it')),
        if (_off.waiting.isNotEmpty) ...[
          _Btn(_off.sending ? L(context, 'جارٍ الإرسال…', 'Sending…') : off ? L(context, 'أرسل الآن', 'Send now') : L(context, 'عاد الاتصال — أرسل الآن', 'Back online — send now'),
              primary: true, onTap: _off.sending ? null : _sendNow),
          const SizedBox(height: 8),
        ],
        if (_tab == 2) _note(L(context, 'يُبلَّغ المتابع عند اكتمال المهمة أو إعادة فتحها أو إلغائها أو تغيير مكلَّفها أو موعدها', 'Followers are told when a task is completed, reopened, cancelled, reassigned or re-dated')),
        if (_tab == 0 && _sum?['canCreate'] == true)
          _Btn(L(context, 'مهمة جديدة', 'New task'), primary: _off.waiting.isEmpty, onTap: () async {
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

  /// A task created on the phone, not yet on the server: shown first, not openable until it is sent.
  Widget _madeRow(BuildContext context, OfflineAction a) => Padding(
        padding: const EdgeInsets.symmetric(vertical: 12),
        child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
          _check(false),
          const SizedBox(width: 10),
          Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Text('${a.data['title']}', style: const TextStyle(fontSize: 12, fontWeight: FontWeight.w500, height: 1.5, color: Brand.inkC)),
            const SizedBox(height: 4),
            Text(L(context, 'أُنشئت على الجهاز ${_hm(a.at.toLocal())}', 'Created on the phone ${_hm(a.at.toLocal())}'), style: const TextStyle(fontSize: 10, color: Brand.mutedC)),
          ])),
          const SizedBox(width: 8),
          pendingTag(context),
        ]),
      );

  Widget _row(BuildContext context, TaskRow raw) {
    // What the phone did to this task and has not sent yet changes how the row reads.
    final mine = _off.forTask(raw.id);
    final doneHere = mine.where((a) => a.kind == 'status' && a.data['status'] == 'Done').firstOrNull;
    final r = doneHere == null ? raw : TaskRow(id: raw.id, title: raw.title, status: 'Done', priority: raw.priority, due: raw.due, auto: raw.auto,
        recurring: raw.recurring, source: raw.source, team: raw.team, parentId: raw.parentId, subTotal: raw.subTotal, subDone: raw.subDone, createdAt: raw.createdAt, assignee: raw.assignee);
    final commentHere = mine.any((a) => a.kind == 'comment');
    if (mine.isNotEmpty) {
      return InkWell(
        onTap: () => _open(r.id),
        child: Padding(
          padding: const EdgeInsets.symmetric(vertical: 12),
          child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
            _check(r.done),
            const SizedBox(width: 10),
            Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              Text(r.title, style: TextStyle(fontSize: 12, fontWeight: FontWeight.w500, height: 1.5,
                  color: r.done ? Brand.mutedC : Brand.inkC, decoration: r.done ? TextDecoration.lineThrough : null)),
              const SizedBox(height: 4),
              Row(mainAxisSize: MainAxisSize.min, children: [
                if (doneHere == null && commentHere) ...[const Icon(Lu.messageSquare, size: 12, color: Brand.mutedC), const SizedBox(width: 3)],
                Text(doneHere != null ? L(context, 'تمّت على الجهاز ${_hm(doneHere.at.toLocal())}', 'Done on the phone ${_hm(doneHere.at.toLocal())}')
                    : commentHere ? L(context, 'تعليق جديد على الجهاز', 'A new comment on the phone') : L(context, 'تغيير على الجهاز', 'A change on the phone'),
                    style: const TextStyle(fontSize: 10, color: Brand.mutedC)),
              ]),
            ])),
            const SizedBox(width: 8),
            mine.any((a) => a.state != 'pending') ? Tag.bad(L(context, 'تحتاج قرارك', 'Needs you')) : pendingTag(context),
          ]),
        ),
      );
    }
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
  DateTime? _copyAt;   // the server's time of the copy on screen
  OfflineTasks get _off => OfflineTasks.I;
  List<OfflineAction> get _mine => _off.forTask(widget.id);

  @override
  void initState() {
    super.initState();
    _off.addListener(_changed);
    _load();
    _tick = Timer.periodic(const Duration(seconds: 1), (_) { if (mounted && _running) setState(() {}); });
  }

  @override
  void dispose() { _off.removeListener(_changed); _tick?.cancel(); super.dispose(); }
  void _changed() { if (mounted) setState(() {}); }

  Future<void> _load() async {
    final t = await TasksApi.instance.task(widget.id);
    final c = t == null ? const <Map<String, dynamic>>[] : await TasksApi.instance.comments(widget.id);
    final at = await TasksApi.instance.taskTime(widget.id);
    if (!mounted) return;
    setState(() { _t = t; _comments = c; _failed = t == null; _copyAt = at; });
  }

  Map<String, dynamic> get _can => (_t?['can'] as Map?)?.cast<String, dynamic>() ?? const {};
  String get _title => _t?['title'] as String? ?? '';

  Future<void> _act(String title, String text, Future<Map<String, dynamic>> Function() call, String done, {String? yes}) async {
    if (!await askFirst(context, title, text, yes: yes)) return;
    setState(() => _busy = true);
    final r = await call();
    if (!mounted) return;
    setState(() => _busy = false);
    _say(context, r['ok'] == true ? done
        : r['offline'] == true ? L(context, 'لا يوجد اتصال، وهذا الإجراء يحتاج الاتصال. أعد المحاولة عند عودة الشبكة.', 'No connection, and this needs one. Try again when the network returns.')
        : _why(context, r));
    _load();
  }

  /// An action that works with no connection: asked first, kept on the phone in order, and sent at once when
  /// the network is there (the server does each one once, at the moment it happened here).
  Future<void> _queue(String kind, Map<String, dynamic> data, String title, String text, {String? yes}) async {
    if (!await askFirst(context, title, '$text${_off.online ? '' : L(context, '\n\nيُحفظ على الجهاز ويُرسل وحده عند عودة الشبكة.', '\n\nIt is kept on the phone and sent by itself when the network returns.')}', yes: yes)) return;
    await _off.add(kind, taskId: widget.id, taskTitle: _title, data: data);
    if (!mounted) return;
    if (_off.online) {
      await _off.sendNow();
      if (!mounted) return;
      final left = _mine.where((a) => a.state != 'pending').firstOrNull;
      if (left != null) { await Navigator.of(context).push(MaterialPageRoute(builder: (_) => const TasksSyncScreen())); }
      _load();
    } else {
      _say(context, L(context, 'حُفظ على الجهاز، ويُرسل عند عودة الشبكة.', 'Kept on the phone; it is sent when the network returns.'));
    }
  }

  void _needsConnection(String what) => _say(context, L(context, '$what يحتاج الاتصال.', '$what needs a connection.'));

  /// The status the person sees: the server's, or what the phone did and has not sent yet.
  String get _status => (_mine.where((a) => a.kind == 'status').lastOrNull?.data['status'] as String?) ?? (_t?['status'] as String? ?? 'New');

  /// The server's timer on this task, unless the phone stopped it; or the phone's own timer.
  bool get _serverRunning => _t?['timer']?['runningHere'] == true && !_mine.any((a) => a.kind == 'timerStop');
  bool get _running => _serverRunning || _off.timerStartFor(widget.id) != null;

  /// The running timer: today's logged hours plus the time since it started here.
  String _clock() {
    final tm = (_t?['timer'] as Map?) ?? const {};
    var secs = (((tm['todayHours'] as num?) ?? 0) * 3600).round();
    final local = _off.timerStartFor(widget.id);
    if (local != null) secs += DateTime.now().toUtc().difference(local).inSeconds.clamp(0, 86400);
    for (final a in _mine.where((a) => a.kind == 'timer')) { secs += _minutes(a) * 60; }
    if (_serverRunning) {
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
        if (_failed && !_off.online)
          EmptyNote(icon: Lu.wifiOff, title: L(context, 'لم تُفتح هذه المهمة على الجهاز من قبل', 'This task was never opened on this phone'),
              text: L(context, 'تُحفظ المهمة على الجهاز عند فتحها والاتصال متاح. افتحها عند عودة الشبكة.', 'A task is kept on the phone when you open it online. Open it when the network returns.'))
        else if (_failed)
          EmptyNote(icon: Lu.lock, title: L(context, 'لا يمكن فتح هذه المهمة', 'This task cannot be opened'), text: L(context, 'غير موجودة أو ليست لك صلاحية قراءتها.', 'It does not exist or you may not read it.'))
        else
          const Padding(padding: EdgeInsets.all(30), child: Center(child: CircularProgressIndicator())),
      ]));
    }
    final off = !_off.online;
    final status = _status;
    final statusHere = _mine.any((a) => a.kind == 'status');
    final done = status == 'Done';
    final waitingHere = _mine;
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
        if (off) offBar(context, _off.waiting.length),
        DataList(children: [
          KV(L(context, 'الحالة', 'Status'), '', trailing: Tag.info(statusHere ? L(context, '${statusLabel(context, status)} · على الجهاز', '${statusLabel(context, status)} · on the phone') : statusLabel(context, status))),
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
          if ((off || waitingHere.isNotEmpty) && _copyAt != null) KV(L(context, 'آخر نسخة من الخادم', 'Last copy from the server'), whenText(context, _copyAt!)),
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
        if (_can['edit'] == true && (!done || _running)) _timerCard(context, timer),
        if (waitingHere.isNotEmpty) ...[
          SectionHeading(L(context, 'بانتظار الإرسال', 'Waiting to send'), count: waitingHere.length,
              action: waitingHere.any((a) => a.state != 'pending') ? L(context, 'قرارك', 'Decide') : null,
              onAction: () async { await Navigator.of(context).push(MaterialPageRoute(builder: (_) => const TasksSyncScreen())); _load(); }),
          _card([for (final a in waitingHere) queuedRow(context, a)]),
          _note(L(context, 'تُرسل الأفعال بالترتيب الذي حدثت به، ويحمل كل فعل رقماً فريداً، فلا يتكرر إن انقطع الإرسال في منتصفه.',
              'Actions are sent in the order they happened, each with its own number, so none is repeated if sending stops halfway.')),
        ],
        if (parent == null && (subs.isNotEmpty || _can['addSub'] == true)) ..._subTasks(context, subs, (t['subDone'] as num?)?.toInt() ?? 0),
        _followRow(context, followers, t['following'] == true),
        if (_comments.isNotEmpty || _can['edit'] == true) ...[
          SectionHeading(_comments.isEmpty ? L(context, 'التعليقات', 'Comments') : L(context, 'آخر تعليق', 'Last comment'),
              action: _can['edit'] == true ? L(context, 'أضف تعليقاً', 'Add a comment') : L(context, 'الكل · ${_comments.length}', 'All · ${_comments.length}'),
              actionIcon: _can['edit'] == true ? Lu.plus : null,
              onAction: () => _can['edit'] == true ? _comment(context) : _allComments(context)),
          if (_comments.isNotEmpty) GestureDetector(onTap: () => _allComments(context), child: _commentRow(_comments.last))
          else Text(L(context, 'لا تعليقات بعد.', 'No comments yet.'), style: T.small),
        ],
        const SizedBox(height: 14),
        if (_busy) const Padding(padding: EdgeInsets.all(8), child: Center(child: CircularProgressIndicator())) else _actions(context, t, status, hold),
      ]),
    );
  }

  /// Start or stop. Online: the server's timer, as before. Offline: the phone's clock, sent as one period later.
  Future<void> _toggleTimer(BuildContext context, Map timer) async {
    final local = _off.timerStartFor(widget.id) != null;
    if (local) {
      if (!await askFirst(context, L(context, 'إيقاف المؤقت', 'Stop the timer'),
          L(context, 'يُحفظ الوقت المسجّل على «$_title» في سجل ساعاتك${_off.online ? '' : '، ويُرسل عند عودة الشبكة'}.', 'The time on "$_title" is saved to your timesheet${_off.online ? '' : ' when the network returns'}.'),
          yes: L(context, 'إيقاف', 'Stop'))) { return; }
      await _off.stopTimer();
      if (_off.online) await _off.sendNow();
      _load();
      return;
    }
    if (_off.online) {
      final running = timer['runningHere'] == true;
      return _act(
        running ? L(context, 'إيقاف المؤقت', 'Stop the timer') : L(context, 'بدء المؤقت', 'Start the timer'),
        running ? L(context, 'يُحفظ الوقت المسجّل على «$_title» في سجل ساعاتك.', 'The time on "$_title" is saved to your timesheet.')
                : L(context, 'يبدأ تسجيل وقتك على «$_title».', 'Your time on "$_title" starts being logged.'),
        () => TasksApi.instance.timer(widget.id, !running),
        running ? L(context, 'أُوقف المؤقت وحُفظ الوقت.', 'Timer stopped; the time is saved.') : L(context, 'بدأ المؤقت.', 'Timer started.'),
        yes: running ? L(context, 'إيقاف', 'Stop') : L(context, 'ابدأ', 'Start'),
      );
    }
    if (_serverRunning) {
      // The server's timer runs on this task: stop it at this moment, sent later.
      return _queue('timerStop', const {}, L(context, 'إيقاف المؤقت', 'Stop the timer'), L(context, 'يتوقف المؤقت على «$_title» عند هذه اللحظة.', 'The timer on "$_title" stops at this moment.'), yes: L(context, 'إيقاف', 'Stop'));
    }
    if (timer['runningElsewhere'] == true) { _say(context, L(context, 'مؤقتك يعمل على مهمة أخرى على الخادم؛ أوقفه من صفحتها أولاً.', 'Your timer runs on another task on the server; stop it from its page first.')); return; }
    if (!await askFirst(context, L(context, 'بدء المؤقت', 'Start the timer'),
        L(context, 'يبدأ تسجيل وقتك على «$_title» على ساعة الجهاز، ويُرسل الوقت عند الاتصال.', 'Your time on "$_title" runs on the phone\'s clock and is sent when online.'), yes: L(context, 'ابدأ', 'Start'))) { return; }
    await _off.startTimer(widget.id, _title);
  }

  Widget _timerCard(BuildContext context, Map timer) {
    final running = _running;
    final onPhone = _off.timerStartFor(widget.id) != null || (!_off.online && running);
    return Container(
      margin: const EdgeInsets.only(top: 10),
      padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 10),
      decoration: BoxDecoration(color: Brand.navy, borderRadius: BorderRadius.circular(18)),
      child: Row(children: [
        const Icon(Lu.timer, size: 18, color: Colors.white),
        const SizedBox(width: 10),
        Directionality(textDirection: TextDirection.ltr, child: Text(_clock(), style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w600, color: Colors.white, letterSpacing: .5))),
        const SizedBox(width: 10),
        Expanded(child: Text(onPhone
            ? L(context, 'المؤقت يعمل على ساعة الجهاز، ويُرسل وقته عند الاتصال', 'The timer runs on the phone\'s clock and its time is sent when online')
            : timer['runningElsewhere'] == true && !running
            ? L(context, 'مؤقتك يعمل على مهمة أخرى', 'Your timer runs on another task')
            : L(context, 'الوقت المسجّل اليوم', 'Time logged today'), style: const TextStyle(fontSize: 10, color: Brand.onNavyMuted, height: 1.5))),
        Material(
          color: Colors.white, borderRadius: BorderRadius.circular(10),
          child: InkWell(
            borderRadius: BorderRadius.circular(10),
            onTap: () => _toggleTimer(context, timer),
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
              onTap: () => !_off.online ? _needsConnection(L(context, 'تغيير المتابعة', 'Changing who follows')) : _act(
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
    final queuedStatus = _mine.where((a) => a.kind == 'status' && a.state == 'pending').lastOrNull;
    if (!_off.online || queuedStatus != null) {
      // The prototype's task-offline: what works here is queued; claiming, handing over and pausing need the network.
      if (queuedStatus != null) {
        buttons.add(_Btn(L(context, 'رجوع للقائمة', 'Back to the list'), onTap: () => Navigator.of(context).maybePop()));
        buttons.add(_Btn(L(context, 'تراجع عن «${statusLabel(context, status)}»', 'Undo "${statusLabel(context, status)}"'), onTap: () async {
          if (!await askFirst(context, L(context, 'تراجع', 'Undo'), L(context, 'يُحذف «${statusLabel(context, status)}» من الجهاز قبل أن يُرسل، وتعود المهمة كما كانت.', '"${statusLabel(context, status)}" is removed from the phone before it is sent, and the task is as it was.'), yes: L(context, 'تراجع', 'Undo'))) return;
          await _off.remove(queuedStatus.id);
        }));
      } else if (!done && status == 'New' && _can['edit'] == true) {
        buttons.add(_Btn(L(context, 'ابدأ العمل', 'Start work'), primary: true, onTap: () => _queue('status', {'status': 'InProgress'},
            L(context, 'بدء العمل', 'Start work'), L(context, 'تصبح «$_title» قيد التنفيذ.', '"$_title" becomes in progress.'))));
      } else if (!done && _can['complete'] == true) {
        buttons.add(_Btn(L(context, 'تمّت', 'Done'), primary: true, onTap: () => _queue('status', {'status': 'Done'},
            L(context, 'إتمام المهمة', 'Complete the task'), L(context, 'تُسجَّل «$_title» منجزة باسمك بوقت إنجازها الآن، ويُبلَّغ متابعوها عند الإرسال.', '"$_title" is recorded as done by you at this moment; its followers are told when it is sent.'), yes: L(context, 'تمّت', 'Done'))));
      }
      if (buttons.isEmpty) return const SizedBox.shrink();
      return Row(children: [for (var i = 0; i < buttons.length; i++) ...[if (i > 0) const SizedBox(width: 8), Expanded(child: buttons[i])]]);
    }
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

  // ---- a comment: written here, kept on the phone when there is no connection, sent once
  Future<void> _comment(BuildContext context) async {
    final body = await _textSheet(context,
        title: L(context, 'تعليق على المهمة', 'Comment on the task'),
        label: L(context, 'التعليق', 'Comment'),
        hint: L(context, 'مثال: أُتلفت 10 علب وسُجّل المحضر', 'e.g. 10 boxes destroyed and the record written'),
        validate: (v) => v.trim().isEmpty ? L(context, 'اكتب التعليق.', 'Write the comment.') : v.trim().length > 4000 ? L(context, 'التعليق أطول من 4000 حرف.', 'The comment is longer than 4000 characters.') : null,
        submit: L(context, 'إضافة التعليق', 'Add the comment'), lines: 4);
    if (body == null || !context.mounted) return;
    await _queue('comment', {'body': body.trim()}, L(context, 'إضافة تعليق', 'Add a comment'),
        L(context, 'يُضاف إلى «$_title»: «${body.trim()}»', 'Added to "$_title": "${body.trim()}"'), yes: L(context, 'إضافة', 'Add'));
  }

  // ---- a sub-task: title, who, when, how urgent
  Future<void> _addSub(BuildContext context) async {
    final added = await showModalBottomSheet<bool>(
      context: context, backgroundColor: Brand.page, isScrollControlled: true,
      shape: const RoundedRectangleBorder(borderRadius: BorderRadius.vertical(top: Radius.circular(22))),
      builder: (c) => _SubTaskSheet(parentId: widget.id, parentTitle: _title, defaultAssignee: TaskPerson.of(_t?['assignee']), offline: !_off.online),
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
  final bool offline;   // kept on the phone; goes to the parent's assignee (choosing someone needs the network)
  const _SubTaskSheet({required this.parentId, required this.parentTitle, this.defaultAssignee, this.offline = false});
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
    if (widget.offline) {
      await OfflineTasks.I.add('subtask', taskId: widget.parentId, taskTitle: widget.parentTitle,
          data: {'title': t, if (_due != null) 'due': ymd(_due!), 'priority': _priority});
      if (!mounted) return;
      _say(context, L(context, 'حُفظت المهمة الفرعية على الجهاز، وتُرسل عند عودة الشبكة.', 'The sub-task is kept on the phone and sent when the network returns.'));
      Navigator.of(context).pop(true);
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
            if (widget.offline) { _say(context, L(context, 'اختيار مكلَّف آخر يحتاج الاتصال.', 'Choosing another assignee needs a connection.')); return; }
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
    if (!OfflineTasks.I.online) {
      // The prototype: with no connection, a task for yourself, once. Assigning to others and repeats need the network.
      if (_who != null) { setState(() => _errors = {'assignee': L(context, 'الإسناد لغيرك يحتاج الاتصال. اتركه «أنا» أو انتظر عودة الشبكة.', 'Assigning to someone else needs a connection. Keep "Me" or wait for the network.')}); return; }
      if (!await askFirst(context, L(context, 'إنشاء المهمة', 'Create the task'),
          L(context, 'تُحفظ «$t» لك على الجهاز، وتُنشأ عند عودة الشبكة.', '"$t" is kept for you on the phone and created when the network returns.'), yes: L(context, 'إنشاء', 'Create'))) { return; }
      await OfflineTasks.I.add('create', data: {'title': t, if (_due != null) 'due': ymd(_due!), 'priority': _priority, if (_note.text.trim().isNotEmpty) 'body': _note.text.trim()});
      if (!mounted) return;
      _say(context, L(context, 'حُفظت المهمة على الجهاز، وتُنشأ عند عودة الشبكة.', 'The task is kept on the phone and created when the network returns.'));
      Navigator.of(context).pop(true);
      return;
    }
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
        if (!OfflineTasks.I.online) offBar(context, OfflineTasks.I.waiting.length),
        FieldBox(label: L(context, 'المكلَّف', 'Assignee'), onTap: () async {
          if (!OfflineTasks.I.online) { setState(() => _errors = {..._errors, 'assignee': L(context, 'الإسناد لغيرك يحتاج الاتصال.', 'Assigning to someone else needs a connection.')}); return; }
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
        if (widget.canRepeat && OfflineTasks.I.online) ...[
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

// ------------------------------------------------------------------------------------------------ the sending result
/// «نتيجة الإرسال» (prototype page tasks-sync): what went, what needs the person's decision, what is still waiting.
/// A conflict never overwrites a newer change by itself: the person applies it to the task as it is now, or removes it.
class TasksSyncScreen extends StatefulWidget {
  const TasksSyncScreen({super.key});
  @override
  State<TasksSyncScreen> createState() => _TasksSyncScreenState();
}

class _TasksSyncScreenState extends State<TasksSyncScreen> {
  OfflineTasks get _off => OfflineTasks.I;
  @override
  void initState() { super.initState(); _off.addListener(_changed); }
  @override
  void dispose() { _off.removeListener(_changed); super.dispose(); }
  void _changed() { if (mounted) setState(() {}); }

  Future<void> _apply(OfflineAction a) async {
    final isComment = a.kind == 'comment';
    if (!await askFirst(context, isComment ? L(context, 'إضافة التعليق', 'Add the comment') : L(context, 'تطبيق ما فعلته', 'Apply what you did'),
        L(context, '«${actionText(context, a)}» يُضاف إلى «${a.taskTitle}» كما هي الآن على الخادم.', '"${actionText(context, a)}" is applied to "${a.taskTitle}" as it is now on the server.'),
        yes: isComment ? L(context, 'أضِفه', 'Add it') : L(context, 'طبّقه', 'Apply it'))) { return; }
    await _off.applyAnyway(a.id);
    await _off.sendNow();
  }

  Future<void> _drop(OfflineAction a) async {
    if (!await askFirst(context, L(context, 'حذف من الجهاز', 'Remove from the phone'),
        L(context, 'يُحذف «${actionText(context, a)}» من الجهاز ولا يُرسل.', '"${actionText(context, a)}" is removed from the phone and never sent.'), yes: L(context, 'احذفه', 'Remove it'))) { return; }
    await _off.remove(a.id);
  }

  String _sentLine(BuildContext c, OfflineAction a) => switch (a.kind) {
        'status' when a.data['status'] == 'Done' => L(c, 'سُجّلت بوقت إنجازها الحقيقي ${_hm(a.at.toLocal())}، لا بوقت الإرسال', 'Recorded at the real time it was done, ${_hm(a.at.toLocal())}, not when it was sent'),
        'create' => L(c, 'أُنشئت ووصلتك', 'Created, and it is yours'),
        _ => L(c, 'أُضيفت إلى «${a.taskTitle}»', 'Added to "${a.taskTitle}"'),
      };

  Widget _count(String label, int n, {bool bad = false}) => Expanded(child: Column(children: [
        Text(label, style: T.small),
        const SizedBox(height: 2),
        Text('$n', style: TextStyle(fontSize: 18, fontWeight: FontWeight.w600, color: bad && n > 0 ? Brand.badC : Brand.inkC)),
      ]));

  @override
  Widget build(BuildContext context) {
    final r = _off.lastReport;
    final sent = r?.sent ?? const <OfflineAction>[];
    final decide = _off.needsDecision;
    final left = _off.waiting;
    return ExecFrame(
      child: ExecBody(children: [
        BackLink(L(context, 'المهام', 'Tasks')),
        PageHead(L(context, 'نتيجة الإرسال', 'Sending result'),
            eyebrow: r == null ? null : L(context, '${whenText(context, r.at.toUtc())} · عاد الاتصال', '${whenText(context, r.at.toUtc())} · back online')),
        Container(
          margin: const EdgeInsets.only(bottom: 14),
          padding: const EdgeInsets.symmetric(vertical: 14),
          decoration: BoxDecoration(color: Brand.paper, borderRadius: BorderRadius.circular(22), border: Border.all(color: Brand.lineC)),
          child: Row(children: [
            _count(L(context, 'أُرسلت', 'Sent'), sent.length),
            _count(L(context, 'تحتاج قرارك', 'Need you'), decide.length, bad: true),
            _count(L(context, 'بقيت', 'Left'), left.length),
          ]),
        ),
        if (sent.isNotEmpty)
          _card([
            for (final a in sent)
              Padding(
                padding: const EdgeInsets.symmetric(vertical: 11),
                child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
                  _check(true),
                  const SizedBox(width: 10),
                  Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                    Text(a.kind == 'status' ? '«${statusLabel(context, '${a.data['status']}')}»: ${a.taskTitle}' : actionText(context, a),
                        style: const TextStyle(fontSize: 12, fontWeight: FontWeight.w500, color: Brand.inkC, height: 1.5)),
                    const SizedBox(height: 2),
                    Text(_sentLine(context, a), style: T.small),
                  ])),
                ]),
              ),
          ]),
        for (final a in decide) ...[
          SectionHeading(a.state == 'conflict' ? L(context, 'تحتاج قرارك', 'Needs your decision') : L(context, 'رفضها الخادم', 'Refused by the server')),
          Container(
            padding: const EdgeInsets.all(12),
            decoration: BoxDecoration(color: Brand.paper, borderRadius: BorderRadius.circular(14), border: Border.all(color: Brand.badC)),
            child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
              Icon(a.state == 'conflict' ? Lu.gitCompare : Lu.circleAlert, size: 16, color: Brand.badC),
              const SizedBox(width: 8),
              Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                Text(a.taskTitle, style: const TextStyle(fontSize: 12, fontWeight: FontWeight.w600, color: Brand.inkC)),
                const SizedBox(height: 3),
                Text(a.state == 'conflict' ? conflictText(context, a) : (a.error ?? L(context, 'رفض الخادم هذا الإجراء.', 'The server refused this action.')),
                    style: const TextStyle(fontSize: 11, color: Brand.inkC, height: 1.5)),
              ])),
            ]),
          ),
          const SizedBox(height: 10),
          DataList(children: [
            if (a.state == 'conflict')
              KV(L(context, 'على الخادم', 'On the server'), (a.conflict?['assignee'] as Map?)?['name'] != null
                  ? L(context, 'المكلَّف: ${(a.conflict!['assignee'] as Map)['name']}', 'Assignee: ${(a.conflict!['assignee'] as Map)['name']}')
                  : statusLabel(context, '${a.conflict?['status']}')),
            KV(L(context, 'على جهازك', 'On your phone'), '${actionText(context, a)} · ${_hm(a.at.toLocal())}'),
          ]),
          if (a.state == 'conflict')
            _note(L(context, 'لا يكتب الجهاز فوق تغيير أحدث منه دون سؤالك.${a.kind == 'comment' ? ' والتعليق لا يتعارض مع الإسناد، فيمكن إضافته كما هو.' : ''}',
                'The phone never writes over a newer change without asking you.${a.kind == 'comment' ? ' A comment does not clash with a reassignment, so it can be added as it is.' : ''}')),
          const SizedBox(height: 6),
          Row(children: [
            if (a.state == 'conflict') ...[
              Expanded(child: _Btn(a.kind == 'comment' ? L(context, 'أضِف تعليقي للمهمة كما هي الآن', 'Add my comment to the task as it is now') : L(context, 'طبّقه على المهمة كما هي الآن', 'Apply it to the task as it is now'),
                  primary: true, onTap: _off.sending ? null : () => _apply(a))),
              const SizedBox(width: 8),
            ],
            Expanded(child: _Btn(a.kind == 'comment' ? L(context, 'احذف تعليقي', 'Delete my comment') : L(context, 'احذفه', 'Remove it'), onTap: () => _drop(a))),
          ]),
        ],
        if (left.isNotEmpty) ...[
          SectionHeading(L(context, 'بانتظار الإرسال', 'Waiting to send'), count: left.length),
          _card([for (final a in left) queuedRow(context, a, sub: '${a.taskTitle.isEmpty ? '' : '${a.taskTitle} · '}${_hm(a.at.toLocal())}')]),
          const SizedBox(height: 10),
          _Btn(_off.sending ? L(context, 'جارٍ الإرسال…', 'Sending…') : L(context, 'أرسل الآن', 'Send now'), primary: true, onTap: _off.sending ? null : () async {
            final res = await _off.sendNow();
            if (res == null && context.mounted) _say(context, L(context, 'لا يزال الجهاز دون اتصال.', 'Still offline.'));
          }),
        ],
        if (sent.isEmpty && decide.isEmpty && left.isEmpty)
          EmptyNote(icon: Lu.circleCheck, title: L(context, 'لا شيء بانتظار الإرسال', 'Nothing waits to be sent'), text: L(context, 'كل ما فعلته على الجهاز وصل إلى الخادم.', 'Everything you did on the phone reached the server.')),
      ]),
    );
  }
}
