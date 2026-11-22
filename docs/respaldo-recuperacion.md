# Respaldo y recuperación de Bisutería Danns

Este procedimiento prepara SQL Server para copias verificadas y restauración aislada. La prueba ejecutada utilizó dos bases nuevas `BisuteriaAudit_<GUID>` y datos ficticios. No se respaldó ni se restauró la base del negocio.

## Herramientas incluidas

| Script | Responsabilidad |
| --- | --- |
| `scripts/Backup-Database.ps1` | Backup Full, Differential o Log; CHECKSUM, STOP_ON_ERROR, compresión configurable, AES_256, VERIFYONLY y manifiesto. |
| `scripts/Restore-AuditDatabase.ps1` | Restaura un backup completo a un nombre Audit GUID nuevo, cambia rutas mediante MOVE y ejecuta DBCC CHECKDB. Rechaza un destino existente y nunca usa REPLACE. |
| `scripts/Test-BackupRecovery.ps1` | Crea exclusivamente dos bases Audit, verifica stock, pedido, pago y saldo ficticios después de restaurar, comprueba rechazo de sobrescritura y limpia solo esas dos bases. |
| `scripts/Test-BackupPaths.ps1` | Verifica las guardas de directorios y ACL exclusivamente sobre carpetas ficticias temporales, sin conexión SQL. |
| `scripts/Backup.Common.psm1` | Conexión privada, parámetros SQL, rutas fuera del repositorio, ACL del registro y códigos de error sin datos privados. |

Se requiere PowerShell 7 en un host Windows con `System.Data.SqlClient`, incluido en el entorno verificado. No se añadió una dependencia a la aplicación. El script de restauración asume rutas Windows del servidor SQL y no incluye restauración automática de FILESTREAM ni cadenas de diferenciales/logs.

## Política propuesta

La operación del hosting debe confirmar estos objetivos y los permisos disponibles antes de activar los trabajos. No se modificó el modelo de recuperación de ninguna base existente.

| Copia | Frecuencia inicial | Retención propuesta | Condición |
| --- | --- | --- | --- |
| Full SQL | Diaria y antes de migraciones | 14 diarias, 8 semanales y 12 mensuales | Copia completa normal como base de diferenciales; COPY_ONLY para copia extraordinaria previa a despliegue. |
| Diferencial SQL | Cada 4 horas | Conservar junto al Full correspondiente durante 14 días | Requiere un Full normal previo; no mezclar con COPY_ONLY como base. |
| Log SQL | Cada 15 minutos | Al menos 14 días junto a su cadena completa | Solo con FULL/BULK_LOGGED y cadena de log correctamente establecida por el DBA. No cambiar SIMPLE automáticamente. |
| Imágenes, comprobantes y claves | Diaria y antes de despliegues | Mismas ventanas que SQL | Snapshot coherente con la base y almacenamiento cifrado. |
| Ensayo de restauración | Semanal y después de un cambio de proveedor/esquema | Guardar acta sin datos personales | DBCC CHECKDB y flujos funcionales en una base aislada. |

Objetivos de referencia: RPO de 15 minutos si la cadena de logs funciona y RTO inicial de 4 horas, sujeto a una prueba cronometrada en el hosting. Son objetivos propuestos, no garantías comprobadas por la prueba local. Sin log backups el RPO real es el intervalo de la última copia completa/diferencial.

La retención debe ejecutarse desde la política del almacén protegido o un trabajo del DBA. No eliminar un Full mientras algún diferencial/log retenido dependa de él. Mantener al menos una cadena restaurada con éxito y una copia externa antes de retirar archivos. Los scripts entregados no borran respaldos automáticamente: la purga y el almacenamiento externo requieren conocer la cadena, el proveedor y la confirmación de copia externa. No hay tarea programada instalada en este equipo.

## Protección y permisos

