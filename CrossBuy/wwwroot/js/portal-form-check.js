/*
 * portal-form-check.js — the client portal's form rules, said in red UNDER the field (owner rule), and only then the
 * themed confirm (crossbuy-confirm.js). A form opts in with data-cb-check; each control it checks carries
 *   data-cb-need="<message>"   the line shown under it when the rule fails
 *   data-cb-min="<n>"          optional: the least number of characters (mirrors the server's rule)
 * A rating group (.cb-rate inside the wrapper) fails when no score is picked. The listener sits on WINDOW in the
 * capture phase so it runs before the confirm's document-level listener: a broken form never reaches the dialog.
 */
(function () {
    'use strict';
    function holder(el) { return el.querySelector('.cb-rate') ? el : null; }
    function clear(el) {
        el.classList.remove('is-invalid', 'border', 'border-danger', 'rounded', 'p-2');
        if (el._cbMsg) { el._cbMsg.remove(); el._cbMsg = null; }
        // a refusal the server sent back sits right after the control (or its wrapper) marked data-cb-srv
        var n = el.nextElementSibling;
        if (n && n.hasAttribute('data-cb-srv')) n.remove();
    }
    function fails(el) {
        if (holder(el)) return !el.querySelector('input:checked');
        var v = (el.value || '').trim(), min = parseInt(el.getAttribute('data-cb-min') || '0', 10);
        return v.length === 0 || (min > 0 && v.length < min);
    }
    function mark(el) {
        if (holder(el)) el.classList.add('border', 'border-danger', 'rounded', 'p-2'); else el.classList.add('is-invalid');
        var d = document.createElement('div');
        d.className = 'invalid-feedback d-block';
        d.textContent = el.getAttribute('data-cb-need');
        el.insertAdjacentElement('afterend', d);
        el._cbMsg = d;
    }
    window.addEventListener('submit', function (e) {
        var form = e.target;
        if (!form.matches || !form.matches('form[data-cb-check]')) return;
        var first = null;
        form.querySelectorAll('[data-cb-need]').forEach(function (el) {
            clear(el);
            if (fails(el)) { mark(el); first = first || el; }
        });
        if (!first) return;
        e.preventDefault();
        e.stopImmediatePropagation();
        first.scrollIntoView({ block: 'center', behavior: 'smooth' });
        var f = holder(first) ? first.querySelector('input') : first;
        if (f && f.focus) f.focus({ preventScroll: true });
    }, true);
    function onEdit(e) {
        var el = e.target.closest ? e.target.closest('[data-cb-need]') : null;
        if (el && !fails(el)) clear(el);
    }
    document.addEventListener('input', onEdit, true);
    document.addEventListener('change', onEdit, true);
})();
