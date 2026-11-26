# Implementación del carrito flotante y centro de notificaciones

Rama: `codex/revision-integral-2026-11-17`.

Implementación iniciada el 23 de noviembre de 2026. Revisión de cierre: 26 de noviembre de 2026, hora de Guayaquil. Este documento registra la implementación y la verificación local, junto a los límites del futuro despliegue.

## 1. Diagnóstico inicial

La revisión parte del cierre anterior en `81c7457`, conservando sus cambios y commits. El catálogo ya agregaba productos mediante Fetch sin redirigir al carrito, validaba existencias en servidor y reconocía reintentos de la misma acción. Existía un contador en el encabezado, pero faltaba el acceso flotante solicitado y la sincronización de todos los indicadores.

El sistema tenía una cola SQL de correo y avisos administrativos. Esos componentes no eran una bandeja privada para clientes: faltaban una entidad persistente, estado de lectura, campana, historial personal y detalle de transferencia vinculado al pedido. La arquitectura continúa siendo ASP.NET Core MVC sobre .NET 10, con Domain, Application, Infrastructure y Web.

## 2. Carrito flotante

El layout público incluye una columna fija de accesos en la esquina inferior derecha. El carrito está inmediatamente encima de WhatsApp cuando la tienda tiene ese contacto configurado; si no lo tiene, el acceso al carrito sigue disponible. Ambos usan forma circular y el carrito conserva negro/dorado. El tamaño es 58 px en escritorio y 50 px en pantallas de hasta 991,98 px, con separación de 12/10 px y consideración del área segura del dispositivo.

El encabezado y el flotante utilizan los mismos atributos de sincronización. La respuesta de agregar actualiza ambos indicadores y sus etiquetas accesibles. Al actualizar cantidades, eliminar artículos o completar checkout, la siguiente vista contiene la cantidad calculada desde la sesión del servidor. `BroadcastChannel` comunica señales de invalidación: otra pestaña vuelve a consultar al servidor, sin aplicar un número recibido que podría estar desactualizado. El contador inicial renderizado por el servidor se aplica solo a la pestaña local. Al recuperar foco, visibilidad o una página desde la caché del navegador, se refresca el contador con una separación mínima entre consultas.

Se conserva la sesión y la lógica existente de carrito. Las tarjetas mantienen Fetch, antiforgery, clave de acción, bloqueo mientras hay una solicitud pendiente y navegación voluntaria hacia `/Cart`. No se crea otro carrito ni un almacenamiento paralelo de productos en el navegador.

El posicionamiento examina controles e importes visibles y elige entre posiciones verticales acotadas para reducir solapamientos, mediante clases CSS compatibles con CSP. El footer reserva espacio y los detalles de notificación en móvil dejan un carril lateral. Los accesos se ocultan mientras un modal bloquea la página. El movimiento de interacción respeta `prefers-reduced-motion`.

El nuevo contador flotante utiliza Poppins 500, un peso ya cargado por la portada, en lugar de solicitar otra fuente de peso 700 solo para ese indicador móvil. También se igualó el aro decorativo interior del CSS crítico a los 165 px que ya tenía la hoja final en móvil: se evita su cambio inicial de tamaño sin modificar el diseño final, el monograma ni la tipografía de la tienda.

## 3. Centro de notificaciones

La campana se incorpora junto al perfil en el encabezado de usuarios autenticados. Presenta el contador sin leer, últimas cinco notificaciones y acceso a **Mis notificaciones**. La página de historial muestra 20 registros por página, ordenados por fecha e identificador descendentes, con estados de lectura diferenciados, fecha/hora de Guayaquil, estado vacío y vínculos al detalle.

| Ruta | Responsabilidad |
| --- | --- |
| `GET /Notifications` | Historial privado paginado. |
| `GET /Notifications/Details/{id}` | Mensaje histórico y estado actual del pedido propio. |
| `GET /Notifications/Count` | Contador de avisos sin leer. |
| `GET /Notifications/Recent` | Contador y hasta cinco avisos breves para la campana. |
| `POST /Notifications/MarkRead` | Marcar una notificación propia como leída. |
| `POST /Notifications/MarkAllRead` | Marcar las pendientes del cliente como leídas. |

