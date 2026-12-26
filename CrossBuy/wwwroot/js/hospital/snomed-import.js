// sg53 — the SNOMED CT CSV import, shared by its two screens (the allergen pairs and the ICD-10 diagnosis codes'
// concepts): Read = the file checked, counted and kept (nothing changes); Apply = written once. The markup is the partial
// _SnomedImport.cshtml; its modal carries the URLs, the option's query name and the texts. A refusal is written in red
// where it was asked (cbFieldError: under the field it names, else under the button), never in a toast.
(function () {
    function init() {
        var iEl = document.getElementById('importModal'); if (!iEl) return;
        if (iEl.parentElement !== document.body) document.body.appendChild(iEl);   // the partial sits in the page's content; a modal belongs to the body
        var iRoot = iEl.querySelector('.modal-content'), plan = null;
        var token = document.querySelector('input[name="__RequestVerificationToken"]').value;
        var W = JSON.parse(iEl.getAttribute('data-w') || '{}'), option = iEl.getAttribute('data-option');
        function post(u) { return fetch(u, { method: 'POST', headers: { 'Content-Type': 'application/json', 'X-Requested-With': 'XMLHttpRequest', 'RequestVerificationToken': token }, body: '{}' })
            .then(function (r) { return r.json().catch(function () { return { ok: false }; }); }); }
        function refuse(root, res, at) { cbFieldError.refusal(root, res || { ok: false }, { at: at, failed: W.failed }); }
        function iStep(s) { iEl.querySelectorAll('[data-import-step]').forEach(function (x) { x.classList.toggle('d-none', x.getAttribute('data-import-step') !== s); }); }
        function cells(tb, values, danger) { var tr = document.createElement('tr');
            values.forEach(function (v, i) { var td = document.createElement('td'); td.textContent = v; td.className = i === 0 ? 'hp-num' : (danger ? 'text-danger' : 'hp-num'); if (!danger && i > 0) td.setAttribute('dir', 'ltr'); tr.appendChild(td); });
            tb.appendChild(tr); }
        function showPlan(p, file) {
            plan = { id: p.id, file: file, added: p.added, changed: p.changed };
            ['lines', 'added', 'changed', 'unchanged', 'refused'].forEach(function (k) { iEl.querySelector('[data-n=' + k + ']').textContent = p[k]; });
            var box = iEl.querySelector('[data-import-refused]'), tb = box.querySelector('tbody'); tb.innerHTML = '';
            (p.refusedLines || []).forEach(function (r) { cells(tb, [r.line, r.why], true); });
            box.classList.toggle('d-none', !p.refused);
            iEl.querySelector('[data-import-more]').textContent = p.refused > (p.refusedLines || []).length ? W.moreRefused : '';
            var ch = iEl.querySelector('[data-import-changes]');
            if (ch) { var cb = ch.querySelector('tbody'); cb.innerHTML = ''; (p.changes || []).forEach(function (c) { cells(cb, [c.line, c.code, c.recorded, c.inFile], false); }); ch.classList.toggle('d-none', !(p.changes || []).length); }
            iEl.querySelector('[name=importOption]').checked = false;
            iStep('plan');
        }
        // the confirm names the file (an isolate keeps a Latin name whole in Arabic) and what it will add and change; the
        // values go in through functions, so a «$&» in a file name is text, never a replacement pattern
        function apply(at, root) {
            var opt = root === iRoot && iEl.querySelector('[name=importOption]').checked;
            var ask = opt && W.askApplyOpt ? W.askApplyOpt : W.askApply;
            cbConfirm(ask.replace('{0}', function () { return '\u2068' + plan.file + '\u2069'; }).replace('{1}', function () { return String(plan.added); }).replace('{2}', function () { return String(plan.changed); })).then(function (ok) {
                if (!ok) return; at.disabled = true;
                post(iEl.getAttribute('data-apply-url') + plan.id + '/Apply?' + option + '=' + (opt ? 'true' : 'false')).then(function (res) {
                    at.disabled = false; if (!res || !res.ok) { refuse(root, res, at); return; }
                    toastr.success(W.saved); location.reload();
                });
            });
        }
        var opener = document.querySelector('[data-import-open]');
        if (opener) opener.addEventListener('click', function () {
            cbFieldError.clear(iRoot); cbFilePick.clear(iEl.querySelector('[name=file]')); plan = null; iStep('file');
            bootstrap.Modal.getOrCreateInstance(iEl).show();
        });
        iEl.querySelector('[data-import-read]').addEventListener('click', function (e) {
            var b = e.currentTarget, f = iEl.querySelector('[name=file]').files[0], fd = new FormData();
            cbFieldError.clear(iRoot);
            if (f) fd.append('file', f);
            b.disabled = true;
            fetch(iEl.getAttribute('data-preview-url'), { method: 'POST', headers: { 'X-Requested-With': 'XMLHttpRequest', 'RequestVerificationToken': token }, body: fd })
                .then(function (r) { return r.json().catch(function () { return { ok: false }; }); })
                .then(function (res) { b.disabled = false; if (!res || !res.ok) { refuse(iRoot, res, b); return; } showPlan(res, f ? f.name : ''); });
        });
        iEl.querySelector('[data-import-go]').addEventListener('click', function (e) { apply(e.currentTarget, iRoot); });
        var card = document.querySelector('[data-imports]');
        if (card) card.addEventListener('click', function (e) {
            var b = e.target.closest('[data-import-apply]'); if (!b) return;
            var tr = b.closest('tr'); cbFieldError.clear(tr);
            plan = { id: +tr.getAttribute('data-import-row'), file: tr.getAttribute('data-file'), added: tr.getAttribute('data-added'), changed: tr.getAttribute('data-changed') };
            apply(b, tr);
        });
    }
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', init); else init();
})();
