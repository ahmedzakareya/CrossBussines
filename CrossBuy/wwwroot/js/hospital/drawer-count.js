// SQL-205 — adds up a counted drawer (Views/Hospital/_DrawerCount.cshtml): the value of each note and coin, the count and
// what goes to the treasury. It knows nothing of the amount expected, and the page never carries it.
window.hpDrawer = window.hpDrawer || (function () {
    function box(el) { return el && el.closest('[data-drawer]'); }
    function fmt(b, v) { var dp = +b.getAttribute('data-dp') || 0; return Number(v).toLocaleString('en-US', { minimumFractionDigits: dp, maximumFractionDigits: dp }); }
    function add(b) {
        if (!b) return 0;
        var total = 0;
        b.querySelectorAll('[data-denom]').forEach(function (i) {
            var v = (+i.value || 0) * (+i.getAttribute('data-denom')); total += v;
            i.closest('tr').querySelector('[data-value]').textContent = fmt(b, v);
        });
        total = Math.round(total * 10000) / 10000;
        b.querySelector('[data-counted]').textContent = fmt(b, total);
        b.querySelector('[data-treasury]').textContent = fmt(b, Math.max(0, total - (+b.querySelector('[data-f="leftInDrawer"]').value || 0)));
        return total;
    }
    document.addEventListener('input', function (e) { add(box(e.target)); });
    return {
        add: add,
        text: function (b) { return fmt(b, add(b)); },
        read: function (b) {
            var counts = {};
            b.querySelectorAll('[data-denom]').forEach(function (i) { if (+i.value !== 0) counts[i.getAttribute('data-denom')] = +i.value; });
            var to = b.querySelector('[data-f="handoverTo"]').value;
            return { counts: counts, leftInDrawer: +(b.querySelector('[data-f="leftInDrawer"]').value || 0), handoverTo: to ? +to : null };
        }
    };
})();
