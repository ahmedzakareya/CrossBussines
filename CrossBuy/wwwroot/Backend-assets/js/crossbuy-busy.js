/*
 * crossbuy-busy.js
 * ------------------------------------------------------------------
 * Project-wide "please wait" while a save is in flight.
 *
 * The owner: a save that takes a while must tell the user to wait. Every request that changes something (any method
 * but GET/HEAD/OPTIONS, by fetch, XMLHttpRequest/jQuery or a plain form post) that is still running after DELAY ms
 * puts a small card over the page: a spinner and "Saving... please wait". It also covers the page, so a second press
 * cannot send the same save twice. It goes when the last such request ends.
 *
 * Quick saves never show it (the delay), reads never show it, and SignalR hubs are left alone. A request can opt out
 * with the header X-No-Busy: 1, a form with data-no-busy.
 *
 * Bilingual like crossbuy-confirm.js: the text follows <html lang>/<html dir>.
 * ------------------------------------------------------------------
 */
(function (window, document) {
    'use strict';
    if (window.CBBusy) return;

    var DELAY = 400, FAILSAFE = 120000;
    var pending = 0, timer = null, shown = false, el = null, guard = null;

    function lang() {
        var l = (document.documentElement.lang || '').toLowerCase(), d = (document.documentElement.getAttribute('dir') || '').toLowerCase();
        if (l.indexOf('fr') === 0) return 'fr';
        return (l.indexOf('ar') === 0 || d === 'rtl') ? 'ar' : 'en';
    }
    var TEXT = {
        ar: ['جارٍ الحفظ', 'انتظر قليلًا حتى يكتمل'],
        en: ['Saving', 'Please wait until it is done'],
        fr: ['Enregistrement', 'Veuillez patienter jusqu’à la fin']
    };

    function ensure() {
        if (el) return el;
        var t = TEXT[lang()];
        el = document.createElement('div');
        el.setAttribute('data-cb-busy', '');
        el.setAttribute('role', 'status');
        el.setAttribute('aria-live', 'polite');
        el.style.cssText = 'position:fixed;inset:0;z-index:2100;display:none;align-items:center;justify-content:center;background:rgba(30,41,74,.18);cursor:progress;';
        el.innerHTML = '<div class="card shadow-sm border-0" style="min-width:240px"><div class="card-body d-flex align-items-center gap-4 py-5 px-7">' +
            '<span class="spinner-border text-primary" style="width:2rem;height:2rem;border-width:.22em" aria-hidden="true"></span>' +
            '<div><div class="fw-bold fs-6 text-gray-900">' + t[0] + '…</div><div class="fs-7 text-muted">' + t[1] + '</div></div></div></div>';
        (document.body || document.documentElement).appendChild(el);
        return el;
    }
    function show() {
        timer = null;
        if (pending <= 0 || shown) return;
        shown = true; ensure().style.display = 'flex';
        guard = setTimeout(function () { pending = 0; hide(); }, FAILSAFE);
    }
    function hide() {
        if (timer) { clearTimeout(timer); timer = null; }
        if (guard) { clearTimeout(guard); guard = null; }
        shown = false; if (el) el.style.display = 'none';
    }
    function begin() { pending++; if (!shown && !timer) timer = setTimeout(show, DELAY); }
    function end() { pending = Math.max(0, pending - 1); if (pending === 0) hide(); }

    function changes(method, url, noBusy) {
        var m = String(method || 'GET').toUpperCase();
        if (m === 'GET' || m === 'HEAD' || m === 'OPTIONS' || noBusy) return false;
        return !/\/hubs\//i.test(String(url || ''));
    }
    function headerOf(h, name) {
        if (!h) return null;
        if (typeof h.get === 'function') return h.get(name);
        for (var k in h) if (Object.prototype.hasOwnProperty.call(h, k) && k.toLowerCase() === name.toLowerCase()) return h[k];
        return null;
    }

    // fetch
    if (window.fetch) {
        var f = window.fetch;
        window.fetch = function (input, init) {
            var method = (init && init.method) || (input && input.method) || 'GET';
            var url = typeof input === 'string' ? input : (input && input.url);
            var watch = changes(method, url, headerOf(init && init.headers, 'X-No-Busy') || (init && init.keepalive));
            if (watch) begin();
            var p = f.apply(this, arguments);
            if (watch) p.then(end, end);
            return p;
        };
    }

    // XMLHttpRequest (jQuery.ajax and the theme's own calls)
    if (window.XMLHttpRequest) {
        var X = window.XMLHttpRequest.prototype, open = X.open, send = X.send, setH = X.setRequestHeader;
        X.open = function (method, url) { this._cbBusy = { m: method, u: url, no: false }; return open.apply(this, arguments); };
        X.setRequestHeader = function (k, v) { if (this._cbBusy && String(k).toLowerCase() === 'x-no-busy') this._cbBusy.no = true; return setH.apply(this, arguments); };
        X.send = function () {
            var b = this._cbBusy;
            if (b && changes(b.m, b.u, b.no)) {
                begin(); var done = false, x = this;
                var fin = function () { if (done) return; done = true; end(); };
                x.addEventListener('loadend', fin);
            }
            return send.apply(this, arguments);
        };
    }

    // a plain form post: the page is about to change - say so if it takes a while
    document.addEventListener('submit', function (e) {
        var form = e.target;
        if (!form || form.hasAttribute('data-no-busy')) return;
        if (String(form.getAttribute('method') || 'get').toLowerCase() !== 'post') return;
        if (form.target && form.target !== '_self') return;
        // a script that took the submit over stays in charge; a post answered by a download never leaves the page,
        // so the card lets go on its own after a while
        setTimeout(function () { if (e.defaultPrevented) return; begin(); setTimeout(end, 20000); }, 0);
    });
    // back/forward cache: a restored page must not keep the card
    window.addEventListener('pageshow', function () { pending = 0; hide(); });

    window.CBBusy = { begin: begin, end: end, hide: function () { pending = 0; hide(); } };
})(window, document);
