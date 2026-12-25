// A refusal that belongs to a field is shown in red UNDER that field (owner rule: never a box above the form when a
// field owns the rule). show() marks the field(s) is-invalid, puts one invalid-feedback line under the last of them,
// scrolls to it and focuses it; editing any marked field clears the marks. Returns false when the form has no such
// field, so the caller falls back to its own box for a refusal no field owns.
//
// Toast-to-red programme (hospital, 2026-12-25) - the same helper, two more calls, never a second copy:
//   cbFieldError.refusal(root, res, opts)  a server refusal ({ ok:false, error, key, field }) in red under its field:
//        res.field (HospitalResult.FailAt), else opts.fields[res.key] (the screen's map from the untranslated key).
//        With no field found it goes under opts.at (the button that saved), else under root's [data-refusal-at], else
//        at the end of root - never a toast, never lost. Returns the element it was written under.
//   cbFieldError.error(root, name, message, opts)  the same for a message the screen writes; false when no such field.
// A field is found by name, data-f, data-x, data-y, data-field or data-reg-f (opts.find overrides); a select2 field
// gets the line under its visible box and a red border. opts.holder(el) may name the element the line is added to.
// The hospital layout loads this file on every hospital screen.
window.cbFieldError = window.cbFieldError || (function () {
    var ATTRS = ['name', 'data-f', 'data-x', 'data-y', 'data-field', 'data-reg-f'];
    function clear(form) {
        if (!form) return;
        form.querySelectorAll('.is-invalid').forEach(function (el) { el.classList.remove('is-invalid'); });
        form.querySelectorAll('[data-cb-field-error]').forEach(function (el) { el.remove(); });
        form.querySelectorAll('.select2-selection.border-danger').forEach(function (el) { el.classList.remove('border', 'border-danger'); });
    }
    function find(form, name, opts) {
        if (opts && opts.find) { var own = opts.find(form, name); if (own) return own; }
        var n = String(name).replace(/"/g, '');
        for (var i = 0; i < ATTRS.length; i++) { var el = form.querySelector('[' + ATTRS[i] + '="' + n + '"]'); if (el) return el; }
        return null;
    }
    function line(message) {
        var l = document.createElement('div');
        l.className = 'invalid-feedback d-block';
        l.setAttribute('data-cb-field-error', ''); l.setAttribute('role', 'alert');
        l.textContent = message || '';
        return l;
    }
    function select2Of(el) {
        var s = el.nextElementSibling;
        return s && s.classList && s.classList.contains('select2') ? s : null;
    }
    function mark(form, el) {
        if (!el.matches('input, select, textarea')) return;
        el.classList.add('is-invalid');
        var s2 = select2Of(el), box = s2 && s2.querySelector('.select2-selection');
        if (box) box.classList.add('border', 'border-danger');
        var clean = function () { clear(form); };
        el.addEventListener('input', clean, { once: true }); el.addEventListener('change', clean, { once: true });
        if (window.jQuery) jQuery(el).one('change', clean);
    }
    function show(form, names, message) {
        var fields = [].concat(names || []).map(function (n) { return find(form, n); }).filter(Boolean);
        if (!fields.length) return false;
        clear(form);
        var last = fields[fields.length - 1];
        fields.forEach(function (el) { mark(form, el); });
        (select2Of(last) || last).insertAdjacentElement('afterend', line(message));
        last.scrollIntoView({ block: 'center', behavior: 'smooth' });
        if (!select2Of(last)) last.focus({ preventScroll: true });
        return true;
    }
    // The first empty field that carries data-cb-need gets its own message; true when one was found.
    function firstEmpty(form) {
        var need = Array.prototype.find.call(form.querySelectorAll('[data-cb-need]'), function (el) { return !String(el.value || '').trim(); });
        return need ? show(form, need.getAttribute('name'), need.getAttribute('data-cb-need')) : false;
    }
    function error(form, name, message, opts) {
        var el = form && name ? find(form, name, opts) : null;
        if (!el) return false;
        var holder = opts && opts.holder ? opts.holder(el) : null;
        var l = line(message);
        if (holder) holder.appendChild(l); else (select2Of(el) || el).insertAdjacentElement('afterend', l);
        mark(form, el);
        (holder || el).scrollIntoView({ block: 'center', behavior: 'smooth' });
        return true;
    }
    function refusal(root, res, opts) {
        opts = opts || {}; res = res || {};
        var message = res.error || res.key || opts.failed || '';
        clear(root);
        var name = res.field || (opts.fields && res.key ? opts.fields[res.key] : null);
        if (name && error(root, name, message, opts)) return find(root, name, opts);
        var at = opts.at || (root && root.querySelector('[data-refusal-at]'));
        var l = line(message);
        if (at && at !== root) {
            // under the button's row when it sits in a flex row or a group, never beside it; under a select2 field's box, never
            // between its label and the box (the hidden <select> comes before the box); a field named as "at" is outlined in red too
            // a radio or checkbox of a named group: anchor at the LAST box of its group, so the line goes under all the options, never
            // after the first one (a box with no name is its own group); then a box inside its label (.form-check) steps up to the label
            var box = at;
            if (at.matches && at.matches('input[type=radio], input[type=checkbox]') && at.name) {
                var group = (root || document).querySelectorAll('input[name="' + (window.CSS && CSS.escape ? CSS.escape(at.name) : at.name) + '"]');
                if (group.length) box = group[group.length - 1];
            }
            var boxes = group && group.length ? Array.prototype.slice.call(group) : [at];   // a group is outlined whole, never only its first box
            var base = (box.closest && box.closest('.form-check')) || box;
            var after = select2Of(at) || (base.parentElement && /(^|\s)(d-flex|input-group|btn-group)(\s|$)/.test(base.parentElement.className || '') ? base.parentElement : base);
            after.insertAdjacentElement('afterend', l);
            if (boxes.length > 1) {
                // a group: a change to any box clears this group's outline and this group's own line, and nothing else, so another
                // field's refusal in the same form stays red; the listeners come off every box together
                var off = function () {
                    boxes.forEach(function (b) { b.classList.remove('is-invalid'); b.removeEventListener('input', off); b.removeEventListener('change', off); if (window.jQuery) jQuery(b).off('change', off); });
                    l.remove();
                };
                boxes.forEach(function (b) { b.classList.add('is-invalid'); b.addEventListener('input', off); b.addEventListener('change', off); if (window.jQuery) jQuery(b).on('change', off); });
            } else if (at.matches && at.matches('input, select, textarea')) mark(root || at.parentElement, at);
        } else if (root) root.appendChild(l);
        else return null;
        l.scrollIntoView({ block: 'center', behavior: 'smooth' });
        return at || root;
    }
    // sg69 - a form that posts to the server and carries data-cb-native: the browser's own check (required, min, max, step,
    // pattern, minlength, an email or a url) still stops the submit, but its grey bubble - written in the BROWSER's language -
    // never shows: the first field it stopped on gets one red line under it, in the PAGE's language (<html lang>), with the
    // field outlined, scrolled to and focused. The browser's own validationMessage is only the last fallback.
    var NATIVE_WORDS = {
        ar: { missing: 'هذا الحقل مطلوب.', missingFile: 'اختر ملفًا.', missingChoice: 'اختر قيمة.', missingCheck: 'حدّد هذا الخيار للمتابعة.',
              email: 'أدخل بريدًا إلكترونيًا صحيحًا.', url: 'أدخل رابطًا صحيحًا.', type: 'أدخل قيمة صحيحة.',
              bad: 'أدخل قيمة صحيحة.', under: 'يجب ألّا تقل القيمة عن {0}.', over: 'يجب ألّا تزيد القيمة على {0}.',
              whole: 'أدخل عددًا صحيحًا.', step: 'أدخل قيمة من مضاعفات {0}.',
              short: 'أدخل {0} أحرف على الأقل (المُدخَل الآن {1}).', long: 'أدخل {0} حرفًا على الأكثر (المُدخَل الآن {1}).',
              pattern: 'القيمة لا تطابق الصيغة المطلوبة.' },
        en: { missing: 'This field is required.', missingFile: 'Choose a file.', missingChoice: 'Choose a value.', missingCheck: 'Tick this box to continue.',
              email: 'Enter a valid email address.', url: 'Enter a valid web address.', type: 'Enter a valid value.',
              bad: 'Enter a valid value.', under: 'The value must be at least {0}.', over: 'The value must be at most {0}.',
              whole: 'Enter a whole number.', step: 'Enter a value in steps of {0}.',
              short: 'Enter at least {0} characters (now {1}).', long: 'Enter at most {0} characters (now {1}).',
              pattern: 'The value does not match the required format.' }
    };
    function nativeWords(el) {
        var w = NATIVE_WORDS[/^ar/i.test(document.documentElement.lang || '') ? 'ar' : 'en'], v = el.validity, t = (el.type || '').toLowerCase();
        var fill = function (s, a, b) { return s.replace('{0}', a).replace('{1}', b); };
        if (v.valueMissing) return t === 'file' ? w.missingFile : el.tagName === 'SELECT' || t === 'radio' ? w.missingChoice : t === 'checkbox' ? w.missingCheck : w.missing;
        if (v.badInput) return w.bad;
        if (v.typeMismatch) return t === 'email' ? w.email : t === 'url' ? w.url : w.type;
        if (v.rangeUnderflow) return fill(w.under, el.getAttribute('min'));
        if (v.rangeOverflow) return fill(w.over, el.getAttribute('max'));
        if (v.stepMismatch) { var st = el.getAttribute('step'); return !st || st === '1' ? w.whole : fill(w.step, st); }
        if (v.tooShort) return fill(w.short, el.minLength, String(el.value || '').length);
        if (v.tooLong) return fill(w.long, el.maxLength, String(el.value || '').length);
        if (v.patternMismatch) return el.title || w.pattern;
        return el.validationMessage || w.type;
    }
    var nativeLine = null;
    document.addEventListener('invalid', function (e) {
        var el = e.target, form = el && el.form;
        if (!form || !form.hasAttribute('data-cb-native')) return;
        e.preventDefault();                              // no grey bubble; the submit stays stopped by the browser
        if (form._cbNativeSaid) return;                  // one line per submit: the first field the browser stopped on
        form._cbNativeSaid = true; setTimeout(function () { form._cbNativeSaid = false; }, 0);
        if (nativeLine) { nativeLine.remove(); nativeLine = null; }
        refusal(form, { error: nativeWords(el) }, { at: el });
        // a field in a one-row form (the form itself is the flex row) gets its line just after the form: remember it, so
        // the next stop or an edit of the field takes it away (clear(form) only sees inside the form)
        var out = form.nextElementSibling;
        if (out && out.hasAttribute('data-cb-field-error')) {
            nativeLine = out;
            var gone = function () { if (nativeLine === out) nativeLine = null; out.remove(); };
            el.addEventListener('input', gone, { once: true }); el.addEventListener('change', gone, { once: true });
        }
        if (el.offsetParent !== null && !select2Of(el)) el.focus({ preventScroll: true });
    }, true);
    return { show: show, clear: clear, firstEmpty: firstEmpty, error: error, refusal: refusal };
})();
