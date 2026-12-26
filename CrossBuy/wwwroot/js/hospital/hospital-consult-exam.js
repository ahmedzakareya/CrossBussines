// ==========================================================================================
// HOSPITAL SQL-124 — the remote exam room (Views/Shared/_HospitalExamRoom.cshtml). WebRTC peer to peer; the server only
// passes the set-up messages (POST signal, GET poll every second) and the results feed (GET feed).
//   · The HOSPITAL side ("D") owns every offer: it offers when the consultant says hello, and again each time it adds or
//     stops a source (renegotiation on the same connection). Before each offer it names its streams ("tracks"): which is
//     the room camera, the device screen, the device video, the stethoscope. The consultant only answers — no glare.
//   · Each source is its own stream, so the consultant gets each as its own picture or sound: the chosen one large, the
//     others as tiles (a click brings one up). The large picture is always muted; the tiles carry the sound.
//   · The stethoscope opens with the browser's voice filters OFF (stethConstraints): they take heart and lung sounds
//     for noise and fade them out within seconds.
//   · The device screen is sent tuned for detail (text and traces stay sharp), the device video tuned for motion.
//   · SQL-136: a snapshot is a still of the device's screen or video, taken on the HOSPITAL side from the source itself
//     (its full size, not the compressed picture the consultant gets) and kept on the patient's record. The consultant
//     asks ('snap'); the doctor confirms. The room camera is never a snapshot: a photo of the patient has its own consent.
// ==========================================================================================
(function () {
    var R = window.cbExamRoom; if (!R) return;
    var C = R.cfg, W = R.words, EW = R.ecgWords || {}, H = C.side === 'D';
    var root = document.querySelector('[data-exam]'); if (!root) return;
    var main = root.querySelector('[data-exam-main]'), tilesBox = root.querySelector('[data-exam-tiles]'), state = root.querySelector('[data-exam-state]'),
        label = root.querySelector('[data-exam-label]'), guide = root.querySelector('[data-exam-guide]'), srcErr = root.querySelector('[data-exam-src-err]');
    var pc = null, after = 0, queued = [], stopped = false, offering = false, again = false;
    var sources = {};   // this side's sources: kind -> { stream, senders, tile }
    var remote = {};    // the other side's streams: stream id -> { stream, tile }
    var names = {};     // the hospital side's names for its streams: stream id -> kind
    var shown = null, pinned = false;

    function say(t, tone) { state.textContent = t; state.className = 'badge fs-7 fw-bold badge-' + (tone || 'light'); }
    // quiet: the call's own set-up messages run all the time; the «please wait» card is for a save, not for them
    function post(url, body, quiet) {
        var h = { 'Content-Type': 'application/json', 'X-Requested-With': 'XMLHttpRequest', 'RequestVerificationToken': C.token };
        if (quiet) h['X-No-Busy'] = '1';
        return fetch(url, { method: 'POST', headers: h, body: JSON.stringify(body || {}) })
            .then(function (r) { return r.json().catch(function () { return {}; }); });
    }
    function send(kind, payload) { return post(C.signal, { kind: kind, payload: payload == null ? null : JSON.stringify(payload) }, true); }

    // heart and lung sounds are not a voice: echo cancellation, noise suppression and automatic gain take them for noise
    // and fade them out within seconds — each is switched off by name (Firefox ties the three to echoCancellation, Chrome does not)
    function stethConstraints(id) { return { audio: { deviceId: { exact: id }, echoCancellation: false, noiseSuppression: false, autoGainControl: false, channelCount: 1 } }; }

    // ------------------------------------------------------------------ tiles and the large picture
    function kindOf(key) { return key.indexOf('local:') === 0 ? key.slice(6) : (names[key] || (H ? 'consultant' : 'camera')); }
    function caption(key) {
        var k = kindOf(key);
        // the consultant's own camera is just «you»: the room camera and the devices are the hospital's
        if (key.indexOf('local:') === 0) return !H && k === 'camera' ? W.you : W.you + ' · ' + (W[k] || k);
        return k === 'consultant' ? W.other : (W[k] || W.other);
    }
    function streamOf(key) { return key.indexOf('local:') === 0 ? (sources[key.slice(6)] || {}).stream : (remote[key] || {}).stream; }
    function hasVideo(s) { return !!s && s.getVideoTracks().length > 0; }

    function makeTile(key, stream, mine) {
        var t = document.createElement('div');
        t.className = 'position-relative rounded overflow-hidden border border-2';
        t.style.cssText = 'width:168px;height:104px;background:#1e293b;cursor:pointer;border-color:transparent';
        var v = document.createElement('video'); v.autoplay = true; v.playsInline = true; v.muted = !!mine; v.srcObject = stream;
        v.style.cssText = 'width:100%;height:100%;object-fit:cover';
        var icon = document.createElement('div'); icon.className = 'position-absolute top-0 start-0 end-0 bottom-0 d-flex align-items-center justify-content-center';
        icon.innerHTML = '<i class="ki-outline ki-heart fs-2x text-white"></i>';
        var cap = document.createElement('span'); cap.className = 'badge badge-dark position-absolute bottom-0 start-0 m-2 fs-8';
        t.appendChild(v); t.appendChild(icon); t.appendChild(cap);
        t.addEventListener('click', function () { if (hasVideo(streamOf(key))) { pinned = true; show(key); } });
        tilesBox.appendChild(t);
        var tile = { el: t, video: v, icon: icon, cap: cap };
        refreshTile(key, tile);
        return tile;
    }
    function refreshTile(key, tile) {
        if (!tile) return;
        tile.cap.textContent = caption(key);
        tile.icon.classList.toggle('d-none', hasVideo(streamOf(key)));
        tile.el.style.borderColor = key === shown ? 'var(--bs-primary)' : 'transparent';
    }
    function refreshAll() {
        Object.keys(sources).forEach(function (k) { refreshTile('local:' + k, sources[k].tile); });
        Object.keys(remote).forEach(function (id) { refreshTile(id, remote[id].tile); });
    }
    function show(key) {
        var s = streamOf(key);
        if (!hasVideo(s)) return;
        shown = key; main.srcObject = s;
        var k = kindOf(key);
        label.textContent = caption(key);
        guide.classList.toggle('d-none', !(k === 'screen' || k === 'device'));
        if (askSnap) askSnap.classList.toggle('d-none', !(k === 'screen' || k === 'device') || stopped);
        refreshAll();
    }
    // what the large picture shows when the reader has not chosen: for the consultant the device first, then its screen,
    // then the room; for the hospital the consultant, else its own camera
    function choose() {
        if (pinned && shown && hasVideo(streamOf(shown))) return;
        var keys = Object.keys(remote).filter(function (id) { return hasVideo(remote[id].stream); });
        var order = H ? ['consultant', 'camera'] : ['device', 'screen', 'camera'];
        for (var i = 0; i < order.length; i++) {
            var hit = keys.filter(function (id) { return kindOf(id) === order[i]; })[0];
            if (hit) { if (hit !== shown) show(hit); return; }
        }
        if (keys.length) { if (keys[0] !== shown) show(keys[0]); return; }
        if (sources.camera && hasVideo(sources.camera.stream)) { if (shown !== 'local:camera') show('local:camera'); return; }
        shown = null; main.srcObject = null; label.textContent = ''; guide.classList.add('d-none'); if (askSnap) askSnap.classList.add('d-none');
    }

    function ensureRemote(stream) {
        var r = remote[stream.id];
        if (r) { refreshTile(stream.id, r.tile); choose(); return; }
        r = remote[stream.id] = { stream: stream, tile: null };
        r.tile = makeTile(stream.id, stream, false);
        stream.onaddtrack = function () { refreshTile(stream.id, r.tile); choose(); };
        stream.onremovetrack = function () { if (stream.getTracks().length === 0) dropRemote(stream.id); else { refreshTile(stream.id, r.tile); choose(); } };
        choose();
    }
    function dropRemote(id) {
        var r = remote[id]; if (!r) return;
        r.tile.el.remove(); delete remote[id];
        if (shown === id) { shown = null; pinned = false; }
        choose();
    }

    // ------------------------------------------------------------------ the connection
    function fresh() {
        if (pc) { try { pc.close(); } catch (e) { } }
        pc = new RTCPeerConnection({ iceServers: C.ice || [] });
        var any = false;
        Object.keys(sources).forEach(function (k) {
            var s = sources[k]; s.senders = s.stream.getTracks().map(function (t) { any = true; return pc.addTrack(t, s.stream); });
        });
        if (!any) { pc.addTransceiver('audio', { direction: 'recvonly' }); pc.addTransceiver('video', { direction: 'recvonly' }); }
        pc.onicecandidate = function (e) { if (e.candidate) send('ice', e.candidate.toJSON()); };
        pc.ontrack = function (e) { ensureRemote(e.streams && e.streams[0] ? e.streams[0] : new MediaStream([e.track])); };
        pc.onconnectionstatechange = function () {
            if (!pc) return;
            if (pc.connectionState === 'connected') say(W.live, 'primary');
            else if (pc.connectionState === 'failed' || pc.connectionState === 'disconnected') say(W.left, 'light');
        };
        Object.keys(remote).forEach(dropRemote);
        queued = []; offering = false; again = false;
        return pc;
    }
    function announce() {
        var map = {};
        Object.keys(sources).forEach(function (k) { map[sources[k].stream.id] = k; });
        return send('tracks', map);
    }
    // the hospital side offers; a change while an offer waits for its answer is offered again after it
    async function offer(re) {
        if (!H || !pc || stopped) return;
        if (offering) { again = true; return; }
        offering = true;
        try {
            await announce();
            var o = await pc.createOffer(); await pc.setLocalDescription(o);
            await send('offer', { d: pc.localDescription.toJSON(), re: !!re });
        } catch (e) { offering = false; }
    }
    function flush() { queued.splice(0).forEach(function (c) { pc.addIceCandidate(c).catch(function () { }); }); }

    async function handle(s) {
        var body = s.payload ? JSON.parse(s.payload) : null;
        if (s.kind === 'bye') { finish(); return; }
        if (s.kind === 'hello') {
            if (H) { fresh(); say(W.connecting, 'info'); await offer(false); }
            else if (!pc || pc.connectionState !== 'connected') send('hello');   // the hospital joined after me: hello again
            return;
        }
        if (s.kind === 'tracks' && !H) {
            names = body || {};
            Object.keys(remote).forEach(function (id) { if (!names[id]) dropRemote(id); });   // a source the hospital stopped
            refreshAll(); choose();
            return;
        }
        if (s.kind === 'offer' && !H && body && body.d) {
            if (!body.re || !pc || pc.connectionState === 'closed') { fresh(); say(W.connecting, 'info'); }
            await pc.setRemoteDescription(body.d);
            var a = await pc.createAnswer(); await pc.setLocalDescription(a);
            send('answer', pc.localDescription.toJSON());
            flush();
            return;
        }
        if (s.kind === 'answer' && H && pc && pc.signalingState === 'have-local-offer') {
            await pc.setRemoteDescription(body); flush();
            offering = false;
            if (again) { again = false; offer(true); }
            return;
        }
        if (s.kind === 'snap' && H) { var src = body && body.source; if (src === 'screen' || src === 'device') snapshot(src, W.snapAsked); return; }
        if (s.kind === 'ice') { if (pc && pc.remoteDescription) pc.addIceCandidate(body).catch(function () { }); else queued.push(body); }
    }
    // a page opened into a session already under way starts after the other side's last message: replaying old
    // greetings, offers and answers would answer a call that is gone. Its own hello then starts a fresh handshake.
    async function catchUp() {
        for (var n = 0; n < 40; n++) {
            var r = await fetch(C.poll + (C.poll.indexOf('?') < 0 ? '?' : '&') + 'after=' + after, { headers: { 'X-Requested-With': 'XMLHttpRequest' } });
            var d = await r.json(), list = d.signals || [];
            list.forEach(function (s) { after = Math.max(after, s.id); });
            if (d.ended) { finish(d.idle); return; }
            if (list.length < 50) return;
        }
    }
    async function poll() {
        if (stopped) return;
        try {
            var r = await fetch(C.poll + (C.poll.indexOf('?') < 0 ? '?' : '&') + 'after=' + after, { headers: { 'X-Requested-With': 'XMLHttpRequest' } });
            var d = await r.json();
            for (var i = 0; i < (d.signals || []).length; i++) { var s = d.signals[i]; after = Math.max(after, s.id); await handle(s); }
            if (d.ended && !stopped) finish(d.idle);
        } catch (e) { }
        if (!stopped) setTimeout(poll, 1000);
    }
    // SQL-182: a session nobody was in for the idle limit says so
    function finish(idle) {
        if (stopped) return;
        stopped = true; say(idle ? W.idleEnded : W.ended, 'danger');
        if (askSnap) askSnap.classList.add('d-none');
        if (pc) { try { pc.close(); } catch (e) { } }
        Object.keys(sources).forEach(function (k) { sources[k].stream.getTracks().forEach(function (t) { t.stop(); }); if (sources[k].stream.simContext) sources[k].stream.simContext.close().catch(function () { }); });
        if (C.done) setTimeout(function () { location.href = C.done; }, 2500);
    }

    // ------------------------------------------------------------------ this side's sources
    function addSource(kind, stream) {
        if (sources[kind]) dropSource(kind, true);
        var src = sources[kind] = { stream: stream, senders: [], tile: null };
        if (pc && pc.connectionState !== 'closed') src.senders = stream.getTracks().map(function (t) { return pc.addTrack(t, stream); });
        src.tile = makeTile('local:' + kind, stream, true);
        // the browser's own "stop sharing" ends the track: the source goes with it
        stream.getTracks().forEach(function (t) { t.addEventListener('ended', function () { if (sources[kind] === src) dropSource(kind); }); });
        setButton(kind, true);
        choose();
        if (kind !== 'camera') offer(true);
    }
    function dropSource(kind, quiet) {
        var src = sources[kind]; if (!src) return;
        src.stream.getTracks().forEach(function (t) { t.stop(); });
        if (src.stream.simContext) src.stream.simContext.close().catch(function () { });
        if (pc && pc.connectionState !== 'closed') src.senders.forEach(function (x) { try { pc.removeTrack(x); } catch (e) { } });
        if (src.tile) src.tile.el.remove();
        delete sources[kind];
        if (shown === 'local:' + kind) { shown = null; pinned = false; }
        setButton(kind, false);
        choose();
        if (!quiet) offer(true);
    }
    function setButton(kind, on) {
        var sb = root.querySelector('[data-exam-snap="' + kind + '"]'); if (sb) sb.classList.toggle('d-none', !on);
        var b = root.querySelector('[data-exam-src="' + kind + '"]'); if (!b) return;
        b.classList.toggle('btn-light-primary', !on); b.classList.toggle('btn-light-danger', on);
        b.querySelector('[data-exam-src-label]').textContent = on ? W.stop : (kind === 'screen' ? W.share : W.send);
    }
    function fail(msg) { if (!srcErr) return; srcErr.textContent = msg; srcErr.classList.remove('d-none'); }

    // the simulated stethoscope: one heartbeat (S1 then S2) made here and looped at the simulated monitor's rate,
    // sent as a sound channel like a real stethoscope's; 72 a minute when the monitor is not streaming
    function heartRate() {
        var n = root.querySelector('[data-wave-num="hr"]'), v = n ? parseInt(n.textContent, 10) : NaN;
        return v >= 30 && v <= 220 ? v : 72;
    }
    function simSteth() {
        var AC = window.AudioContext || window.webkitAudioContext; if (!AC) throw new Error('no audio');
        var ac = new AC(), rate = ac.sampleRate, hr = heartRate();
        var len = Math.round(rate * 60 / hr), buf = ac.createBuffer(1, len, rate), d = buf.getChannelData(0);
        function sound(at, freqs, decay, amp) {   // a short low thud: a few low tones that die away
            for (var i = Math.round(at * rate); i < len; i++) {
                var t = i / rate - at; if (t > decay * 7) break;
                var s = 0; for (var f = 0; f < freqs.length; f++) s += Math.sin(2 * Math.PI * freqs[f] * t);
                d[i] += amp * Math.min(1, t / 0.004) * Math.exp(-t / decay) * s / freqs.length;
            }
        }
        sound(0.02, [45, 70, 110], 0.028, 0.9);                                   // S1: the valves between atria and ventricles close
        sound(0.02 + Math.min(0.3, 0.45 * 60 / hr), [80, 120, 165], 0.02, 0.65);  // S2: the aortic and pulmonary valves close
        var player = ac.createBufferSource(); player.buffer = buf; player.loop = true;
        var out = ac.createMediaStreamDestination(); player.connect(out); player.start();
        if (ac.state === 'suspended') ac.resume().catch(function () { });
        out.stream.simContext = ac;
        return out.stream;
    }

    async function open(kind) {
        if (srcErr) srcErr.classList.add('d-none');
        try {
            var s;
            if (kind === 'sim-steth') {
                s = simSteth();
                s.getAudioTracks().forEach(function (t) { try { t.contentHint = 'music'; } catch (e) { } });
            } else if (kind === 'screen') {
                s = await navigator.mediaDevices.getDisplayMedia({ video: { frameRate: { ideal: 15 } }, audio: false });
                s.getVideoTracks().forEach(function (t) { try { t.contentHint = 'detail'; } catch (e) { } });
            } else {
                var pick = root.querySelector('[data-exam-pick="' + kind + '"]');
                var id = pick && pick.value; if (!id) { fail(W.none); return; }
                if (kind === 'device') {
                    s = await navigator.mediaDevices.getUserMedia({ video: { deviceId: { exact: id }, width: { ideal: 1920 }, height: { ideal: 1080 }, frameRate: { ideal: 30 } }, audio: false });
                    s.getVideoTracks().forEach(function (t) { try { t.contentHint = 'motion'; } catch (e) { } });
                } else {
                    try { s = await navigator.mediaDevices.getUserMedia(stethConstraints(id)); }
                    catch (e) { s = await navigator.mediaDevices.getUserMedia({ audio: { deviceId: { exact: id }, echoCancellation: false } }); }   // a browser that refuses one of the three
                    s.getAudioTracks().forEach(function (t) { try { t.contentHint = 'music'; } catch (e) { } });
                }
            }
            addSource(kind, s);
        } catch (e) { if (!(e && e.name === 'NotAllowedError' && kind === 'screen')) fail(W.failed); }
    }

    async function fillPickers() {
        if (!H || !navigator.mediaDevices || !navigator.mediaDevices.enumerateDevices) return;
        var list = await navigator.mediaDevices.enumerateDevices();
        var camId = sources.camera ? (sources.camera.stream.getVideoTracks()[0] || { getSettings: function () { return {}; } }).getSettings().deviceId : null;
        function fill(kind, items, skip) {
            var sel = root.querySelector('[data-exam-pick="' + kind + '"]'); if (!sel) return;
            sel.innerHTML = '';
            items.filter(function (d) { return d.deviceId && d.deviceId !== skip && d.deviceId !== 'default' && d.deviceId !== 'communications'; }).forEach(function (d, i) {
                var o = document.createElement('option'); o.value = d.deviceId; o.textContent = d.label || ((W[kind] || kind) + ' ' + (i + 1)); sel.appendChild(o);
            });
            if (!sel.options.length) { var o = document.createElement('option'); o.value = ''; o.textContent = W.none; sel.appendChild(o); }
        }
        fill('device', list.filter(function (d) { return d.kind === 'videoinput'; }), camId);
        fill('steth', list.filter(function (d) { return d.kind === 'audioinput'; }), null);
    }

    // ------------------------------------------------------------------ the results that reached the record
    var feedBox = root.querySelector('[data-exam-feed]'), feedEmpty = root.querySelector('[data-exam-feed-empty]');
    function el(tag, cls, text) { var e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; }
    // SQL-139: a Holter report (PDF) in a large window over the room; the call goes on behind it
    function holterReport(url, title) {
        var m = document.querySelector('[data-holter-modal]');
        if (!m) {
            m = el('div', 'modal fade'); m.setAttribute('data-holter-modal', ''); m.tabIndex = -1;
            var d = el('div', 'modal-dialog modal-dialog-centered modal-xl'), c = el('div', 'modal-content'), h = el('div', 'modal-header py-4');
            var t = el('h3', 'modal-title fw-bold'); t.setAttribute('data-holter-title', ''); h.appendChild(t);
            var x = el('div', 'btn btn-icon btn-sm btn-active-light-primary ms-2'); x.setAttribute('data-bs-dismiss', 'modal'); x.title = W.close || ''; x.setAttribute('aria-label', W.close || '');
            x.appendChild(el('i', 'ki-outline ki-exit-right cb-close fs-1')); h.appendChild(x);
            var b = el('div', 'modal-body p-0'), f = document.createElement('iframe'); f.setAttribute('data-holter-frame', ''); f.style.cssText = 'width:100%;height:78vh;border:0;display:block';
            b.appendChild(f); c.appendChild(h); c.appendChild(b); d.appendChild(c); m.appendChild(d); document.body.appendChild(m);
            m.addEventListener('hidden.bs.modal', function () { m.querySelector('[data-holter-frame]').src = 'about:blank'; });
        }
        m.querySelector('[data-holter-title]').textContent = (W.holter || '') + ' · ' + title;
        m.querySelector('[data-holter-frame]').src = url;
        bootstrap.Modal.getOrCreateInstance(m).show();
    }
    async function feedOnce() {
        if (stopped || !C.feed) return;
        try {
            var r = await fetch(C.feed, { headers: { 'X-Requested-With': 'XMLHttpRequest' } });
            var d = await r.json();
            var items = (d && d.items) || [];
            feedEmpty.classList.toggle('d-none', items.length > 0);
            drawSnaps((d && d.snaps) || []);
            feedBox.innerHTML = '';
            items.forEach(function (it) {
                var row = el('div', 'd-flex align-items-start gap-3 py-3 border-bottom border-gray-200');
                row.appendChild(el('span', 'badge badge-light-primary fs-8 flex-shrink-0', W[it.kind] || it.kind));
                var mid = el('div', 'flex-grow-1 min-w-0');
                var head = el('div', 'd-flex align-items-center gap-2 flex-wrap');
                head.appendChild(el('span', 'fw-bold text-gray-800 fs-7', it.title));
                var at = el('span', 'text-muted fs-8 hp-num', it.at); at.setAttribute('dir', 'ltr'); head.appendChild(at);
                if (it.critical) head.appendChild(el('span', 'badge badge-light-danger fs-8', W.critical));
                if (it.state && W[it.state]) head.appendChild(el('span', 'badge badge-light fs-8', W[it.state]));
                if (it.simulated) head.appendChild(el('span', 'badge badge-light-primary border border-dashed border-primary fs-8', W.simulated));   // SQL-126
                mid.appendChild(head);
                var tx = el('div', 'text-gray-700 fs-7 mt-1', it.text); tx.setAttribute('dir', 'auto'); mid.appendChild(tx);
                if (it.kind === 'ecg' && it.trace && C.ecg && window.cbEcg) {   // the tracing (DICOM), drawn on ECG paper
                    var tb = el('button', 'btn btn-sm btn-light-primary mt-2', W.trace); tb.type = 'button';
                    tb.setAttribute('data-exam-ecg', it.id);
                    tb.addEventListener('click', function () { window.cbEcg.open({ url: C.ecg + '/' + it.id, title: (EW.title || '') + ' · ' + it.title, words: EW }); });
                    mid.appendChild(tb);
                }
                if (it.kind === 'holter' && it.report && C.holter) {   // SQL-139: the Holter station's report (PDF), read in the room
                    var hb = el('button', 'btn btn-sm btn-light-primary mt-2', W.holterReport); hb.type = 'button';
                    hb.setAttribute('data-exam-holter', it.id);
                    hb.addEventListener('click', function () { holterReport(C.holter + '/' + it.id, it.title); });
                    mid.appendChild(hb);
                }
                row.appendChild(mid);
                feedBox.appendChild(row);
            });
        } catch (e) { }
    }
    async function feed() { await feedOnce(); if (!stopped) setTimeout(feed, 8000); }

    // ------------------------------------------------------------------ SQL-136: snapshots of a device's picture
    var askSnap = root.querySelector('[data-exam-ask-snap]'), snapsBox = root.querySelector('[data-exam-snaps]'), snapsEmpty = root.querySelector('[data-exam-snaps-empty]');
    function fmt(t, a) { return String(t).replace('{0}', a); }
    function ask(text) { return window.cbConfirm ? cbConfirm(text) : Promise.resolve(true); }
    // the source's own frame at its full size: PNG keeps a screen's text sharp; a large frame (or a video) goes as JPEG
    function grab(stream) {
        return new Promise(function (done, failed) {
            var v = document.createElement('video'); v.muted = true; v.playsInline = true; v.srcObject = stream;
            v.onloadeddata = function () {
                var c = document.createElement('canvas'); c.width = v.videoWidth; c.height = v.videoHeight;
                if (!c.width || !c.height) { failed(); return; }
                c.getContext('2d').drawImage(v, 0, 0, c.width, c.height);
                v.srcObject = null;
                c.toBlob(function (png) {
                    if (png && png.size <= 4.5 * 1024 * 1024) { done(png); return; }
                    c.toBlob(function (jpg) { jpg ? done(jpg) : failed(); }, 'image/jpeg', 0.92);
                }, 'image/png');
            };
            v.play().catch(function () { });
        });
    }
    function snapshot(kind, question) {
        var src = sources[kind];
        if (!src || !hasVideo(src.stream)) { if (window.toastr) toastr.warning(fmt(W.snapOff, W[kind] || kind)); return; }
        ask(fmt(question || W.snapConfirm, W[kind] || kind)).then(function (ok) {
            if (!ok || !sources[kind]) return;
            grab(sources[kind].stream).then(function (blob) {
                var f = new FormData(); f.append('source', kind); f.append('image', blob, 'snapshot');
                return fetch(C.snap, { method: 'POST', headers: { 'X-Requested-With': 'XMLHttpRequest', 'RequestVerificationToken': C.token }, body: f })
                    .then(function (r) { return r.json().catch(function () { return {}; }); })
                    .then(function (res) {
                        if (!res || !res.ok) { if (window.toastr) toastr.error((res && res.error) || W.failed); return; }
                        if (window.toastr) toastr.success(W.snapKept);
                        feedOnce();
                    });
            }, function () { if (window.toastr) toastr.error(W.failed); });
        });
    }
    root.querySelectorAll('[data-exam-snap]').forEach(function (b) {
        b.addEventListener('click', function () { snapshot(b.getAttribute('data-exam-snap')); });
    });
    var asking = false;   // the ask's answer stays on the button for a few seconds; a faded (disabled) button over the picture could not be read
    if (askSnap) askSnap.addEventListener('click', function () {
        if (asking) return;
        var k = shown ? kindOf(shown) : null; if (k !== 'screen' && k !== 'device') return;
        ask(fmt(W.snapAskConfirm, W[k])).then(function (ok) {
            if (!ok) return;
            // the portal has no toasts: the button itself says the ask went (or not) for a few seconds
            var was = askSnap.innerHTML; asking = true;
            send('snap', { source: k }).then(function (res) {
                var ok2 = res && res.ok, text = ok2 ? W.snapAskSent : ((res && res.error) || W.failed);
                if (window.toastr) { if (ok2) toastr.success(text); else toastr.error(text); }
                askSnap.textContent = text; askSnap.classList.toggle('btn-light-danger', !ok2);
                setTimeout(function () { askSnap.innerHTML = was; asking = false; askSnap.classList.remove('btn-light-danger'); }, 4000);
            });
        });
    });
    function drawSnaps(list) {
        if (!snapsBox || !C.snap) return;
        snapsEmpty.classList.toggle('d-none', list.length > 0);
        snapsBox.innerHTML = '';
        list.forEach(function (x) {
            var a = el('a', 'd-block position-relative rounded overflow-hidden border border-gray-300'); a.href = C.snap + '/' + x.id; a.target = '_blank'; a.rel = 'noopener';
            a.style.cssText = 'width:calc(50% - .5rem);aspect-ratio:16/9;background:#0b1220';   // two a row in the narrow column
            var img = el('img'); img.src = C.snap + '/' + x.id; img.alt = W[x.source] || x.source; img.loading = 'lazy'; img.style.cssText = 'width:100%;height:100%;object-fit:contain';
            var cap = el('span', 'badge badge-dark position-absolute bottom-0 start-0 m-1 fs-9', (W[x.source] || x.source) + ' · ' + x.at);
            a.appendChild(img); a.appendChild(cap); snapsBox.appendChild(a);
        });
    }

    // ------------------------------------------------------------------ SQL-126: simulated devices (the hospital side, for demonstrations)
    var sim = root.querySelector('[data-exam-sim]');
    if (sim) sim.addEventListener('click', function (e) {
        var b = e.target.closest('[data-exam-sim-send]'); if (!b || b.disabled) return;
        var k = b.getAttribute('data-exam-sim-send'), err = sim.querySelector('[data-exam-sim-err="' + k + '"]');
        (window.cbConfirm ? cbConfirm(W.simConfirm) : Promise.resolve(true)).then(function (ok) {
            if (!ok) return;
            err.classList.add('d-none'); b.disabled = true;
            post(sim.getAttribute('data-exam-sim'), { kind: k }).then(function (res) {
                b.disabled = false;
                if (!res || !res.ok) { err.textContent = (res && (res.error || res.code)) || W.failed; err.classList.remove('d-none'); return; }
                if (window.toastr) toastr.success(k === 'imaging' ? W.simSentImaging : W.simSent);
                setTimeout(feedOnce, 600);
            }, function () { b.disabled = false; err.textContent = W.failed; err.classList.remove('d-none'); });
        });
    });

    // ------------------------------------------------------------------ controls
    root.querySelector('[data-exam-mute]').addEventListener('click', function () {
        var c = sources.camera; if (!c) return;
        c.stream.getAudioTracks().forEach(function (t) { t.enabled = !t.enabled; }); this.classList.toggle('btn-danger'); this.classList.toggle('btn-light');
    });
    root.querySelector('[data-exam-cam]').addEventListener('click', function () {
        var c = sources.camera; if (!c) return;
        c.stream.getVideoTracks().forEach(function (t) { t.enabled = !t.enabled; }); this.classList.toggle('btn-danger'); this.classList.toggle('btn-light');
    });
    root.querySelector('[data-exam-leave]').addEventListener('click', function () {
        if (H && C.end) {
            (window.cbConfirm ? cbConfirm(W.confirm, { kind: 'danger' }) : Promise.resolve(true)).then(function (ok) {
                if (!ok) return;
                post(C.end).then(function () { finish(); if (C.done) location.href = C.done; });
            });
        } else { finish(); if (C.done) location.href = C.done; }
    });
    root.querySelectorAll('[data-exam-src]').forEach(function (b) {
        b.addEventListener('click', function () { var k = b.getAttribute('data-exam-src'); if (sources[k]) dropSource(k); else open(k); });
    });

    (navigator.mediaDevices && navigator.mediaDevices.getUserMedia ? navigator.mediaDevices.getUserMedia({ audio: true, video: true }) : Promise.reject())
        .then(function (s) { addSource('camera', s); }, function () { say(W.nocam, 'light'); })
        .then(fillPickers, fillPickers)
        .then(function () { return catchUp().catch(function () { }); })
        .then(function () { if (stopped) return; send('hello'); if (sources.camera) say(W.waiting, 'light'); poll(); feed(); });
})();
