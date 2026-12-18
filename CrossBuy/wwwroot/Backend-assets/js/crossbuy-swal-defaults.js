/* ============================================================
   CrossBuy: SweetAlert's button words in the page's language, in ONE place.
   Loaded right after plugins.bundle.js (which carries SweetAlert2) on every page that has it.
   A call that sets its own confirmButtonText / cancelButtonText / denyButtonText keeps them;
   only the missing ones are filled, so the Arabic page never shows SweetAlert's English «OK».
   Swal.mixin(...) instances get the same defaults under their own options.
   ============================================================ */
(function (w, d) {
    'use strict';
    var S = w.Swal;
    if (!S || S.__cbDefaults) return;
    var root = d.documentElement;
    var lang = ((root.getAttribute('lang') || (root.getAttribute('dir') === 'rtl' ? 'ar' : 'en')) + '').slice(0, 2).toLowerCase();
    var WORDS = {
        ar: { confirmButtonText: 'حسنًا', cancelButtonText: 'إلغاء', denyButtonText: 'لا' },
        fr: { confirmButtonText: 'OK', cancelButtonText: 'Annuler', denyButtonText: 'Non' },
        en: { confirmButtonText: 'OK', cancelButtonText: 'Cancel', denyButtonText: 'No' }
    };
    var D = WORDS[lang] || WORDS.en;

    function withDefaults(p) {
        var o = {};
        for (var k in D) o[k] = D[k];
        for (var j in p) if (Object.prototype.hasOwnProperty.call(p, j)) o[j] = p[j];
        return o;
    }
    // Swal.fire(title, html, icon) shorthand -> the options object SweetAlert builds from it
    function asOptions(args) {
        var a = args[0];
        if (args.length === 1 && a && typeof a === 'object' && !(a.nodeType)) return a;
        if (typeof a === 'string' || args.length > 1) return { title: args[0], html: args[1], icon: args[2] };
        return null;
    }

    var fire = S.fire;
    S.fire = function () {
        var self = (typeof this === 'function') ? this : S;
        // a mixin class already carries the defaults in its own options (see below): leave it alone
        if (self !== S) return fire.apply(self, arguments);
        var p = asOptions(arguments);
        return p ? fire.call(S, withDefaults(p)) : fire.apply(S, arguments);
    };
    var mixin = S.mixin;
    S.mixin = function (p) { return mixin.call(this, withDefaults(p || {})); };
    S.__cbDefaults = true;
})(window, document);
