// p124f, shared in p127: the script of Views/Shared/_FilePick.cshtml - the themed button opens the hidden file input, and
// the chosen file's name (several: how many), or «No file chosen», is shown beside it. A screen that empties the input
// calls cbFilePick.clear(input). A picker marked data-file-pick-required stops its form's submit while it holds no file,
// with its data-need words in red under the picker (crossbuy-field-errors.js when the page has it). The partial includes
// this file once per page; the guard keeps one set of listeners.
(function () {
    if (window.cbFilePick) return;
    function sync(input) {
        var w = input && input.closest('[data-file-pick]'); if (!w) return;
        var n = w.querySelector('[data-file-pick-name]'), fs = input.files || [], f = fs[0];
        n.textContent = fs.length > 1 ? n.getAttribute('data-many').replace('{0}', fs.length) : f ? f.name : n.getAttribute('data-none');
        n.classList.toggle('text-gray-800', !!f); n.classList.toggle('text-muted', !f);
        if (f) unsay(w);
    }
    function unsay(w) {
        var b = w.querySelector('[data-file-pick-btn]'); if (b) b.classList.remove('btn-light-danger');
        if (w._cbErr) { w._cbErr.remove(); w._cbErr = null; }
    }
    // the line goes under the picker; when the picker sits in a one-row flex form (the picker, then the button), under that row
    function under(w) {
        var host = w.parentElement, cs = host && getComputedStyle(host);
        return cs && cs.display.indexOf('flex') >= 0 && cs.flexDirection.indexOf('row') === 0 && cs.flexWrap === 'nowrap' ? host : w;
    }
    function say(w) {
        unsay(w);
        var l = document.createElement('div');
        l.className = 'invalid-feedback d-block'; l.setAttribute('role', 'alert');
        l.setAttribute('data-file-pick-error', ''); l.setAttribute('data-cb-field-error', '');
        l.textContent = w.getAttribute('data-need') || '';
        under(w).insertAdjacentElement('afterend', l); w._cbErr = l;
        var b = w.querySelector('[data-file-pick-btn]'); if (b) { b.classList.add('btn-light-danger'); b.focus({ preventScroll: true }); }
        w.scrollIntoView({ block: 'center', behavior: 'smooth' });
    }
    document.addEventListener('click', function (e) {
        var b = e.target.closest && e.target.closest('[data-file-pick-btn]'); if (!b) return;
        var i = b.closest('[data-file-pick]').querySelector('input[type=file]'); if (i) i.click();
    });
    document.addEventListener('change', function (e) {
        if (e.target.matches && e.target.matches('[data-file-pick] input[type=file]')) sync(e.target);
    });
    // capture: before any screen's own submit handler (a confirm, a spinner) runs on a form that cannot be sent
    document.addEventListener('submit', function (e) {
        var form = e.target; if (!form || !form.querySelectorAll) return;
        var empty = Array.prototype.find.call(form.querySelectorAll('[data-file-pick-required]'), function (w) {
            var i = w.querySelector('input[type=file]'); return i && !(i.files && i.files.length);
        });
        if (!empty) return;
        e.preventDefault(); e.stopImmediatePropagation();
        say(empty);
    }, true);
    window.cbFilePick = { clear: function (input) { if (!input) return; input.value = ''; sync(input); }, sync: sync };
})();