- SQL guarda la base completa: usuarios/clientes, catálogo, inventario, pedidos/cotizaciones, pagos/abonos, metadatos de comprobantes, configuración, permisos y cola de correo. Un archivo `.bak` contiene información privada aunque su nombre sea genérico.
- La cuenta de respaldo necesita `BACKUP DATABASE` y, para log, los permisos apropiados. La cuenta de la aplicación no debe recibir permisos de restaurar o administrar backups. La cuenta que restaura en laboratorio requiere permisos de crear base y acceso al certificado; mantenerla separada de la cuenta web.
- La identidad del servicio SQL necesita escribir en el directorio de backups. El operador y el almacén externo necesitan acceso restringido; no conceder acceso anónimo o a todos los usuarios. SQL crea el archivo en su servidor: `ServerBackupDirectory` no es una ruta del navegador ni necesariamente del host PowerShell.
- Los scripts rechazan rutas de copias/registros dentro del repositorio. Antes de restringir la ACL de registros se rechazan raíces de volumen/recurso compartido, reparse points en el destino o sus ascendientes y carpetas existentes ajenas al sistema. Solo se marca una carpeta nueva/vacía o una carpeta cuyos archivos sean artefactos anteriores reconocidos y verificables; posteriormente se comprueba su marca `.bisuteria-backup-directory.json`. En Windows esa carpeta se restringe al usuario ejecutor, SYSTEM y Administradores, sin herencia. Los manifiestos incluyen nombres de base, tipo y resultado, nunca filas ni cadenas de conexión.
- Las excepciones SQL se registran por número, sin imprimir mensajes SQL que puedan contener datos. La programación debe alertar cuando el proceso termine con código distinto de cero o no aparezca un evento `verified` en su ventana.
- Una copia externa debe viajar por canal cifrado y permanecer cifrada, con cuenta de servicio y acceso auditado. Aplicar regla 3-2-1 y protección contra borrado cuando el proveedor la ofrezca. Ni las copias externas ni su acceso se configuraron en esta revisión.

## Cifrado y claves

El backup de una base real requiere `-EncryptionCertificate`; el script emite `ENCRYPTION (ALGORITHM = AES_256, SERVER CERTIFICATE = ...)` y confirma `KeyAlgorithm` al leer el encabezado. No hay fallback silencioso sin cifrado. La excepción `-AllowUnencryptedAuditBackup` solo acepta nombres `BisuteriaAudit_` con 32 hexadecimales y existe para el laboratorio ficticio.

El DBA debe crear el certificado con clave privada protegida por la master key en `master`, exportar certificado y clave privada a un destino separado, cifrar esa exportación con una contraseña de un gestor de secretos y probar su importación en otra instancia. No guardar esas claves junto a los `.bak`; sin ellas un respaldo cifrado no es restaurable. El script no crea ni exporta claves ni modifica `master`.

