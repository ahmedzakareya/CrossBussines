/* =====================================================================================================
   DENTAL P2c — the built-in 3D viewer for intraoral surface scans (STL), on the imaging order and the tooth panel.
   The owner (2026-12-16 benchmark against Dentrix Ascend / CareStack / Curve): intraoral scans are kept with the
   patient and read inside the system, with no outside service and no library fetched from the internet.
   Written here on plain WebGL (no three.js): binary STL (80-byte header, a count, 50 bytes a triangle) and ASCII STL
   ("solid … facet normal … vertex … endsolid"). Drag turns the model, right-drag or Shift-drag moves it, the wheel
   zooms; Reset, three standard views and a wireframe switch. The size of the scan (its box, in the file's units -
   millimetres for every intraoral scanner) is written beside it.
   Bytes come only through the order's guarded endpoint (Radiology/Images/{id}); nothing is cached outside memory.
   ===================================================================================================== */
(function () {
    'use strict';
    var W = {}, state = null, cache = {};

    // ---------------------------------------------------------------- reading
    /// buf → { pos: Float32Array (x,y,z per vertex, 3 per triangle), count: triangles, min: [x,y,z], max: [x,y,z] }.
    function parse(buf) {
        var dv = new DataView(buf), n = buf.byteLength >= 84 ? dv.getUint32(80, true) : -1;
        var mesh = (n > 0 && buf.byteLength === 84 + n * 50) ? binary(dv, n) : ascii(new TextDecoder('ascii').decode(new Uint8Array(buf)));
        if (!mesh || mesh.count === 0) throw { why: W.unreadable };
        var p = mesh.pos, mn = [Infinity, Infinity, Infinity], mx = [-Infinity, -Infinity, -Infinity];
        for (var i = 0; i < p.length; i += 3) for (var k = 0; k < 3; k++) { var v = p[i + k]; if (v < mn[k]) mn[k] = v; if (v > mx[k]) mx[k] = v; }
        mesh.min = mn; mesh.max = mx;
        return mesh;
    }
    function binary(dv, n) {
        var pos = new Float32Array(n * 9), o = 84, j = 0;
        for (var t = 0; t < n; t++, o += 50) {
            for (var v = 0; v < 3; v++) for (var k = 0; k < 3; k++) pos[j++] = dv.getFloat32(o + 12 + v * 12 + k * 4, true);
        }
        return { pos: pos, count: n };
    }
    function ascii(text) {
        if (!/^\s*solid/.test(text)) return null;
        var re = /vertex\s+([-+0-9.eE]+)\s+([-+0-9.eE]+)\s+([-+0-9.eE]+)/g, m, out = [];
        while ((m = re.exec(text))) out.push(+m[1], +m[2], +m[3]);
        var whole = out.length - out.length % 9;
        return { pos: new Float32Array(out.slice(0, whole)), count: whole / 9 };
    }
    /// One normal per triangle, repeated on its three corners: the scan is drawn faceted, as the scanner measured it.
    function normals(pos) {
        var nr = new Float32Array(pos.length);
        for (var i = 0; i < pos.length; i += 9) {
            var ax = pos[i + 3] - pos[i], ay = pos[i + 4] - pos[i + 1], az = pos[i + 5] - pos[i + 2];
            var bx = pos[i + 6] - pos[i], by = pos[i + 7] - pos[i + 1], bz = pos[i + 8] - pos[i + 2];
            var x = ay * bz - az * by, y = az * bx - ax * bz, z = ax * by - ay * bx, l = Math.sqrt(x * x + y * y + z * z) || 1;
            for (var c = 0; c < 9; c += 3) { nr[i + c] = x / l; nr[i + c + 1] = y / l; nr[i + c + 2] = z / l; }
        }
        return nr;
    }
    /// The three edges of every triangle, as line pairs (the wireframe).
    function edges(pos) {
        var e = new Float32Array(pos.length * 2), j = 0;
        for (var i = 0; i < pos.length; i += 9) {
            var a = [0, 3, 3, 6, 6, 0];
            for (var s = 0; s < 6; s++) { var o = i + a[s]; e[j++] = pos[o]; e[j++] = pos[o + 1]; e[j++] = pos[o + 2]; }
        }
        return e;
    }
    function load(url) {
        if (cache[url]) return cache[url];
        var p = fetch(url, { credentials: 'same-origin' }).then(function (r) { if (!r.ok) throw { why: W.unreadable }; return r.arrayBuffer(); }).then(parse);
        cache[url] = p;
        p.catch(function () { delete cache[url]; });
        return p;
    }

    // ---------------------------------------------------------------- matrices (column-major, as WebGL reads them)
    function mul(a, b) {
        var r = new Float32Array(16);
        for (var c = 0; c < 4; c++) for (var rr = 0; rr < 4; rr++) {
            var s = 0; for (var k = 0; k < 4; k++) s += a[k * 4 + rr] * b[c * 4 + k]; r[c * 4 + rr] = s;
        }
        return r;
    }
    function ident() { var m = new Float32Array(16); m[0] = m[5] = m[10] = m[15] = 1; return m; }
    function rotX(a) { var m = ident(), c = Math.cos(a), s = Math.sin(a); m[5] = c; m[6] = s; m[9] = -s; m[10] = c; return m; }
    function rotY(a) { var m = ident(), c = Math.cos(a), s = Math.sin(a); m[0] = c; m[2] = -s; m[8] = s; m[10] = c; return m; }
    function move(x, y, z) { var m = ident(); m[12] = x; m[13] = y; m[14] = z; return m; }
    function scale(k) { var m = ident(); m[0] = m[5] = m[10] = k; return m; }
    function perspective(fov, aspect, near, far) {
        var f = 1 / Math.tan(fov / 2), m = new Float32Array(16);
        m[0] = f / aspect; m[5] = f; m[10] = (far + near) / (near - far); m[11] = -1; m[14] = 2 * far * near / (near - far);
        return m;
    }

    // ---------------------------------------------------------------- drawing
    var VS = 'attribute vec3 p; attribute vec3 n; uniform mat4 mv; uniform mat4 pr; varying vec3 vn;' +
        'void main(){ vn = mat3(mv) * n; gl_Position = pr * mv * vec4(p, 1.0); }';
    var FS = 'precision mediump float; varying vec3 vn; uniform vec3 col; uniform float lit;' +
        'void main(){ vec3 nn = normalize(vn); if (!gl_FrontFacing) nn = -nn;' +
        ' float d = max(dot(nn, normalize(vec3(0.35, 0.5, 1.0))), 0.0); float b = max(dot(nn, normalize(vec3(-0.6, -0.3, 0.6))), 0.0);' +
        ' vec3 c = col * (0.28 + 0.62 * d + 0.18 * b); gl_FragColor = vec4(mix(col, c, lit), 1.0); }';
    function program(gl) {
        function sh(type, src) { var s = gl.createShader(type); gl.shaderSource(s, src); gl.compileShader(s); return s; }
        var p = gl.createProgram();
        gl.attachShader(p, sh(gl.VERTEX_SHADER, VS)); gl.attachShader(p, sh(gl.FRAGMENT_SHADER, FS)); gl.linkProgram(p);
        if (!gl.getProgramParameter(p, gl.LINK_STATUS)) return null;
        return p;
    }
    function buffer(gl, data) { var b = gl.createBuffer(); gl.bindBuffer(gl.ARRAY_BUFFER, b); gl.bufferData(gl.ARRAY_BUFFER, data, gl.STATIC_DRAW); return b; }

    function upload(mesh) {
        var gl = state.gl;
        state.mesh = mesh;
        state.vPos = buffer(gl, mesh.pos); state.vNorm = buffer(gl, normals(mesh.pos));
        state.ePos = null;   // the wireframe is built the first time it is asked for
        var c = [0, 1, 2].map(function (k) { return (mesh.min[k] + mesh.max[k]) / 2; });
        var size = [0, 1, 2].map(function (k) { return mesh.max[k] - mesh.min[k]; });
        state.center = c; state.radius = Math.max(1e-6, Math.sqrt(size[0] * size[0] + size[1] * size[1] + size[2] * size[2]) / 2);
        state.ui.size.textContent = size.map(mm).join(' × ') + ' ' + (W.mm || 'mm');
        state.ui.count.textContent = iso(mesh.count) + ' ' + (W.triangles || 'triangles');
        view('reset');
    }
    function mm(v) { return (Math.round(v * 10) / 10).toLocaleString('en-US'); }
    function iso(n) { return Number(n).toLocaleString('en-US'); }

    function draw() {
        if (!state || !state.mesh) return;
        var gl = state.gl, cv = state.ui.canvas, r = window.devicePixelRatio || 1;
        var w = Math.max(1, Math.round(cv.clientWidth * r)), h = Math.max(1, Math.round(cv.clientHeight * r));
        if (cv.width !== w || cv.height !== h) { cv.width = w; cv.height = h; }
        gl.viewport(0, 0, w, h);
        gl.clearColor(0.118, 0.129, 0.161, 1); gl.clear(gl.COLOR_BUFFER_BIT | gl.DEPTH_BUFFER_BIT);
        gl.enable(gl.DEPTH_TEST);
        var k = 1 / state.radius;
        var model = mul(rotX(state.pitch), mul(rotY(state.yaw), mul(scale(k), move(-state.center[0], -state.center[1], -state.center[2]))));
        var mv = mul(move(state.panX, state.panY, -3 / state.zoom), model);
        var pr = perspective(0.7, w / h, 0.01, 100);
        gl.useProgram(state.prog);
        gl.uniformMatrix4fv(state.uMv, false, mv); gl.uniformMatrix4fv(state.uPr, false, pr);
        gl.bindBuffer(gl.ARRAY_BUFFER, state.vPos); gl.vertexAttribPointer(state.aP, 3, gl.FLOAT, false, 0, 0); gl.enableVertexAttribArray(state.aP);
        if (state.wire) {
            if (!state.ePos) state.ePos = buffer(gl, edges(state.mesh.pos));
            gl.disableVertexAttribArray(state.aN); gl.vertexAttrib3f(state.aN, 0, 0, 1);
            gl.bindBuffer(gl.ARRAY_BUFFER, state.ePos); gl.vertexAttribPointer(state.aP, 3, gl.FLOAT, false, 0, 0);
            gl.uniform3f(state.uCol, 0.62, 0.72, 0.9); gl.uniform1f(state.uLit, 0);
            gl.drawArrays(gl.LINES, 0, state.mesh.count * 6);
        } else {
            gl.bindBuffer(gl.ARRAY_BUFFER, state.vNorm); gl.vertexAttribPointer(state.aN, 3, gl.FLOAT, false, 0, 0); gl.enableVertexAttribArray(state.aN);
            gl.uniform3f(state.uCol, 0.86, 0.88, 0.92); gl.uniform1f(state.uLit, 1);
            gl.drawArrays(gl.TRIANGLES, 0, state.mesh.count * 3);
        }
    }
    function view(which) {
        state.panX = 0; state.panY = 0; state.zoom = 1;
        if (which === 'top') { state.yaw = 0; state.pitch = 0; }                       // occlusal: the scanner's own axis
        else if (which === 'front') { state.yaw = 0; state.pitch = -Math.PI / 2; }      // facial
        else if (which === 'side') { state.yaw = Math.PI / 2; state.pitch = -Math.PI / 2; }
        else { state.yaw = -0.5; state.pitch = -0.6; }
        draw();
    }

    // ---------------------------------------------------------------- the window
    function el(tag, cls, html) { var e = document.createElement(tag); if (cls) e.className = cls; if (html != null) e.innerHTML = html; return e; }
    function ensureModal() {
        var m = document.getElementById('hp_stl');
        if (m) return m;
        var rtl = document.documentElement.dir === 'rtl';
        m = el('div', 'modal fade');
        m.id = 'hp_stl'; m.tabIndex = -1; m.setAttribute('aria-hidden', 'true');
        m.innerHTML = '<div class="modal-dialog modal-fullscreen"><div class="modal-content">'
            + '<div class="modal-header py-4"><h3 class="modal-title fw-bold d-flex align-items-center gap-2"><i class="ki-outline ki-abstract-26 fs-2 text-primary"></i><span data-stl-title></span></h3>'
            + '<div class="btn btn-icon btn-sm btn-active-light-primary ms-2" data-bs-dismiss="modal" title="' + (rtl ? 'إغلاق' : 'Close') + '" aria-label="' + (rtl ? 'إغلاق' : 'Close') + '"><i class="ki-outline ki-exit-right cb-close fs-1"></i></div></div>'
            + '<div class="modal-body py-4 d-flex flex-column gap-3" data-stl-root></div></div></div>';
        document.body.appendChild(m);
        return m;
    }
    function build(root) {
        function act(key, icon, label) { return '<button type="button" class="btn btn-sm btn-light-primary" data-stl-act="' + key + '"><i class="ki-outline ' + icon + ' fs-4"></i>' + label + '</button>'; }
        root.innerHTML = '<div class="d-flex flex-wrap align-items-center gap-2">'
            + act('reset', 'ki-arrows-circle', W.reset || 'Reset') + act('top', 'ki-arrow-down', W.top || 'Occlusal')
            + act('front', 'ki-arrow-right', W.front || 'Facial') + act('side', 'ki-arrow-left', W.side || 'Side')
            + '<button type="button" class="btn btn-sm btn-light" data-stl-act="wire"><i class="ki-outline ki-element-11 fs-4"></i>' + (W.wire || 'Wireframe') + '</button>'
            + '<span class="ms-lg-auto d-flex flex-wrap gap-3 fs-7 fw-semibold text-gray-700"><span class="hp-num" dir="ltr" data-stl-size></span><span class="hp-num" dir="ltr" data-stl-count></span></span></div>'
            + '<div class="position-relative flex-grow-1 rounded overflow-hidden" style="min-height:320px;background:#1e2129">'
            + '<canvas class="w-100 h-100 d-block" style="touch-action:none;cursor:grab" data-stl-canvas></canvas>'
            + '<div class="position-absolute top-50 start-50 translate-middle text-white fs-6 fw-semibold text-center px-5" data-stl-msg></div></div>'
            + '<div class="text-muted fs-8">' + (W.hint || '') + '</div>';
        return { canvas: root.querySelector('[data-stl-canvas]'), msg: root.querySelector('[data-stl-msg]'), size: root.querySelector('[data-stl-size]'), count: root.querySelector('[data-stl-count]'), wire: root.querySelector('[data-stl-act="wire"]') };
    }
    function message(t) { state.ui.msg.textContent = t || ''; state.ui.msg.classList.toggle('d-none', !t); }

    /// opts: { url, title, words }.
    function open(opts) {
        W = opts.words || W;
        var modal = ensureModal();
        modal.querySelector('[data-stl-title]').textContent = opts.title || W.title || '';
        var ui = build(modal.querySelector('[data-stl-root]'));
        state = { ui: ui, mesh: null, yaw: 0, pitch: 0, zoom: 1, panX: 0, panY: 0, wire: false };
        var gl = ui.canvas.getContext('webgl', { antialias: true }) || ui.canvas.getContext('experimental-webgl');
        bootstrap.Modal.getOrCreateInstance(modal).show();
        if (!gl) { message(W.noWebgl); return; }
        state.gl = gl; state.prog = program(gl);
        if (!state.prog) { message(W.noWebgl); return; }
        state.aP = gl.getAttribLocation(state.prog, 'p'); state.aN = gl.getAttribLocation(state.prog, 'n');
        state.uMv = gl.getUniformLocation(state.prog, 'mv'); state.uPr = gl.getUniformLocation(state.prog, 'pr');
        state.uCol = gl.getUniformLocation(state.prog, 'col'); state.uLit = gl.getUniformLocation(state.prog, 'lit');
        message(W.loading);
        var mine = state;
        load(opts.url).then(function (mesh) { if (state !== mine) return; message(''); upload(mesh); },
            function (e) { if (state === mine) message((e && e.why) || W.unreadable); });
        wire(modal);
    }

    var wired = false;
    function wire(modal) {
        if (wired) return; wired = true;
        modal.addEventListener('shown.bs.modal', function () { draw(); });
        window.addEventListener('resize', function () { if (state && modal.classList.contains('show')) draw(); });
        modal.addEventListener('click', function (e) {
            var b = e.target.closest('[data-stl-act]'); if (!b || !state || !state.mesh) return;
            var a = b.getAttribute('data-stl-act');
            if (a === 'wire') { state.wire = !state.wire; b.classList.toggle('btn-light', !state.wire); b.classList.toggle('btn-primary', state.wire); draw(); }
            else view(a);
        });
        var drag = null;
        modal.addEventListener('pointerdown', function (e) {
            if (!state || !state.mesh || !e.target.matches('[data-stl-canvas]')) return;
            e.preventDefault(); e.target.setPointerCapture(e.pointerId); e.target.style.cursor = 'grabbing';
            drag = { pan: e.button === 2 || e.button === 1 || e.shiftKey, x: e.clientX, y: e.clientY, yaw: state.yaw, pitch: state.pitch, panX: state.panX, panY: state.panY };
        });
        modal.addEventListener('pointermove', function (e) {
            if (!drag || !state) return;
            var dx = e.clientX - drag.x, dy = e.clientY - drag.y, h = state.ui.canvas.clientHeight || 400;
            if (drag.pan) { state.panX = drag.panX + dx / h * 2.2 / state.zoom; state.panY = drag.panY - dy / h * 2.2 / state.zoom; }
            else { state.yaw = drag.yaw + dx * 0.01; state.pitch = Math.max(-Math.PI, Math.min(Math.PI, drag.pitch + dy * 0.01)); }
            draw();
        });
        function up(e) { if (drag && e && e.target && e.target.style) e.target.style.cursor = 'grab'; drag = null; }
        modal.addEventListener('pointerup', up);
        modal.addEventListener('pointercancel', up);
        modal.addEventListener('contextmenu', function (e) { if (e.target.matches('[data-stl-canvas]')) e.preventDefault(); });
        modal.addEventListener('wheel', function (e) {
            if (!state || !state.mesh || !e.target.matches('[data-stl-canvas]')) return;
            e.preventDefault();
            state.zoom = Math.max(0.2, Math.min(25, state.zoom * (e.deltaY > 0 ? 0.9 : 1.1)));
            draw();
        }, { passive: false });
        modal.addEventListener('hidden.bs.modal', function () {
            if (!state || !state.gl) { state = null; return; }
            [state.vPos, state.vNorm, state.ePos].forEach(function (b) { if (b) state.gl.deleteBuffer(b); });
            state = null;
        });
    }

    window.CbStlViewer = { open: open, parse: parse, words: function (w) { W = w; } };
})();
