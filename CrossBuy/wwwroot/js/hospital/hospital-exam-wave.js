// Phase 4c — the remote exam room's live monitor: the patient's bedside monitor traces (ECG II, pleth, respiration) read
// from the server every second (GET wave?after=) and drawn as a monitor draws them: a sweep left to right over six
// seconds, the old trace wiped just ahead of the pen. The numbers beside them come with the traces. Nothing is kept.
// On the hospital side, in a demonstration, the simulated monitor streams two seconds at a time (POST stream).
(function () {
    var R = window.cbExamRoom; if (!R) return;
    var C = R.cfg, W = R.words;
    var box = document.querySelector('[data-wave]'); if (!box) return;
    var url = box.getAttribute('data-wave'), streamUrl = box.getAttribute('data-wave-stream');
    var stateEl = box.querySelector('[data-wave-state]'), simEl = box.querySelector('[data-wave-sim]'), errEl = box.querySelector('[data-wave-err]');
    var toggle = box.querySelector('[data-wave-toggle]'), toggleLabel = box.querySelector('[data-wave-toggle-label]');
    var SPAN = 6, DELAY = 1.2;   // seconds across the strip; seconds held back so a late message does not break the line
    var after = 0, stopped = false, streaming = false, live = false;
    var leads = {};
    box.querySelectorAll('[data-wave-canvas]').forEach(function (cv) {
        leads[cv.getAttribute('data-wave-canvas')] = { cv: cv, ctx: cv.getContext('2d'), color: cv.getAttribute('data-wave-color'), queue: [], hz: 125, x: 0, lastY: null, lo: null, hi: null, ranges: [], clock: null, taken: 0 };
    });

    function size() {
        Object.keys(leads).forEach(function (k) {
            var L = leads[k], w = Math.max(200, Math.floor(L.cv.clientWidth)), dpr = window.devicePixelRatio || 1;
            if (L.cv.width === Math.floor(w * dpr)) return;
            L.cv.width = Math.floor(w * dpr); L.cv.height = Math.floor(90 * dpr); L.ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
            L.x = 0; L.lastY = null;
        });
    }
    window.addEventListener('resize', size); size();

    function state(on, simulated) {
        if (on !== live) { live = on; stateEl.textContent = on ? W.waveLive : W.waveNone; stateEl.className = 'badge fs-8 fw-bold ' + (on ? 'badge-primary' : 'badge-light'); }
        simEl.classList.toggle('d-none', !(on && simulated));
        ['hr', 'spo2', 'rr'].forEach(function (k) { var el = box.querySelector('[data-wave-num="' + k + '"]'); el.style.opacity = on ? '1' : '.35'; if (!on) el.textContent = '—'; });
    }

    function take(d) {
        if (d.ended) { stopped = true; state(false); return; }
        if (d.seq < after) after = 0;   // the server started again
        after = Math.max(after, d.seq || 0);
        state(!!d.live, d.simulated);
        if (d.live) {
            box.querySelector('[data-wave-num="hr"]').textContent = d.hr == null ? '—' : d.hr;
            box.querySelector('[data-wave-num="spo2"]').textContent = d.spo2 == null ? '—' : d.spo2;
            box.querySelector('[data-wave-num="rr"]').textContent = d.rr == null ? '—' : d.rr;
        }
        (d.strips || []).forEach(function (s) {
            var L = leads[s.lead]; if (!L) return;
            L.hz = s.hz;
            // the range of the trace
            var lo = Infinity, hi = -Infinity; s.samples.forEach(function (v) { if (v < lo) lo = v; if (v > hi) hi = v; });
            if (hi - lo < 1e-6) { hi = lo + 1; }
            // the range of the last four pieces (a whole breath, a few beats): it changes only as an old piece drops out
            L.ranges.push([lo, hi]); if (L.ranges.length > 4) L.ranges.shift();
            L.lo = Math.min.apply(null, L.ranges.map(function (q) { return q[0]; })); L.hi = Math.max.apply(null, L.ranges.map(function (q) { return q[1]; }));
            Array.prototype.push.apply(L.queue, s.samples);
            if (L.queue.length > L.hz * (DELAY + 4)) L.queue.splice(0, L.queue.length - Math.round(L.hz * DELAY));   // too far behind: catch up
        });
    }

    function poll() {
        if (stopped) return;
        fetch(url + (url.indexOf('?') < 0 ? '?' : '&') + 'after=' + after, { headers: { 'X-Requested-With': 'XMLHttpRequest', 'X-No-Busy': '1' } })
            .then(function (r) { return r.ok ? r.json() : null; })
            .then(function (d) { if (d && d.ok) take(d); })
            .catch(function () { })
            .then(function () { if (!stopped) setTimeout(poll, 1000); });
    }

    function draw(now) {
        Object.keys(leads).forEach(function (k) {
            var L = leads[k], ctx = L.ctx, w = L.cv.width / (window.devicePixelRatio || 1), h = 90;
            if (L.clock == null) { if (L.queue.length >= L.hz * DELAY) { L.clock = now; L.taken = 0; } else return; }
            var due = Math.floor((now - L.clock) / 1000 * L.hz) - L.taken;
            if (due <= 0) return;
            if (L.queue.length === 0) { L.clock = null; L.lastY = null; return; }   // the stream paused: wait for a cushion again
            var n = Math.min(due, L.queue.length), step = w / (SPAN * L.hz), pad = 8;
            ctx.lineWidth = 1.6; ctx.lineJoin = 'round'; ctx.strokeStyle = L.color;
            for (var i = 0; i < n; i++) {
                var v = L.queue.shift(), y = pad + (h - 2 * pad) * (1 - (v - L.lo) / (L.hi - L.lo));
                var x0 = L.x, x1 = L.x + step;
                ctx.clearRect(x0, 0, step + 14, h);   // the gap ahead of the pen
                if (L.lastY != null) { ctx.beginPath(); ctx.moveTo(x0, L.lastY); ctx.lineTo(x1, y); ctx.stroke(); }
                L.lastY = y; L.x = x1;
                if (L.x >= w) { L.x = 0; L.lastY = null; }
            }
            L.taken += n;
        });
        if (!stopped) requestAnimationFrame(draw);
    }
    requestAnimationFrame(draw);
    poll();

    // the demonstration monitor (hospital side): two seconds every two seconds while switched on
    function stream() {
        if (!streaming || stopped) return;
        fetch(streamUrl, { method: 'POST', headers: { 'Content-Type': 'application/json', 'X-Requested-With': 'XMLHttpRequest', 'RequestVerificationToken': C.token, 'X-No-Busy': '1' }, body: '{}' })
            .then(function (r) { return r.json().catch(function () { return {}; }); })
            .then(function (d) {
                if (d && d.ok === false) { errEl.textContent = d.error || ''; errEl.classList.remove('d-none'); setStreaming(false); }
                else errEl.classList.add('d-none');
            })
            .catch(function () { })
            .then(function () { if (streaming) setTimeout(stream, 2000); });
    }
    function setStreaming(on) {
        streaming = on;
        if (toggleLabel) toggleLabel.textContent = on ? W.waveStop : W.waveStream;
        if (toggle) toggle.className = 'btn btn-sm text-nowrap ' + (on ? 'btn-primary' : 'btn-light-primary');
        if (on) stream();
    }
    if (toggle && streamUrl) toggle.addEventListener('click', function () { setStreaming(!streaming); });
})();
