// HOSPITAL — an ECG tracing (DICOM) drawn on ECG paper: 25 mm/s, 10 mm/mV, a 1 mV calibration pulse on each row, four
// columns of three leads (2.5 s each) and lead II as the 10 s rhythm strip. Grey paper, a dark trace (the theme's ink).
// cbEcg.open({ url, title, words }) fetches { hz, seconds, device, simulated, leads: [{ name, uv: [µV…] }] } and shows it.
(function () {
    'use strict';
    var ROWS = [['I', 'aVR', 'V1', 'V4'], ['II', 'aVL', 'V2', 'V5'], ['III', 'aVF', 'V3', 'V6']];
    var MARGIN = 10, COL_S = 2.5, ROW_MM = 30, SPEED = 25, GAIN = 10;   // mm, s, mm, mm/s, mm/mV

    function draw(canvas, d) {
        var leads = {}; (d.leads || []).forEach(function (l) { leads[l.name] = l.uv; });
        var seconds = Math.min(d.seconds || 10, 10), widthMm = MARGIN + seconds * SPEED, rows = ROWS.length + (leads.II ? 1 : 0), heightMm = rows * ROW_MM;
        var cssW = Math.max(600, canvas.parentElement.clientWidth || 900), px = cssW / widthMm, ratio = window.devicePixelRatio || 1;
        canvas.style.width = cssW + 'px'; canvas.style.height = Math.round(heightMm * px) + 'px';
        canvas.width = Math.round(cssW * ratio); canvas.height = Math.round(heightMm * px * ratio);
        var g = canvas.getContext('2d'); g.setTransform(ratio, 0, 0, ratio, 0, 0);
        g.fillStyle = '#ffffff'; g.fillRect(0, 0, cssW, heightMm * px);
        // the paper: 1 mm and 5 mm squares
        for (var mm = 0; mm <= Math.max(widthMm, heightMm); mm++) {
            g.strokeStyle = mm % 5 === 0 ? '#c4c6d0' : '#eceef3'; g.lineWidth = mm % 5 === 0 ? 0.8 : 0.5;
            if (mm <= widthMm) { g.beginPath(); g.moveTo(mm * px, 0); g.lineTo(mm * px, heightMm * px); g.stroke(); }
            if (mm <= heightMm) { g.beginPath(); g.moveTo(0, mm * px); g.lineTo(widthMm * px, mm * px); g.stroke(); }
        }
        g.strokeStyle = '#1e1e2d'; g.fillStyle = '#1e1e2d'; g.lineWidth = 1.1; g.lineJoin = 'round'; g.font = '600 ' + Math.max(10, Math.round(3.2 * px)) + 'px sans-serif';
        function calibration(base) {   // 1 mV for 0.2 s
            g.beginPath(); g.moveTo(2 * px, base); g.lineTo(3 * px, base); g.lineTo(3 * px, base - GAIN * px); g.lineTo(8 * px, base - GAIN * px); g.lineTo(8 * px, base); g.lineTo(9 * px, base); g.stroke();
        }
        function trace(uv, from, to, x0, base) {
            if (!uv) return;
            var a = Math.max(0, Math.floor(from * d.hz)), b = Math.min(uv.length, Math.floor(to * d.hz));
            g.beginPath();
            for (var i = a; i < b; i++) {
                var x = (x0 + (i - a) / d.hz * SPEED) * px, y = base - uv[i] / 1000 * GAIN * px;
                if (i === a) g.moveTo(x, y); else g.lineTo(x, y);
            }
            g.stroke();
        }
        ROWS.forEach(function (row, r) {
            var base = (r * ROW_MM + ROW_MM * 0.62) * px;
            calibration(base);
            row.forEach(function (name, c) {
                var x0 = MARGIN + c * COL_S * SPEED;
                trace(leads[name], c * COL_S, (c + 1) * COL_S, x0, base);
                g.fillText(name, (x0 + 1.5) * px, (r * ROW_MM + 5) * px);
                if (c > 0) { g.beginPath(); g.moveTo(x0 * px, base - 3 * px); g.lineTo(x0 * px, base + 3 * px); g.stroke(); }
            });
        });
        if (leads.II) {
            var base = (ROWS.length * ROW_MM + ROW_MM * 0.62) * px;
            calibration(base); trace(leads.II, 0, seconds, MARGIN, base);
            g.fillText('II', (MARGIN + 1.5) * px, (ROWS.length * ROW_MM + 5) * px);
        }
    }

    var modal, body, head, foot;
    function ensure(w) {
        if (modal) return;
        modal = document.createElement('div'); modal.className = 'modal fade'; modal.tabIndex = -1; modal.setAttribute('aria-hidden', 'true'); modal.setAttribute('data-ecg-modal', '');
        modal.innerHTML = '<div class="modal-dialog modal-dialog-centered modal-xl"><div class="modal-content rounded">'
            + '<div class="modal-header border-0 pb-0"><div class="d-flex flex-column"><h3 class="mb-1" data-ecg-title></h3><div class="text-muted fs-7" data-ecg-head></div></div>'
            + '<div class="btn btn-sm btn-icon btn-active-color-primary ms-auto" data-bs-dismiss="modal"><i class="ki-outline ki-exit-right cb-close fs-1"></i></div></div>'
            + '<div class="modal-body pt-4"><div class="overflow-auto" dir="ltr" data-ecg-body></div><div class="text-muted fs-8 mt-3" data-ecg-foot></div></div></div></div>';
        document.body.appendChild(modal);
        var x = modal.querySelector('[data-bs-dismiss]'); x.title = w.close || ''; x.setAttribute('aria-label', w.close || '');
        body = modal.querySelector('[data-ecg-body]'); head = modal.querySelector('[data-ecg-head]'); foot = modal.querySelector('[data-ecg-foot]');
    }
    function open(o) {
        var w = o.words || {}; ensure(w);
        modal.querySelector('[data-ecg-title]').textContent = o.title || '';
        head.textContent = ''; foot.textContent = ''; body.innerHTML = '<div class="text-muted py-10 text-center">…</div>';
        var m = bootstrap.Modal.getOrCreateInstance(modal); m.show();
        fetch(o.url, { headers: { 'X-Requested-With': 'XMLHttpRequest' } }).then(function (r) { return r.ok ? r.json() : null; }).catch(function () { return null; }).then(function (d) {
            if (!d || !d.leads || !d.leads.length) { body.innerHTML = ''; body.appendChild(Object.assign(document.createElement('div'), { className: 'text-muted py-10 text-center', textContent: w.none || '' })); return; }
            body.innerHTML = ''; var c = document.createElement('canvas'); c.setAttribute('data-ecg-paper', ''); body.appendChild(c);
            var show = function () { draw(c, d); };
            if (modal.classList.contains('show')) show(); else modal.addEventListener('shown.bs.modal', show, { once: true });
            var parts = [d.device, (w.leads || '{0}').replace('{0}', d.leads.length), (w.seconds || '{0}').replace('{0}', d.seconds)].filter(Boolean);
            head.textContent = parts.join(' · ');
            if (d.simulated && w.simulated) { var b = document.createElement('span'); b.className = 'badge badge-light-primary border border-dashed border-primary fs-8 ms-2'; b.textContent = w.simulated; head.appendChild(b); }
            foot.textContent = w.paper || '';
        });
    }
    window.cbEcg = { draw: draw, open: open };
})();
