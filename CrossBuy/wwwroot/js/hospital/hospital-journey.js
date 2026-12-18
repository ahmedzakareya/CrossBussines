/* HOSPITAL H272 — the patient's journey after a step.
 * The owner (2026-11-26): when a step is done, tell the user what comes next; if he may do it, let him go there or stay.
 * HospitalJourney.after(patientId, doneKey, { root, onStay }) asks the server where the patient stands and shows it:
 * the step just done, the next step (go now / stay here, or which department does it), and the steps after it. */
(function () {
	'use strict';
	var ICONS = {
		'check-in': ['user-tick', 3], 'consult': ['pulse', 2], 'lab-sample': ['test-tubes', 2], 'lab-receive': ['entrance-left', 2], 'lab-result': ['notepad-edit', 2], 'lab-verify': ['shield-tick', 2], 'preauth': ['shield-search', 2], 'preauth-wait': ['time', 2], 'results-review': ['document', 2], 'imaging': ['picture', 2],
		'dispense': ['capsule', 2], 'ward': ['home-2', 2], 'collect': ['wallet', 4], 'close-bill': ['bill', 6]
	};
	function esc(s) { return String(s == null ? '' : s).replace(/[&<>"']/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]; }); }
	function duo(name, n, css) { var h = '<i class="ki-duotone ki-' + name + ' ' + css + '">'; for (var k = 1; k <= n; k++) h += '<span class="path' + k + '"></span>'; return h + '</i>'; }
	function stepIcon(key, css) { var i = ICONS[key] || ['route', 4]; return duo(i[0], i[1], css); }
	function initials(name) { return String(name || '').trim().split(/\s+/).slice(0, 2).map(function (w) { return w.charAt(0); }).join('').toUpperCase(); }

	function render(d) {
		var t = d.text, steps = d.steps || [], next = steps[0], rtl = document.documentElement.dir === 'rtl';
		var p = d.patient;
		var head = '<div class="modal-header py-5"><div class="d-flex align-items-center gap-4">' +
			'<div class="symbol symbol-45px symbol-circle">' + (p.photo ? '<img src="' + esc(p.photo) + '" alt="" style="object-fit:cover" />' : '<span class="symbol-label fw-bold bg-light-primary text-primary">' + esc(initials(p.name)) + '</span>') + '</div>' +
			'<div class="d-flex flex-column"><span class="fs-8 fw-semibold text-gray-500">' + esc(t.title) + '</span>' +
			'<span class="fw-bold fs-4 text-gray-900" style="unicode-bidi:plaintext">' + esc(p.name) + '</span><span class="text-gray-500 fs-8">' + esc(p.mrn) + '</span></div></div>' +
			'<button type="button" class="btn btn-sm btn-icon btn-active-light-primary" data-bs-dismiss="modal" title="' + (document.documentElement.dir === 'rtl' ? 'إغلاق' : 'Close') + '" aria-label="' + (document.documentElement.dir === 'rtl' ? 'إغلاق' : 'Close') + '"><i class="ki-outline ki-exit-right cb-close fs-1"></i></button></div>';

		var body = '<div class="modal-body py-6">';
		if (d.done) body += '<div class="d-flex align-items-center gap-3 p-4 mb-6 rounded bg-light-primary">' + duo('check-circle', 2, 'fs-2x text-primary') +
			'<div class="d-flex flex-column"><span class="fs-8 fw-semibold text-gray-600">' + esc(t.stepDone) + '</span><span class="fw-bold fs-6 text-gray-900">' + esc(d.done) + '</span></div></div>';
		if (!next) {
			body += '<div class="d-flex flex-column align-items-center text-center py-6">' + duo('like-tag', 2, 'fs-5x text-primary mb-4') +
				'<div class="fw-bold fs-4 text-gray-800">' + esc(t.complete) + '</div></div>';
		} else {
			body += '<div class="fs-7 fw-bold text-gray-600 mb-3">' + esc(t.next) + '</div>' +
				'<div class="d-flex align-items-center gap-4 p-5 rounded border border-2 border-dashed ' + (next.allowed ? 'border-primary' : 'border-gray-300') + '" data-journey-next>' +
				'<div class="symbol symbol-55px flex-shrink-0"><span class="symbol-label ' + (next.allowed ? 'bg-primary' : 'bg-light') + '">' + stepIcon(next.key, 'fs-2x ' + (next.allowed ? 'text-white' : 'text-gray-500')) + '</span></div>' +
				'<div class="d-flex flex-column flex-grow-1"><span class="fw-bold fs-3 text-gray-900">' + esc(next.title) + '</span>' +
				'<span class="text-gray-600 fs-7 mt-1"><i class="ki-outline ki-geolocation fs-6 me-1"></i>' + esc(next.where) + '</span></div></div>';
			if (!next.allowed) body += '<div class="d-flex align-items-start gap-3 mt-4 p-4 rounded bg-light">' + duo('lock-2', 5, 'fs-2 text-gray-600') +
				'<span class="text-gray-700 fs-7">' + esc(t.notYours.replace('{0}', next.where)) + '</span></div>';
			if (steps.length > 1) {
				body += '<div class="fs-7 fw-bold text-gray-600 mt-7 mb-3">' + esc(t.then) + '</div><div class="d-flex flex-column gap-3">';
				steps.slice(1).forEach(function (s, i) {
					// H272au: a step open at the same time as the first (the laboratory and radiology side by side) says so,
					// and leads there when the user may take it
					var tag = s.now ? '<span class="badge badge-light-primary fs-8 fw-bold">' + esc(t.alsoNow) + '</span>' : '';
					var row = '<span class="badge badge-circle ' + (s.now ? 'badge-light-primary' : 'badge-light') + ' fs-8 fw-bold">' + (i + 2) + '</span>' +
						'<div class="symbol symbol-35px"><span class="symbol-label ' + (s.now ? 'bg-light-primary' : 'bg-light') + '">' + stepIcon(s.key, 'fs-3 ' + (s.now ? 'text-primary' : 'text-gray-600')) + '</span></div>' +
						'<span class="d-flex flex-column flex-grow-1"><span class="fw-semibold fs-6 text-gray-800">' + esc(s.title) + '</span>' + (tag ? '<span>' + tag + '</span>' : '') + '</span><span class="badge badge-light fs-8">' + esc(s.where) + '</span>';
					body += s.now && s.allowed && s.url
						? '<a class="d-flex align-items-center gap-3 rounded p-2 bg-hover-light-primary" href="' + esc(s.url) + '" data-journey-go>' + row + '<i class="ki-outline ki-arrow-' + (rtl ? 'left' : 'right') + ' fs-4 text-primary"></i></a>'
						: '<div class="d-flex align-items-center gap-3 p-2">' + row + '</div>';
				});
				body += '</div>';
			}
		}
		body += '</div>';

		var foot = '<div class="modal-footer flex-nowrap">';
		if (next && next.allowed) foot += '<button type="button" class="btn btn-light" data-journey-stay>' + esc(t.stay) + '</button>' +
			'<a class="btn btn-primary d-inline-flex align-items-center gap-2" data-journey-go href="' + esc(next.url) + '">' + esc(t.go) + '<i class="ki-outline ki-arrow-' + (rtl ? 'left' : 'right') + ' fs-3"></i></a>';
		else foot += '<button type="button" class="btn btn-primary" data-journey-stay>' + esc(t.stay) + '</button>';
		foot += '</div>';
		return '<div class="modal fade" tabindex="-1" data-journey-modal><div class="modal-dialog modal-dialog-centered mw-600px"><div class="modal-content">' + head + body + foot + '</div></div></div>';
	}

	function after(patientId, doneKey, opts) {
		opts = opts || {};
		var root = opts.root || '/Hospital';
		var stay = typeof opts.onStay === 'function' ? opts.onStay : function () { };
		var url = root + '/Journey/' + encodeURIComponent(patientId) + (doneKey ? '?done=' + encodeURIComponent(doneKey) : '');
		return fetch(url, { headers: { 'X-Requested-With': 'XMLHttpRequest' }, credentials: 'same-origin' })
			.then(function (r) { return r.ok ? r.json() : null; })
			.then(function (d) {
				if (!d || !d.ok || !window.bootstrap) { stay(); return null; }
				var old = document.querySelector('[data-journey-modal]'); if (old) old.remove();
				var wrap = document.createElement('div'); wrap.innerHTML = render(d);
				var el = wrap.firstChild; document.body.appendChild(el);
				var going = false;
				el.querySelectorAll('[data-journey-go]').forEach(function (go) { go.addEventListener('click', function () { going = true; }); });
				el.querySelector('[data-journey-stay]').addEventListener('click', function () { bootstrap.Modal.getInstance(el).hide(); });
				el.addEventListener('hidden.bs.modal', function () { el.remove(); refreshAll(); if (!going) stay(); });
				new bootstrap.Modal(el, { backdrop: 'static' }).show();
				return d;
			})
			.catch(function () { stay(); return null; });
	}

	/* H272 — the next step stays on the page. The owner: after "stay here" the window is gone, and nothing on the
	 * pharmacy page led on to the counter for this patient. Any element carrying data-journey-next="{patientId}" (and
	 * data-root, the module's base path) shows the patient's next step as a button: it goes there when the user may take
	 * it, otherwise it opens the patient's way, which names the department that does. Nothing shows once the journey is
	 * complete. Pages that swap their content in place get the button again (the observer below). */
	function chip(el) {
		var pid = el.getAttribute('data-journey-next'); if (!pid) return;
		el.setAttribute('data-journey-drawn', '1');
		var root = el.getAttribute('data-root') || '/Hospital';
		fetch(root + '/Journey/' + encodeURIComponent(pid), { headers: { 'X-Requested-With': 'XMLHttpRequest' }, credentials: 'same-origin' })
			.then(function (r) { return r.ok ? r.json() : null; })
			.then(function (d) {
				var next = d && d.ok && d.steps && d.steps[0];
				if (!next) { el.innerHTML = ''; el.classList.add('d-none'); return; }
				el.classList.remove('d-none');
				var here = next.url && (location.pathname + location.search) === next.url;
				var label = '<span class="opacity-75 fw-semibold">' + esc(d.text.next) + ':</span> <span class="fw-bold">' + esc(next.title) + '</span>';
				var icon = stepIcon(next.key, 'fs-3 ' + (next.allowed ? 'text-white' : 'text-primary'));
				var html = next.allowed && !here
					? '<a class="btn btn-sm btn-primary d-inline-flex align-items-center gap-2" href="' + esc(next.url) + '">' + icon + label + '<i class="ki-outline ki-arrow-' + (document.documentElement.dir === 'rtl' ? 'left' : 'right') + ' fs-4"></i></a>'
					: '<button type="button" class="btn btn-sm btn-light-primary d-inline-flex align-items-center gap-2" data-journey-open>' + icon + label +
					  '<span class="badge badge-light fs-8">' + esc(next.where) + '</span></button>';
				el.innerHTML = html;
				var open = el.querySelector('[data-journey-open]');
				if (open) open.addEventListener('click', function () { after(pid, null, { root: root }); });
			})
			.catch(function () { });
	}
	function refreshAll() { document.querySelectorAll('[data-journey-next]').forEach(chip); }
	function drawNew() { document.querySelectorAll('[data-journey-next]:not([data-journey-drawn])').forEach(chip); }
	if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', drawNew); else drawNew();
	if (window.MutationObserver) new MutationObserver(function () { drawNew(); }).observe(document.documentElement, { childList: true, subtree: true });

	window.HospitalJourney = { after: after, refresh: refreshAll };
})();
