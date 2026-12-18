/* =====================================================================================================
   HOSPITAL GAP-1 — the built-in medical image viewer (DICOM), on the imaging order and its report.
   The owner (2026-12-13, through the benchmark against Epic / Oracle Health): no external PACS for now, but the
   radiologist must read the study inside the order: zoom, window/level, measure, scroll a series.
   Reads with dicom-parser (MIT, vendored in wwwroot/lib/dicom-parser, no CDN) and draws on a canvas itself:
   uncompressed little/big endian (8/16/32-bit, signed or not, MONOCHROME1/2, RGB) and JPEG baseline frames.
   Another compressed transfer syntax says so plainly instead of drawing noise. Plain pictures (JPEG/PNG/WebP)
   open in the same viewer (zoom, pan, measure in pixels).
   Bytes come only through the order's guarded endpoint (Radiology/Images/{id}); nothing is cached outside memory.
   ===================================================================================================== */
(function () {
    'use strict';
    var W = {}, state = null, cache = {};

    var JPEG_BASELINE = { '1.2.840.10008.1.2.4.50': 1, '1.2.840.10008.1.2.4.51': 1 };
    var UNCOMPRESSED = { '1.2.840.10008.1.2': 1, '1.2.840.10008.1.2.1': 1, '1.2.840.10008.1.2.2': 1, '': 1 };

    function num(ds, tag, i, dflt) { var v = ds.floatString(tag, i || 0); return v === undefined || isNaN(v) ? dflt : v; }
    function str(ds, tag) { var v = ds.string(tag); return v ? v.trim() : ''; }

    // ---------------------------------------------------------------- loading
    function fetchBytes(url) {
        return fetch(url, { credentials: 'same-origin' }).then(function (r) { if (!r.ok) throw new Error('http ' + r.status); return r.arrayBuffer(); });
    }

    /// One file → { frames: [frame…], meta } where a frame is { w, h, gray: TypedArray | null, rgb: Uint8ClampedArray | null }.
    function load(item) {
        if (cache[item.id]) return cache[item.id];
        var p = fetchBytes(item.url).then(function (buf) { return item.isDicom ? readDicom(buf) : readPicture(buf, item.type); });
        cache[item.id] = p;
        p.catch(function () { delete cache[item.id]; });
        return p;
    }

    function readPicture(buf, type) {
        var blob = new Blob([buf], { type: type || 'image/jpeg' });
        return createImageBitmap(blob).then(function (bmp) {
            var c = document.createElement('canvas'); c.width = bmp.width; c.height = bmp.height;
            var g = c.getContext('2d'); g.drawImage(bmp, 0, 0);
            var d = g.getImageData(0, 0, bmp.width, bmp.height).data;
            return { meta: { picture: true, series: '', seriesDesc: '', instance: 0, rowSp: 0, colSp: 0, wc: 128, ww: 256, min: 0, max: 255, mono1: false, modality: '' },
                frames: [{ w: bmp.width, h: bmp.height, gray: null, rgb: d }] };
        });
    }

    function readDicom(buf) {
        var bytes = new Uint8Array(buf), ds;
        try { ds = dicomParser.parseDicom(bytes); } catch (e) { return Promise.reject({ why: W.unreadable }); }
        var ts = str(ds, 'x00020010'), el = ds.elements.x7fe00010;
        if (!el) return Promise.reject({ why: W.noPixels });
        var rows = ds.uint16('x00280010'), cols = ds.uint16('x00280011');
        var bits = ds.uint16('x00280100') || 16, signed = ds.uint16('x00280103') === 1, spp = ds.uint16('x00280002') || 1;
        var photo = str(ds, 'x00280004') || 'MONOCHROME2', planar = ds.uint16('x00280006') || 0;
        var frames = parseInt(str(ds, 'x00280008') || '1', 10) || 1;
        var sp = ds.string('x00280030') || ds.string('x00181164') || '';
        var spv = sp.split('\\').map(parseFloat);
        var meta = {
            picture: false, series: str(ds, 'x0020000e'), seriesDesc: str(ds, 'x0008103e'), modality: str(ds, 'x00080060'),
            instance: parseInt(str(ds, 'x00200013') || '0', 10) || 0, sliceLoc: num(ds, 'x00201041', 0, null),
            slope: num(ds, 'x00281053', 0, 1), intercept: num(ds, 'x00281052', 0, 0),
            wc: num(ds, 'x00281050', 0, null), ww: num(ds, 'x00281051', 0, null),
            rowSp: spv[0] > 0 ? spv[0] : 0, colSp: spv[1] > 0 ? spv[1] : (spv[0] > 0 ? spv[0] : 0),
            mono1: photo === 'MONOCHROME1', patient: str(ds, 'x00100010').replace(/\^/g, ' '), date: str(ds, 'x00080020'),
        };
        if (!rows || !cols) return Promise.reject({ why: W.noPixels });

        if (el.encapsulatedPixelData) {
            if (!JPEG_BASELINE[ts]) return Promise.reject({ why: W.compressed + ' (' + ts + ')' });
            var jobs = [];
            for (var f = 0; f < frames; f++) {
                var jpeg = frames === 1 ? dicomParser.readEncapsulatedPixelDataFromFragments(ds, el, 0, el.fragments.length)
                    : dicomParser.readEncapsulatedImageFrame(ds, el, f, el.basicOffsetTable && el.basicOffsetTable.length ? undefined : dicomParser.createJPEGBasicOffsetTable(ds, el));
                jobs.push(createImageBitmap(new Blob([jpeg], { type: 'image/jpeg' })).then(function (bmp) {
                    var c = document.createElement('canvas'); c.width = bmp.width; c.height = bmp.height;
                    var g = c.getContext('2d'); g.drawImage(bmp, 0, 0);
                    var d = g.getImageData(0, 0, bmp.width, bmp.height).data;
                    if (spp === 3) return { w: bmp.width, h: bmp.height, gray: null, rgb: d };
                    var gray = new Uint8Array(bmp.width * bmp.height);
                    for (var i = 0; i < gray.length; i++) gray[i] = d[i * 4];
                    return { w: bmp.width, h: bmp.height, gray: gray, rgb: null };
                }));
            }
            return Promise.all(jobs).then(function (fr) { meta.slope = 1; meta.intercept = 0; return finish(meta, fr); });
        }
        if (!UNCOMPRESSED[ts]) return Promise.reject({ why: W.compressed + ' (' + ts + ')' });

        var big = ts === '1.2.840.10008.1.2.2', bpp = bits / 8, frameBytes = rows * cols * spp * bpp, out = [];
        for (var k = 0; k < frames; k++) {
            var off = el.dataOffset + k * frameBytes;
            if (off + frameBytes > buf.byteLength) break;   // a short file keeps the frames it holds
            var slice = buf.slice(off, off + frameBytes);
            if (spp === 3) { out.push({ w: cols, h: rows, gray: null, rgb: rgbOf(new Uint8Array(slice), cols * rows, planar) }); continue; }
            out.push({ w: cols, h: rows, gray: grayOf(slice, bits, signed, big), rgb: null });
        }
        if (!out.length) return Promise.reject({ why: W.noPixels });
        return Promise.resolve(finish(meta, out));
    }

    function grayOf(slice, bits, signed, big) {
        if (bits === 8) return new Uint8Array(slice);
        if (big) {   // explicit VR big endian: read each word through a DataView
            var dv = new DataView(slice), n = slice.byteLength / (bits / 8), a = bits === 16 ? (signed ? new Int16Array(n) : new Uint16Array(n)) : (signed ? new Int32Array(n) : new Uint32Array(n));
            for (var i = 0; i < n; i++) a[i] = bits === 16 ? (signed ? dv.getInt16(i * 2) : dv.getUint16(i * 2)) : (signed ? dv.getInt32(i * 4) : dv.getUint32(i * 4));
            return a;
        }
        if (bits === 16) return signed ? new Int16Array(slice) : new Uint16Array(slice);
        return signed ? new Int32Array(slice) : new Uint32Array(slice);
    }

    function rgbOf(src, n, planar) {
        var d = new Uint8ClampedArray(n * 4);
        for (var i = 0; i < n; i++) {
            d[i * 4] = planar ? src[i] : src[i * 3];
            d[i * 4 + 1] = planar ? src[n + i] : src[i * 3 + 1];
            d[i * 4 + 2] = planar ? src[2 * n + i] : src[i * 3 + 2];
            d[i * 4 + 3] = 255;
        }
        return d;
    }

    /// The range of the stored values (after the rescale) and a window when the file has none.
    function finish(meta, frames) {
        var f = frames[0];
        if (f.gray) {
            var lo = Infinity, hi = -Infinity, g = f.gray, step = Math.max(1, Math.floor(g.length / 200000));
            for (var i = 0; i < g.length; i += step) { if (g[i] < lo) lo = g[i]; if (g[i] > hi) hi = g[i]; }
            meta.min = lo * meta.slope + meta.intercept; meta.max = hi * meta.slope + meta.intercept;
            if (meta.wc == null || meta.ww == null || meta.ww <= 0) { meta.wc = (meta.min + meta.max) / 2; meta.ww = Math.max(1, meta.max - meta.min); }
        } else { meta.min = 0; meta.max = 255; meta.wc = 128; meta.ww = 256; }
        return { meta: meta, frames: frames };
    }

    // ---------------------------------------------------------------- drawing
    /// The frame through the window into an offscreen canvas (one per drawn frame and window).
    function paint(frame, meta, wc, ww, invert) {
        var c = document.createElement('canvas'); c.width = frame.w; c.height = frame.h;
        var g = c.getContext('2d'), img = g.createImageData(frame.w, frame.h), d = img.data, n = frame.w * frame.h;
        if (frame.rgb) {
            d.set(frame.rgb);
            if (invert) for (var j = 0; j < n; j++) { d[j * 4] = 255 - d[j * 4]; d[j * 4 + 1] = 255 - d[j * 4 + 1]; d[j * 4 + 2] = 255 - d[j * 4 + 2]; }
        } else {
            var s = meta.slope, b = meta.intercept, lo = wc - 0.5 - (ww - 1) / 2, span = Math.max(1, ww - 1), flip = meta.mono1 !== !!invert, px = frame.gray;
            for (var i = 0; i < n; i++) {
                var v = ((px[i] * s + b) - lo) / span * 255;
                v = v < 0 ? 0 : v > 255 ? 255 : v;
                if (flip) v = 255 - v;
                var o = i * 4; d[o] = d[o + 1] = d[o + 2] = v; d[o + 3] = 255;
            }
        }
        g.putImageData(img, 0, 0);
        return c;
    }

    // ---------------------------------------------------------------- the viewer
    function iso(t) { return '\u2066' + t + '\u2069'; }   // a left-to-right island inside either direction
    function el(tag, cls, html) { var e = document.createElement(tag); if (cls) e.className = cls; if (html != null) e.innerHTML = html; return e; }

    function build(root) {
        root.innerHTML = '';
        var wrap = el('div', 'd-flex flex-column flex-lg-row h-100 gap-4');
        var side = el('div', 'hp-dcm-side d-flex flex-lg-column gap-3 overflow-auto flex-shrink-0');
        var main = el('div', 'd-flex flex-column flex-grow-1 min-w-0 h-100');
        var bar = el('div', 'd-flex flex-wrap align-items-center gap-2 mb-3');
        function tool(key, icon, label) { return '<button type="button" class="btn btn-sm btn-light-primary" data-dcm-tool="' + key + '"><i class="ki-outline ' + icon + ' fs-4"></i>' + label + '</button>'; }
        function act(key, icon, label) { return '<button type="button" class="btn btn-sm btn-light" data-dcm-act="' + key + '" title="' + label + '"><i class="ki-outline ' + icon + ' fs-4"></i>' + label + '</button>'; }
        bar.innerHTML = '<div class="btn-group" role="group">' + tool('wl', 'ki-category', W.wl) + tool('pan', 'ki-mouse-square', W.pan) + tool('zoom', 'ki-magnifier', W.zoom) + tool('measure', 'ki-design-2', W.measure) + '</div>'
            + act('invert', 'ki-switch', W.invert) + act('fit', 'ki-maximize', W.fit) + act('clear', 'ki-eraser', W.clear) + act('reset', 'ki-arrows-circle', W.reset)
            + '<select class="form-select form-select-sm form-select-solid w-175px flex-shrink-0 ms-lg-auto" data-dcm-preset></select>';
        var stage = el('div', 'hp-dcm-stage position-relative flex-grow-1 rounded overflow-hidden');
        stage.setAttribute('dir', 'ltr');
        stage.innerHTML = '<canvas data-dcm-canvas></canvas>'
            + '<div class="hp-dcm-ov tl" data-ov="tl"></div><div class="hp-dcm-ov tr" data-ov="tr"></div><div class="hp-dcm-ov bl" data-ov="bl"></div><div class="hp-dcm-ov br" data-ov="br"></div>'
            + '<div class="hp-dcm-msg d-none" data-dcm-msg></div>';
        var foot = el('div', 'd-flex align-items-center gap-3 mt-3');
        foot.setAttribute('dir', 'ltr');
        foot.innerHTML = '<button type="button" class="btn btn-sm btn-icon btn-light" data-dcm-act="prev" title="' + W.prev + '"><i class="ki-outline ki-left fs-3"></i></button>'
            + '<input type="range" class="form-range flex-grow-1" min="1" max="1" value="1" data-dcm-slider />'
            + '<button type="button" class="btn btn-sm btn-icon btn-light" data-dcm-act="next" title="' + W.next + '"><i class="ki-outline ki-right fs-3"></i></button>'
            + '<span class="fw-bold text-gray-700 fs-7 hp-num text-nowrap" data-dcm-pos></span>';
        main.appendChild(bar); main.appendChild(stage); main.appendChild(foot);
        wrap.appendChild(side); wrap.appendChild(main); root.appendChild(wrap);
        return { side: side, stage: stage, canvas: stage.querySelector('canvas'), slider: foot.querySelector('[data-dcm-slider]'), pos: foot.querySelector('[data-dcm-pos]'),
            msg: stage.querySelector('[data-dcm-msg]'), preset: bar.querySelector('[data-dcm-preset]'), bar: bar, foot: foot };
    }

    var PRESETS = [
        { k: '', l: function () { return W.presetFile; } },
        { k: 'lung', wc: -600, ww: 1500, l: function () { return W.presetLung; } },
        { k: 'medi', wc: 40, ww: 400, l: function () { return W.presetSoft; } },
        { k: 'bone', wc: 400, ww: 1800, l: function () { return W.presetBone; } },
        { k: 'brain', wc: 40, ww: 80, l: function () { return W.presetBrain; } },
    ];

    /// GAP-1b: a series' files, loaded when the series is first shown (a CT of 300 slices is not fetched until a
    /// radiologist opens it), then ordered by instance number and slice position. Each slice is one frame of one file.
    function loadSeries(s) {
        if (s.ready) return s.ready;
        s.ready = Promise.all(s.items.map(function (it) {
            return load(it).then(function (d) { return { item: it, data: d }; }, function (e) { return { item: it, error: (e && e.why) || W.unreadable }; });
        })).then(function (res) {
            s.files = res.filter(function (r) { return r.data; });
            s.failed = res.filter(function (r) { return r.error; });
            s.files.sort(function (a, b) { return (a.data.meta.instance - b.data.meta.instance) || ((a.data.meta.sliceLoc || 0) - (b.data.meta.sliceLoc || 0)) || (a.item.id - b.item.id); });
            s.slices = [];
            s.files.forEach(function (x) { x.data.frames.forEach(function (fr, i) { s.slices.push({ x: x, frame: fr, key: x.item.id + ':' + i }); }); });
            return s;
        });
        return s.ready;
    }

    /// The viewer's window, made once on the body (outside the page's swapped content), a theme fullscreen modal.
    function ensureModal() {
        var m = document.getElementById('hp_dicom');
        if (m) return m;
        m = el('div', 'modal fade hp-dcm-modal');
        m.id = 'hp_dicom'; m.tabIndex = -1; m.setAttribute('aria-hidden', 'true');
        m.innerHTML = '<div class="modal-dialog modal-fullscreen"><div class="modal-content">'
            + '<div class="modal-header py-4"><h3 class="modal-title fw-bold d-flex align-items-center gap-2"><i class="ki-outline ki-picture fs-2 text-primary"></i><span data-dcm-title></span></h3>'
            + '<div class="btn btn-icon btn-sm btn-active-light-primary ms-2" data-bs-dismiss="modal" title="' + (document.documentElement.dir === 'rtl' ? 'إغلاق' : 'Close') + '" aria-label="' + (document.documentElement.dir === 'rtl' ? 'إغلاق' : 'Close') + '"><i class="ki-outline ki-exit-right cb-close fs-1"></i></div></div>'
            + '<div class="modal-body py-4" data-dcm-root></div></div></div>';
        document.body.appendChild(m);
        return m;
    }

    /// opts.groups: the order's tiles, each { key, title, modality, items: [{ id, url, name, type, isDicom }] };
    /// opts.start: the key of the tile that was clicked.
    function open(opts) {
        W = opts.words || W;
        var modal = ensureModal();
        modal.querySelector('[data-dcm-title]').textContent = opts.title || W.title || '';
        var root = modal.querySelector('[data-dcm-root]');
        var ui = build(root);
        state = { ui: ui, series: [], s: 0, i: 0, tool: 'wl', zoom: 1, panX: 0, panY: 0, invert: false, wc: 0, ww: 1, marks: {}, painted: null, paintedKey: '', ticket: 0 };
        ui.preset.innerHTML = PRESETS.map(function (p) { return '<option value="' + p.k + '">' + p.l() + '</option>'; }).join('');
        setTool('wl');
        state.series = (opts.groups || []).filter(function (g) { return g.items && g.items.length; })
            .map(function (g) { return { key: g.key, desc: g.title, modality: g.modality, items: g.items, slices: null }; });
        renderSide();
        bootstrap.Modal.getOrCreateInstance(modal).show();
        var start = 0;
        state.series.forEach(function (s, si) { if (s.key === opts.start) start = si; });
        if (state.series.length) pick(start); else message(W.unreadable);
        wire(modal);
    }

    function message(t) { var m = state.ui.msg; m.textContent = t || ''; m.classList.toggle('d-none', !t); }

    /// The series list: every tile at once, each drawing its middle image as it arrives (one file per series).
    function renderSide() {
        var side = state.ui.side; side.innerHTML = '';
        state.series.forEach(function (s, si) {
            var b = el('button', 'btn btn-flex btn-light p-2 text-start d-flex flex-column align-items-stretch hp-dcm-thumb');
            b.type = 'button'; b.setAttribute('data-dcm-series', si);
            var c = document.createElement('canvas'); c.width = 120; c.height = 120; c.className = 'rounded bg-black w-100';
            b.appendChild(c);
            b.appendChild(el('span', 'fw-bold fs-8 text-gray-800 mt-2 text-truncate', '<bdi></bdi>')).firstChild.textContent = s.desc || '—';
            b.appendChild(el('span', 'text-muted fs-8 hp-num', [s.modality, s.items.length > 1 ? iso(s.items.length) + ' ' + W.images : ''].filter(Boolean).join(' · ')));
            b.appendChild(el('span', 'text-danger fs-8 fw-semibold d-none', '')).setAttribute('data-dcm-side-err', '');
            side.appendChild(b);
            load(s.items[Math.floor(s.items.length / 2)]).then(function (d) {
                var mid = d.frames[Math.floor(d.frames.length / 2)], m = d.meta, p = paint(mid, m, m.wc, m.ww, false), k = Math.min(120 / p.width, 120 / p.height), g = c.getContext('2d');
                g.fillStyle = '#000'; g.fillRect(0, 0, 120, 120);
                g.drawImage(p, (120 - p.width * k) / 2, (120 - p.height * k) / 2, p.width * k, p.height * k);
            }, function (e) { var x = b.querySelector('[data-dcm-side-err]'); x.textContent = (e && e.why) || W.unreadable; x.classList.remove('d-none'); });
        });
    }

    function cur() { var s = state.series[state.s]; return s && s.slices ? s.slices[state.i] : null; }

    /// Shows a series from its first image, loading its files the first time.
    function pick(si) {
        var s = state.series[si], ticket = ++state.ticket;
        state.s = si; state.i = 0;
        state.ui.side.querySelectorAll('[data-dcm-series]').forEach(function (b) { b.classList.toggle('hp-dcm-on', +b.getAttribute('data-dcm-series') === si); });
        if (!s.slices) {
            message(W.loading);
            state.ui.foot.classList.add('d-none');
            var g = state.ui.canvas.getContext('2d'); g.setTransform(1, 0, 0, 1, 0, 0); g.clearRect(0, 0, state.ui.canvas.width, state.ui.canvas.height);
            loadSeries(s).then(function () { if (ticket === state.ticket) pick(si); });
            return;
        }
        if (!s.slices.length) { message(s.failed && s.failed.length ? s.failed[0].error : W.unreadable); return; }
        var m = s.slices[0].x.data.meta;
        state.wc = m.wc; state.ww = m.ww; state.ui.preset.value = '';
        state.ui.preset.disabled = !!m.picture || m.modality !== 'CT';   // the presets are Hounsfield windows: CT only
        var n = s.slices.length;
        state.ui.slider.max = n; state.ui.slider.value = state.i + 1;
        state.ui.foot.classList.toggle('d-none', n < 2);
        message('');
        fit(); draw();
    }

    function fit() {
        var c = cur(); if (!c) return;
        var st = state.ui.stage, w = st.clientWidth || 800, h = st.clientHeight || 600;
        state.zoom = Math.min(w / c.frame.w, h / c.frame.h) * 0.95; state.panX = 0; state.panY = 0;
    }

    function size() {
        var cv = state.ui.canvas, st = state.ui.stage, r = window.devicePixelRatio || 1;
        var w = st.clientWidth, h = st.clientHeight;
        if (cv.width !== Math.round(w * r) || cv.height !== Math.round(h * r)) { cv.width = Math.round(w * r); cv.height = Math.round(h * r); cv.style.width = w + 'px'; cv.style.height = h + 'px'; }
        return { w: w, h: h, r: r };
    }

    /// image → screen and back
    function origin(c, z) { return { x: z.w / 2 + state.panX - c.frame.w * state.zoom / 2, y: z.h / 2 + state.panY - c.frame.h * state.zoom / 2 }; }
    function toImage(px, py) { var c = cur(), z = size(), o = origin(c, z); return { x: (px - o.x) / state.zoom, y: (py - o.y) / state.zoom }; }

    function draw() {
        var c = cur(); if (!c) return;
        var z = size(), g = state.ui.canvas.getContext('2d'), m = c.x.data.meta;
        var key = c.key + '|' + state.wc + '|' + state.ww + '|' + state.invert;
        if (state.paintedKey !== key) { state.painted = paint(c.frame, m, state.wc, state.ww, state.invert); state.paintedKey = key; }
        g.setTransform(z.r, 0, 0, z.r, 0, 0);
        g.fillStyle = '#000'; g.fillRect(0, 0, z.w, z.h);
        var o = origin(c, z);
        g.imageSmoothingEnabled = state.zoom < 2;
        g.drawImage(state.painted, o.x, o.y, c.frame.w * state.zoom, c.frame.h * state.zoom);
        // the measurements of this slice, then the one being drawn
        var marks = (state.marks[c.key] || []).concat(state.drawing ? [state.drawing] : []);
        marks.forEach(function (mk) {
            var a = { x: o.x + mk.a.x * state.zoom, y: o.y + mk.a.y * state.zoom }, b = { x: o.x + mk.b.x * state.zoom, y: o.y + mk.b.y * state.zoom };
            g.strokeStyle = '#4FC3F7'; g.lineWidth = 2; g.beginPath(); g.moveTo(a.x, a.y); g.lineTo(b.x, b.y); g.stroke();
            [a, b].forEach(function (p) { g.beginPath(); g.arc(p.x, p.y, 3, 0, Math.PI * 2); g.fillStyle = '#4FC3F7'; g.fill(); });
            var t = length(mk, m), tx = (a.x + b.x) / 2 + 8, ty = (a.y + b.y) / 2 - 8;
            g.font = '600 13px Inter, system-ui, sans-serif'; var tw = g.measureText(t).width;
            g.fillStyle = 'rgba(0,0,0,.65)'; g.fillRect(tx - 4, ty - 15, tw + 8, 20); g.fillStyle = '#fff'; g.fillText(t, tx, ty);
        });
        overlay(c, m);
    }

    function length(mk, m) {
        var dx = mk.b.x - mk.a.x, dy = mk.b.y - mk.a.y;
        if (m.colSp && m.rowSp) { var mm = Math.sqrt(Math.pow(dx * m.colSp, 2) + Math.pow(dy * m.rowSp, 2)); return (mm >= 100 ? (mm / 10).toFixed(1) + ' cm' : mm.toFixed(1) + ' mm'); }
        return Math.round(Math.sqrt(dx * dx + dy * dy)) + ' px';
    }

    function overlay(c, m) {
        var s = state.series[state.s], ov = state.ui.stage;
        function set(k, lines) { var d = ov.querySelector('[data-ov=' + k + ']'); d.innerHTML = ''; lines.filter(Boolean).forEach(function (l) { var x = el('div'); x.textContent = l; d.appendChild(x); }); }
        // a number beside an Arabic word is isolated left-to-right, or «15 / 30» reads «30 / 15»
        set('tl', [m.patient || '', s.desc, m.modality ? m.modality + (m.date ? ' · ' + m.date.replace(/(\d{4})(\d{2})(\d{2})/, '$1-$2-$3') : '') : '']);
        set('tr', [s.slices.length > 1 ? W.image + ' ' + iso((state.i + 1) + ' / ' + s.slices.length) : '', iso(c.frame.w + ' × ' + c.frame.h)]);
        set('bl', [m.picture ? '' : 'WW ' + Math.round(state.ww) + ' · WL ' + Math.round(state.wc), W.zoom + ' ' + iso(Math.round(state.zoom * 100) + '%')]);
        set('br', [m.colSp ? W.pixel + ' ' + iso(m.colSp.toFixed(3) + ' mm') : (m.picture ? '' : W.noSpacing)]);
        state.ui.pos.textContent = s.slices.length > 1 ? (state.i + 1) + ' / ' + s.slices.length : '';
    }

    function go(d) {
        var s = state.series[state.s]; if (!s || !s.slices) return;
        var i = Math.max(0, Math.min(s.slices.length - 1, state.i + d));
        if (i === state.i) return;
        state.i = i; state.ui.slider.value = i + 1; draw();
    }

    function setTool(t) {
        state.tool = t;
        state.ui.bar.querySelectorAll('[data-dcm-tool]').forEach(function (b) {
            var on = b.getAttribute('data-dcm-tool') === t;
            b.classList.toggle('btn-primary', on); b.classList.toggle('btn-light-primary', !on);
        });
        state.ui.stage.setAttribute('data-tool', t);
    }

    var wired = false;
    function wire(modal) {
        if (wired) return; wired = true;
        modal.addEventListener('click', function (e) {
            if (!state) return;
            var t = e.target.closest('[data-dcm-tool],[data-dcm-act],[data-dcm-series]'); if (!t) return;
            if (t.hasAttribute('data-dcm-series')) { pick(+t.getAttribute('data-dcm-series')); return; }
            if (t.hasAttribute('data-dcm-tool')) { setTool(t.getAttribute('data-dcm-tool')); return; }
            var a = t.getAttribute('data-dcm-act'), c = cur();
            if (a === 'prev') go(-1);
            else if (a === 'next') go(1);
            else if (a === 'invert') { state.invert = !state.invert; t.classList.toggle('active', state.invert); draw(); }
            else if (a === 'fit') { fit(); draw(); }
            else if (a === 'clear') { if (c) delete state.marks[c.key]; draw(); }
            else if (a === 'reset') { if (!c) return; var m = c.x.data.meta; state.wc = m.wc; state.ww = m.ww; state.invert = false; state.ui.preset.value = ''; fit(); draw(); }
        });
        modal.addEventListener('change', function (e) {
            if (!state) return;
            if (e.target.matches('[data-dcm-preset]')) {
                var p = PRESETS.filter(function (x) { return x.k === e.target.value; })[0], c = cur(); if (!c) return;
                var m = c.x.data.meta;
                if (p && p.k) { state.wc = p.wc; state.ww = p.ww; } else { state.wc = m.wc; state.ww = m.ww; }
                draw();
            }
        });
        modal.addEventListener('input', function (e) { if (state && e.target.matches('[data-dcm-slider]')) { state.i = +e.target.value - 1; draw(); } });
        modal.addEventListener('shown.bs.modal', function () { if (state && cur()) { fit(); draw(); } });
        window.addEventListener('resize', function () { if (state && modal.classList.contains('show') && cur()) draw(); });

        var drag = null;
        modal.addEventListener('pointerdown', function (e) {
            if (!state || !e.target.matches('[data-dcm-canvas]')) return;
            var c = cur(); if (!c) return;
            e.preventDefault(); e.target.setPointerCapture(e.pointerId);
            var r = e.target.getBoundingClientRect(), px = e.clientX - r.left, py = e.clientY - r.top;
            var tool = e.button === 1 ? 'pan' : e.button === 2 ? 'wl' : state.tool;
            drag = { tool: tool, x: e.clientX, y: e.clientY, wc: state.wc, ww: state.ww, panX: state.panX, panY: state.panY, zoom: state.zoom, px: px, py: py };
            if (tool === 'measure') { var p = toImage(px, py); state.drawing = { a: p, b: p }; }
        });
        modal.addEventListener('pointermove', function (e) {
            if (!drag || !state) return;
            var dx = e.clientX - drag.x, dy = e.clientY - drag.y, c = cur(); if (!c) return;
            var m = c.x.data.meta;
            if (drag.tool === 'wl' && !m.picture) {
                var k = Math.max(0.5, (m.max - m.min) / 600);
                state.ww = Math.max(1, drag.ww + dx * k); state.wc = drag.wc + dy * k;
                state.ui.preset.value = '';
            } else if (drag.tool === 'pan' || (drag.tool === 'wl' && m.picture)) { state.panX = drag.panX + dx; state.panY = drag.panY + dy; }
            else if (drag.tool === 'zoom') { state.zoom = Math.max(0.05, Math.min(40, drag.zoom * Math.pow(1.01, -dy))); }
            else if (drag.tool === 'measure') { var r = e.target.getBoundingClientRect ? state.ui.canvas.getBoundingClientRect() : null; if (r) state.drawing.b = toImage(e.clientX - r.left, e.clientY - r.top); }
            draw();
        });
        function up() {
            if (!drag || !state) return;
            if (drag.tool === 'measure' && state.drawing) {
                var c = cur(), d = state.drawing; state.drawing = null;
                if (c && Math.abs(d.a.x - d.b.x) + Math.abs(d.a.y - d.b.y) > 2) (state.marks[c.key] = state.marks[c.key] || []).push(d);
                draw();
            }
            drag = null;
        }
        modal.addEventListener('pointerup', up);
        modal.addEventListener('pointercancel', up);
        modal.addEventListener('contextmenu', function (e) { if (e.target.matches('[data-dcm-canvas]')) e.preventDefault(); });
        modal.addEventListener('wheel', function (e) {
            if (!state || !e.target.matches('[data-dcm-canvas]')) return;
            e.preventDefault();
            var s = state.series[state.s];
            if (!e.ctrlKey && s && s.slices && s.slices.length > 1) { go(e.deltaY > 0 ? 1 : -1); return; }
            // zoom about the pointer
            var r = state.ui.canvas.getBoundingClientRect(), px = e.clientX - r.left, py = e.clientY - r.top, before = toImage(px, py);
            state.zoom = Math.max(0.05, Math.min(40, state.zoom * (e.deltaY > 0 ? 0.9 : 1.1)));
            var after = toImage(px, py);
            state.panX += (after.x - before.x) * state.zoom; state.panY += (after.y - before.y) * state.zoom;
            draw();
        }, { passive: false });
        document.addEventListener('keydown', function (e) {
            if (!state || !modal.classList.contains('show')) return;
            if (e.key === 'ArrowDown' || e.key === 'PageDown') { go(1); e.preventDefault(); }
            else if (e.key === 'ArrowUp' || e.key === 'PageUp') { go(-1); e.preventDefault(); }
        });
    }

    /// A small preview of a file's middle frame on a canvas (the order's image grid).
    function thumb(canvas, item) {
        load(item).then(function (d) {
            var mid = d.frames[Math.floor(d.frames.length / 2)], m = d.meta, p = paint(mid, m, m.wc, m.ww, false);
            var w = canvas.width = canvas.clientWidth * (window.devicePixelRatio || 1) || 300, h = canvas.height = canvas.clientHeight * (window.devicePixelRatio || 1) || 150;
            var g = canvas.getContext('2d'), k = Math.max(w / p.width, h / p.height);
            g.fillStyle = '#000'; g.fillRect(0, 0, w, h);
            g.drawImage(p, (w - p.width * k) / 2, (h - p.height * k) / 2, p.width * k, p.height * k);
            canvas.setAttribute('data-ready', d.frames.length);
        }, function (e) { canvas.setAttribute('data-failed', (e && e.why) || 'unreadable'); });
    }

    window.CbDicomViewer = { open: open, thumb: thumb, words: function (w) { W = w; } };
})();
