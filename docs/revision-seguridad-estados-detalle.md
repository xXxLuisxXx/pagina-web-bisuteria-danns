# Revisión defensiva y estados de pedidos

Alcance: revisión del código de autenticación, autorización por permisos, rutas privadas de pedidos y comprobantes, servicio de pedidos, pagos, transiciones, cola durable y auditoría. Esta nota complementa el informe general; los resultados de ejecución se registran allí después de la verificación integrada. No se consultaron datos reales del negocio ni se añadieron paquetes o migraciones.

## Hallazgos corregidos

| Hallazgo concreto | Causa | Corrección |
| --- | --- | --- |
| El Operator podía obtener contacto y dirección de otro comprador por rutas públicas. | `/Order/Details` y `/Checkout/Confirmation` consideraban suficiente `Orders.View`, permiso que también recibe Operator, y devolvían la vista completa. | Si el acceso depende de permisos administrativos, ambas rutas redirigen al detalle del panel. Ese controlador aplica enmascarado para Operator y registra el acceso de Owner/Developer. El comprador y el poseedor del enlace privado conservan su acceso. |
| La lista de pedidos mostraba nombre/correo al Operator aunque el detalle los ocultara. | La lista rendereaba el DTO sin enmascarar y permitía buscar por datos del cliente. | Se aplica el mismo enmascarado a la lista. La búsqueda de roles sin lectura de PII solo compara el número de pedido, evitando también inferir contactos mediante coincidencias. Las lecturas de Owner/Developer se auditan con metadatos y sin copiar contactos al log. |
| La búsqueda global exponía otra vía de búsqueda por correo/nombre y etiquetas con el cliente. | Un servicio separado consultaba pedidos por `Admin.Search` sin comprobar `Orders.View`. | La ruta exige también `Orders.View` para incluir pedidos, limita Operator a número de pedido y proyecta etiquetas sin nombres. Las consultas de Owner/Developer se auditan sin guardar el término buscado. Los productos requieren `Products.Manage` o `Inventory.Adjust`, y sus enlaces apuntan a la pantalla autorizada correspondiente. Las búsquedas inválidas responden HTTP 400. |
| El dashboard mostraba nombres de clientes al Operator. | El DTO de pedidos recientes contenía nombres y la caché no distinguía el acceso a PII. | El servidor proyecta nombres solo para Owner/Developer con `Orders.View`. La caché separa variantes con/sin nombres y evita mutaciones de objetos compartidos. Las notificaciones siempre solicitan la variante sin nombres; su HTML muestra alertas agregadas por permiso. Se auditan las lecturas privilegiadas. |
| Reenviar `Paid` tras registrar abono y saldo duplicaba los importes históricos. | El servicio recorría las dos filas de pago existentes y sustituía el importe de cada una por el total. | Un estado de pago ya registrado retorna sin mutaciones; conserva montos, fechas y filas de abono/saldo, y no genera nuevas notificaciones. La transacción serializable existente también protege esta comprobación en reintentos concurrentes. |
| El panel mostraba deuda del 50% en pedidos pagados o reembolsados. | La vista calculaba siempre `Total - Deposit` sin consultar el estado financiero. | Se muestra total para pendiente/fallido, saldo después del abono y cero para pagado, reembolsado o cancelado. |
| Las páginas privadas del comprador no declaraban `no-store`. | La política solo estaba aplicada a la confirmación y al panel. | Lista y detalle del comprador declaran `ResponseCache(NoStore=true)`; la confirmación aplica esa política también a respuestas de acceso denegado o redirección. |

## Estados existentes y transiciones

El estado operativo y el financiero son campos diferentes. `Paid` no es un estado operativo del pedido.

| Origen operativo | Destino permitido | Condición financiera |
| --- | --- | --- |
| Pending | Confirmed | PartiallyPaid o Paid. El registro de PartiallyPaid confirma automáticamente un pedido Pending. |
| Confirmed | Preparing | PartiallyPaid o Paid. |
| Preparing | Ready | PartiallyPaid o Paid. |
| Ready | Shipped | PartiallyPaid o Paid. |
| Shipped | Delivered | Se conserva la regla existente; no exige Paid. |
| Pending, Confirmed, Preparing o Ready | Cancelled | No puede estar Paid ni PartiallyPaid; antes debe registrarse el reembolso real cuando corresponda. |
| Cualquiera | Mismo estado | Permite actualizar notas sin reponer inventario otra vez. |
| Delivered o Cancelled | Otro estado operativo | No permitido. |

| Estado financiero | Destinos permitidos |
| --- | --- |
| Pending | Paid, PartiallyPaid o Failed. |
| Failed | Pending, PartiallyPaid o Paid. |
| PartiallyPaid | Paid o Refunded. |
| Paid | Refunded. |
| Refunded | Solo el mismo estado. |

Las transiciones financieras no se permiten en pedidos cancelados. No se puede registrar Paid/PartiallyPaid mientras el envío está pendiente de cotización. Las repeticiones de estado son idempotentes y no vuelven a crear ni recalcular pagos.

