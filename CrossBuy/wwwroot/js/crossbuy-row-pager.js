/* CrossBuy row pager: pages rows that are ALREADY in the page.
 *
 * Mark the list with data-cb-pager="<rows per page>":
 *   - on a <table>, its tbody rows are paged (a row holding a [colspan] cell is an empty-state
 *     message, not a record, and is left alone);
 *   - on any other element, its direct child elements are paged.
 * A list that fits on one page gets no pager at all.
 *
 * This is for screens whose lists the server has already bounded (a report section, a hub panel).
 * A list that can grow with the company belongs on the server pager (cbServerList) instead.
 * Labels follow <html lang>: Arabic for "ar", English otherwise.
 */
(function () {
    var ar = (document.documentElement.lang || "").toLowerCase().indexOf("ar") === 0;
    var L = ar
        ? { showing: "عرض", of: "من", prev: "السابق", next: "التالي", page: "صفحة" }
        : { showing: "Showing", of: "of", prev: "Previous", next: "Next", page: "Page" };

    function attach(host) {
        var size = parseInt(host.getAttribute("data-cb-pager"), 10) || 25;
        var rows;
        if (host.tagName === "TABLE") {
            var body = host.querySelector("tbody");
            if (!body) return;
            rows = [].slice.call(body.rows).filter(function (tr) { return !tr.querySelector("[colspan]"); });
        } else {
            rows = [].slice.call(host.children);
        }
        if (rows.length <= size) return;          // a list that fits needs no furniture

        var pages = Math.ceil(rows.length / size);
        var page = 1;

        // A table usually sits in .table-responsive; the bar goes after that wrapper so it
        // does not scroll sideways with the columns.
        var anchor = host.parentNode && host.parentNode.classList.contains("table-responsive") ? host.parentNode : host;
        var bar = document.createElement("div");
        bar.className = "d-flex flex-stack flex-wrap gap-3 pt-4 border-top border-gray-200";
        anchor.parentNode.insertBefore(bar, anchor.nextSibling);

        var count = document.createElement("div");
        count.className = "text-muted fs-8";
        var nav = document.createElement("nav");
        nav.setAttribute("aria-label", L.page);
        var list = document.createElement("ul");
        list.className = "pagination pagination-sm m-0";
        nav.appendChild(list);
        bar.appendChild(count); bar.appendChild(nav);

        function item(label, target, opts) {
            opts = opts || {};
            var li = document.createElement("li");
            li.className = "page-item" + (opts.active ? " active" : "") + (opts.disabled ? " disabled" : "");
            var btn = document.createElement("button");
            btn.type = "button";                   // a button, not a link: nothing navigates
            btn.className = "page-link";
            btn.textContent = label;
            if (opts.active) btn.setAttribute("aria-current", "page");
            if (opts.label) btn.setAttribute("aria-label", opts.label);
            if (opts.disabled) btn.disabled = true;
            else btn.addEventListener("click", function () { show(target); });
            li.appendChild(btn);
            return li;
        }

        function show(p) {
            page = Math.min(Math.max(1, p), pages);
            var from = (page - 1) * size, to = Math.min(from + size, rows.length);
            rows.forEach(function (r, i) { r.hidden = (i < from || i >= to); });

            // dir + isolate: "1 - 25 of 88" is a numeric run sitting in Arabic text.
            count.textContent = "";
            var span = document.createElement("span");
            span.setAttribute("dir", "ltr");
            span.style.unicodeBidi = "isolate";
            span.style.fontVariantNumeric = "tabular-nums";
            span.textContent = (from + 1) + " - " + to;
            count.appendChild(document.createTextNode(L.showing + " "));
            count.appendChild(span);
            count.appendChild(document.createTextNode(" " + L.of + " " + rows.length));

            // A WINDOW of five, not every page.
            list.textContent = "";
            list.appendChild(item("‹", page - 1, { disabled: page === 1, label: L.prev }));
            var first = Math.max(1, Math.min(page - 2, pages - 4));
            var last = Math.min(pages, first + 4);
            for (var i = first; i <= last; i++) list.appendChild(item(String(i), i, { active: i === page }));
            list.appendChild(item("›", page + 1, { disabled: page === pages, label: L.next }));
        }
        show(1);
    }

    function init() { document.querySelectorAll("[data-cb-pager]").forEach(attach); }
    if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", init); else init();
})();
