// sg91 — the observation entry form (_ObsEntryModal.cshtml), shared by the ward (Nursing) and the emergency department
// (Emergency): it resets the form for a patient, reads the set the nurse entered, and words the saved score.
window.HospObsEntry = (function () {
    'use strict';
    function num(v) { return v === '' || v == null ? null : Number(v); }
    function bind(oEl) {
        if (oEl.__obsBound) return; oEl.__obsBound = true;
        // ACVPU: one button at a time; a second click on the chosen one clears it
        oEl.addEventListener('click', function (e) {
            var b = e.target.closest('[data-acvpu]'); if (!b) return;
            var v = oEl.dataset.acvpu === b.getAttribute('data-acvpu') ? '' : b.getAttribute('data-acvpu');
            oEl.dataset.acvpu = v;
            oEl.querySelectorAll('[data-acvpu]').forEach(function (x) { var on = x.getAttribute('data-acvpu') === v; x.classList.toggle('btn-primary', on); x.classList.toggle('btn-light', !on); });
        });
    }
    /// An empty form for one patient, on the scale the patient is scored on (NEWS2, PEWS or MEOWS).
    function reset(oEl, who, scale) {
        bind(oEl); scale = scale || 'NEWS2'; oEl.dataset.scale = scale; oEl.dataset.acvpu = '';
        oEl.querySelector('[data-pews-only]').classList.toggle('d-none', scale !== 'PEWS');
        oEl.querySelectorAll('[data-ews-note]').forEach(function (n) { n.classList.toggle('d-none', n.getAttribute('data-ews-note') !== scale); });
        oEl.querySelectorAll('[data-ob-err]').forEach(function (x) { x.remove(); });
        oEl.querySelector('[data-obs-who]').textContent = who;
        oEl.querySelectorAll('[data-ob]').forEach(function (i) { if (i.type === 'checkbox') i.checked = false; else i.value = ''; });
        oEl.querySelectorAll('[data-acvpu]').forEach(function (b) { b.classList.remove('btn-primary'); b.classList.add('btn-light'); });
    }
    /// The set as the server reads it (HospitalObservationInput), without its owner (admissionId, or the visit in the URL).
    function body(oEl) {
        var g = function (k) { return oEl.querySelector('[data-ob=' + k + ']'); };
        var b = { respRate: num(g('respRate').value), spO2: num(g('spO2').value), onOxygen: g('onOxygen').checked, spO2Scale2: g('spO2Scale2').checked,
            systolicBp: num(g('systolicBp').value), diastolicBp: num(g('diastolicBp').value), heartRate: num(g('heartRate').value), tempC: num(g('tempC').value),
            painScore: num(g('painScore').value), consciousness: oEl.dataset.acvpu || null, note: g('note').value.trim() || null };
        if (oEl.dataset.scale === 'PEWS') {
            b.capRefillSlow = g('capRefill').value === '' ? null : g('capRefill').value === '1';
            b.respEffort = g('respEffort').value || null; b.oxygenFlow = g('oxygenFlow').value || null;
            b.onOxygen = b.oxygenFlow === 'Low' || b.oxygenFlow === 'High';
        }
        return b;
    }
    /// The saved set's score in words (W: the page's localized phrases).
    function resultText(res, W) {
        return res.scale === 'MEOWS' && res.red != null ? W.meows.replace('{0}', res.red).replace('{1}', res.yellow).replace('{2}', W.mrisk[res.risk] || '')
            : res.news2 == null ? (W.incomplete2[res.scale] || W.incomplete)
            : (res.scale === 'PEWS' ? W.pews : W.score).replace('{0}', res.news2).replace('{1}', W.risk[res.risk] || '');
    }
    return { reset: reset, body: body, resultText: resultText };
})();
