#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$DatabaseName,
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$ServerBackupDirectory,
    [ValidateSet('Full', 'Differential', 'Log')][string]$BackupType = 'Full',
    [string]$EncryptionCertificate,
    [switch]$AllowUnencryptedAuditBackup,
    [switch]$CopyOnly,
    [switch]$DisableCompression,
    [string]$LogDirectory = (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Bisuteria/BackupLogs')
)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'Backup.Common.psm1') -Force
Assert-BackupPathOutsideRepository $ServerBackupDirectory
New-PrivateBackupLogDirectory $LogDirectory
$database = ConvertTo-SqlIdentifier $DatabaseName
if ($DatabaseName -in @('master', 'model', 'msdb', 'tempdb')) { throw 'Este procedimiento solo admite bases de la aplicación.' }
if ($AllowUnencryptedAuditBackup -and $DatabaseName -notmatch '^BisuteriaAudit_[0-9a-f]{32}$') {
    throw 'La excepción sin cifrado solo admite bases temporales BisuteriaAudit_<GUID>.'
}
if ([string]::IsNullOrWhiteSpace($EncryptionCertificate) -and -not $AllowUnencryptedAuditBackup) {
    throw 'El respaldo requiere un certificado de cifrado; no se permite degradar a texto plano.'
}
if ($BackupType -eq 'Differential' -and $CopyOnly) { throw 'COPY_ONLY no es válido con un diferencial.' }
$connection = $null
$runId = [Guid]::NewGuid().ToString('N')
try {
    $connection = Open-BackupConnection
    $exists = Invoke-BackupQuery $connection 'SELECT name FROM sys.databases WHERE name = @database AND state = 0;' @{database = $DatabaseName}
    if ($exists.Rows.Count -ne 1) { throw 'La base solicitada no existe o no está ONLINE.' }
    $safeName = $DatabaseName -replace '[^A-Za-z0-9_-]', '_'
    $file = Join-Path $ServerBackupDirectory ($safeName + '_' + $BackupType + '_' + [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ') + '_' + $runId + '.bak')
    $options = @('CHECKSUM', 'STOP_ON_ERROR')
    if (-not $DisableCompression) { $options += 'COMPRESSION' }
    if ($CopyOnly) { $options += 'COPY_ONLY' }
    if ($BackupType -eq 'Differential') { $options += 'DIFFERENTIAL' }
    if (-not [string]::IsNullOrWhiteSpace($EncryptionCertificate)) {
        $certificate = ConvertTo-SqlIdentifier $EncryptionCertificate
        $cert = Invoke-BackupQuery $connection 'SELECT name FROM sys.certificates WHERE name = @certificate AND pvt_key_encryption_type = ''MK'';' @{certificate = $EncryptionCertificate}
        if ($cert.Rows.Count -ne 1) { throw 'El certificado debe existir en master y tener su clave privada protegida por la master key.' }
        $options += "ENCRYPTION (ALGORITHM = AES_256, SERVER CERTIFICATE = $certificate)"
    }
    Write-BackupEvent $LogDirectory @{runId=$runId; operation='backup'; status='started'; database=$DatabaseName; type=$BackupType}
    $kind = if ($BackupType -eq 'Log') { 'LOG' } else { 'DATABASE' }
    $sql = "BACKUP $kind $database TO DISK = @file WITH " + ($options -join ', ') + ';'
    [void](Invoke-BackupQuery $connection $sql @{file=$file})
    [void](Invoke-BackupQuery $connection 'RESTORE VERIFYONLY FROM DISK = @file WITH CHECKSUM, STOP_ON_ERROR;' @{file=$file})
    $header = Invoke-BackupQuery $connection 'RESTORE HEADERONLY FROM DISK = @file;' @{file=$file}
    $row = $header.Rows[0]
    if (-not $row.HasBackupChecksums -or $row.IsDamaged -or $row.DatabaseName -ne $DatabaseName) { throw 'El encabezado del respaldo no superó la validación.' }
    if ($EncryptionCertificate -and $row.KeyAlgorithm -ne 'AES_256') { throw 'No se confirmó el cifrado AES_256.' }
    $manifest = [ordered]@{
        runId=$runId; database=$DatabaseName; type=$BackupType; file=$file;
        completedUtc=[DateTime]::UtcNow.ToString('o'); checksum=$true; verifyOnly=$true;
        encrypted=($row.KeyAlgorithm -eq 'AES_256'); keyAlgorithm=[string]$row.KeyAlgorithm;
        copyOnly=[bool]$CopyOnly; restoreTested=$false; sha256=$null
    }
    # El servidor puede ser remoto o mantener el archivo inaccesible al proceso de automatización.
    try {
        if (Test-Path -LiteralPath $file -PathType Leaf) { $manifest.sha256=(Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash }
    } catch [UnauthorizedAccessException] { $manifest.sha256 = $null }
    $manifest | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $LogDirectory ($runId + '.manifest.json')) -Encoding utf8
    Write-BackupEvent $LogDirectory @{runId=$runId; operation='backup'; status='verified'; database=$DatabaseName; type=$BackupType; encrypted=$manifest.encrypted}
    [pscustomobject]$manifest
} catch {
    $code = Get-BackupErrorCode $_
    Write-BackupEvent $LogDirectory @{runId=$runId; operation='backup'; status='failed'; code=$code}
    throw "El respaldo falló ($code). Revisa permisos, edición SQL y configuración con el operador; no se registraron credenciales ni datos de clientes."
} finally { if ($null -ne $connection) { $connection.Dispose() } }
