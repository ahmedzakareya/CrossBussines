// RC-3b — Kitchen Display Screen (KDS). Reads /pos/kds/tickets (poll) and advances line status via /pos/kds/line-status.
// Operational only — never touches accounting. Real-time (SignalR) comes in RC-3c; for now we poll.
(function () {
    var K = window.KDS || {}; var U = K.urls || {}, L = K.L || {}, RTL = !!K.rtl;
    var STATIONS = K.stations || [];
    var token = (document.querySelector('#af input[name="__RequestVerificationToken"]') || {}).value || '';
    var grid = document.getElementById('kdsGrid'), emptyEl = document.getElementById('kdsEmpty'), countEl = document.getElementById('kdsCount'), tabsEl = document.getElementById('kdsTabs'), allDayEl = document.getElementById('kdsAllDay');
    var tickets = [];
    // RC-3e: station filter (client-side). Persisted so a station screen remembers its tab.
    var curStation = (function () { try { return localStorage.getItem('cbKdsStation') || 'all'; } catch (e) { return 'all'; } })();

    function esc(s) { return String(s == null ? '' : s).replace(/[&<>"]/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]; }); }
    // normalise a stored item image path (backslashes → slashes, ensure leading slash); null if none
    function imgSrc(p) { if (!p) return null; p = String(p).replace(/\\/g, '/'); if (!/^https?:|^\//.test(p)) p = '/' + p; return p; }
    function post(u, d) {
        var fd = new FormData(); fd.append('__RequestVerificationToken', token);
        Object.keys(d).forEach(function (k) { fd.append(k, d[k]); });
        return fetch(u, { method: 'POST', body: fd, headers: { 'X-Requested-With': 'fetch' } }).then(function (r) { return r.json(); });
    }
    // Friendly elapsed duration ("منذ 3 د" / "1 س 20 د"), NOT a clock — a wall-clock time reads wrong for "how long ago".
    function elapsedText(iso) {
        if (!iso) return RTL ? 'الآن' : 'now';
        var ms = Date.now() - Date.parse(iso); if (!(ms > 0)) ms = 0;
        var m = Math.floor(ms / 60000);
        if (m < 1) return RTL ? 'الآن' : 'now';
        var h = Math.floor(m / 60), mm = m % 60;
        if (h > 0) return RTL ? (h + ' س ' + mm + ' د') : (h + 'h ' + mm + 'm');
        return RTL ? (m + ' د') : (m + 'm');
    }
    // Urgency against the station's PREP TARGET (TargetMinutes on each line, the same figure /pos/kds/board-signal
    // measures with): under 60% fresh, up to the target ageing, past it LATE. A done ticket is never late.
    function ageMin(iso) { return iso ? Math.floor(Math.max(0, Date.now() - Date.parse(iso)) / 60000) : 0; }
    function elapsedTier(iso, target) {
        if (!iso) return 'success';
        var m = ageMin(iso), t = target > 0 ? target : 15;
        return m > t ? 'danger' : (m >= t * 0.6 ? 'warning' : 'success');
    }
    // the visible lines still being made: their oldest send time and their tightest target
    function openLines(lines) { return (lines || []).filter(function (l) { return l.kdsStatus !== 'Ready'; }); }
    function ticketTarget(lines) { var ls = openLines(lines); return ls.length ? Math.min.apply(null, ls.map(function (l) { return l.targetMinutes || 15; })) : 0; }
    function ticketSince(lines, fallback) { var ls = openLines(lines).filter(function (l) { return l.sinceUtcIso; }).map(function (l) { return l.sinceUtcIso; }).sort(); return ls.length ? ls[0] : fallback; }
    function lineLate(l) { return l.kdsStatus !== 'Ready' && ageMin(l.sinceUtcIso) > (l.targetMinutes || 15); }
    function statusLabel(s) { return s === 'Ready' ? L.ready : (s === 'Preparing' ? L.preparing : L['new']); }
    function nextStatus(s) { return s === 'New' ? 'Preparing' : (s === 'Preparing' ? 'Ready' : null); }
    // KDS status colours — brand-aligned (crossbuy-brand: --bs-primary #0E4A9E). New=primary(brand), Preparing=warning, Ready=success. No off-brand blue/purple.
    function statusColor(s) { return s === 'Ready' ? 'success' : (s === 'Preparing' ? 'warning' : 'primary'); }
    function TL(ar, en) { return RTL ? ar : en; }
    // coursing labels (PosOrderLine.Course: 1 starters, 2 mains, 3 dessert; null/0 = no course)
    function courseLabel(c) { return c === 1 ? TL('المقبلات', 'Starters') : (c === 2 ? TL('الأطباق الرئيسية', 'Mains') : (c === 3 ? TL('الحلو', 'Dessert') : '')); }
    // Every status change is CONFIRMED first (no "click and get surprised"), then a toast reports the result.
    function cbConfirm(text, toReady) {
        if (window.CB && window.CB.confirm) {
            return window.CB.confirm({
                type: 'generic', icon: 'question',
                title: TL('تأكيد تغيير الحالة', 'Confirm status change'), text: text,
                confirmText: TL('Confirm', 'Confirm'),
                confirmClass: toReady ? 'btn btn-success' : 'btn btn-warning'
            });
        }
        return Promise.resolve(window.confirm(text));
    }
    function toastOk(m) { if (window.CB && window.CB.toast) window.CB.toast.success(m); }
    function toastErr(m) { if (window.CB && window.CB.toast) window.CB.toast.error(m); }

    // station tabs: «الكل» + one per branch station — Metronic nav-line-tabs (brand green underline via crossbuy-brand.css)
    function renderTabs() {
        if (!tabsEl) return;
        if (!STATIONS.length) { tabsEl.style.display = 'none'; return; }
        // Reference tab shape (Metronic nav-line-tabs): a continuous bottom line under ALL tabs + a coloured segment
        // under the active one. Spaced with me-8; active underline/text = brand green (crossbuy-brand.css).
        var tab = function (id, label) {
            var late = lateCount(id), ready = id === 'ready' ? tickets.filter(ticketFullyReady).length : 0;
            var badge = late > 0 ? '<span class="badge badge-circle badge-danger ms-2 fs-9">' + late + '</span>'
                : (ready > 0 ? '<span class="badge badge-circle badge-primary ms-2 fs-9">' + ready + '</span>' : '');
            return '<li class="nav-item"><button type="button" class="nav-link text-active-primary pb-4 me-8' + (curStation === id ? ' active' : '') + '" data-st="' + id + '">' + esc(label) + badge + '</button></li>';
        };
        var html = tab('all', L.all || 'All');
        html += STATIONS.map(function (s) { return tab(String(s.id), s.name); }).join('');
        html += tab('ready', TL('جاهز للتقديم', 'Ready to serve'));   // EXPO pass: orders whose items are all ready
        tabsEl.innerHTML = html;
    }
    function lineInStation(l) { return curStation === 'all' || String(l.stationId) === curStation; }
    // tickets with a late line at this station ('all' = anywhere); the expo pass has no late count of its own
    function lateCount(id) {
        if (id === 'ready') return 0;
        return tickets.filter(function (t) { return (t.lines || []).some(function (l) { return (id === 'all' || String(l.stationId) === id) && lineLate(l); }); }).length;
    }

    function ticketFullyReady(t) { var ls = t.lines || []; return ls.length > 0 && ls.every(function (l) { return l.kdsStatus === 'Ready'; }); }
    // ALL-DAY: across the station's visible tickets, how many of each item are STILL to make (not yet Ready).
    // It is the single number a line cook acts on — "12 burgers now" — instead of counting across cards.
    function renderAllDay(view) {
        if (!allDayEl) return;
        if (curStation === 'ready') { allDayEl.innerHTML = ''; return; }   // the expo pass isn't a prep list
        var counts = {};
        view.forEach(function (v) { v.lines.forEach(function (l) { if (l.kdsStatus !== 'Ready') { var k = l.name || '?'; counts[k] = (counts[k] || 0) + (Number(l.qty) || 0); } }); });
        var arr = Object.keys(counts).map(function (k) { return { name: k, qty: counts[k] }; }).sort(function (a, b) { return b.qty - a.qty; });
        if (!arr.length) { allDayEl.innerHTML = ''; return; }
        allDayEl.innerHTML = '<div class="card shadow-xs"><div class="card-body py-3 px-5 d-flex align-items-center flex-wrap gap-2">'
            + '<span class="fw-bold text-gray-700 me-2"><i class="ki-outline ki-abstract-26 fs-4 me-1"></i>' + TL('المطلوب تحضيره الآن', 'Still to make') + '</span>'
            + arr.map(function (x) { return '<span class="badge badge-light-primary fs-6 py-2 px-3"><span class="fw-bolder">' + x.qty + '×</span> ' + esc(x.name) + '</span>'; }).join('')
            + '</div></div>';
    }

    function render() {
        // Normal tabs filter each ticket to the station's lines; the EXPO pass ('ready') shows only
        // fully-ready orders (all their lines) so the runner knows exactly what is ready to take out.
        var view;
        if (curStation === 'ready') {
            view = tickets.filter(ticketFullyReady).map(function (t) { return { t: t, lines: t.lines || [] }; });
        } else {
            view = tickets.map(function (t) {
                var ls = (t.lines || []).filter(lineInStation);
                return ls.length ? { t: t, lines: ls } : null;
            }).filter(Boolean);
        }
        renderAllDay(view);
        if (countEl) countEl.textContent = view.length;
        if (!view.length) { grid.innerHTML = ''; if (emptyEl) emptyEl.classList.remove('d-none'); return; }
        if (emptyEl) emptyEl.classList.add('d-none');
        // Card design adapted from Metronic demo39 pages/user-profile/projects.html
        // (symbol + status badge in the header, dashed stat boxes, progress bar) — line list lives in the body.
        grid.innerHTML = view.map(function (v) {
            var t = v.t;
            var oc = statusColor(t.orderKds);   // order-level colour → symbol, status badge, progress bar
            var isTable = !!t.tableCode;
            var whereIcon = isTable ? 'ki-geolocation' : 'ki-handcart';
            var whereTitle = isTable ? (esc(L.table) + ' ' + esc(t.tableCode)) : esc(L.takeaway);
            // #4 waiter: show WHO is serving this ticket — their photo (not a glyph) + name. Renders only when
            // the ticket carries serverName (Design exposes serverName/serverPhoto on the /pos/kds/tickets JSON);
            // until then it is empty, so nothing changes. "Show the person, not a glyph."
            var serverChip = t.serverName
                ? '<span class="d-flex align-items-center gap-1 mt-1 fs-8 text-gray-600">'
                    + (t.serverPhoto
                        ? '<img src="' + esc(imgSrc(t.serverPhoto)) + '" class="rounded-circle" style="width:18px;height:18px;object-fit:cover"/>'
                        : '<i class="ki-outline ki-user fs-8"></i>')
                    + '<span>' + esc(t.serverName) + '</span></span>'
                : '';
            var total = v.lines.length;
            var readyCount = v.lines.filter(function (l) { return l.kdsStatus === 'Ready'; }).length;
            var pct = total ? Math.round(readyCount / total * 100) : 0;

            var target = ticketTarget(v.lines), since = ticketSince(v.lines, t.sinceUtcIso);
            var isLate = v.lines.some(lineLate);
            var lateBadge = isLate ? '<span class="badge badge-danger fw-bold px-3 py-2 me-2"><i class="ki-outline ki-timer fs-7 text-white me-1"></i>' + TL('متأخر', 'Late') + '</span>' : '';
            var head = '<div class="card-header border-0 pt-7">'
                + '<div class="card-title m-0">'
                + '<div class="symbol symbol-45px w-45px bg-light-' + oc + ' me-3"><span class="symbol-label"><i class="ki-outline ' + whereIcon + ' fs-2 text-' + oc + '"></i></span></div>'
                + '<div class="d-flex flex-column"><span class="fs-3 fw-bold text-gray-900">' + whereTitle + '</span><span class="fs-6 fw-semibold text-gray-500">' + esc(L.order) + ' #' + t.orderId + '</span>' + serverChip + '</div>'
                + '</div>'
                + '<div class="card-toolbar">' + lateBadge + '<span class="badge badge-light-' + oc + ' fw-bold px-4 py-3">' + esc(statusLabel(t.orderKds)) + '</span></div></div>';

            var tier = target ? elapsedTier(since, target) : 'success';   // against the station's prep target (fresh→ageing→late)
            var stats = '<div class="d-flex flex-wrap mb-4">'
                + '<div class="border border-' + tier + ' border-dashed rounded min-w-110px py-2 px-4 me-4 mb-3 kt-timebox" data-since="' + esc(since) + '" data-target="' + target + '" data-tier="' + tier + '">'
                + '<div class="d-flex align-items-center">'
                + '<span class="pulse pulse-' + tier + ' me-3 kt-pulse"><span class="pulse-ring"></span><i class="ki-outline ki-time fs-4 text-' + tier + ' kt-ticon"></i></span>'
                + '<span class="fs-5 fw-bold text-' + tier + ' kt-time">' + elapsedText(since) + '</span></div>'
                + '<div class="fw-semibold text-gray-500 fs-8 mt-1">' + TL('منذ الإرسال', 'Since sent') + (target ? ' · ' + TL('الهدف ' + target + ' د', 'target ' + target + 'm') : '') + '</div></div>'
                + '<div class="border border-gray-300 border-dashed rounded min-w-100px py-2 px-4 me-4 mb-3"><div class="fs-5 text-gray-800 fw-bold">' + readyCount + '/' + total + '</div><div class="fw-semibold text-gray-500 fs-8 mt-1">' + esc(L.ready) + '</div></div>'
                // coursing: later courses still held at the till - the cook sees what is coming, nothing to make yet
                + (t.heldCount > 0 ? '<div class="border border-primary border-dashed rounded min-w-100px py-2 px-4 mb-3"><div class="fs-5 text-primary fw-bold">' + t.heldCount + '</div><div class="fw-semibold text-gray-500 fs-8 mt-1">' + TL('بانتظار الإطلاق', 'Waiting to fire') + '</div></div>' : '')
                + '</div>';
            var progress = '<div class="h-6px w-100 bg-light rounded mb-6"><div class="bg-' + oc + ' rounded h-6px" role="progressbar" style="width:' + pct + '%"></div></div>';

            var flow = ['New', 'Preparing', 'Ready'];
            function lineHtml(l) {
                var st = l.kdsStatus || 'New';
                var sc = statusColor(st);
                var stTag = (curStation === 'all' && l.stationName) ? '<span class="badge badge-light fs-8 ms-2">' + esc(l.stationName) + '</span>' : '';
                // status change = pick from a Metronic dropdown LIST (forward statuses only); confirm happens on pick.
                var control;
                if (st === 'Ready') {
                    control = '<span class="badge badge-light-success py-2 px-3"><i class="ki-outline ki-check fs-7 me-1"></i>' + esc(L.ready) + '</span>';
                } else {
                    var ci = flow.indexOf(st), items = '';
                    for (var i = ci + 1; i < flow.length; i++) {
                        items += '<div class="menu-item px-2"><a href="#" class="menu-link px-3 py-2 kl-set" data-order="' + t.orderId + '" data-line="' + l.lineId + '" data-status="' + flow[i] + '" data-name="' + esc(l.name) + '"><span class="bullet bullet-dot bg-' + statusColor(flow[i]) + ' me-3"></span>' + esc(statusLabel(flow[i])) + '</a></div>';
                    }
                    control = '<div>'
                        + '<button type="button" class="btn btn-sm btn-light-' + sc + ' py-1 px-3 d-flex align-items-center" data-kt-menu-trigger="click" data-kt-menu-placement="bottom-end">' + esc(statusLabel(st)) + '<i class="ki-outline ki-down fs-8 ms-2"></i></button>'
                        + '<div class="menu menu-sub menu-sub-dropdown menu-column menu-rounded menu-gray-800 menu-state-bg-light-primary fw-semibold w-150px py-2" data-kt-menu="true">'
                        + '<div class="menu-item px-3"><div class="menu-content text-muted fs-8 text-uppercase px-3 pb-1">' + TL('تغيير الحالة', 'Change status') + '</div></div>'
                        + items + '</div></div>';
                }
                var img = imgSrc(l.image);   // the DISH'S real photo (Item.ImagePath) — a food thumbnail, not an avatar
                var thumb = img
                    ? '<div class="symbol symbol-50px me-3"><img src="' + esc(img) + '" alt="" class="rounded"/></div>'
                    : '<div class="symbol symbol-50px me-3"><span class="symbol-label bg-light-' + sc + ' rounded"><i class="ki-outline ki-cup fs-2 text-' + sc + '"></i></span></div>';
                var strike = st === 'Ready' ? ' text-decoration-line-through opacity-50' : '';
                var mods = (l.modifiers && l.modifiers.length)
                    ? '<div class="fs-8 text-gray-600' + strike + '">' + l.modifiers.map(function (m) { return '+ ' + esc(m); }).join(', ') + '</div>' : '';
                return '<div class="d-flex align-items-center py-3 px-3 border-bottom border-gray-200 border-dashed">'
                    + thumb
                    + '<div class="flex-grow-1 me-2">'
                    + '<span class="fs-6 fw-bold text-gray-800' + strike + '"><span class="text-' + statusColor('New') + '">' + l.qty + '× </span>' + esc(l.name) + '</span>' + stTag
                    + (lineLate(l) ? '<span class="badge badge-light-danger fs-8 ms-2">' + TL('متأخر', 'Late') + '</span>' : '') + mods + '</div>'
                    + control + '</div>';
            }

            // COURSING: group the ticket's (already-fired) lines by course and label each group. A line with no
            // course (null → 0) renders WITHOUT a header, so a non-coursed ticket looks exactly as it did before.
            // Waiting courses never reach the KDS (the server holds them until fired), so this only lays out what's here.
            var byCourse = {};
            v.lines.forEach(function (l) { var cc = l.course || 0; (byCourse[cc] = byCourse[cc] || []).push(l); });
            var lines = Object.keys(byCourse).map(Number).sort(function (a, b) { return a - b; }).map(function (cc) {
                var hdr = cc > 0 ? '<div class="d-flex align-items-center gap-2 mt-3 mb-1"><span class="badge badge-light-primary fs-8 fw-bold"><i class="ki-outline ki-ranking fs-8 me-1"></i>' + esc(courseLabel(cc)) + '</span><span class="flex-grow-1 border-bottom border-gray-300 border-dashed"></span></div>' : '';
                return hdr + byCourse[cc].map(lineHtml).join('');
            }).join('');

            var allReady = v.lines.every(function (l) { return l.kdsStatus === 'Ready'; });   // for the VISIBLE (station's) lines
            var foot = curStation === 'ready'
                ? '<div class="card-footer py-4"><button type="button" class="btn btn-sm btn-primary w-100 kt-serve" data-order="' + t.orderId + '"><i class="ki-outline ki-delivery fs-5 me-1"></i>' + TL('تم التقديم', 'Served') + '</button></div>'
                : (allReady ? '' : '<div class="card-footer py-4"><button type="button" class="btn btn-sm btn-light-success w-100 kt-allready" data-order="' + t.orderId + '"><i class="ki-outline ki-check-circle fs-5 me-1"></i>' + esc(L.allReady) + '</button></div>');
            return '<div class="col-md-6 col-xl-4"><div class="card hover-elevate-up shadow-xs h-100' + (isLate ? ' kds-late' : '') + '" data-order="' + t.orderId + '">'
                + head
                + '<div class="card-body pt-3 pb-6 px-8">' + stats + progress + '<div class="d-flex flex-column">' + lines + '</div></div>'
                + foot + '</div></div>';
        }).join('');
        // dynamically-rendered dropdowns need KTMenu wired up (Metronic only auto-inits menus present at page load)
        if (window.KTMenu && typeof KTMenu.createInstances === 'function') { try { KTMenu.createInstances(); } catch (e) { } }
    }

    var busy = false;
    // Advance ONE line — confirm first, then apply, then toast.
    function advance(orderId, lineId, status, name) {
        if (busy) return;
        var toReady = status === 'Ready';
        var q = toReady
            ? TL('Mark «' + name + '» as ready?', 'Mark "' + name + '" as ready?')
            : TL('بدء تحضير «' + name + '»؟', 'Start preparing "' + name + '"?');
        cbConfirm(q, toReady).then(function (ok) {
            if (!ok) return;
            busy = true;
            post(U.lineStatus, { orderId: orderId, lineId: lineId, status: status }).then(function (j) {
                busy = false;
                if (j.ok) { toastOk(toReady ? TL('تم تعليم الصنف كجاهز', 'Item marked ready') : TL('بدأ تحضير الصنف', 'Preparation started')); load(); }
                else toastErr(j.error || TL('تعذّر تحديث الحالة', 'Could not update status'));
            }).catch(function () { busy = false; toastErr(TL('تعذّر الاتصال', 'Connection failed')); });
        });
    }
    // Mark all VISIBLE (current station) lines Ready — confirm first, then apply sequentially, then toast.
    function allReady(orderId) {
        var t = tickets.filter(function (x) { return x.orderId === orderId; })[0]; if (!t) return;
        // only ready the lines VISIBLE in the current station tab (don't touch other stations' lines)
        var pending = (t.lines || []).filter(function (l) { return l.kdsStatus !== 'Ready' && lineInStation(l); });
        if (!pending.length) return;
        cbConfirm(TL('تعليم كل أصناف الطلب #' + orderId + ' كجاهزة؟ (' + pending.length + ' صنف)', 'Mark all items of order #' + orderId + ' as ready? (' + pending.length + ' items)'), true).then(function (ok) {
            if (!ok) return;
            busy = true;
            (function step(i) {
                if (i >= pending.length) { busy = false; toastOk(TL('تم تعليم الطلب كجاهز', 'Order marked ready')); load(); return; }
                post(U.lineStatus, { orderId: orderId, lineId: pending[i].lineId, status: 'Ready' }).then(function () { step(i + 1); }).catch(function () { step(i + 1); });
            })(0);
        });
    }

    // THE PASS: the runner takes the order out - confirm, then it leaves the board for good.
    function serve(orderId) {
        if (busy) return;
        cbConfirm(TL('تأكيد تقديم الطلب #' + orderId + '؟ سيختفي من شاشة المطبخ.', 'Confirm order #' + orderId + ' is served? It will leave the kitchen screen.'), true).then(function (ok) {
            if (!ok) return;
            busy = true;
            post(U.serve, { orderId: orderId }).then(function (j) {
                busy = false;
                if (j.ok) { toastOk(TL('تم تقديم الطلب', 'Order served')); load(); }
                else toastErr(j.error || TL('تعذّر تسجيل التقديم', 'Could not record serving'));
            }).catch(function () { busy = false; toastErr(TL('تعذّر الاتصال', 'Connection failed')); });
        });
    }

    grid.addEventListener('click', function (e) {
        var set = e.target.closest('.kl-set');
        if (set) { e.preventDefault(); advance(parseInt(set.getAttribute('data-order')), parseInt(set.getAttribute('data-line')), set.getAttribute('data-status'), set.getAttribute('data-name') || ''); return; }
        var ar = e.target.closest('.kt-allready');
        if (ar) { allReady(parseInt(ar.getAttribute('data-order'))); return; }
        var sv = e.target.closest('.kt-serve');
        if (sv) { serve(parseInt(sv.getAttribute('data-order'))); return; }
    });

    // RC-3e: station tabs — filter to a station (persisted); no re-fetch, just re-filter the loaded tickets
    if (tabsEl) tabsEl.addEventListener('click', function (e) {
        var b = e.target.closest('.nav-link'); if (!b) return;
        curStation = b.getAttribute('data-st');
        try { localStorage.setItem('cbKdsStation', curStation); } catch (x) { }
        renderTabs(); render();
    });

    function load() {
        return fetch(U.tickets, { headers: { 'X-Requested-With': 'fetch' }, cache: 'no-store' }).then(function (r) { return r.json(); })
            .then(function (j) { if (j && j.ok) { tickets = j.tickets || []; renderTabs(); render(); } }).catch(function () { });
    }

    var tgModalEl = document.getElementById('kdsTargetsModal');
    function openTargets() {
        var body = document.getElementById('kdsTargetsBody'); if (!body || !tgModalEl) return;
        body.innerHTML = STATIONS.map(function (st) {
            return '<div class="mb-5"><label class="form-label fw-semibold" for="tg-' + st.id + '">' + esc(st.name) + '</label>'
                + '<div class="input-group input-group-solid"><input type="number" min="1" max="240" step="1" class="form-control kds-tg" id="tg-' + st.id + '" data-st="' + st.id + '" value="' + (st.targetMinutes || '') + '" placeholder="15">'
                + '<span class="input-group-text">' + TL('دقيقة', 'min') + '</span></div>'
                + '<div class="invalid-feedback d-block d-none" id="tg-err-' + st.id + '">' + TL('أدخل عددًا صحيحًا من 1 إلى 240، أو اتركه فارغًا ليأخذ 15 دقيقة.', 'Enter a whole number from 1 to 240, or leave it empty for 15 minutes.') + '</div></div>';
        }).join('');
        bootstrap.Modal.getOrCreateInstance(tgModalEl).show();
    }
    function saveTargets() {
        var inputs = [].slice.call(document.querySelectorAll('#kdsTargetsBody .kds-tg')), bad = false, changes = [];
        inputs.forEach(function (i) {
            var raw = i.value.trim(), n = raw === '' ? null : Number(raw), id = parseInt(i.getAttribute('data-st'), 10);
            var wrong = n !== null && !(Math.floor(n) === n && n >= 1 && n <= 240);
            i.classList.toggle('is-invalid', wrong); document.getElementById('tg-err-' + id).classList.toggle('d-none', !wrong);
            if (wrong) { bad = true; return; }
            var st = STATIONS.filter(function (x) { return x.id === id; })[0];
            if (st && (st.targetMinutes || null) !== n) changes.push({ id: id, name: st.name, n: n });
        });
        if (bad) return;
        if (!changes.length) { bootstrap.Modal.getOrCreateInstance(tgModalEl).hide(); return; }
        var list = changes.map(function (c) { return c.name + ': ' + (c.n === null ? TL('الافتراضي (15)', 'default (15)') : c.n + ' ' + TL('د', 'min')); }).join('، ');
        cbConfirm(TL('حفظ أهداف وقت التحضير؟ ', 'Save the prep-time targets? ') + list, false).then(function (ok) {
            if (!ok) return;
            (function step(i) {
                if (i >= changes.length) { bootstrap.Modal.getOrCreateInstance(tgModalEl).hide(); toastOk(TL('تم حفظ أهداف التحضير', 'Prep targets saved')); load(); return; }
                var c = changes[i];
                post(U.target, c.n === null ? { stationId: c.id } : { stationId: c.id, minutes: c.n }).then(function (j) {
                    if (!j.ok) { toastErr(j.error || TL('تعذّر الحفظ', 'Could not save')); return; }
                    STATIONS.forEach(function (x) { if (x.id === c.id) x.targetMinutes = c.n; });
                    step(i + 1);
                }).catch(function () { toastErr(TL('تعذّر الاتصال', 'Connection failed')); });
            })(0);
        });
    }
    var tgBtn = document.getElementById('kdsTargets'); if (tgBtn) tgBtn.addEventListener('click', openTargets);
    var tgSave = document.getElementById('kdsTargetsSave'); if (tgSave) tgSave.addEventListener('click', saveTargets);

    var refreshBtn = document.getElementById('kdsRefresh'); if (refreshBtn) refreshBtn.addEventListener('click', load);
    // live clock + per-card timers tick (no re-fetch)
    var clockEl = document.getElementById('kdsClock');
    setInterval(function () {
        if (clockEl) { var d = new Date(); clockEl.textContent = ('0' + d.getHours()).slice(-2) + ':' + ('0' + d.getMinutes()).slice(-2) + ':' + ('0' + d.getSeconds()).slice(-2); }
        grid.querySelectorAll('.kt-timebox').forEach(function (box) {
            var s = box.getAttribute('data-since'); if (!s) return;
            var t = box.querySelector('.kt-time'); if (t) t.textContent = elapsedText(s);   // ticks every second (feels live)
            var tier = elapsedTier(s, parseInt(box.getAttribute('data-target'), 10) || 0);
            if (box.getAttribute('data-tier') !== tier) {
                if (tier === 'danger') { renderTabs(); render(); return; }   // just turned late: the badge, frame and tab count follow   // only touch colour classes on a real tier change → pulse keeps animating
                box.setAttribute('data-tier', tier);
                box.className = 'border border-' + tier + ' border-dashed rounded min-w-110px py-2 px-4 me-4 mb-3 kt-timebox';
                var p = box.querySelector('.kt-pulse'); if (p) p.className = 'pulse pulse-' + tier + ' me-3 kt-pulse';
                var ic = box.querySelector('.kt-ticon'); if (ic) ic.className = 'ki-outline ki-time fs-4 text-' + tier + ' kt-ticon';
                if (t) t.className = 'fs-5 fw-bold text-' + tier + ' kt-time';
            }
        });
    }, 1000);

    renderTabs();
    load();

    // RC-3c: real-time. Any POS event on this branch → re-fetch tickets instantly (authoritative).
    // The 5s poll stays as a FALLBACK: fast (2s) while the socket is down, slow (15s) while it's live.
    var live = false;
    function refetch() { load(); }
    if (window.signalR) {
        try {
            var conn = new signalR.HubConnectionBuilder().withUrl('/hubs/pos').withAutomaticReconnect().build();
            ['OrderSentToKitchen', 'LineKdsStatusChanged', 'OrderReady', 'OrderPaid', 'OrderServed', 'KdsTargetsChanged'].forEach(function (ev) { conn.on(ev, refetch); });
            conn.onreconnecting(function () { live = false; });
            conn.onreconnected(function () { live = true; load(); });
            conn.onclose(function () { live = false; });
            conn.start().then(function () { live = true; }).catch(function () { live = false; });
        } catch (e) { live = false; }
    }
    // adaptive fallback poll: 15s while the socket is live, 3s while it's down
    (function tick() { setTimeout(function () { load(); tick(); }, live ? 15000 : 3000); })();
})();
