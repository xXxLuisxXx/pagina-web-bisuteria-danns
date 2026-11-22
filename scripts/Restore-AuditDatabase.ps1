#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$BackupFile,
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$SourceDatabaseName,
    [ValidatePattern('^BisuteriaAudit_[0-9a-f]{32}$')][string]$TargetDatabaseName = ('BisuteriaAudit_' + [Guid]::NewGuid().ToString('N')),
    [string]$LogDirectory = (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Bisuteria/BackupLogs')
)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'Backup.Common.psm1') -Force
Assert-BackupPathOutsideRepository $BackupFile
New-PrivateBackupLogDirectory $LogDirectory
$target = ConvertTo-SqlIdentifier $TargetDatabaseName
if ($SourceDatabaseName -eq $TargetDatabaseName) { throw 'La restauración debe tener otro nombre y nunca reemplazar el origen.' }
$connection = $null
$runId = [Guid]::NewGuid().ToString('N')
try {
    $connection = Open-BackupConnection
    $exists = Invoke-BackupQuery $connection 'SELECT name FROM sys.databases WHERE name = @database;' @{database=$TargetDatabaseName}
    if ($exists.Rows.Count -ne 0) { throw 'El destino ya existe. Elige un nuevo GUID; no se permite reemplazar bases.' }
    [void](Invoke-BackupQuery $connection 'RESTORE VERIFYONLY FROM DISK = @file WITH CHECKSUM, STOP_ON_ERROR;' @{file=$BackupFile})
    $header = Invoke-BackupQuery $connection 'RESTORE HEADERONLY FROM DISK = @file;' @{file=$BackupFile}
    if ($header.Rows.Count -ne 1 -or $header.Rows[0].BackupType -ne 1 -or
        $header.Rows[0].DatabaseName -ne $SourceDatabaseName -or -not $header.Rows[0].HasBackupChecksums -or $header.Rows[0].IsDamaged) {
        throw 'Se requiere un respaldo completo único, con checksum y del origen indicado.'
    }
    $paths = Invoke-BackupQuery $connection "SELECT CONVERT(nvarchar(4000), SERVERPROPERTY('InstanceDefaultDataPath')) AS DataPath, CONVERT(nvarchar(4000), SERVERPROPERTY('InstanceDefaultLogPath')) AS LogPath;"
    $files = Invoke-BackupQuery $connection 'RESTORE FILELISTONLY FROM DISK = @file;' @{file=$BackupFile}
    $parameters = @{file=$BackupFile}
    $moves = @()
    $index = 0
    foreach ($file in $files.Rows) {
        if ($file.Type -notin @('D','L')) { throw 'Este procedimiento no restaura contenedores FILESTREAM u otros tipos.' }
        $root = if ($file.Type -eq 'L') { [string]$paths.Rows[0].LogPath } else { [string]$paths.Rows[0].DataPath }
        if ([string]::IsNullOrWhiteSpace($root)) { throw 'SQL Server no devuelve su directorio de datos/log.' }
        $extension = if ($file.Type -eq 'L') { '.ldf' } elseif ($index -eq 0) { '.mdf' } else { '.ndf' }
        $parameters['logical'+$index] = [string]$file.LogicalName
        $parameters['physical'+$index] = Join-Path $root ($TargetDatabaseName + '_' + $index + $extension)
        $moves += "MOVE @logical$index TO @physical$index"
        $index++
    }
    Write-BackupEvent $LogDirectory @{runId=$runId; operation='restore-audit'; status='started'; database=$TargetDatabaseName}
    [void](Invoke-BackupQuery $connection ("RESTORE DATABASE $target FROM DISK = @file WITH RECOVERY, CHECKSUM, STOP_ON_ERROR, " + ($moves -join ', ') + ';') $parameters)
    $integrity = Invoke-BackupQuery $connection "DBCC CHECKDB ($target) WITH NO_INFOMSGS, ALL_ERRORMSGS, MAXDOP = 1;"
    if ($integrity.Rows.Count -gt 0) { throw 'DBCC CHECKDB devolvió incidencias en la base temporal restaurada.' }
    Write-BackupEvent $LogDirectory @{runId=$runId; operation='restore-audit'; status='checked'; database=$TargetDatabaseName}
    [pscustomobject]@{database=$TargetDatabaseName; source=$SourceDatabaseName; restored=$true; checkDb=$true; runId=$runId}
} catch {
    $code = Get-BackupErrorCode $_
    Write-BackupEvent $LogDirectory @{runId=$runId; operation='restore-audit'; status='failed'; code=$code}
    throw "La restauración aislada falló ($code). No se reemplazó ninguna base existente. Revisa el destino temporal antes de reintentar con otro GUID."
} finally { if ($null -ne $connection) { $connection.Dispose() } }
