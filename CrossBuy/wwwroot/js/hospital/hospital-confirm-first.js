/* HOSPITAL H272 — a save is confirmed before it is sent (the owner: "a confirmation before saving").
 * hospConfirmFirst({ selector: function (button) { return message | null } }) catches the click on a listed button
 * before the screen's own handler (capture phase), asks with the theme's confirmation, and lets the click through once
 * it is confirmed. A message of null lets the click through at once - the screen's own check then speaks (under its
 * field), so a confirmation never comes before a gap the screen would refuse anyway. */
(function () {
	'use strict';
	window.hospConfirmFirst = function (map) {
		document.addEventListener('click', function (e) {
			for (var sel in map) {
				if (!Object.prototype.hasOwnProperty.call(map, sel)) continue;
				var t = e.target.closest(sel); if (!t) continue;
				if (t.__cbConfirmed) { t.__cbConfirmed = false; return; }   // the confirmed click: the screen's handler runs
				var msg = map[sel](t);
				if (msg == null) return;
				e.preventDefault(); e.stopImmediatePropagation();
				var go = function (ok) { if (!ok) return; t.__cbConfirmed = true; t.click(); };
				if (window.cbConfirm) window.cbConfirm(msg, { kind: 'primary' }).then(go); else go(true);
				return;
			}
		}, true);
	};
})();
