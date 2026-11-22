# Revisión y optimización de Fase 2

Rama: `codex/revision-integral-2026-11-17`
Periodo de verificación: 21–22 de noviembre de 2026
Base de trabajo: el cierre anterior documentado en [revision-integral-2026-11-17.md](revision-integral-2026-11-17.md).

## Resumen

Se mantuvo la arquitectura MVC y las cuatro capas existentes. Se redujeron consultas y viajes a base de datos en catálogo y carrito, se corrigió el uso de caché de los recursos estáticos, se comprimió HTML, se redujo el CSS de iconos descargado y se optimizó el primer render de la página de inicio. También se corrigió el desbordamiento de nombres de productos largos.

La medición Lighthouse móvil pasó de **73 a 83/100** en rendimiento. La meta de superar 90 **no se alcanzó** en esta ejecución. Las tres categorías restantes se mantienen en 100. El servidor de pruebas contestó en aproximadamente 304 ms en la última medición, sin solicitudes que bloquearan el render inicial. El puntaje Lighthouse es una medición de laboratorio y varía entre ejecuciones.

Todas las verificaciones usaron los datos ficticios y bases temporales `BisuteriaAudit_<GUID>` de la suite. No se abrió ni modificó la base del negocio, no se añadieron migraciones o dependencias al proyecto y no se publicó ningún cambio remoto.

## 1. Diagnóstico inicial

- Lighthouse del cierre anterior: rendimiento 73, accesibilidad 100, buenas prácticas 100 y SEO 100. En la línea base archivada, FCP era 4.19 s, LCP 4.66 s, TBT 61 ms y CLS 0.001.
- La compresión configurada cubría CSS, JavaScript y SVG, pero no HTML.
- Las tres hojas de estilo de la tienda pública cargaban de forma bloqueante. Bootstrap Icons entregaba su hoja completa aunque la aplicación usara solo un subconjunto de clases.
- Recursos JavaScript comunes no tenían huella en la URL y, por ello, recibían una política de caché corta. Las imágenes de producto con nombres generados tampoco se distinguían como recursos inmutables.
- El detalle de producto por slug volvía a buscar el producto por ID; el resumen de categorías cargaba colecciones de productos para contar; el filtro de precios descargaba precios para agregarlos en memoria; el carrito buscaba cada personalización por separado.
- La auditoría de catálogo encontró nombres de producto de prueba sin espacios que se salían del ancho de la tarjeta.
- La auditoría anterior no encontró ahorros de imagen significativos. En la ejecución final la oportunidad de caché pendiente se limita a `placeholder.svg` (menos de 1 KiB estimado) y la de minificación de CSS a unos 3.6 KiB.

## 2. Hallazgos y correcciones

| Hallazgo | Corrección |
| --- | --- |
| HTML no comprimido | Se amplió la compresión para conservar los tipos MIME predeterminados de ASP.NET Core y sumar SVG. La prueba comprueba `Content-Encoding: gzip`. |
| CSS e iconos de inicio en ruta crítica | La página de inicio usa un bloque pequeño de estilos críticos protegido con el nonce CSP; las hojas versionadas pasan a `media=all` después de cargarse. Se conserva un fallback de hojas completas dentro de `noscript`. Las demás páginas siguen usando sus hojas completas normales. |
| CSS de Bootstrap Icons sobredimensionado | Se generó una hoja con las 111 clases encontradas en las vistas, controladores y JavaScript del proyecto. El CSS bajó de aproximadamente 85.9 KB a 5.0 KB (transferencia Lighthouse: de 17.2 KB a 2.0 KB). La fuente WOFF2 original aún contiene todos los glifos y pesa 131 KB; se documenta como margen pendiente, no como una reducción ya conseguida. |
| Caché demasiado corta para recursos repetibles | Se añadieron huellas a jQuery y Bootstrap JS en los layouts público, admin y developer. Versiones de CSS/JS, nombres generados de cargas y fuentes con hash reciben un año e `immutable`; recursos sin huella reciben una hora. En Lighthouse, la oportunidad de caché bajó de 56 KiB a aproximadamente 1 KiB. |
| Consultas innecesarias de catálogo | El detalle por slug reutiliza la entidad ya consultada. El conteo de productos por categoría y los mínimos/máximos de precio se calculan en SQL mediante proyección y agregación. |
| Lecturas N+1 de personalizaciones en el carrito | Se agregó lectura por lote de personalizaciones, con una consulta por conjunto de identificadores. |
| Títulos largos desbordan las tarjetas | Los encabezados de tarjeta permiten cortar palabras excepcionalmente largas; la auditoría visual mide el desbordamiento y no encontró ninguno en los anchos probados. |

La hoja crítica conserva las variables de marca y el aspecto de cabecera, navegación móvil, hero, botones y composición del logo. Se inspeccionaron capturas nuevas a 360 y 1366 px. No se cambiaron logo, paleta, fuentes de marca ni disposición solicitada de la tienda.

## 3. Mejoras y archivos modificados

