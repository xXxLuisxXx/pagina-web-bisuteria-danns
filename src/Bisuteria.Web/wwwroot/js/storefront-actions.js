(function () {
    'use strict';
    var channel;
    try { if (window.BroadcastChannel) channel = new BroadcastChannel('bisuteria-cart-count'); } catch (_) { /* La sincronización local sigue disponible. */ }
    window.bisuteriaSetCartCount = function (count, broadcast) {
        if (!Number.isSafeInteger(count) || count < 0) return;
        document.querySelectorAll('[data-cart-count]').forEach(function (badge) { badge.textContent = count; });
        document.querySelectorAll('[data-cart-link]').forEach(function (link) { link.setAttribute('aria-label', 'Carrito, ' + count + ' artículo(s)'); });
        if (channel && broadcast === true) {
            try { channel.postMessage({ type: 'cart-changed' }); } catch (_) { /* La pestaña conserva su contador local. */ }
        }
    };
    if (channel) channel.onmessage = function (event) {
        // Los mensajes son señales; un contador recibido puede corresponder a una pestaña antigua.
        if (event.data?.type === 'cart-changed' || Number.isSafeInteger(event.data?.count))
            window.bisuteriaInvalidateCartCount();
    };
    var initialCount = Number(document.querySelector('[data-cart-count]')?.textContent);
    if (Number.isSafeInteger(initialCount)) window.bisuteriaSetCartCount(initialCount, false);
    var lastRefresh = 0;
    function refresh(force) {
        if (document.hidden || (!force && Date.now() - lastRefresh < 15000)) return;
        lastRefresh = Date.now();
        window.bisuteriaUpdateCartCount();
    }
    window.addEventListener('pageshow', function (event) { if (event.persisted) refresh(true); });
    window.addEventListener('focus', function () { refresh(false); });
    document.addEventListener('visibilitychange', function () { if (!document.hidden) refresh(true); });

    var stack = document.querySelector('.storefront-actions');
    if (!stack) return;
    var liftClasses = Array.from({ length: 8 }, function (_, i) { return 'storefront-actions--lift-' + (i + 1); });
    var scheduled;
    function reposition() {
        scheduled = null;
        stack.classList.remove.apply(stack.classList, liftClasses);
        var base = stack.getBoundingClientRect();
        var obstacles = Array.from(document.querySelectorAll('a[href],button,input:not([type=hidden]),select,textarea,.cookie-notice,.cart-price,.price-current,.cart-summary-amount,.checkout-line__price')).filter(function (element) {
            return !stack.contains(element) && !element.closest('.toast-container');
        }).map(function (element) {
            var box = element.getBoundingClientRect();
            var visible = getComputedStyle(element).visibility !== 'hidden' && box.width && box.height;
            return visible && box.bottom > 0 && box.top < innerHeight && box.right > base.left && box.left < base.right ? box : null;
        }).filter(Boolean);
        var best = 0;
        var lowest = Infinity;
        for (var step = 0; step <= 8; step++) {
            var top = base.top - step * 80;
            var bottom = base.bottom - step * 80;
            if (top < 90) break;
            var overlap = obstacles.reduce(function (score, box) {
                var area = Math.max(0, Math.min(bottom, box.bottom) - Math.max(top, box.top)) * Math.max(0, Math.min(base.right, box.right) - Math.max(base.left, box.left));
                return score + area;
            }, 0);
            if (overlap < lowest) { lowest = overlap; best = step; }
            if (!overlap) break;
        }
        if (best) stack.classList.add(liftClasses[best - 1]);
    }
    function schedule() { if (!scheduled) scheduled = setTimeout(reposition, 80); }
    window.addEventListener('scroll', schedule, { passive: true });
    window.addEventListener('resize', schedule);
    window.addEventListener('load', schedule);
    document.addEventListener('focusin', schedule);
    document.addEventListener('click', schedule);
    schedule();
})();
