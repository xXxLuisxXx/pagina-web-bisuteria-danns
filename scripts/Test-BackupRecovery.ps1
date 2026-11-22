#requires -Version 7.0
[CmdletBinding()]
param([string]$EvidenceDirectory = (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Bisuteria/BackupAudit'))
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'Backup.Common.psm1') -Force
New-PrivateBackupLogDirectory $EvidenceDirectory
$sourceName = 'BisuteriaAudit_' + [Guid]::NewGuid().ToString('N')
$targetName = 'BisuteriaAudit_' + [Guid]::NewGuid().ToString('N')
$source = ConvertTo-SqlIdentifier $sourceName
$target = ConvertTo-SqlIdentifier $targetName
$connection = $null
try {
    $connection = Open-BackupConnection
    $configuration = Invoke-BackupQuery $connection "SELECT CONVERT(nvarchar(4000), SERVERPROPERTY('InstanceDefaultBackupPath')) AS BackupPath, CONVERT(nvarchar(128), SERVERPROPERTY('Edition')) AS Edition;"
    $backupDirectory = [string]$configuration.Rows[0].BackupPath
    if ([string]::IsNullOrWhiteSpace($backupDirectory)) { throw 'SQL no declara un directorio predeterminado de respaldo.' }
    Assert-BackupPathOutsideRepository $backupDirectory
    [void](Invoke-BackupQuery $connection "CREATE DATABASE $source;")
    # Todas las filas son ficticias. No se consultan otras bases de la instancia.
    [void](Invoke-BackupQuery $connection "USE $source;
        CREATE TABLE dbo.RecoveryProducts (Id int PRIMARY KEY, Stock int NOT NULL CHECK(Stock >= 0));
        CREATE TABLE dbo.RecoveryOrders (Id int PRIMARY KEY, ProductId int NOT NULL REFERENCES dbo.RecoveryProducts(Id), Total decimal(18,2) NOT NULL);
        CREATE TABLE dbo.RecoveryPayments (Id int PRIMARY KEY, OrderId int NOT NULL REFERENCES dbo.RecoveryOrders(Id), Amount decimal(18,2) NOT NULL);
        INSERT dbo.RecoveryProducts VALUES (1, 7);
        INSERT dbo.RecoveryOrders VALUES (1, 1, 40.00);
        INSERT dbo.RecoveryPayments VALUES (1, 1, 20.00);")
    [void](Invoke-BackupQuery $connection 'USE master;')
    $manifest = & (Join-Path $PSScriptRoot 'Backup-Database.ps1') -DatabaseName $sourceName -ServerBackupDirectory $backupDirectory -AllowUnencryptedAuditBackup -CopyOnly -LogDirectory $EvidenceDirectory
    $restore = & (Join-Path $PSScriptRoot 'Restore-AuditDatabase.ps1') -BackupFile $manifest.file -SourceDatabaseName $sourceName -TargetDatabaseName $targetName -LogDirectory $EvidenceDirectory
    $rows = Invoke-BackupQuery $connection "SELECT p.Stock, o.Total, pay.Amount, o.Total-pay.Amount AS Balance FROM $target.dbo.RecoveryProducts p JOIN $target.dbo.RecoveryOrders o ON o.ProductId=p.Id JOIN $target.dbo.RecoveryPayments pay ON pay.OrderId=o.Id;"
    if ($rows.Rows.Count -ne 1 -or $rows.Rows[0].Stock -ne 7 -or $rows.Rows[0].Total -ne 40 -or $rows.Rows[0].Amount -ne 20 -or $rows.Rows[0].Balance -ne 20) {
        throw 'Los datos restaurados no coinciden con el seed ficticio.'
    }
    $replacementRejected = $false
    try { & (Join-Path $PSScriptRoot 'Restore-AuditDatabase.ps1') -BackupFile $manifest.file -SourceDatabaseName $sourceName -TargetDatabaseName $targetName -LogDirectory $EvidenceDirectory | Out-Null }
    catch { $replacementRejected = $true }
    if (-not $replacementRejected) { throw 'No se rechazó el destino existente.' }
    $result = [ordered]@{
        utc=[DateTime]::UtcNow.ToString('o'); edition=[string]$configuration.Rows[0].Edition;
        source=$sourceName; target=$targetName; fullBackup=$true; checksum=$true; verifyOnly=$true;
        restored=$restore.restored; checkDb=$restore.checkDb; seedDataVerified=$true; existingTargetRejected=$true;
        encrypted=$manifest.encrypted; encryptionScope='AES_256 preparado; excepción sin cifrado solo para datos ficticios de esta prueba';
        stock=7; total=40; paid=20; balance=20; backupFile=$manifest.file; sha256=$manifest.sha256
    }
    $result | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $EvidenceDirectory 'recovery-result.json') -Encoding utf8
    [pscustomobject]$result
} finally {
    if ($null -ne $connection) {
        # Eliminar únicamente las dos bases temporales creadas por esta ejecución.
        try {
            [void](Invoke-BackupQuery $connection 'USE master;')
            foreach ($databaseName in @($sourceName, $targetName)) {
                if ($databaseName -notmatch '^BisuteriaAudit_[0-9a-f]{32}$') { throw 'Se rechazó una limpieza fuera del laboratorio.' }
                $identifier = ConvertTo-SqlIdentifier $databaseName
                [void](Invoke-BackupQuery $connection "IF DB_ID(@database) IS NOT NULL BEGIN ALTER DATABASE $identifier SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE $identifier; END;" @{database=$databaseName})
            }
        } finally { $connection.Dispose() }
    }
}
