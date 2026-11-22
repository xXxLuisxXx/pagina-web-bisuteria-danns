# Revisión de correcciones, seguridad y recuperación

Fecha: 21–22 de noviembre de 2026. Rama: `codex/revision-integral-2026-11-17`.

## 1. Diagnóstico inicial

Se partió de la rama limpia en `fe01c7a`, con los ocho commits locales anteriores conservados. La revisión previa registró 306 pruebas aprobadas y Lighthouse móvil 83. En esta sesión se volvió a medir la portada antes de modificar sus recursos: rendimiento 81, accesibilidad 100, buenas prácticas 100 y SEO 100. La variación de dos puntos respecto al cierre anterior corresponde a otra ejecución de laboratorio.

Se confirmaron las tres incidencias del usuario: los formularios de tarjetas navegaban al carrito, el resumen tenía distribución/espacio insuficientes y la página de envíos conservaba el contenido que se pidió retirar. La revisión añadió hallazgos en privacidad de pedidos, reenvío de pagos y cálculo del saldo administrativo.

## 2. Estado de las tres incidencias

| Incidencia | Resultado implementado y comprobación |
| --- | --- |
| Agregar desde tarjetas | Fetch con antiforgery, respuesta JSON, contador y notificación temporal. Conserva ruta, filtros y scroll; permite acciones consecutivas, múltiples productos y unidades; bloquea doble envío y valida stock en servidor. El icono abre el carrito por decisión del cliente. |
| Resumen del carrito | Columnas 7/5 en escritorio, padding 24 px (20 px móvil), importes alineados, cupón con espacio, envío separado de su explicación y botón amplio. Se comprueban contención y separación en 360/768/1366 px, además de tema oscuro. |
| Envíos y cuidado | Título/subtítulo solicitados, tres cuadros y dos recomendaciones conservadas. Se retiraron el cuadro de devoluciones/cambios y la frase del paño seco. Footer, título de página y FAQ actualizados. |

## 3. Causas técnicas

- El formulario compartido de producto enviaba un POST tradicional cuyo controlador siempre devolvía una redirección a `/Cart`.
- La sesión de ASP.NET es una instantánea sin bloqueo; dos escrituras paralelas pueden competir. Deshabilitar un botón por sí solo no protege los reintentos de red.
- El resumen usaba un ancho lateral menor y bloques con poca separación para cupón, envío y total.
- El permiso general `Orders.View` bastaba para devolver vistas públicas con datos privados, aunque el panel ya enmascaraba parte de ellos.
- Repetir `Paid` después de abono+saldo volvía a asignar el total a cada fila histórica. El saldo del panel ignoraba el estado financiero.
- La fuente completa de Bootstrap Icons seguía descargándose pese a la hoja CSS compacta anterior.

## 4. Correcciones implementadas

Cada tarjeta lleva un identificador de acción. Un reintento confirmado devuelve el resultado sin volver a sumar; reutilizarlo con otro contenido se rechaza. La sesión conserva hasta 50 huellas recientes, sin copiar formularios o datos personales. Las acciones voluntarias posteriores reciben otra clave. El frontend bloquea el formulario pendiente, serializa peticiones y usa Web Locks entre pestañas cuando está disponible. Se conserva el POST normal como alternativa sin JavaScript, con retorno validado a una ruta local.

El middleware del carrito engloba la carga y el commit de sesión para serializar escrituras del mismo navegador dentro de una instancia. Usa 256 semáforos, por lo que su memoria no crece con el número de visitantes. **Este bloqueo es local al proceso**: al escalar se necesita afinidad de sesión o un bloqueo distribuido. SQL como almacén de sesión no aporta por sí solo exclusión mutua entre nodos.

El servidor sigue releyendo productos, límites de cantidad, precio y existencias. Un error de stock devuelve JSON 409 sin modificar el carrito. La notificación usa texto seguro y muestra solo el último aviso de adición, evitando tapar la pantalla con una pila al comprar varias piezas.

## 5. Seguridad defensiva

