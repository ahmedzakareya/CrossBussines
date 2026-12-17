/*
 * crm-automation.js — CRM C10 rule editor. Builds the "only if" and "then" rows from window.cbAutoMeta (fields,
 * operators, writable fields, sequences, tags — all from CrmAutomationLogic, so the screen can never offer what the
 * server refuses), keeps them in step with the trigger's record, checks each row and says what is missing in red
 * UNDER that row, and only then lets the themed confirm (crossbuy-confirm.js) ask. The two lists post as JSON.
 */
(function () {
    'use strict';
    var M = window.cbAutoMeta; if (!M) return;
    var ar = M.isAr;
    function T(a, e) { return ar ? a : e; }
    var form = document.getElementById('ruleForm');
    var trg = document.getElementById('triggerType');
    var condsEl = document.getElementById('conds'), actsEl = document.getElementById('acts');
    var conds = (M.conds || []).map(function (c) { return { f: c.f, op: c.op, v: c.v }; });
    var acts = (M.acts || []).map(function (a) { return { kind: a.kind, a: a.a, b: a.b, c: a.c, n: a.n }; });
    if (!acts.length) acts.push({ kind: 'Task', a: 'Task', b: '', c: '', n: 1 });

    function trigger() { return M.triggers.filter(function (t) { return t.key === trg.value; })[0]; }
    function entity() { return trigger().entity; }
    function fieldsOf(e) { return M.fields[e] || []; }
    function writableOf(e) { return M.writable[e] || []; }
    function esc(s) { return String(s == null ? '' : s).replace(/[&<>"']/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]; }); }
    function opt(v, l, sel) { return '<option value="' + esc(v) + '"' + (sel ? ' selected' : '') + '>' + esc(l) + '</option>'; }
    function sel(cls, items, cur) { return '<select class="form-select form-select-solid ' + cls + '">' + items.map(function (i) { return opt(i.v, i.l, String(i.v) === String(cur)); }).join('') + '</select>'; }
    function trash() { return '<button type="button" class="btn btn-icon btn-light btn-sm cb-del" title="' + T('حذف', 'Remove') + '"><i class="ki-outline ki-trash fs-4"></i></button>'; }

    // ---------------- the trigger ----------------
    function syncTrigger() {
        var t = trigger();
        var box = document.getElementById('afterBox');
        box.classList.toggle('d-none', !t.timed);
        document.getElementById('afterLabel').textContent = t.hours ? T('بعد كم ساعة بلا تواصل', 'After how many hours without contact') : T('بعد كم يوماً بلا نشاط', 'After how many days without activity');
        document.getElementById('trgHint').textContent = T('على: ', 'On: ') + ({ Lead: T('العميل المحتمل', 'the lead'), Opportunity: T('الصفقة', 'the deal'), Ticket: T('التذكرة', 'the ticket') })[t.entity]
            + (t.timed ? T(' — يفحصها النظام كل خمس دقائق، وتعمل مرة واحدة لكل فترة سكون.', ' — checked every five minutes, once per quiet spell.') : '');
        // rows that no longer fit the record are dropped, not silently kept
        var fs = fieldsOf(t.entity).map(function (f) { return f.key; });
        conds = conds.filter(function (c) { return fs.indexOf(c.f) >= 0; });
        var ws = writableOf(t.entity).map(function (f) { return f.key; });
        acts = acts.filter(function (a) { return !(a.kind === 'SetField' && ws.indexOf(a.a) < 0) && !(a.kind === 'StartSequence' && t.entity !== 'Lead'); });
        if (!acts.length) acts.push({ kind: 'Task', a: 'Task', b: '', c: '', n: 1 });
        render();
    }

    // ---------------- conditions ----------------
    function condRow(c, i) {
        var fs = fieldsOf(entity());
        var f = fs.filter(function (x) { return x.key === c.f; })[0] || fs[0];
        c.f = f.key;
        var ops = M.ops.filter(function (o) { return !(o.numeric && !f.numeric) && !(o.text && f.numeric); });
        if (!ops.some(function (o) { return o.key === c.op; })) c.op = 'eq';
        var op = ops.filter(function (o) { return o.key === c.op; })[0];
        var val;
        if (op.noValue) val = '<div class="form-control form-control-solid text-muted">—</div>';
        else if (f.choices && (c.op === 'eq' || c.op === 'ne')) {
            if (!f.choices.some(function (x) { return x.v === c.v; })) c.v = f.choices[0].v;
            val = sel('c-v', f.choices.map(function (x) { return { v: x.v, l: x.l }; }), c.v);
        } else val = '<input class="form-control form-control-solid c-v" ' + (f.numeric ? 'type="number" step="any"' : 'maxlength="100"') + ' value="' + esc(c.v) + '" />';
        return '<div class="cb-row mb-4" data-i="' + i + '"><div class="row g-3 align-items-start">'
            + '<div class="col-md-4">' + sel('c-f', fs.map(function (x) { return { v: x.key, l: x.label }; }), c.f) + '</div>'
            + '<div class="col-md-3">' + sel('c-op', ops.map(function (o) { return { v: o.key, l: o.label }; }), c.op) + '</div>'
            + '<div class="col-md-4">' + val + '</div>'
            + '<div class="col-md-1 text-end">' + trash() + '</div></div><div class="invalid-feedback cb-err"></div></div>';
    }

    // ---------------- actions ----------------
    function actRow(a, i) {
        var e = entity();
        var kinds = M.kinds.filter(function (k) { return !(k.key === 'StartSequence' && e !== 'Lead') && !(k.key === 'SetField' && !writableOf(e).length); });
        var body = '';
        if (a.kind === 'Task') {
            body = '<div class="col-md-2">' + sel('a-a', [{ v: 'Task', l: T('مهمة', 'Task') }, { v: 'Call', l: T('اتصال', 'Call') }, { v: 'Meeting', l: T('اجتماع', 'Meeting') }, { v: 'Email', l: T('بريد', 'E-mail') }], a.a || 'Task') + '</div>'
                + '<div class="col-md-3"><input class="form-control form-control-solid a-b" maxlength="300" placeholder="' + T('عنوان المهمة', 'Task subject') + '" value="' + esc(a.b) + '" /></div>'
                + '<div class="col-md-2"><input class="form-control form-control-solid a-c" maxlength="300" placeholder="' + T('بالإنجليزية (اختياري)', 'English (optional)') + '" value="' + esc(a.c) + '" /></div>'
                + '<div class="col-md-1"><input class="form-control form-control-solid a-n" type="number" min="0" max="365" title="' + T('تستحق بعد (أيام)', 'Due in (days)') + '" value="' + esc(a.n || 0) + '" /></div>';
        } else if (a.kind === 'Notify') {
            body = '<div class="col-md-3">' + sel('a-a', [{ v: 'owner', l: T('مسؤول السجل', "The record's owner") }, { v: 'ruleOwner', l: T('صاحب القاعدة', "The rule's owner") }], a.a || 'owner') + '</div>'
                + '<div class="col-md-2"><input class="form-control form-control-solid a-b" maxlength="200" placeholder="' + T('عنوان الإشعار', 'Title') + '" value="' + esc(a.b) + '" /></div>'
                + '<div class="col-md-3"><input class="form-control form-control-solid a-c" maxlength="500" placeholder="' + T('نص الإشعار (اختياري)', 'Text (optional)') + '" value="' + esc(a.c) + '" /></div>';
        } else if (a.kind === 'SetField') {
            var ws = writableOf(e);
            var f = ws.filter(function (x) { return x.key === a.a; })[0] || ws[0];
            a.a = f.key;
            var v;
            if (f.choices) { if (!f.choices.some(function (x) { return x.v === a.b; })) a.b = f.choices[0].v; v = sel('a-b', f.choices.map(function (x) { return { v: x.v, l: x.l }; }), a.b); }
            else v = '<input class="form-control form-control-solid a-b" ' + (f.numeric ? 'type="number" min="0" max="100"' : 'maxlength="60"') + ' value="' + esc(a.b) + '" />';
            body = '<div class="col-md-4">' + sel('a-a', ws.map(function (x) { return { v: x.key, l: x.label }; }), a.a) + '</div><div class="col-md-4">' + v + '</div>';
        } else if (a.kind === 'AddTag') {
            body = M.tags.length ? '<div class="col-md-8">' + sel('a-n', [{ v: 0, l: T('اختر الوسم', 'Choose the tag') }].concat(M.tags.map(function (t) { return { v: t.id, l: t.name }; })), a.n || 0) + '</div>'
                : '<div class="col-md-8 text-muted fs-7 pt-3">' + T('لا توجد وسوم بعد — أنشئها من شاشة الوسوم.', 'No tags yet — create them on the tags screen.') + '</div>';
        } else if (a.kind === 'StartSequence') {
            body = M.sequences.length ? '<div class="col-md-8">' + sel('a-n', [{ v: 0, l: T('اختر التسلسل', 'Choose the sequence') }].concat(M.sequences.map(function (s) { return { v: s.id, l: s.name }; })), a.n || 0) + '</div>'
                : '<div class="col-md-8 text-muted fs-7 pt-3">' + T('لا يوجد تسلسل نشط للعملاء المحتملين.', 'No active lead sequence.') + '</div>';
        }
        return '<div class="cb-row mb-4" data-i="' + i + '"><div class="row g-3 align-items-start">'
            + '<div class="col-md-3"><div class="d-flex align-items-center gap-2"><span class="badge badge-light-primary num">' + (i + 1) + '</span>'
            + sel('a-kind', kinds.map(function (k) { return { v: k.key, l: k.label }; }), a.kind) + '</div></div>'
            + body + '<div class="col-md-1 text-end ms-auto">' + (acts.length > 1 ? trash() : '') + '</div></div><div class="invalid-feedback cb-err"></div></div>';
    }

    function render() {
        condsEl.innerHTML = conds.map(condRow).join('');
        document.getElementById('condsEmpty').classList.toggle('d-none', conds.length > 0);
        actsEl.innerHTML = acts.map(actRow).join('');
        document.getElementById('addCond').disabled = conds.length >= M.maxConds;
        document.getElementById('addAct').disabled = acts.length >= M.maxActs;
    }

    // read a row's controls back into its model
    function readCond(row, c) {
        var f = row.querySelector('.c-f'), o = row.querySelector('.c-op'), v = row.querySelector('.c-v');
        c.f = f.value; c.op = o.value; c.v = v ? v.value : null;
    }
    function readAct(row, a) {
        a.kind = row.querySelector('.a-kind').value;
        ['a', 'b', 'c'].forEach(function (k) { var el = row.querySelector('.a-' + k); a[k] = el ? el.value : null; });
        var n = row.querySelector('.a-n'); a.n = n ? (parseInt(n.value, 10) || 0) : 0;
    }

    condsEl.addEventListener('change', function (ev) {
        var row = ev.target.closest('.cb-row'); if (!row) return;
        var c = conds[+row.dataset.i]; var before = c.f + '|' + c.op;
        readCond(row, c);
        if (ev.target.classList.contains('c-f')) c.v = '';
        if (before !== c.f + '|' + c.op) render(); else clearErr(row);
    });
    condsEl.addEventListener('input', function (ev) { var row = ev.target.closest('.cb-row'); if (row) { readCond(row, conds[+row.dataset.i]); clearErr(row); } });
    condsEl.addEventListener('click', function (ev) { var b = ev.target.closest('.cb-del'); if (!b) return; conds.splice(+b.closest('.cb-row').dataset.i, 1); render(); });

    actsEl.addEventListener('change', function (ev) {
        var row = ev.target.closest('.cb-row'); if (!row) return;
        var a = acts[+row.dataset.i];
        if (ev.target.classList.contains('a-kind')) { acts[+row.dataset.i] = { kind: ev.target.value, a: null, b: '', c: '', n: ev.target.value === 'Task' ? 1 : 0 }; render(); return; }
        var wasField = a.a; readAct(row, a);
        if (a.kind === 'SetField' && wasField !== a.a) { a.b = ''; render(); } else clearErr(row);
    });
    actsEl.addEventListener('input', function (ev) { var row = ev.target.closest('.cb-row'); if (row) { readAct(row, acts[+row.dataset.i]); clearErr(row); } });
    actsEl.addEventListener('click', function (ev) { var b = ev.target.closest('.cb-del'); if (!b) return; acts.splice(+b.closest('.cb-row').dataset.i, 1); render(); });

    document.getElementById('addCond').addEventListener('click', function () { if (conds.length < M.maxConds) { conds.push({ f: fieldsOf(entity())[0].key, op: 'eq', v: '' }); render(); } });
    document.getElementById('addAct').addEventListener('click', function () { if (acts.length < M.maxActs) { acts.push({ kind: 'Notify', a: 'owner', b: '', c: '', n: 0 }); render(); } });
    trg.addEventListener('change', syncTrigger);
    if (window.jQuery) jQuery(trg).on('change', syncTrigger);

    // ---------------- checks, said under the row ----------------
    function clearErr(row) { var e = row.querySelector('.cb-err'); if (e) { e.textContent = ''; e.classList.remove('d-block'); } row.querySelectorAll('.is-invalid').forEach(function (x) { x.classList.remove('is-invalid'); }); }
    function setErr(row, el, msg) { if (el) el.classList.add('is-invalid'); var e = row.querySelector('.cb-err'); e.textContent = msg; e.classList.add('d-block'); }
    function setFieldErr(input, box, msg) { input.classList.add('is-invalid'); box.textContent = msg; box.classList.add('d-block'); }

    function check() {
        var first = null;
        function hit(el) { first = first || el; }
        var name = document.getElementById('name'), nameErr = name.parentNode.querySelector('.invalid-feedback');
        if (!name.value.trim()) { setFieldErr(name, nameErr, name.dataset.need); hit(name); }
        var t = trigger(), after = document.getElementById('triggerAfter');
        if (t.timed) { var n = parseInt(after.value, 10); if (!(n >= 1 && n <= 720)) { setFieldErr(after, document.getElementById('afterErr'), T('حدّد المدة بين 1 و720.', 'Set the span between 1 and 720.')); hit(after); } }
        Array.prototype.forEach.call(condsEl.querySelectorAll('.cb-row'), function (row) {
            var c = conds[+row.dataset.i], f = fieldsOf(entity()).filter(function (x) { return x.key === c.f; })[0];
            var op = M.ops.filter(function (o) { return o.key === c.op; })[0];
            if (op.noValue) return;
            var v = row.querySelector('.c-v');
            if (!String(c.v || '').trim()) { setErr(row, v, T('اكتب القيمة.', 'Write the value.')); hit(v); }
            else if (f.numeric && isNaN(Number(c.v))) { setErr(row, v, T('القيمة يجب أن تكون رقماً.', 'The value must be a number.')); hit(v); }
        });
        Array.prototype.forEach.call(actsEl.querySelectorAll('.cb-row'), function (row) {
            var a = acts[+row.dataset.i], el;
            if (a.kind === 'Task' && !String(a.b || '').trim()) { el = row.querySelector('.a-b'); setErr(row, el, T('اكتب عنوان المهمة.', "Write the task's subject.")); hit(el); }
            else if (a.kind === 'Task' && !(a.n >= 0 && a.n <= 365)) { el = row.querySelector('.a-n'); setErr(row, el, T('موعد المهمة بين 0 و365 يوماً.', 'The task is due within 0 to 365 days.')); hit(el); }
            else if (a.kind === 'Notify' && !String(a.b || '').trim()) { el = row.querySelector('.a-b'); setErr(row, el, T('اكتب عنوان الإشعار.', "Write the notification's title.")); hit(el); }
            else if (a.kind === 'SetField' && !String(a.b || '').trim()) { el = row.querySelector('.a-b'); setErr(row, el, T('اختر القيمة الجديدة.', 'Choose the new value.')); hit(el); }
            else if (a.kind === 'SetField' && a.a === 'Probability' && !(Number(a.b) >= 0 && Number(a.b) <= 100)) { el = row.querySelector('.a-b'); setErr(row, el, T('النسبة بين 0 و100.', 'A percentage between 0 and 100.')); hit(el); }
            else if (a.kind === 'AddTag' && !(a.n > 0)) { el = row.querySelector('.a-n'); setErr(row, el, T('اختر الوسم.', 'Choose the tag.')); hit(el || row); }
            else if (a.kind === 'StartSequence' && !(a.n > 0)) { el = row.querySelector('.a-n'); setErr(row, el, T('اختر التسلسل.', 'Choose the sequence.')); hit(el || row); }
        });
        return first;
    }
    ['name', 'triggerAfter'].forEach(function (id) {
        var el = document.getElementById(id);
        el.addEventListener('input', function () { el.classList.remove('is-invalid'); var b = el.parentNode.querySelector('.invalid-feedback'); if (b) { b.classList.remove('d-block'); b.textContent = ''; } });
    });

    // window capture runs before the confirm's document capture: a broken rule never reaches the dialog
    window.addEventListener('submit', function (ev) {
        if (ev.target !== form) return;
        var first = check();
        if (first) { ev.preventDefault(); ev.stopImmediatePropagation(); first.scrollIntoView({ block: 'center', behavior: 'smooth' }); if (first.focus) first.focus({ preventScroll: true }); return; }
        document.getElementById('conditionsJson').value = JSON.stringify(conds.map(function (c) { return { F: c.f, Op: c.op, V: (M.ops.filter(function (o) { return o.key === c.op; })[0].noValue ? null : String(c.v).trim()) }; }));
        document.getElementById('actionsJson').value = JSON.stringify(acts.map(function (a) { return { Kind: a.kind, A: a.a, B: a.b, C: a.c, N: a.n || 0 }; }));
    }, true);

    syncTrigger();
})();
