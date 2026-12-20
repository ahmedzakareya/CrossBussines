/* GAPS §22 PHASE 1 - the online store's cart.
   The cart is kept in this browser as product links and quantities, nothing more: no price, no name. Every price and
   total the shopper sees comes from the server (/Store/CartLines), so a changed price or a product taken off sale
   shows up the next time the cart is drawn, and nothing typed here can change what an order costs. */
(function () {
    'use strict';
    var KEY = 'cb.store.cart.v1';
    var CHECKOUT_KEY = 'cb.store.checkout.v1';

    function read() {
        try {
            var a = JSON.parse(localStorage.getItem(KEY) || '[]');
            if (!Array.isArray(a)) { return []; }
            return a.filter(function (x) { return x && typeof x.slug === 'string' && x.slug && x.qty > 0; })
                    .map(function (x) { return { slug: x.slug, qty: Math.floor(x.qty) }; });
        } catch (e) { return []; }
    }
    function write(a) {
        try { localStorage.setItem(KEY, JSON.stringify(a)); } catch (e) { /* private mode: the cart lasts this page */ }
        badge();
    }
    function count() { return read().reduce(function (s, x) { return s + x.qty; }, 0); }
    function badge() {
        var n = count();
        document.querySelectorAll('[data-cart-count]').forEach(function (el) {
            el.textContent = n;
            el.classList.toggle('d-none', n === 0);
        });
    }
    function add(slug, qty) {
        var a = read(), hit = a.find(function (x) { return x.slug === slug; });
        if (hit) { hit.qty += qty; } else { a.push({ slug: slug, qty: qty }); }
        write(a);
    }
    function set(slug, qty) {
        var a = read();
        a.forEach(function (x) { if (x.slug === slug) { x.qty = qty; } });
        write(a.filter(function (x) { return x.qty > 0; }));
    }
    function remove(slug) { write(read().filter(function (x) { return x.slug !== slug; })); }
    function clear() {
        try { localStorage.removeItem(KEY); sessionStorage.removeItem(CHECKOUT_KEY); } catch (e) { }
        badge();
    }

    /* One key per checkout, kept for this tab: a double click or a resend of the same checkout places ONE order. */
    function checkoutKey() {
        var k = null;
        try { k = sessionStorage.getItem(CHECKOUT_KEY); } catch (e) { }
        if (!k) {
            var b = new Uint8Array(16);
            (window.crypto || window.msCrypto).getRandomValues(b);
            k = Array.prototype.map.call(b, function (x) { return ('0' + x.toString(16)).slice(-2); }).join('');
            try { sessionStorage.setItem(CHECKOUT_KEY, k); } catch (e) { }
        }
        return k;
    }

    /* Draws the priced cart into a [data-cart-lines] box. */
    function draw(box) {
        var url = box.getAttribute('data-cart-lines');
        var u = new URL(url, window.location.origin);
        u.searchParams.set('c', JSON.stringify(read()));
        if (box.hasAttribute('data-cart-summary')) { u.searchParams.set('summary', 'true'); }
        box.setAttribute('aria-busy', 'true');
        return fetch(u.pathname + u.search, { headers: { 'X-Requested-With': 'fetch' }, credentials: 'same-origin' })
            .then(function (r) { if (!r.ok) { throw new Error(r.status); } return r.text(); })
            .then(function (html) {
                box.innerHTML = html;
                box.removeAttribute('aria-busy');
                /* products no longer on sale leave the cart; the page says which ones */
                var gone = box.querySelector('[data-cart-gone]');
                var g = gone ? (gone.getAttribute('data-cart-gone') || '').split(',').filter(Boolean) : [];
                if (g.length) { write(read().filter(function (x) { return g.indexOf(x.slug) < 0; })); }
                var ok = box.querySelector('[data-cart-ok]');
                document.querySelectorAll('[data-needs-cart]').forEach(function (el) {
                    var good = !!ok && ok.getAttribute('data-cart-ok') === 'true';
                    el.toggleAttribute('disabled', !good);
                    el.classList.toggle('disabled', !good);
                });
            })
            .catch(function () {
                box.removeAttribute('aria-busy');
                var err = box.getAttribute('data-cart-error');
                if (err) { box.innerHTML = '<p class="cb-cart-error">' + err.replace(/</g, '&lt;') + '</p>'; }
            });
    }

    document.addEventListener('click', function (e) {
        var t = e.target.closest ? e.target : null;
        if (!t) { return; }
        var addBtn = t.closest('[data-store-add]');
        if (addBtn) {
            e.preventDefault();
            var input = document.getElementById(addBtn.getAttribute('data-qty-input') || '');
            var q = input ? parseInt(input.value, 10) : 1;
            if (!(q > 0)) { q = 1; }
            add(addBtn.getAttribute('data-store-add'), q);
            var note = document.getElementById(addBtn.getAttribute('data-added-note') || '');
            if (note) { note.classList.remove('d-none'); }
            return;
        }
        var step = t.closest('[data-qty-step]');
        if (step) {
            e.preventDefault();
            var target = document.getElementById(step.getAttribute('data-qty-target') || '');
            if (!target) { return; }
            var v = (parseInt(target.value, 10) || 1) + parseInt(step.getAttribute('data-qty-step'), 10);
            var max = parseInt(target.getAttribute('max') || '1000', 10);
            target.value = Math.max(1, Math.min(max, v));
            target.dispatchEvent(new Event('change', { bubbles: true }));
            return;
        }
        var rm = t.closest('[data-cart-remove]');
        if (rm) {
            e.preventDefault();
            remove(rm.getAttribute('data-cart-remove'));
            document.querySelectorAll('[data-cart-lines]').forEach(draw);
        }
    });

    document.addEventListener('change', function (e) {
        var el = e.target;
        if (!el || !el.hasAttribute || !el.hasAttribute('data-cart-qty')) { return; }
        var q = parseInt(el.value, 10);
        if (!(q > 0)) { q = 1; }
        set(el.getAttribute('data-cart-qty'), q);
        document.querySelectorAll('[data-cart-lines]').forEach(draw);
    });

    /* The checkout form carries the cart and its one-time key at the moment it is sent. */
    document.addEventListener('submit', function (e) {
        var f = e.target;
        if (!f || !f.hasAttribute || !f.hasAttribute('data-store-checkout')) { return; }
        f.querySelector('[name="cartJson"]').value = JSON.stringify(read());
        f.querySelector('[name="ClientKey"]').value = checkoutKey();
        var btn = f.querySelector('[type="submit"]');
        if (btn) { btn.setAttribute('disabled', 'disabled'); }
    }, true);

    window.cbStoreCart = { read: read, add: add, set: set, remove: remove, clear: clear, count: count };

    function start() {
        if (document.querySelector('[data-cart-placed]')) { clear(); }
        badge();
        document.querySelectorAll('[data-cart-lines]').forEach(draw);
    }
    if (document.readyState === 'loading') { document.addEventListener('DOMContentLoaded', start); } else { start(); }
})();
