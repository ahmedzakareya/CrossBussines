// p124f: the script of Views/Hospital/_FilePick.cshtml - the themed button opens the hidden file input, and the chosen
// file's name (or «No file chosen») is shown beside it. A screen that empties the input calls hpFilePick.clear(input).
// The partial includes this file once per picker; the guard keeps one set of listeners on the page.
(function () {
    if (window.hpFilePick) return;
    function sync(input) {
        var w = input && input.closest('[data-file-pick]'); if (!w) return;
        var n = w.querySelector('[data-file-pick-name]'), f = input.files && input.files[0];
        n.textContent = f ? f.name : n.getAttribute('data-none');
        n.classList.toggle('text-gray-800', !!f); n.classList.toggle('text-muted', !f);
    }
    document.addEventListener('click', function (e) {
        var b = e.target.closest && e.target.closest('[data-file-pick-btn]'); if (!b) return;
        var i = b.closest('[data-file-pick]').querySelector('input[type=file]'); if (i) i.click();
    });
    document.addEventListener('change', function (e) {
        if (e.target.matches && e.target.matches('[data-file-pick] input[type=file]')) sync(e.target);
    });
    window.hpFilePick = { clear: function (input) { if (!input) return; input.value = ''; sync(input); }, sync: sync };
})();
