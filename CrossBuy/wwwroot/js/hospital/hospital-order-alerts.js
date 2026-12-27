// sg110 — a medication order's safety alerts, shown in the order form under the drug field and never in a pop-up note. Order
// 1061 (ceftriaxone for a patient recorded as allergic to penicillin) went through with its caution in a pop-up that
// vanished, and nothing could say whether the doctor saw it. Shared by the ward's order, the order set and the tests and
// exams (Nursing) and the emergency dose (Emergency); the words come from _OrderAlerts.cshtml (window.HospOrderAlertWords).
//   · a stopping alert: in red, with the box for the doctor's reason (kept with the order);
//   · a caution to be read: in the theme's notice, with the «read» tick (kept with the order);
//   · the warnings that came back with a saved order: in the theme's notice, the form left open until it is closed.
window.HospOrderAlerts = (function () {
    'use strict';
    function W() { return window.HospOrderAlertWords || {}; }
    function esc(s) { var d = document.createElement('div'); d.textContent = s == null ? '' : String(s); return d.innerHTML; }
    function host(anchor) { return anchor.closest('[class*="col-"]') || anchor.closest('.fv-row') || anchor.parentNode; }
    function items(list) { return '<ul class="text-gray-800 fs-7 mb-3 ps-5">' + list.map(function (a) { return '<li class="mb-1">' + (a.severityText ? '[' + esc(a.severityText) + '] ' : '') + esc(a.text) + '</li>'; }).join('') + '</ul>'; }
    function red(at, msg) { var d = document.createElement('div'); d.className = 'text-danger fs-7 fw-semibold mt-2'; d.setAttribute('data-oa-err', ''); d.textContent = msg; at.parentNode.insertBefore(d, at.nextSibling); }

    /// Everything this script put in the form, gone (a new order, another drug).
    function clear(scope) { scope.querySelectorAll('[data-oa]').forEach(function (x) { x.remove(); }); }

    /// A change anywhere in the form but in the box itself makes the alerts stale: they go, and the next save checks again.
    function bind(scope) {
        if (scope.__oaBound) return; scope.__oaBound = true;
        function stale(e) { if (e && e.target && e.target.closest && e.target.closest('[data-oa]')) return; clear(scope); }
        if (window.jQuery) jQuery(scope).on('change', stale); else scope.addEventListener('change', stale);
    }

    /// The server's answer to an order its alerts stopped (code clinical_alert: a reason; clinical_caution: the tick).
    /// Returns true when it was such an answer and is now shown.
    function show(scope, anchor, res) {
        if (!res || res.ok || (res.code !== 'clinical_alert' && res.code !== 'clinical_caution')) return false;
        bind(scope); clear(scope);
        var w = W(), all = res.alerts || [];
        var stops = all.filter(function (a) { return a.blocks; }), reads = all.filter(function (a) { return a.acknowledge && !a.blocks; });
        var box = document.createElement('div'); box.setAttribute('data-oa', 'box'); box.className = 'mt-3';
        var html = '';
        if (stops.length) html += '<div class="notice bg-light-danger rounded border-danger border border-dashed p-4 mb-3" data-oa-stops>'
            + '<div class="fw-bold text-danger fs-6 mb-2">' + esc(w.stops) + '</div>' + items(stops)
            + '<label class="fs-7 fw-semibold mb-1 text-gray-800">' + esc(w.why) + '</label><textarea class="form-control form-control-solid" rows="2" data-oa-reason></textarea></div>';
        if (reads.length) html += '<div class="notice bg-light-primary rounded border-primary border border-dashed p-4" data-oa-reads>' + items(reads)
            + '<label class="form-check form-check-custom form-check-solid"><input class="form-check-input" type="checkbox" data-oa-tick /><span class="form-check-label fw-semibold text-gray-800">' + esc(w.tick) + '</span></label></div>';
        box.innerHTML = html; host(anchor).appendChild(box);
        var first = box.querySelector('[data-oa-reason]') || box.querySelector('[data-oa-tick]'); if (first) first.focus();
        return true;
    }

    /// Before the order goes again: the reason and the tick the shown alerts ask, into the body. A missing one is said in
    /// red under it and the order does not go (false).
    function take(scope, body) {
        var box = scope.querySelector('[data-oa=box]'); if (!box) return true;
        box.querySelectorAll('[data-oa-err]').forEach(function (x) { x.remove(); });
        var w = W(), ok = true, r = box.querySelector('[data-oa-reason]'), t = box.querySelector('[data-oa-tick]');
        if (r) { if (r.value.trim()) body.overrideReason = r.value.trim(); else { red(r, w.whyRule); ok = false; } }
        if (t) { if (t.checked) body.acknowledged = true; else { red(t.closest('label'), w.tickRule); ok = false; } }
        return ok;
    }

    /// A saved order's warnings (they asked nothing): shown under the drug field with the save button put away, and `then`
    /// (what the form does after a save) runs when the form is closed. No warnings: `then` runs now.
    function saved(scope, anchor, warnings, saveBtn, then) {
        if (!warnings || !warnings.length) { then(); return; }
        bind(scope); clear(scope);
        var box = document.createElement('div'); box.setAttribute('data-oa', 'saved'); box.className = 'mt-3';
        box.innerHTML = '<div class="notice bg-light-primary rounded border-primary border border-dashed p-4"><div class="fw-bold text-primary fs-6 mb-2">' + esc(W().saved) + '</div>' + items(warnings) + '</div>';
        host(anchor).appendChild(box);
        if (saveBtn) { saveBtn.disabled = true; saveBtn.classList.add('d-none'); }
        var modal = scope.closest('.modal') || scope;
        modal.addEventListener('hidden.bs.modal', function once() { modal.removeEventListener('hidden.bs.modal', once); if (saveBtn) { saveBtn.disabled = false; saveBtn.classList.remove('d-none'); } clear(scope); then(); });
    }

    /// Notes that came back with what was placed, for a form that stays open for the next order (the tests and exams: a
    /// contrast exam for a patient whose file records a contrast allergy): shown right under `anchor` in the theme's notice,
    /// nothing put away; the next change in the form takes them off.
    function notice(scope, anchor, lines) {
        bind(scope); clear(scope);
        if (!lines || !lines.length) return;
        var box = document.createElement('div'); box.setAttribute('data-oa', 'notice'); box.className = 'mb-4';
        box.innerHTML = '<div class="notice bg-light-primary rounded border-primary border border-dashed p-4"><div class="fw-bold text-primary fs-6 mb-2">' + esc(W().saved) + '</div>'
            + items(lines.map(function (t) { return { text: t }; })) + '</div>';
        anchor.parentNode.insertBefore(box, anchor.nextSibling);
    }

    return { show: show, take: take, saved: saved, notice: notice, clear: clear };
})();
