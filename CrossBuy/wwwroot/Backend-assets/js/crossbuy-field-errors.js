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
    return { show: show, clear: clear, firstEmpty: firstEmpty, error: error, refusal: refusal };
})();
