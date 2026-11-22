Set-StrictMode -Version Latest

function Assert-BackupPathOutsideRepository {
    param([Parameter(Mandatory)][string]$Path)
    if (-not [IO.Path]::IsPathFullyQualified($Path)) { throw 'La ruta debe ser absoluta.' }
    $repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..')).TrimEnd([IO.Path]::DirectorySeparatorChar)
    $target = [IO.Path]::GetFullPath($Path)
    if ($target.Equals($repository, [StringComparison]::OrdinalIgnoreCase) -or
        $target.StartsWith($repository + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Los respaldos, claves y registros deben guardarse fuera del repositorio.'
    }
}

function Open-BackupConnection {
    if ([string]::IsNullOrWhiteSpace($env:BISUTERIA_BACKUP_CONNECTION)) {
        throw 'Configura BISUTERIA_BACKUP_CONNECTION en el entorno privado del proceso.'
    }
    $builder = [System.Data.SqlClient.SqlConnectionStringBuilder]::new($env:BISUTERIA_BACKUP_CONNECTION)
    $builder['Initial Catalog'] = 'master'
    $builder['Persist Security Info'] = $false
    $builder['Application Name'] = 'BisuteriaBackup'
    $connection = [System.Data.SqlClient.SqlConnection]::new($builder.ConnectionString)
    $connection.Open()
    return $connection
}

function Invoke-BackupQuery {
    param([Parameter(Mandatory)]$Connection, [Parameter(Mandatory)][string]$Sql, [hashtable]$Parameters = @{})
    $command = $Connection.CreateCommand()
    try {
        $command.CommandText = $Sql
        $command.CommandTimeout = 3600
        foreach ($name in $Parameters.Keys) {
            $value = [string]$Parameters[$name]
            $parameter = $command.Parameters.Add('@' + $name, [System.Data.SqlDbType]::NVarChar, -1)
            $parameter.Value = $value
        }
        $reader = $command.ExecuteReader()
        try {
            $table = [System.Data.DataTable]::new()
            $table.Load($reader)
            Write-Output -NoEnumerate $table
        } finally { $reader.Dispose() }
    } finally { $command.Dispose() }
}

function ConvertTo-SqlIdentifier {
    param([Parameter(Mandatory)][string]$Value)
    if ($Value.Length -gt 128 -or $Value -match '[\x00-\x1f]') { throw 'Identificador SQL inválido.' }
    return '[' + $Value.Replace(']', ']]') + ']'
}

function New-PrivateBackupLogDirectory {
    param([Parameter(Mandatory)][string]$Path)
    Assert-BackupPathOutsideRepository $Path
    $Path = [IO.Path]::GetFullPath($Path)
    if ($Path.TrimEnd([IO.Path]::DirectorySeparatorChar).Equals(
            [IO.Path]::GetPathRoot($Path).TrimEnd([IO.Path]::DirectorySeparatorChar), [StringComparison]::OrdinalIgnoreCase)) {
        throw 'El directorio de registros no puede ser una raíz de volumen o recurso compartido.'
    }
    # No seguir junctions/symlinks, ni siquiera en los directorios ascendientes.
    $ancestor = [IO.DirectoryInfo]::new($Path)
    while ($null -ne $ancestor) {
        if ($ancestor.Exists -and ($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'El directorio de registros no puede atravesar reparse points.'
        }
        $ancestor = $ancestor.Parent
    }
    if ([IO.File]::Exists($Path)) { throw 'La ruta de registros pertenece a un archivo.' }
    $markerPath = Join-Path $Path '.bisuteria-backup-directory.json'
    if ([IO.Directory]::Exists($Path)) {
        $entries = @(Get-ChildItem -LiteralPath $Path -Force)
        if (@($entries | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }).Count -gt 0) {
            throw 'No se admiten reparse points dentro del directorio de registros.'
        }
        if ([IO.File]::Exists($markerPath)) {
            try {
                $marker = Get-Content -Raw -LiteralPath $markerPath | ConvertFrom-Json
                if ($marker.application -ne 'BisuteriaBackup' -or $marker.schema -ne 1) { throw 'Marca no válida.' }
            } catch { throw 'El directorio contiene una marca de propiedad no válida.' }
        } elseif ($entries.Count -gt 0) {
            # Compatibilidad con ejecuciones anteriores: todos los archivos deben ser
            # artefactos reconocidos y debe existir un evento o manifiesto verificable.
            $owned = $false
            foreach ($entry in $entries) {
                if ($entry.PSIsContainer -or ($entry.Name -ne 'backup-events.jsonl' -and
                    $entry.Name -ne 'recovery-result.json' -and $entry.Name -notmatch '^[0-9a-f]{32}\.manifest\.json$')) {
                    throw 'El directorio existente contiene archivos ajenos al sistema de respaldos.'
                }
                try {
                    if ($entry.Name -eq 'backup-events.jsonl') {
                        $event = Get-Content -LiteralPath $entry.FullName -TotalCount 1 | ConvertFrom-Json
                        if ($event.operation -in @('backup', 'restore-audit') -and $event.runId -match '^[0-9a-f]{32}$') { $owned = $true }
                    } elseif ($entry.Name -match '\.manifest\.json$') {
                        $manifest = Get-Content -Raw -LiteralPath $entry.FullName | ConvertFrom-Json
                        if ($manifest.runId -match '^[0-9a-f]{32}$' -and $manifest.verifyOnly -eq $true) { $owned = $true }
                    }
                } catch { throw 'No se pudo validar la propiedad del directorio de registros.' }
            }
            if (-not $owned) { throw 'El directorio existente no tiene una marca o registros de respaldo válidos.' }
        }
    }
    [void][IO.Directory]::CreateDirectory($Path)
    if (-not [IO.File]::Exists($markerPath)) {
        $marker = @{ application='BisuteriaBackup'; schema=1; createdUtc=[DateTime]::UtcNow.ToString('o') } | ConvertTo-Json -Compress
        $stream = [IO.File]::Open($markerPath, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
        try {
            $bytes = [Text.Encoding]::UTF8.GetBytes($marker)
            $stream.Write($bytes, 0, $bytes.Length)
        } finally { $stream.Dispose() }
    }
    if ($IsWindows) {
        # Los registros contienen solo metadatos; aun así se limita su acceso.
        $directory = [IO.DirectoryInfo]::new($Path)
        $acl = [IO.FileSystemAclExtensions]::GetAccessControl($directory, [Security.AccessControl.AccessControlSections]::Access)
        $acl.SetAccessRuleProtection($true, $false)
        foreach ($rule in @($acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]))) { [void]$acl.RemoveAccessRuleSpecific($rule) }
        foreach ($sid in @([Security.Principal.WindowsIdentity]::GetCurrent().User,
                [Security.Principal.SecurityIdentifier]::new('S-1-5-18'),
                [Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'))) {
            $rule = [Security.AccessControl.FileSystemAccessRule]::new($sid, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow')
            $acl.AddAccessRule($rule)
        }
        [IO.FileSystemAclExtensions]::SetAccessControl($directory, $acl)
    }
}

function Write-BackupEvent {
    param([Parameter(Mandatory)][string]$LogDirectory, [Parameter(Mandatory)][hashtable]$Event)
    $record = @{ utc = [DateTime]::UtcNow.ToString('o') }
    foreach ($key in $Event.Keys) { $record[$key] = $Event[$key] }
    $record | ConvertTo-Json -Compress -Depth 5 | Add-Content -LiteralPath (Join-Path $LogDirectory 'backup-events.jsonl') -Encoding utf8
}

function Get-BackupErrorCode {
    param($ErrorRecord)
    $errorException = $ErrorRecord.Exception
    while ($null -ne $errorException) {
        if ($errorException -is [System.Data.SqlClient.SqlException]) { return 'SQL_' + $errorException.Number }
        $errorException = $errorException.InnerException
    }
    return $ErrorRecord.Exception.GetType().Name
}

Export-ModuleMember -Function Assert-BackupPathOutsideRepository, Open-BackupConnection, Invoke-BackupQuery, ConvertTo-SqlIdentifier, New-PrivateBackupLogDirectory, Write-BackupEvent, Get-BackupErrorCode