Las rutas públicas de pedidos llevan al panel cuando el acceso depende de permisos del personal, de modo que se aplica el enmascarado y la auditoría correspondiente. La lista administrativa también oculta contactos y direcciones al Operator; su búsqueda se limita al número de pedido para evitar inferir datos privados por coincidencias. Owner y Developer conservan la lectura autorizada y dejan metadatos de acceso, sin copiar información del comprador al log.

La búsqueda global aplica esa misma restricción y requiere `Orders.View` para devolver pedidos, además de `Admin.Search`. Los enlaces de productos se devuelven solo a quien puede administrar productos o inventario, y llevan a una pantalla autorizada. Las consultas demasiado largas devuelven HTTP 400. El dashboard proyecta nombres únicamente para roles y permisos autorizados; sus claves de caché distinguen datos con y sin nombres. Las notificaciones y el layout usan la variante sin nombres. Una regresión prepara la caché como Owner y comprueba después el resultado del Operator; otra retira y restituye permisos dentro de la base temporal.

Lista/detalle del cliente y confirmación declaran `no-store`. Se conservaron validación en servidor, antiforgery, cookies Secure/HttpOnly/SameSite, límites de peticiones, CSP con nonce, EF parametrizado y almacenamiento privado de comprobantes. La revisión de dependencias NuGet transitivas y npm no reportó vulnerabilidades conocidas.

El acceso sin TOTP de Owner/Developer es una decisión previa explícita del proyecto (`934f448`, README y pruebas dedicadas); no se cambió esa regla comercial. Las cuentas de clientes conservan el segundo factor opcional. Este punto debe revisarse como decisión operativa antes de una publicación con datos reales.

## 6. Validación de compras y pagos

Las regresiones existentes vuelven a recorrer precios calculados en servidor, cupones, envío por sector, cotización pendiente, cantidades, stock, datos obligatorios, importes y reenvíos del checkout. La creación usa transacción e índice único del token de compra; el inventario se vuelve a comprobar dentro de la transacción. Los comprobantes subidos se mantienen pendientes hasta revisión autorizada: recibir un archivo no confirma una transferencia.

La corrección de pago hace que registrar otra vez un estado ya aplicado no cambie montos, fechas, filas de abono/saldo ni notificaciones. Se verificó específicamente la secuencia abono → saldo → reenvíos de `Paid`.

## 7. Estados de pedidos y pagos

Se mantuvieron las transiciones existentes y se documentaron en [revision-seguridad-estados-detalle.md](revision-seguridad-estados-detalle.md), con sus condiciones y permisos. El estado operativo y el financiero son independientes. El panel muestra total pendiente para Pending/Failed, saldo después del abono y cero para Paid/Refunded o pedido cancelado.

La regla existente permite cerrar `Shipped → Delivered` sin exigir `Paid`; se conserva porque una regresión y el comportamiento anterior la requieren. No se impuso otra regla de cobro. El reembolso describe una operación verificada fuera del sistema; no ejecuta una devolución bancaria automática. Cancelar no repone stock dos veces y no se permiten pagos cuando la cotización de envío sigue pendiente.

## 8. Respaldo y recuperación

Se añadieron scripts de Full/Differential/Log, CHECKSUM, VERIFYONLY, manifiesto y registro privado; el backup real exige un certificado AES_256 sin fallback a texto plano. La restauración entregada admite un Full único, usa otro nombre `BisuteriaAudit_<GUID>`, mueve archivos y ejecuta DBCC CHECKDB; rechaza un destino existente y no usa REPLACE.

El ensayo real creó dos bases Audit con tres tablas de recuperación y datos ficticios. Pasó Full COPY_ONLY comprimido con checksum, VERIFYONLY, RESTORE, CHECKDB y comparación de stock 7, total 40, pago 20 y saldo 20. Se rechazaron sobrescritura, destino fuera de Audit, backup real sin certificado y excepción sin cifrado fuera de Audit. Solo se limpiaron las dos bases creadas por ese ensayo.

El ensayo prueba el mecanismo SQL con datos sintéticos; no restaura una copia del negocio ni certifica la recuperación completa de imágenes, comprobantes y claves. AES_256 está preparado y exigido para copias reales, pero no se provisionó una master key/certificado en `master`. El archivo SQL conserva sus ACL; el hash local no se calculó al no tener lectura, mientras que SQL verificó checksum e integridad de la restauración.