| Archivo | Cambio |
| --- | --- |
| `src/Bisuteria.Web/Program.cs` | Compresión HTTP y política de caché para recursos estáticos versionados o generados. |
| `src/Bisuteria.Web/Views/Shared/_Layout.cshtml` | Estilos críticos de inicio, CSS diferido de inicio, fallback sin JavaScript y versionado de scripts. |
| `src/Bisuteria.Web/Views/Shared/_HomeCriticalStyles.cshtml` | Reglas mínimas del primer pantallazo con nonce CSP. |
| `src/Bisuteria.Web/Areas/Admin/Views/Shared/_AdminLayout.cshtml` | Versionado de jQuery y Bootstrap JS. |
| `src/Bisuteria.Web/Areas/Developer/Views/Shared/_Layout.cshtml` | Versionado de Bootstrap JS. |
| `src/Bisuteria.Web/wwwroot/css/bootstrap-icons-subset.css` | Hoja compacta de iconos usados. |
| `src/Bisuteria.Web/wwwroot/css/site.css` | Prevención de desbordamiento de títulos de producto. |
| `src/Bisuteria.Application/Services/CatalogService.cs` | Proyección y agregaciones en servidor; evita segunda búsqueda del producto por slug. |
| `src/Bisuteria.Application/Interfaces/ICustomizationService.cs` | Contrato para lectura por lote de personalizaciones. |
| `src/Bisuteria.Application/Services/CustomizationService.cs` | Implementación de lectura de personalizaciones por lote. |
| `src/Bisuteria.Web/Cart/CartManager.cs` | Evita lecturas individuales de personalización por línea. |
| `tests/Bisuteria.Tests/StorefrontTests.cs` | Regresiones para compresión, caché, clases de iconos, proyecciones/agregaciones y carrito personalizado. |
| `tests/visual/browser-audit.cjs` | Comprobación de overflow de nombres y del primer render sin hojas externas. |
| `tests/visual/generate-icons-css.cjs` | Generador Node.js sin dependencias para reconstruir la hoja compacta desde los recursos existentes. |
| `README.md` | Instrucción para regenerar la hoja compacta de iconos. |

No se añadieron paquetes NuGet o npm, cambios de esquema ni migraciones. La hoja de iconos conserva la referencia a la versión y licencia MIT de Bootstrap Icons.

## 4. Métricas antes y después

Las cifras corresponden a Lighthouse móvil con throttling simulado. El resultado actual se guardó el 22 de noviembre de 2026 con Lighthouse 13.5.0.

| Métrica | Línea base | Final | Cambio observado |
| --- | ---: | ---: | ---: |
| Rendimiento | 73 | **83** | +10 puntos |
| Accesibilidad | 100 | **100** | Se mantiene |
| Buenas prácticas | 100 | **100** | Se mantiene |
| SEO | 100 | **100** | Se mantiene |
| FCP | 4.19 s | **3.1 s** | −1.09 s |
| LCP | 4.66 s | **3.7 s** | −0.96 s |
| TBT | 61 ms | **0 ms** | −61 ms |
| CLS | 0.001 | **0.006** | Aumentó levemente; ambos valores permanecen bajos |
| Speed Index | 3.94 s (medición archivada) | **3.1 s** | −0.84 s |
| Oportunidad de caché repetida | 56 KiB | **1 KiB** | Reducida principalmente con URLs versionadas |

En la pasada final, el total transferido por la página de inicio fue aproximadamente 381 KB. Ya no hay recursos que Lighthouse clasifique como bloqueantes del render. La fuente completa de iconos (131 KB), los archivos de Google Fonts y la hoja Bootstrap de 49 KB siguen formando parte de la descarga; el servidor medido respondió en ~304 ms. Estos recursos y la carga de fuentes externas explican parte del margen restante. El informe también estima 3.6 KB de CSS que aún podría minificarse, sin ahorro medido de FCP/LCP.

La puntuación no alcanzó la meta de 90. No se alteró la identidad visual ni se sustituyeron fuentes o componentes de marca para perseguir una cifra de laboratorio. Conviene repetir la medición en el hosting de destino y con el conjunto real de productos, porque esta prueba usa una base pequeña y ficticia.

## 5. Pruebas y revisión

- `dotnet build Bisuteria.slnx -c Release --no-restore`: correcto, **0 advertencias y 0 errores**.
- `dotnet test Bisuteria.slnx -c Release --no-build --no-restore` con `BROWSER_AUDIT=1` y `BROWSER_AUDIT_PHASE=after`: **306 aprobadas, 0 fallidas y 0 omitidas**, 7 min 20 s.
- Auditoría de navegador: **9 de 9 flujos aprobados**, **123 capturas** en anchos de 360, 768 y 1366 px, **0 fallos estructurales**, **0 violaciones axe**, **114 enlaces internos** con respuesta 200 y **0 overflow** de títulos. Los 26 candidatos geométricos son la superposición intencional del botón con el campo de búsqueda en el mismo control; no se observaron otros candidatos.
- Lighthouse móvil: **83/100** rendimiento, **100/100** accesibilidad, buenas prácticas y SEO.
- `dotnet list Bisuteria.slnx package --vulnerable --include-transitive`: los cinco proyectos sin paquetes vulnerables reportados.
- `npm audit --prefix tests/visual`: 0 vulnerabilidades.
- `node --check` para la auditoría de navegador, el generador de iconos y `site.js`: correcto. `git diff --check`: correcto.

