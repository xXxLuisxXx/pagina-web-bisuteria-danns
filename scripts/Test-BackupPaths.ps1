#requires -Version 7.0
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'Backup.Common.psm1') -Force
$temporaryRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$probe = Join-Path $temporaryRoot ('BisuteriaBackupPaths_' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($probe)
$result = [ordered]@{}
try {
    $rootRejected = $false
    try { New-PrivateBackupLogDirectory ([IO.Path]::GetPathRoot($probe)) } catch { $rootRejected = $true }
    $result.volumeRootRejected = $rootRejected

    $foreign = Join-Path $probe 'foreign'
    [void][IO.Directory]::CreateDirectory($foreign)
    [IO.File]::WriteAllText((Join-Path $foreign 'unrelated.txt'), 'Contenido ficticio ajeno a respaldos.')
    $before = if ($IsWindows) { (Get-Acl -LiteralPath $foreign).Sddl } else { $null }
    $foreignRejected = $false
    try { New-PrivateBackupLogDirectory $foreign } catch { $foreignRejected = $true }
    $result.foreignDirectoryRejected = $foreignRejected
    $result.foreignAclUnchanged = (-not $IsWindows) -or ($before -eq (Get-Acl -LiteralPath $foreign).Sddl)
    $result.foreignMarkerAbsent = -not [IO.File]::Exists((Join-Path $foreign '.bisuteria-backup-directory.json'))

    $private = Join-Path $probe 'private'
    New-PrivateBackupLogDirectory $private
    $result.newDirectoryMarked = [IO.File]::Exists((Join-Path $private '.bisuteria-backup-directory.json'))
    New-PrivateBackupLogDirectory $private
    $result.markedDirectoryReusable = $true

    $legacy = Join-Path $probe 'legacy'
    [void][IO.Directory]::CreateDirectory($legacy)
    @{ operation='backup'; runId=[Guid]::NewGuid().ToString('N'); status='verified' } | ConvertTo-Json -Compress |
        Set-Content -LiteralPath (Join-Path $legacy 'backup-events.jsonl') -Encoding utf8
    New-PrivateBackupLogDirectory $legacy
    $result.legacyDirectoryRecognized = [IO.File]::Exists((Join-Path $legacy '.bisuteria-backup-directory.json'))

    if ($IsWindows) {
        $junction = Join-Path $probe 'junction'
        New-Item -ItemType Junction -Path $junction -Target $foreign | Out-Null
        $junctionRejected = $false
        try { New-PrivateBackupLogDirectory (Join-Path $junction 'child') } catch { $junctionRejected = $true }
        $result.junctionAncestorRejected = $junctionRejected
        Remove-Item -LiteralPath $junction -Force
    }
    if ($result.Values -contains $false) { throw 'Falló una guarda del directorio de registros.' }
    [pscustomobject]$result
} finally {
    $resolved = [IO.Path]::GetFullPath($probe)
    if (-not $resolved.StartsWith($temporaryRoot, [StringComparison]::OrdinalIgnoreCase) -or
        [IO.Path]::GetFileName($resolved) -notmatch '^BisuteriaBackupPaths_[0-9a-f]{32}$') {
        throw 'Limpieza de pruebas rechazada: directorio fuera del temporal esperado.'
    }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