La revisión de integración endureció también los directorios de logs: se rechazan raíces, enlaces/reparse points y carpetas ajenas antes de modificar ACL. Ocho guardas pasaron, incluida la conservación exacta de los permisos de una carpeta ajena. Las carpetas propias se reconocen con una marca validada o artefactos heredados comprobados.

La política de frecuencia/retención, programación, protección de claves, 3-2-1 y procedimiento de migración está en [respaldo-recuperacion.md](respaldo-recuperacion.md). Se preparó la automatización para la cuenta de servicio; no se instaló una tarea con datos o credenciales reales. La purga, el almacenamiento externo, las alertas y la cadena Full/Differential/Log necesitan configuración del alojamiento.

## 9. Problemas adicionales resueltos

Además de privacidad, pagos y saldos, se corrigieron dos fragilidades de la auditoría: los accesos esperaban el evento global `load` y podían agotar 30 segundos aunque el documento ya hubiera navegado; ahora esperan `domcontentloaded`. La presencia de productos relacionados hacía ambiguo el selector del botón del detalle: se acotó al formulario correspondiente. La prueba de scroll espera a que termine el movimiento antes de registrar su posición.

La primera medición de esta sesión produjo Lighthouse válido, pero dos flujos de roles agotaron la espera `load`; se conserva ese resultado fallido en la evidencia previa y se distingue del cierre final.

Una última revisión encontró una carrera al reemplazar toasts durante su transición: Bootstrap podía ejecutar un callback después de `dispose()`. Los avisos temporales se crean sin animación de transición, conservando estilo y cierre a los 3,5 segundos. La prueba de adiciones rápidas comprueba también que no aparezca ningún `pageerror`. Tras ese cambio de JavaScript se repitió la auditoría completa de navegador; el código .NET no cambió.

## 10. Rendimiento