Las nueve rutas de flujo incluyen compra hasta comprobante, cotización por sector desconocido, envío gratis, registro/login/contacto, aviso de cookies, sesión de cliente y paneles Owner, Developer y Operator. Las verificaciones usan la fixture SQL temporal; `/health` también respondió 200. La auditoría axe automatizada no es certificación WCAG ni reemplaza pruebas con lectores de pantalla y dispositivos físicos.

## 6. Evidencias

Los informes y capturas se generan localmente bajo `audit/browser/after/`; el directorio es evidencia de ejecución y no se incluyó en los commits.

- [Reporte de navegador y flujos](../audit/browser/after/report.json)
- [Lighthouse móvil JSON](../audit/browser/after/lighthouse-mobile.json)
- [Lighthouse móvil HTML](../audit/browser/after/lighthouse-mobile.html)
- [Inicio móvil, 360 px](../audit/browser/after/home-360.png)
- [Inicio escritorio, 1366 px](../audit/browser/after/home-1366.png)
- [Primer render con CSS externo diferido, 360 px](../audit/browser/after/home-critical-360.png)
- [Primer render con CSS externo diferido, 1366 px](../audit/browser/after/home-critical-1366.png)

## 7. Integraciones pendientes

- Probar entrega SMTP y recuperación de correo con credenciales de un entorno controlado. La suite usa envío simulado y no se enviaron correos reales.
- La transferencia bancaria de la tienda es una instrucción y conciliación operada por el negocio; no hay un gateway que cobre automáticamente. Probar los datos solo en el entorno privado cuando el dueño los configure en `SiteSetting`.
- Confirmar que los recursos de Google Fonts sean accesibles en el alojamiento final o decidir si se alojarán localmente. No se alteraron fuentes ni se copiaron datos externos al repositorio.
- Validar dominio, certificado HTTPS, `AllowedHosts`, secretos por entorno, persistencia de claves Data Protection, almacenamiento de sesión, SQL, copias de seguridad y procedimiento de migración antes de desplegar.
- Confirmar tarifas, sectores, datos de contacto y cuentas desde configuración privada del sitio; no se añadieron datos reales del negocio a código ni documentación.

## 8. Estado de preparación para producción

El repositorio queda en estado **listo para una preproducción controlada**, no para afirmar despliegue productivo completo. Compilación, pruebas y rutas auditadas pasan en el entorno temporal local. SMTP real, alojamiento, configuración de dominio, respaldo/restauración, carga concurrente y operación del proveedor de pagos requieren validación externa. No se cambió el esquema ni se ejecutaron migraciones contra una base del negocio.

La revisión previa de arquitectura, permisos, checkout, inventario, concurrencia, cola de correo, PDF, privacidad y endurecimiento defensivo conserva su evidencia en [la revisión anterior](revision-integral-2026-11-17.md); esta fase añade las regresiones de rendimiento y caché descritas arriba.

## 9. Commits locales

Se conservaron los seis commits anteriores y se añadió una fase de implementación. No se hizo `push`.

- `36918ef` — Correcciones del checkout y saldos.
- `baf881a` — Configuración atómica y concurrencia.
- `36ca013` — Comprobantes PDF y caché administrativa.
- `ae49b9e` — Recuperación de cola y fixture de pruebas.
- `af6fc34` — Vista móvil y auditoría del navegador.
- `1fdec3f` — Informe de revisión integral anterior.
- `ac0d010` — `Optimiza recursos y consultas de catálogo y carrito`.
- La documentación de Fase 2 se guarda en un commit local separado.

## 10. Resumen para defenderlo oralmente

Las optimizaciones de datos se hacen en SQL porque el servidor puede filtrar, contar y agregar sin transferir colecciones completas a la aplicación. La lectura por lote reduce el patrón N+1 del carrito. La huella de contenido en URLs permite cachear recursos estáticos por un año: si el archivo cambia, también cambia la URL y el navegador pide la versión nueva. En la portada, un CSS pequeño mantiene el primer pantallazo visible mientras se descargan las hojas completas; el nonce mantiene esa regla compatible con CSP.

La medición muestra qué se logró y qué falta: 73 a 83, sin bloqueo de render, pero bajo la meta de 90 por la carga restante de tipografías/recursos estáticos y por variación de laboratorio. Las pruebas usan SQL real desechable y flujos reales en navegador, pero no simulan una infraestructura productiva.

Preguntas previsibles: ¿por qué no cargar todos los productos para contar? ¿Cómo evita la huella de URL servir CSS viejo? ¿Qué garantiza la compresión con CSP y `noscript`? ¿Por qué Lighthouse no es garantía de rendimiento productivo? ¿Qué faltaría validar con un SMTP y proveedor de pagos reales?
