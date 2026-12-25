/* ============================================================
   CrossBuy shared Tagify search field.
   Turns a plain <input> into a multi-tag search box (Metronic's
   bundled Tagify). Each tag = one search term; OR semantics on
   the server. Optional DB-backed autocomplete via suggestUrl.

   Usage:
     var s = cbTagify(inputEl, {
        suggestUrl: '/Inventory/ItemsSuggest', // optional
        placeholder: 'Search…',
        onChange: function(terms){ ... }        // terms = "a|b|c"
     });
     s.terms()  -> current value as "a|b|c"
     s.clear()  -> remove all tags (no onChange fired)
   ============================================================ */
(function (w) {
    function cbTagify(input, opts) {
        opts = opts || {};
        if (!input || typeof Tagify === 'undefined') {
            // graceful fallback: behave like a normal input
            return {
                terms: function () { return (input && input.value || '').trim(); },
                clear: function () { if (input) input.value = ''; }
            };
        }
        // placeholder MUST come from the input's HTML attribute (correctly encoded by Razor),
        // never from a JS string literal (Arabic in inline <script> gets HTML-entity-encoded).
        var placeholder = opts.placeholder || input.getAttribute('placeholder') || '';
        // the chip's remove button: a themed icon with a spoken label, never a cross (house rule: no cross symbol in the UI)
        var isAr = opts.isAr != null ? !!opts.isAr : (document.documentElement.dir === 'rtl' || /^ar/i.test(document.documentElement.lang || ''));
        var removeLabel = isAr ? 'إزالة' : 'Remove';

        var tagify = new Tagify(input, {
            placeholder: placeholder,
            delimiters: null,                 // we control add via Enter / suggestion click
            enforceWhitelist: false,          // free typing allowed too
            dropdown: { enabled: 1, maxItems: 10, closeOnSelect: true, highlightFirst: true, searchKeys: ['value', 'name'] },
            templates: {
                // Tagify 4.18's own tag template with the remove button's glyph swapped. Tagify removes a tag only when the
                // click lands on the button itself, so the icon inside takes no pointer events (.cb-tag-x i in crossbuy-brand.css).
                tag: function (tagData, ctx) {
                    var s = ctx.settings;
                    return '<tag title="' + (tagData.title || tagData.value) + '" contenteditable="false" spellcheck="false"' +
                        ' tabIndex="' + (s.a11y.focusableTags ? 0 : -1) + '" class="' + s.classNames.tag + ' ' + (tagData['class'] || '') + '" ' +
                        this.getAttributes(tagData) + '>' +
                        '<x class="' + s.classNames.tagX + ' cb-tag-x" role="button" title="' + removeLabel + '" aria-label="' + removeLabel + '">' +
                        '<i class="ki-outline ki-minus-circle" aria-hidden="true"></i></x>' +
                        '<div><span class="' + s.classNames.tagText + '">' + (tagData[s.tagTextProp] || tagData.value) + '</span></div>' +
                        '</tag>';
                },
                dropdownItem: function (item) {
                    return '<div ' + this.getAttributes(item) + ' class="tagify__dropdown__item" tabindex="0" role="option">' +
                        '<strong>' + (item.value || '') + '</strong>' +
                        (item.name ? '<span class="text-muted ms-2">' + item.name + '</span>' : '') +
                        '</div>';
                }
            }
        });

        function fire() { if (typeof opts.onChange === 'function') opts.onChange(terms()); }
        function terms() { return tagify.value.map(function (t) { return t.value; }).join('|'); }

        tagify.on('add', fire);
        tagify.on('remove', fire);

        // async autocomplete
        if (opts.suggestUrl) {
            var timer = null;
            tagify.on('input', function (e) {
                var val = e.detail.value;
                tagify.whitelist = null;
                clearTimeout(timer);
                timer = setTimeout(function () {
                    tagify.loading(true);
                    fetch(opts.suggestUrl + '?term=' + encodeURIComponent(val), { headers: { 'X-Requested-With': 'fetch' } })
                        .then(function (r) { return r.json(); })
                        .then(function (data) {
                            tagify.whitelist = Array.isArray(data) ? data : [];
                            tagify.loading(false).dropdown.show(val);
                        })
                        .catch(function () { tagify.loading(false); });
                }, 250);
            });
        }

        return {
            tagify: tagify,
            terms: terms,
            clear: function () { tagify.removeAllTags(); }
        };
    }
    w.cbTagify = cbTagify;

    /* ------------------------------------------------------------
       cbServerList — wires a standard server-side list page.
       Conventions (element IDs the shell must use):
         #f_q (Tagify search) · #f_size (page size) · #f_reset (reset)
         #rows (tbody) · #pager · #pageInfo · #resultCount
         #loadingRow · #emptyRow · #grandValue (optional)
         any filter <select> tagged class="cb-filter" auto-reloads
       opts: { url, suggestUrl?, isAr, addParams?(URLSearchParams), onReset?() }
       returns { reload, search }
    ------------------------------------------------------------ */
    function cbServerList(opts) {
        opts = opts || {};
        var isAr = !!opts.isAr;
        var body = document.getElementById('rows');
        var loading = document.getElementById('loadingRow'), empty = document.getElementById('emptyRow');
        // the genuine "no rows" markup, kept so an error can borrow the element and give it back
        var emptyHtml = empty ? empty.innerHTML : '';
        // Most screens keep #loadingRow/#emptyRow OUTSIDE tbody#rows; some (31 hospital lists) keep them INSIDE it, as
        // <tr>s. Writing the rows into #rows then wiped them out of the page: no spinner, no "nothing matches", no red
        // error - an empty or failed list showed a bare table. fill() puts back, first and in their order, only the
        // ones that were inside; for the screens that keep them outside it is exactly the old innerHTML write.
        var kept = [loading, empty].filter(function (x) { return x && body && x.parentNode === body; });
        function fill(html) {
            if (!body) return;
            body.innerHTML = html;
            for (var i = kept.length - 1; i >= 0; i--) body.insertBefore(kept[i], body.firstChild);
        }
        var lastHeaders = null;
        var pager = document.getElementById('pager'), pageInfo = document.getElementById('pageInfo');
        var resultCount = document.getElementById('resultCount'), grand = document.getElementById('grandValue');
        var size = document.getElementById('f_size');
        var page = 1, pages = 1, total = 0;
        var qel = document.getElementById('f_q');
        var search = qel ? cbTagify(qel, { suggestUrl: opts.suggestUrl, isAr: opts.isAr, onChange: function () { reload(); } })
                         : { terms: function () { return ''; }, clear: function () {} };

        function params() {
            var p = new URLSearchParams();
            var t = search.terms(); if (t) p.set('q', t);
            if (typeof opts.addParams === 'function') opts.addParams(p);
            p.set('page', page); p.set('pageSize', (size && size.value) || '25');
            // The rows come back as a SERVER-RENDERED partial, so this request decides their language.
            // Without the culture it is answered under the default culture and every row label returns
            // in English on an Arabic page - the translations exist, the request just never asked for them.
            var here = new URLSearchParams(window.location.search);
            ['culture', 'ui-culture'].forEach(function (k) { var v = here.get(k); if (v) p.set(k, v); });
            return p.toString();
        }
        function load() {
            if (loading) loading.classList.remove('d-none');
            if (empty) empty.classList.add('d-none');
            fill('');
            fetch(opts.url + '?' + params(), { headers: { 'X-Requested-With': 'fetch' }, cache: 'no-store' })
                .then(function (r) {
                    // an expired session answers 200 with the LOGIN PAGE, because fetch follows the
                    // redirect. Without this it is injected into the table as if it were rows.
                    if (r.redirected && /\/Account\/Login/i.test(r.url)) { var se = new Error('session'); se.cbKind = 'session'; throw se; }
                    // fetch only rejects on a network error, never on 4xx/5xx - so this must be explicit.
                    if (!r.ok) { var he = new Error('http'); he.cbKind = 'http'; he.cbStatus = r.status; throw he; }
                    total = parseInt(r.headers.get('X-Total') || '0');
                    page = parseInt(r.headers.get('X-Page') || '1');
                    pages = parseInt(r.headers.get('X-Pages') || '1');
                    lastHeaders = r.headers;
                    if (grand) { var gv = parseFloat(r.headers.get('X-GrandValue') || '0'); grand.textContent = gv.toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 }); }
                    return r.text();
                })
                .then(function (html) {
                    if (loading) loading.classList.add('d-none');
                    fill(html);
                    // Every row's actions menu arrives with this HTML. Metronic only auto-inits menus that
                    // existed at page load, so without this each injected dropdown is inert: the button is
                    // there, it looks right, and clicking it does nothing. Measured on Inventory/PurchaseOrders
                    // against Inventory/Categories, whose rows are server-rendered and whose menus work.
                    if (window.KTMenu && typeof KTMenu.createInstances === 'function') { try { KTMenu.createInstances(); } catch (e) { } }
                    if (empty) { empty.innerHTML = emptyHtml; empty.classList.toggle('d-none', total !== 0); }
                    if (resultCount) resultCount.textContent = isAr ? ('النتائج: ' + total.toLocaleString()) : (total.toLocaleString() + ' results');
                    renderPager();

                    // =============================================================================
                    // THE ADDRESS BAR FOLLOWS THE SEARCH, when a screen asks it to.
                    //
                    // Rows arrive by fetch, so searching never changed the URL. Open a result, press
                    // BACK, and the browser returns to the address as it was — with no term on it —
                    // so the page reloads empty and the search is simply gone. The rows were still
                    // being fetched correctly; what was lost was any record of what had been asked.
                    //
                    // replaceState, not pushState: every keystroke's search would otherwise become a
                    // history entry, and Back would walk backwards through a person's typing instead
                    // of leaving the page.
                    //
                    // OPT-IN. The other list screens are left exactly as they were; this is the same
                    // caution the ?q= seeding above was added with.
                    // =============================================================================
                    if (opts.syncUrl) {
                        try {
                            var u = new URL(window.location.href);
                            var terms = search.terms();
                            if (terms) u.searchParams.set('q', terms); else u.searchParams.delete('q');
                            history.replaceState(history.state, '', u.toString());
                        } catch (e) { /* a URL the browser will not let us rewrite is not worth failing over */ }
                    }

                    // A list may need to say something its rows cannot: how wide a search was, or
                    // that the answer hit a ceiling, or WHICH empty table this is. Called here, after
                    // the empty block has been restored from its original markup a few lines above —
                    // called any earlier and a screen's change to that block is wiped by the restore,
                    // silently, which is exactly what happened the first time this hook was added.
                    // Optional, additive and wrapped: a screen's extra line must never be able to
                    // stop its rows arriving.
                    if (typeof opts.onLoaded === 'function' && lastHeaders) {
                        try { opts.onLoaded(lastHeaders, { total: total, page: page, pages: pages }); } catch (e) { }
                    }
                })
                .catch(function (err) {
                    if (loading) loading.classList.add('d-none');
                    fill('');
                    var kind = err && err.cbKind;
                    var msg = kind === 'session'
                        ? (isAr ? 'انتهت الجلسة. حدّث الصفحة وسجّل الدخول من جديد.' : 'Your session expired. Refresh the page and sign in again.')
                        : kind === 'http'
                            ? (isAr ? ('تعذّر تحميل البيانات (خطأ ' + err.cbStatus + ').') : ('Could not load the data (error ' + err.cbStatus + ').'))
                            : (isAr ? 'تعذّر الوصول للخادم.' : 'Could not reach the server.');
                    if (empty) {
                        // NOT the "no matching entries" text: an error must never read as an empty table.
                        // an #emptyRow that is a <tr> takes the error in its own cell: a <div> straight in a <tr> is not a table
                        var errHtml = '<i class="ki-outline ki-information-5 fs-3x text-danger mb-4 d-block"></i>'
                            + '<div class="text-danger fw-semibold">' + msg + '</div>';
                        var cell = null;
                        if (empty.tagName === 'TR') { empty.innerHTML = emptyHtml; cell = empty.querySelector('td, th'); }
                        (cell || empty).innerHTML = errHtml;
                        empty.classList.remove('d-none');
                    }
                    if (resultCount) resultCount.textContent = isAr ? 'تعذّر التحميل' : 'could not load';
                });
        }
        function pageInfoText() {
            if (!pageInfo) return;
            if (total === 0) { pageInfo.textContent = ''; return; }
            var ps = parseInt((size && size.value) || '25'); var from = (page - 1) * ps + 1; var to = Math.min(page * ps, total);
            pageInfo.textContent = isAr ? (from + '–' + to + ' من ' + total.toLocaleString()) : (from + '–' + to + ' of ' + total.toLocaleString());
        }
        function btn(label, p, disabled, active) {
            var li = document.createElement('li'); li.className = 'page-item' + (disabled ? ' disabled' : '') + (active ? ' active' : '');
            var a = document.createElement('a'); a.className = 'page-link'; a.href = '#'; a.innerHTML = label;
            if (!disabled && !active) a.addEventListener('click', function (e) { e.preventDefault(); page = p; load(); window.scrollTo({ top: 0, behavior: 'smooth' }); });
            li.appendChild(a); return li;
        }
        function renderPager() {
            pageInfoText(); if (!pager) return; pager.innerHTML = '';
            if (pages <= 1) return;
            pager.appendChild(btn('<i class="ki-outline ki-' + (isAr ? 'right' : 'left') + '"></i>', page - 1, page <= 1, false));
            var start = Math.max(1, page - 2), end = Math.min(pages, start + 4); start = Math.max(1, end - 4);
            if (start > 1) { pager.appendChild(btn('1', 1, false, page === 1)); if (start > 2) pager.appendChild(btn('…', 0, true, false)); }
            for (var i = start; i <= end; i++) pager.appendChild(btn(String(i), i, false, i === page));
            if (end < pages) { if (end < pages - 1) pager.appendChild(btn('…', 0, true, false)); pager.appendChild(btn(String(pages), pages, false, page === pages)); }
            pager.appendChild(btn('<i class="ki-outline ki-' + (isAr ? 'left' : 'right') + '"></i>', page + 1, page >= pages, false));
        }
        function reload() { page = 1; load(); }
        function wireChange(el) { if (!el) return; if (window.jQuery && jQuery(el).data('select2')) jQuery(el).on('change', reload); else el.addEventListener('change', reload); }
        wireChange(size);
        Array.prototype.forEach.call(document.querySelectorAll('.cb-filter'), wireChange);
        // auto-inject an "Export Excel" button (uses the current filters/search) when an exportUrl is given
        if (opts.exportUrl) {
            var xbtn = document.createElement('button');
            xbtn.type = 'button'; xbtn.className = 'btn btn-sm btn-light-primary text-nowrap flex-shrink-0';
            xbtn.innerHTML = '<i class="ki-outline ki-file-down fs-4"></i>' + (isAr ? 'تصدير Excel' : 'Export Excel');
            xbtn.addEventListener('click', function () { window.location = opts.exportUrl + '?' + params(); });
            if (size && size.parentNode) {
                // wrap the export button + page-size select in a FRESH flex row so they always sit side by side
                // (a brand-new <div> can't be overridden by any .card-toolbar rule that breaks the row)
                var grp = document.createElement('div');
                grp.className = 'd-flex align-items-center gap-2';
                size.parentNode.insertBefore(grp, size);
                grp.appendChild(xbtn);
                grp.appendChild(size);
            } else if (pager && pager.parentNode) {
                pager.parentNode.insertBefore(xbtn, pager);
            }
        }
        // =========================================================================================
        // A LINK CAN POINT AT ONE ROW.
        //
        // The assistant answers with rows that link to the record behind them, and for anything
        // without a detail page that link is "this list, filtered to it". That only works if the
        // list reads the filter out of the address bar, which it did not: ?q= was being read by the
        // print menu and ignored by the list itself, so such a link would open the FULL list while
        // looking like it had worked. A link that silently does nothing is worse than no link.
        //
        // Seeded here, once, before the first load, and only when ?q= is actually present - so no
        // existing screen changes behaviour until something deliberately links to it.
        // =========================================================================================
        var seeded = false;
        try {
            var seedQ = new URLSearchParams(window.location.search).get('q');
            if (seedQ) {
                if (search.tagify) {
                    // addTags fires the change handler, which reloads - so the load below is skipped
                    // rather than firing a second identical request.
                    search.tagify.addTags(seedQ.split('|').filter(function (t) { return t; }));
                    seeded = true;
                } else if (qel) {
                    qel.value = seedQ;
                }
            }
        } catch (e) { seeded = false; }

        var reset = document.getElementById('f_reset');
        if (reset) reset.addEventListener('click', function () {
            search.clear();
            Array.prototype.forEach.call(document.querySelectorAll('.cb-filter'), function (el) { el.value = ''; if (window.jQuery && jQuery(el).data('select2')) jQuery(el).val('').trigger('change.select2'); });
            if (typeof opts.onReset === 'function') opts.onReset();
            reload();
        });
        // Something on this page saved a row without leaving it (the assistant panel does): show it.
        // Page 1 because every list here is newest-first, so that is where the new row lands.
        document.addEventListener('cb:data-changed', function () { reload(); });
        if (!seeded) load();
        return { reload: reload, search: search };
    }
    w.cbServerList = cbServerList;

    /* ------------------------------------------------------------
       cbItemSelect — turn a line-item <select> into a server-side
       (select2-ajax) item picker so forms never preload the whole
       catalog. On pick it stamps data-price/data-base/data-name onto
       the chosen <option>, so each form's EXISTING change handler
       (which reads those attributes) keeps working unchanged.
    ------------------------------------------------------------ */
    function cbItemSelect(sel, url, opts) {
        if (!sel || !window.jQuery || !jQuery.fn || typeof jQuery.fn.select2 === 'undefined') return;
        opts = opts || {};
        var rtl = document.documentElement.getAttribute('dir') === 'rtl';
        var $sel = jQuery(sel);
        sel._cbPickUrl = url;   // cbItemSelectSet asks it for a name it was not given
        $sel.select2({
            placeholder: opts.placeholder || (rtl ? 'ابحث عن صنف…' : 'Search item…'),
            allowClear: true,
            minimumInputLength: 1,
            dropdownParent: opts.dropdownParent || undefined,
            ajax: {
                url: url, dataType: 'json', delay: 250,
                data: function (p) { return { term: p.term }; },
                processResults: function (d) { return { results: d.results }; }
            }
        });
        $sel.on('select2:select', function (e) {
            var d = e.params.data, opt = sel.querySelector('option[value="' + d.id + '"]');
            if (opt) {
                opt.setAttribute('data-price', d.price != null ? d.price : 0);
                opt.setAttribute('data-cost', d.cost != null ? d.cost : 0);
                opt.setAttribute('data-base', d.baseUom != null ? d.baseUom : '');
                opt.setAttribute('data-name', d.name || '');
                opt.setAttribute('data-nameen', d.nameEn || '');
            }
            // a line grid with a barcode column (_QuickAdd): show the picked item's barcode in its row
            var bc = sel.closest && sel.closest('tr') && sel.closest('tr').querySelector('.cb-bc');
            if (bc) bc.value = d.barcode || '';
        });
        $sel.on('select2:clear', function () {
            var bc = sel.closest && sel.closest('tr') && sel.closest('tr').querySelector('.cb-bc');
            if (bc) bc.value = '';
        });
        // A PICK MUST REACH THE SCREEN'S OWN LISTENER (measured 2026-12-10 on a new sales invoice: picking
        // an item filled no description, no price, no warehouse). select2 announces a pick only through
        // jQuery's trigger, which never reaches a plain addEventListener('change') - and the document
        // screens listen exactly that way, delegated on #rows. Re-dispatch it as a real DOM event, guarded
        // against its own echo: the same relay the layouts' select2 enhancer gives every other dropdown.
        // One tick later, not at once: select2 fires 'change' BEFORE 'select2:select', and it is the
        // select2:select handler above that stamps the option with the item's name and price - relayed
        // at once, the screen read an option with no data-name and left the description empty.
        $sel.on('change.relay', function () {
            if (sel.__relaying) return;
            setTimeout(function () {
                sel.__relaying = true;
                try { sel.dispatchEvent(new Event('change', { bubbles: true })); } finally { sel.__relaying = false; }
            }, 0);
        });
        return $sel;
    }
    // programmatically pick an item (barcode scan): inject a stamped option + fire change
    function cbItemSelectSet(sel, item) {
        if (!sel || !window.jQuery) return;
        var label = (item.code ? item.code + ' — ' : '') + (item.name || ('#' + item.id));
        var opt = new Option(label, item.id, true, true);
        opt.setAttribute('data-price', item.price != null ? item.price : 0);
        opt.setAttribute('data-cost', item.cost != null ? item.cost : 0);
        opt.setAttribute('data-base', item.baseUom != null ? item.baseUom : '');
        opt.setAttribute('data-name', item.name || '');
        opt.setAttribute('data-nameen', item.nameEn || '');
        jQuery(sel).append(opt).trigger('change');
        // a pre-filled line (from an order whose line has no description) may carry only the id: show '#8186' for
        // a moment, then the item's own code and name from the same search endpoint
        if (!item.name && !item.code && item.id && sel._cbPickUrl && window.fetch) {
            fetch(sel._cbPickUrl + (sel._cbPickUrl.indexOf('?') < 0 ? '?' : '&') + 'id=' + encodeURIComponent(item.id), { headers: { 'X-Requested-With': 'XMLHttpRequest' } })
                .then(function (r) { return r.json(); }).then(function (d) {
                    var hit = d && d.results && d.results[0]; if (!hit || String(sel.value) !== String(item.id)) return;
                    var rtl = document.documentElement.getAttribute('dir') === 'rtl';
                    // select2 caches an option's data under its data-select2-id, so swap in a fresh option carrying
                    // the same stamps EXCEPT that id - copying it would point the fresh option back at the stale cache
                    var fresh = new Option((hit.code ? hit.code + ' — ' : '') + ((!rtl && hit.nameEn) ? hit.nameEn : (hit.name || '')), item.id, true, true);
                    for (var k = 0; k < opt.attributes.length; k++) { var at = opt.attributes[k]; if (at.name.indexOf('data-') === 0 && at.name !== 'data-select2-id') fresh.setAttribute(at.name, at.value); }
                    fresh.setAttribute('data-name', hit.name || ''); fresh.setAttribute('data-nameen', hit.nameEn || '');
                    sel.replaceChild(fresh, opt); opt = fresh;
                    jQuery(sel).trigger('change.select2');   // repaint the box only - no change event, the line's values stay
                }).catch(function () { });
        }
    }
    w.cbItemSelect = cbItemSelect;
    w.cbItemSelectSet = cbItemSelectSet;
})(window);
