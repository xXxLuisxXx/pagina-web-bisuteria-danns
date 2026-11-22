// Añadir desde tarjetas sin navegar y serializar escrituras del carrito entre pestañas compatibles.
(function () {
    'use strict';
    var queue = Promise.resolve();
    var notice;
    function notify(message, type) {
        if (notice) {
            var previous = bootstrap.Toast.getInstance(notice);
            if (previous) previous.dispose();
            notice.remove();
        }
        notice = window.bisuteriaToast(message, type);
    }
    document.addEventListener('submit', function (event) {
        var form = event.target.closest('form[data-cart-add]');
        if (!form || !window.fetch) return;
        event.preventDefault();
        if (form.dataset.pending === 'true') return;
        form.dataset.pending = 'true';
        form.setAttribute('aria-busy', 'true');
        var button = form.querySelector('button[type="submit"]');
        button.disabled = true;
        var data = new FormData(form);
        var add = async function () {
            try {
                var response = await fetch(form.action, {
                    method: 'POST', body: data, credentials: 'same-origin',
                    headers: { 'Accept': 'application/json' }
                });
                if (!(response.headers.get('Content-Type') || '').includes('application/json')) {
                    throw new Error(response.status === 429 ? 'Espera un momento antes de añadir otra pieza.'
                        : 'No pudimos confirmar la acción. Revisa tu carrito antes de intentarlo de nuevo.');
                }
                var result = await response.json();
                if (!response.ok || !result.success) throw new Error(result.message || 'No se pudo añadir el producto.');
                var badge = document.getElementById('cartCount');
                if (badge) {
                    badge.textContent = result.count;
                    badge.closest('a').setAttribute('aria-label', 'Carrito, ' + result.count + ' artículo(s)');
                }
                // Solo se cambia la clave al recibir confirmación: un reintento de red conserva la misma acción.
                form.elements.RequestId.value = crypto.randomUUID();
                notify(result.message, 'success');
            } catch (error) {
                notify(error instanceof TypeError ? 'Error de conexión. Revisa tu carrito antes de reintentar.'
                    : error.message || 'No se pudo añadir el producto.', 'error');
            } finally {
                delete form.dataset.pending;
                form.removeAttribute('aria-busy');
                button.disabled = false;
            }
        };
        queue = queue.then(function () {
            return navigator.locks ? navigator.locks.request('bisuteria-cart', add) : add();
        }).catch(function () {
            delete form.dataset.pending;
            form.removeAttribute('aria-busy');
            button.disabled = false;
        });
    });
})();
