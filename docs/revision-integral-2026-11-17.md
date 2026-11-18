# Revisión integral local — 17 y 18 de noviembre de 2026

Rama de trabajo: `codex/revision-integral-2026-11-17`, creada desde `main` limpio en `7cdc90f`. Sin publicación en GitHub, paquetes nuevos ni migraciones. Las pruebas usan exclusivamente bases `BisuteriaAudit_<GUID>`, correo simulado y datos ficticios. Los informes anteriores corresponden a sus propias fechas y versiones.

## Correcciones y decisiones

| Hallazgo | Causa y solución | Archivos principales |
| --- | --- | --- |
| A. Correo | La prueba conservaba el texto anterior al anticipo. Se exige el aviso actual del 50% y la prohibición de preparar antes de registrar el abono; no se cambia el correo comercial. | `tests/Bisuteria.Tests/Phase8EmailTests.cs` |
| B. Concurrencia | Configuración guardaba cada clave por separado. Ahora ordena claves y guarda el lote en una transacción con un solo `SaveChanges`; evita cambios parciales. Invitaciones limpia el tracking antes de cada reintento. Pedidos ordena lectura de productos y reposición. Un deadlock persistente produce una vista HTTP 409 con indicaciones, sin datos SQL. | `SettingService`, `SettingsController`, `StaffInvitationController`, `OrderService`, `PersistenceExceptionFilter` |
| C. EF 20504 | Pedidos incluía varias colecciones en una consulta. Se habilitan consultas divididas únicamente donde corresponde, desde el repositorio de Infrastructure. La regresión convierte la advertencia en excepción y comprueba artículos, totales y actualización de pago. | `IRepository`, `EfRepository`, `OrderService`, `PersistenceConcurrencyTests` |
| D. Configuración versionada | La contradicción no existe en este checkout: `.gitignore` solo excluye variantes locales. Se mantienen los dos archivos base sin secretos y se documenta que `AllowedHosts="*"` es solo para desarrollo. | `README.md` |
| E. Resumen visual | La medición anterior no abría el resumen móvil. Ahora abre el detalle y exige dimensiones visibles y contenido dentro de fila/tarjeta. Las capturas confirmaron imagen, nombre y precio contenidos, pero revelaron el aviso del abono comprimido a una letra por línea: se corrige su grid móvil y se separan los importes de sus etiquetas. | `site.css`, `tests/visual/browser-audit.cjs` |
| F. Reenvío de checkout | El token consumido/obsoleto devolvía texto plano. Ahora redirige al carrito con aviso, conserva artículos y mantiene idempotencia en servidor. No se guarda una referencia ambigua al último pedido. | `CheckoutController`, `CheckoutIdempotencyTests`, `AuditRegressionTests` |
| G. Datos bancarios | Confirmación consultaba cinco claves bancarias también para efectivo. Se consultan solo en transferencia; una regresión registra las claves solicitadas. | `CheckoutController`, `CheckoutConfirmationTests` |
| H. Auditoría de navegador | Se instalaron las dependencias existentes y Chromium. También conservaba expectativas anteriores de “Gracias” y cotización; ahora exige “Solicitud recibida”, total parcial y abono por calcular para sectores desconocidos. Se añade una comprobación de legibilidad del aviso del anticipo. | `tests/visual/browser-audit.cjs` |
| Saldo pagado | Confirmación mostraba todavía el 50% como pendiente después de pagar todo. El saldo queda en cero para `Paid`; se verifica renderizado para pago parcial y completo. | `Views/Checkout/Confirmation.cshtml`, `CheckoutConfirmationTests` |
| Comprobantes PDF | Los nombres escapados permitían evadir la búsqueda literal de contenido activo. Se decodifican nombres y se rechazan objetos comprimidos o cifrado que este filtro no puede inspeccionar. | `PaymentProofStorage`, `PaymentProofStorageTests` |
| Caché del panel | Se añade `no-store` a las respuestas administrativas y se comprueba en lista y revelación de clientes. | `AdminBaseController`, `SecurityHardeningTests` |
| Configuración bancaria | La validación usaba el dato anterior cuando el formulario lo vaciaba. Ahora valida el estado efectivo completo, también cuando el indicador de transferencia se omite en una actualización parcial. No permite dejar activa una transferencia sin sus datos obligatorios; sí permite desactivarla y limpiarlos. | `SettingsController`, `BankSettingsValidationTests` |
| Cola sin SQL | Ante una caída de infraestructura, el worker reintentaba inmediatamente sin pausa. Ahora espera cinco segundos de forma cancelable. La fixture mantiene la cola desactivada hasta completar migración y seed, evitando consultas prematuras. | `PasswordRecoveryQueue`, `AuditFactory`, `PasswordRecoveryQueueTests` |