La entrega puede cerrar operativamente aunque el estado financiero aún no sea Paid: así lo define la regla y una regresión histórica de este repositorio. No se cambió esa regla sin decisión comercial. El panel expone el saldo real para permitir reconciliar esos casos. Registrar Refunded describe un reembolso operado y verificado por la tienda; el código no ejecuta una devolución bancaria automática.

## Comprobaciones defensivas del código existente

- Identity aplica política de 12 caracteres, rechazo de contraseñas comunes, bloqueo por intentos y validación del security stamp/usuario activo. Cookies de autenticación y sesión usan `Secure`, `HttpOnly` y `SameSite=Lax`; las sesiones privilegiadas vencen en 30 minutos sin renovación. Las acciones sensibles tienen reautenticación.
- El manejador de permisos consulta concesiones vigentes desde SQL y aplica techo de privilegios por rol. Operator no recibe permisos de pagos o comprobantes; Owner y Developer tienen funciones distintas. Las acciones mutables utilizan antiforgery global y autorización en servidor.
- El servicio de pedidos relee precios, categorías, inventario, personalización, cupón y tarifas dentro de la transacción. No usa el precio o envío que declara el navegador como importe definitivo. El índice único del token de checkout y las transacciones serializables protegen reenvíos y reservas de stock.
- Los repositorios EF generan consultas parametrizadas. El SQL directo revisado para cambio de cuentas usa una instrucción estática de `sp_getapplock`, sin concatenar entradas. No se encontró activación de `EnableSensitiveDataLogging` en el código.
- Los comprobantes se guardan fuera de `wwwroot`, con identificadores generados y límites de tamaño/píxeles. El servicio exige propiedad del pedido o token secreto de invitado. La descarga valida pedido y comprobante, exige permisos para personal y utiliza `no-store`, sandbox y `nosniff`. Los PDF se descargan como archivo; se rechazan contenido activo, cifrado y objetos comprimidos no inspeccionables.
- Cargar un comprobante mantiene Pending: recibirlo no confirma pago. La revisión autorizada aprueba el abono y actualiza el pedido dentro de una transacción; el reenvío de una revisión ya aplicada se rechaza.
- Cambios operativos/financieros y notificaciones de negocio se persisten juntos en la outbox SQL; la entrega SMTP ocurre posteriormente con reintentos acotados. Las trazas de ejecución revisadas no registran formularios, contraseñas ni cuerpos de correo. Los metadatos de auditoría de lectura no copian nombres, direcciones o correos.
- Producción exige HTTPS público, hosts configurados, almacenamiento persistente de claves, sesión SQL y migraciones controladas. La disponibilidad, cifrado en reposo, acceso al volumen de claves/comprobantes y políticas de logs deben verificarse en el alojamiento real.

## Pruebas añadidas

La versión inicial de `tests/Bisuteria.Tests/SecurityAndPaymentClosureTests.cs` incluía 11 casos. El agente principal los ejecutó junto a cuatro regresiones del carrito: 15 aprobadas; después la suite integrada aprobó 321 casos, sin fallidos ni omitidos. La revisión adicional extiende la teoría de roles a búsqueda global y dashboard con caché calentada por Owner, y añade un caso que retira y restaura temporalmente `Orders.View`: ahora hay 12 casos en el archivo. La ejecución integrada final aprobó los 322 casos de la solución, sin fallidos ni omitidos, incluyendo estas extensiones. Todas las pruebas utilizan exclusivamente `AuditFactory`, bases temporales `BisuteriaAudit_<GUID>` y datos ficticios.

## Archivos de esta revisión

- `src/Bisuteria.Application/Interfaces/IOrderService.cs`
- `src/Bisuteria.Application/Services/OrderService.cs`
- `src/Bisuteria.Web/Controllers/OrderController.cs`
- `src/Bisuteria.Web/Controllers/CheckoutController.cs`
- `src/Bisuteria.Web/Areas/Admin/Controllers/OrdersController.cs`
- `src/Bisuteria.Web/Areas/Admin/Views/Orders/Index.cshtml`
- `src/Bisuteria.Web/Areas/Admin/Views/Orders/Details.cshtml`
- `src/Bisuteria.Application/Interfaces/IAdminService.cs`
- `src/Bisuteria.Infrastructure/Services/AdminService.cs`
- `src/Bisuteria.Infrastructure/Services/AdminSearch.cs`
- `src/Bisuteria.Infrastructure/Services/AdminDashboard.cs`
- `src/Bisuteria.Web/Areas/Admin/Controllers/SearchController.cs`
- `src/Bisuteria.Web/Areas/Admin/Controllers/DashboardController.cs`
- `src/Bisuteria.Web/ViewComponents/AdminNotificationsViewComponent.cs`
- `tests/Bisuteria.Tests/SecurityAndPaymentClosureTests.cs`
- Este documento.

## Límites y pendientes

El proyecto admite y valida PDF subidos como comprobantes y permite descargarlos privadamente; no se encontró un generador propio de recibos PDF o de facturación fiscal. SMTP, transferencias y reembolsos reales se verifican externamente. Esta revisión es defensiva y local, no certifica ausencia de vulnerabilidades, cumplimiento legal ni comportamiento bajo carga productiva. El informe general debe incluir resultados de dependencias, suite y navegador ejecutados por el agente principal.