La fuente WOFF2 se genera ahora con los mismos 111 iconos usados por la aplicación: **130.396 → 10.068 bytes**, reducción del 92,3%. Se conservaron los glifos y se agregó el texto de licencia MIT. El generador verifica que no falte ningún código de icono. `fonttools` y `brotli` son herramientas opcionales de desarrollo, fijadas en `requirements-fonts.txt` y usadas desde un entorno Python ignorado por Git; no se añadieron paquetes a la aplicación .NET ni dependencias de ejecución. Necesidad y uso documentados en README. Fuente primaria: [subsetting de fontTools](https://fonttools.readthedocs.io/en/latest/subset/).

La aplicación conserva compresión, huellas de contenido/caché, estilos críticos de inicio, proyecciones SQL y lectura por lote implementadas en la revisión anterior. Se evita repetir optimizaciones que no tengan un problema medido.

## 11. Interfaces y adaptación

Se conservaron paleta, logo, tamaño/ubicación y tipografías existentes. El resumen aprovecha un ancho mayor y alinea importes; móvil mantiene controles y texto dentro del cuadro. La página de envíos distribuye un cuadro amplio de envío y dos cuadros de cuidado/ayuda. Los avisos de adición son temporales, descartables y anunciados mediante una región accesible; el contador actualiza su texto accesible.

## 12. Archivos modificados

- Carrito: `Controllers/CartController.cs`, `Models/CartAddViewModel.cs`, `Cart/CartManager.cs`, `Cart/CartSessionConcurrencyMiddleware.cs`, `Program.cs`, `Views/Shared/_ProductCard.cshtml`, `wwwroot/js/cart-add.js`, `wwwroot/js/site.js` y `tests/Bisuteria.Tests/AsyncCartTests.cs`.
- Interfaces: `Views/Cart/Index.cshtml`, `wwwroot/css/cart-summary.css`, `Views/Home/Shipping.cshtml`, `Views/Home/Faq.cshtml`, `Controllers/HomeController.cs` y `Views/Shared/_Layout.cshtml`.
- Seguridad/pagos: `IOrderService.cs`, `OrderService.cs`, `IAdminService.cs`, `OrderController.cs`, `CheckoutController.cs`, controladores admin `Orders`, `Search` y `Dashboard`, vistas admin de pedidos/búsqueda/layout, `AdminNotificationsViewComponent.cs` y `SecurityAndPaymentClosureTests.cs`.
- Consultas administrativas: `src/Bisuteria.Infrastructure/Services/AdminSearch.cs`, `AdminDashboard.cs` y `AdminService.cs`; se filtran datos en la proyección y se separa la caché por nivel de lectura.
- Rendimiento: `wwwroot/css/bootstrap-icons-subset.css`, `wwwroot/fonts/bootstrap-icons-subset.woff2`, licencia, `tests/visual/generate-icons-css.cjs` y `requirements-fonts.txt`.
- Verificación: `tests/Bisuteria.Tests/BrowserAuditTests.cs`, `StorefrontTests.cs` (limpieza de ambas variantes de caché) y `tests/visual/browser-audit.cjs`.
- Operación/documentación: `scripts/Backup.Common.psm1`, `Backup-Database.ps1`, `Restore-AuditDatabase.ps1`, `Test-BackupRecovery.ps1`, `Test-BackupPaths.ps1`, README, `docs/despliegue.md` y los tres documentos de esta revisión.

Las rutas de código web anteriores están bajo `src/Bisuteria.Web`; los contratos y el servicio de pedidos, bajo `src/Bisuteria.Application`. No se añadieron migraciones ni se alteró el esquema de producción.

## 13. Herramientas de Codex utilizadas

Se usaron terminal PowerShell, .NET SDK, Git, análisis estático con búsquedas/diffs, pruebas xUnit con SQL Server temporal, Playwright sobre Kestrel HTTPS real, axe, Lighthouse, auditorías NuGet/npm, Python/fontTools y diagnóstico de SQL mediante SqlClient. La documentación consultada fue primaria. No se enviaron credenciales o datos de clientes a servicios externos.

## 14. Trabajo de subagentes

| Agente | Trabajo realizado | Integración por el agente principal |
| --- | --- | --- |
| `ui` | Resumen amplio, Shipping y FAQ. | Revisión del diff, CSS en head, enlaces, métricas de contención y capturas. |
| `security_payments` | Privacidad de pedidos, búsqueda global, dashboard/caché, auditoría, pago idempotente, saldo y matriz de estados; 12 casos nuevos. | Revisión de cambios y ejecución de regresiones/suite. Diagnóstico adicional de regla TOTP y espera del navegador. |
| `backup` | Scripts SQL, controles de destino/cifrado, ensayo real aislado y guía operativa. | Inspección de scripts y evidencia de recuperación/guardas. |
| Principal | Fetch/carrito, concurrencia/reintentos, 4 pruebas, fuente WOFF2, integración y auditoría visual. | Compilación, pruebas finales, revisión de resultados, documentación y commits locales. |

## 15. Resultados reales de pruebas

- `dotnet restore Bisuteria.slnx`: correcto. Build Release final: **0 advertencias y 0 errores**.
- Suite completa con `BROWSER_AUDIT=1`, fase `after`: **322 aprobadas, 0 fallidas y 0 omitidas**, duración **7 min 21 s**. Incluye las 16 regresiones añadidas de carrito/privacidad/pagos y todos los casos existentes.
- Navegador HTTPS real: **11 de 11 flujos**, **123 registros página/ancho**, **138 PNG** (incluyen variantes oscuras y adiciones), **116 enlaces internos verificados**, **0 fallos estructurales**, **0 flujos fallidos** y **0 violaciones axe**. Los 25 candidatos geométricos son exclusivamente el botón superpuesto intencionalmente al campo de búsqueda; no hubo otros pares candidatos.
- Las adiciones rápidas se comprobaron en 360/768/1366 px con contador, stock, doble envío, URL, scroll, enlace voluntario al carrito y ausencia de `pageerror`. El resumen del carrito no presentó problemas de padding/contención en las mediciones. Se inspeccionaron capturas reales de resumen claro/oscuro, envíos y dashboard del Operator con datos reservados.
- NuGet en cinco proyectos, incluidas dependencias transitivas: sin paquetes vulnerables reportados. npm: **0 vulnerabilidades**. Esto refleja los avisos conocidos por las fuentes consultadas, no una certificación de ausencia de vulnerabilidades.
- `node --check` de auditoría, generador y scripts del sitio/carrito: correcto. Cinco scripts de backup/restore/guardas pasan el parser de PowerShell. `git diff --check`: correcto.
- Ensayo SQL de backup/restore: correcto; ocho guardas de directorios/ACL, tres guardas de configuración/destino y rechazo de sobrescritura aprobados.
- `Check-ConfigurationHistory.ps1`: revisión previa de **50 commits y 100 archivos JSON históricos**, **0 rutas sospechosas**; no imprime valores sensibles.
- EF no detectó cambios de modelo pendientes. Se generó `audit/revision-migrations-idempotent.sql` con la inicialización desactivada y conexión configurada hacia un nombre Audit ficticio: **0 sentencias DROP TABLE, DROP COLUMN o TRUNCATE TABLE** en la búsqueda estática. No se aplicó ese script ni se migró una base del negocio. Las pruebas sí aplican todas las migraciones sobre sus bases temporales.

Para reproducir la suite completa, con SQL de laboratorio y las dependencias visuales existentes:

```powershell
dotnet restore Bisuteria.slnx
dotnet build Bisuteria.slnx -c Release
$env:BROWSER_AUDIT = "1"
$env:BROWSER_AUDIT_PHASE = "after"
dotnet test Bisuteria.slnx -c Release --no-build --no-restore
```

El ensayo de recuperación y su conexión privada se describen en la guía de respaldo. La auditoría automatizada no reemplaza dispositivos físicos, lectores de pantalla ni pruebas de carga del alojamiento.

Ejecuciones intermedias: 15 regresiones de carrito/seguridad/pagos aprobadas y cuatro casos de privacidad global/permisos aprobados después de ampliar la revisión. La primera corrida visual rápida detectó selector ambiguo y medición temprana de scroll; después de corregirlos pasó en 1 min 36 s. Una suite integrada previa aprobó 321 casos en 7 min 13 s; la posterior ampliación de privacidad añade un caso y requiere el cierre indicado arriba. La restauración SQL y sus guardas se verificaron por separado. Estas ejecuciones no se confunden con el total final.

## 16. Métricas antes y después

Lighthouse **13.5.0**, móvil, throttling simulado, misma configuración de medición. Se publica la última ejecución, del **22 de noviembre de 2026 a las 03:57:37 UTC**.

| Métrica | Antes en esta sesión | Final |
| --- | ---: | ---: |
| Rendimiento | 81 | **84** |
| Accesibilidad | 100 | **100** |
| Buenas prácticas | 100 | **100** |
| SEO | 100 | **100** |
| FCP | 2,92 s | **3,25 s** |
| LCP | 3,80 s | **3,45 s** |
| Speed Index | 4,76 s | **3,71 s** |
| TBT | 0 ms | **0 ms** |
| CLS | 0,0128 | **0,0122** |
| Transferencia total de portada | 381.478 bytes | **262.379 bytes** |
| Archivo WOFF2 de iconos | 130.396 bytes | **10.068 bytes** |

La transferencia de portada bajó **31,2%** y el LCP mejoró unos **0,35 s** en estas mediciones. El FCP de la última pasada empeoró aproximadamente **0,33 s**; no se presenta como una mejora uniforme de todas las métricas. Las pasadas posteriores a optimizar oscilaron entre 84 y 88; la última es 84 y esa cifra se publica. **La meta superior a 90 no se alcanzó.**

Quedan como carga Google Fonts, Bootstrap/jQuery y el CSS completo. Las imágenes ficticias no representan el volumen o peso del catálogo real. Se debe medir de nuevo en el hosting y con un catálogo representativo; no se efectuó prueba de carga productiva. La comparación muestra resultados locales y no permite atribuir toda la variación de tiempos a un único cambio.

## 17. Evidencias visuales y de ejecución

Las evidencias se conservan en `audit/`, ignorado por Git. Contienen únicamente datos ficticios y metadatos de laboratorio.

- [Reporte previo](../audit/browser/before/report.json) y [Lighthouse previo](../audit/browser/before/lighthouse-mobile.json).
- [Reporte final de navegador](../audit/browser/after/report.json) y [Lighthouse final](../audit/browser/after/lighthouse-mobile.html).
- [Adiciones desde catálogo móvil](../audit/browser/after/catalog-add-360.png) y [escritorio](../audit/browser/after/catalog-add-1366.png).
- [Resumen móvil](../audit/browser/after/cart-360.png), [escritorio](../audit/browser/after/cart-1366.png) y [oscuro](../audit/browser/after/cart-360-dark.png).
- [Envíos móvil](../audit/browser/after/shipping-360.png) y [escritorio](../audit/browser/after/shipping-1366.png).
- [Restauración SQL](../audit/backup/recovery-result.json) y [guardas](../audit/backup/guard-tests.json).
- [Guardas de directorios y ACL](../audit/backup/path-guard-tests.json).
- TRX finales y regresiones: `audit/test-results/revision-final.trx` y `revision-regressions.trx`.
- Regresiones de privacidad global: `audit/test-results/revision-search-regressions.trx`; repetición de navegador después del ajuste de toasts: `revision-browser-final.trx`.

## 18. Commits locales

Se conservaron los ocho commits anteriores: `36918ef`, `baf881a`, `36ca013`, `ae49b9e`, `af6fc34`, `1fdec3f`, `ac0d010` y `fe01c7a`.

| Commit nuevo | Contenido |
| --- | --- |
| `43287bb` | Protege datos de pedidos y conserva el historial de pagos. |
| `0d8c8df` | Prepara respaldos SQL y verifica recuperación aislada. |
| `c0c7843` | Añade al carrito sin navegar y mejora resumen y envíos. |
| `ddd9b66` | Reduce la fuente de iconos conservando sus glifos. |
| `8e4d8cf` | Cierra accesos a clientes en búsqueda y dashboard, separa caché y respeta permisos de los enlaces. |
| Commit de cierre documental | README e informe final de correcciones y seguridad. |

No se ejecutó `push`, no se reescribieron commits anteriores ni se modificaron datos reales del negocio.

## 19. Integraciones externas pendientes

Se debe verificar entrega SMTP real y funcionamiento continuo de la cola en el alojamiento, conciliación de transferencias/reembolsos, dominio/HTTPS/proxy y almacenamiento persistente. El proyecto valida y descarga PDF subidos como comprobante: no se encontró un generador de facturas fiscales o recibos PDF propios. Esa capacidad no se presenta como implementada.

Respaldos reales requieren certificado/master key, exportación/importación de clave, cuenta/volumen privado, planificación, retención, copia externa, alertas y un ensayo del conjunto SQL+archivos+secretos en el hosting. Todos los datos bancarios/contactos del negocio permanecen en `SiteSetting` privado. Para varios nodos se requieren coordinación del carrito y rate limiter, además de claves compartidas.

## 20. Preparación para producción y defensa oral

El estado verificado es **apto para una preproducción controlada**. Las tres incidencias, las correcciones defensivas identificadas y la recuperación SQL de laboratorio tienen evidencia. Compilación y suite final pasan, con la identidad visual conservada. No hay despliegue productivo certificado ni conexión a la base del negocio.

Antes de operar ventas reales quedan la configuración y prueba externa de SMTP/transferencias, certificado de backups, copia coherente de archivos y claves, almacenamiento/retención/alertas, capacidad del alojamiento, permisos de volúmenes y ensayo de recuperación completo. La regla de entrega con saldo y la decisión histórica de TOTP deben permanecer explícitas para el dueño del negocio. No se cambiaron esas reglas sin autorización comercial.

Para defender el trabajo: el navegador mejora la interacción, pero el servidor sigue siendo la autoridad de precios, stock y permisos. La clave de acción distingue un reintento de una nueva adición voluntaria. Los estados operativo y financiero son distintos; repetir un pago confirmado no debe reescribir su historial. Un backup solo se considera ensayado después de restaurarlo y comprobar integridad/datos; VERIFYONLY por sí solo no acredita recuperación funcional.

Preguntas posibles: ¿por qué antiforgery también con Fetch?, ¿cómo se evitan duplicados sin impedir varias unidades?, ¿qué diferencia hay entre sesión SQL y bloqueo distribuido?, ¿por qué un comprobante no implica pago confirmado?, ¿por qué checksum no reemplaza cifrado?, ¿qué queda fuera de una copia SQL?