Documentación primaria: [cifrado de backups SQL Server](https://learn.microsoft.com/en-us/sql/relational-databases/backup-restore/backup-encryption), [checksums en backup/restauración](https://learn.microsoft.com/en-us/sql/relational-databases/backup-restore/enable-or-disable-backup-checksums-during-backup-or-restore-sql-server), [creación de backup cifrado](https://learn.microsoft.com/en-us/sql/relational-databases/backup-restore/create-an-encrypted-backup).

La instancia local verificada no tiene una master key de respaldo provisionada. No se creó en esta revisión para mantener las escrituras de prueba limitadas a bases Audit. **AES_256 está preparado y exigido para copias reales, pero su creación/exportación/importación no fue ejecutada ni certificada aquí.**

## Archivos que SQL no cubre

| Recurso | Ubicación/configuración | Recuperación |
| --- | --- | --- |
| Imágenes cargadas | `wwwroot/img/uploads` | Copia privada cifrada coherente con los metadatos SQL; verificar imágenes después de restaurar. |
| Comprobantes originales | `PaymentProofs:StoragePath` o `App_Data/PaymentProofs` | Respaldo privado cifrado; nunca publicar dentro del directorio web. Conservar identificadores y permisos originales. |
| Claves de Data Protection | `DataProtection:KeysPath` | Preservar claves y protección del host/certificado que las protege; perderlas puede invalidar cookies y tokens. No copiarlas a un entorno no autorizado. |
| Secretos de configuración | Gestor de secretos/variables del hosting | Recuperación controlada por operador; no volcar variables a archivos ni Git. |

Para coherencia entre SQL y archivos, usar un snapshot del volumen y la base con el mecanismo del proveedor o pausar brevemente las escrituras durante la captura. Una copia de carpetas mientras se suben comprobantes no garantiza coherencia. El despliegue debe acordar esa ventana y verificar todos los archivos referenciados. No se recopilaron archivos reales en esta prueba.

## Ejecución y automatización

La variable privada `BISUTERIA_BACKUP_CONNECTION` se obtiene del gestor de secretos o del entorno de la cuenta de servicio. El script fuerza `Initial Catalog=master` y no escribe esa conexión en la salida. En producción usar cifrado de conexión y certificado SQL válido (`TrustServerCertificate=false`). La autenticación integrada evita guardar una contraseña SQL cuando el alojamiento la soporta.

Ejemplo de copia después de provisionar certificado y directorio privado (valores de entorno, sin credenciales):

```powershell
pwsh -NoProfile -File ./scripts/Backup-Database.ps1 `
  -DatabaseName $env:BISUTERIA_BACKUP_DATABASE `
  -ServerBackupDirectory $env:BISUTERIA_BACKUP_DIRECTORY `
  -EncryptionCertificate $env:BISUTERIA_BACKUP_CERTIFICATE
```

Preparar un trabajo diario del Programador de tareas de Windows a las 02:00 con ese comando, ejecutado por una cuenta de servicio con acceso privado a la variable de conexión; configurar impedir instancias paralelas, reintentos limitados y alerta ante error. SQL Agent puede programar la misma tarea donde esté disponible; Express necesita el scheduler externo. Nunca poner contraseñas en argumentos de un proceso o en la definición de la tarea. Programar por separado diferenciales (`-BackupType Differential`) y logs (`-BackupType Log`) solo después de validar la cadena. El registro `backup-events.jsonl` y los manifiestos permiten monitorear cada ejecución; la alerta externa queda pendiente del servicio elegido.

## Recuperación y migraciones

1. Conservar la copia y manifiesto originales. Validar tamaño/hash si está disponible y `RESTORE VERIFYONLY WITH CHECKSUM`; no confundirlo con una restauración funcional. El SHA-256 del manifiesto es opcional cuando el host PowerShell puede leer el `.bak`; SQL CHECKSUM/VERIFYONLY se exigen siempre.
2. En una instancia privada, importar el certificado y su clave privada desde su almacén separado si la copia está cifrada. Asegurar una versión SQL compatible y acceso a las rutas de datos.
3. Para un Full, ejecutar `Restore-AuditDatabase.ps1 -BackupFile <ruta-absoluta> -SourceDatabaseName <origen>`. El destino se genera como Audit GUID nuevo; el script rechaza sobrescritura, restaura con MOVE y corre DBCC CHECKDB. Los respaldos de bases reales solo se ensayan en un entorno autorizado y protegido porque contienen datos reales.
4. Si se necesita recuperación a un instante, el DBA debe restaurar Full con NORECOVERY, diferencial correcto, secuencia de logs y STOPAT, luego RECOVERY. El script aislado entregado solo acepta un Full único y rechaza diferenciales/logs sueltos. No puede perderse ningún eslabón de la cadena.
5. Restituir imágenes/comprobantes y claves coherentes, mantener SMTP/salidas externas desactivados y comprobar salud, importes, stock, clientes, pedidos, estados y acceso a archivos antes del cambio de tráfico.
6. Antes de migrar producción: generar y revisar SQL idempotente, crear backup COPY_ONLY verificado, probar migración en una copia temporal, conservar el artefacto anterior y acordar qué ocurre con pedidos recibidos durante una recuperación. No ejecutar migraciones descendentes ni restaurar sobre producción como reacción automática.
7. Un reemplazo productivo requiere un procedimiento del operador: ventana, respaldo del estado actual, conciliación de pedidos posteriores, comunicación y cambio de destino. Este script nunca ejecuta `WITH REPLACE` ni fuerza conexiones de una base real.

## Resultado real del laboratorio

El 22 de noviembre de 2026 se ejecutó `scripts/Test-BackupRecovery.ps1` en SQL Server 17.0.1155.3, Enterprise Developer Edition. Se verificó:

- Full COPY_ONLY con CHECKSUM y compresión: correcto.
- RESTORE VERIFYONLY con CHECKSUM: correcto.
- RESTORE con MOVE a otro `BisuteriaAudit_<GUID>`: correcto.
- DBCC CHECKDB: correcto, sin incidencias.
- Datos ficticios restaurados: stock 7, total 40, pago 20 y saldo 20.
- Segundo intento al mismo destino: rechazado; no sobrescribió la base.
- Limpieza: solo las dos bases Audit creadas por el ensayo. El `.bak` ficticio se conserva en el directorio protegido de SQL, fuera de Git.

El archivo SQL del servidor no era legible por el proceso PowerShell debido a sus ACL: el hash local SHA-256 quedó nulo. No se debilitaron permisos para leerlo. SQL comprobó el checksum y la restauración real, y la prueba verificó sus filas.

La evidencia privada se encuentra en `%LOCALAPPDATA%/Bisuteria/BackupAudit/recovery-result.json`, junto al manifiesto y eventos. Una copia saneada del resultado queda localmente en `audit/backup/recovery-result.json` (ignorada por Git). La prueba usó la excepción explícita sin cifrado para datos ficticios; quedan pendientes el ciclo de certificado/cifrado, otro servidor, respaldo de archivos, política de retención externa, alertas y restauración de una cadena Full/Differential/Log del alojamiento.

La revisión posterior de seguridad del directorio ejecutó `Test-BackupPaths.ps1`: ocho comprobaciones aprobadas (raíz rechazada, carpeta ajena rechazada, ACL ajena intacta, ausencia de marca en carpeta ajena, creación de marca nueva, reutilización de carpeta marcada, reconocimiento de eventos anteriores y rechazo de junction en ascendientes). La evidencia está en `audit/backup/path-guard-tests.json`. No fue necesario repetir la operación SQL para comprobar esas guardas.