Los POST tienen antiforgery y conservan una alternativa de formulario tradicional. Abrir un detalle por GET no modifica el estado de lectura. El marcado individual es idempotente y conserva la primera fecha de lectura; el marcado global solo afecta las pendientes del usuario actual.

El contador inicial se obtiene en servidor. Después se consulta cada 60 segundos mientras la pestaña es visible; la lista reciente se carga al abrir la campana. Hay control de lecturas superpuestas, escrituras en cola, estados de carga y errores de conexión. Tanto el carrito como las notificaciones usan revisiones locales para descartar respuestas GET que quedaron obsoletas frente a una escritura; los POST de cada flujo se procesan en cola. Los datos del historial no se guardan en `localStorage` ni se emiten por el canal entre pestañas del carrito. La navegación por teclado y el menú aprovechan los componentes existentes.

## 4. Integración con pedidos y pagos

La detección de acontecimientos utiliza el `ChangeTracker` de `AppDbContext`, junto a la infraestructura existente de correo. Las entidades de notificación se agregan antes de la persistencia final y se guardan con los cambios de negocio; las consultas de otros clientes solo pueden ver las filas una vez confirmada la transacción. Las operaciones de compra, pagos y revisión conservan la unidad de trabajo serializable y su estrategia de reintentos. Esto aprovecha la atomicidad de EF Core y las transacciones existentes, en lugar de intentar publicar un aviso después mediante una operación independiente. [Documentación oficial de transacciones EF Core](https://learn.microsoft.com/en-us/ef/core/saving/transactions).

```mermaid
flowchart TD
    A[Operación autorizada] --> B[Transacción de la unidad de trabajo]
    B --> C[Cambios de pedido, pago e inventario]
    C --> D[Detectar acontecimientos y deduplicar EventKey]
    D --> E[Guardar cambios y notificaciones]
    E --> F{Commit}
    F -->|Correcto| G[Operación e historial visibles juntos]
    F -->|Fallo| H[Rollback sin publicar las filas]
    H --> I[Reintento: volver a leer el estado]
    I --> B
```

| Acontecimiento | Avisos internos |
| --- | --- |
| Pedido registrado por una cuenta existente | Pedido registrado; transferencia pendiente si ese es el método elegido. |
| Envío/cotización confirmado o actualizado | Cotización disponible con los importes confirmados. |
| Comprobante nuevo | Comprobante recibido y comprobante pendiente de revisión, como acontecimientos distintos. |
| Revisión autorizada del comprobante | Aprobado o rechazado; el rechazo conserva la observación dirigida al cliente. |
| Abono confirmado | Abono confirmado, saldo pendiente y confirmación operativa cuando corresponde. |
| Pago completo o reembolso registrado | Pago completo confirmado o reembolso registrado. |
| Cambio operativo | Confirmado, en preparación, listo, enviado, entregado o cancelado. |

Las claves de acontecimiento utilizan número de pedido, tipo y, cuando corresponde, identificador de almacenamiento del comprobante o importes y marca de actualización de la cotización. Esta marca permite conservar una secuencia legítima de recotización 2,50 → 3,00 → 2,50, sin confundirla con un reenvío de la misma operación. `ConfirmShippingAsync` retorna antes de guardar si el costo y total ya confirmados son idénticos: conserva `UpdatedAt`, la auditoría y la identidad del acontecimiento. La consulta de claves persistidas y el seguimiento local evitan volver a agregar el mismo acontecimiento. El índice único actúa como defensa de integridad adicional. Si una escritura falla antes de completarse, los avisos generados todavía pendientes se reconstruyen con los valores actuales en el siguiente intento del contexto. La estrategia de la unidad de trabajo vuelve a cargar el estado al reintentar una transacción.

Los invitados conservan sus canales actuales; no tienen bandeja interna. Un identificador legado sin una cuenta Identity existente tampoco produce avisos con una FK inválida. La migración no inventa ni reconstruye notificaciones históricas de pedidos anteriores.

El mensaje conserva los importes del acontecimiento. El detalle distingue ese mensaje de un bloque llamado **Estado actual del pedido**, calculado a partir del pedido persistido: unidades, subtotal, descuento, envío, total, abono, monto por pagar, saldo y estados. Los datos bancarios actuales se obtienen de `SiteSetting` únicamente en el detalle privado de una transferencia. Los recientes no entregan esos datos.

Si falta cotizar el envío, se muestra total parcial y se impide presentar un monto definitivo de transferencia. Al confirmar el abono se muestra el saldo restante; un pedido pagado, reembolsado o cancelado presenta cero por pagar. La pantalla diferencia el saldo actual del saldo que quedaría después de confirmar el abono. El vínculo para enviar comprobante utiliza la función ya existente y solo aparece cuando se cumplen sus condiciones. El contacto de WhatsApp también reutiliza el canal del pedido existente.

Recibir un archivo mantiene el pago pendiente. La notificación no confirma dinero recibido ni cambia las reglas de preparación, permisos de revisión o estados del pedido.

## 5. Base de datos y persistencia

La migración aditiva es `20261124022351_AddCustomerNotifications`. Su `Up` crea la tabla e índices; conserva las entidades, columnas y datos anteriores. La reversión descendente está bloqueada para no eliminar el historial automáticamente. `Address` se mantiene.

| Campo | Uso |
| --- | --- |
| `Id` | Identificador entero generado por SQL Server. |
| `UserId` | Propietario de la bandeja, relacionado con Identity. |
| `OrderId` | Pedido relacionado. |
| `Title`, `Message`, `Type` | Título, mensaje del acontecimiento y tipo estable. |
| `EventKey` | Identidad del acontecimiento para deduplicación. |
| `CreatedAt`, `UpdatedAt` | Marcas de tiempo heredadas de la entidad base. |
| `IsRead`, `ReadAtUtc` | Estado de lectura y primera fecha de lectura. |

Hay FK a `AspNetUsers` y `Orders` con eliminación `NoAction`; una restricción mantiene coherentes `IsRead` y `ReadAtUtc`. Los índices son: único por `UserId/EventKey`, listado por `UserId/CreatedAt/Id`, pendientes por `UserId/IsRead/CreatedAt/Id` y relación por `OrderId`. El uso de índices compuestos y únicos sigue las capacidades del proveedor relacional descritas por Microsoft. [Documentación oficial de índices EF Core](https://learn.microsoft.com/en-us/ef/core/modeling/indexes).

La lectura usa proyecciones y paginación; el contador consulta únicamente las pendientes del propietario. Marcar leído se realiza con una actualización condicional, sin cargar toda la bandeja, y no cambia de nuevo la fecha en un reenvío.

Cerrar sesión o perder el estado del proceso web no borra la tabla. La persistencia se comprueba con nuevas consultas y scopes; un reinicio físico del alojamiento todavía debe verificarse en su entorno. La eliminación autorizada de una cuenta es distinta: retira únicamente sus avisos privados dentro de la transacción existente y preserva los pedidos anonimizados.

Los respaldos completos de SQL incluyen esta tabla junto a pedidos, usuarios y configuración; no hay un almacén adicional de notificaciones que respaldar. Se conserva la estrategia de [respaldo y recuperación](respaldo-recuperacion.md). Antes de instalar, generar y revisar el SQL idempotente, probarlo en una base Audit, disponer de un respaldo verificado y aplicar el cambio mediante el paso controlado del alojamiento. No se aplicó la migración a la base del negocio. [Documentación oficial de aplicación de migraciones EF Core](https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/applying).

## 6. Seguridad defensiva

- El controlador exige autenticación y toma el identificador de los claims; no acepta un `UserId` del navegador para seleccionar otra bandeja.
- Todas las consultas y cambios filtran tanto el propietario de la notificación como el del pedido. Owner, Developer y Operator no reciben una excepción para abrir notificaciones ajenas.
- Las rutas privadas usan `no-store`; el detalle también declara `no-referrer` y las páginas se marcan `noindex, nofollow`.
- Los POST tienen antiforgery, validan identificadores y preservan el control de peticiones existente. Marcar leído no altera pedidos ni pagos.
- Los recientes limitan mensajes a 180 caracteres y cinco registros; no incluyen información bancaria. El detalle revalida la propiedad del pedido antes de leer su configuración de pago.
- Razor y `textContent` representan los mensajes como texto. Los scripts externos y los estilos respetan la CSP actual.
- No se añadieron credenciales, cuentas bancarias o contactos reales al repositorio. Se usan `SiteSetting` y configuración privada.

Las funciones administrativas de revisión y cambios de estado conservan sus permisos. Una cuenta de cliente no puede confirmar su propio abono mediante la bandeja.

## 7. Archivos modificados

| Grupo | Archivos principales |
| --- | --- |
| Domain | `CustomerNotification.cs`, `CustomerNotificationTypes.cs`. |
| Application | `ICustomerNotificationService.cs`, `CustomerNotificationDtos.cs`, `Services/OrderService.cs` para conservar fecha y auditoría en un reenvío de cotización sin cambios. |
| Persistencia | `AppDbContext.cs`, `CustomerNotificationEvents.cs`, `OutboxEvents.cs`, `CustomerNotificationService.cs`, registro DI, migración, Designer y snapshot. |
| Web | `NotificationsController.cs`, `CustomerNotificationViewModels.cs`, vistas `Notifications/Index` y `Details`, `_CustomerNotificationBell.cshtml`, `_Layout.cshtml`, `_HomeCriticalStyles.cshtml`. |
| Carrito e interfaz | `CartController.cs`, `site.js`, `cart-add.js`, `storefront-actions.js`, `storefront-actions.css`, `customer-notifications.js`, `customer-notifications.css`. |
| Privacidad de cuenta | `Areas/Admin/Controllers/UsersController.cs`, para integrar la eliminación de avisos del cliente con el flujo autorizado. |
| Pruebas | `CustomerNotificationEventTests.cs`, `CustomerNotificationPersistenceTests.cs`, `CustomerNotificationWebTests.cs`, `FloatingCartTests.cs`, `BrowserAuditTests.cs`, `browser-audit.cjs`. |
| Documentación | README y este informe. |

Las rutas de cada capa se conservan bajo `src/Bisuteria.*`; las pruebas de integración están en `tests/Bisuteria.Tests`. No se añadieron paquetes de ejecución para estas funcionalidades.

## 8. Herramientas utilizadas

Se utilizaron subagentes coordinados, terminal PowerShell, búsquedas y revisión de diffs, .NET/EF Core, xUnit y SQL Server temporal, Git y consultas a documentación primaria. La navegación automatizada utiliza Kestrel HTTPS real, Playwright y axe; Lighthouse se mantiene en la auditoría completa. Se reutilizaron Fetch, Bootstrap e Identity existentes, con los datos ficticios de la fixture.

## 9. Trabajo de cada subagente

| Agente | Responsabilidad |
| --- | --- |
| `notif_store` | Entidad, DTOs, contrato, servicio de lectura/marcado, configuración EF, migración y pruebas de persistencia/privacidad; revisión independiente final de IDOR, antiforgery, transacción y acontecimientos que identificó bordes adicionales. |
| `notif_events` | Generación transaccional de acontecimientos, tipos, deduplicación y regresiones de pedidos/pagos/comprobantes; redacción de este informe y bloque README. |
| `notif_ui` | Centro MVC, campana, detalle financiero, scripts/estilos de bandeja y regresiones HTTP; revisión y corrección de carreras de contadores y del menú móvil. |
| Agente principal | Carrito flotante, sincronización, integración de las piezas, revisión de resultados, correcciones, navegador completo, documentación de cierre y commits. |

El principal revisa el resultado de cada área antes del cierre. Las verificaciones finales no se dan por hechas al terminar una tarea de subagente.

## 10. Resultados de las pruebas

Resultado parcial confirmado: **31 pruebas rápidas aprobadas, 0 fallidas y 0 omitidas**, incluida la auditoría rápida de navegador, en `audit/test-results/notifications-quick.trx`. Una ejecución anterior de regresiones conservada en `notifications-regressions.trx` tuvo 29 aprobadas y una diferencia de respuesta esperada 400/404 en una entrada inválida; la corrida rápida posterior pasó. No se oculta ese intento anterior ni se utiliza como cierre final.

La selección cubre importes del servidor, saldo, espera de cotización, reenvíos, cambios operativos, comprobantes pendientes y revisados, rollback, concurrencia, pertenencia de bandeja, marcado de lectura, índices/restricción de lectura, eliminación autorizada de cuenta y sincronización del carrito.

| Verificación final | Resultado |
| --- | --- |
| Restore/build Release | Restore correcto; compilación Release con 0 errores y 0 advertencias. |
| Suite completa con navegador | **351 aprobadas, 0 fallidas y 0 omitidas**, duración 7 min 13 s; `audit/test-results/carrito-notificaciones-final.trx`. |
| Modelo/migración y SQL generado | Sin cambios pendientes del modelo; SQL idempotente aditivo revisado en `audit/carrito-notificaciones/customer-notifications.sql`, sin aplicar a la base del negocio. Las fixtures aplican las migraciones en sus bases Audit. |
| Navegador después de los ajustes finales de CSS | 1 prueba aprobada, 0 fallidas/omitidas, duración 5 min 7 s; `audit/test-results/carrito-notificaciones-browser-assets.trx`. Se recompiló Razor en Release antes de esta corrida. |
| Axe, flujos y enlaces de la corrida completa | 132 inspecciones de ruta/ancho, 12 flujos aprobados, 132 enlaces sin errores y 0 violaciones axe. 159 capturas PNG generadas en esta corrida, incluidos temas oscuros y flujos. |
| Lighthouse móvil | Rendimiento **81**, accesibilidad **100**, buenas prácticas **100** y SEO **100**; sin error de ejecución. |
| Sintaxis JavaScript y `git diff --check` de cierre | Sin errores en los cuatro scripts modificados y en `browser-audit.cjs`; diff sin errores de formato. |
| Concurrencia del carrito en Node | Seis comprobaciones aprobadas sobre los scripts reales con Fetch retenido: descartar GET antiguo, bloquear lecturas durante POST, devolver Promise, invalidación entre pestañas, SSR sin difusión y recuperación tras POST fallido. Evidencia en `audit/js/cart-count-race.cjs`. |
| Dependencias NuGet/npm | Auditoría online realizada el 26 de noviembre de 2026, con la escalación necesaria: sin vulnerabilidades conocidas reportadas; no se añadieron paquetes. |

El 26 de noviembre pasó además una selección de navegador de un caso para el menú móvil, con capturas a 360 × 640 y 1366 px y cierre por Escape. Una selección posterior de ocho regresiones registró siete aprobadas y una fallida al revelar que repetir una cotización sin cambios modificaba `UpdatedAt`; se corrigió con el retorno previo a la escritura y la suite completa posterior aprobó esa regresión.

La primera ejecución completa tuvo 350 aprobadas y un fallo de infraestructura: Edge 158 abrió DevTools, pero no escribió el mensaje que esperaba `chrome-launcher` en stderr. Se comprobó el arranque con un puerto local explícito y se corrigió la auditoría; la repetición completa aprobó sus 351 casos. También se detectaron 13 consultas de enlaces privados realizadas después de cerrar su contexto: el verificador ahora conserva la sesión hasta terminar y convierte cualquier excepción de enlace en fallo. La comprobación dirigida posterior a este último ajuste se registra en la tabla de cierre.

Las pruebas emplean exclusivamente `AuditFactory`, bases `BisuteriaAudit_<GUID>`, identidades ficticias y correo simulado. El primer intento completo y su reporte se conservan en `audit/carrito-notificaciones/tests-first-full.trx` y `browser-first-full.json`. No se reemplaza la medición histórica por un resultado nuevo inventado.

La suite completa pasó antes del ajuste final de CSS crítico y peso del badge; después se recompiló y se repitió la auditoría completa de navegador, incluidas las nuevas aserciones de tamaño inicial del aro. No se cambiaron reglas de negocio tras la suite completa. El resumen verificable de ambas ejecuciones está en `audit/carrito-notificaciones/verification-final.json`.

| Métrica Lighthouse | Referencia anterior | Cierre actual |
| --- | ---: | ---: |
| Rendimiento | 84 | 81 |
| FCP | 3.247 ms | 3.457 ms |
| LCP | 3.446 ms | 3.683 ms |
| TBT | 0 ms | 0 ms |
| CLS | 0,01220 | 0,00581 |
| Speed Index | 3.713 ms | 4.348 ms |
| Transferencia total | 262.379 bytes | 266.818 bytes |

La referencia usa Edge 157 y el cierre Edge 158, ambos con Lighthouse 13.5.0. Dos mediciones previas al ajuste visual final dieron 78 y 85; se conserva la última medición completa de 81, sin escoger el mejor puntaje. La comparación no es un experimento controlado y no demuestra rendimiento idéntico. El cierre mantiene TBT en cero, reduce el CLS respecto a la referencia y agrega 4.439 bytes de transferencia. Ya no solicita la fuente Poppins 700 adicional que se detectó en la medición intermedia. Las fuentes externas y la red siguen influyendo en el primer renderizado.

El detector geométrico conserva 28 candidatos correspondientes al botón de búsqueda situado dentro del área reservada de su campo. Se revisaron como disposición existente; no corresponden a los accesos flotantes. No se registraron controles cubiertos por WhatsApp en las páginas inspeccionadas. La prueba de primer renderizado confirmó el aro interior a 165 px en 360 px y a 220 px en 768/1366 px sin hojas externas.

Comandos de cierre utilizados desde la raíz:

```powershell
dotnet restore Bisuteria.slnx --ignore-failed-sources -m:1 -nr:false
dotnet build Bisuteria.slnx -c Release --no-restore -m:1 -nr:false /p:UseSharedCompilation=false
$env:DataProtection__KeysPath = Join-Path (Get-Location) 'audit/test-keys'
$env:BROWSER_AUDIT = '1'
$env:BROWSER_AUDIT_PHASE = 'after'
dotnet test Bisuteria.slnx -c Release --no-build --no-restore -m:1 -nr:false
node --check tests/visual/browser-audit.cjs
```

La repetición posterior de navegador utilizó el filtro `FullyQualifiedName~BrowserFlowsAndAccessibilityUseDisposableDatabase`. La ejecución necesitó comunicación de testhost/Playwright fuera del sandbox; mantuvo las restricciones de bases Audit y datos ficticios.

## 11. Evidencias visuales

Las evidencias son locales y están ignoradas por Git bajo `audit/browser/after/`.

- [Reporte de navegador](../audit/browser/after/report.json).
- [Campana móvil](../audit/browser/after/notification-menu-360.png) y [escritorio](../audit/browser/after/notification-menu-1366.png).
- [Bandeja móvil](../audit/browser/after/notifications-360.png) y [modo oscuro](../audit/browser/after/notifications-360-dark.png).
- [Transferencia pendiente](../audit/browser/after/notification-transfer-360.png) y [pago completo](../audit/browser/after/notification-paid-360.png).
- [Todas leídas](../audit/browser/after/notifications-all-read.png).
- [Catálogo con carrito flotante](../audit/browser/after/catalog-add-360.png).
- [Lighthouse JSON](../audit/browser/after/lighthouse-mobile.json) y [HTML](../audit/browser/after/lighthouse-mobile.html).

Las evidencias enlazadas se regeneraron en la corrida final del 26 de noviembre. No se utilizaron datos reales de clientes para producirlas. Son artefactos locales; al clonar el repositorio deben regenerarse con la auditoría.

## 12. Commits realizados

| Commit local | Contenido |
| --- | --- |
| `bf3731f` | Agrega notificaciones persistentes de pedidos y pagos: entidad, migración, eventos, privacidad y regresiones SQL. |
| `1ed512f` | Integra carrito flotante y bandeja privada de clientes: interfaz, sincronización y auditoría de navegador. |
| `Corrige auditoría y documenta carrito y notificaciones` | Comprobación estricta de enlaces privados y cierre documental en README y este informe; su identificador se obtiene en `git log -3 --oneline`. |

Se preserva `81c7457` y todo su historial anterior. Los commits son locales; no se ejecutó `push`.

## 13. Problemas detectados y corregidos

- Un contador identificado por un solo `id` no servía para encabezado y flotante; ahora ambos comparten la función de sincronización y etiquetas accesibles.
- El WhatsApp móvil anterior estaba en el flujo de la página. La columna nueva recupera los dos accesos circulares persistentes y contempla controles, importes y espacio de footer.
- Los avisos por correo existentes no permitían una bandeja privada persistente; se creó una entidad con propietario, lectura y relaciones.
- Repetir actualizaciones no debe duplicar el historial; las claves de acontecimiento, la consulta de existentes, el seguimiento local y el índice único actúan conjuntamente.
- Una FK nueva de notificaciones impedía borrar una cuenta por el flujo autorizado anterior; la eliminación se integró en su transacción sin borrar los pedidos conservados.
- Datos históricos con un identificador sin una cuenta Identity no deben romper nuevas compras o avisos: se omiten como destinatarios de bandeja interna.
- La pantalla evita confundir los importes históricos del acontecimiento con los saldos actuales, y evita pedir una transferencia definitiva cuando falta la cotización.
- Una cancelación con envío todavía sin cotizar debe mostrar cero por pagar, sin invitar a esperar una transferencia; se corrigió también el mensaje histórico de ese caso.
- La deduplicación de cotizaciones ya distingue una recotización legítima que regresa a un valor anterior de un reenvío. Se corrigió además el cambio de `UpdatedAt` y auditoría en una cotización sin cambios. Las regresiones existentes se extendieron para esos bordes.
- La consulta de respaldo del pedido para eventos de comprobantes incluye `DeliveryMethod`, evitando describir un retiro como envío.
- Se identificaron carreras entre una lectura de contador y una adición posterior, además de difundir un contador SSR antiguo a otras pestañas. La revisión de respuestas GET y las colas de POST protegen ambos flujos; el canal entre pestañas invalida el dato en lugar de propagar un conteo. La suite aprobó las regresiones con respuestas retenidas.
- Lighthouse dependía de un mensaje de arranque que Edge no emitía; el puerto explícito permite comprobar su disponibilidad sin leer ese mensaje y el navegador temporal se cierra en `finally`.
- El comprobador de enlaces retenía sesiones ya cerradas y solo registraba excepciones; ahora mantiene el contexto privado hasta revisar sus enlaces y las excepciones hacen fallar la auditoría.
- El CSS crítico previo dejaba el aro interior a 220 px en móvil y la hoja diferida lo reducía a 165 px. Se igualó al tamaño final existente y se amplió la prueba con las hojas externas bloqueadas. El badge nuevo además reutiliza Poppins 500 para evitar la descarga adicional de 700.
- Las entradas inválidas y las consultas de otra bandeja se revisaron con regresiones HTTP; la corrida rápida posterior al ajuste pasó sus 31 casos.

## 14. Pendientes y límites

La implementación y las comprobaciones locales quedaron completadas con los resultados anteriores. No se publicó el código ni se aplicaron cambios a la base del negocio.

La instalación real requiere aplicar la migración revisada, respaldos verificados, HTTPS y el entorno privado del alojamiento. Se debe comprobar el reinicio físico del sitio y la restauración del conjunto SQL/archivos en preproducción. Las notificaciones internas no dependen de entrega SMTP; SMTP real y conciliación bancaria conservan sus verificaciones externas pendientes.

La actualización automática es periódica y no promete entrega instantánea. El repositorio mantiene la limitación existente de coordinación del carrito por instancia: varias instancias requieren afinidad o bloqueo distribuido, además de claves compartidas y límites de peticiones apropiados. Las auditorías automatizadas no sustituyen dispositivos físicos, lectores de pantalla ni una prueba de carga del hosting.

Para defender la implementación: el servidor conserva la autoridad sobre precios, estados y permisos; el aviso y el cambio de negocio se confirman juntos; la clave identifica un acontecimiento y evita repetirlo; la lectura depende del propietario, no del rol administrativo; el mensaje conserva la historia mientras el bloque financiero muestra la situación actual. La revisión local de respuestas impide que un GET lento deshaga visualmente una escritura ya confirmada.

Preguntas de defensa oral: ¿por qué guardar aviso y pedido en una sola transacción?, ¿qué diferencia hay entre reenviar una cotización y volver a cotizar al mismo precio?, ¿por qué una señal entre pestañas debe volver al servidor?, ¿cómo se demuestra que un administrador no puede leer otra bandeja?, ¿qué diferencia hay entre el mensaje histórico y el saldo actual? Las respuestas deben apoyarse en las restricciones SQL, filtros de propietario, revisiones de solicitudes y pruebas registradas, sin afirmar verificaciones externas pendientes.
