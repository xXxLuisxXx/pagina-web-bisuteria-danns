// Sincroniza solo la bandeja de la sesión activa; no guarda información de pedidos en el navegador.
(function () {
    'use strict';
    var root = document.querySelector('[data-notifications-root]');
    if (!root || !window.fetch) return;
    var toggle = root.querySelector('#customerNotificationsToggle');
    var list = root.querySelector('[data-notification-recent-list]');
    var menuStatus = root.querySelector('[data-notification-menu-status]');
    var menu = root.querySelector('#customerNotificationsMenu');
    var navbar = root.closest('.main-navbar');
    var reading = false;
    var queuedRecent = false;
    var lastRead = Date.now();
    var revision = 0;
    var writes = Promise.resolve();
    var pendingWrites = 0;
    var knownUnreadCount = Math.max(0, Number.parseInt(root.dataset.unreadCount || '0', 10) || 0);

    function setStatus(element, message, error) {
        if (!element) return;
        element.textContent = message;
        element.classList.toggle('is-error', !!error);
    }
    function updateCount(value) {
        var count = Number.isInteger(value) && value >= 0 ? value : 0;
        knownUnreadCount = count;
        root.dataset.unreadCount = count;
        document.querySelectorAll('[data-notification-count]').forEach(function (badge) {
            badge.textContent = count > 99 ? '99+' : String(count);
            badge.hidden = count === 0;
        });
        toggle.setAttribute('aria-label', 'Notificaciones, ' + count + ' sin leer');
        document.querySelectorAll('[data-notification-unread-total]').forEach(function (element) { element.textContent = count; });
        document.querySelectorAll('[data-notification-read-all] button[type="submit"]').forEach(function (button) {
            if (!button.closest('form').dataset.pending) button.disabled = count === 0;
        });
    }
    async function readJson(response) {
        if (!(response.headers.get('Content-Type') || '').includes('application/json')) {
            throw new Error('No pudimos actualizar la bandeja. Abre Mis notificaciones para continuar.');
        }
        var data = await response.json();
        if (!response.ok) throw new Error(data.message || 'No se pudo completar la solicitud. Reintenta en un momento.');
        return data;
    }
    function renderRecent(items) {
        var focused = list.contains(document.activeElement) ? document.activeElement.closest('[data-notification-id]') : null;
        var focusedId = focused ? focused.dataset.notificationId : null;
        var nextFocus = null;
        list.replaceChildren();
        if (!items.length) {
            setStatus(menuStatus, 'Todavía no tienes notificaciones. Las novedades de tus pedidos aparecerán aquí.', false);
            if (focusedId) toggle.focus({ preventScroll: true });
            return;
        }
        setStatus(menuStatus, '', false);
        items.forEach(function (item) {
            var link = document.createElement('a');
            link.className = 'dropdown-item notification-menu-link ' + (item.isRead ? 'is-read' : 'is-unread');
            link.dataset.notificationItem = '';
            link.dataset.notificationId = item.id;
            link.href = item.url;
            var title = document.createElement('strong');
            title.textContent = item.title;
            var message = document.createElement('span');
            message.textContent = item.message;
            var read = document.createElement('small');
            read.className = 'notification-read-label';
            read.textContent = item.isRead ? 'Leída' : 'Sin leer';
            var time = document.createElement('time');
            time.dateTime = item.createdAtUtc;
            time.textContent = item.localTime + ' (Guayaquil)';
            link.append(title, message, read, time);
            list.appendChild(link);
            if (String(item.id) === focusedId) nextFocus = link;
        });
        if (focusedId) (nextFocus || toggle).focus({ preventScroll: true });
    }
    async function refresh(recent) {
        if (document.hidden) return;
        if (pendingWrites > 0) { queuedRecent = queuedRecent || recent; return; }
        if (reading) { queuedRecent = queuedRecent || recent; return; }
        if (!recent && Date.now() - lastRead < 45_000) return;
        reading = true;
        var startedAtRevision = revision;
        if (recent) {
            list.setAttribute('aria-busy', 'true');
            setStatus(menuStatus, 'Cargando notificaciones…', false);
        }
        try {
            var response = await fetch(recent ? root.dataset.recentUrl : root.dataset.countUrl, {
                credentials: 'same-origin', cache: 'no-store', headers: { Accept: 'application/json' }
            });
            var data = await readJson(response);
            if (startedAtRevision === revision) {
                updateCount(data.unreadCount);
                if (recent) renderRecent(data.items || []);
                lastRead = Date.now();
            }
        } catch (error) {
            if (startedAtRevision === revision)
                setStatus(menuStatus, error instanceof TypeError ? 'Error de conexión. Puedes consultar la bandeja al reconectarte.' : error.message, true);
        } finally {
            if (recent && startedAtRevision !== revision) queuedRecent = true;
            reading = false;
            list.removeAttribute('aria-busy');
            flushRecent();
        }
    }
    function flushRecent() {
        if (!queuedRecent || reading || pendingWrites > 0) return;
        queuedRecent = false;
        if (!document.hidden && toggle.getAttribute('aria-expanded') === 'true') refresh(true);
    }
    var closeButton = document.createElement('button');
    closeButton.type = 'button';
    closeButton.className = 'btn-close notification-menu-close';
    closeButton.setAttribute('aria-label', 'Cerrar notificaciones');
    root.querySelector('.notification-menu-heading').appendChild(closeButton);
    closeButton.addEventListener('click', function () { bootstrap.Dropdown.getOrCreateInstance(toggle).hide(); });
    root.addEventListener('show.bs.dropdown', function () {
        if (navbar) navbar.classList.add('customer-notifications-open');
        refresh(true);
    });
    root.addEventListener('shown.bs.dropdown', function () {
        if (window.matchMedia('(max-width: 991.98px)').matches) closeButton.focus({ preventScroll: true });
    });
    root.addEventListener('hidden.bs.dropdown', function () {
        if (navbar) navbar.classList.remove('customer-notifications-open');
        if (menu.contains(document.activeElement)) toggle.focus({ preventScroll: true });
    });
    window.setInterval(function () {
        if (!document.hidden) refresh(toggle.getAttribute('aria-expanded') === 'true');
    }, 60_000);
    document.addEventListener('visibilitychange', function () {
        if (!document.hidden) { lastRead = 0; refresh(toggle.getAttribute('aria-expanded') === 'true'); }
    });
    window.addEventListener('pageshow', function (event) {
        if (event.persisted) { lastRead = 0; refresh(toggle.getAttribute('aria-expanded') === 'true'); }
    });

    document.addEventListener('submit', function (event) {
        var form = event.target.closest('form[data-notification-read],form[data-notification-read-all]');
        if (!form) return;
        event.preventDefault();
        if (form.dataset.pending) return;
        form.dataset.pending = 'true';
        form.setAttribute('aria-busy', 'true');
        var button = form.querySelector('button[type="submit"]');
        button.disabled = true;
        var fields = new FormData(form);
        pendingWrites++;
        revision++;
        var released = false;
        function releaseWrite() {
            if (released) return;
            released = true;
            // Una lectura iniciada antes o durante el POST no debe reemplazar su resultado.
            revision++;
            pendingWrites--;
            flushRecent();
        }
        writes = writes.then(async function () {
            var actionStatus = document.querySelector('[data-notification-action-status]') || menuStatus;
            try {
                var response = await fetch(form.action, {
                    method: 'POST', body: fields, credentials: 'same-origin', cache: 'no-store', headers: { Accept: 'application/json' }
                });
                var result = await readJson(response);
                if (!result.success) throw new Error('No se pudo actualizar la notificación.');
                var all = form.hasAttribute('data-notification-read-all');
                document.querySelectorAll('[data-notification-item]').forEach(function (item) {
                    if (!all && item.dataset.notificationId !== String(result.id)) return;
                    item.classList.remove('is-unread');
                    item.classList.add('is-read');
                    var label = item.querySelector('.notification-read-label');
                    if (label) label.textContent = 'Leída';
                    item.querySelectorAll('form[data-notification-read]').forEach(function (readForm) { readForm.remove(); });
                });
                updateCount(result.unreadCount);
                lastRead = Date.now();
                setStatus(actionStatus, all ? 'Todas tus notificaciones están marcadas como leídas.' : 'Notificación marcada como leída.', false);
            } catch (error) {
                setStatus(actionStatus, error instanceof TypeError ? 'Error de conexión. Vuelve a intentarlo.' : error.message, true);
            } finally {
                delete form.dataset.pending;
                form.removeAttribute('aria-busy');
                button.disabled = false;
                if (form.hasAttribute('data-notification-read-all')) {
                    button.disabled = knownUnreadCount === 0;
                }
                releaseWrite();
            }
        }).catch(function () {
            delete form.dataset.pending;
            form.removeAttribute('aria-busy');
            button.disabled = false;
            releaseWrite();
        });
    });
})();
