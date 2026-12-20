// A refusal that belongs to a field is shown in red UNDER that field (owner rule: never a box above the form when a
// field owns the rule). show() marks the field(s) is-invalid, puts one invalid-feedback line under the last of them,
// scrolls to it and focuses it; editing any marked field clears the marks. Returns false when the form has no such
// field, so the caller falls back to its own box for a refusal no field owns.
window.cbFieldError = (function () {
    function clear(form) {
        form.querySelectorAll('.is-invalid').forEach(function (el) { el.classList.remove('is-invalid'); });
        form.querySelectorAll('[data-cb-field-error]').forEach(function (el) { el.remove(); });
    }
    function show(form, names, message) {
        var fields = [].concat(names || []).map(function (n) { return form.querySelector('[name="' + n + '"]'); }).filter(Boolean);
        if (!fields.length) return false;
        clear(form);
        var last = fields[fields.length - 1];
        fields.forEach(function (el) {
            el.classList.add('is-invalid');
            el.addEventListener('input', function () { clear(form); }, { once: true });
        });
        var line = document.createElement('div');
        line.className = 'invalid-feedback d-block';
        line.setAttribute('data-cb-field-error', '');
        line.textContent = message || '';
        last.insertAdjacentElement('afterend', line);
        last.scrollIntoView({ block: 'center', behavior: 'smooth' });
        last.focus({ preventScroll: true });
        return true;
    }
    // The first empty field that carries data-cb-need gets its own message; true when one was found.
    function firstEmpty(form) {
        var need = Array.prototype.find.call(form.querySelectorAll('[data-cb-need]'), function (el) { return !String(el.value || '').trim(); });
        return need ? show(form, need.getAttribute('name'), need.getAttribute('data-cb-need')) : false;
    }
    return { show: show, clear: clear, firstEmpty: firstEmpty };
})();