El proveedor SQL de EF Core ya considera transitorio el error 1205 y el proyecto ya configuraba tres reintentos. No se agregan reintentos manuales anidados ni se reduce el aislamiento serializable que protege stock y cupones. La unidad de trabajo vuelve a consultar las entidades en cada intento. Fuente primaria: [detector transitorio de EF Core 10](https://raw.githubusercontent.com/dotnet/efcore/v10.0.0/src/EFCore.SqlServer/Storage/Internal/SqlServerTransientExceptionDetector.cs).

Se consultó `system_health` solo para eventos de bases `BisuteriaAudit_<GUID>` y se extrajeron únicamente fechas, tablas y modos de bloqueo. En las ejecuciones locales aparecen conversiones `RangeS-S` a `RangeI-N` en Reviews, PaymentProofs y Orders, y `S`/`RangeS-S` a `X` en Products y Coupons, bajo SERIALIZABLE. La causa observada es la conversión de bloqueos de lectura/rango retenidos a escritura entre operaciones concurrentes; no un ciclo demostrado de tablas visitadas en orden contrario. No se encontraron gráficos de Settings/StaffInvitation en los archivos consultados. Ordenar resultados ayuda a la consistencia, pero no obliga al optimizador a adquirir bloqueos en ese orden físico. Se conservan reintentos acotados y respuesta de recuperación; no se garantiza eliminar todos los deadlocks.

La proyección saneada de 15 eventos de dos bases temporales se conserva localmente en `audit/deadlocks-2026-11-17.json`; no contiene consultas capturadas ni valores del negocio.

La regresión del filtro genera un deadlock auténtico entre dos conexiones sobre dos filas de una tabla de prueba propia, exclusivamente dentro de la base temporal. Revierte las transacciones y elimina esa tabla en `finally`; comprueba el error directo y sus dos envolturas. No usa reflexión privada ni intenta emitir el error reservado 1205 con `RAISERROR`. La regresión de saldo interpreta el importe con la cultura monetaria `es-EC`, en lugar de eliminar la coma decimal del HTML.

Las consultas divididas de lectura pueden observar cambios entre sus sentencias cuando se ejecutan fuera de una transacción; las operaciones de modificación de pedidos conservan la transacción serializable. La elección evita multiplicar filas por varias colecciones sin incorporar dependencias de persistencia a Application.

El filtro PDF es conservador: puede rechazar archivos legítimos con objetos comprimidos. El formulario ofrece enviar una imagen. No constituye un analizador completo de PDF ni un antivirus.

## Verificaciones y evidencia

- Línea base: restore y build Release correctos, 0 advertencias y errores; suite con 276 aprobadas, 1 fallida (A) y 1 omitida (navegador), 278 en total. Evidencia local: `audit/baseline-tests.log` y `audit/test-results/baseline.trx`.
- `dotnet list Bisuteria.slnx package --vulnerable --include-transitive`: correcto, sin vulnerabilidades conocidas reportadas en los cinco proyectos.
- `npm ci --prefix tests/visual`: 117 paquetes instalados; `npm audit --prefix tests/visual --json`: 118 dependencias, 0 vulnerabilidades.
- `npx --prefix tests/visual playwright install chromium`: correcto.
- Verificación sintáctica de `site.js` y `browser-audit.cjs`: correcta.
- Arranque con `dotnet run --project src/Bisuteria.Web --launch-profile https -c Release --no-build --urls https://127.0.0.1:7449`: correcto; inicio y `/health` respondieron HTTP 200. Se sustituyó la conexión por una base temporal de la fixture y se desactivaron inicialización y cola automática en ese proceso. El proceso se detuvo después de la comprobación.
- Primera ejecución integrada con navegador: 58 aprobadas y 237 fallidas, 0 omitidas. Una falló por el texto de cotización obsoleto del script; las demás heredaron un timeout al crear la base de la fixture. No se debilitaron reglas comerciales para resolverlo. Evidencia: `audit/intermediate-tests.log` y `audit/test-results/final.trx`.
- Segunda ejecución anterior al ajuste de la cola/fixture: 59 aprobadas y 239 fallidas por el timeout de creación, 0 omitidas. El navegador sí pasó sus nueve flujos y 120 combinaciones página/ancho, con 0 fallos estructurales y 0 violaciones axe. Lighthouse midió 74/100 en rendimiento y 100 en accesibilidad, buenas prácticas y SEO. Evidencia: `audit/verified-tests.log` y `audit/test-results/verified.trx`.
- Ejecución tras corregir cola/fixture: 300 aprobadas y 5 fallidas, 0 omitidas. Ya completó la preparación de SQL. Los fallos correspondieron a dos aserciones que eliminaban la coma monetaria y tres intentos de emitir el error reservado 1205 mediante `RAISERROR`; se corrigieron esas pruebas. Las tres envolturas del error se verifican ahora dentro de una sola prueba con deadlock real aislado, por lo que el total de casos cambia sin retirar las comprobaciones. El navegador volvió a pasar sin fallos ni violaciones axe. Evidencia: `audit/closure-tests.log` y `audit/test-results/closure.trx`.
- **Resultado final, 18 de noviembre:** `dotnet test Bisuteria.slnx -c Release` con `BROWSER_AUDIT=1` y fase `after`: **303 aprobadas, 0 fallidas, 0 omitidas**, duración reportada 6 min 23 s. Incluye las regresiones de saldo, configuración bancaria, deadlock auténtico, atomicidad, consultas divididas, PDF, caché y cola. Evidencia: `audit/final-2026-11-18-tests.log` y `audit/test-results/final-2026-11-18.trx`.
- `dotnet restore Bisuteria.slnx`: correcto. Compilación Release final: **0 advertencias, 0 errores**. `node --check` de ambos scripts y `git diff --check main..HEAD`: correctos. Entorno verificado: SDK 10.0.404 y Node.js v24.19.0.
- Navegador final: **9 flujos aprobados**, 120 combinaciones página/ancho en 360, 768 y 1366 px, capturas adicionales oscuras, **0 fallos estructurales y 0 violaciones axe**. Se comprobaron 114 enlaces internos. Los 26 candidatos geométricos corresponden exclusivamente al campo de búsqueda y su botón superpuesto dentro del mismo control; no se contabilizan como una certificación de tamaños táctiles.
- Lighthouse móvil final: **rendimiento 73, accesibilidad 100, buenas prácticas 100 y SEO 100**. Las pasadas previas midieron 74–75 en rendimiento; se publica la última cifra, no la mejor. La ruta crítica mantiene CSS e iconos; no se certifica el rendimiento del hosting ni bajo carga. Evidencia: `audit/browser/after/report.json` y `audit/browser/after/lighthouse-mobile.json`/`.html`.
- Se inspeccionaron visualmente las capturas reales del checkout a 360 y 1366 px: miniatura, nombre largo, precio y aviso de anticipo contenidos y legibles, conservando colores, logo y fuentes.

Se revisaron controles de permisos, antiforgery global, límites de peticiones, CSP con nonce, cookies, almacenamiento privado de comprobantes y privacidad del panel. La suite de integración cubre catálogo, personalización, carrito/cupones, pedidos, stock, envíos, cuentas, permisos, invitaciones, notificaciones y módulos administrativos. Esto describe el alcance comprobado, no una certificación de seguridad o accesibilidad.

## Reproducir

Desde la raíz, con .NET 10, SQL Server de pruebas y Node.js:

```powershell
dotnet restore Bisuteria.slnx
dotnet build Bisuteria.slnx -c Release
npm ci --prefix tests/visual
npx --prefix tests/visual playwright install chromium
node --check tests/visual/browser-audit.cjs
node --check src/Bisuteria.Web/wwwroot/js/site.js
$env:BROWSER_AUDIT = "1"
$env:BROWSER_AUDIT_PHASE = "after"
dotnet test Bisuteria.slnx -c Release
Remove-Item Env:BROWSER_AUDIT, Env:BROWSER_AUDIT_PHASE
dotnet list Bisuteria.slnx package --vulnerable --include-transitive
npm audit --prefix tests/visual
```

Si SQL de pruebas no está en `localhost`, configura privadamente `BISUTERIA_TEST_CONNECTION`; la fixture sustituye siempre el catálogo. La auditoría levanta Kestrel HTTPS real y prepara los datos dentro de la base desechable. No ejecutes los scripts de navegador contra la base del negocio.

Para uso habitual, revisa antes la conexión de desarrollo y la inicialización de migraciones descritas en README:

```powershell
dotnet run --project src/Bisuteria.Web --launch-profile https
```

## Pendientes externos y decisiones del propietario

- Verificar entrega SMTP real, transferencia bancaria y operación en hosting; esta revisión usa dobles y datos ficticios.
- Confirmar sectores, tarifas, condiciones de anticipo y textos comerciales desde `SiteSetting`. No se inventaron datos del negocio.
- Antes de desplegar: respaldos, migraciones revisadas, HTTPS, `AllowedHosts`, sesión SQL y claves persistentes. No se modificaron esquemas de producción.
- La auditoría automatizada no sustituye lectores de pantalla, dispositivos físicos ni evaluación legal de textos.
- Queda margen de mejora en rendimiento móvil (73/100 local); no se realizaron pruebas de carga productiva ni una evaluación manual completa con lectores de pantalla.

## Commits locales por fase

- `36918ef`: reenvíos, consultas bancarias y saldos del checkout, con actualización del aviso de anticipo en pruebas.
- `baf881a`: configuración atómica y bancaria, consultas divididas, recuperación ante concurrencia y regresiones SQL.
- `36ca013`: comprobantes PDF y caché del panel.
- `ae49b9e`: espera cancelable de la cola y preparación de la fixture.
- `af6fc34`: distribución móvil y auditoría de navegador.
- README y este informe se guardan en el commit de documentación de cierre. No se ejecutó `push`.

## Para defender el trabajo oralmente

El sistema conserva MVC y cuatro capas. El servidor recalcula importes y protege inventario con transacciones; un token e índice único evitan duplicar pedidos. El guardado atómico evita configuraciones mezcladas. Las consultas divididas evitan multiplicación de filas. El 50% es un estado del proceso comercial: registrar un pago no ejecuta un cobro bancario. Las pruebas usan SQL real aislado y el navegador recorre páginas reales con datos ficticios.

Preguntas posibles: ¿por qué mantener serializable?, ¿por qué reintentar la transacción completa?, ¿cómo evitar pedidos duplicados?, ¿qué diferencia hay entre pruebas con SQL y EF InMemory?, ¿por qué una auditoría axe no certifica WCAG? Las respuestas deben distinguir las garantías del código de las comprobaciones externas pendientes.
