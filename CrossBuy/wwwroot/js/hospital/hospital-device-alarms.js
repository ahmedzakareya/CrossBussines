// SQL-140 — the ward's device alarms on the nursing station: the panel is loaded and polled every 15 seconds (each read
// also sends up the line what nobody acknowledged in time); a nurse acknowledges an alarm after a themed confirmation.
(function () {
    'use strict';
    var timer = null;
    function holder() { return document.querySelector('[data-alarm-panel]'); }
    function token() { var t = document.querySelector('input[name="__RequestVerificationToken"]'); return t ? t.value : ''; }
    function load() {
        var el = holder(); if (!el) return;
        el.setAttribute('data-alarm-loaded', '1');
        fetch(el.getAttribute('data-alarm-panel'), { headers: { 'X-Requested-With': 'XMLHttpRequest' }, cache: 'no-store' })
            .then(function (r) { return r.ok ? r.text() : null; })
            .then(function (h) { if (h != null && holder() === el) el.innerHTML = h; })
            .catch(function () { });
    }
    function start() {
        load();
        if (timer) clearInterval(timer);
        timer = setInterval(function () { if (!document.hidden) load(); }, 15000);
    }
    document.addEventListener('click', function (e) {
        var b = e.target.closest('[data-alarm-ack]'); if (!b) return;
        var el = holder(); if (!el) return;
        var id = b.getAttribute('data-alarm-ack'), who = b.getAttribute('data-alarm-who') || '';
        var ask = (el.getAttribute('data-alarm-ask') || '').replace('{0}', who);
        var go = window.cbConfirm ? window.cbConfirm(ask) : Promise.resolve(window.confirm(ask));
        go.then(function (ok) {
            if (!ok) return;
            b.disabled = true;
            var url = el.getAttribute('data-alarm-panel').replace(/\/Ward\/\d+$/, '/' + id + '/Acknowledge');
            fetch(url, { method: 'POST', headers: { 'Content-Type': 'application/json', 'X-Requested-With': 'XMLHttpRequest', 'RequestVerificationToken': token() }, body: '{}' })
                .then(function (r) { return r.json().catch(function () { return { ok: false }; }); })
                .then(function (d) {
                    if (d && d.ok) { load(); return; }
                    b.disabled = false;
                    var err = el.querySelector('[data-alarm-err="' + id + '"]');
                    if (err) { err.textContent = (d && d.error) || el.getAttribute('data-alarm-failed') || ''; err.classList.remove('d-none'); }
                });
        });
    });
    // the board redraws its content after its own saves: a fresh placeholder loads itself at once
    function watch() {
        var root = document.getElementById('kt_app_content'); if (!root) return;
        new MutationObserver(function () { var el = holder(); if (el && !el.hasAttribute('data-alarm-loaded')) load(); }).observe(root, { childList: true, subtree: false });
    }
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', function () { start(); watch(); }); else { start(); watch(); }
})();
